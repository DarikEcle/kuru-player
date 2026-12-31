using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Android system clipboard access for plain text. JNI calls stay on the
    /// UI thread (every caller is a button handler); failures degrade to a
    /// warning and an empty result instead of breaking the text viewer.
    /// </summary>
    public static class ClipboardBridge
    {
        public static string GetText()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var clipboard = activity.Call<AndroidJavaObject>("getSystemService", "clipboard"))
                {
                    if (clipboard == null || !clipboard.Call<bool>("hasPrimaryClip"))
                        return null;

                    using (var clip = clipboard.Call<AndroidJavaObject>("getPrimaryClip"))
                    using (var item = clip.Call<AndroidJavaObject>("getItemAt", 0))
                    using (var text = item.Call<AndroidJavaObject>("getText"))
                    {
                        return text?.Call<string>("toString");
                    }
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Clipboard read failed: " + ex.Message);
            }
#endif
            return null;
        }

        public static void SetText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var clipboard = activity.Call<AndroidJavaObject>("getSystemService", "clipboard"))
                using (var clipDataClass = new AndroidJavaClass("android.content.ClipData"))
                using (var clip = clipDataClass.CallStatic<AndroidJavaObject>("newPlainText", "KuruPlayer", text))
                {
                    clipboard.Call("setPrimaryClip", clip);
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("[KuruPlayer] Clipboard write failed: " + ex.Message);
            }
#endif
        }
    }
}
