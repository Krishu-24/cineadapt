using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    // What the user sees while the player starts and while the picture mode changes (Automatic -> HDR10 Base -> SDR -> Automatic):
    // a magenta window sits behind the player, and the centre of the player is sampled from the screen every few milliseconds.
    // Magenta there means the player went see-through. Also reports UI-thread stalls and any stretch where the playback clock
    // stopped advancing during the first seconds (the "freeze at 2 s" report). Results go to WindowsBuild\picture-switch.txt.
    // The screen sampling itself runs on the UI thread and can add ~200 ms hitches to the reported UI stall (not the video).
    internal static class PictureSwitchCheck {
        static readonly Stopwatch clock = new Stopwatch();
        static double worstGap; static long lastBeat;
        // Per see-through sample: ms since the switch, n = no backend, b = backdrop (no video window yet), v = video window, * = restart running.
        internal static StringBuilder Detail;

        internal static int Run(string path) {
            var report = new StringBuilder();
            int code = 0;
            Detail = new StringBuilder();
            var movie = new Movie { Path = path, Name = Path.GetFileNameWithoutExtension(path), Bytes = new FileInfo(path).Length };
            var behind = new Form { BackColor = Color.Magenta, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, ShowInTaskbar = false };
            var player = new PlayerWindow(movie, false) { MuteForCheck = true };
            var beat = new Timer { Interval = 15 };
            beat.Tick += delegate { long now = clock.ElapsedMilliseconds; if (lastBeat > 0) { worstGap = Math.Max(worstGap, now - lastBeat); if (now - lastBeat > 120) lock (report) report.AppendLine("    UI stall " + (now - lastBeat) + " ms ending at " + now + " ms"); } lastBeat = now; };
            report.AppendLine("== " + movie.Name);
            player.Shown += async delegate {
                try {
                    behind.Bounds = Rectangle.Inflate(player.Bounds, 60, 60);
                    behind.Show();
                    player.Activate();
                    player.BringToFront();
                    beat.Start();
                    var open = Watch(player, "opening");
                    await Until(() => player.CurrentBackend != null && !player.Busy && Moving(player), 60000);
                    report.AppendLine("  playing after " + clock.ElapsedMilliseconds + " ms");
                    // The first five seconds: does the clock keep moving, and does the UI keep responding?
                    worstGap = 0;
                    double longestStill = await StillTime(player, 5000);
                    report.AppendLine("  first 5 s of playback: longest clock stop " + longestStill.ToString("0") + " ms, UI stall max " + Gap() + " ms");
                    if (longestStill > 700) { code = 1; report.AppendLine("  FAIL playback stopped for " + longestStill.ToString("0") + " ms"); }
                    code |= Verdict(report, "opening", await open);
                    report.AppendLine("    " + Describe(player));
                    foreach (var mode in new[] { PictureMode.Hdr10Base, PictureMode.Sdr, PictureMode.Automatic }) {
                        double at = player.CurrentBackend.Position ?? 0;
                        worstGap = 0;
                        var seen = Watch(player, mode.ToString());
                        var watch = Stopwatch.StartNew();
                        player.Picture = mode;
                        await player.Restart(false);
                        await Until(() => player.CurrentBackend != null && !player.Busy && Moving(player), 30000);
                        long took = watch.ElapsedMilliseconds;
                        await Task.Delay(600);
                        double now = player.CurrentBackend.Position ?? 0;
                        report.AppendLine("  switch to " + mode + ": playing again after " + took + " ms, resumed at " + now.ToString("0.0") + " s (was " + at.ToString("0.0") + " s), UI stall max " + Gap() + " ms, fallback " + (player.Fallback ?? "none"));
                        code |= Verdict(report, "switch to " + mode, await seen);
                        report.AppendLine("    " + Describe(player));
                        using (var shot = new Bitmap(player.Width, player.Height)) {
                            using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(player.Location, Point.Empty, shot.Size);
                            shot.Save(Path.Combine(Runtime.Root, "picture-switch-" + mode + ".png"));
                        }
                        if (now < at - 1) { code = 1; report.AppendLine("  FAIL position went back to " + now.ToString("0.0") + " s"); }
                    }
                } catch (Exception ex) { code = 1; report.AppendLine("  FAILED: " + ex.Message + " | fallback " + player.Fallback); }
                finally { beat.Stop(); player.Close(); behind.Close(); }
            };
            clock.Restart();
            MessageLoop.Run(player);
            File.AppendAllText(Path.Combine(Runtime.Root, "picture-switch.txt"), report.ToString());
            Console.Write(report.ToString());
            return code;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        struct RECT { public int L, T, R, B; }
        static string Describe(PlayerWindow player) {
            var b = player.CurrentBackend; IntPtr v = b == null ? IntPtr.Zero : b.VideoWindow;
            if (v == IntPtr.Zero) return "no video window";
            RECT r; GetWindowRect(v, out r);
            int below = 0; IntPtr w = player.Handle; while ((w = GetWindow(w, 2)) != IntPtr.Zero && w != v && below < 500) below++;
            return "video window " + r.L + "," + r.T + " " + (r.R - r.L) + "x" + (r.B - r.T) + " visible " + IsWindowVisible(v) + ", windows between player and video " + (w == v ? below.ToString() : "not below player") + "; player client " + player.RectangleToScreen(player.ClientRectangle) + ", ready " + b.PictureReady;
        }
        static int Verdict(StringBuilder report, string label, int seeThrough) {
            if (Detail != null && Detail.Length > 0) { report.AppendLine("    samples:" + Detail); Detail.Clear(); }
            report.AppendLine("  " + label + ": " + (seeThrough == 0 ? "PASS player stayed opaque" : "FAIL player was see-through in " + seeThrough + " samples"));
            return seeThrough == 0 ? 0 : 1;
        }
        // Samples the centre of the player's client area for magenta until the player is playing again (or 30 s).
        static async Task<int> Watch(PlayerWindow player, string label) {
            int hits = 0; long playingSince = -1;
            var watch = Stopwatch.StartNew();
            await Task.Delay(1);
            using (var pixel = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(pixel)) {
                while (watch.ElapsedMilliseconds < 30000) {
                    var centre = player.RectangleToScreen(player.ClientRectangle);
                    var point = new Point(centre.Left + centre.Width / 2, centre.Top + centre.Height / 2);
                    try { g.CopyFromScreen(point, Point.Empty, new Size(1, 1)); } catch { }
                    var c = pixel.GetPixel(0, 0);
                    if (c.R > 200 && c.G < 60 && c.B > 200) { hits++; if (Detail != null) Detail.Append(" " + watch.ElapsedMilliseconds + (player.CurrentBackend == null ? "n" : player.CurrentBackend.VideoWindow == IntPtr.Zero ? "b" : "v") + (player.Busy ? "*" : "")); }
                    // Keep looking 800 ms past the moment playback runs again: the new picture must be there, not only the clock.
                    if (playingSince < 0 && watch.ElapsedMilliseconds > 400 && player.CurrentBackend != null && !player.Busy && Moving(player)) playingSince = watch.ElapsedMilliseconds;
                    if (playingSince >= 0 && watch.ElapsedMilliseconds - playingSince > 800) break;
                    await Task.Delay(8);
                }
            }
            return hits;
        }
        static async Task<double> StillTime(PlayerWindow player, int milliseconds) {
            var watch = Stopwatch.StartNew();
            double last = -1; long changed = 0, longest = 0;
            while (watch.ElapsedMilliseconds < milliseconds) {
                double p = player.CurrentBackend?.Position ?? -1;
                if (p != last) { last = p; changed = watch.ElapsedMilliseconds; }
                longest = Math.Max(longest, watch.ElapsedMilliseconds - changed);
                await Task.Delay(20);
            }
            return longest;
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
        static async Task Until(Func<bool> condition, int milliseconds) {
            var watch = Stopwatch.StartNew();
            while (!condition()) {
                if (watch.ElapsedMilliseconds > milliseconds) throw new TimeoutException("timed out after " + milliseconds + " ms");
                await Task.Delay(10);
            }
        }
    }
}
