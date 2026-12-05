using System;
using System.Collections.Generic;
using System.Text;

namespace CineAdapt.Core {
    // What a display *advertises* in its EDID (base block + CTA-861 extension). This is a capability
    // declaration by the sink, not evidence of what the link negotiated or what was delivered, and it is
    // reported separately from every API reading. Serial numbers are never parsed or kept.
    internal sealed class EdidInfo {
        internal string Manufacturer, Name; internal int ProductCode, Year, WidthCm, HeightCm;
        internal bool Digital, ChecksumsValid, HasCtaExtension;
        internal int PreferredWidth, PreferredHeight; internal double PreferredHz;
        internal readonly List<AudioDescriptor> Audio = new List<AudioDescriptor>();
        internal string SpeakerAllocation;
        internal bool BasicAudio, YCbCr444, YCbCr422;
        internal bool SupportsSdrEotf, SupportsHdrGamma, SupportsPq, SupportsHlg, HdrStaticType1;
        internal double? MaxLuminance, MaxFrameAverage, MinLuminance;
        internal readonly List<string> Colorimetry = new List<string>();
        internal bool HasVideoCapabilityBlock;
        internal int? HdmiMaxTmdsMhz, HdmiForumMaxTmdsMhz; internal bool HdmiVsdb, HdmiForumVsdb, ScdcPresent, DeepColor30, DeepColor36, DeepColor48, DeepColor420Present;
        internal bool DolbyVisionBlock, Hdr10PlusBlock, Ycbcr420Blocks;
        internal int VideoModes;

        internal sealed class AudioDescriptor {
            internal int FormatCode, MaxChannels; internal byte Rates, Extra; internal string Format;
            internal string RateText { get { return RatesText(Rates); } }
            internal string DetailText {
                get {
                    if (FormatCode == 1) { var depths = new List<string>(); if ((Extra & 1) != 0) depths.Add("16"); if ((Extra & 2) != 0) depths.Add("20"); if ((Extra & 4) != 0) depths.Add("24"); return String.Join("/", depths) + "-bit"; }
                    if (FormatCode >= 2 && FormatCode <= 8) return "max " + (Extra * 8) + " kbit/s";
                    return "format byte 0x" + Extra.ToString("X2");
                }
            }
            public override string ToString() { return Format + " · up to " + MaxChannels + " ch · " + RateText + " · " + DetailText; }
        }

        static string RatesText(byte rates) {
            var names = new[] { "32", "44.1", "48", "88.2", "96", "176.4", "192" }; var list = new List<string>();
            for (int i = 0; i < names.Length; i++) if ((rates & (1 << i)) != 0) list.Add(names[i]);
            return String.Join("/", list) + " kHz";
        }
        static string FormatName(int code) {
            switch (code) {
                case 1: return "LPCM"; case 2: return "AC-3"; case 3: return "MPEG-1"; case 4: return "MP3"; case 5: return "MPEG-2"; case 6: return "AAC";
                case 7: return "DTS"; case 8: return "ATRAC"; case 9: return "DSD"; case 10: return "E-AC-3"; case 11: return "DTS-HD"; case 12: return "MAT (Dolby TrueHD)";
                case 13: return "DST"; case 14: return "WMA Pro"; default: return "format " + code;
            }
        }

