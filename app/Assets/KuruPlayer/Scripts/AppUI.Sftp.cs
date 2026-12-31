using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// SFTP inside the regular browser: sftp://profileId/absolute/path is
    /// listed on a worker thread, streamed through AmbientSftpStream (loopback
    /// HTTP with Range) and played by the same player path as SMB/NFS/WebDAV.
    /// </summary>
    public sealed partial class AppUI
    {
        private readonly List<string> _sftpFolders = new List<string>();
        private readonly List<MediaItem> _sftpItems = new List<MediaItem>();
        private int _sftpListGen;
        private bool _sftpOpening;

        // ============================================================ listing

        private void NavigateSftp(string path)
        {
            if (!SshFs.TryParse(path, out var profileId, out var remote))
            {
                ShowToast("Invalid SFTP path", 2.5f);
                return;
            }
            var target = SshFs.Build(profileId, remote);
            _folderPath = target;
            _folderPage = 0;
            _page = 0;
            _sftpFolders.Clear();
            _sftpItems.Clear();
            var profile = SshFs.Find(profileId);
            if (_hint != null) _hint.text = SshFs.DisplayPath(target);
            if (profile != null && profile.Buttons != null) { }
            ShowProcessing("Loading SFTP folder\u2026");
            var gen = ++_sftpListGen;
            var task = new SshTask { Kind = SshTaskList, ProfileId = profileId, Path = target, Gen = gen };
            StartSshTask(task, t =>
            {
                var remotePath = SshFs.RemotePathOf(t.Path, out var pid);
                t.List = SshFs.List(pid, remotePath);
            });
        }

        private void HandleSshListResult(SshTask task)
        {
            if (task.Gen != _sftpListGen) return;
            if (!string.Equals(task.Path, _folderPath, StringComparison.Ordinal)) return;
            HideProcessing();
            var reply = task.List;
            if (reply == null || !reply.ok)
            {
                var msg = reply != null && !string.IsNullOrEmpty(reply.error)
                    ? reply.error
                    : (string.IsNullOrEmpty(task.Error) ? "List failed" : task.Error);
                Debug.LogWarning("[KuruPlayer] SFTP list failed: " + SshFirstLine(msg));
                ShowToast("SFTP: " + SshFirstLine(msg), 4f);
                _folderPath = MediaLibrary.RootPath;
                _sftpFolders.Clear();
                _sftpItems.Clear();
                BuildBrowser(ContentRoot);
                if (_sshPanel != null && !_sshPanel.activeSelf) ShowSshPanel();
                SetSshStatus("SFTP listing failed: " + SshFirstLine(msg), "error");
                return;
            }
            var canonical = SshFs.Build(task.ProfileId, reply.path);
            if (!string.Equals(canonical, _folderPath, StringComparison.Ordinal))
                _folderPath = canonical;
            var profile = SshFs.Find(task.ProfileId);
            if (profile != null)
            {
                profile.LastFolder = SshFs.RemotePathOf(_folderPath, out _);
                SshFs.SaveProfiles();
            }
            if (_hint != null) _hint.text = SshFs.DisplayPath(_folderPath);
            SshFs.FillBrowser(reply, _folderPath, _sftpFolders, _sftpItems);
            Debug.Log("[KuruPlayer] SFTP browse '" + SshFs.DisplayPath(_folderPath) + "': " +
                      _sftpFolders.Count + " folder(s), " + _sftpItems.Count + " file(s).");
            BuildBrowser(ContentRoot);
            if (_vaultPanel != null && _vaultPanel.activeSelf)
                UpdateVaultTargetLabel();
        }

        // ============================================================ playback

        private void PlaySftp(MediaItem item, double startSeconds = 0.0)
        {
            if (item == null) return;
            if (_sftpOpening)
            {
                ShowToast("Still processing...", 2f);
                return;
            }
            Debug.Log("[KuruPlayer] SFTP open '" + item.DisplayName + "' -> " + SshFs.DisplayPath(item.Path));
            if (item.IsText || MediaLibrary.IsTextPath(item.Path) ||
                item.IsImage || MediaLibrary.IsImagePath(item.Path))
                StartCoroutine(PlaySftpDownloadCoroutine(item));
            else
                StartCoroutine(PlaySftpStreamRoutine(item, startSeconds));
        }

        private static string SshSafeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "file";
            var bad = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (var ch in name)
            {
                if (ch == '/' || ch == '\\' || Array.IndexOf(bad, ch) >= 0 || ch < 32) sb.Append('_');
                else sb.Append(ch);
            }
            var s = sb.ToString().Trim().TrimEnd('.');
            if (s.Length == 0 || s == "." || s == "..") s = "file";
            if (s.Length > 90)
            {
                var ext = Path.GetExtension(s);
                if (ext.Length > 12) ext = "";
                s = s.Substring(0, 90 - ext.Length) + ext;
            }
            return s;
        }

        /// <summary>Stills and text documents: fetch a temp copy on a worker thread, then show it.</summary>
        private IEnumerator PlaySftpDownloadCoroutine(MediaItem item)
        {
            _sftpOpening = true;
            ShowProcessing("Downloading\u2026");
            var tempRoot = "";
            try { tempRoot = FileOps.TempDir(); } catch { }
            var dir = Path.Combine(string.IsNullOrEmpty(tempRoot) ? Application.temporaryCachePath : tempRoot, "sftp");
            string localPath = "";
            Exception setupError = null;
            try
            {
                Directory.CreateDirectory(dir);
                localPath = Path.Combine(dir, Guid.NewGuid().ToString("N").Substring(0, 8) + "_" + SshSafeFileName(SshFs.NameOf(item.Path)));
            }
            catch (Exception ex) { setupError = ex; }

            SshFs.TryParse(item.Path, out var pid, out var remote);
            var profile = SshFs.Find(pid);
            var op = new RemoteOp();
            if (setupError == null && profile != null)
            {
                var snapshot = SshFs.Clone(profile);
                var local = localPath;
                var remotePath = remote;
                var thread = new Thread(() =>
                {
                    try
                    {
                        var cr = SshFs.Connect(snapshot, 4000);
                        if (!cr.ok)
                        {
                            op.Error = new IOException(cr.needTrust ? "Host key is not trusted"
                                : (string.IsNullOrEmpty(cr.error) ? "Connection failed" : cr.error));
                            return;
                        }
                        var r = SshFs.Download(snapshot.Id, remotePath, local);
                        if (!r.ok) op.Error = new IOException(string.IsNullOrEmpty(r.error) ? "Download failed" : r.error);
                    }
                    catch (Exception ex) { op.Error = ex; }
                    finally { op.Done = true; }
                })
                { IsBackground = true, Name = "KuruSftpDownload" };
                thread.Start();
            }
            else
            {
                op.Done = true;
                op.Error = setupError ?? new IOException("Profile not found");
            }

            while (!op.Done) yield return null;

            _sftpOpening = false;
            HideProcessing();
            if (op.Error != null || string.IsNullOrEmpty(localPath) || !File.Exists(localPath))
            {
                var msg = op.Error != null ? SshFirstLine(op.Error.Message) : "no local copy";
                ShowToast("SFTP open failed: " + msg, 4f);
                Debug.LogWarning("[KuruPlayer] SFTP download failed: " + msg);
                yield break;
            }
            if (MediaLibrary.IsTextPath(item.Path))
            {
                ShowTextViewer(localPath, item.Path, item.DisplayName);
                yield break;
            }
            ClearRemoteImageTemp();
            _remoteImageTemp = localPath;
            ShowLocalImageFromPath(item, localPath);
        }

        /// <summary>Video / audio: register a loopback stream URL, then play it through the normal pipeline.</summary>
        private IEnumerator PlaySftpStreamRoutine(MediaItem item, double startSeconds)
        {
            _sftpOpening = true;
            ShowProcessing("Opening SFTP stream\u2026");
            SshFs.TryParse(item.Path, out var pid, out var remote);
            var profile = SshFs.Find(pid);
            var op = new RemoteOp();
            if (profile != null)
            {
                var snapshot = SshFs.Clone(profile);
                var remotePath = remote;
                var thread = new Thread(() =>
                {
                    try
                    {
                        var cr = SshFs.Connect(snapshot, 4000);
                        if (!cr.ok)
                        {
                            op.Error = new IOException(cr.needTrust ? "Host key is not trusted"
                                : (string.IsNullOrEmpty(cr.error) ? "Connection failed" : cr.error));
                            return;
                        }
                        var sr = SshFs.StreamUrl(snapshot.Id, remotePath);
                        if (!sr.ok || string.IsNullOrEmpty(sr.url))
                        {
                            op.Error = new IOException(string.IsNullOrEmpty(sr.error) ? "No stream URL" : sr.error);
                            return;
                        }
                        op.Result = sr.url;
                        op.Length = sr.size;
                    }
                    catch (Exception ex) { op.Error = ex; }
                    finally { op.Done = true; }
                })
                { IsBackground = true, Name = "KuruSftpStream" };
                thread.Start();
            }
            else
            {
                op.Done = true;
                op.Error = new IOException("Profile not found");
            }

            while (!op.Done) yield return null;

            _sftpOpening = false;
            if (op.Error != null || string.IsNullOrEmpty(op.Result))
            {
                HideProcessing();
                var msg = op.Error != null ? SshFirstLine(op.Error.Message) : "no stream URL";
                ShowToast("SFTP open failed: " + msg, 4f);
                Debug.LogWarning("[KuruPlayer] SFTP open failed: " + msg);
                yield break;
            }

            var streamUrl = op.Result;
            var length = op.Length > 0 ? op.Length : item.SizeBytes;

            if (startSeconds <= 0.0 && !item.IsImage &&
                AppState.TryGetResumeFor(item.Path, length, out var resumeSeconds))
            {
                HideProcessing();
                var promptItem = new MediaItem
                {
                    Path = item.Path,
                    DisplayName = item.DisplayName,
                    SizeBytes = length,
                    DurationSeconds = item.DurationSeconds,
                    IsImage = false,
                    IsAudio = item.IsAudio
                };
                ShowResumePrompt(promptItem, resumeSeconds);
                yield break;
            }

            _streamSourceByUrl[streamUrl] = item.Path;
            var streaming = new MediaItem
            {
                Path = streamUrl,
                DisplayName = item.DisplayName,
                SizeBytes = length,
                DurationSeconds = item.DurationSeconds,
                IsImage = false,
                IsAudio = item.IsAudio || MediaLibrary.IsAudioPath(item.Path)
            };
            Debug.Log("[KuruPlayer] SFTP stream ready: " + SshFs.DisplayPath(item.Path) + " size=" + length);
            StartPlaybackStreaming(streaming, streaming.IsAudio, item.Path, startSeconds);
        }

        // ============================================================ debug hooks (adb)

        private int _sshDebugGen;

        private SshProfile DebugSshProfile(string host, int port, string user, string pass, string os, string shell)
        {
            SshFs.Prepare();
            var p = SshFs.Find("debugssh");
            if (p == null)
            {
                p = new SshProfile { Id = "debugssh" };
                SshFs.Profiles.Add(p);
            }
            p.Name = "Debug SSH";
            p.Host = string.IsNullOrEmpty(host) ? "127.0.0.1" : host;
            p.Port = port > 0 ? port : 22;
            p.User = string.IsNullOrEmpty(user) ? "testuser" : user;
            p.Auth = "password";
            p.Os = string.IsNullOrEmpty(os) ? "windows" : os;
            p.Shell = string.IsNullOrEmpty(shell) ? (p.Os == "linux" ? "posix" : "cmd") : shell;
            if (p.Buttons == null) p.Buttons = new List<SshButtonDef>();
            if (p.Buttons.Count == 0) SshFs.AddDefaultButtons(p);
            SshFs.SaveProfiles();
            if (!string.IsNullOrEmpty(pass)) SshFs.StorePassword(p, pass);
            return p;
        }

        /// <summary>
        /// adb hook: --es kuruplayer.sshhost H --ei kuruplayer.sshport P --es kuruplayer.sshuser U
        /// --es kuruplayer.sshpass P --es kuruplayer.sshopen panel|edit|buttons|console (+ --es kuruplayer.sshcmd CMD)
        /// or "play" (+ --es kuruplayer.sshfile /abs/file.mp4).
        /// </summary>
        public void DebugSshOpen(string host, int port, string user, string pass, string os, string shell,
            string open, string command, string file)
        {
            StartCoroutine(DebugSshRoutine(host, port, user, pass, os, shell, open, command, file));
        }

        private IEnumerator DebugSshRoutine(string host, int port, string user, string pass, string os, string shell,
            string open, string command, string file)
        {
            // Wait for the launch card and intro: RestoreUiAfterSplash restores
            // every recorded child to its pre-splash state, so a panel opened
            // earlier would be switched back off.
            var splashGuard = Time.realtimeSinceStartup + 20f;
            while (_splashUiHidden && Time.realtimeSinceStartup < splashGuard) yield return null;
            yield return new WaitForSecondsRealtime(0.5f);
            var gen = ++_sshDebugGen;
            var p = DebugSshProfile(host, port, user, pass, os, shell);
            var mode = string.IsNullOrEmpty(open) ? "panel" : open;
            open = mode;

            // Debug-only convenience: the first connect accepts the fingerprint
            // automatically; after that the stored fingerprint is verified.
            string result = "fail";
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var op = new RemoteOp();
                var snapshot = SshFs.Clone(p);
                var thread = new Thread(() =>
                {
                    try
                    {
                        var cr = SshFs.Connect(snapshot, 4000);
                        op.Result = cr.ok ? "ok" : (cr.needTrust ? "trust:" + (cr.fingerprint ?? "") : "fail:" + (cr.error ?? ""));
                    }
                    catch (Exception ex) { op.Result = "fail:" + ex.Message; }
                    finally { op.Done = true; }
                })
                { IsBackground = true, Name = "KuruDebugSshConnect" };
                thread.Start();
                while (!op.Done) yield return null;
                if (gen != _sshDebugGen) yield break;
                result = op.Result ?? "fail";
                if (result.StartsWith("trust:", StringComparison.Ordinal) && attempt == 0)
                {
                    p.KnownFingerprint = result.Substring("trust:".Length);
                    SshFs.SaveProfiles();
                    SshFs.Disconnect(p.Id);
                    continue;
                }
                break;
            }
            p = SshFs.Find("debugssh") ?? p;
            Debug.Log("[KuruPlayer] debug ssh connect=" + (result.StartsWith("ok", StringComparison.Ordinal) ? "ok" : result) + " open=" + open);
            if (!result.StartsWith("ok", StringComparison.Ordinal))
            {
                ShowToast("Debug SSH connect failed: " + SshFirstLine(result), 4f);
                yield break;
            }

            if (open == "panel") { ShowSshPanel(); yield break; }
            if (open == "edit") { OpenSshEdit(p); yield break; }
            if (open == "buttons") { ShowSshButtons(p); yield break; }
            if (open == "files")
            {
                HideSshPanel();
                var target = SshFs.Build(p.Id, string.IsNullOrEmpty(p.Home) ? "/" : p.Home);
                NavigateSftp(target);
                if (string.IsNullOrEmpty(command)) yield break;
                // Wait for the listing then send the command through the console's exec path.
                yield return new WaitForSecondsRealtime(1.5f);
                OpenSshConsole(p, true);
                yield return new WaitForSecondsRealtime(1.5f);
                RunSshExec(p, "debug", command, false);
                yield break;
            }
            OpenSshConsole(p, true);
            if (open == "play")
            {
                yield return new WaitForSecondsRealtime(1.2f);
                var remote = string.IsNullOrEmpty(file) ? "/" : file;
                var target = SshFs.Build(p.Id, remote);
                _folderPath = SshFs.DirOf(target);
                if (string.IsNullOrEmpty(_folderPath)) _folderPath = SshFs.Build(p.Id, "/");
                var item = new MediaItem
                {
                    Path = target,
                    DisplayName = Path.GetFileNameWithoutExtension(SshFs.NameOf(target)),
                    SizeBytes = 0
                };
                CloseSshConsole();
                PlaySftp(item, 0.0);
                yield break;
            }
            if (!string.IsNullOrEmpty(command))
            {
                // Wait for the shell (or trust panel), then type the command into it.
                var until = Time.realtimeSinceStartup + 6f;
                while (Time.realtimeSinceStartup < until && !_sshConsoleShellOpen) yield return null;
                yield return new WaitForSecondsRealtime(0.4f);
                if (_sshConsoleShellOpen) SshConsoleSendLine(command);
                else Debug.LogWarning("[KuruPlayer] debug ssh: shell did not open in time");
            }
        }
    }
}
