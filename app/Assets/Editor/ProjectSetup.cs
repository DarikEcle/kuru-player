using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace KuruPlayer.EditorTools
{
    public static class ProjectSetup
    {
        public const string ScenePath = "Assets/KuruPlayer/Scenes/Main.unity";
        private const string AppIconPath = "Assets/KuruPlayer/Resources/Icon/app_icon.png";
        private const string AdaptiveBackgroundPath = "Assets/KuruPlayer/Launcher/adaptive_background.png";
        private const string AdaptiveForegroundPath = "Assets/KuruPlayer/Launcher/adaptive_foreground.png";

        [MenuItem("KuruPlayer/Configure Project")]
        public static void Configure()
        {
            EnsureScene();
            ConfigurePlayer();
            ConfigureIcons();
            ConfigureInput();
            ConfigureQuality();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log("[KuruPlayer] Project configured: Android / IL2CPP / ARM64 / OpenGL ES 3.");
        }

        private static void EnsureScene()
        {
            var directory = Path.GetDirectoryName(ScenePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            if (!File.Exists(ScenePath))
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

                var go = new GameObject("KuruPlayerApp");
                go.AddComponent<PlayerBootstrap>();

                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene, ScenePath);
                Debug.Log($"[KuruPlayer] Created scene {ScenePath}");
            }

            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        }

        private static void ConfigurePlayer()
        {
            PlayerSettings.companyName = "DarikEcle";
            PlayerSettings.productName = "Kürü";
            PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "com.kuruplayer.player");

            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;

            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel32;
            // Media3 1.7.1 AARs require compileSdk 35+. Unity uses the target
            // SDK as the compile SDK, and only android-36/37 are installed,
            // so target 36. minSdk stays 32 (Quest 2/3 system images).
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel36;
            // Never reset the version code: Android only accepts updates with
            // a code greater than or equal to the installed one.
            if (PlayerSettings.Android.bundleVersionCode < 1)
                PlayerSettings.Android.bundleVersionCode = 1;

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);

            // Media3 video needs GL_TEXTURE_EXTERNAL_OES, which only exists on
            // the GLES backend: Unity exposes the SurfaceTexture's native
            // texture name and the OES blit plugin can render it. Vulkan is
            // still a valid renderer for the rest of the app, but it cannot
            // share an OES texture with ExoPlayer, so Android is GLES3 only.
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[]
            {
                GraphicsDeviceType.OpenGLES3
            });

            // Sentis / the depth pipeline uses compute shaders. A plain ES3.0
            // context has none, so ask Unity for ES3.1 whenever the device
            // supports it (Quest does). Without this the GLES build can open
            // with depth silently disabled.
            try
            {
                var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
                if (assets != null && assets.Length > 0)
                {
                    var settings = new SerializedObject(assets[0]);
                    var es31 = settings.FindProperty("openGLRequireES31");
                    if (es31 != null && es31.intValue != 1)
                    {
                        es31.intValue = 1;
                        settings.ApplyModifiedProperties();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] ES3.1 requirement not applied: {ex.Message}");
            }

            // Passthrough support: real-world background + transparent
            // regions in videos; runtime toggle in Mods. Supported (not
            // Required) so non-passthrough use keeps working.
            try
            {
                var ovrConfig = OVRProjectConfig.CachedProjectConfig;

                if (ovrConfig != null)
                {
                    ovrConfig.insightPassthroughSupport = OVRProjectConfig.FeatureSupport.Supported;
                    OVRProjectConfig.CommitProjectConfig(ovrConfig);
                    Debug.Log("[KuruPlayer] OVR passthrough support enabled.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] passthrough project config not applied: {ex.Message}");
            }

            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            PlayerSettings.Android.forceInternetPermission = false;
            PlayerSettings.Android.forceSDCardPermission = false;
            PlayerSettings.Android.blitType = AndroidBlitType.Always;
            PlayerSettings.gpuSkinning = true;

            // No "Made with Unity" splash: the app should open straight into
            // the player. A Personal licence can force the logo back on, so
            // this is best-effort and never fails the build.
            try
            {
                PlayerSettings.SplashScreen.show = false;
                PlayerSettings.SplashScreen.showUnityLogo = false;
                PlayerSettings.SplashScreen.backgroundColor = Color.black;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] splash settings not applied: {ex.Message}");
            }

            EditorUserBuildSettings.androidBuildSystem = AndroidBuildSystem.Gradle;
            EditorUserBuildSettings.buildAppBundle = false;
        }

        /// <summary>
        /// Assigns the custom launcher icon through Unity 6's platform icon
        /// API. Writing res/ directly under Assets/Plugins/Android no longer
        /// works (legacy injection was removed), so the icons are set on the
        /// Android player settings and Unity generates the mipmap resources
        /// referenced by @mipmap/app_icon in AndroidManifest.xml.
        /// </summary>
        private static void ConfigureIcons()
        {
            var legacy = AssetDatabase.LoadAssetAtPath<Texture2D>(AppIconPath);
            var background = AssetDatabase.LoadAssetAtPath<Texture2D>(AdaptiveBackgroundPath);
            var foreground = AssetDatabase.LoadAssetAtPath<Texture2D>(AdaptiveForegroundPath);

            if (legacy == null || background == null || foreground == null)
            {
                Debug.LogWarning("[KuruPlayer] Launcher icon textures missing; keeping default icons.");
                return;
            }

            var target = NamedBuildTarget.Android;
            var kinds = PlayerSettings.GetSupportedIconKinds(target);

            foreach (var kind in kinds)
            {
                var icons = PlayerSettings.GetPlatformIcons(target, kind);
                if (icons == null || icons.Length == 0)
                    continue;

                // Adaptive icons carry two layers in Unity: Background (0) and
                // Foreground (1). Legacy/Round icons are a single flat layer.
                // Use maxLayerCount: layerCount reflects the textures that are
                // currently assigned (zero on a fresh project).
                var adaptive = kind.ToString().StartsWith("Adaptive") || icons[0].maxLayerCount >= 2;

                foreach (var icon in icons)
                {
                    if (adaptive)
                    {
                        icon.SetTexture(background, 0);
                        icon.SetTexture(foreground, 1);
                    }
                    else
                    {
                        icon.SetTexture(legacy, 0);
                    }
                }

                PlayerSettings.SetPlatformIcons(target, kind, icons);
            }

            Debug.Log("[KuruPlayer] Launcher icons configured (legacy + adaptive).");
        }

        private static void ConfigureInput()
        {
            // The UI and the editor rig use the legacy Input API. With
            // "Input System Package (New)" only, every Input.* call throws at
            // runtime, so force "Both".
            var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            if (assets == null || assets.Length == 0)
            {
                Debug.LogWarning("[KuruPlayer] ProjectSettings.asset not found; set Active Input Handling to Both manually.");
                return;
            }

            var settings = new SerializedObject(assets[0]);
            var property = settings.FindProperty("activeInputHandler");
            if (property != null && property.intValue != 2)
            {
                property.intValue = 2;
                settings.ApplyModifiedProperties();
                Debug.Log("[KuruPlayer] Active Input Handling set to Both.");
            }
        }

        private static void ConfigureQuality()
        {
            // Quality level 0 is the "Mobile" URP asset on Android.
            QualitySettings.SetQualityLevel(0, true);
        }
    }
}
