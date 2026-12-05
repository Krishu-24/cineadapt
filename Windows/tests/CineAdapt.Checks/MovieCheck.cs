using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    // Opt-in local movie verification. Diagnostics go only to the invoking console.
    internal static class MovieCheck {
        internal static int Run(string folder) {
            var movies = Library.Scan(folder);
            int failures = 0;
            using (var window = new Form { Opacity = 0, ShowInTaskbar = false, ClientSize = new Size(1280, 720) })
            using (var surface = new Panel { Dock = DockStyle.Fill }) {
                window.Controls.Add(surface);
                window.Shown += async delegate {
                    try {
                        var audio = AudioProfiler.Read();
                        var display = DisplayProfiler.Read(Screen.FromControl(window).DeviceName);
                        var plan = Optimizer.Decide(PictureMode.Automatic, SoundMode.Automatic, audio, display);
                        foreach (var movie in movies) {
                            using (var backend = new MpvBackend()) {
                                try {
                                    await backend.Open(movie.Path, plan, surface.Handle, false, true, 0);
                                    double duration = Json.Number(await backend.Get("duration"), 0);
                                    double limit = backend.AvailableSeekLimit;
                                    if (duration <= 0)
                                        throw new Exception("Missing duration");
                                    foreach (double target in new[] { Math.Min(30, limit / 4), limit * .75 }) {
                                        await backend.Seek(target, true);
                                        double before = Json.Number(await backend.Get("time-pos"), -1);
                                        await Task.Delay(1600);
                                        double after = Json.Number(await backend.Get("time-pos"), -1);
                                        if (Math.Abs(before - target) > 3 || after <= before + .5)
                                            throw new Exception("Clock did not advance at requested seek");
                                    }
                                    var selected = Json.Array(backend.Property("track-list")).Where(t =>
                                        Object.Equals(Json.Get(t, "selected"), true)).Select(t => new {
                                            type = Json.Get(t, "type"),
                                            codec = Json.Get(t, "codec"),
                                            profile = Json.Get(t, "codec-profile")
                                        });
                                    var parameters = await backend.Get("video-params");
                                    Console.WriteLine(Json.Write(new {
                                        movie = movie.Name,
                                        seconds = duration,
                                        incomplete = backend.Container.Incomplete,
                                        tracks = selected.ToArray(),
                                        decoder = backend.Property("hwdec-current"),
                                        output = backend.Property("current-ao"),
                                        videoTrack = ((System.Collections.Generic.Dictionary<string, object>)Json.Array(backend.Property("track-list")).First(t => Json.Text(Json.Get(t, "type")) == "video")).Where(pair => !new[] { "title", "external-filename" }.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value),
                                        passes = Json.Array(Json.Get(await backend.Get("vo-passes"), "fresh")).Select(pass => Json.Text(Json.Get(pass, "desc"))).ToArray(),
                                        color = Json.Get(parameters, "colormatrix"),
                                        drops = backend.Property("frame-drop-count")
                                    }));
                                } catch (Exception ex) {
                                    failures++;
                                    Console.WriteLine(movie.Name + " | " + ex.Message + " | " + backend.HelperLog);
                                }
                                Console.Out.Flush();
                            }
                        }
                    } catch (Exception ex) { failures++; Console.WriteLine(ex.Message); } finally { window.Close(); }
                };
                Application.Run(window);
            }
            return failures == 0 && movies.Count > 0 ? 0 : 1;
        }
    }
}
