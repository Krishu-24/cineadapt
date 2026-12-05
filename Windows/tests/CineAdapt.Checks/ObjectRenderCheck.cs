using System;
using System.Collections.Generic;
using System.Text;
using CineAdapt.Core;

namespace CineAdapt.Windows {
    // Numerical checks for the object renderer on synthetic blocks (no helper, no fixture files), plus the
    // summary used when real decoded fixtures are rendered.
    internal static class ObjectRenderCheck {
        const int Full = 8388608;

        static ObjectBlock Block(ulong start, int frames, int bed, int lanes, byte[] speakers, Func<int, int, int> sample, params ObjectEvent[] events) {
            var b = new ObjectBlock { Start = start, Frames = frames, Lanes = lanes, Bed = bed, Speakers = speakers, Pcm = new int[frames * lanes], Events = events };
            for (int f = 0; f < frames; f++) for (int l = 0; l < lanes; l++) b.Pcm[f * lanes + l] = sample(f, l);
            return b;
        }

        static ObjectEvent At(ulong frame, int lane, float right, float front, float up, int gainDb, int ramp) {
            return new ObjectEvent { Frame = frame, Lane = lane, Right = right, Front = front, Up = up, GainDb = gainDb, Ramp = ramp };
        }

        static bool Throws(Action action) {
            try { action(); return false; } catch (FormatException) { return true; }
        }

