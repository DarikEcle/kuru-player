using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;

namespace KuruPlayer
{
    public enum SshAuthKind { Password = 0, Key = 1 }
    public enum SshOsKind { Windows = 0, Linux = 1 }
    public enum SshShellKind { Cmd = 0, PowerShell = 1, Posix = 2 }

    [Serializable]
    public sealed class SshButtonDef
    {
        public string Id = "";
        public string Label = "";
        public string Command = "";
        public bool Confirm = true;
        public bool Shutdown;
    }

    [Serializable]
    public sealed class SshProfile
    {
        public string Id = "";
        public string Name = "";
        public string Host = "";
        public int Port = 22;
        public string User = "";
        public string Os = "windows";      // windows | linux
        public string Shell = "cmd";       // cmd | powershell | posix
        public string Auth = "password";   // password | key
        public string KnownFingerprint = "";
        public string Home = "";
        public string LastFolder = "";
        public bool HasPassword;
        public bool HasKey;
        public bool HasPassphrase;
        public List<SshButtonDef> Buttons = new List<SshButtonDef>();
    }

    [Serializable] public sealed class SshConnectReply
    {
        public bool ok;
        public string error = "";
        public bool needTrust;
        public bool changed;
        public string fingerprint = "";
        public string keyType = "";
        public string knownFingerprint = "";
        public string home = "/";
        public bool reused;
    }

    [Serializable] public sealed class SshExecReply
    {
        public bool ok;
        public int exit = -1;
        public bool timedOut;
        public bool opened;
        public string error = "";
        public string output = "";
    }

    [Serializable] public sealed class SshShellReply
    {
        public bool ok;
        public bool open;
        public int exit = -1;
        public string output = "";
        public string error = "";
        public bool missing;
    }

    [Serializable] public sealed class SshListEntry
    {
        public string name = "";
        public bool dir;
        public bool link;
        public long size;
        public int mtime;
    }

    [Serializable] public sealed class SshListReply
    {
        public bool ok;
        public string error = "";
        public string path = "";
        public SshListEntry[] entries;
    }

    [Serializable] public sealed class SshStatReply
    {
        public bool ok;
        public string error = "";
        public bool exists;
        public bool dir;
        public long size;
    }

    [Serializable] public sealed class SshStreamReply
    {
        public bool ok;
        public string error = "";
        public string url = "";
        public long size;
    }

    [Serializable] public sealed class SshBoolReply
    {
        public bool ok;
        public string error = "";
    }

    /// <summary>Reply of the key helpers: generated OpenSSH private key text and/or authorized_keys line.</summary>
    [Serializable] public sealed class SshKeyReply
    {
        public bool ok;
        public string error = "";
        public string type = "";
        public string privateKey = "";
        public string publicKey = "";
        public string fingerprint = "";
    }

    /// <summary>
    /// SSH / SFTP profiles, secrets and the JNI bridge to AmbientSsh.
    ///
    /// Profiles (host, port, user, known host-key fingerprint, buttons) are
    /// not secret and live in PlayerPrefs as JSON. Passwords, private keys,
    /// passphrases and command history never appear in PlayerPrefs or logs:
    /// they are written straight to the Android Keystore vault
    /// (AmbientSshVault) and read by Java when a session is opened.
    /// Paths in the browser look like sftp://profileId/absolute/path.
    /// </summary>
    public static class SshFs
    {
        public const string Scheme = "sftp://";
        public const int HistoryMax = 50;
        public const int MaxButtons = 12;
        private const string ProfilesKey = "kuruplayer.ssh.profiles";
        private const string HistoryKey = "kuruplayer.ssh.history";

        [Serializable]
        private sealed class ProfileList
        {
            public List<SshProfile> items = new List<SshProfile>();
        }

        [Serializable]
        private sealed class HistoryFile
        {
            public List<string> items = new List<string>();
        }

