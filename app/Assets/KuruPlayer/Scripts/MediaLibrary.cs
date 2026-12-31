using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace KuruPlayer
{
    public sealed class MediaItem
    {
        public string Path;
        public string DisplayName;
        public long SizeBytes;
        public double DurationSeconds;
        /// <summary>True for still images (JPG/PNG/WebP) so the browser can
        /// route a click to the image viewer instead of the video player.</summary>
        public bool IsImage;

        /// <summary>True for plain-text documents (TXT/MD/LOG) opened in the text viewer.</summary>
        public bool IsText;

        /// <summary>True for sound-only files inside an encrypted vault.</summary>
        public bool IsAudio;
        /// <summary>True for a file inside the optional vault (.a180).</summary>
        public bool IsVault;
        /// <summary>True while the vault file's session code has not been entered.</summary>
        public bool VaultLocked;

        public string SizeLabel
        {
            get
            {
                if (SizeBytes <= 0)
                    return string.Empty;

                var mb = SizeBytes / (1024.0 * 1024.0);
                return mb >= 1024.0 ? $"{mb / 1024.0:0.0} GB" : $"{mb:0} MB";
            }
        }

        public string DurationLabel
        {
            get
            {
                if (DurationSeconds <= 0)
                    return string.Empty;

                var t = TimeSpan.FromSeconds(DurationSeconds);
                return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
            }
        }

        /// <summary>
        /// Short badges for the row: stereo/VR layout from the file name,
        /// sidecar subtitles, and a stored resume position. Deliberately
        /// cheap - no container probing on every list rebuild.
        /// </summary>
        public string BadgeLabel
        {
            get
            {
                var parts = new List<string>();

                if (IsImage)
                    parts.Add("IMAGE");

                if (!IsImage && !IsVault && MediaLibrary.IsAudioPath(Path))
                    parts.Add("AUDIO");

                if (IsVault)
                    parts.Add(VaultLocked ? "LOCKED" : "A180");

                // 3D/VR layout detection was too unreliable from file names
                // alone, so no 3D badge; projection is chosen in Picture/VR
                // and auto-detected separately at playback.
                if (SubtitleParser.HasSidecar(Path))
                    parts.Add("SUB");

                if (AppState.TryGetResumeFor(Path, SizeBytes, out var resume))
                    parts.Add("RESUME");

                return string.Join(" ", parts);
            }
        }
    }

    public static class MediaLibrary
    {
        private static readonly string[] VideoExtensions =
        {
            ".mp4", ".mkv", ".webm", ".mov", ".avi", ".m4v", ".3gp", ".ts",
            ".m2ts", ".mts", ".mpg", ".mpeg", ".ogv", ".iso",

            // Audio-only files share the same browser and player. Unity's
            // Android VideoPlayer is backed by ExoPlayer, which prepares the
            // audio track without a picture; the frame simply stays black.
            ".mp3", ".m4a", ".m4b", ".aac", ".flac", ".wav", ".ogg", ".oga",
            ".opus", ".wma", ".aif", ".aiff", ".ape", ".alac", ".mka"
        };

        private static readonly string[] ImageExtensions =
        {
            ".jpg", ".jpeg", ".jfif", ".png", ".webp", ".bmp", ".gif"
        };

        // Files with these extensions have no picture. Unity's Android player
        // (ExoPlayer) still prepares the audio track, so they play as sound
        // with a black frame; the browser marks them with an AUDIO badge.
        private static readonly string[] AudioExtensions =
        {
            ".mp3", ".m4a", ".m4b", ".aac", ".flac", ".wav", ".ogg", ".oga",
            ".opus", ".wma", ".aif", ".aiff", ".ape", ".alac", ".mka"
        };

        public static bool IsImagePath(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Plain-text documents the built-in text viewer can open.</summary>
        private static readonly string[] TextExtensions = { ".txt", ".md", ".markdown", ".log" };

        public static bool IsTextPath(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   TextExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Video, still image or text extension the browser can show.</summary>
        public static bool IsListedMediaPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var ext = Path.GetExtension(path);
            return ImageExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) ||
                   VideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) ||
                   TextExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
        }

        public static bool IsAudioPath(string path)
        {
            return !string.IsNullOrEmpty(path) &&
                   AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }

        private const string ReadMediaVideo = "android.permission.READ_MEDIA_VIDEO";
        private const string ReadMediaImages = "android.permission.READ_MEDIA_IMAGES";
        private const string ReadMediaAudio = "android.permission.READ_MEDIA_AUDIO";
        private const string ReadExternalStorage = "android.permission.READ_EXTERNAL_STORAGE";

        public static void RequestPermissions()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                // Android 13+ uses the granular media permission; the legacy
                // one is only declared with maxSdkVersion=32. Asking for the
                // wrong one pops a useless dialog that steals focus.
                if (GetSdkInt() >= 33)
                {
                    if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(ReadMediaVideo))
                        UnityEngine.Android.Permission.RequestUserPermission(ReadMediaVideo);

                    if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(ReadMediaImages))
                        UnityEngine.Android.Permission.RequestUserPermission(ReadMediaImages);

                    if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(ReadMediaAudio))
                        UnityEngine.Android.Permission.RequestUserPermission(ReadMediaAudio);
                }
                else if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(ReadExternalStorage))
                {
                    UnityEngine.Android.Permission.RequestUserPermission(ReadExternalStorage);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"MediaLibrary: permission request failed: {ex.Message}");
            }
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static int GetSdkInt()
        {
            using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                return version.GetStatic<int>("SDK_INT");
        }
