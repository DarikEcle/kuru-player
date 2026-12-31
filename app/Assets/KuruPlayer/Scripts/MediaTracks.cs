using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>One audio or subtitle track reported by the container.</summary>
    public sealed class MediaTrackInfo
    {
        public bool IsAudio;
        public int ExtractorIndex;
        public int Ordinal;
        public string Mime = string.Empty;
        public string Language = string.Empty;
        public string Title = string.Empty;
        public int Channels;
        public int SampleRate;
        public bool External;
        public string ExternalPath;
        // Elementary PID for MPEG-TS / M2TS / ISO PGS and audio tracks.
        public int SourcePid;

        public bool IsPgs =>
            !IsAudio && Mime.IndexOf("pgs", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Unity's Android player has no decoder for these codecs.</summary>
        public bool NeedsExternalAudio =>
            IsAudio && (Contains("ac3") || Contains("eac3") || Contains("truehd") ||
                        Contains("true-hd") || Contains("dts") || Contains("dca") ||
                        Contains("mlp"));

        public string CodecName
        {
            get
            {
                var mime = Mime.ToLowerInvariant();

                if (mime.Contains("eac3-joc")) return "E-AC-3 JOC";
                if (mime.Contains("eac3")) return "E-AC-3";
                if (mime.Contains("ac3")) return "AC-3";
                if (mime.Contains("truehd") || mime.Contains("true-hd")) return "TrueHD";
                if (mime.Contains("dts-hd") || mime.Contains("dtshd") || mime.Contains("dts.hd"))
                    return "DTS-HD";
                if (mime.Contains("dts") || mime.Contains("dca")) return "DTS";
                if (mime.Contains("mp4a")) return "AAC";
                if (mime.Contains("mpeg")) return "MP3";
                if (mime.Contains("opus")) return "Opus";
                if (mime.Contains("vorbis")) return "Vorbis";
                if (mime.Contains("flac")) return "FLAC";
                if (mime.Contains("subrip")) return "SRT";
                if (mime.Contains("ssa") || mime.Contains("ass")) return "ASS";
                if (mime.Contains("ttml")) return "TTML";
                if (mime.Contains("pgs")) return "PGS";
                if (mime.Contains("vobsub")) return "VobSub";
                return string.IsNullOrEmpty(mime) ? "track" : mime;
            }
        }

        public string ChannelLabel => Channels switch
        {
            1 => "mono",
            2 => "stereo",
            6 => "5.1",
            8 => "7.1",
            _ => Channels > 0 ? Channels + " ch" : string.Empty
        };

        public string Label
        {
            get
            {
                if (External && !string.IsNullOrEmpty(Title))
                    return Title;

                var number = (Ordinal + 1).ToString(CultureInfo.InvariantCulture);
                var language = IsUsefulLanguage(Language) ? " " + Language : string.Empty;
                var title = string.IsNullOrEmpty(Title) ? string.Empty : "  " + Title;

                if (IsAudio)
                {
                    var channel = string.IsNullOrEmpty(ChannelLabel) ? string.Empty : "  " + ChannelLabel;
                    return $"{number}.{language}  {CodecName}{channel}{title}";
                }

                return $"{number}.{language}  {CodecName}{title}";
            }
        }

        private bool Contains(string value) => Mime.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsUsefulLanguage(string language)
        {
            return !string.IsNullOrEmpty(language) &&
                   !string.Equals(language, "und", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(language, "unknown", StringComparison.OrdinalIgnoreCase);
        }
    }

    public struct SubtitleCue
    {
        public double Start;
        public double End;
        public string Text;
    }

    public sealed class SubtitleTrack
    {
        public string Name = string.Empty;
        public string Source = string.Empty;
        public bool External;
        public string ExternalPath;
        public List<SubtitleCue> Cues = new List<SubtitleCue>();
        public bool IsPgs;
        public List<PgsDisplaySet> Pgs;
    }

    /// <summary>
    /// JNI wrapper around AmbientMediaBridge.java. Everything fails soft: on
    /// the editor, on a build without the plugin, or when a container cannot
    /// be parsed, the lists stay empty and the app keeps using Unity's own
    /// audio/subtitle-free path.
    /// </summary>
    public static class MediaBridge
    {
        public static bool IsAvailable { get; private set; }
        public static string LastError { get; private set; } = string.Empty;

        private static AndroidJavaClass _bridge;

        static MediaBridge()
        {
            if (Application.platform != RuntimePlatform.Android || Application.isEditor)
                return;

            try
            {
                _bridge = new AndroidJavaClass("AmbientMediaBridge");
                IsAvailable = _bridge != null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogWarning($"[KuruPlayer] media bridge unavailable: {ex.Message}");
            }
        }

        public static bool LooksLikeTransportPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            var probe = path;
            var q = probe.IndexOf('?');
            if (q >= 0)
                probe = probe.Substring(0, q);
            var lower = probe.ToLowerInvariant();
            if (lower.EndsWith(".iso") || lower.EndsWith(".m2ts") ||
                lower.EndsWith(".mts") || lower.EndsWith(".ts"))
                return true;

            // Loopback proxy URLs keep the original name in ?fn= or &fn=.
            var fn = path.IndexOf("fn=", StringComparison.OrdinalIgnoreCase);
            if (fn < 0)
                fn = path.IndexOf("name=", StringComparison.OrdinalIgnoreCase);
            if (fn >= 0)
            {
                var rest = path.Substring(fn);
                var eq = rest.IndexOf('=');
                if (eq >= 0 && eq + 1 < rest.Length)
                {
                    rest = rest.Substring(eq + 1);
                    var amp = rest.IndexOf('&');
                    if (amp >= 0) rest = rest.Substring(0, amp);
                    try { rest = Uri.UnescapeDataString(rest); } catch { }
                    rest = rest.ToLowerInvariant();
                    return rest.EndsWith(".iso") || rest.EndsWith(".m2ts") ||
                           rest.EndsWith(".mts") || rest.EndsWith(".ts");
                }
            }

            return false;
        }

        private static List<MediaTrackInfo> ParseTrackRecords(string raw, bool withPid)
        {
            var list = new List<MediaTrackInfo>();
            if (string.IsNullOrEmpty(raw))
                return list;

            foreach (var record in raw.Split('\u001e'))
            {
                if (string.IsNullOrEmpty(record))
                    continue;
                var fields = record.Split('\u001f');
                if (fields.Length < 7)
                    continue;

                list.Add(new MediaTrackInfo
                {
                    IsAudio = fields[0] == "A",
                    ExtractorIndex = ParseInt(fields[1]),
                    Mime = fields[2],
                    Language = fields[3],
                    Channels = ParseInt(fields[4]),
                    SampleRate = ParseInt(fields[5]),
                    Title = fields[6],
                    SourcePid = withPid && fields.Length >= 8 ? ParseInt(fields[7]) : 0
                });
            }
            return list;
        }

        public static List<MediaTrackInfo> Probe(string path)
        {
            var result = new List<MediaTrackInfo>();

            if (string.IsNullOrEmpty(path))
                return result;

            // Transport streams (M2TS/MTS/ISO/TS) go through our own PMT
            // scanner: Android's MediaExtractor reports at most one bogus
            // AC-3 track for Blu-ray TrueHD/E-AC-3/DTS-HD files and no PGS.
            if (IsAvailable && LooksLikeTransportPath(path))
            {
                try
                {
                    var rawTs = _bridge.CallStatic<string>("probeTsTracks", path);
                    if (!string.IsNullOrEmpty(rawTs))
                    {
                        result = ParseTrackRecords(rawTs, true);
                        if (result.Count > 0)
                        {
                            var tsAudio = 0;
                            var tsSub = 0;
                            result.Sort((a, b) =>
                            {
                                if (a.IsAudio != b.IsAudio) return a.IsAudio ? -1 : 1;
                                return a.ExtractorIndex.CompareTo(b.ExtractorIndex);
                            });
                            foreach (var track in result)
                                track.Ordinal = track.IsAudio ? tsAudio++ : tsSub++;
                            return result;
                        }
                    }
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    Debug.LogWarning($"[KuruPlayer] TS track probe failed: {ex.Message}");
                }
            }

            try
            {
                if (IsAvailable)
                {
                    var raw = _bridge.CallStatic<string>("probeTracks", path);

                    if (string.IsNullOrEmpty(raw))
                    {
                        LastError = _bridge.CallStatic<string>("lastError");
                    }
                    else
                    {
                        foreach (var record in raw.Split('\u001e'))
                        {
                            if (string.IsNullOrEmpty(record))
                                continue;

                            var fields = record.Split('\u001f');

                            if (fields.Length < 7)
                                continue;

                            var track = new MediaTrackInfo
                            {
                                IsAudio = fields[0] == "A",
                                ExtractorIndex = ParseInt(fields[1]),
                                Mime = fields[2],
                                Language = fields[3],
                                Channels = ParseInt(fields[4]),
                                SampleRate = ParseInt(fields[5]),
                                Title = fields[6]
                            };

                            result.Add(track);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogWarning($"[KuruPlayer] track probe failed: {ex.Message}");
            }

            // Quest's android.media.MediaExtractor does not expose AC-3 /
            // E-AC-3 / Dolby-Atmos-JOC audio or Matroska text-subtitle
            // tracks; parse the container ourselves and merge. ExoPlayer
            // (the audio sidecar) decodes these codecs; ordinals are
            // re-numbered afterwards so they match container order.
            try
            {
                if (!path.StartsWith("content://", StringComparison.OrdinalIgnoreCase) &&
                    MatroskaMedia.IsMatroska(path))
                {
                    var mkv = MatroskaMedia.Probe(path);

                    var haveAudio = result.Exists(t => t.IsAudio);
                    var haveSubtitle = result.Exists(t => !t.IsAudio);

                    foreach (var track in mkv)
                    {
                        if (track.IsAudio && haveAudio)
                            continue; // trust the platform for supported audio

                        if (!track.IsAudio && haveSubtitle && ContainsSameSubtitle(result, track))
                            continue;

                        result.Add(track);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] Matroska fallback failed: {ex.Message}");
            }

            // Re-number ordinals: audio 0..n and subtitle 0..n in container order.
            var audioOrdinal = 0;
            var subtitleOrdinal = 0;

            // keep platform tracks first, then Matroska-added ones, stable.
            result.Sort((a, b) =>
            {
                if (a.IsAudio != b.IsAudio) return a.IsAudio ? -1 : 1;
                return a.ExtractorIndex.CompareTo(b.ExtractorIndex);
            });

            foreach (var track in result)
                track.Ordinal = track.IsAudio ? audioOrdinal++ : subtitleOrdinal++;

            return result;
        }

        private static bool ContainsSameSubtitle(List<MediaTrackInfo> list, MediaTrackInfo track)
        {
            foreach (var other in list)
            {
                if (!other.IsAudio &&
                    other.ExtractorIndex == track.ExtractorIndex &&
                    string.Equals(other.Mime, track.Mime, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        public static List<SubtitleCue> ExtractEmbeddedSubtitles(string path, int extractorIndex)
        {
            var cues = new List<SubtitleCue>();

            try
            {
                if (IsAvailable)
                {
                    var raw = _bridge.CallStatic<string>("extractSubtitles", path, extractorIndex);

                    if (!string.IsNullOrEmpty(raw))
                    {
                        foreach (var record in raw.Split('\u001e'))
                        {
                            if (string.IsNullOrEmpty(record))
                                continue;

                            var fields = record.Split('\u001f');

                            if (fields.Length < 3)
                                continue;

                            cues.Add(new SubtitleCue
                            {
                                Start = ParseInt(fields[0]) / 1000.0,
                                End = ParseInt(fields[1]) / 1000.0,
                                Text = fields[2]
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogWarning($"[KuruPlayer] subtitle extraction failed: {ex.Message}");
            }

            // Quest MediaExtractor can't see Matroska text tracks; read them
            // directly. `extractorIndex` is the Matroska track number.
            if (cues.Count == 0 &&
                !string.IsNullOrEmpty(path) &&
                !path.StartsWith("content://", StringComparison.OrdinalIgnoreCase) &&
                MatroskaMedia.IsMatroska(path))
            {
                try
                {
                    cues = MatroskaMedia.ExtractSubtitles(path, extractorIndex);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[KuruPlayer] Matroska subtitle fallback failed: {ex.Message}");
                }
            }

            return cues;
        }

        /// <summary>Extracts a PGS subtitle track (elementary PID) to a record file.</summary>
        public static bool ExtractPgs(string path, int pid, string outputPath)
        {
            if (!IsAvailable || string.IsNullOrEmpty(path) || string.IsNullOrEmpty(outputPath))
                return false;
            try
            {
                return _bridge.CallStatic<bool>("extractPgs", path, pid, outputPath);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogWarning($"[KuruPlayer] PGS extraction failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>Head orientation relative to the screen (x,y,z,w), for binaural audio.</summary>
        /// <summary>
        /// Enables ACN/SN3D ambisonics decoding for VR video audio (4ch FOA
        /// and the first-order subset of 9/16ch streams). The PCM processor
        /// rotates the sound field with the head pose sent by SetHeadOrientation.
        /// </summary>
        public static void SetAmbisonic(bool on)
        {
            if (!IsAvailable)
                return;

            try
            {
                _bridge.CallStatic("setAmbisonic", on);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        public static void SetHeadOrientation(float x, float y, float z, float w)
        {
            if (!IsAvailable)
                return;
            try
            {
                _bridge.CallStatic("setHeadOrientation", x, y, z, w);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        public static bool OpenAudio(string path, int audioOrdinal, float volume)
        {
            if (!IsAvailable)
                return false;

            try
            {
                return _bridge.CallStatic<bool>("openAudio", path, audioOrdinal, volume);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogWarning($"[KuruPlayer] external audio open failed: {ex.Message}");
                return false;
            }
        }

        public static void SetSpeed(float value)
        {
            if (!IsAvailable)
                return;

            try
            {
                var clamped = (float)Math.Max(0.25, Math.Min(4.0, value));
                _bridge.CallStatic("setSpeed", clamped);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        public static void PlayAudio() => Call("playAudio");
        public static void PauseAudio() => Call("pauseAudio");

        public static void SeekAudio(double seconds)
        {
            if (!IsAvailable)
                return;

            try
            {
                _bridge.CallStatic("seekAudio", (long)(Math.Max(0.0, seconds) * 1000.0));
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        public static void SetAudioVolume(float volume)
        {
            if (!IsAvailable)
                return;

            try
            {
                _bridge.CallStatic("setAudioVolume", Mathf.Clamp01(volume));
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        /// <summary>
        /// Parameters for the Media3 PCM processor used by AC-3/E-AC-3, where
        /// Unity's AudioSource (and its EQ/reverb/limiter) is bypassed.
        /// </summary>
        public static void SetAudioDsp(float lowDb, float midDb, float highDb,
            int reverbMode, float reverbMix, float reverbSub, float reverbBass,
            float reverbHigh, float limiterDb)
        {
            if (!IsAvailable)
                return;

            try
            {
                _bridge.CallStatic("setAudioDsp",
                    lowDb, midDb, highDb, reverbMode, reverbMix,
                    reverbSub, reverbBass, reverbHigh, limiterDb);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        /// <summary>
        /// Latest processed PCM window for the music visualizer:
        /// [sampleRate, hasNewData, 1024 mono samples]. Null when unavailable.
        /// </summary>
        public static float[] GetAudioVisual()
        {
            if (!IsAvailable)
                return null;

            try
            {
                return _bridge.CallStatic<float[]>("getAudioVisual");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return null;
            }
        }

        /// <summary>
        /// Signed A/V audio sync offset for every Media3 path (merged video+audio,
        /// AC-3/E-AC-3 sidecar and audio-only). Positive = audio ahead of the
        /// picture (earlier), negative = audio lags behind (later). The Java
        /// bridge negates it into the processor's "positive = play later" sign.
        /// This is a raw static in the processor, so both players pick the value
        /// up without reopening the file.
        /// </summary>
        public static void SetAudioDelay(float seconds)
        {
            if (!IsAvailable)
                return;

            try
            {
                _bridge.CallStatic("setAudioDelay",
                    Mathf.Clamp(seconds, -AppState.AudioDelayLimit, AppState.AudioDelayLimit));
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        /// <summary>Sound-from-picture switch + live placement for Media3.</summary>
        public static void SetSpatial(bool on, float pan, float gain)
        {
            if (!IsAvailable)
                return;

            try
            {
                _bridge.CallStatic("setSpatial", on, pan, gain);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        public static void CloseAudio() => Call("closeAudio");

        public static void StartWatchdog(int timeoutSeconds)
        {
            if (!IsAvailable)
                return;

            try
            {
                _bridge.CallStatic("startWatchdog", timeoutSeconds);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        public static void WatchdogBeat()
        {
            if (!IsAvailable)
                return;

            try
            {
                _bridge.CallStatic("watchdogBeat");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        public static void StopWatchdog()
        {
            if (!IsAvailable)
                return;

            try
            {
                _bridge.CallStatic("stopWatchdog");
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        public static long DurationMs(string path)
        {
            if (!IsAvailable || string.IsNullOrEmpty(path))
                return 0L;

            try
            {
                return _bridge.CallStatic<long>("durationMs", path);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return 0L;
            }
        }

        /// <summary>
        /// Non-blocking duration probe: asks Java to write milliseconds into
        /// <paramref name="output"/> on a worker thread. Returns immediately.
        /// </summary>
        public static void WriteDurationMs(string path, string output)
        {
            if (!IsAvailable || string.IsNullOrEmpty(path) || string.IsNullOrEmpty(output))
                return;

            try
            {
                _bridge.CallStatic("writeDuration", path, output);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        /// <summary>
        /// Asks the Java side to extract one small frame as a JPEG on a
        /// background thread. <paramref name="output"/> is polled for
        /// existence. No-op where the Android bridge is unavailable.
        /// </summary>
        public static void MakeThumbnail(string path, string output, int width, int height)
        {
            if (!IsAvailable || string.IsNullOrEmpty(path) || string.IsNullOrEmpty(output))
                return;

            try
            {
                _bridge.CallStatic("makeThumbnail", path, output, width, height);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        public static bool AudioReady => ReadBool("isAudioReady");
        public static bool AudioPlaying => ReadBool("isAudioPlaying");
        public static bool AudioEnded => ReadBool("isAudioEnded");

        public static double AudioPosition
        {
            get
            {
                if (!IsAvailable)
                    return 0.0;

                try
                {
                    return _bridge.CallStatic<long>("audioPositionMs") / 1000.0;
                }
                catch
                {
                    return 0.0;
                }
            }
        }

        public static double AudioDuration
        {
            get
            {
                if (!IsAvailable)
                    return 0.0;

                try
                {
                    return _bridge.CallStatic<long>("audioDurationMs") / 1000.0;
                }
                catch
                {
                    return 0.0;
                }
            }
        }

        public static string AudioError
        {
            get
            {
                if (!IsAvailable)
                    return string.Empty;

                try
                {
                    return _bridge.CallStatic<string>("audioError");
                }
                catch
                {
                    return string.Empty;
                }
            }
        }

        private static void Call(string method)
        {
            if (!IsAvailable)
                return;

            try
            {
                _bridge.CallStatic(method);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        private static bool ReadBool(string method)
        {
            if (!IsAvailable)
                return false;

            try
            {
                return _bridge.CallStatic<bool>(method);
            }
            catch
            {
                return false;
            }
        }

        private static int ParseInt(string value)
        {
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
                ? result
                : 0;
        }
    }

    /// <summary>
    /// SRT / WebVTT / ASS sidecar parsing and the common cue lookup. Embedded
    /// tracks arrive from the Java extractor as raw text plus timestamps and
    /// are parsed by the same cue list.
    /// </summary>
    public static class SubtitleParser
    {
        private static readonly string[] Extensions = { ".srt", ".vtt", ".ass", ".ssa" };

        /// <summary>
        /// Cheap sidecar check for the browser badges: one File.Exists per
        /// extension in the clip's own folder, no parsing.
        /// </summary>
        public static bool HasSidecar(string videoPath)
        {
            if (string.IsNullOrEmpty(videoPath) ||
                videoPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                return false;

            try
            {
                var folder = Path.GetDirectoryName(videoPath);
                var baseName = Path.GetFileNameWithoutExtension(videoPath);

                if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(baseName))
                    return false;

                foreach (var extension in Extensions)
                {
                    if (File.Exists(Path.Combine(folder, baseName + extension)))
                        return true;
                }

                var directIdx = Path.Combine(folder, baseName + ".idx");
                if (File.Exists(directIdx) && VobSubParser.FindSubPath(directIdx) != null)
                    return true;

                foreach (var idx in Directory.GetFiles(folder, baseName + "*.idx"))
                {
                    var suffix = Path.GetFileNameWithoutExtension(idx).Substring(baseName.Length);
                    if (suffix.StartsWith(".", StringComparison.Ordinal) ||
                        suffix.StartsWith("_", StringComparison.Ordinal))
                    {
                        if (VobSubParser.FindSubPath(idx) != null)
                            return true;
                    }
                }
            }
            catch
            {
                // An unreadable folder simply gets no badge.
            }

            return false;
        }

        public static List<SubtitleTrack> LoadSidecars(string videoPath)
        {
            var tracks = new List<SubtitleTrack>();

            if (string.IsNullOrEmpty(videoPath) || videoPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                return tracks;

            try
            {
                var folder = Path.GetDirectoryName(videoPath);
                var baseName = Path.GetFileNameWithoutExtension(videoPath);

                if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(baseName) || !Directory.Exists(folder))
                    return tracks;

                var candidates = new List<string>();

                foreach (var extension in Extensions)
                {
                    var direct = Path.Combine(folder, baseName + extension);
                    if (File.Exists(direct))
                        candidates.Add(direct);

                    // movie.en.srt / movie.forced.ass
                    foreach (var file in Directory.GetFiles(folder, baseName + "*" + extension))
                    {
                        var suffix = Path.GetFileNameWithoutExtension(file).Substring(baseName.Length);

                        if (suffix.StartsWith(".", StringComparison.Ordinal) ||
                            suffix.StartsWith("_", StringComparison.Ordinal))
                        {
                            candidates.Add(file);
                        }
                    }
                }

                foreach (var file in candidates)
                {
                    if (tracks.Exists(t => string.Equals(t.ExternalPath, file, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    var cues = ParseFile(file);

                    if (cues.Count == 0)
                        continue;

                    tracks.Add(new SubtitleTrack
                    {
                        Name = Path.GetFileName(file),
                        Source = "file",
                        External = true,
                        ExternalPath = file,
                        Cues = cues
                    });
                }

                // VobSub sidecars: movie.idx + movie.sub (DVD bitmap
                // subtitles). Each language section becomes a bitmap track
                // displayed by the same PgsOverlay as PGS.
                var vobIdx = new List<string>();
                var directIdx = Path.Combine(folder, baseName + ".idx");
                if (File.Exists(directIdx))
                    vobIdx.Add(directIdx);
                foreach (var file in Directory.GetFiles(folder, baseName + "*.idx"))
                {
                    var suffix = Path.GetFileNameWithoutExtension(file).Substring(baseName.Length);
                    if (suffix.StartsWith(".", StringComparison.Ordinal) ||
                        suffix.StartsWith("_", StringComparison.Ordinal))
                    {
                        if (!vobIdx.Contains(file))
                            vobIdx.Add(file);
                    }
                }

                foreach (var idx in vobIdx)
                {
                    if (VobSubParser.FindSubPath(idx) == null)
                        continue;

                    List<VobSubTrack> vobTracks;
                    try
                    {
                        vobTracks = VobSubParser.ParseFile(idx);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[KuruPlayer] VobSub '{Path.GetFileName(idx)}' failed: {ex.Message}");
                        continue;
                    }

                    if (vobTracks == null)
                        continue;

                    foreach (var vob in vobTracks)
                    {
                        if (vob == null || vob.Sets == null || vob.Sets.Count == 0)
                            continue;

                        tracks.Add(new SubtitleTrack
                        {
                            Name = vob.Name,
                            Source = "file",
                            External = true,
                            ExternalPath = idx,
                            IsPgs = true,
                            Pgs = vob.Sets
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] sidecar scan failed: {ex.Message}");
            }

            return tracks;
        }

        public static bool IsSupportedPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            var extension = Path.GetExtension(path);
            for (var i = 0; i < Extensions.Length; i++)
            {
                if (string.Equals(Extensions[i], extension, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (string.Equals(extension, ".idx", StringComparison.OrdinalIgnoreCase))
                return true;

            // A bare .sub is only accepted when its .idx index sits next to
            // it; plain MicroDVD .sub text has no index and is not supported.
            if (string.Equals(extension, ".sub", StringComparison.OrdinalIgnoreCase))
            {
                var idx = Path.ChangeExtension(path, ".idx");
                var upper = Path.ChangeExtension(path, ".IDX");
                return File.Exists(idx) || File.Exists(upper);
            }

            return false;
        }

        public static List<SubtitleCue> ParseFile(string path)
        {
            try
            {
                var text = ReadSubtitleText(path).TrimStart('\uFEFF');
                var extension = Path.GetExtension(path).ToLowerInvariant();

                if (extension == ".ass" || extension == ".ssa")
                    return ParseAss(text);

                return extension == ".vtt" ? ParseVtt(text) : ParseSrt(text);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[KuruPlayer] subtitle '{Path.GetFileName(path)}' failed: {ex.Message}");
                return new List<SubtitleCue>();
            }
        }

        /// <summary>
        /// Reads UTF-8 / UTF-16 with BOM, then falls back to strict UTF-8 and
        /// Windows-1251, so older Russian sidecar files do not come out as
        /// replacement characters.
        /// </summary>
        private static string ReadSubtitleText(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 2)
            {
                if (bytes[0] == 0xFF && bytes[1] == 0xFE)
                    return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
                if (bytes[0] == 0xFE && bytes[1] == 0xFF)
                    return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            }

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

            return EncodingDetector.DecodeFileName(bytes);
        }

        public static string TextAt(List<SubtitleCue> cues, double time)
        {
            if (cues == null || cues.Count == 0)
                return string.Empty;

            // Cues are sorted by start time; a short linear scan is enough for
            // the few hundred cues a film contains and avoids per-frame garbage.
            StringBuilder builder = null;

            for (var i = 0; i < cues.Count; i++)
            {
                var cue = cues[i];

                if (cue.Start > time)
                    break;

                if (time < cue.End && !string.IsNullOrEmpty(cue.Text))
                {
                    builder ??= new StringBuilder();
                    if (builder.Length > 0)
                        builder.Append('\n');
                    builder.Append(cue.Text);
                }
            }

            return builder?.ToString() ?? string.Empty;
        }

        public static List<SubtitleCue> ParseSrt(string text)
        {
            var cues = new List<SubtitleCue>();
            var blocks = text.Replace("\r\n", "\n").Replace('\r', '\n').Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);

            foreach (var block in blocks)
            {
                var lines = block.Split('\n');

                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i].Trim();

                    if (!line.Contains("-->"))
                        continue;

                    if (!TryParseSrtTime(line, out var start, out var end))
                        break;

                    var builder = new StringBuilder();

                    for (var j = i + 1; j < lines.Length; j++)
                    {
                        if (builder.Length > 0)
                            builder.Append('\n');
                        builder.Append(lines[j].TrimEnd());
                    }

                    if (builder.Length > 0)
                        cues.Add(new SubtitleCue { Start = start, End = end, Text = builder.ToString() });

                    break;
                }
            }

            cues.Sort((a, b) => a.Start.CompareTo(b.Start));
            return cues;
        }

        public static List<SubtitleCue> ParseVtt(string text)
        {
            var cues = new List<SubtitleCue>();
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var i = 0;

            while (i < lines.Length)
            {
                var line = lines[i].Trim();

                if (!line.Contains("-->"))
                {
                    i++;
                    continue;
                }

                if (!TryParseSrtTime(line, out var start, out var end))
                {
                    i++;
                    continue;
                }

                i++;
                var builder = new StringBuilder();

                while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]))
                {
                    if (builder.Length > 0)
                        builder.Append('\n');
                    builder.Append(lines[i].TrimEnd());
                    i++;
                }

                if (builder.Length > 0)
                    cues.Add(new SubtitleCue { Start = start, End = end, Text = builder.ToString() });
            }

            cues.Sort((a, b) => a.Start.CompareTo(b.Start));
            return cues;
        }

        public static List<SubtitleCue> ParseAss(string text)
        {
            var cues = new List<SubtitleCue>();
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var inEvents = false;
            var startIndex = 1;
            var endIndex = 2;
            var textIndex = 9;

            foreach (var raw in lines)
            {
                var line = raw.Trim();

                if (line.StartsWith("[", StringComparison.Ordinal))
                {
                    inEvents = string.Equals(line, "[Events]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inEvents)
                    continue;

                if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
                {
                    var fields = line.Substring("Format:".Length).Split(',');
                    for (var i = 0; i < fields.Length; i++)
                    {
                        var name = fields[i].Trim();
                        if (string.Equals(name, "Start", StringComparison.OrdinalIgnoreCase)) startIndex = i;
                        else if (string.Equals(name, "End", StringComparison.OrdinalIgnoreCase)) endIndex = i;
                        else if (string.Equals(name, "Text", StringComparison.OrdinalIgnoreCase)) textIndex = i;
                    }

                    continue;
                }

                if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
                    continue;

                var body = line.Substring("Dialogue:".Length);
                var parts = SplitAss(body, Math.Max(startIndex, Math.Max(endIndex, textIndex)) + 1);

                if (parts.Length <= textIndex || parts.Length <= startIndex || parts.Length <= endIndex)
                    continue;

                if (!TryParseAssTime(parts[startIndex].Trim(), out var start) ||
                    !TryParseAssTime(parts[endIndex].Trim(), out var end))
                    continue;

                var value = parts[textIndex]
                    .Replace("\\N", "\n")
                    .Replace("\\n", "\n")
                    .Replace("\\h", " ")
                    .Trim();

                value = System.Text.RegularExpressions.Regex.Replace(value, "\\{[^}]*\\}", string.Empty).Trim();

                if (value.Length > 0)
                    cues.Add(new SubtitleCue { Start = start, End = end, Text = value });
            }

            cues.Sort((a, b) => a.Start.CompareTo(b.Start));
            return cues;
        }

        private static string[] SplitAss(string value, int count)
        {
            var parts = new string[count];
            var index = 0;
            var start = 0;

            for (var i = 0; i < value.Length && index < count - 1; i++)
            {
                if (value[i] != ',')
                    continue;

                parts[index++] = value.Substring(start, i - start);
                start = i + 1;
            }

            parts[index] = start <= value.Length ? value.Substring(start) : string.Empty;
            return parts;
        }

        private static bool TryParseSrtTime(string line, out double start, out double end)
        {
            start = 0;
            end = 0;

            var arrow = line.IndexOf("-->", StringComparison.Ordinal);

            if (arrow < 0)
                return false;

            var left = line.Substring(0, arrow).Trim();
            var right = line.Substring(arrow + 3).Trim();

            // WebVTT may append cue settings after the end timestamp.
            var space = right.IndexOf(' ');
            if (space > 0)
                right = right.Substring(0, space);

            return TryParseClock(left, out start) && TryParseClock(right, out end) && end > start;
        }

        private static bool TryParseClock(string value, out double seconds)
        {
            seconds = 0;
            value = value.Replace(',', '.');

            var parts = value.Split(':');

            if (parts.Length == 3)
            {
                if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) ||
                    !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var m) ||
                    !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
                    return false;

                seconds = h * 3600.0 + m * 60.0 + s;
                return true;
            }

            if (parts.Length == 2)
            {
                if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var m) ||
                    !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
                    return false;

                seconds = m * 60.0 + s;
                return true;
            }

            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds);
        }

        private static bool TryParseAssTime(string value, out double seconds)
        {
            seconds = 0;
            var parts = value.Split(':');

            if (parts.Length != 3)
                return false;

            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) ||
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var m) ||
                !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
                return false;

            seconds = h * 3600.0 + m * 60.0 + s;
            return true;
        }
    }
}