        private static List<SshProfile> _profiles;
        private static AndroidJavaClass _cls;
        private static AndroidJavaClass _vaultCls;
        private static readonly object BridgeLock = new object();
        private static int _mainThreadId;
        private static string _lastError = "";

        public static string LastError => _lastError ?? "";

        public static bool Supported =>
#if UNITY_ANDROID
            Application.platform == RuntimePlatform.Android
#else
            false
#endif
            ;

        /// <summary>Resolves the Java bridges and records the main thread. Call from Awake/Start.</summary>
        public static void Prepare()
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            if (!Supported) return;
            try { Bridge(); }
            catch (Exception ex) { _lastError = ex.ToString(); }
            try { VaultBridge(); }
            catch (Exception ex) { _lastError = ex.ToString(); }
        }

        private static AndroidJavaClass Bridge()
        {
            var existing = _cls;
            if (existing != null) return existing;
            lock (BridgeLock)
            {
                if (_cls != null) return _cls;
                var created = new AndroidJavaClass("AmbientSsh");
                if (created.GetRawClass() == IntPtr.Zero)
                {
                    created.Dispose();
                    throw new InvalidOperationException("SSH bridge class is unavailable");
                }
                _cls = created;
                return _cls;
            }
        }

        private static AndroidJavaClass VaultBridge()
        {
            var existing = _vaultCls;
            if (existing != null) return existing;
            lock (BridgeLock)
            {
                if (_vaultCls != null) return _vaultCls;
                var created = new AndroidJavaClass("AmbientSshVault");
                if (created.GetRawClass() == IntPtr.Zero)
                {
                    created.Dispose();
                    throw new InvalidOperationException("SSH vault class is unavailable");
                }
                _vaultCls = created;
                return _vaultCls;
            }
        }

        /// <summary>Calls a static Java method; attaches worker threads to the JVM when needed.</summary>
        private static string Call(string method, params object[] args)
        {
            if (!Supported) return "";
            var cls = Bridge();
            var worker = _mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId != _mainThreadId;
            var attached = false;
            if (worker)
            {
                try { attached = AndroidJNI.AttachCurrentThread() == 0; }
                catch { attached = false; }
            }
            try
            {
                return cls.CallStatic<string>(method, args) ?? "";
            }
            finally
            {
                if (attached)
                {
                    try { AndroidJNI.DetachCurrentThread(); } catch { }
                }
            }
        }

        // ------------------------------------------------------------ profiles

        private static void EnsureLoaded()
        {
            if (_profiles != null) return;
            _profiles = new List<SshProfile>();
            try
            {
                var raw = PlayerPrefs.GetString(ProfilesKey, "");
                if (!string.IsNullOrEmpty(raw))
                {
                    var list = JsonUtility.FromJson<ProfileList>(raw);
                    if (list != null && list.items != null)
                    {
                        foreach (var p in list.items)
                        {
                            if (p == null || string.IsNullOrEmpty(p.Id)) continue;
                            if (p.Buttons == null) p.Buttons = new List<SshButtonDef>();
                            if (string.IsNullOrEmpty(p.Os)) p.Os = "windows";
                            if (string.IsNullOrEmpty(p.Shell)) p.Shell = "cmd";
                            if (string.IsNullOrEmpty(p.Auth)) p.Auth = "password";
                            if (p.Port <= 0 || p.Port > 65535) p.Port = 22;
                            _profiles.Add(p);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] SSH profiles load failed: " + ex.Message);
            }
        }

        public static List<SshProfile> Profiles
        {
            get { EnsureLoaded(); return _profiles; }
        }

        public static SshProfile Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            EnsureLoaded();
            foreach (var p in _profiles)
                if (string.Equals(p.Id, id, StringComparison.Ordinal)) return p;
            return null;
        }

        public static SshProfile First => Profiles.Count > 0 ? Profiles[0] : null;

        public static void SaveProfiles()
        {
            EnsureLoaded();
            try
            {
                var list = new ProfileList { items = _profiles };
                PlayerPrefs.SetString(ProfilesKey, JsonUtility.ToJson(list));
                PlayerPrefs.Save();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] SSH profiles save failed: " + ex.Message);
            }
        }