#endif

        public static List<MediaItem> Scan()
        {
            var results = new List<MediaItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

#if UNITY_ANDROID && !UNITY_EDITOR
            ScanMediaStore(results, seen);
#endif
            ScanFolders(results, seen);

            return results
                .OrderByDescending(item => item.SizeBytes)
                .Take(48)
                .ToList();
        }

        public static string RootPath
        {
            get
            {
                if (Application.platform == RuntimePlatform.Android)
                {
                    // /sdcard is the same tree as /storage/emulated/0 but the
                    // latter survives on devices that hide the symlink.
                    return Directory.Exists("/storage/emulated/0") ? "/storage/emulated/0" : "/sdcard";
                }

                var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                return Directory.Exists(videos) ? videos : Application.persistentDataPath;
            }
        }

        /// <summary>
        /// True when the directory can actually be enumerated, not merely when
        /// it exists. A removable volume stays visible to StorageManager while
        /// a listing may still throw, so this separates "empty drive" from
        /// "drive we are not allowed to read".
        /// </summary>
        public static bool CanListDirectory(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            try
            {
                using (var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator())
                {
                    entries.MoveNext();   // touches the filesystem; throws when denied
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Sub-folders of a directory, alphabetically, hidden and system ones removed.</summary>
        public static List<string> ListDirectories(string path)
        {
            var result = new List<string>();

            if (string.IsNullOrEmpty(path))
                return result;

            try
            {
                foreach (var dir in Directory.GetDirectories(path))
                {
                    var name = Path.GetFileName(dir);

                    if (string.IsNullOrEmpty(name) || name.StartsWith(".", StringComparison.Ordinal))
                        continue;

                    result.Add(EncodingDetector.FixGarbledName(dir));
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"MediaLibrary: cannot list '{path}': {ex.Message}");
            }

            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        /// <summary>Playable videos and still images directly inside a directory, alphabetically.</summary>
        public static List<MediaItem> ListVideos(string path)
        {
            var result = new List<MediaItem>();

            if (string.IsNullOrEmpty(path))
                return result;

            try
            {
                foreach (var file in Directory.GetFiles(path))
                {
                    var extension = Path.GetExtension(file);
                    var image = ImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
                    var text = IsTextPath(file);

                    if (!image && !text && !VideoExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                        continue;

                    result.Add(new MediaItem
                    {
                        Path = file,
                        // Open by the real path; fix only what is displayed.
                        DisplayName = EncodingDetector.FixGarbledName(Path.GetFileNameWithoutExtension(file)),
                        SizeBytes = SafeSize(file),
                        IsImage = image,
                        IsText = text,
                        // After a first playback the duration is remembered in
                        // the progress entry, so the browser can show it even
                        // when the folder scan (not MediaStore) found the file.
                        DurationSeconds = image ? 0.0 : AppState.GetProgressDuration(file)
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"MediaLibrary: cannot list videos in '{path}': {ex.Message}");
            }

            // Vault files are not videos by extension, so they are added after
            // the normal scan. A locked entry shows a short random tag instead
            // of the real name; entering its code swaps in the real one.
            try
            {
                foreach (var entry in VaultSession.List(path))
                {
                    var locked = entry.Locked;
                    var realName = locked
                        ? "Locked " + ShortTag(Path.GetFileNameWithoutExtension(entry.Path))
                        : Path.GetFileNameWithoutExtension(entry.Name);

                    var extension = locked ? string.Empty : Path.GetExtension(entry.Name);

                    result.Add(new MediaItem
                    {
                        Path = entry.Path,
                        DisplayName = realName,
                        SizeBytes = entry.SizeBytes,
                        IsVault = true,
                        VaultLocked = locked,
                        IsImage = !locked &&
                                  ImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase),
                        IsAudio = !locked && !ImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) &&
                                  MediaLibrary.IsAudioPath(entry.Name),
                        DurationSeconds = locked ? 0.0 : AppState.GetProgressDuration(entry.Path)
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"MediaLibrary: cannot list vault files in '{path}': {ex.Message}");
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private static string ShortTag(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "file";

            return name.Length <= 4 ? name.ToLowerInvariant() : name.Substring(0, 4).ToLowerInvariant();
        }

        public static string ParentOf(string path)
        {
            try
            {
                var parent = Directory.GetParent(path);
                return parent != null ? parent.FullName : path;
            }
            catch
            {
                return path;
            }
        }

        /// <summary>
        /// True when the path is the shared-storage root or lives inside it.
        /// /sdcard and /storage/emulated/0 are the same tree, so both aliases
        /// count. Used to stop the browser from climbing into /storage/...
        /// where the folder list is empty and "Up" can no longer recover.
        /// </summary>
        public static bool IsInsideStorage(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            var target = path.Replace('\\', '/').TrimEnd('/');

            foreach (var root in StorageRoots())
            {
                var rootPath = (root ?? string.Empty).Replace('\\', '/').TrimEnd('/');

                if (rootPath.Length == 0)
                    continue;

                if (string.Equals(target, rootPath, StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith(rootPath + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static IEnumerable<string> StorageRoots()
        {
            yield return RootPath;

            if (Application.platform == RuntimePlatform.Android)
            {
                yield return "/sdcard";
                yield return "/storage/emulated/0";
            }

            foreach (var root in ExternalStorageRoots())
                yield return root;
        }

        /// <summary>
        /// Mounted removable volumes (USB flash / external disk), without the
        /// built-in emulated shared storage. Best effort across Quest / Android:
        /// StorageManager volumes first, readable /storage + /mnt/media_rw scan,
        /// and conventional OTG mount points as fallback.
        /// </summary>
        public static List<string> ExternalStorageRoots()
        {
            var result = new List<string>();
            if (Application.platform != RuntimePlatform.Android) return result;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            seen.Add(NormalizeRoot(RootPath));
            seen.Add(NormalizeRoot("/sdcard"));
            seen.Add(NormalizeRoot("/storage/emulated/0"));

            AddAndroidRemovableVolumes(result, seen);
            AddDirectoryChildren(result, seen, "/storage", skipBuiltIn: true);
            AddDirectoryChildren(result, seen, "/mnt/media_rw", skipBuiltIn: true);
            AddDirectoryChildren(result, seen, "/mnt/usb", skipBuiltIn: false);
            AddDirectoryChildren(result, seen, "/mnt/usb_storage", skipBuiltIn: false);
            AddDirectoryChildren(result, seen, "/mnt/usbotg", skipBuiltIn: false);
            AddDirectoryChildren(result, seen, "/mnt/external", skipBuiltIn: false);
            AddDirectoryChildren(result, seen, "/mnt/extSdCard", skipBuiltIn: false);

            var rootNorm = NormalizeRoot(RootPath);
            result.RemoveAll(path => string.Equals(NormalizeRoot(path), rootNorm, StringComparison.OrdinalIgnoreCase));
            result.RemoveAll(path => string.Equals(NormalizeRoot(path), "/storage/emulated/0", StringComparison.OrdinalIgnoreCase));
            result.RemoveAll(path => string.Equals(NormalizeRoot(path), "/sdcard", StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private static void AddAndroidRemovableVolumes(List<string> result, HashSet<string> seen)
        {
#if UNITY_ANDROID
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    if (activity == null) return;
                    using (var storage = activity.Call<AndroidJavaObject>("getSystemService", "storage"))
                    {
                        if (storage == null) return;
                        var volumes = storage.Call<AndroidJavaObject>("getStorageVolumes");
                        if (volumes == null) return;
                        try
                        {
                            var count = volumes.Call<int>("size");
                            for (var i = 0; i < count; i++)
                            {
                                var volume = volumes.Call<AndroidJavaObject>("get", i);
                                if (volume == null) continue;
                                try
                                {
                                    bool removable;
                                    try { removable = volume.Call<bool>("isRemovable"); }
                                    catch { removable = true; }
                                    if (!removable) continue;

                                    string state = "";
                                    try { state = volume.Call<string>("getState") ?? ""; } catch { }
                                    if (state.Length > 0 && !string.Equals(state, "mounted", StringComparison.OrdinalIgnoreCase))
                                        continue;

                                    var directory = volume.Call<AndroidJavaObject>("getDirectory");
                                    if (directory != null)
                                    {
                                        try
                                        {
                                            var path = directory.Call<string>("getAbsolutePath");
                                            if (!string.IsNullOrEmpty(path)) AddExternalRoot(result, seen, path);
                                        }
                                        finally { directory.Dispose(); }
                                    }
                                    else
                                    {
                                        string uuid = "";
                                        try { uuid = volume.Call<string>("getUuid") ?? ""; } catch { }
                                        if (!string.IsNullOrEmpty(uuid))
                                            AddExternalRoot(result, seen, "/storage/" + uuid);
                                    }
                                }
                                finally { volume.Dispose(); }
                            }
                        }
                        finally { volumes.Dispose(); }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("MediaLibrary: StorageManager USB scan failed: " + ex.Message);
            }
#endif
        }

        private static void AddDirectoryChildren(List<string> result, HashSet<string> seen,
            string parent, bool skipBuiltIn)
        {
            try
            {
                if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) return;
                foreach (var directory in Directory.GetDirectories(parent))
                {
                    var name = Path.GetFileName(directory.TrimEnd('/', '\\'));
                    if (string.IsNullOrEmpty(name)) continue;
                    if (skipBuiltIn &&
                        (string.Equals(name, "emulated", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(name, "self", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(name, "sdcard", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    AddExternalRoot(result, seen, directory);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("MediaLibrary: USB directory scan failed in '" + parent + "': " + ex.Message);
            }
        }

        private static void AddExternalRoot(List<string> result, HashSet<string> seen, string path)
        {
            var normalized = NormalizeRoot(path);
            if (normalized.Length == 0 || !seen.Add(normalized)) return;
            result.Add(normalized);
        }

        private static string NormalizeRoot(string path)
        {
            return (path ?? "").Replace('\\', '/').TrimEnd('/');
        }

        /// <summary>True when the path is an external volume root itself (not a folder inside it).</summary>
        public static bool IsExternalRoot(string path)
        {
            var match = NormalizeRoot(path);
            if (match.Length == 0) return false;
            foreach (var root in ExternalStorageRoots())
            {
                if (string.Equals(NormalizeRoot(root), match, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>True when the path is a mounted external USB volume root or lives inside one.</summary>
        public static bool IsExternalRootPath(string path)
        {
            var match = NormalizeRoot(path);
            if (match.Length == 0) return false;
            foreach (var root in ExternalStorageRoots())
            {
                var rootPath = NormalizeRoot(root);
                if (rootPath.Length == 0) continue;
                if (string.Equals(rootPath, match, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (match.Length > rootPath.Length &&
                    match.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase) &&
                    match[rootPath.Length] == '/')
                    return true;
            }
            return false;
        }

        private static void ScanFolders(List<MediaItem> results, HashSet<string> seen)
        {
            var roots = new List<string>
            {
                Application.persistentDataPath,
                Path.Combine(Application.persistentDataPath, "Videos")
            };

            if (Application.platform == RuntimePlatform.Android)
            {
                roots.Add("/sdcard/Movies");
                roots.Add("/sdcard/Download");
                roots.Add("/sdcard/DCIM");
                roots.Add("/storage/emulated/0/Movies");
                roots.Add("/storage/emulated/0/Download");
                roots.Add("/storage/emulated/0/DCIM");
            }
            else
            {
                roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
                roots.Add(Application.streamingAssetsPath);
            }

            foreach (var root in roots)
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                    continue;

                try
                {
                    foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
                    {
                        var ext = Path.GetExtension(file);
                        if (!VideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                            continue;

                        if (!seen.Add(file))
                            continue;

                        results.Add(new MediaItem
                        {
                            Path = file,
                            DisplayName = Path.GetFileNameWithoutExtension(file),
                            SizeBytes = SafeSize(file)
                        });
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"MediaLibrary: cannot scan '{root}': {ex.Message}");
                }
            }
        }

        private static long SafeSize(string path)
        {
            try
            {
                return new FileInfo(path).Length;
            }
            catch
            {
                return 0;
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static void ScanMediaStore(List<MediaItem> results, HashSet<string> seen)
        {
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var resolver = activity.Call<AndroidJavaObject>("getContentResolver"))
                using (var media = new AndroidJavaClass("android.provider.MediaStore$Video$Media"))
                using (var uri = media.GetStatic<AndroidJavaObject>("EXTERNAL_CONTENT_URI"))
                {
                    var projection = new[] { "_data", "_display_name", "duration", "_size" };

                    using (var cursor = resolver.Call<AndroidJavaObject>(
                               "query", uri, projection, (string)null, (string[])null, "date_added DESC"))
                    {
                        if (cursor == null)
                            return;

                        var dataIdx = cursor.Call<int>("getColumnIndex", "_data");
                        var nameIdx = cursor.Call<int>("getColumnIndex", "_display_name");
                        var durationIdx = cursor.Call<int>("getColumnIndex", "duration");
                        var sizeIdx = cursor.Call<int>("getColumnIndex", "_size");

                        if (dataIdx < 0)
                            return;

                        while (cursor.Call<bool>("moveToNext"))
                        {
                            var path = cursor.Call<string>("getString", dataIdx);
                            if (string.IsNullOrEmpty(path) || !seen.Add(path))
                                continue;

                            var name = nameIdx >= 0 ? cursor.Call<string>("getString", nameIdx) : Path.GetFileName(path);
                            var duration = durationIdx >= 0 ? cursor.Call<long>("getLong", durationIdx) / 1000.0 : 0.0;
                            var size = sizeIdx >= 0 ? cursor.Call<long>("getLong", sizeIdx) : 0L;

                            results.Add(new MediaItem
                            {
                                Path = path,
                                DisplayName = string.IsNullOrEmpty(name) ? Path.GetFileNameWithoutExtension(path) : Path.GetFileNameWithoutExtension(name),
                                DurationSeconds = duration,
                                SizeBytes = size
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"MediaLibrary: MediaStore query failed: {ex.Message}");
            }
        }
#endif
    }
}