        internal static void Verify(Action<bool, string> assert) {
            VerifyDolbyVisionReporting(assert);
            // Bed fold: centre splits at -3 dB, left stays left, LFE is omitted, height folds to its side.
            var bed = new ObjectRenderer(ObjectOutput.Speakers).Render(Block(0, 4, 4, 4, new byte[] { 0, 2, 3, 8 }, (f, l) => l == 0 || l == 1 ? Full / 2 : l == 2 ? Full : 0));
            assert(Math.Abs(bed[0] - 0.85355339f) < 1e-4f && Math.Abs(bed[1] - 0.35355339f) < 1e-4f, "object renderer: bed fold puts left on left, centre at -3 dB on both, drops LFE");
            var height = new ObjectRenderer(ObjectOutput.Speakers).Render(Block(0, 1, 2, 2, new byte[] { 8, 9 }, (f, l) => l == 0 ? Full : 0));
            assert(Math.Abs(height[0] - 0.5f) < 1e-5f && height[1] == 0, "object renderer: front-left height channel folds to left only at -6 dB");

            // Object panning is constant power across the sweep.
            bool constant = true; float worst = 0;
            foreach (float r in new[] { -1f, -0.5f, 0f, 0.5f, 1f }) {
                var renderer = new ObjectRenderer(ObjectOutput.Speakers);
                var o = renderer.Render(Block(0, 1, 0, 1, new byte[0], (f, l) => Full, At(0, 0, r, 1, 0, 0, 0)));
                float power = o[0] * o[0] + o[1] * o[1]; worst = Math.Max(worst, Math.Abs(power - 1f));
                if (Math.Abs(power - 1f) > 1e-4f) constant = false;
            }
            assert(constant, "object renderer: constant-power pan, worst deviation " + worst.ToString("0.0e+0"));
            var hard = new ObjectRenderer(ObjectOutput.Speakers).Render(Block(0, 1, 0, 1, new byte[0], (f, l) => Full, At(0, 0, 1, 1, 0, 0, 0)));
            assert(Math.Abs(hard[0]) < 1e-5f && Math.Abs(hard[1] - 1f) < 1e-5f, "object renderer: object at full right is right-only");

            // Objects are silent until their first gain event, and -128 dB means off.
            var silent = new ObjectRenderer(ObjectOutput.Speakers).Render(Block(0, 8, 0, 1, new byte[0], (f, l) => Full));
            assert(silent[0] == 0 && silent[1] == 0, "object renderer: an object with no gain event is silent");
            var off = new ObjectRenderer(ObjectOutput.Speakers).Render(Block(0, 8, 0, 1, new byte[0], (f, l) => Full, At(0, 0, 0, 1, 0, -128, 0)));
            assert(off[0] == 0 && off[1] == 0, "object renderer: gain -128 is silence");

            // Gain ramp reaches -6.02 dB linearly in amplitude over the ramp length.
            var ramp = new ObjectRenderer(ObjectOutput.Speakers).Render(Block(0, 100, 0, 1, new byte[0], (f, l) => Full, At(0, 0, 1, 1, 0, 0, 0), At(20, 0, 1, 1, 0, -6, 40)));
            float target = (float)Math.Pow(10, -6 / 20.0);
            assert(Math.Abs(ramp[2 * 10 + 1] - 1f) < 1e-5f && Math.Abs(ramp[2 * 99 + 1] - target) < 1e-4f && Math.Abs(ramp[2 * 40 + 1] - (1f + (target - 1f) * 0.5f)) < 1e-3f, "object renderer: gain ramp is linear to the target");

            // Headphones: an object half right reaches the left ear 20 samples later (parametric ITD), measured with an impulse.
            var hp = new ObjectRenderer(ObjectOutput.Headphones);
            var impulse = hp.Render(Block(0, 100, 0, 1, new byte[0], (f, l) => f == 5 ? Full : 0, At(0, 0, 0.5f, 1, 0, 0, 0)));
            int rightAt = -1, leftAt = -1;
            for (int f = 0; f < 100; f++) { if (rightAt < 0 && Math.Abs(impulse[2 * f + 1]) > 0.5f) rightAt = f; if (leftAt < 0 && Math.Abs(impulse[2 * f]) > 0.1f) leftAt = f; }
            assert(rightAt == 5 && leftAt == 25, "object renderer: headphone far ear is delayed (near ear at frame " + rightAt + ", far ear at " + leftAt + ")");
            var speakersImpulse = new ObjectRenderer(ObjectOutput.Speakers).Render(Block(0, 100, 0, 1, new byte[0], (f, l) => f == 5 ? Full : 0, At(0, 0, 0.5f, 1, 0, 0, 0)));
            assert(Math.Abs(speakersImpulse[2 * 5] - 0.38268343f) < 1e-4f && Math.Abs(speakersImpulse[2 * 5 + 1] - 0.92387953f) < 1e-4f, "object renderer: speaker output has the level difference and no inter-channel delay");

            // Rendering in different block sizes yields identical samples (state carries across blocks).
            var whole = new ObjectRenderer(ObjectOutput.Headphones).Render(Block(0, 150, 2, 4, new byte[] { 0, 1 }, (f, l) => (f * 37 + l * 11) % 4001 * 997 - 2000000,
                At(0, 2, -0.7f, 0.5f, 0, 0, 0), At(60, 2, 0.4f, -0.5f, 0.3f, -3, 50), At(0, 3, 0.9f, 1, 0, -2, 0)));
            var split = new List<float>(); var chunked = new ObjectRenderer(ObjectOutput.Headphones);
            func(0, 37); func(37, 50); func(87, 63);
            void func(int from, int count) {
                var events = new List<ObjectEvent>();
                if (from == 0) { events.Add(At(0, 2, -0.7f, 0.5f, 0, 0, 0)); events.Add(At(60, 2, 0.4f, -0.5f, 0.3f, -3, 50)); events.Add(At(0, 3, 0.9f, 1, 0, -2, 0)); }
                split.AddRange(chunked.Render(Block((ulong)from, count, 2, 4, new byte[] { 0, 1 }, (f, l) => ((f + from) * 37 + l * 11) % 4001 * 997 - 2000000, events.ToArray())));
            }
            bool same = split.Count == whole.Length;
            for (int i = 0; same && i < whole.Length; i++) if (Math.Abs(split[i] - whole[i]) > 1e-6f) same = false;
            assert(same, "object renderer: output is independent of block boundaries");

            // Untrusted values and timeline faults are rejected.
            assert(Throws(() => { var r = new ObjectRenderer(ObjectOutput.Speakers); r.Render(Block(0, 4, 0, 1, new byte[0], (f, l) => 0)); r.Render(Block(9, 4, 0, 1, new byte[0], (f, l) => 0)); }), "object renderer: a gap in source frames is rejected");
            assert(Throws(() => { var r = new ObjectRenderer(ObjectOutput.Speakers); r.Render(Block(0, 4, 1, 2, new byte[] { 0 }, (f, l) => 0)); r.Render(Block(4, 4, 1, 2, new byte[] { 1 }, (f, l) => 0)); }), "object renderer: a bed layout change is rejected");
            var record = new byte[ObjectBlocks.RecordSize];
            BitConverter.GetBytes((ushort)4).CopyTo(record, 16); BitConverter.GetBytes((ushort)2).CopyTo(record, 18); BitConverter.GetBytes((ushort)1).CopyTo(record, 20); BitConverter.GetBytes((ushort)1).CopyTo(record, 22);
            record[24] = 0; record[10280 + 10] = 1; record[10280 + 11] = 0; BitConverter.GetBytes(0.5f).CopyTo(record, 10280 + 12); BitConverter.GetBytes(1f).CopyTo(record, 10280 + 16);
            assert(ObjectBlocks.Parse(record, record.Length).Count == 1, "object block parser: a well-formed record is accepted");
            var nan = (byte[])record.Clone(); BitConverter.GetBytes(float.NaN).CopyTo(nan, 10280 + 12);
            var farFrame = (byte[])nan.Clone(); BitConverter.GetBytes(0.5f).CopyTo(farFrame, 10280 + 12); BitConverter.GetBytes(5000UL).CopyTo(farFrame, 10280);
            var badLane = (byte[])record.Clone(); badLane[10280 + 10] = 0;
            var dupBed = (byte[])record.Clone(); BitConverter.GetBytes((ushort)2).CopyTo(dupBed, 20); BitConverter.GetBytes((ushort)3).CopyTo(dupBed, 18); dupBed[25] = 0; BitConverter.GetBytes((ushort)0).CopyTo(dupBed, 22);
            assert(Throws(() => ObjectBlocks.Parse(nan, nan.Length)) && Throws(() => ObjectBlocks.Parse(farFrame, farFrame.Length)) && Throws(() => ObjectBlocks.Parse(badLane, badLane.Length))
                && Throws(() => ObjectBlocks.Parse(dupBed, dupBed.Length)) && Throws(() => ObjectBlocks.Parse(record, record.Length - 1)), "object block parser: NaN pose, far-future event, event on a bed lane, duplicate speaker and a partial record are rejected");
        }

