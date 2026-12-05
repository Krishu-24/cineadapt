using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    // Plays a short, audible stretch of one movie through the real route and records what was requested versus what the
    // renderer says it submitted. It cannot observe the receiver: what the soundbar decodes is a manual reading.
    internal static class AudioPassthroughCheck {
        internal static int Run(string path, int seconds, string codec = null, double start = 900, string displayName = null) {
            var report = new StringBuilder();
            int code = 0;
            var target = displayName == null ? null : Screen.AllScreens.FirstOrDefault(x => x.DeviceName == displayName);
            using (var window = new Form { Opacity = 0, ShowInTaskbar = false, ClientSize = new System.Drawing.Size(1280, 720), StartPosition = target == null ? FormStartPosition.WindowsDefaultLocation : FormStartPosition.Manual, Location = target == null ? new System.Drawing.Point(0, 0) : target.Bounds.Location })
            using (var surface = new Panel { Dock = DockStyle.Fill }) {
                window.Controls.Add(surface);
                window.Shown += async delegate {
                    try {
                        var audio = AudioProfiler.Read();
                        var display = DisplayProfiler.Read(Screen.FromControl(window).DeviceName);
                        var plan = Optimizer.Decide(PictureMode.Automatic, SoundMode.Bitstream, audio, display);
                        report.AppendLine("Default endpoint: " + audio.Name + " (digital display: " + audio.DigitalDisplay + ")");
                        report.AppendLine("Driver accepts encoded: " + String.Join(", ", audio.Encoded));
                        report.AppendLine("Spatial: " + audio.SpatialSummary);
                        report.AppendLine("Requested bitstream codecs: " + (plan.BitstreamCodecs.Length == 0 ? "none (PCM)" : String.Join(",", plan.BitstreamCodecs)));
                        report.AppendLine("Plan reason: " + plan.Reason);
                        if (plan.BitstreamCodecs.Length == 0) {
                            // A PCM run is not a passthrough test: say so and fail instead of playing and reporting success.
                            code = 3;
                            report.AppendLine("NOT RUN: the plan has no encoded transports on this route, so playback would be PCM. Make the HDMI endpoint (for example \"Mi TV (NVIDIA High Definition Audio)\") the Windows default output and retry.");
                            return;
                        }
                        using (var backend = new MpvBackend()) {
                            try {
                                await backend.Open(path, plan, surface.Handle, false, false, start);
                                foreach (var t in Json.Array(backend.Property("track-list")).Where(t => Json.Text(Json.Get(t, "type")) == "audio"))
                                    report.AppendLine("Audio track " + Json.Write(Json.Get(t, "id")) + ": " + Json.Write(Json.Get(t, "codec")) + " · " + Json.Write(Json.Get(t, "codec-profile")) + " · " + Json.Write(Json.Get(t, "demux-channel-count")) + " ch · " + Json.Write(Json.Get(t, "lang")));
                                if (codec != null) {
                                    var wanted = Json.Array(backend.Property("track-list")).FirstOrDefault(t => Json.Text(Json.Get(t, "type")) == "audio" && Json.Text(Json.Get(t, "codec")) == codec);
                                    if (wanted == null) report.AppendLine("No audio track with codec " + codec);
                                    else { await backend.SelectAudio((int)Json.Number(Json.Get(wanted, "id"), 0)); report.AppendLine("Selected track " + Json.Write(Json.Get(wanted, "id")) + " (" + codec + ")"); }
                                }
                                // Sample the playback clock every two seconds: a frozen player shows as a clock that stops moving.
                                var clock = new StringBuilder("Playback clock (s):");
                                for (int waited = 0; waited < seconds * 1000; waited += 2000) {
                                    await Task.Delay(Math.Min(2000, seconds * 1000 - waited));
                                    try { clock.Append(" " + Json.Write(await backend.Get("time-pos")) + (Object.Equals(await backend.Get("paused-for-cache"), true) ? "[cache-pause]" : "")); } catch (Exception ex) { clock.Append(" (" + ex.Message + ")"); }
                                }
                                report.AppendLine(clock.ToString());
                                var tracks = Json.Array(backend.Property("track-list")).Where(t => Json.Text(Json.Get(t, "type")) == "audio" && Object.Equals(Json.Get(t, "selected"), true));
                                foreach (var t in tracks) report.AppendLine("Selected audio track: " + Json.Write(t));
                                foreach (string property in new[] { "current-ao", "audio-codec-name", "audio-codec", "audio-params", "audio-out-params", "audio-device", "audio-exclusive", "avsync", "frame-drop-count" }) {
                                    try { report.AppendLine(property + " = " + Json.Write(await backend.Get(property))); } catch (Exception ex) { report.AppendLine(property + " unavailable (" + ex.Message + ")"); }
                                }
                                if (backend.Container != null) report.AppendLine("Container: " + backend.Container.Summary + " file " + backend.Container.FileBytes + " B, declared end " + backend.Container.DeclaredEnd + " B, indexed " + backend.Container.IndexedSeconds.ToString("0.0") + " s");
                                report.AppendLine("Helper log: " + backend.HelperLog);
                            } catch (Exception ex) {
                                code = 1;
                                report.AppendLine("Failed: " + ex.Message + " | " + backend.HelperLog);
                                if (backend.Container != null) report.AppendLine("Container: " + backend.Container.Summary + " file " + backend.Container.FileBytes + " B, declared end " + backend.Container.DeclaredEnd + " B, indexed " + backend.Container.IndexedSeconds.ToString("0.0") + " s");
                            }
                        }
                    } catch (Exception ex) { code = 1; report.AppendLine(ex.ToString()); } finally { window.Close(); }
                };
                Application.Run(window);
            }
            File.WriteAllText(Path.Combine(Runtime.Root, "audio-passthrough-check.txt"), report.ToString());
            return code;
        }
    }
}