        // Returns null when the data is not a plausible EDID. Reads at most four 128-byte blocks.
        internal static EdidInfo Parse(byte[] edid) {
            if (edid == null || edid.Length < 128 || edid.Length > 1024 || edid.Length % 128 != 0) return null;
            var header = new byte[] { 0, 255, 255, 255, 255, 255, 255, 0 };
            for (int i = 0; i < 8; i++) if (edid[i] != header[i]) return null;
            var info = new EdidInfo { ChecksumsValid = true };
            for (int block = 0; block < edid.Length / 128; block++) { int sum = 0; for (int i = 0; i < 128; i++) sum += edid[block * 128 + i]; if ((sum & 255) != 0) info.ChecksumsValid = false; }
            int m = (edid[8] << 8) | edid[9];
            info.Manufacturer = new string(new[] { (char)('A' + ((m >> 10) & 31) - 1), (char)('A' + ((m >> 5) & 31) - 1), (char)('A' + (m & 31) - 1) });
            info.ProductCode = edid[10] | (edid[11] << 8);
            info.Year = edid[17] + 1990; info.Digital = (edid[20] & 0x80) != 0; info.WidthCm = edid[21]; info.HeightCm = edid[22];
            for (int d = 54; d < 126; d += 18) {
                if (edid[d] != 0 || edid[d + 1] != 0) {
                    if (info.PreferredWidth == 0) {
                        double clock = (edid[d] | (edid[d + 1] << 8)) * 10000.0;
                        int hActive = edid[d + 2] | ((edid[d + 4] & 0xF0) << 4), hBlank = edid[d + 3] | ((edid[d + 4] & 0x0F) << 8);
                        int vActive = edid[d + 5] | ((edid[d + 7] & 0xF0) << 4), vBlank = edid[d + 6] | ((edid[d + 7] & 0x0F) << 8);
                        info.PreferredWidth = hActive; info.PreferredHeight = vActive;
                        if ((hActive + hBlank) > 0 && (vActive + vBlank) > 0) info.PreferredHz = clock / ((hActive + hBlank) * (double)(vActive + vBlank));
                    }
                } else if (edid[d + 3] == 0xFC) {
                    var text = new StringBuilder(); for (int i = 5; i < 18 && edid[d + i] != 0x0A; i++) text.Append((char)edid[d + i]);
                    info.Name = text.ToString().Trim();
                }
            }
            for (int block = 1; block < edid.Length / 128; block++) {
                int o = block * 128;
                if (edid[o] != 0x02) continue;
                info.HasCtaExtension = true;
                int end = Math.Min((int)edid[o + 2], 127); byte flags = edid[o + 3];
                info.BasicAudio |= (flags & 0x40) != 0; info.YCbCr444 |= (flags & 0x20) != 0; info.YCbCr422 |= (flags & 0x10) != 0;
                int p = o + 4;
                while (p < o + end) {
                    int tag = edid[p] >> 5, length = edid[p] & 31;
                    if (p + 1 + length > o + 128) break;
                    info.ReadDataBlock(edid, p + 1, tag, length);
                    p += 1 + length;
                }
            }
            return info;
        }

        void ReadDataBlock(byte[] e, int s, int tag, int length) {
            switch (tag) {
                case 1:
                    for (int i = 0; i + 2 < length; i += 3) {
                        int code = (e[s + i] >> 3) & 15;
                        Audio.Add(new AudioDescriptor { FormatCode = code, Format = FormatName(code), MaxChannels = (e[s + i] & 7) + 1, Rates = (byte)(e[s + i + 1] & 0x7F), Extra = e[s + i + 2] });
                    }
                    break;
                case 2: VideoModes += length; break;
                case 3:
                    if (length >= 3) {
                        int oui = e[s] | (e[s + 1] << 8) | (e[s + 2] << 16);
                        if (oui == 0x000C03) {
                            HdmiVsdb = true;
                            if (length >= 6) { byte f = e[s + 5]; DeepColor30 = (f & 0x10) != 0; DeepColor36 = (f & 0x20) != 0; DeepColor48 = (f & 0x40) != 0; }
                            if (length >= 7) HdmiMaxTmdsMhz = e[s + 6] * 5;
                        } else if (oui == 0xC45DD8) {
                            HdmiForumVsdb = true;
                            if (length >= 5) HdmiForumMaxTmdsMhz = e[s + 4] * 5;
                            if (length >= 6) ScdcPresent = (e[s + 5] & 0x80) != 0;
                            if (length >= 7) DeepColor420Present = (e[s + 6] & 0x07) != 0;
                        }
                    }
                    break;
                case 4:
                    if (length >= 3) {
                        var names = new[] { "FL/FR", "LFE", "FC", "RL/RR", "RC", "FLC/FRC", "RLC/RRC", "FLW/FRW", "FLH/FRH", "TC", "FCH" }; var list = new List<string>(); int mask = e[s] | ((e[s + 1] & 7) << 8);
                        for (int i = 0; i < names.Length; i++) if ((mask & (1 << i)) != 0) list.Add(names[i]);
                        SpeakerAllocation = String.Join(" ", list);
                    }
                    break;
                case 7:
                    if (length < 1) break;
                    int ext = e[s];
                    if (ext == 0) HasVideoCapabilityBlock = true;
                    else if (ext == 5 && length >= 3) {
                        var names = new[] { "xvYCC601", "xvYCC709", "sYCC601", "opYCC601", "opRGB", "BT.2020 cYCC", "BT.2020 YCC", "BT.2020 RGB" };
                        for (int i = 0; i < 8; i++) if ((e[s + 1] & (1 << i)) != 0) Colorimetry.Add(names[i]);
                    } else if (ext == 6 && length >= 3) {
                        byte eotf = e[s + 1]; SupportsSdrEotf = (eotf & 1) != 0; SupportsHdrGamma = (eotf & 2) != 0; SupportsPq = (eotf & 4) != 0; SupportsHlg = (eotf & 8) != 0;
                        HdrStaticType1 = (e[s + 2] & 1) != 0;
                        if (length >= 4 && e[s + 3] != 0) MaxLuminance = 50.0 * Math.Pow(2, e[s + 3] / 32.0);
                        if (length >= 5 && e[s + 4] != 0) MaxFrameAverage = 50.0 * Math.Pow(2, e[s + 4] / 32.0);
                        if (length >= 6 && MaxLuminance.HasValue && e[s + 5] != 0) MinLuminance = MaxLuminance.Value * Math.Pow(e[s + 5] / 255.0, 2) / 100.0;
                    } else if (ext == 14 || ext == 15) Ycbcr420Blocks = true;
                    else if (ext == 1 && length >= 4) {
                        int oui = e[s + 1] | (e[s + 2] << 8) | (e[s + 3] << 16);
                        if (oui == 0x00D046) DolbyVisionBlock = true; else if (oui == 0x90848B) Hdr10PlusBlock = true;
                    }
                    break;
            }
        }