        // Dolby Vision source reporting (kept here with the other synthetic-data checks).
        static void VerifyDolbyVisionReporting(Action<bool, string> assert) {
            var tracks = MpvBackend.ParseTracks(Json.Read("[{\"id\":1,\"type\":\"video\",\"codec\":\"hevc\",\"dolby-vision-profile\":8,\"dolby-vision-level\":6},{\"id\":2,\"type\":\"video\",\"codec\":\"hevc\"}]"));
            assert(tracks.Count == 2 && tracks[0].DolbyVisionProfile == 8 && tracks[0].DolbyVisionLevel == 6 && tracks[1].DolbyVisionProfile == 0, "Dolby Vision profile and level are read from the demuxer's track list, absent means 0");
            var atmos = new MediaTrack { Codec = "truehd", Profile = "Dolby TrueHD + Dolby Atmos", Channels = 8, Language = "en" };
            var plain = new MediaTrack { Codec = "eac3", Channels = 6, Language = "hi" };
            assert(SourcePresentation.TrackLabel(atmos).Contains("Atmos") && SourcePresentation.TrackLabel(atmos).Contains("7.1") && SourcePresentation.TrackLabel(atmos).EndsWith("en") && !SourcePresentation.TrackLabel(plain).Contains("Atmos") && SourcePresentation.TrackLabel(plain).Contains("5.1"), "audio menu labels show Atmos from the codec profile and the channel layout");
            Func<string[], string> join = k => String.Join(",", k);
            assert(join(FormatBadges.Audio(atmos)) == "dolby-truehd,dolby-atmos" && join(FormatBadges.Audio(plain)) == "dolby-digital-plus" && join(FormatBadges.Audio(new MediaTrack { Codec = "eac3", Profile = "Dolby Digital Plus + Dolby Atmos" })) == "dolby-digital-plus,dolby-atmos" && join(FormatBadges.Audio(new MediaTrack { Codec = "ac3" })) == "dolby-digital", "audio badges: Atmos only from an explicit profile, never from the codec name");
            assert(join(FormatBadges.Audio(new MediaTrack { Codec = "dts", Profile = "DTS-HD MA" })) == "dts-hd-ma" && join(FormatBadges.Audio(new MediaTrack { Codec = "dts", Profile = "DTS:X" })) == "dts-x" && join(FormatBadges.Audio(new MediaTrack { Codec = "dts" })) == "dts" && join(FormatBadges.Audio(new MediaTrack { Codec = "flac" })) == "text:FLAC", "DTS family and plain-text audio badges");
            var uhd = new MediaTrack { Codec = "hevc", Width = 3840, Height = 2076, DolbyVisionProfile = 8 };
            assert(join(FormatBadges.Picture(uhd, "pq")) == "text:4K,dolby-vision,hdr10" && join(FormatBadges.Picture(new MediaTrack { Codec = "hevc", Width = 3840, Height = 2160, DolbyVisionProfile = 5 }, "pq")) == "text:4K,dolby-vision" && join(FormatBadges.Picture(new MediaTrack { Codec = "h264", Width = 1920, Height = 1080 }, "bt.1886")) == "text:1080p,text:SDR" && join(FormatBadges.Picture(new MediaTrack { Codec = "hevc", Width = 3840, Height = 2160 }, "hlg")) == "text:4K,hlg", "picture badges: Dolby Vision from the container, HDR10 only with a PQ base, none claimed without evidence");
            assert(SourcePresentation.Language("eng") == "English" && SourcePresentation.Language("hi") == "Hindi" && SourcePresentation.Language("qqq") == "QQQ" && SourcePresentation.Language(null) == null && SourcePresentation.AudioCaption(atmos) == "English · 7.1", "language names and audio captions; unknown tags are shown as given");
            assert(SourcePresentation.SubtitleLabel(new MediaTrack { Id = 5, Codec = "hdmv_pgs_subtitle", Language = "eng", Title = "English (SDH)" }) == "English (SDH) · PGS" && SourcePresentation.SubtitleLabel(new MediaTrack { Id = 6, Codec = "subrip", Language = "fra" }) == "French · SRT", "subtitle rows use the authored title, else the language, plus the format");
            assert(FormatBadges.Name("dolby-atmos") == "Dolby Atmos" && FormatBadges.Name("text:4K") == "4K", "every badge has a words-only name for tooltips and assistive technology");
            bool loss8, loss7;
            string p8 = SourcePresentation.DolbyVisionNote(8, out loss8), p7 = SourcePresentation.DolbyVisionNote(7, out loss7);
            assert(p8.Contains("cannot signal Dolby Vision") && p8.Contains("HDR10 or SDR") && !loss8, "Dolby Vision 8 note states that only HDR10 or SDR is output and is not flagged as a loss");
            assert(p7.Contains("enhancement layer is not reconstructed") && loss7, "Dolby Vision 7 note flags the unreconstructed enhancement layer");
        }

