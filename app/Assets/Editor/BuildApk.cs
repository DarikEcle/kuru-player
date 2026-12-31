using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace KuruPlayer.EditorTools
{
    public static class BuildApk
    {
        [MenuItem("KuruPlayer/Build APK")]
        public static void Build()
        {
            ProjectSetup.Configure();

            var outputDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, "../Builds"));
            Directory.CreateDirectory(outputDirectory);

            var version = string.IsNullOrEmpty(PlayerSettings.bundleVersion)
                ? "Kuru"
                : "Kuru-v" + PlayerSettings.bundleVersion;
            var apkPath = Path.Combine(outputDirectory, version + ".apk");

            var options = new BuildPlayerOptions
            {
                scenes = new[] { ProjectSetup.ScenePath },
                locationPathName = apkPath,
                target = BuildTarget.Android,
                options = BuildOptions.None
            };

            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;

            Debug.Log(
                $"[KuruPlayer] Build {summary.result}: {summary.totalSize / (1024f * 1024f):0.0} MB, " +
                $"errors {summary.totalErrors}, output {apkPath}, version {PlayerSettings.bundleVersion}, " +
                $"versionCode {PlayerSettings.Android.bundleVersionCode}");

            if (Application.isBatchMode)
                EditorApplication.Exit(summary.result == BuildResult.Succeeded ? 0 : 1);
        }
    }
}
