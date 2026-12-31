using System;
using System.Collections;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace KuruPlayer
{
    /// <summary>
    /// About -> Updates page: queries GitHub Releases of kuru-player, shows the
    /// latest release and downloads its APK into the headset's Download folder
    /// (no automatic install). Everything runs from explicit button presses /
    /// opening the page; no background update service.
    /// </summary>
    public sealed partial class AppUI
    {
        private const string GitHubReleasesUrl =
            "https://api.github.com/repos/DarikEcle/kuru-player/releases?per_page=10";
        private const string GitHubRepoLabel = "github.com/DarikEcle/kuru-player";

        [Serializable]
        private sealed class GitHubReleaseList
        {
            public GitHubRelease[] items;
        }

        [Serializable]
        private sealed class GitHubRelease
        {
            public string tag_name;
            public string name;
            public string html_url;
            public string published_at;
            public bool draft;
            public bool prerelease;
            public GitHubAsset[] assets;
        }

        [Serializable]
        private sealed class GitHubAsset
        {
            public string name;
            public string browser_download_url;
            public long size;
        }

        private GameObject _aboutUpdates;
        private TextMeshProUGUI _aboutUpdateStatus;
        private Button _updateCheckButton;
        private Button _updateDownloadButton;
        private TextMeshProUGUI _updateCheckLabel;
        private TextMeshProUGUI _updateDownloadLabel;

        private bool _updateCheckRunning;
        private bool _updateChecked;
        private bool _updateDownloading;
        private string _updateAssetName = "";
        private string _updateAssetUrl = "";
        private string _updateLatestTag = "";
        private float _updateLastProgress = -1f;

        private void BuildAboutUpdatesPage(RectTransform panel)
        {
            var go = new GameObject("AboutUpdates", typeof(RectTransform));
            go.transform.SetParent(panel, false);
            var page = (RectTransform)go.transform;
            Stretch(page);
            _aboutUpdates = go;

            var title = CreateText(page, "UpdatesTitle", "UPDATES", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 300f, 34f);

            CreateButton(page, "UpdatesBack", "< Back", 390f, 14f, 110f, 30f,
                () => ShowAboutUpdates(false), RowFill, 14f);

            CreateGradientBar(page, "UpdatesGlow", 20f, 50f, 480f, 2f);

            var repo = CreateText(page, "UpdatesRepo",
                "GitHub repository: " + GitHubRepoLabel, 13f,
                TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(repo.rectTransform, 20f, 62f, 480f, 22f);

            _aboutUpdateStatus = CreateText(page, "UpdatesStatus",
                "Checking for updates...", 14f, TextAlignmentOptions.TopLeft, TextMain);
            _aboutUpdateStatus.textWrappingMode = TextWrappingModes.Normal;
            _aboutUpdateStatus.overflowMode = TextOverflowModes.Overflow;
            PlaceTopLeft(_aboutUpdateStatus.rectTransform, 20f, 98f, 480f, 370f);

            _updateCheckButton = CreateButton(page, "UpdatesCheckBtn", "Check for updates",
                20f, 500f, 230f, 42f, OnCheckUpdatesPressed, RowFill, 14.5f);
            _updateCheckLabel = _updateCheckButton.GetComponentInChildren<TextMeshProUGUI>();

            _updateDownloadButton = CreateButton(page, "UpdatesDownloadBtn", "Download APK",
                270f, 500f, 230f, 42f, OnDownloadUpdatePressed, RowFill, 14.5f);
            _updateDownloadLabel = _updateDownloadButton.GetComponentInChildren<TextMeshProUGUI>();

            var note = CreateText(page, "UpdatesNote",
                "The APK is saved to the headset's Download folder (Storage → Download). " +
                "Nothing is installed automatically — open the file from a file manager when ready.",
                12f, TextAlignmentOptions.TopLeft, Dim);
            note.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(note.rectTransform, 20f, 560f, 480f, 56f);

            var footer = CreateText(page, "UpdatesFooter",
                "Update checks only contact GitHub when you open this page or press Check for updates.",
                10.5f, TextAlignmentOptions.TopLeft, Dim);
            footer.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(footer.rectTransform, 20f, 640f, 480f, 32f);

            go.SetActive(false);
            RefreshUpdateControls();
        }

        private void ShowAboutUpdates(bool open)
        {
            if (_aboutMain == null || _aboutUpdates == null)
                return;

            _aboutMain.SetActive(!open);
            if (_aboutLicenses != null)
                _aboutLicenses.SetActive(false);
            _aboutUpdates.SetActive(open);

            if (open)
            {
                StopAboutLogoAnimation();
                RefreshUpdateControls();
                if (!_updateChecked && !_updateCheckRunning)
                    StartCoroutine(CheckForUpdatesRoutine());
            }
            else if (_aboutPanel != null && _aboutPanel.activeInHierarchy)
            {
                StartAboutLogoAnimation();
            }
        }

        private void OnCheckUpdatesPressed()
        {
            if (!_updateCheckRunning && !_updateDownloading)
                StartCoroutine(CheckForUpdatesRoutine());
        }

        private void OnDownloadUpdatePressed()
        {
            if (!_updateCheckRunning && !_updateDownloading && !string.IsNullOrEmpty(_updateAssetUrl))
                StartCoroutine(DownloadUpdateRoutine());
        }

        private void RefreshUpdateControls()
        {
            if (_updateCheckButton != null)
                _updateCheckButton.interactable = !_updateCheckRunning && !_updateDownloading;
            if (_updateDownloadButton != null)
                _updateDownloadButton.interactable = !_updateCheckRunning && !_updateDownloading &&
                                                    !string.IsNullOrEmpty(_updateAssetUrl);

            if (_updateCheckLabel != null)
            {
                _updateCheckLabel.text = _updateCheckRunning ? "Checking..." : "Check for updates";
                _updateCheckLabel.color = _updateCheckButton != null && _updateCheckButton.interactable
                    ? TextMain : TextDim;
            }
            if (_updateDownloadLabel != null)
            {
                _updateDownloadLabel.text = _updateDownloading ? "Downloading..." : "Download APK";
                _updateDownloadLabel.color = _updateDownloadButton != null && _updateDownloadButton.interactable
                    ? TextMain : TextDim;
            }
        }

        private void SetUpdateStatus(string status)
        {
            if (_aboutUpdateStatus != null)
                _aboutUpdateStatus.text = status ?? "";
        }

        private IEnumerator CheckForUpdatesRoutine()
        {
            if (_updateCheckRunning || _updateDownloading)
                yield break;

            _updateCheckRunning = true;
            RefreshUpdateControls();
            SetUpdateStatus("Checking GitHub for the latest release...");

            GitHubRelease[] releases = null;
            string error = null;
            using (var request = UnityWebRequest.Get(GitHubReleasesUrl))
            {
                request.SetRequestHeader("User-Agent", "KuruPlayer/" + Application.version);
                request.SetRequestHeader("Accept", "application/vnd.github+json");
                request.timeout = 20;
                yield return request.SendWebRequest();

                if (request.responseCode == 404)
                {
                    error = "404";
                }
                else if (request.result != UnityWebRequest.Result.Success)
                {
                    error = "HTTP " + request.responseCode + ": " + request.error;
                }
                else
                {
                    try
                    {
                        var wrapped = "{\"items\":" + request.downloadHandler.text + "}";
                        var parsed = JsonUtility.FromJson<GitHubReleaseList>(wrapped);
                        releases = parsed != null ? parsed.items : null;
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                    }
                }
            }

            _updateCheckRunning = false;
            _updateChecked = true;
            _updateAssetName = "";
            _updateAssetUrl = "";
            _updateLatestTag = "";

            if (error == "404")
            {
                SetUpdateStatus("GitHub repository found, but it has no published releases yet.\n\n" +
                                GitHubRepoLabel);
                RefreshUpdateControls();
                yield break;
            }

            if (!string.IsNullOrEmpty(error))
            {
                SetUpdateStatus("Could not check for updates.\n" + error + "\n\n" +
                                "Check the internet connection and try again.\n" + GitHubRepoLabel);
                RefreshUpdateControls();
                yield break;
            }

            GitHubRelease latest = null;
            if (releases != null)
            {
                foreach (var release in releases)
                {
                    if (release != null && !release.draft)
                    {
                        latest = release;
                        break;
                    }
                }
            }

            if (latest == null)
            {
                SetUpdateStatus("No releases published yet.\n\n" + GitHubRepoLabel);
                RefreshUpdateControls();
                yield break;
            }

            _updateLatestTag = string.IsNullOrWhiteSpace(latest.tag_name)
                ? (latest.name ?? "release") : latest.tag_name;

            GitHubAsset apk = null;
            if (latest.assets != null)
            {
                foreach (var asset in latest.assets)
                {
                    if (asset == null || string.IsNullOrEmpty(asset.name) ||
                        string.IsNullOrEmpty(asset.browser_download_url))
                        continue;
                    if (!asset.name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                        continue;

                    apk = asset;
                    if (asset.name.IndexOf("Kuru", StringComparison.OrdinalIgnoreCase) >= 0)
                        break;
                }
            }

            if (apk != null)
            {
                _updateAssetName = apk.name;
                _updateAssetUrl = apk.browser_download_url;
            }

            var installedVersion = Application.version ?? "";
            var latestVersion = _updateLatestTag.TrimStart('v', 'V');
            var sameVersion = !string.IsNullOrEmpty(installedVersion) &&
                              string.Equals(latestVersion, installedVersion, StringComparison.OrdinalIgnoreCase);

            var text = "Installed: " + BuildTag +
                       (string.IsNullOrEmpty(installedVersion) ? "" : "  ·  v" + installedVersion) + "\n" +
                       "Latest release: " + _updateLatestTag +
                       (latest.prerelease ? "  (pre-release)" : "") + "\n" +
                       (sameVersion ? "You are on the latest release." : "An update is available.") + "\n\n";

            if (apk != null)
            {
                var sizeText = apk.size > 0
                    ? "  ·  " + (apk.size / (1024f * 1024f)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB"
                    : "";
                text += "APK: " + apk.name + sizeText + "\n" +
                        "Press Download APK to save it to the Download folder.";
            }
            else
            {
                text += "This release has no APK file attached yet.";
            }

            if (!string.IsNullOrEmpty(latest.html_url))
                text += "\n\n" + latest.html_url;

            SetUpdateStatus(text);
            RefreshUpdateControls();
        }

        private IEnumerator DownloadUpdateRoutine()
        {
            if (_updateDownloading || _updateCheckRunning || string.IsNullOrEmpty(_updateAssetUrl))
                yield break;

            var assetName = SafeApkName(_updateAssetName);
            var tempPath = Path.Combine(Application.persistentDataPath, "update-download.apk");
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch { }

            _updateDownloading = true;
            _updateLastProgress = -1f;
            RefreshUpdateControls();
            SetUpdateStatus("Downloading " + assetName + "...\n0%");

            var failed = false;
            using (var request = UnityWebRequest.Get(_updateAssetUrl))
            {
                request.SetRequestHeader("User-Agent", "KuruPlayer/" + Application.version);
                request.downloadHandler = new DownloadHandlerFile(tempPath);
                request.timeout = 600;
                request.SendWebRequest();

                while (!request.isDone)
                {
                    var progress = Mathf.Clamp01(request.downloadProgress);
                    if (progress - _updateLastProgress >= 0.01f || progress >= 1f)
                    {
                        _updateLastProgress = progress;
                        SetUpdateStatus("Downloading " + assetName + "...\n" +
                                        Mathf.RoundToInt(progress * 100f) + "%");
                    }
                    yield return null;
                }

                if (request.result != UnityWebRequest.Result.Success)
                {
                    failed = true;
                    _updateDownloading = false;
                    RefreshUpdateControls();
                    SetUpdateStatus("Download failed.\n" + request.error + "\n\n" +
                                    "Check the internet connection and try again.");
                }
            }

            if (failed)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                yield break;
            }

            SetUpdateStatus("Saving " + assetName + " to the Download folder...");
            var saved = SaveApkToDownloads(tempPath, assetName);
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }

            _updateDownloading = false;
            RefreshUpdateControls();

            if (!string.IsNullOrEmpty(saved) && saved.StartsWith("OK:", StringComparison.Ordinal))
            {
                SetUpdateStatus("Saved to the Download folder:\n" + assetName + "\n\n" +
                                "Open it from the headset's file manager when you are ready to install. " +
                                "Nothing was installed automatically.");
            }
            else
            {
                SetUpdateStatus("Downloaded, but saving to the Download folder failed.\n" +
                                (string.IsNullOrEmpty(saved) ? "Unknown error" : saved));
            }
        }

        private static string SafeApkName(string raw)
        {
            var name = Path.GetFileName((raw ?? "").Trim());
            if (string.IsNullOrEmpty(name))
                name = "Kuru-update.apk";
            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            if (!name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                name += ".apk";
            return name;
        }

        private static string SaveApkToDownloads(string sourcePath, string displayName)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var bridge = new AndroidJavaClass("AmbientDownloads"))
                {
                    return bridge.CallStatic<string>("saveToDownloads", activity, sourcePath,
                        displayName, "application/vnd.android.package-archive") ?? "";
                }
            }
            catch (Exception ex)
            {
                return "ERROR:" + ex.Message;
            }
#else
            try
            {
                var dir = Path.Combine(Application.persistentDataPath, "Download");
                Directory.CreateDirectory(dir);
                var dest = Path.Combine(dir, displayName);
                File.Copy(sourcePath, dest, true);
                return "OK:" + dest;
            }
            catch (Exception ex)
            {
                return "ERROR:" + ex.Message;
            }
#endif
        }
    }
}
