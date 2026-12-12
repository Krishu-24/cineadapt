using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    // The real player window with marked scenes, on the silent codec fixture: ranges reach the backend on open and on every restart
    // (picture, sound or route changes reopen the backend), and the setting applies to the running movie at once.
    // Uses a temporary store: the user's saved ranges are never read or changed.
    internal static class SkipPlayerCheck {
        internal static void Run(Action<bool, string> assert, StringBuilder report) {
            string fixture = Path.Combine(Runtime.Root, "fixtures", "codecs.mkv");
            string folder = Path.Combine(Path.GetTempPath(), "cineadapt-skip-player-" + Guid.NewGuid().ToString("N"));
            var previous = SkipStore.Shared;
            var store = new SkipStore(Path.Combine(folder, "marked-scenes.json"));
            SkipStore.Shared = store;
            var movie = new Movie { Path = fixture, Name = "marked-scene player check", Bytes = new FileInfo(fixture).Length };
            store.SetRanges(movie.Path, movie.Bytes, new[] { new SkipRange(3, 5) });
            var player = new PlayerWindow(movie, false);
            Exception failure = null;
            player.Shown += async delegate {
                try {
                    await Until(() => player.CurrentBackend != null && !player.Busy && (player.CurrentBackend.Position ?? 0) > 0.8, 20000, "playback to start");
                    // A restart, as a picture or sound change makes, while before the range.
                    await player.Restart(false);
                    assert(player.CurrentBackend != null && player.CurrentBackend.Skip.Active && player.CurrentBackend.Skip.Ranges == 1, "marked scenes (player): a restart hands the saved ranges to the new backend before it opens");
                    var seen = new List<double>();
                    var watch = Stopwatch.StartNew();
                    while ((player.CurrentBackend.Position ?? 0) < 5.6 && watch.ElapsedMilliseconds < 12000) {
                        seen.Add(player.CurrentBackend.Position ?? 0);
                        await Task.Delay(25);
                    }
                    report.AppendLine("Player check: " + seen.Count + " positions, highest before 3 s " + seen.Where(p => p < 3).DefaultIfEmpty(0).Max().ToString("0.000") + ", lowest from 3 s " + seen.Where(p => p >= 3).DefaultIfEmpty(0).Min().ToString("0.000") + ", jumps " + player.CurrentBackend.Skip.Jumps);
                    assert((player.CurrentBackend.Position ?? 0) >= 5.6 && !seen.Any(p => p > 3.05 && p < 4.95) && player.CurrentBackend.Skip.Jumps == 1, "marked scenes (player): after the restart, playback jumps over the range");
                    store.Enabled = false;
                    await Until(() => !player.CurrentBackend.Skip.Active, 4000, "the setting to reach the player");
                    await player.Act(() => player.CurrentBackend.Seek(3.5, true));
                    await Until(() => (player.CurrentBackend.Position ?? 0) >= 3.6, 4000, "playback inside the range with skipping off");
                    assert((player.CurrentBackend.Position ?? 0) < 4.9 && !player.CurrentBackend.Paused, "marked scenes (player): turning Skip marked scenes off plays the range");
                    store.Enabled = true;
                    await Until(() => (player.CurrentBackend.Position ?? 0) >= 4.95, 4000, "the setting to be turned back on");
                    assert(player.CurrentBackend.Skip.Active && !player.CurrentBackend.Paused, "marked scenes (player): turning it back on moves past the range at once and keeps playing");
                    assert(store.Ranges(movie.Path, movie.Bytes).Count == 1, "marked scenes (player): switching the setting keeps the saved ranges");
                } catch (Exception ex) { failure = ex; } finally { player.Close(); }
            };
            try {
                Application.Run(player);
            } finally {
                SkipStore.Shared = previous;
                try { Directory.Delete(folder, true); } catch (IOException) { }
            }
            if (failure != null) throw failure;
        }
        static async Task Until(Func<bool> condition, int milliseconds, string label) {
            var watch = Stopwatch.StartNew();
            while (!condition()) {
                if (watch.ElapsedMilliseconds > milliseconds) throw new Exception("FAIL: timed out waiting for " + label);
                await Task.Delay(20);
            }
        }
    }
}
