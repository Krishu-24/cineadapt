using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CineAdapt.Core {
    // What the source contains and what the backend reports delivering, as display text.
    // Built only from IPlaybackBackend observations; nothing here claims receiver or panel output.
    internal sealed class SourcePresentation {
        internal IReadOnlyList<MediaTrack> Tracks = new MediaTrack[0]; internal string Picture = "Inspecting container…", Sound = "Audio tracks", PictureDetail, SoundDetail;
        internal string[] AudioTrackDescriptions = new string[0], HeaderFormats = new string[0];
        internal string SourceDetails = "", VideoDelivery, AudioDelivery, VideoDetail, AudioDetail;
        internal string PictureNoteShort;
        // codec · size · depth without the HDR words (the badges carry those).
        internal string PictureCore;
        // Badge keys (FormatBadges) for what the file contains: picture, and the selected (or only) audio track.
        internal string[] PictureBadges = new string[0], SoundBadges = new string[0];
        // Set when the container declares Dolby Vision. PictureNote says what this player does with it.
        internal string PictureNote; internal bool PictureNoteIsLoss;
        // Unreported readings read "Unavailable", never a guess.
        internal static string Text(string value) {
            return value ?? "Unavailable";
        }
        internal static string Reading(double? value) {
            return value.HasValue ? System.Convert.ToString(value.Value, System.Globalization.CultureInfo.InvariantCulture) : "Unavailable";
        }
        internal static string Kilohertz(double hertz) {
            return (hertz / 1000).ToString("0.###");
        }
        internal static SourcePresentation From(IPlaybackBackend backend) {
            var state = new SourcePresentation { Tracks = backend.Tracks };
            MediaTrack video = state.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Video);
            MediaTrack[] audio = state.Tracks.Where(t => t.Kind == TrackKind.Audio).ToArray();
            state.HeaderFormats = audio.Select(t => Codec(Text(t.Codec))).Distinct().ToArray();
            state.AudioTrackDescriptions = audio.Take(64).Select(t => "Track " + t.Id + " · " + SourceCodec(t) + " · " + (t.Channels > 0 ? t.Channels.ToString() : "Unavailable") + " channels · " + Kilohertz(t.SampleRate) + " kHz").ToArray();
            if (video != null) {
                string codec = Codec(Text(video.Codec));
                state.Picture = codec + (video.Width > 0 ? " · " + video.Width + " × " + video.Height : "");
                VideoFormat parameters = backend.SourceVideo;
                string gamma = Text(parameters == null ? null : parameters.Gamma);
                string pixel = Text(parameters == null ? null : parameters.PixelFormat);
                string depth = pixel.IndexOf("10", StringComparison.Ordinal) >= 0 ? "10-bit" : pixel == "nv12" || pixel == "yuv420p" ? "8-bit" : "";
                state.PictureCore = state.Picture + (depth.Length > 0 ? " · " + depth : "");
                state.Picture += (depth.Length > 0 ? " · " + depth : "") + (gamma == "pq" ? " · PQ" : gamma == "hlg" ? " · HLG" : "");
                if (video.DolbyVisionProfile > 0) {
                    state.Picture += " · Dolby Vision P" + video.DolbyVisionProfile;
                    bool loss;
                    state.PictureNote = DolbyVisionNote(video.DolbyVisionProfile, out loss);
                    state.PictureNoteShort = DolbyVisionNoteShort(video.DolbyVisionProfile);
                    state.PictureNoteIsLoss = loss;
                }
                state.PictureBadges = FormatBadges.Picture(video, parameters == null ? null : parameters.Gamma);
                state.PictureDetail = video.FramesPerSecond > 0 ? video.FramesPerSecond.ToString("0.###") + " fps nominal" : null;
            }
            MediaTrack selected = audio.FirstOrDefault(t => backend.AudioTrackId == t.Id);
            MediaTrack source = selected ?? (audio.Length == 1 ? audio[0] : null);
            if (source != null) state.SoundBadges = FormatBadges.Audio(source);
            state.Sound = source == null ? audio.Length + " audio tracks" : Codec(Text(source.Codec));
            if (source != null && SourceCodec(source) != state.Sound)
                state.SoundDetail = SourceCodec(source) + " in source; output shown separately";
            if (source != null)
                state.SoundDetail = (state.SoundDetail == null ? "" : state.SoundDetail + "\n") + (source.Channels > 0 ? source.Channels.ToString() : "Unavailable") + " channels · " + Kilohertz(source.SampleRate) + " kHz";
            state.SourceDetails = Diagnostics.Source(backend);
            string hw = Text(backend.HardwareDecoder);
            state.VideoDelivery = hw == "no" ? "Software decode" : hw == "Unavailable" ? "Decoder not reported" : "Hardware decode · " + hw;
            VideoFormat target = backend.VideoTarget;
            state.VideoDetail = target == null ? "Renderer target unavailable" : Text(target.Primaries) + " · " + Text(target.Gamma);
            AudioFormat output = backend.AudioOutput;
            state.AudioDelivery = output == null ? "Output not reported" : Text(output.Channels) + " PCM · " + Kilohertz(output.SampleRate) + " kHz";
            if (output != null && Text(output.Format).StartsWith("spdif", StringComparison.OrdinalIgnoreCase))
                state.AudioDelivery = "Compressed bitstream submitted";
            state.AudioDetail = "Receiver rendering unverified";
            return state;
        }
        // One short sentence for the settings panel; DolbyVisionNote carries the full explanation.
        internal static string DolbyVisionNoteShort(int profile) {
            return "Dolby Vision can't be signalled to a display on Windows; HDR10 or SDR is sent." + (profile == 7 ? " The Profile 7 enhancement layer is not used." : "");
        }
        // What this player does with a Dolby Vision source. It never claims Dolby Vision output: Windows gives an
        // mpv-based player no Dolby Vision signalling path, so the output is HDR10 or SDR.
        internal static string DolbyVisionNote(int profile, out bool loss) {
            loss = profile == 7;
            string note = "Dolby Vision profile " + profile + " source. This Windows player cannot signal Dolby Vision to a display: it outputs HDR10 or SDR. " + (profile == 8 ? "Automatic applies the Dolby Vision metadata in the renderer (its reshaping pass was observed on a Profile 8 file; what the display shows is unverified)" : "Automatic lets the renderer use the Dolby Vision metadata (unverified for this profile)") + "; HDR10 Base ignores it.";
            return profile == 7 ? note + " The Profile 7 enhancement layer is not reconstructed." : note;
        }
        // Audio menu text: codec, object format when the profile says so, channel layout, language. The layout comes from the
        // demuxer's channel count only (a count is not a speaker map, so unusual counts are shown as "N ch").
        internal static string TrackLabel(MediaTrack track) {
            string text = Codec(Text(track.Codec));
            string profile = track.Profile ?? "";
            if (profile.IndexOf("Atmos", StringComparison.OrdinalIgnoreCase) >= 0) text += " Atmos";
            else if (profile.IndexOf("DTS:X", StringComparison.OrdinalIgnoreCase) >= 0) text += " DTS:X";
            string layout = track.Channels == 8 ? "7.1" : track.Channels == 6 ? "5.1" : track.Channels == 2 ? "stereo" : track.Channels == 1 ? "mono" : track.Channels > 0 ? track.Channels + " ch" : null;
            return text + (layout == null ? "" : " · " + layout) + (track.Language == null ? "" : " · " + track.Language);
        }
        static readonly Dictionary<string, string> LanguageNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "en", "English" }, { "eng", "English" }, { "hi", "Hindi" }, { "hin", "Hindi" }, { "ta", "Tamil" }, { "tam", "Tamil" }, { "te", "Telugu" }, { "tel", "Telugu" },
            { "fr", "French" }, { "fra", "French" }, { "fre", "French" }, { "de", "German" }, { "deu", "German" }, { "ger", "German" }, { "es", "Spanish" }, { "spa", "Spanish" },
            { "it", "Italian" }, { "ita", "Italian" }, { "pt", "Portuguese" }, { "por", "Portuguese" }, { "ja", "Japanese" }, { "jpn", "Japanese" }, { "ko", "Korean" }, { "kor", "Korean" },
            { "zh", "Chinese" }, { "zho", "Chinese" }, { "chi", "Chinese" }, { "cmn", "Mandarin" }, { "yue", "Cantonese" }, { "ru", "Russian" }, { "rus", "Russian" }, { "ar", "Arabic" }, { "ara", "Arabic" },
            { "nl", "Dutch" }, { "nld", "Dutch" }, { "dut", "Dutch" }, { "sv", "Swedish" }, { "swe", "Swedish" }, { "tr", "Turkish" }, { "tur", "Turkish" }, { "und", "Unknown language" }
        };
        // A readable language name for a container language tag. Unknown tags are shown as given (upper case), never guessed.
        internal static string Language(string code) {
            if (String.IsNullOrWhiteSpace(code)) return null;
            string key = code.Trim(), name;
            int dash = key.IndexOf('-');
            if (LanguageNames.TryGetValue(dash > 0 ? key.Substring(0, dash) : key, out name)) return name;
            return key.ToUpperInvariant();
        }
        static string Layout(int channels) {
            return channels == 8 ? "7.1" : channels == 6 ? "5.1" : channels == 2 ? "Stereo" : channels == 1 ? "Mono" : channels > 0 ? channels + " ch" : null;
        }
        // Audio menu row text next to the badges: language, then layout. The format itself is the badge.
        internal static string AudioCaption(MediaTrack track) {
            string language = Language(track.Language), layout = Layout(track.Channels);
            return String.Join(" · ", new[] { language, layout }.Where(x => x != null));
        }
        static string SubtitleFormat(string codec) {
            switch ((codec ?? "").ToLowerInvariant()) {
                case "subrip": case "srt": return "SRT";
                case "ass": case "ssa": return "ASS";
                case "hdmv_pgs_subtitle": return "PGS";
                case "dvd_subtitle": return "VobSub";
                case "webvtt": return "WebVTT";
                case "": return null;
                default: return codec.ToUpperInvariant();
            }
        }
        // Subtitle menu row: the authored title when the file has one (it carries SDH/forced/regional notes), otherwise the language.
        internal static string SubtitleLabel(MediaTrack track) {
            string name = !String.IsNullOrWhiteSpace(track.Title) ? track.Title.Trim() : Language(track.Language) ?? "Track " + track.Id;
            string format = SubtitleFormat(track.Codec);
            return format == null ? name : name + " · " + format;
        }
        internal static string Codec(string codec) {
            switch (codec) {
                case "h264":
                    return "H.264";
                case "hevc":
                    return "HEVC";
                case "truehd":
                    return "Dolby TrueHD";
                case "ac3":
                    return "Dolby Digital (AC-3)";
                case "eac3":
                    return "Dolby Digital Plus (E-AC-3)";
                case "dts":
                    return "DTS family";
                default:
                    return codec.ToUpperInvariant();
            }
        }
        internal static string SourceCodec(MediaTrack track) {
            string codec = Text(track.Codec), profile = Text(track.Profile);
            // Only the decoder's explicit profile identifies object metadata.
            // A TrueHD/E-AC-3 codec or marketing filename alone is insufficient.
            if (codec == "truehd" && profile == "Dolby TrueHD + Dolby Atmos")
                return "Dolby TrueHD + Dolby Atmos";
            return Codec(codec);
        }
    }

    internal static class Diagnostics {
        static string Kind(TrackKind kind) {
            switch (kind) {
                case TrackKind.Video:
                    return "video";
                case TrackKind.Audio:
                    return "audio";
                case TrackKind.Subtitle:
                    return "sub";
                default:
                    return "other";
            }
        }
        static string Number(double value) {
            return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        internal static string Source(IPlaybackBackend backend) {
            var text = new StringBuilder("SOURCE\r\n");
            text.AppendLine("Duration: " + Timecode.Clock(backend.Duration ?? -1));
            if (backend.Container != null)
                text.AppendLine(backend.Container.Summary);
            int count = 0;
            foreach (MediaTrack track in backend.Tracks) {
                if (++count > 64)
                    break;
                text.Append("#").Append(track.Id).Append(" ").Append(Kind(track.Kind)).Append(" · ").Append(SourcePresentation.Text(track.Codec));
                var facts = new List<KeyValuePair<string, string>>();
                if (track.Width > 0)
                    facts.Add(new KeyValuePair<string, string>("demux-w", Number(track.Width)));
                if (track.Height > 0)
                    facts.Add(new KeyValuePair<string, string>("demux-h", Number(track.Height)));
                if (track.FramesPerSecond > 0)
                    facts.Add(new KeyValuePair<string, string>("demux-fps", Number(track.FramesPerSecond)));
                if (track.Channels > 0)
                    facts.Add(new KeyValuePair<string, string>("demux-channel-count", track.Channels.ToString()));
                if (track.SampleRate > 0)
                    facts.Add(new KeyValuePair<string, string>("demux-samplerate", Number(track.SampleRate)));
                if (track.Language != null)
                    facts.Add(new KeyValuePair<string, string>("lang", track.Language));
                if (track.Title != null)
                    facts.Add(new KeyValuePair<string, string>("title", track.Title));
                foreach (var fact in facts)
                    text.Append(" · ").Append(fact.Key).Append(": ").Append(fact.Value.Length > 160 ? fact.Value.Substring(0, 160) : fact.Value);
                text.AppendLine();
            }
            VideoFormat video = backend.SourceVideo;
            if (video != null)
                text.AppendLine("Picture tags: " + SourcePresentation.Text(video.Primaries) + " · " + SourcePresentation.Text(video.Gamma) + " · " + SourcePresentation.Text(video.Levels) + " · " + SourcePresentation.Text(video.PixelFormat));
            return text.ToString();
        }
        internal static string Report(IPlaybackBackend backend, AudioSnapshot audio, DisplaySnapshot display, PictureMode picture, SoundMode sound) {
            var text = new StringBuilder(Source(backend));
            text.AppendLine("\r\nREQUESTED (UNVERIFIED)");
            text.AppendLine("Picture: " + picture + " · Sound: " + sound);
            text.AppendLine(Optimizer.Decide(picture, sound, audio).Reason);
            text.AppendLine("\r\nBACKEND OBSERVED");
            foreach (var reading in backend.Observations())
                text.AppendLine(reading.Key + ": " + reading.Value);
            text.AppendLine("Rebuffers after playback began: " + backend.Rebuffers);
            text.AppendLine("Latest backend seek completion: " + backend.LastSeekMilliseconds.ToString("0") + " ms (not physical A/V settling)");
            text.AppendLine("\r\nDEVICE API READINGS");
            text.AppendLine(display.Summary);
            text.AppendLine(audio.Summary);
            text.AppendLine("\r\nPHYSICAL OUTPUT");
            text.AppendLine("Receiver format, panel luminance/color, audible A/V sync and head tracking: unverified.");
            text.AppendLine("\r\nFIDELITY LIMITS");
            text.AppendLine("PCM may omit Atmos/DTS:X objects and the Windows mixer may remix/resample. No lossy re-encoding is requested. GPU HDR processing is not certified Dolby Vision or HDR10+ delivery. Profile 7 FEL reconstruction is not implemented. A software TrueHD object renderer exists and is checked offline, but it is not connected to playback: objects are omitted from what you hear. Source/decoder metadata is not proof of display consumption.");
            text.AppendLine("\r\nISOLATION");
            text.AppendLine("AppContainer · no network capabilities · selected read-only file handle · private inherited IPC · child processes blocked · bounded job memory · no playback history");
            return text.ToString();
        }
    }
}
