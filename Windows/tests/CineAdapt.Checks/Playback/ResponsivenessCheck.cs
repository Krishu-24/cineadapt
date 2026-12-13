using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    // Measures what the user feels on a real movie in the real player window: how long opening takes (by phase), how long
    // each kind of seek takes until the clock moves again at the destination, and the longest stall of the UI thread meanwhile.
    // Audio is muted. Results go to WindowsBuild\responsiveness.txt (appended, one block per movie).
    internal static class ResponsivenessCheck {
        static readonly Stopwatch clock = new Stopwatch();
        static double worstGap; static long lastBeat;

        internal static int Run(string path) {
            var report = new StringBuilder();
            int code = 0;
            var movie = new Movie { Path = path, Name = Path.GetFileNameWithoutExtension(path), Bytes = new FileInfo(path).Length };
            var player = new PlayerWindow(movie, false) { MuteForCheck = true };
            // UI-thread heartbeat: a 15 ms timer whose lateness is the stall the user would feel.
            var beat = new Timer { Interval = 15 };
            beat.Tick += delegate { long now = clock.ElapsedMilliseconds; if (lastBeat > 0) worstGap = Math.Max(worstGap, now - lastBeat); lastBeat = now; };
            SandboxedProcess.Trace = stage => { lock (report) report.AppendLine("  " + Stamp() + " sandbox: " + stage); };
            report.AppendLine("== " + movie.Name + " (" + (movie.Bytes / 1e9).ToString("0.0") + " GB)");
            player.Shown += async delegate {
                try {
                    beat.Start();
                    await Until(() => player.CurrentBackend != null && !player.Busy && Moving(player), 60000);
                    report.AppendLine("  " + Stamp() + " playing; open took " + clock.ElapsedMilliseconds + " ms, UI stall max " + Gap() + " ms");
                    SandboxedProcess.Trace = null;
                    var b = player.CurrentBackend;
                    double duration = b.Duration ?? 0;
                    await Task.Delay(1500);
                    await Measure(report, player, "single +10 s", async () => await player.Act(() => player.CurrentBackend.Seek(10, false)), () => player.CurrentBackend.Position + 0 ?? 0, 9);
                    double before = player.CurrentBackend.Position ?? 0;
                    await Measure(report, player, "5 rapid +10 s presses (150 ms apart)", async () => {
                        var tasks = new Task[5];
                        for (int i = 0; i < 5; i++) {
                            tasks[i] = player.Act(() => player.CurrentBackend.Seek(10, false));
                            await Task.Delay(150);
                        }
                        await Task.WhenAll(tasks);
                    }, null, before + 45);
                    await Measure(report, player, "seek bar to 50%", async () => await player.Act(() => player.CurrentBackend.Seek(duration * 0.5, true)), null, duration * 0.5 - 1);
                    await Measure(report, player, "seek bar to 20% (backward)", async () => await player.Act(() => player.CurrentBackend.Seek(duration * 0.2, true)), null, duration * 0.2 - 1);
                    var chapter = player.CurrentBackend.Chapters.Skip(3).FirstOrDefault();
                    if (chapter != null)
                        await Measure(report, player, "chapter " + Math.Round(chapter.Time) + " s", async () => await player.Act(() => player.CurrentBackend.Seek(chapter.Time, true)), null, chapter.Time - 1);
                    await player.Act(() => player.CurrentBackend.SetPaused(true));
                    await Task.Delay(500);
                    var watch = Stopwatch.StartNew(); worstGap = 0;
                    await player.Act(() => player.CurrentBackend.Seek(duration * 0.7, true));
                    report.AppendLine("  seek while paused to 70%: call returned after " + watch.ElapsedMilliseconds + " ms, at " + (player.CurrentBackend.Position ?? 0).ToString("0.0") + " s, still paused " + player.CurrentBackend.Paused + ", UI stall max " + Gap() + " ms");
                    await player.Act(() => player.CurrentBackend.SetPaused(false));
                    await Task.Delay(1000);
                    report.AppendLine("  drops " + player.CurrentBackend.FramesDropped + ", rebuffers " + player.CurrentBackend.Rebuffers + ", fallback: " + (player.Fallback ?? "none") + ", failure: " + (player.CurrentBackend.Failure ?? "none"));
                } catch (Exception ex) { code = 1; report.AppendLine("  FAILED: " + ex.Message + " | fallback " + player.Fallback); }
                finally { beat.Stop(); player.Close(); }
            };
            clock.Restart();
            MessageLoop.Run(player);
            SandboxedProcess.Trace = null;
            File.AppendAllText(Path.Combine(Runtime.Root, "responsiveness.txt"), report.ToString());
            Console.Write(report.ToString());
            return code;
        }
        // Runs the isolated header probe repeatedly on one file and reports failures and timing.
        internal static int ProbeLoop(string path, int count) {
            int failures = 0;
            for (int i = 0; i < count; i++) {
                var watch = Stopwatch.StartNew();
                try {
                    using (var media = SandboxedProcess.OpenMedia(path)) {
                        var evidence = ContainerProbe.Read(media, () => false).GetAwaiter().GetResult();
                        Console.WriteLine(i + ": ok " + watch.ElapsedMilliseconds + " ms, bytes " + evidence.FileBytes);
                    }
                } catch (Exception ex) { failures++; Console.WriteLine(i + ": FAIL " + watch.ElapsedMilliseconds + " ms: " + ex.Message); }
            }
            Console.WriteLine("failures " + failures + "/" + count);
            return failures == 0 ? 0 : 1;
        }
        static string Stamp() {
            return (clock.ElapsedMilliseconds / 1000.0).ToString("0.000") + " s";
        }
        static long Gap() {
            long value = (long)worstGap;
            worstGap = 0;
            return value;
        }
        static bool Moving(PlayerWindow player) {
            var b = player.CurrentBackend;
            return b != null && !b.Paused && (b.Position ?? 0) > 0 && !Object.Equals(true, (b as MpvBackend)?.Property("seeking"));
        }
        // Runs one action and reports when the clock is moving at the destination, plus the worst UI stall meanwhile.
        static async Task Measure(StringBuilder report, PlayerWindow player, string label, Func<Task> action, Func<double> unused, double atLeast) {
            worstGap = 0;
            var watch = Stopwatch.StartNew();
            var task = action();
            double start = player.CurrentBackend.Position ?? 0;
            long settled = -1; double last = -1; long lastChange = 0;
            while (watch.ElapsedMilliseconds < 30000) {
                double now = player.CurrentBackend?.Position ?? -1;
                if (now != last) { last = now; lastChange = watch.ElapsedMilliseconds; }
                if (task.IsCompleted && now >= atLeast && Moving(player)) { settled = watch.ElapsedMilliseconds; break; }
                await Task.Delay(10);
            }
            await task;
            report.AppendLine("  " + label + ": " + (settled < 0 ? "NOT settled in 30 s" : "playing at destination after " + settled + " ms") + " (call " + (task.IsCompleted ? "done" : "pending") + ", now " + (player.CurrentBackend.Position ?? 0).ToString("0.0") + " s), UI stall max " + Gap() + " ms");
            await Task.Delay(1200);
        }
        static async Task Until(Func<bool> condition, int milliseconds) {
            var watch = Stopwatch.StartNew();
            while (!condition()) {
                if (watch.ElapsedMilliseconds > milliseconds) throw new TimeoutException("timed out after " + milliseconds + " ms");
                await Task.Delay(10);
            }
        }
    }
}
