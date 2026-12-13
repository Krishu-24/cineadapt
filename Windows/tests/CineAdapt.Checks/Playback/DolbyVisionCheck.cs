using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    // Read-only Dolby Vision probe for one movie: what the demuxer declares, what the decoder and renderer report
    // (including whether libplacebo lists a Dolby Vision pass), and what the display allows. Opens the file through the
    // normal isolated backend; nothing is written beside the report file.
    internal static class DolbyVisionCheck {
        internal static int Run(string path, string displayName = null) {
            var report = new StringBuilder();
            int code = 0;
            // Optional second argument: GDI name of the display to open the (invisible) video window on, e.g. \.\DISPLAY6.
            var target = displayName == null ? null : Screen.AllScreens.FirstOrDefault(s => String.Equals(s.DeviceName, displayName, StringComparison.OrdinalIgnoreCase));
            using (var window = new Form { Opacity = 0, ShowInTaskbar = false, ClientSize = new Size(1280, 720), StartPosition = target == null ? FormStartPosition.WindowsDefaultLocation : FormStartPosition.Manual, Location = target == null ? Point.Empty : target.Bounds.Location })
            using (var surface = new Panel { Dock = DockStyle.Fill }) {
                window.Controls.Add(surface);
                window.Shown += async delegate {
                    try {
                        var display = DisplayProfiler.Read(Screen.FromControl(window).DeviceName);
                        report.AppendLine("Window on: " + Screen.FromControl(window).DeviceName);
                        report.AppendLine("Display: " + display.Summary);
                        report.AppendLine("HDR available to the plan: " + (display.Hdr && display.Error == null));
                        foreach (var mode in new[] { PictureMode.Automatic, PictureMode.Hdr10Base }) {
                            var plan = Optimizer.Decide(mode, SoundMode.Pcm, new AudioSnapshot(), display);
                            using (var backend = new MpvBackend()) {
                                try {
                                    await backend.Open(path, plan, surface.Handle, false, true, 0);
                                    await backend.Seek(Math.Min(600, backend.AvailableSeekLimit / 4), true);
                                    await Task.Delay(4000);
                                    report.AppendLine();
                                    report.AppendLine("== Picture mode " + mode + " ==");
                                    var video = Json.Array(backend.Property("track-list")).First(t => Json.Text(Json.Get(t, "type")) == "video");
                                    foreach (var pair in (Dictionary<string, object>)video)
                                        if (pair.Key.StartsWith("dolby") || pair.Key == "codec-profile" || pair.Key.StartsWith("demux-")) report.AppendLine("track." + pair.Key + " = " + Json.Write(pair.Value));
                                    foreach (string property in new[] { "video-params", "video-out-params", "hwdec-current", "current-vo", "video-dec-params" }) {
                                        try { report.AppendLine(property + " = " + Json.Write(await backend.Get(property))); } catch (Exception ex) { report.AppendLine(property + " unavailable (" + ex.Message + ")"); }
                                    }
                                    try {
                                        var passes = Json.Array(Json.Get(await backend.Get("vo-passes"), "fresh")).Select(p => Json.Text(Json.Get(p, "desc"))).ToArray();
                                        report.AppendLine("vo-passes = " + String.Join(" | ", passes));
                                    } catch (Exception ex) { report.AppendLine("vo-passes unavailable (" + ex.Message + ")"); }
                                    report.AppendLine("frame-drop-count = " + Json.Write(backend.Property("frame-drop-count")));
                                } catch (Exception ex) { code = 1; report.AppendLine(mode + " failed: " + ex.Message + " | " + backend.HelperLog); }
                            }
                        }
                    } catch (Exception ex) { code = 1; report.AppendLine(ex.ToString()); } finally { window.Close(); }
                };
                MessageLoop.Run(window);
            }
            File.WriteAllText(Path.Combine(Runtime.Root, "dolby-vision-check.txt"), report.ToString());
            return code;
        }
    }
}
