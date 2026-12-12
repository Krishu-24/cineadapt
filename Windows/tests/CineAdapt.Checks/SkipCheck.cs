using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CineAdapt.Windows {
    // "Skip marked scenes": pure rules, the saved store, and the sandboxed player's real output on a timecoded fixture.
    internal static class SkipCheck {
        static readonly SkipRange[] Marked = { new SkipRange(0, 3), new SkipRange(10, 15), new SkipRange(20, 22.5), new SkipRange(36, 40) };

        internal static void Verify(Action<bool, string> assert) {
            var parsed = SkipRanges.Parse("00:12:30 - 00:13:48\r\n\r\n# comment\n1:02:03.5 \u2013 1:02:04\n11:00-11:30");
            assert(parsed.Valid && parsed.Merged == 0 && parsed.Ranges.Count == 3 && parsed.Ranges[0].Start == 660 && parsed.Ranges[0].End == 690 && parsed.Ranges[1].Start == 750 && parsed.Ranges[1].End == 828 && parsed.Ranges[2].Start == 3723.5,
                "marked scenes: hh:mm:ss, mm:ss, fractions and en dashes parse; blank and # lines are ignored; ranges are sorted");
            var merged = SkipRanges.Parse("00:01:00 - 00:02:00\n00:01:30 - 00:03:00\n00:03:00 - 00:04:00\n00:05:00 - 00:06:00");
            assert(merged.Valid && merged.Merged == 2 && merged.Ranges.Count == 2 && merged.Ranges[0].Start == 60 && merged.Ranges[0].End == 240,
                "marked scenes: overlapping and touching ranges merge into one");
            var bad = SkipRanges.Parse("00:61:00 - 00:62:00\n00:10:00 - 00:09:00\nhello\n00:01:00 00:02:00\n00:01:00 - \n1:2:3:4 - 1:00");
            assert(bad.Errors.Count == 6 && bad.Errors[0].StartsWith("Line 1:") && bad.Errors[0].Contains("below 60") && bad.Errors[1].Contains("must be after")
                && bad.Errors[2].StartsWith("Line 3:") && bad.Errors[3].Contains("one start - end") && bad.Errors[4].Contains("missing") && bad.Errors[5].StartsWith("Line 6:"),
                "marked scenes: invalid lines report their line number and what is wrong");
            assert(SkipRanges.Format(merged.Ranges) == "00:01:00 - 00:04:00" + Environment.NewLine + "00:05:00 - 00:06:00" && SkipRanges.Time(3723.5) == "01:02:03.500",
                "marked scenes: saved ranges are shown back in the editor format");
            var ranges = Marked.ToList();
            assert(SkipRanges.Land(ranges, 5, 7) == 7 && SkipRanges.Land(ranges, 5, 25) == 25 && SkipRanges.Land(ranges, 30, 16) == 16,
                "marked scenes: a seek that lands in safe content keeps its destination");
            assert(SkipRanges.Land(ranges, 5, 12) == 15 && SkipRanges.Land(ranges, 12, 12) == 15 && SkipRanges.Land(ranges, 1, 1) == 3,
                "marked scenes: a forward seek into a range lands at its end");
            assert(SkipRanges.Land(ranges, 25, 21) == 18 && SkipRanges.Land(ranges, 16, 11) == 8 && SkipRanges.Land(ranges, 8, 1) == 3,
                "marked scenes: a backward seek into a range lands just before it; a range at the very beginning is left forwards");
            var close = new List<SkipRange> { new SkipRange(5, 10), new SkipRange(11, 15) };
            assert(SkipRanges.Land(close, 20, 12) == 10, "marked scenes: a backward landing never falls inside the previous range");
            assert(SkipRanges.Containing(ranges, 15) < 0 && SkipRanges.Containing(ranges, 10) == 1 && SkipRanges.NextAfter(ranges, 15) == 2,
                "marked scenes: a range's end is safe content, its start is not");
            var clipped = SkipRanges.Clip(new[] { new SkipRange(30, 50), new SkipRange(45, 60) }, 40);
            assert(clipped.Count == 1 && clipped[0].End == 40, "marked scenes: ranges past the end of the movie are clipped or ignored");

            // The store: per movie file, across movies, and cleared from the editor.
            string folder = Path.Combine(Path.GetTempPath(), "cineadapt-skip-check-" + Guid.NewGuid().ToString("N"));
            try {
                string file = Path.Combine(folder, "marked-scenes.json");
                var store = new SkipStore(file);
                assert(store.Enabled && store.Ranges(@"E:\mov\Clayface.mkv", 1000).Count == 0, "marked scenes store: starts empty with skipping on");
                store.SetRanges(@"E:\mov\Clayface.mkv", 1000, merged.Ranges);
                store.SetRanges(@"E:\mov\Other.mkv", 2000, new[] { new SkipRange(1, 2) });
                store.Enabled = false;
                var reopened = new SkipStore(file);
                assert(!reopened.Enabled && reopened.Ranges(@"D:\moved\clayface.MKV", 1000).Count == 2 && reopened.Ranges(@"E:\mov\Clayface.mkv", 1001).Count == 0,
                    "marked scenes store: ranges and the setting survive a restart; a moved file keeps its ranges; a different file does not share them");
                assert(reopened.Active(@"E:\mov\Clayface.mkv", 1000).Count == 0 && reopened.Ranges(@"E:\mov\Clayface.mkv", 1000).Count == 2,
                    "marked scenes store: turning skipping off keeps the saved ranges but enforces none");
                reopened.Enabled = true;
                assert(reopened.Active(@"E:\mov\Clayface.mkv", 1000).Count == 2, "marked scenes store: turning skipping back on enforces the saved ranges again");
                string text = File.ReadAllText(file);
                assert(!text.Contains("Clayface", StringComparison.OrdinalIgnoreCase) && !text.Contains("\\") && !text.Contains("E:") && text.Contains(SkipStore.Key("x/clayface.mkv", 1000)),
                    "marked scenes store: no file name or path is written, only a hash and times");
                reopened.SetRanges(@"E:\mov\Clayface.mkv", 1000, new SkipRange[0]);
                assert(new SkipStore(file).Ranges(@"E:\mov\Clayface.mkv", 1000).Count == 0 && new SkipStore(file).MovieCount == 1 && !File.ReadAllText(file).Contains(SkipStore.Key("clayface.mkv", 1000)),
                    "marked scenes store: clearing removes the movie's entry and leaves other movies alone");
                File.WriteAllText(file, "{ not json");
                assert(new SkipStore(file).MovieCount == 0, "marked scenes store: a damaged file reads as empty");
            } finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
        }

        // ---- The sandboxed player on the timecoded fixture ----
        static Action<bool, string> check; static StringBuilder log;
        internal static async Task Playback(Action<bool, string> assert, StringBuilder report) {
            check = assert;
            log = report;
            string fixture = Path.Combine(Runtime.Root, "fixtures", "skip-timecode.mkv");
            assert(File.Exists(fixture), "marked-scene fixture is present (run generate-fixtures.ps1)");
            await NormalPlayback(fixture);
            await PausedSeeks(fixture);
            await PlayingSeeksAndToggle(fixture);
            await Reopen(fixture);
        }
        static PlaybackPlan Plan() {
            return Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot());
        }
        static string PrepareCapture() {
            string root = SandboxedProcess.CaptureRoot;
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(Path.Combine(root, "frames"));
            return root;
        }
        static MpvBackend watched;
        static async Task Until(Func<bool> condition, int milliseconds, string label) {
            var watch = Stopwatch.StartNew();
            while (!condition()) {
                if (watch.ElapsedMilliseconds > milliseconds) {
                    if (watched != null)
                        log.AppendLine("State at timeout: position " + watched.Position + ", eof " + Json.Write(watched.Property("eof-reached")) + ", pause " + Json.Write(watched.Property("pause")) + ", seeking " + Json.Write(watched.Property("seeking")) + ", jumps " + watched.Skip.Jumps + ", fault " + watched.Skip.Fault + "\n" + watched.HelperLog);
                    throw new Exception("FAIL: timed out waiting for " + label);
                }
                await Task.Delay(20);
            }
        }
        static async Task Quit(MpvBackend backend) {
            try { await backend.Request(new object[] { "quit" }, 3000); } catch (Exception) { }
            await Task.Delay(500); // let the helper flush the last frame and the audio file
        }
        static double Position(MpvBackend backend) {
            return backend.Position ?? -1;
        }
        static bool Near(double value, double expected) {
            return Math.Abs(value - expected) < 0.06;
        }

        // Normal playback from the start: the opening range, two middle ranges and the marked ending are never presented.
        static async Task NormalPlayback(string fixture) {
            string capture = PrepareCapture();
            using (var backend = new MpvBackend { CaptureForCheck = capture }) {
                watched = backend;
                await backend.SetSkipRanges(Marked);
                await backend.Open(fixture, Plan(), IntPtr.Zero, true, false, 0);
                await Until(() => Near(Position(backend), 3) && !backend.EndReached, 8000, "the opening range to be skipped");
                check(backend.Paused, "marked scenes: a range at the beginning is skipped before the first frame, without unpausing");
                await backend.SetPaused(false);
                await Until(() => backend.EndReached, 30000, "the end of playback");
                var skip = backend.Skip;
                log.AppendLine("Normal playback: end at " + Position(backend).ToString("0.000") + " s, jumps " + skip.Jumps);
                check(Near(Position(backend), 36) && skip.Jumps == 3 && skip.Fault == null, "marked scenes: normal playback skips each range once and ends where the marked ending starts");
                await Quit(backend);
            }
            var output = Output(capture);
            log.AppendLine("Normal playback presented video " + Runs(output.Frames, 1.0 / 24) + "; audio " + Runs(output.Millis, 0.001) + "; marked audio samples " + output.MarkedSamples + ", marked frames " + output.Frames.Count(InMarked));
            check(output.Frames.Count > 500 && output.Millis.Count > 20000, "marked scenes: the check captured the player's real video frames and audio samples");
            check(!output.Frames.Any(InMarked), "marked scenes: no video frame from a marked range was presented during normal playback");
            // 3 resumes (start, 10-15, 20-22.5) each allow one 48 kHz sample from the last millisecond before the range's end.
            check(output.MarkedOutsideEdge == 0 && output.MarkedSamples <= 3, "marked scenes: no audio from inside a marked range was presented; at most one sample (0.02 ms) from its last millisecond where playback resumes");
            foreach (double t in new[] { 3.0, 9.958, 15.0, 19.958, 22.5, 35.958 })
                check(output.Frames.Any(f => Math.Abs(f - t) < 0.01), "marked scenes: the frame at " + t.ToString("0.000") + " s next to a boundary is presented");
            // Audio stops 2 ms before each range (the boundary margin) and resumes at its end.
            foreach (int ms in new[] { 3000, 9997, 15000, 19997, 22500, 35997 })
                check(output.Millis.Contains(ms / 1000.0), "marked scenes: audio at " + ms + " ms next to a boundary is presented");
        }

        // Seeks while paused, in both directions and by every route the interface uses (absolute and relative), plus a raw seek
        // that bypasses the planner, which the backend must still stop at the boundary.
        static async Task PausedSeeks(string fixture) {
            string capture = PrepareCapture();
            using (var backend = new MpvBackend { CaptureForCheck = capture }) {
                watched = backend;
                await backend.SetSkipRanges(Marked);
                await backend.Open(fixture, Plan(), IntPtr.Zero, true, false, 5);
                await Until(() => Near(Position(backend), 5), 8000, "the start position");
                // Raw seek straight into a range, as an unplanned path would: the armed boundary stops it and the guard moves past.
                await backend.Request(new object[] { "seek", 11, "absolute+exact" }, 3000);
                await Until(() => Near(Position(backend), 15), 8000, "the guard to move past a raw seek into a range");
                check(backend.Paused, "marked scenes: an unplanned seek into a range is stopped by the backend and moved past it, still paused");
                var steps = new[] { Tuple.Create(7.0, true, 7.0, "safe backward seek keeps its destination"), Tuple.Create(12.0, true, 15.0, "forward seek into a range lands at its end"),
                    Tuple.Create(25.0, true, 25.0, "safe forward seek keeps its destination"), Tuple.Create(21.0, true, 18.0, "backward seek into a range lands just before it"),
                    Tuple.Create(-17.0, false, 3.0, "backward relative seek into the opening range lands after it"), Tuple.Create(10.0, false, 15.0, "forward relative seek (keys, remote, buttons) into a range lands at its end") };
                foreach (var step in steps) {
                    await backend.Seek(step.Item1, step.Item2);
                    await Until(() => Near(Position(backend), step.Item3), 8000, step.Item4);
                    check(backend.Paused && !backend.EndReached, "marked scenes: " + step.Item4 + " (" + step.Item3 + " s) and stays paused");
                }
                await backend.Seek(38, true);
                await Until(() => backend.EndReached, 8000, "a seek into the marked ending to reach the end");
                check(Near(Position(backend), 36) && backend.Paused, "marked scenes: a forward seek into the marked ending goes to the end without showing it");
                await backend.Seek(7, true);
                await Until(() => Near(Position(backend), 7) && !backend.EndReached, 8000, "a seek back from the end");
                check(backend.Paused, "marked scenes: replay from the end works and keeps the paused state");
                await Quit(backend);
            }
            var output = Output(capture);
            log.AppendLine("Paused seeks presented video " + Runs(output.Frames, 1.0 / 24) + "; audio " + Runs(output.Millis, 0.001) + "; marked audio samples " + output.MarkedSamples);
            check(output.Frames.Count > 0 && !output.Frames.Any(InMarked) && output.MarkedOutsideEdge == 0, "marked scenes: no marked frame and no audio from inside a range was presented by any of the seeks");
        }

        // Real-time playback (no capture): seeks while playing, then turning skipping off and on again.
        static async Task PlayingSeeksAndToggle(string fixture) {
            using (var backend = new MpvBackend()) {
                watched = backend;
                await backend.SetSkipRanges(Marked);
                await backend.Open(fixture, Plan(), IntPtr.Zero, true, false, 4);
                await backend.SetPaused(false);
                await Until(() => Position(backend) >= 4.5, 8000, "playback to start");
                await backend.Seek(10, false);
                await Until(() => Position(backend) >= 14.95 && Position(backend) < 16, 4000, "a forward seek while playing");
                check(!backend.Paused, "marked scenes: a forward seek while playing lands after the range and keeps playing");
                var seen = new List<double>();
                var watch = Stopwatch.StartNew();
                while (Position(backend) < 23 && watch.ElapsedMilliseconds < 15000) {
                    seen.Add(Position(backend));
                    await Task.Delay(25);
                }
                log.AppendLine("Playing through 20-22.5: observed " + seen.Count + " positions, highest before the range " + seen.Where(p => p < 20).DefaultIfEmpty(0).Max().ToString("0.000") + ", lowest after " + seen.Where(p => p >= 20).DefaultIfEmpty(0).Min().ToString("0.000"));
                check(Position(backend) >= 23 && !seen.Any(p => p > 20.05 && p < 22.45), "marked scenes: real-time playback jumps over a middle range");
                await backend.Seek(-2, false);
                await Until(() => Position(backend) >= 17.9 && Position(backend) < 19.5, 4000, "a backward seek while playing");
                check(!backend.Paused, "marked scenes: a backward seek while playing lands just before the range and keeps playing");
                await backend.SetSkipRanges(new SkipRange[0]);
                await backend.Seek(12, true);
                await Until(() => Position(backend) >= 12.2, 4000, "playback inside the range with skipping off");
                check(Position(backend) < 15 && !backend.Skip.Active, "marked scenes: turning skipping off restores normal playback of the ranges");
                await backend.SetSkipRanges(Marked);
                await Until(() => Position(backend) >= 14.95 && Position(backend) < 16.5, 4000, "re-enabling inside a range");
                check(!backend.Paused && backend.Skip.Active, "marked scenes: turning skipping back on inside a range moves past it at once");
            }
        }

        // Opening at a position, as a restart after a picture, sound or route change does.
        static async Task Reopen(string fixture) {
            using (var backend = new MpvBackend()) {
                watched = backend;
                await backend.SetSkipRanges(Marked);
                await backend.Open(fixture, Plan(), IntPtr.Zero, true, false, 12);
                await Until(() => Near(Position(backend), 15) && !backend.EndReached, 8000, "a reopen inside a range");
                check(backend.Paused, "marked scenes: a restart at a position inside a range resumes after it");
            }
            using (var backend = new MpvBackend()) {
                watched = backend;
                await backend.SetSkipRanges(Marked);
                await backend.Open(fixture, Plan(), IntPtr.Zero, true, false, 37);
                await Until(() => backend.EndReached, 8000, "a reopen inside the marked ending");
                check(Near(Position(backend), 36), "marked scenes: a restart inside the marked ending stays at the end");
                await backend.Seek(0, true);
                await Until(() => Near(Position(backend), 3) && !backend.EndReached, 8000, "replay from the beginning");
                check(true, "marked scenes: replay from the beginning starts after the opening range");
            }
        }

        static bool InMarked(double t) {
            return Marked.Any(r => t >= r.Start + 0.0001 && t < r.End - 0.0001) || Marked.Any(r => Math.Abs(t - r.Start) < 0.0001 && r.Start > 0);
        }

        sealed class Presented {
            internal readonly List<double> Frames = new List<double>(); internal readonly HashSet<double> Millis = new HashSet<double>(); internal int MarkedSamples, MarkedOutsideEdge;
        }
        static Presented Output(string capture) {
            var result = new Presented();
            foreach (string file in Directory.GetFiles(Path.Combine(capture, "frames"), "*.png").OrderBy(f => f, StringComparer.Ordinal)) {
                using (var image = new Bitmap(file)) {
                    Color pixel = image.GetPixel(image.Width / 2, image.Height / 2);
                    int frame = (int)Math.Round(pixel.G / 8.0) * 32 + (int)Math.Round(pixel.R / 8.0);
                    result.Frames.Add(Math.Round(frame / 24.0, 4));
                }
            }
            string wav = Path.Combine(capture, "audio.wav");
            if (!File.Exists(wav)) return result;
            byte[] data = File.ReadAllBytes(wav);
            int position = 12, format = 0, bits = 0, channels = 0;
            while (position + 8 <= data.Length) {
                string id = Encoding.ASCII.GetString(data, position, 4);
                long length = BitConverter.ToUInt32(data, position + 4);
                if (id == "fmt ") {
                    format = BitConverter.ToUInt16(data, position + 8);
                    channels = BitConverter.ToUInt16(data, position + 10);
                    bits = BitConverter.ToUInt16(data, position + 22);
                    if (format == 65534) format = BitConverter.ToUInt16(data, position + 32);
                }
                if (id == "data") {
                    int start = position + 8, end = (int)Math.Min(data.Length, start + Math.Min(length, data.Length));
                    int frameBytes = channels * bits / 8;
                    for (int i = start; i + frameBytes <= end; i += frameBytes) {
                        double left, right;
                        if (bits == 16) { left = BitConverter.ToInt16(data, i); right = BitConverter.ToInt16(data, i + 2); }
                        else if (format == 3) { left = BitConverter.ToSingle(data, i) * 32768; right = BitConverter.ToSingle(data, i + 4) * 32768; }
                        else { left = BitConverter.ToInt32(data, i) / 65536.0; right = BitConverter.ToInt32(data, i + 4) / 65536.0; }
                        int ms = (int)Math.Round(left) + 15000 + 30000 * (int)Math.Round(right / 1000);
                        result.Millis.Add(ms / 1000.0);
                        if (InMarked(ms / 1000.0)) {
                            result.MarkedSamples++;
                            // The measured exception: the last millisecond before a range's end, where playback resumes.
                            if (!Marked.Any(r => ms == (int)Math.Round(r.End * 1000) - 1)) result.MarkedOutsideEdge++;
                        }
                    }
                    break;
                }
                position += 8 + (int)length + (int)(length & 1);
            }
            return result;
        }
        static string Runs(IEnumerable<double> times, double step) {
            var sorted = times.Distinct().OrderBy(t => t).ToList();
            var runs = new List<string>();
            for (int i = 0; i < sorted.Count; i++) {
                int j = i;
                while (j + 1 < sorted.Count && sorted[j + 1] - sorted[j] < step * 1.5) j++;
                runs.Add(sorted[i].ToString("0.000") + "-" + sorted[j].ToString("0.000"));
                i = j;
            }
            return String.Join(", ", runs.Take(12));
        }
    }
}