        public static string NewId()
        {
            return Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        public static SshProfile NewProfile()
        {
            var p = new SshProfile
            {
                Id = NewId(),
                Port = 22,
                Os = "windows",
                Shell = "cmd",
                Auth = "password"
            };
            AddDefaultButtons(p);
            return p;
        }

        public static SshProfile Clone(SshProfile p)
        {
            if (p == null) return NewProfile();
            var copy = JsonUtility.FromJson<SshProfile>(JsonUtility.ToJson(p));
            if (copy.Buttons == null) copy.Buttons = new List<SshButtonDef>();
            return copy;
        }

        public static void AddProfile(SshProfile p)
        {
            if (p == null) return;
            EnsureLoaded();
            if (string.IsNullOrEmpty(p.Id)) p.Id = NewId();
            _profiles.Add(p);
            SaveProfiles();
        }

        public static void RemoveProfile(SshProfile p)
        {
            if (p == null) return;
            EnsureLoaded();
            Disconnect(p.Id);
            DeleteAllSecrets(p.Id);
            _profiles.RemoveAll(x => x != null && string.Equals(x.Id, p.Id, StringComparison.Ordinal));
            SaveProfiles();
        }

        public static string DisplayName(SshProfile p)
        {
            if (p == null) return "";
            if (!string.IsNullOrWhiteSpace(p.Name)) return p.Name.Trim();
            if (!string.IsNullOrWhiteSpace(p.Host)) return p.User + "@" + p.Host;
            return "SSH profile";
        }

        public static string ShellName(SshProfile p)
        {
            if (p == null) return "cmd";
            if (string.Equals(p.Os, "linux", StringComparison.OrdinalIgnoreCase)) return "posix";
            if (string.Equals(p.Shell, "powershell", StringComparison.OrdinalIgnoreCase)) return "powershell";
            if (string.Equals(p.Shell, "posix", StringComparison.OrdinalIgnoreCase)) return "posix";
            return "cmd";
        }

        // ------------------------------------------------------------ secrets (Keystore vault)

        private static string SecretKey(string profileId, string kind) => "ssh." + profileId + "." + kind;

        private static bool VaultPut(string key, string value)
        {
            if (!Supported) return false;
            try
            {
                var cls = VaultBridge();
                var worker = _mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId != _mainThreadId;
                var attached = false;
                if (worker)
                {
                    try { attached = AndroidJNI.AttachCurrentThread() == 0; } catch { }
                }
                try
                {
                    return cls.CallStatic<bool>("put", key, value ?? "");
                }
                finally
                {
                    if (attached) { try { AndroidJNI.DetachCurrentThread(); } catch { } }
                }
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                Debug.LogWarning("[KuruPlayer] SSH vault write failed: " + ex.Message);
                return false;
            }
        }

        private static string VaultGet(string key)
        {
            if (!Supported) return null;
            try
            {
                var cls = VaultBridge();
                var worker = _mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId != _mainThreadId;
                var attached = false;
                if (worker)
                {
                    try { attached = AndroidJNI.AttachCurrentThread() == 0; } catch { }
                }
                try
                {
                    return cls.CallStatic<string>("get", key);
                }
                finally
                {
                    if (attached) { try { AndroidJNI.DetachCurrentThread(); } catch { } }
                }
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                return null;
            }
        }

        private static bool VaultHas(string key)
        {
            if (!Supported) return false;
            try { return VaultBridge().CallStatic<bool>("has", key); }
            catch { return false; }
        }

        private static void VaultRemove(string key)
        {
            if (!Supported) return;
            try { VaultBridge().CallStatic("remove", key); }
            catch { }
        }

        /// <summary>Stores (or clears) the password in the Keystore vault. Empty string deletes it.</summary>
        public static bool StorePassword(SshProfile p, string password)
        {
            if (p == null) return false;
            var value = password ?? "";
            var ok = VaultPut(SecretKey(p.Id, "password"), value);
            p.HasPassword = ok && value.Length > 0;
            Disconnect(p.Id);
            return ok;
        }

        public static bool StorePrivateKey(SshProfile p, string keyText)
        {
            if (p == null) return false;
            var value = keyText ?? "";
            var ok = VaultPut(SecretKey(p.Id, "key"), value);
            p.HasKey = ok && value.Length > 0;
            Disconnect(p.Id);
            return ok;
        }

        public static bool StorePassphrase(SshProfile p, string passphrase)
        {
            if (p == null) return false;
            var value = passphrase ?? "";
            var ok = VaultPut(SecretKey(p.Id, "phrase"), value);
            p.HasPassphrase = ok && value.Length > 0;
            Disconnect(p.Id);
            return ok;
        }

        public static void ClearSecrets(SshProfile p)
        {
            if (p == null) return;
            Disconnect(p.Id);
            DeleteAllSecrets(p.Id);
            p.HasPassword = false;
            p.HasKey = false;
            p.HasPassphrase = false;
        }

        private static void DeleteAllSecrets(string profileId)
        {
            VaultRemove(SecretKey(profileId, "password"));
            VaultRemove(SecretKey(profileId, "key"));
            VaultRemove(SecretKey(profileId, "phrase"));
            VaultRemove(SecretKey(profileId, HistoryKey));
        }

        /// <summary>Reads a stored secret from the Keystore vault ("key" or "phrase"), or null.</summary>
        public static string ReadStoredSecret(string profileId, string kind)
        {
            if (string.IsNullOrEmpty(profileId) || !Supported) return null;
            try { return VaultGet(SecretKey(profileId, kind)); }
            catch { return null; }
        }

        // ------------------------------------------------------------ key generation / public key

        /// <summary>
        /// Generates an Ed25519 (or "rsa") key pair in Java. The private key is returned in
        /// OpenSSH format (encrypted with passphrase when non-empty) and staged by the editor;
        /// it only reaches the Keystore vault when the profile is saved.
        /// </summary>
        public static SshKeyReply GenerateKey(string passphrase, string comment, string type = "ed25519")
        {
            if (!Supported) return new SshKeyReply { error = "SSH is supported on Quest/Android only" };
            try
            {
                var json = Call("generateKey", type ?? "ed25519", passphrase ?? "", comment ?? "");
                return JsonUtility.FromJson<SshKeyReply>(json) ?? new SshKeyReply { error = "SSH bridge error" };
            }
            catch (Exception ex)
            {
                return new SshKeyReply { error = ex.Message };
            }
        }

        /// <summary>Public key line (authorized_keys format) for a private key given as text.</summary>
        public static SshKeyReply PublicKeyOf(string privateKey, string passphrase, string comment)
        {
            if (!Supported) return new SshKeyReply { error = "SSH is supported on Quest/Android only" };
            try
            {
                var json = Call("publicKeyOf", privateKey ?? "", passphrase ?? "", comment ?? "");
                return JsonUtility.FromJson<SshKeyReply>(json) ?? new SshKeyReply { error = "SSH bridge error" };
            }
            catch (Exception ex)
            {
                return new SshKeyReply { error = ex.Message };
            }
        }

        /// <summary>Public key line for the private key saved in the vault for this profile.</summary>
        public static SshKeyReply ProfilePublicKey(string profileId, string comment)
        {
            if (!Supported) return new SshKeyReply { error = "SSH is supported on Quest/Android only" };
            try
            {
                var json = Call("profilePublicKey", profileId ?? "", comment ?? "");
                return JsonUtility.FromJson<SshKeyReply>(json) ?? new SshKeyReply { error = "SSH bridge error" };
            }
            catch (Exception ex)
            {
                return new SshKeyReply { error = ex.Message };
            }
        }

        public static void ClearHistory(SshProfile p)
        {
            if (p == null) return;
            VaultRemove(SecretKey(p.Id, HistoryKey));
        }

        public static List<string> LoadHistory(SshProfile p)
        {
            var result = new List<string>();
            if (p == null) return result;
            var raw = VaultGet(SecretKey(p.Id, HistoryKey));
            if (string.IsNullOrEmpty(raw)) return result;
            try
            {
                var file = JsonUtility.FromJson<HistoryFile>(raw);
                if (file != null && file.items != null)
                {
                    foreach (var item in file.items)
                    {
                        if (string.IsNullOrWhiteSpace(item)) continue;
                        result.Add(item);
                        if (result.Count >= HistoryMax) break;
                    }
                }
            }
            catch { }
            return result;
        }

        public static void SaveHistory(SshProfile p, List<string> items)
        {
            if (p == null) return;
            var file = new HistoryFile { items = new List<string>() };
            if (items != null)
            {
                foreach (var item in items)
                {
                    if (string.IsNullOrWhiteSpace(item)) continue;
                    file.items.Add(item);
                    if (file.items.Count >= HistoryMax) break;
                }
            }
            if (file.items.Count == 0) VaultRemove(SecretKey(p.Id, HistoryKey));
            else VaultPut(SecretKey(p.Id, HistoryKey), JsonUtility.ToJson(file));
        }

        /// <summary>Adds a command to the encrypted per-profile history (newest first, unique).</summary>
        public static void RememberCommand(SshProfile p, string command)
        {
            if (p == null) return;
            var cmd = (command ?? "").Trim('\r', '\n');
            if (cmd.Trim().Length == 0) return;
            var history = LoadHistory(p);
            history.RemoveAll(x => string.Equals(x, cmd, StringComparison.Ordinal));
            history.Insert(0, cmd);
            SaveHistory(p, history);
        }

        // ------------------------------------------------------------ command buttons

        public static SshButtonDef NewButton(string label, string command, bool shutdown = false)
        {
            return new SshButtonDef
            {
                Id = NewId(),
                Label = label,
                Command = command,
                Confirm = false,
                Shutdown = shutdown
            };
        }

        public static void AddDefaultButtons(SshProfile p)
        {
            if (p == null) return;
            if (p.Buttons == null) p.Buttons = new List<SshButtonDef>();
            if (string.Equals(p.Os, "windows", StringComparison.OrdinalIgnoreCase) && p.Buttons.Count == 0)
            {
                // Windows 10/11 built-in shutdown; the command is sent through cmd.
                p.Buttons.Add(new SshButtonDef
                {
                    Id = NewId(),
                    Label = "Shutdown PC",
                    Command = "shutdown /s /t 0",
                    Confirm = true,
                    Shutdown = true
                });
            }
        }

        public static List<SshButtonDef> TemplateButtons(SshProfile p)
        {
            var list = new List<SshButtonDef>();
            var linux = p != null && string.Equals(p.Os, "linux", StringComparison.OrdinalIgnoreCase);
            if (linux)
            {
                list.Add(NewButton("Power off", "sudo -n systemctl poweroff", true));
                list.Add(NewButton("Reboot", "sudo -n systemctl reboot", true));
                list.Add(NewButton("Lock", "loginctl lock-session", false));
            }
            else
            {
                list.Add(NewButton("Shutdown PC", "shutdown /s /t 0", true));
                list.Add(NewButton("Restart PC", "shutdown /r /t 0", true));
                list.Add(NewButton("Cancel shutdown", "shutdown /a", false));
                list.Add(NewButton("Lock PC", "rundll32.exe user32.dll,LockWorkStation", false));
            }
            return list;
        }

        public static bool IsShutdownCommand(string command)
        {
            var c = (command ?? "").ToLowerInvariant();
            return c.Contains("shutdown") || c.Contains("poweroff") || c.Contains("power off") ||
                   c.Contains("reboot") || c.Contains("restart-computer") || c.Contains("stop-computer") ||
                   c.Contains("halt") || c.Contains("systemctl poweroff") || c.Contains("systemctl reboot");
        }

        // ------------------------------------------------------------ bridge calls (worker threads or main thread)

        public static SshConnectReply Connect(SshProfile p, int timeoutMs = 4000)
        {
            if (p == null) return new SshConnectReply { error = "No profile" };
            if (!Supported) return new SshConnectReply { error = "SSH is supported on Quest/Android only" };
            _lastError = "";
            try
            {
                var json = Call("connect", p.Id, p.Host ?? "", p.Port <= 0 ? 22 : p.Port, p.User ?? "",
                    p.Auth == "key" ? "key" : "password", ShellName(p), p.KnownFingerprint ?? "", timeoutMs);
                var reply = JsonUtility.FromJson<SshConnectReply>(json);
                if (json.Contains("\"needTrust\":true") && reply != null) reply.needTrust = true;
                if (reply == null) return new SshConnectReply { error = "SSH bridge error" };
                if (!reply.ok && !reply.needTrust) _lastError = reply.error ?? "";
                return reply;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                return new SshConnectReply { error = ex.Message };
            }
        }

        public static void Disconnect(string profileId)
        {
            if (!Supported || string.IsNullOrEmpty(profileId)) return;
            try { Call("disconnect", profileId); }
            catch { }
        }

        public static void DisconnectAll()
        {
            if (!Supported) return;
            try { Call("disconnectAll"); }
            catch { }
        }

        public static SshExecReply Exec(string profileId, string command, int timeoutMs = 15000)
        {
            if (!Supported) return new SshExecReply { error = "SSH is supported on Quest/Android only" };
            try
            {
                var json = Call("exec", profileId, command ?? "", timeoutMs);
                var reply = JsonUtility.FromJson<SshExecReply>(json);
                return reply ?? new SshExecReply { error = "SSH bridge error" };
            }
            catch (Exception ex)
            {
                return new SshExecReply { error = ex.Message };
            }
        }

        public static SshShellReply ShellOpen(string profileId)
        {
            if (!Supported) return new SshShellReply { error = "SSH is supported on Quest/Android only" };
            try
            {
                var json = Call("shellOpen", profileId);
                var reply = JsonUtility.FromJson<SshShellReply>(json);
                if (reply == null) return new SshShellReply { error = "SSH bridge error" };
                if (json.Contains("\"ok\":true")) reply.ok = true;
                return reply;
            }
            catch (Exception ex)
            {
                return new SshShellReply { error = ex.Message };
            }
        }

        public static SshShellReply ShellWrite(string profileId, string text)
        {
            if (!Supported) return new SshShellReply { error = "SSH is supported on Quest/Android only" };
            try
            {
                var json = Call("shellWrite", profileId, text ?? "");
                var reply = JsonUtility.FromJson<SshShellReply>(json);
                if (reply == null) return new SshShellReply { error = "SSH bridge error" };
                reply.ok = json.Contains("\"ok\":true");
                return reply;
            }
            catch (Exception ex)
            {
                return new SshShellReply { error = ex.Message };
            }
        }

        public static SshShellReply ShellPoll(string profileId)
        {
            if (!Supported) return new SshShellReply { open = false, missing = true };
            try
            {
                var json = Call("shellPoll", profileId);
                var reply = JsonUtility.FromJson<SshShellReply>(json);
                if (reply == null) return new SshShellReply { open = false, missing = true };
                reply.open = json.Contains("\"open\":true");
                reply.missing = json.Contains("\"missing\":true");
                return reply;
            }
            catch (Exception ex)
            {
                return new SshShellReply { open = false, missing = true, error = ex.Message };
            }
        }

        public static void ShellClose(string profileId)
        {
            if (!Supported || string.IsNullOrEmpty(profileId)) return;
            try { Call("shellClose", profileId); }
            catch { }
        }

        public static SshListReply List(string profileId, string remotePath)
        {
            if (!Supported) return new SshListReply { error = "SSH is supported on Quest/Android only" };
            try
            {
                var json = Call("list", profileId, remotePath ?? "/");
                return JsonUtility.FromJson<SshListReply>(json) ?? new SshListReply { error = "SSH bridge error" };
            }
            catch (Exception ex)
            {
                return new SshListReply { error = ex.Message };
            }
        }

        public static SshStatReply Stat(string profileId, string remotePath)
        {
            if (!Supported) return new SshStatReply { error = "SSH is supported on Quest/Android only" };
            try
            {
                var json = Call("stat", profileId, remotePath ?? "/");
                return JsonUtility.FromJson<SshStatReply>(json) ?? new SshStatReply { error = "SSH bridge error" };
            }
            catch (Exception ex)
            {
                return new SshStatReply { error = ex.Message };
            }
        }

        public static SshBoolReply Mkdir(string profileId, string remotePath)
        {
            return BoolCall("mkdir", profileId, remotePath ?? "/");
        }

        public static SshBoolReply Rename(string profileId, string from, string to)
        {
            return BoolCall("rename", profileId, from ?? "", to ?? "");
        }

        public static SshBoolReply Delete(string profileId, string remotePath, bool dir)
        {
            return BoolCall("delete", profileId, remotePath ?? "", dir ? "1" : "0");
        }

        public static SshBoolReply Download(string profileId, string remotePath, string localPath)
        {
            return BoolCall("download", profileId, remotePath ?? "", localPath ?? "");
        }

        public static SshBoolReply Upload(string profileId, string localPath, string remotePath)
        {
            return BoolCall("upload", profileId, localPath ?? "", remotePath ?? "");
        }

        public static SshStreamReply StreamUrl(string profileId, string remotePath)
        {
            if (!Supported) return new SshStreamReply { error = "SSH is supported on Quest/Android only" };
            try
            {
                var json = Call("streamUrl", profileId, remotePath ?? "");
                return JsonUtility.FromJson<SshStreamReply>(json) ?? new SshStreamReply { error = "SSH bridge error" };
            }
            catch (Exception ex)
            {
                return new SshStreamReply { error = ex.Message };
            }
        }

        private static SshBoolReply BoolCall(string method, params object[] args)
        {
            if (!Supported) return new SshBoolReply { error = "SSH is supported on Quest/Android only" };
            try
            {
                var json = Call(method, args);
                var reply = JsonUtility.FromJson<SshBoolReply>(json) ?? new SshBoolReply { error = "SSH bridge error" };
                if (json.Contains("\"ok\":true")) reply.ok = true;
                return reply;
            }
            catch (Exception ex)
            {
                return new SshBoolReply { error = ex.Message };
            }
        }

        // ------------------------------------------------------------ sftp:// paths

        public static bool IsSftp(string path) =>
            !string.IsNullOrEmpty(path) && path.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

        public static bool TryParse(string path, out string profileId, out string remotePath)
        {
            profileId = "";
            remotePath = "/";
            if (!IsSftp(path)) return false;
            var rest = path.Substring(Scheme.Length);
            var slash = rest.IndexOf('/');
            if (slash <= 0) return false;
            profileId = rest.Substring(0, slash);
            remotePath = NormalizeRemote(rest.Substring(slash));
            return profileId.Length > 0;
        }

        public static string NormalizeRemote(string path)
        {
            var p = (path ?? "").Replace('\\', '/').Trim();
            if (p.Length == 0) return "/";
            var sb = new System.Text.StringBuilder(p.Length + 1);
            if (p[0] != '/') sb.Append('/');
            var prev = '\0';
            foreach (var ch in p)
            {
                if (ch == '/' && prev == '/') continue;
                sb.Append(ch);
                prev = ch;
            }
            while (sb.Length > 1 && sb[sb.Length - 1] == '/') sb.Length--;
            return sb.ToString();
        }

        public static string Build(string profileId, string remotePath)
        {
            return Scheme + (profileId ?? "") + NormalizeRemote(remotePath);
        }

        public static string Build(string profileId, string remoteDir, string name)
        {
            var dir = NormalizeRemote(remoteDir);
            var clean = (name ?? "").Trim('/');
            var full = dir == "/" ? "/" + clean : dir + "/" + clean;
            return Scheme + (profileId ?? "") + NormalizeRemote(full);
        }

        public static bool IsRoot(string path)
        {
            return TryParse(path, out _, out var remote) && remote == "/";
        }

        public static string ParentOf(string path)
        {
            if (!TryParse(path, out var id, out var remote)) return path;
            if (remote == "/") return Build(id, "/");
            var slash = remote.LastIndexOf('/');
            var parent = slash <= 0 ? "/" : remote.Substring(0, slash);
            return Build(id, parent);
        }

        public static string DirOf(string path)
        {
            if (!TryParse(path, out var id, out var remote)) return "";
            if (remote == "/") return "";
            var slash = remote.LastIndexOf('/');
            var parent = slash <= 0 ? "/" : remote.Substring(0, slash);
            return Build(id, parent);
        }

        public static string Combine(string dir, string name)
        {
            if (!TryParse(dir, out var id, out var remote)) return dir;
            var clean = (name ?? "").Trim('/');
            var full = remote == "/" ? "/" + clean : remote + "/" + clean;
            return Build(id, full);
        }

        public static string RemotePathOf(string path, out string profileId)
        {
            TryParse(path, out profileId, out var remote);
            return remote;
        }

        public static string NameOf(string path)
        {
            var p = (path ?? "").TrimEnd('/');
            var slash = p.LastIndexOf('/');
            return slash < 0 ? p : p.Substring(slash + 1);
        }

        /// <summary>user@host:/path — for headers and hints; never contains secrets.</summary>
        public static string DisplayPath(string path)
        {
            if (!TryParse(path, out var id, out var remote)) return path ?? "";
            var p = Find(id);
            if (p == null) return Scheme + id + remote;
            return (string.IsNullOrEmpty(p.User) ? "" : p.User + "@") + p.Host + ":" + remote;
        }

        /// <summary>sftp:// scheme stripped for the browser's short path label.</summary>
        public static string ShortPath(string path)
        {
            if (!TryParse(path, out var id, out var remote)) return path ?? "";
            var p = Find(id);
            var name = p != null ? DisplayName(p) : id;
            return name + ":" + remote;
        }

        // ------------------------------------------------------------ listing helpers

        public static void FillBrowser(SshListReply reply, string folderPath, List<string> folders, List<MediaItem> items)
        {
            folders.Clear();
            items.Clear();
            if (reply == null || !reply.ok || reply.entries == null) return;
            var basePath = folderPath.TrimEnd('/');
            var folderList = new List<string>();
            foreach (var e in reply.entries)
            {
                if (e == null || string.IsNullOrEmpty(e.name)) continue;
                if (e.name == "." || e.name == "..") continue;
                var child = basePath + "/" + e.name;
                if (e.dir)
                {
                    folderList.Add(child);
                    continue;
                }
                if (!MediaLibrary.IsListedMediaPath(e.name)) continue;
                items.Add(new MediaItem
                {
                    Path = child,
                    DisplayName = Path.GetFileNameWithoutExtension(e.name),
                    SizeBytes = e.size,
                    IsImage = MediaLibrary.IsImagePath(e.name),
                    IsText = MediaLibrary.IsTextPath(e.name),
                    IsAudio = MediaLibrary.IsAudioPath(e.name)
                });
            }
            folderList.Sort(StringComparer.OrdinalIgnoreCase);
            folders.AddRange(folderList);
            items.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        }
    }
}
