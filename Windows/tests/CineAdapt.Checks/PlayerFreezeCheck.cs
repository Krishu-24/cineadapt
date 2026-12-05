using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    // Drives the real player window the way the interface does and records whether the playback clock keeps moving.
    // scenario: "open" (just play), "audio" (switch to the first track with the given codec), "bitstream" (Sound = Bitstream), "pcm" (Sound = Channel PCM).
    internal static class PlayerFreezeCheck {
        internal static int Run(string path, string scenario, string codec) {
            var report = new StringBuilder();
            int code = 0;
            var movie = new Movie { Path = path, Name = "freeze-check", Bytes = new FileInfo(path).Length };
            var player = new PlayerWindow(movie, false);
            player.Shown += async delegate {
                try {
                    report.AppendLine("Scenario: " + scenario + (codec == null ? "" : " " + codec));
                    await Task.Delay(1500);
                    await Sample(player, report, "opening", 12);
                    if ((scenario == "audio" || scenario == "audio-restart") && player.CurrentBackend != null) {
                        var track = player.CurrentBackend.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Audio && t.Codec == codec);
                        if (track == null) report.AppendLine("No audio track with codec " + codec);
                        else {
                            report.AppendLine("Selecting track " + track.Id + " (" + codec + ")");
                            var started = DateTime.UtcNow;
                            var task = player.Act(() => player.CurrentBackend.SelectAudio(track.Id));
                            await Sample(player, report, "after audio switch", 30);
                            await task;
                            report.AppendLine("Switch call returned after " + (DateTime.UtcNow - started).TotalSeconds.ToString("0.0") + " s; fallback: " + player.Fallback);
                            if (scenario == "audio-restart") {
                                // The restart must keep the chosen track and keep playing (a display or route change does exactly this).
                                await player.Restart(false);
                                await Sample(player, report, "after restart", 15);
                                report.AppendLine("Track after restart: " + player.CurrentBackend.AudioTrackId + " (chosen " + track.Id + ")");
                            }
                        }
                    } else if (scenario == "bitstream" || scenario == "pcm") {
                        player.Sound = scenario == "bitstream" ? SoundMode.Bitstream : SoundMode.Pcm;
                        var started = DateTime.UtcNow;
                        var task = player.Restart(false);
                        await Sample(player, report, "after sound change", 30);
                        await task;
                        report.AppendLine("Restart returned after " + (DateTime.UtcNow - started).TotalSeconds.ToString("0.0") + " s; fallback: " + player.Fallback);
                    }
                    var backend = player.CurrentBackend;
                    if (backend != null) {
                        report.AppendLine("Failure: " + backend.Failure + " | paused: " + backend.Paused + " | eof: " + backend.EndReached);
                        var output = backend.AudioOutput;
                        report.AppendLine("Audio output: " + (output == null ? "none" : output.Format + " " + output.Channels + " " + output.SampleRate));
                        foreach (var reading in backend.Observations().Where(r => r.Key.Contains("drop") || r.Key.Contains("avsync") || r.Key.Contains("cache") || r.Key.Contains("hwdec") || r.Key.Contains("current")))
                            report.AppendLine(reading.Key + ": " + reading.Value);
                    } else report.AppendLine("Backend is gone. Fallback: " + player.Fallback);
                } catch (Exception ex) { code = 1; report.AppendLine(ex.ToString()); }
                finally { player.Close(); }
            };
            Application.Run(player);
            File.WriteAllText(Path.Combine(Runtime.Root, "player-freeze-check.txt"), report.ToString());
            return code;
        }
        static async Task Sample(PlayerWindow player, StringBuilder report, string label, int seconds) {
            var line = new StringBuilder(label + " (pos s / paused / busy):");
            string last = null; int stalled = 0;
            for (int i = 0; i < seconds; i++) {
                await Task.Delay(1000);
                var b = player.CurrentBackend;
                string pos = b == null ? "no-backend" : (b.Position.HasValue ? b.Position.Value.ToString("0.0") : "?");
                line.Append(" " + pos + (b != null && b.Paused ? "|P" : "") + (player.Busy ? "|B" : ""));
                if (pos == last) stalled++; last = pos;
            }
            line.Append("  => clock repeated " + stalled + " of " + seconds + " samples");
            report.AppendLine(line.ToString());
        }
    }
}
