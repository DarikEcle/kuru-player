using UnityEngine;

namespace KuruPlayer
{
    public enum QualityPreset
    {
        Performance = 0,
        Balanced = 1,
        Depth = 2
    }

    /// <summary>
    /// How the ambient shell around the viewer is shaped.
    ///
    /// The video frame itself is always a flat, aspect-correct rectangle with
    /// 2D-to-3D from the depth network; this enum only selects the surrounding
    /// background sphere, i.e. the 180 "size and format" of the ambient light.
    /// </summary>
    public enum ProjectionMode
    {
        /// <summary>Blurred extension of the frame, 116 x 82 degrees.</summary>
        Flat = 0,

        /// <summary>Half sphere, 180 x 180 equirectangular mapping.</summary>
        Vr180Equirect = 1,

        /// <summary>Half sphere, 180 x 180 equidistant fisheye mapping.</summary>
        Vr180Fisheye = 2
    }

    /// <summary>
    /// How the video itself is projected when it is a VR clip. SBS = side by
    /// side, OU = over/under (top/bottom). Mono uses both eyes on the same
    /// image. Off keeps the normal flat cinema screen.
    /// </summary>
    public enum VrVideoMode
    {
        Off = 0,
        Mono180 = 1,
        Sbs180 = 2,
        OverUnder180 = 3,
        Mono360 = 4,
        Sbs360 = 5,
        OverUnder360 = 6,
        /// <summary>Flat cinema screen with side-by-side stereo halves.</summary>
        FlatSbs = 7,
        /// <summary>Flat cinema screen with top/bottom stereo halves.</summary>
        FlatOverUnder = 8
    }

    /// <summary>
    /// What is drawn on the Touch controllers. Purely a visual layer: input
    /// stays on the controllers (trigger/grip), no hand tracking is involved.
    /// </summary>
    public enum HandVisualMode
    {
        Off = 0,
        Mittens = 1,
        Claws = 2
    }

    public static class HandVisualNames
    {
        public static string Name(HandVisualMode mode) => mode switch
        {
            HandVisualMode.Mittens => "Mittens",
            HandVisualMode.Claws => "Claws",
            _ => "Off"
        };
    }

    /// <summary>
    /// Procedural music-reactive visualizer ("Path of the Warrior"): seven
    /// meditative scenes inspired by Castaneda's books plus Sound Wave, and
    /// Off. Used for audio tracks and, optionally, instead of the video picture.
    /// </summary>
    public enum AudioVisualMode
    {
        Off = 0,
        AssemblagePoint = 1,
        LuminousEgg = 2,
        Dreaming = 3,
        WindOfIntent = 4,
        SilentKnowledge = 5,
        Eagle = 6,
        FourDirections = 7,
        SoundWave = 8
    }

    /// <summary>Where the visualizer is drawn: square frame, round frame or 180 sphere.</summary>
    public enum AudioVisualShape
    {
        Square = 0,
        Circle = 1,
        Sphere180 = 2
    }

    /// <summary>Colour scheme: automatic per mode, warm (fire) or cold (water).</summary>
    public enum AudioVisualPalette
    {
        Auto = 0,
        Warm = 1,
        Cold = 2
    }

    public static class AudioVisualNames
    {
        public static string Name(AudioVisualMode mode) => mode switch
        {
            AudioVisualMode.AssemblagePoint => "Assemblage Point",
            AudioVisualMode.LuminousEgg => "Luminous Egg",
            AudioVisualMode.Dreaming => "Dreaming",
            AudioVisualMode.WindOfIntent => "Wind of Intent",
            AudioVisualMode.SilentKnowledge => "Silent Knowledge",
            AudioVisualMode.Eagle => "The Eagle",
            AudioVisualMode.FourDirections => "Four Directions",
            AudioVisualMode.SoundWave => "Sound Wave",
            _ => "Off"
        };

        public static string ShapeName(AudioVisualShape shape) => shape switch
        {
            AudioVisualShape.Circle => "Circle",
            AudioVisualShape.Sphere180 => "180° sphere",
            _ => "Square"
        };

        public static string PaletteName(AudioVisualPalette palette) => palette switch
        {
            AudioVisualPalette.Warm => "Warm",
            AudioVisualPalette.Cold => "Cold",
            _ => "Auto"
        };

        /// <summary>Short description shown in the visualizer window.</summary>
        public static string Hint(AudioVisualMode mode) => mode switch
        {
            AudioVisualMode.AssemblagePoint =>
                "Assemblage Point — an endless golden light tunnel: you fly forward through lattice rings " +
                "toward a white-gold vanishing point. Music changes colour, rotation and dust; the flow never stops.",
            AudioVisualMode.LuminousEgg =>
                "Luminous Egg — a living cocoon: braided light threads, thin bands sliding pole to pole, " +
                "orbiting sparks and a breathing shell around a dark core. Lows pulse it, mids weave it, highs whiten it.",
            AudioVisualMode.Dreaming =>
                "Dreaming — a flat, transparent red-violet ripple across the whole frame: crossing wave crests, " +
                "chaotic shimmer and glass-like emptiness. Sound drives the interference pattern.",
            AudioVisualMode.WindOfIntent =>
                "Wind of Intent — you fly through thin white wind streaks and blue current sheets; " +
                "every streak streams past continuously. Highs and beats add more light and white flashes.",
            AudioVisualMode.SilentKnowledge =>
                "Silent Knowledge — near darkness, one thin line of the world, frequent glints and larger " +
                "splashes along it, plus slow waves of light. Breathes on a five-second cycle.",
            AudioVisualMode.Eagle =>
                "The Eagle — a black hole with a bright photon ring and lensed arcs, surrounded by a dark " +
                "starfield. You slowly circle the hole while the stars roll smoothly around it.",
            AudioVisualMode.FourDirections =>
                "Four Directions — mandala rings stream out of the distant centre point and grow past you " +
                "as you fly toward it; four cardinal rays carry the bass, low-mid, high-mid and high bands.",
            AudioVisualMode.SoundWave =>
                "Sound Wave — six luminous ribbon waveforms flowing across a dark field, built from fine " +
                "filaments. Bass swells the ribbons, the spectrum paints them, snares and hi-hats sharpen them.",
            _ => "Visualizer is off. Audio tracks play with no picture; pick a mode above to start."
        };
    }

