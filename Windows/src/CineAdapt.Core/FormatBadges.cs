using System;
using System.Collections.Generic;
using System.Linq;

namespace CineAdapt.Core {
    // Which format badge (logo) describes what. Keys name a badge; the App draws it. Badges say what a track or picture
    // *contains* (a source fact read from the container and decoder), never what a display or receiver confirmed.
    // A key of the form "text:XYZ" is a plain outlined label for formats with no logo (FLAC, AAC, PCM, 1080p, ...).
    internal static class FormatBadges {
        internal const string DolbyDigital = "dolby-digital", DolbyDigitalPlus = "dolby-digital-plus", DolbyTrueHd = "dolby-truehd", DolbyAtmos = "dolby-atmos",
            DolbyVision = "dolby-vision", Dts = "dts", DtsHdMa = "dts-hd-ma", DtsHdHra = "dts-hd-hra", DtsX = "dts-x", Hdr10 = "hdr10", Hlg = "hlg";

        // Audio track -> badges, most specific first. Object formats are only claimed from an explicit profile
        // (an E-AC-3 or TrueHD codec name alone is not evidence of Atmos).
        internal static string[] Audio(MediaTrack track) {
            string codec = (track.Codec ?? "").ToLowerInvariant(), profile = track.Profile ?? "";
            bool atmos = profile.IndexOf("Atmos", StringComparison.OrdinalIgnoreCase) >= 0;
            switch (codec) {
                case "truehd": return atmos ? new[] { DolbyTrueHd, DolbyAtmos } : new[] { DolbyTrueHd };
                case "eac3": return atmos ? new[] { DolbyDigitalPlus, DolbyAtmos } : new[] { DolbyDigitalPlus };
                case "ac3": return new[] { DolbyDigital };
                case "dts":
                    if (profile.IndexOf("DTS:X", StringComparison.OrdinalIgnoreCase) >= 0) return new[] { DtsX };
                    if (profile.IndexOf("HD MA", StringComparison.OrdinalIgnoreCase) >= 0) return new[] { DtsHdMa };
                    if (profile.IndexOf("HD HRA", StringComparison.OrdinalIgnoreCase) >= 0) return new[] { DtsHdHra };
                    return new[] { Dts };
                case "": return new string[0];
                case "pcm_s16le": case "pcm_s24le": case "pcm_s32le": case "pcm": return new[] { "text:PCM" };
                default: return new[] { "text:" + codec.ToUpperInvariant() };
            }
        }

        // Picture -> badges: resolution class, then dynamic range. Dolby Vision is a source fact from the container;
        // HDR10 is shown for it only when the decoder reports a PQ base layer.
        internal static string[] Picture(MediaTrack video, string gamma) {
            var keys = new List<string>();
            if (video == null) return keys.ToArray();
            if (video.Height >= 2000 || video.Width >= 3800) keys.Add("text:4K");
            else if (video.Height >= 1000 || video.Width >= 1900) keys.Add("text:1080p");
            else if (video.Height >= 700) keys.Add("text:720p");
            if (video.DolbyVisionProfile > 0) keys.Add(DolbyVision);
            if (gamma == "pq" && video.DolbyVisionProfile != 5) keys.Add(Hdr10);
            else if (gamma == "hlg") keys.Add(Hlg);
            else if (gamma != null && gamma != "pq" && video.DolbyVisionProfile == 0) keys.Add("text:SDR"); // gamma known and not HDR
            return keys.ToArray();
        }

        // Words for assistive technology and tooltips: a logo alone is never the only description.
        internal static string Name(string key) {
            switch (key) {
                case DolbyDigital: return "Dolby Digital";
                case DolbyDigitalPlus: return "Dolby Digital Plus";
                case DolbyTrueHd: return "Dolby TrueHD";
                case DolbyAtmos: return "Dolby Atmos";
                case DolbyVision: return "Dolby Vision";
                case Dts: return "DTS";
                case DtsHdMa: return "DTS-HD Master Audio";
                case DtsHdHra: return "DTS-HD High Resolution Audio";
                case DtsX: return "DTS:X";
                case Hdr10: return "HDR10";
                case Hlg: return "Hybrid Log-Gamma HDR";
                default: return key != null && key.StartsWith("text:", StringComparison.Ordinal) ? key.Substring(5) : key;
            }
        }
    }
}