        // Summary of one real decoded fixture rendered both ways; used by the objects command.
        internal static string Describe(List<ObjectBlock> blocks, out bool good) {
            var text = new StringBuilder(); good = blocks.Count > 0;
            // What the decoder actually delivered, before any rendering: bed labels, per-lane raw peak, first events.
            var peaks = new int[16]; int events = 0; var first = new List<string>();
            foreach (var block in blocks) {
                for (int f = 0; f < block.Frames; f++) for (int l = 0; l < block.Lanes; l++) peaks[l] = Math.Max(peaks[l], Math.Abs(block.Pcm[f * block.Lanes + l]));
                foreach (var e in block.Events) { events++; if (first.Count < 6) first.Add("f" + e.Frame + " lane" + e.Lane + " g" + e.GainDb + " r" + e.Ramp + " (" + e.Right.ToString("0.##") + "," + e.Front.ToString("0.##") + "," + e.Up.ToString("0.##") + ")"); }
            }
            text.Append("bed labels [" + String.Join(",", blocks[0].Speakers) + "], lane raw peaks [" + String.Join(",", new ArraySegment<int>(peaks, 0, blocks[0].Lanes)) + "], " + events + " events, first: " + String.Join("; ", first) + " | ");
            foreach (var output in new[] { ObjectOutput.Speakers, ObjectOutput.Headphones }) {
                var renderer = new ObjectRenderer(output); double energy = 0; ulong digest = 14695981039346656037UL;
                foreach (var block in blocks) {
                    var pcm = renderer.Render(block);
                    foreach (float v in pcm) { energy += v * v; digest = (digest ^ (uint)BitConverter.SingleToInt32Bits(v)) * 1099511628211UL; }
                }
                // The conformance streams are near-silent or digital silence (raw peaks are reported above), so the check is "finite; silent in gives silent out, anything else gives non-zero out", not loudness.
                bool inputSilent = true; foreach (int peak in peaks) if (peak != 0) inputSilent = false;
                bool audible = inputSilent ? energy == 0 : energy > 0;
                good &= audible && renderer.FramesRendered > 0 && float.IsFinite(renderer.Peak);
                text.Append(output + ": " + renderer.FramesRendered + " frames, " + blocks[0].Bed + " bed lanes + " + renderer.ObjectLanes + " object lanes, peak " + renderer.Peak.ToString("0.0e+0") + ", digest " + digest.ToString("x16") + "; ");
            }
            return text.ToString();
        }
    }
}