        internal string Summary {
            get {
                var text = new StringBuilder();
                text.AppendLine((Name ?? "(unnamed)") + " · " + Manufacturer + " product 0x" + ProductCode.ToString("X4") + " · made " + Year + " · " + (Digital ? "digital" : "analog") + " input · " + WidthCm + "×" + HeightCm + " cm");
                if (PreferredWidth > 0) text.AppendLine("Preferred timing: " + PreferredWidth + "×" + PreferredHeight + " at " + PreferredHz.ToString("0.##") + " Hz");
                text.AppendLine("Block checksums valid: " + ChecksumsValid + " · CTA-861 extension: " + HasCtaExtension);
                if (HdmiVsdb || HdmiForumVsdb) text.AppendLine("HDMI: " + (HdmiVsdb ? "HDMI VSDB" : "") + (HdmiMaxTmdsMhz.HasValue ? " max TMDS " + HdmiMaxTmdsMhz + " MHz" : "") + (HdmiForumVsdb ? " · HDMI Forum VSDB" + (HdmiForumMaxTmdsMhz.HasValue ? " max TMDS " + HdmiForumMaxTmdsMhz + " MHz" : "") + (ScdcPresent ? " · SCDC" : "") : "") + " · deep colour " + (DeepColor30 ? "30 " : "") + (DeepColor36 ? "36 " : "") + (DeepColor48 ? "48 " : "") + "bit RGB/4:4:4 flags");
                text.AppendLine("HDR static metadata: " + (SupportsPq || SupportsHlg || SupportsHdrGamma ? (SupportsPq ? "PQ (ST 2084) " : "") + (SupportsHlg ? "HLG " : "") + (SupportsHdrGamma ? "HDR gamma " : "") + (HdrStaticType1 ? "· type 1" : "") : "not advertised")
                    + (MaxLuminance.HasValue ? " · max " + MaxLuminance.Value.ToString("0") + " nits" : "") + (MaxFrameAverage.HasValue ? " · frame-avg " + MaxFrameAverage.Value.ToString("0") + " nits" : "") + (MinLuminance.HasValue ? " · min " + MinLuminance.Value.ToString("0.####") + " nits" : ""));
                text.AppendLine("Colorimetry: " + (Colorimetry.Count == 0 ? "not advertised" : String.Join(", ", Colorimetry)) + " · Dolby Vision block: " + DolbyVisionBlock + " · HDR10+ block: " + Hdr10PlusBlock);
                text.AppendLine("Advertised audio (sink declaration, not delivery): " + (Audio.Count == 0 ? "none" : ""));
                foreach (var d in Audio) text.AppendLine("  " + d);
                if (SpeakerAllocation != null) text.AppendLine("Speaker allocation: " + SpeakerAllocation);
                return text.ToString();
            }
        }
    }
}
