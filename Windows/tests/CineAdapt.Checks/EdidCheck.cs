using System;
using System.Linq;
using System.Text;

namespace CineAdapt.Windows {
    // Unit checks for the EDID parser against a synthetic display with known contents.
    internal static class EdidCheck {
        // 2-block EDID: 4K60 timing, "TEST TV", CTA-861 with LPCM/AC-3/E-AC-3/MAT, speakers, HDMI and HDMI Forum VSDBs,
        // HDR static metadata (SDR+PQ+HLG, ~1000 nits), BT.2020 colorimetry and a Dolby Vision VSVDB.
        internal static byte[] Synthetic() {
            var e = new byte[256];
            byte[] header = { 0, 255, 255, 255, 255, 255, 255, 0 }; Array.Copy(header, e, 8);
            e[8] = 0x63; e[9] = 0x3A; e[10] = 0x34; e[11] = 0x12; e[17] = 34; e[18] = 1; e[19] = 4; e[20] = 0x80; e[21] = 121; e[22] = 68;
            int d = 54; e[d] = 0x08; e[d + 1] = 0xE8; e[d + 2] = 0x00; e[d + 3] = 0x30; e[d + 4] = 0xF2; e[d + 5] = 0x70; e[d + 6] = 0x5A; e[d + 7] = 0x80;
            d = 72; e[d + 3] = 0xFC; var name = Encoding.ASCII.GetBytes("TEST TV\n      "); Array.Copy(name, 0, e, d + 5, 13);
            e[126] = 1;
            int o = 128; e[o] = 0x02; e[o + 1] = 3; e[o + 3] = 0x70; int p = o + 4;
            byte[][] blocks = {
                new byte[] { 0x2C, 0x0F, 0x57, 0x07,  0x15, 0x07, 0x50,  0x57, 0x07, 0x01,  0x67, 0x04, 0x01 },
                new byte[] { 0x83, 0x0F, 0x00, 0x00 },
                new byte[] { 0x67, 0x03, 0x0C, 0x00, 0x10, 0x00, 0xB0, 0x3C },
                new byte[] { 0x67, 0xD8, 0x5D, 0xC4, 0x01, 0x78, 0x80, 0x07 },
                new byte[] { 0xE6, 0x06, 0x0D, 0x01, 0x8A, 0x78, 0x20 },
                new byte[] { 0xE3, 0x05, 0xC0, 0x00 },
                new byte[] { 0xE6, 0x01, 0x46, 0xD0, 0x00, 0x00, 0x00 },
            };
            foreach (var block in blocks) { Array.Copy(block, 0, e, p, block.Length); p += block.Length; }
            e[o + 2] = (byte)(p - o);
            for (int b = 0; b < 2; b++) { int sum = 0; for (int i = 0; i < 127; i++) sum += e[b * 128 + i]; e[b * 128 + 127] = (byte)((256 - (sum & 255)) & 255); }
            return e;
        }

        internal static void Verify(Action<bool, string> assert) {
            var edid = Synthetic(); var info = CineAdapt.Core.EdidInfo.Parse(edid);
            assert(info != null && info.ChecksumsValid && info.Manufacturer == "XYZ" && info.ProductCode == 0x1234 && info.Name == "TEST TV" && info.Digital, "EDID identity, name and checksums parse");
            assert(info != null && info.PreferredWidth == 3840 && info.PreferredHeight == 2160 && Math.Abs(info.PreferredHz - 60) < 0.01, "EDID preferred 4K60 timing parses");
            assert(info != null && info.Audio.Count == 4 && info.Audio[3].Format == "MAT (Dolby TrueHD)" && info.Audio[3].MaxChannels == 8 && info.Audio[0].RateText.Contains("192") && info.Audio[0].DetailText.Contains("24") && info.SpeakerAllocation == "FL/FR LFE FC RL/RR", "EDID audio descriptors and speaker allocation parse");
            assert(info != null && info.SupportsPq && info.SupportsHlg && info.SupportsSdrEotf && info.MaxLuminance > 990 && info.MaxLuminance < 1001 && info.MinLuminance > 0 && info.Colorimetry.Contains("BT.2020 RGB") && info.DolbyVisionBlock && !info.Hdr10PlusBlock, "EDID HDR static metadata, colorimetry and Dolby Vision block parse");
            assert(info != null && info.HdmiMaxTmdsMhz == 300 && info.HdmiForumMaxTmdsMhz == 600 && info.ScdcPresent && info.DeepColor30 && info.DeepColor36, "EDID HDMI and HDMI Forum capabilities parse");
            var corrupt = (byte[])edid.Clone(); corrupt[200] ^= 0x55;
            var corruptInfo = CineAdapt.Core.EdidInfo.Parse(corrupt);
            assert(CineAdapt.Core.EdidInfo.Parse(new byte[128]) == null && CineAdapt.Core.EdidInfo.Parse(edid.Take(100).ToArray()) == null && corruptInfo != null && !corruptInfo.ChecksumsValid, "malformed EDID is rejected and a bad checksum is reported, not hidden");
        }
    }
}
