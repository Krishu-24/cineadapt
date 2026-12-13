using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CineAdapt.Windows {
    // Development tool for marking scenes: plays one window of a movie through the sandboxed mpv and keeps every presented frame
    // as a small PNG in <runtime>\skip-capture\frames, with each frame's timestamp in frames.txt. Nothing is kept elsewhere.
    internal static class FrameDump {
        internal static int Run(string path, double from, double to) {
            try {
                return Dump(path, from, to).GetAwaiter().GetResult();
            } catch (Exception ex) {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }
        static async Task<int> Dump(string path, double from, double to) {
            string root = SandboxedProcess.CaptureRoot;
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(Path.Combine(root, "frames"));
            var list = new StringBuilder();
            using (var backend = new MpvBackend { CaptureForCheck = root }) {
                var plan = Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot());
                await backend.Open(path, plan, IntPtr.Zero, true, true, from);
                await backend.Request(new object[] { "set_property", "framedrop", "no" }, 3000);
                await backend.Request(new object[] { "set_property", "vf", "scale=480:-2" }, 3000);
                await Task.Delay(500);
                // Step frame by frame so each written file has a known timestamp.
                int index = 0;
                var watch = Stopwatch.StartNew();
                double last = -1;
                while (watch.Elapsed < TimeSpan.FromMinutes(20)) {
                    double now = await Fresh(backend);
                    if (now >= to) break;
                    await backend.Request(new object[] { "frame-step" }, 5000);
                    double next = now;
                    var wait = Stopwatch.StartNew();
                    while (next <= now && wait.ElapsedMilliseconds < 5000) {
                        await Task.Delay(10);
                        next = await Fresh(backend);
                    }
                    if (next <= last) break;
                    last = next;
                    index++;
                    list.AppendLine(index.ToString("00000") + " " + next.ToString("0.000"));
                }
                if (index < 2) Console.WriteLine("position " + backend.Position + "\n" + backend.HelperLog);
                try { await backend.Request(new object[] { "quit" }, 3000); } catch (Exception) { }
                await Task.Delay(500);
            }
            File.WriteAllText(Path.Combine(root, "frames.txt"), list.ToString());
            Console.WriteLine("frames: " + Directory.GetFiles(Path.Combine(root, "frames")).Length + ", steps: " + list.ToString().Split('\n').Count(l => l.Trim().Length > 0));
            return 0;
        }
        // Coarse survey: one keyframe-accurate frame every `step` seconds between from and to, paused.
        internal static int Scan(string path, double from, double to, double step) {
            try {
                return ScanAsync(path, from, to, step).GetAwaiter().GetResult();
            } catch (Exception ex) {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }
        static async Task<int> ScanAsync(string path, double from, double to, double step) {
            string root = SandboxedProcess.CaptureRoot;
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(Path.Combine(root, "frames"));
            var list = new StringBuilder();
            using (var backend = new MpvBackend { CaptureForCheck = root }) {
                var plan = Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot());
                await backend.Open(path, plan, IntPtr.Zero, true, true, from);
                await backend.Request(new object[] { "set_property", "vf", "scale=320:-2" }, 3000);
                await Task.Delay(500);
                double duration = Json.Number(await backend.Request(new object[] { "get_property", "duration" }, 3000), 0);
                Console.WriteLine("duration " + duration.ToString("0.000"));
                if (to > duration) to = duration - 1;
                int index = 0;
                for (double t = from; t <= to; t += step) {
                    int before = Directory.GetFiles(Path.Combine(root, "frames")).Length;
                    await backend.Request(new object[] { "seek", t.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture), "absolute+exact" }, 15000);
                    var wait = Stopwatch.StartNew();
                    while (Directory.GetFiles(Path.Combine(root, "frames")).Length == before && wait.ElapsedMilliseconds < 8000)
                        await Task.Delay(20);
                    double now = await Fresh(backend);
                    index = Directory.GetFiles(Path.Combine(root, "frames")).Length;
                    list.AppendLine((index - 1).ToString("00000") + " " + now.ToString("0.000"));
                }
                try { await backend.Request(new object[] { "quit" }, 3000); } catch (Exception) { }
                await Task.Delay(500);
            }
            File.WriteAllText(Path.Combine(root, "frames.txt"), list.ToString());
            Console.WriteLine("frames: " + Directory.GetFiles(Path.Combine(root, "frames")).Length);
            return 0;
        }
        static async Task<double> Fresh(MpvBackend backend) {
            return Json.Number(await backend.Request(new object[] { "get_property", "time-pos" }, 3000), -1);
        }
    }
}
