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
            if (scenario == "controls") return Controls(path);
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
        // Run the same WPF message loop and WinForms interop as the library. Check the
        // desktop hit target for video and buttons after activating the transport.
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(System.Drawing.Point point);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int GetClassName(IntPtr window, StringBuilder name, int length);
        static string WindowClass(IntPtr window) {
            var name = new StringBuilder(150);
            GetClassName(window, name, name.Capacity);
            return name + " (" + window + ")";
        }

        // Capture only a single scanline of the generated color pattern, never user media.
        static async Task<int> SamplePattern(System.Drawing.Rectangle viewport, System.Threading.CancellationToken stop) {
            using var row = new System.Drawing.Bitmap(viewport.Width / 2, 1);
            using var graphics = System.Drawing.Graphics.FromImage(row);
            int frames = 0;
            while (!stop.IsCancellationRequested) {
                graphics.CopyFromScreen(viewport.X + viewport.Width / 4, viewport.Y + viewport.Height / 3, 0, 0, row.Size);
                bool color = false;
                for (int x = 0; x < row.Width; x += 12) {
                    var pixel = row.GetPixel(x, 0);
                    if (Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) > 40) { color = true; break; }
                }
                if (!color) throw new InvalidOperationException("Black scanline during transport interaction");
                frames++;
                await Task.Delay(8).ConfigureAwait(false);
            }
            return frames;
        }

        static async Task Until(Func<bool> ready, string operation, int timeout = 4000) {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!ready()) {
                if (clock.ElapsedMilliseconds >= timeout) throw new TimeoutException(operation);
                await Task.Delay(30);
            }
        }

        static int Controls(string path) {
            var report = new StringBuilder();
            int code = 0;
            var initialPointer = Cursor.Position;
            using var sampling = new System.Threading.CancellationTokenSource();
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources = (System.Windows.ResourceDictionary)Cinema.Resource("Styles.xaml");
            System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
            var player = new PlayerWindow(new Movie { Path = path, Name = "Transport check", Bytes = new FileInfo(path).Length }, false);
            player.Shown += async delegate {
                try {
                    await Until(() => !player.Busy && player.CurrentBackend?.Position > 0, "open movie", 45000);
                    var overlay = app.Windows.OfType<TransportOverlay>().Single();
                    var root = (System.Windows.FrameworkElement)overlay.Content;
                    var backend = player.CurrentBackend;
                    player.Activate();
                    await Until(() => overlay.IsVisible, "controls visible on open");

                    System.Drawing.Point Center(System.Windows.FrameworkElement element) {
                        var p = element.PointToScreen(new System.Windows.Point(element.ActualWidth / 2, element.ActualHeight / 2));
                        return new System.Drawing.Point((int)p.X, (int)p.Y);
                    }
                    void CheckSurfaces(string operation, string button) {
                        var mid = player.PointToScreen(new System.Drawing.Point(player.ClientSize.Width / 2, player.ClientSize.Height / 3));
                        var control = (System.Windows.FrameworkElement)root.FindName(button);
                        var hit = WindowFromPoint(mid);
                        bool movieHit = hit == backend.VideoWindow || Control.FromHandle(hit)?.FindForm() == player;
                        if (!overlay.IsVisible || WindowFromPoint(Center(control)) != overlay.WindowHandle || !movieHit)
                            throw new InvalidOperationException(operation + ": control hit " + WindowClass(WindowFromPoint(Center(control))) +
                                ", expected " + WindowClass(overlay.WindowHandle) + "; movie hit " + WindowClass(WindowFromPoint(mid)) +
                                ", expected " + WindowClass(backend.VideoWindow) + "; visible " + overlay.IsVisible);
                        report.AppendLine(operation);
                    }
                    async Task Invoke(string name) {
                        var button = (System.Windows.Controls.Button)root.FindName(name);
                        Cursor.Position = Center(button);
                        await Until(() => button.IsMouseOver, "hover " + name);
                        CheckSurfaces("hover " + name, name);
                        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); // left down
                        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); // left up
                        await Task.Delay(150);
                    }
                    Task<int> samples = null;
                    if (String.Equals(Path.GetFullPath(path), Path.Combine(Runtime.Root, "fixtures", "codecs.mkv"), StringComparison.OrdinalIgnoreCase)) {
                        var viewport = player.RectangleToScreen(player.ClientRectangle);
                        samples = Task.Run(() => SamplePattern(viewport, sampling.Token));
                    }
                    await Invoke("Toggle");
                    await Until(() => backend.Paused, "pause");
                    CheckSurfaces("paused", "Toggle");
                    await Invoke("Toggle");
                    await Until(() => !backend.Paused, "resume");
                    var before = backend.Position;
                    await Until(() => backend.Position > before + .1, "movie clock advances");
                    sampling.Cancel();
                    if (samples != null) report.AppendLine("Non-black pattern samples during hover and clicks: " + await samples);
                    await Invoke("AdvancedButton");
                    await Until(() => ((System.Windows.Controls.Primitives.Popup)root.FindName("Advanced")).IsOpen, "settings opened");
                    ((System.Windows.Controls.Primitives.Popup)root.FindName("Advanced")).IsOpen = false;
                    await Invoke("Fullscreen");
                    await Until(() => player.Fullscreen, "enter fullscreen");
                    CheckSurfaces("fullscreen", "Fullscreen");
                    if (backend.Duration > 30) {
                        Cursor.Position = player.PointToScreen(new System.Drawing.Point(100, 100));
                        await Until(() => !overlay.IsVisible, "fullscreen controls auto-hide", 6000);
                        Cursor.Position = player.PointToScreen(new System.Drawing.Point(120, 100));
                        await Until(() => overlay.IsVisible, "pointer motion restores controls");
                        CheckSurfaces("revealed after idle", "Fullscreen");
                    }
                    await Invoke("Fullscreen");
                    await Until(() => !player.Fullscreen, "leave fullscreen");
                    CheckSurfaces("windowed again", "Fullscreen");
                    player.WindowState = FormWindowState.Minimized;
                    await Until(() => !overlay.IsVisible, "controls hidden on minimize");
                    player.WindowState = FormWindowState.Normal;
                    player.Activate();
                    await Until(() => overlay.IsVisible, "controls restored with player");
                    await Task.Delay(150);
                    CheckSurfaces("restored from minimize", "Toggle");
                } catch (Exception ex) { code = 1; report.AppendLine(ex.Message + " " + player.Fallback); }
                finally { sampling.Cancel(); Cursor.Position = initialPointer; player.Close(); app.Shutdown(); }
            };
            app.Startup += delegate { player.Show(); };
            app.Run();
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