    public static class VrVideoNames
    {
        public static string Name(VrVideoMode mode) => mode switch
        {
            VrVideoMode.Mono180 => "180 mono",
            VrVideoMode.Sbs180 => "180 SBS",
            VrVideoMode.OverUnder180 => "180 OU",
            VrVideoMode.Mono360 => "360 mono",
            VrVideoMode.Sbs360 => "360 SBS",
            VrVideoMode.OverUnder360 => "360 OU",
            VrVideoMode.FlatSbs => "flat SBS",
            VrVideoMode.FlatOverUnder => "flat OU",
            _ => "off"
        };

        public static bool Is360(VrVideoMode mode) =>
            mode == VrVideoMode.Mono360 || mode == VrVideoMode.Sbs360 ||
            mode == VrVideoMode.OverUnder360;

        public static bool IsSbs(VrVideoMode mode) =>
            mode == VrVideoMode.Sbs180 || mode == VrVideoMode.Sbs360 ||
            mode == VrVideoMode.FlatSbs;

        public static bool IsOverUnder(VrVideoMode mode) =>
            mode == VrVideoMode.OverUnder180 || mode == VrVideoMode.OverUnder360 ||
            mode == VrVideoMode.FlatOverUnder;

        public static bool IsMono(VrVideoMode mode) =>
            mode == VrVideoMode.Mono180 || mode == VrVideoMode.Mono360;

        /// <summary>Stereo halves shown on the normal flat screen, no sphere.</summary>
        public static bool IsFlat(VrVideoMode mode) =>
            mode == VrVideoMode.FlatSbs || mode == VrVideoMode.FlatOverUnder;

        /// <summary>Dome/sphere projection: 180 or 360, mono or stereo.</summary>
        public static bool IsSphere(VrVideoMode mode) =>
            mode != VrVideoMode.Off && !IsFlat(mode);

        public static bool IsFlatStereo(VrVideoMode mode) => IsFlat(mode);
    }

    [System.Serializable]
    public sealed class QualityProfile
    {
        public string displayName;
        public int targetFrameRate;
        public float renderScale;

        public int ambientWidth;
        public int ambientHeight;
        public float ambientUpdatesPerSecond;
        public int ambientBlurIterations;

        public float screenWidthDegrees;
        public float screenDistance;

        // Vertex density of the video frame. 3D displaces vertices, so the
        // mesh has to be dense enough for the depth silhouette; the cheaper
        // presets trade a little edge smoothness for a much lower vertex
        // texture-fetch cost per eye.
        public int meshColumns;
        public int meshRows;

        public int depthWidth;
        public int depthHeight;
        public float depthUpdatesPerSecond;
        public float depthStrength;
        public float eyeSeparation;
    }

    public static class QualityProfiles
    {
        public static readonly QualityProfile[] All =
        {
            // New Performance is weaker than the old Performance. Balanced
            // receives the old Performance values; Depth receives the old
            // Balanced values, shifting the 3D strength ladder one rung up.
            new QualityProfile
            {
                displayName = "Performance",
                targetFrameRate = 72,
                renderScale = 0.9f,
                // The ambient shell is a blurred glow: a lower capture size is
                // indistinguishable after blur/temporal smoothing and keeps
                // the ambient blits negligible at renderScale 1.5.
                ambientWidth = 256,
                ambientHeight = 128,
                ambientUpdatesPerSecond = 15f,
                ambientBlurIterations = 1,
                screenWidthDegrees = 75f,
                screenDistance = 4.2f,
                meshColumns = 96,
                meshRows = 54,
                depthWidth = 192,
                depthHeight = 108,
                depthUpdatesPerSecond = 18f,
                depthStrength = 0.04f,
                eyeSeparation = 0.0115f
            },
            new QualityProfile
            {
                displayName = "Balanced",
                targetFrameRate = 72,
                renderScale = 1f,
                ambientWidth = 320,
                ambientHeight = 160,
                ambientUpdatesPerSecond = 20f,
                ambientBlurIterations = 2,
                screenWidthDegrees = 75f,
                screenDistance = 4.2f,
                meshColumns = 120,
                meshRows = 68,
                depthWidth = 256,
                depthHeight = 144,
                depthUpdatesPerSecond = 12f,
                depthStrength = 0.10f,
                eyeSeparation = 0.0115f
            },
            new QualityProfile
            {
                displayName = "Depth",
                targetFrameRate = 90,
                renderScale = 1.0f,
                ambientWidth = 384,
                ambientHeight = 192,
                ambientUpdatesPerSecond = 24f,
                ambientBlurIterations = 2,
                screenWidthDegrees = 75f,
                screenDistance = 4.2f,
                meshColumns = 160,
                meshRows = 90,
                depthWidth = 320,
                depthHeight = 180,
                depthUpdatesPerSecond = 18f,
                depthStrength = 0.10f,
                eyeSeparation = 0.0155f
            }
        };

        public static QualityProfile Get(QualityPreset preset)
        {
            var index = Mathf.Clamp((int)preset, 0, All.Length - 1);
            return All[index];
        }
    }
}
