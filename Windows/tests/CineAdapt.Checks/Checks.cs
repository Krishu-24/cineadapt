using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System.Drawing;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    internal static class Checks {
        static readonly StringBuilder report = new StringBuilder();
        static void Assert(bool value, string label) {
            if (!value)
                throw new Exception("FAIL: " + label);
            report.AppendLine("PASS: " + label);
        }
        internal static int Run() {
            int code = 0;
            try {
                Unit();
                Integration().GetAwaiter().GetResult();
                Incomplete().GetAwaiter().GetResult();
                Codecs().GetAwaiter().GetResult();
                SkipCheck.Playback(Assert, report).GetAwaiter().GetResult();
                SkipPlayerCheck.Run(Assert, report);
                Renderer().GetAwaiter().GetResult();
                HungHelper().GetAwaiter().GetResult();
                RuntimeTrust().GetAwaiter().GetResult();
            } catch (Exception ex) { report.AppendLine(ex.ToString()); code = 1; }
            File.WriteAllText(Path.Combine(Runtime.Root, "test-results.txt"), report.ToString());
            return code;
        }
        // Marked scenes only (unit rules and the sandboxed fixture run), for quick iteration.
        internal static int RunSkip() {
            int code = 0;
            try {
                SkipCheck.Verify(Assert);
                SkipCheck.Playback(Assert, report).GetAwaiter().GetResult();
                SkipPlayerCheck.Run(Assert, report);
            } catch (Exception ex) { report.AppendLine(ex.ToString()); code = 1; }
            File.WriteAllText(Path.Combine(Runtime.Root, "skip-checks.txt"), report.ToString());
            return code;
        }
        internal static int RunIsolation() {
            try {
                Isolation();
                File.WriteAllText(Path.Combine(Runtime.Root, "test-results.txt"), report.ToString());
                return 0;
            } catch (Exception ex) { File.WriteAllText(Path.Combine(Runtime.Root, "test-results.txt"), report + ex.ToString()); return 1; }
        }
        internal static int RunScale() {
            int code = 0;
            try {
                Scale().GetAwaiter().GetResult();
            } catch (Exception ex) { report.AppendLine(ex.ToString()); code = 1; }
            File.WriteAllText(Path.Combine(Runtime.Root, "scale-checks.txt"), report.ToString());
            return code;
        }
        static async Task Scale() {
            string path = Path.Combine(Runtime.Root, "fixtures", "scale-sparse.mkv");
            var file = new FileInfo(path);
            Assert(file.Length > 100000000000L, "generated media lies past the 100 GB logical offset");
            Assert((file.Attributes & FileAttributes.SparseFile) != 0, "Windows reports the generated file is sparse");
            uint high;
            uint low = GetCompressedFileSize(path, out high);
            ulong allocated = ((ulong)high << 32) | low;
            Assert(allocated < 64UL * 1024 * 1024, "sparse fixture uses less than 64 MiB on disk");
            report.AppendLine("Allocated bytes: " + allocated);
            using (var backend = new MpvBackend()) {
                try {
                    await backend.Open(path, Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot()), IntPtr.Zero, true, true, 0);
                    Assert(Json.Number(backend.Property("duration"), 0) >= 12599, "three-and-a-half-hour source timeline is retained");
                    await backend.Seek(12590, true);
                    await backend.Get("time-pos");
                    Assert(Json.Number(backend.Property("time-pos"), 0) >= 12589, "late seek beyond the 100 GB offset resumes");
                    await backend.Seek(3, true);
                    await backend.Get("time-pos");
                    Assert(Json.Number(backend.Property("time-pos"), 12600) < 5, "early seek recovers after the late sparse seek");
                } catch { report.AppendLine("Helper warnings: " + backend.HelperLog); throw; }
            }
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)] static extern uint GetCompressedFileSize(string path, out uint high);
        internal static int RunObjects() {
            int code = 0;
            try {
                string assets = Path.Combine(Runtime.Root, "objects", "truehdd-1f626f03c565b2fe71dab4a683c6fea61165cd03", "truehd", "tests", "assets");
                string probe = Path.Combine(Runtime.Root, "object-runtime", "ObjectDecoderProbe.exe");
                foreach (string name in new[] { "fba_atmos_dimtrim.mlp", "fba_atmos_cbi.mlp", "fba_atmos_obj.mlp", "fba_192k_8ch.mlp", "truncated", "oversized" }) {
                    string source = Path.Combine(assets, name);
                    bool valid = name == "fba_atmos_dimtrim.mlp" || name == "fba_atmos_obj.mlp";
                    if (name == "truncated") {
                        source = Path.Combine(Runtime.Root, "object-truncated.thd");
                        File.WriteAllBytes(source, new byte[] { 0xf8, 0x72, 0x6f });
                    }
                    if (name == "oversized") {
                        source = Path.Combine(Runtime.Root, "object-oversized.thd");
                        File.WriteAllBytes(source, new byte[2097153]);
                    }
                    using (var input = SandboxedProcess.OpenMedia(source))
                    using (var child = SandboxedProcess.Start(probe, new string[0], input, IntPtr.Zero, 512L * 1024 * 1024)) {
                        var output = Task.Run(() => new StreamReader(child.Output).ReadToEnd());
                        if (!child.Wait(6000)) {
                            child.Kill();
                            throw new Exception("Object decoder exceeded six-second deadline.");
                        }
                        string json = output.GetAwaiter().GetResult();
                        report.AppendLine(name + ": exit " + child.ExitCode + " " + json);
                        Assert(child.ExitCode == (valid ? 0 : 1), name + " admitted/rejected as expected in AppContainer");
                        if (valid)
                            Assert(Json.Number(Json.Get(Json.Read(json), "frames"), 0) > 0, name + " returned decoded object-presentation samples");
                    }
                    if (valid) {
                        // Decode in the AppContainer helper, validate the block records, render both ways.
                        var blocks = ObjectDecode.Blocks(source, 8000);
                        bool rendered;
                        string summary = ObjectRenderCheck.Describe(blocks, out rendered);
                        report.AppendLine(name + " rendered: " + summary);
                        Assert(rendered, name + " decoded blocks render to finite stereo that is silent only when the source is (speakers and headphones)");
                        using (var backend = new MpvBackend()) {
                            ObjectBed(backend, source, name).GetAwaiter().GetResult();
                        }
                    }
                }
            } catch (Exception ex) { report.AppendLine(ex.ToString()); code = 1; }
            File.WriteAllText(Path.Combine(Runtime.Root, "object-checks.txt"), report.ToString());
            return code;
        }
        static async Task ObjectBed(MpvBackend backend, string source, string name) {
            try {
                await backend.OpenRawTrueHdReference(source, Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot()));
            } catch { report.AppendLine("Raw reference warnings: " + backend.HelperLog); throw; }
            // audio-params appears once the decoder has produced its first frame; a 0.1 s fixture can race this read.
            object parameters = null;
            for (int attempt = 0; attempt < 20 && parameters == null; attempt++) {
                try { parameters = await backend.Get("audio-params"); } catch (System.IO.IOException) { await Task.Delay(100); }
            }
            if (parameters == null) parameters = await backend.Get("audio-params");
            Assert(Json.Number(Json.Get(parameters, "channel-count"), 0) > 0, name + " also decodes through the Windows channel-PCM fallback");
            report.AppendLine("Fallback parameters: " + Json.Write(parameters));
            report.AppendLine("Detected source tracks: " + Json.Write(backend.Property("track-list")));
        }
        static void Unit() {
            EdidCheck.Verify(Assert);
            ObjectRenderCheck.Verify(Assert);
            SkipCheck.Verify(Assert);
            RuntimeSigning.Verify(Assert);
            var inventory = HardwareInventory.Read(); string inventoryText = inventory.Markdown();
            Assert(inventory.Outputs.Count > 0 && inventory.Endpoints.Count > 0 && inventoryText.Contains("## Measured: display outputs") && inventoryText.Contains("## Manual observations"), "hardware baseline reads displays and audio endpoints read-only and renders a run record");
            Assert(SourcePresentation.SourceCodec(new MediaTrack { Codec = "truehd" }) == "Dolby TrueHD", "TrueHD alone does not imply source Atmos");
            Assert(SourcePresentation.SourceCodec(new MediaTrack { Codec = "truehd", Profile = "Dolby TrueHD + Dolby Atmos" }) == "Dolby TrueHD + Dolby Atmos", "explicit decoder Atmos profile is retained as source evidence");
            using (var notifications = Task.Run(() => DeviceNotifications.OpenAsync(() => {}, () => false)).GetAwaiter().GetResult()) {
                Assert(notifications.Available, "Windows endpoint notifications register and release");
                var concurrent = Task.Run(() => AudioProfiler.Read()).GetAwaiter().GetResult();
                report.AppendLine("Concurrent CoreAudio: " + concurrent.Summary);
                Assert(concurrent.Error == null, "device profiling works while endpoint notifications are registered");
            }
            var workerAudio = Task.Run(() => AudioProfiler.Read()).GetAwaiter().GetResult();
            report.AppendLine("Background CoreAudio: " + workerAudio.Summary);
            Assert(workerAudio.Error == null && workerAudio.Id != null, "background device profiling returns a measured endpoint");
            report.AppendLine("Spatial API: " + AudioProfiler.Read().SpatialSummary);
            report.AppendLine("Resource API: " + ResourceBudget.Summary);
            report.AppendLine("JSON check: " + Json.Write(new {
                command = new object[] { "observe_property", 1, "time-pos" },
                request_id = 1
            }));
            Assert(SandboxedProcess.Quote(@"C:\movies\a b\") == "\"C:\\movies\\a b\\\\\"", "Windows trailing-slash argument quoting");
            Assert(SandboxedProcess.Quote("a\"b") == "\"a\\\"b\"", "Windows embedded-quote argument quoting");
            bool rejected = false;
            try {
                SandboxedProcess.Quote("a\0b");
            } catch (ArgumentException) { rejected = true; }
            Assert(rejected, "NUL rejected in process argument");
            var speakers = new AudioSnapshot { DigitalDisplay = false };
            speakers.Encoded.Add("truehd");
            Assert(Optimizer.Decide(PictureMode.Automatic, SoundMode.Automatic, speakers).BitstreamCodecs.Length == 0, "speaker output does not request bitstream from codec advertisements");
            var hdmi = new AudioSnapshot { DigitalDisplay = true };
            hdmi.Encoded.Add("truehd");
            hdmi.Encoded.Add("dts-hd");
            var sameEndpoint = new AudioSnapshot { DigitalDisplay = true };
            sameEndpoint.Encoded.Add("dts-hd");
            sameEndpoint.Encoded.Add("truehd");
            Assert(hdmi.PlaybackSignature == sameEndpoint.PlaybackSignature, "audio route comparison ignores advertised-format ordering");
            sameEndpoint.Rate = 96000;
            Assert(hdmi.PlaybackSignature != sameEndpoint.PlaybackSignature, "same-endpoint mix changes trigger a new playback decision");
            sameEndpoint.Rate = 0;
            sameEndpoint.Encoded.Remove("truehd");
            Assert(hdmi.PlaybackSignature != sameEndpoint.PlaybackSignature, "same-endpoint encoded capability changes trigger a new playback decision");
            Assert(Optimizer.Decide(PictureMode.Automatic, SoundMode.Automatic, hdmi).BitstreamCodecs.SequenceEqual(new[] { "truehd", "dts-hd" }), "measured HDMI formats generate a bitstream request");
            Assert(Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, hdmi).BitstreamCodecs.Length == 0, "session PCM override wins");
            Assert(!Optimizer.Decide(PictureMode.Automatic, SoundMode.Automatic, hdmi).Verified, "advertised route never marks playback verified");
            var options = MpvBackend.Options(Optimizer.Decide(PictureMode.Sdr, SoundMode.Pcm, speakers), IntPtr.Zero, true, true, 0);
            Assert(options.Contains("--no-config") && options.Contains("--load-scripts=no") && options.Contains("--access-references=no") && options.Contains("--embeddedfonts=no"), "isolated backend options disable config, scripts, references and embedded fonts");
            string folder = Path.Combine(Runtime.Root, "library-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                File.WriteAllText(Path.Combine(folder, "B.MKV"), "fixture");
                File.WriteAllText(Path.Combine(folder, "a.mkv"), "fixture");
                File.WriteAllText(Path.Combine(folder, "other.txt"), "fixture");
                Directory.CreateDirectory(Path.Combine(folder, "sub"));
                File.WriteAllText(Path.Combine(folder, "sub", "nested.mkv"), "fixture");
                var found = Library.Scan(folder);
                Assert(found.Count == 2 && found[0].Name == "a", "library scans top-level mixed-case MKVs only");
            } finally { Directory.Delete(folder, true); }
            rejected = false;
            try {
                SandboxedProcess.OpenMedia(@"\\server\share\movie.mkv");
            } catch (IOException) { rejected = true; }
            Assert(rejected, "network media paths rejected before opening");
            report.AppendLine("Audio API: " + AudioProfiler.Read().Summary);
            report.AppendLine("Display API: " + DisplayProfiler.Read(null).Summary);
        }
        static async Task Integration() {
            string fixture = Path.Combine(Runtime.Root, "silent-check.wav");
            WriteWave(fixture);
            using (var backend = new MpvBackend()) {
                try {
                    await backend.Open(fixture, Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot()), IntPtr.Zero, true, true, 0);
                    Assert(Json.Array(backend.Property("track-list")).Length == 1, "AppContainer mpv reads only the inherited selected-file handle");
                    Assert(Json.Number(backend.Property("duration"), 0) > 9.9, "regular stdin file retains duration");
                    Assert(Object.Equals(backend.Property("seekable"), true), "inherited regular-file descriptor remains seekable");
                    await backend.Seek(7, true);
                    await Task.Delay(350);
                    Assert(Json.Number(backend.Property("time-pos"), 0) >= 6.9, "late seek through inherited file descriptor");
                    await backend.Seek(1, true);
                    await backend.Set("pause", false);
                    await Task.Delay(600);
                    await backend.Set("pause", true);
                    Assert(Json.Number(backend.Property("time-pos"), 0) >= 1, "resume after backward seek");
                    report.AppendLine("Observed audio: " + Json.Write(backend.Property("audio-params")));
                } catch { report.AppendLine("Helper log: " + backend.HelperLog); throw; }
            }
            using (var backend = new MpvBackend()) {
                string invalid = Path.Combine(Runtime.Root, "invalid-check.mkv");
                File.WriteAllText(invalid, "Not a media container");
                bool failed = false;
                try {
                    await backend.Open(invalid, Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot()), IntPtr.Zero, true, true, 0);
                } catch { failed = true; }
                Assert(failed, "malformed media fails outside UI process");
            }
        }
        static async Task Incomplete() {
            string intact = Path.Combine(Runtime.Root, "fixtures", "codecs.mkv"), partial = Path.Combine(Runtime.Root, "fixtures", "partial-check.mkv");
            byte[] original = File.ReadAllBytes(intact);
            File.WriteAllBytes(partial, original.Take(original.Length / 2).ToArray());
            using (var input = SandboxedProcess.OpenMedia(intact)) {
                var evidence = await ContainerProbe.Read(input, () => false);
                Assert(evidence.SegmentSizeKnown && !evidence.Incomplete, "intact MKV segment fits its file without claiming all frames valid");
            }
            using (var input = SandboxedProcess.OpenMedia(partial)) {
                var evidence = await ContainerProbe.Read(input, () => false);
                Assert(evidence.Incomplete, "truncated MKV is detected by its declared segment boundary");
            }
            using (var backend = new MpvBackend()) {
                await backend.Open(partial, Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot()), IntPtr.Zero, true, true, 0);
                await Task.Delay(300);
                await backend.Get("demuxer-cache-state");
                Assert(backend.Container.Incomplete, "playback retains isolated incomplete-file evidence");
                double limit = backend.AvailableSeekLimit;
                Assert(limit > 0 && limit < Json.Number(backend.Property("duration"), 0), "partial timeline ends at observed available media rather than declared duration");
                await backend.Seek(999999, true);
                await backend.Get("time-pos");
                Assert(Json.Number(backend.Property("time-pos"), 0) <= limit + .1, "oversized absolute seek is clamped to available media");
                await backend.Seek(-999999, false);
                await backend.Get("time-pos");
                Assert(Json.Number(backend.Property("time-pos"), 1) < .2, "relative seek cannot move before the start");
            }
            string unknown = Path.Combine(Runtime.Root, "unknown-container-check.bin");
            File.WriteAllBytes(unknown, new byte[] { 0x1a, 0x45, 0xdf, 0xa3, 0x80, 0x18, 0x53, 0x80, 0x67, 0xff });
            using (var input = SandboxedProcess.OpenMedia(unknown)) {
                var evidence = await ContainerProbe.Read(input, () => false);
                Assert(!evidence.SegmentSizeKnown && !evidence.Incomplete, "unknown-length segment stays unknown");
            }
        }
        static void Isolation() {
            string source = Path.Combine(Runtime.Root, "probe-selected.txt"), sibling = Path.Combine(Runtime.Root, "probe-sibling.txt"), outside = Path.Combine(Runtime.Root, "probe-forbidden-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(source, "selected fixture");
            File.WriteAllText(sibling, "unselected fixture");
            string probe = Path.Combine(Runtime.Root, "probe-runtime", "IsolationProbe.exe");
            using (var media = SandboxedProcess.OpenMedia(source))
            using (var child = SandboxedProcess.Start(probe, new[] { source, sibling, outside, probe }, media, IntPtr.Zero, 256 * 1024 * 1024)) {
                var output = Task.Run(() => new StreamReader(child.Output).ReadToEnd());
                if (!child.Wait(6000)) {
                    child.Kill();
                    throw new Exception("Isolation probe exceeded deadline.");
                }
                string json = output.GetAwaiter().GetResult();
                report.AppendLine("Isolation exit: " + child.ExitCode.ToString("x8") + " evidence: " + json);
                object evidence = Json.Read(json);
                foreach (string key in new[] { "container", "selectedHandleReadable", "selectedHandleReadOnly", "sourcePathDenied", "siblingDenied", "outsideWriteDenied", "noNetworkCapabilities", "connectionAbsent", "childDenied", "mitigations", "jobUiRestricted" })
                    Assert(Object.Equals(Json.Get(evidence, key), true), key);
                Assert(child.ExitCode == 0, "all native sandbox denial checks pass");
            }
        }
        static async Task Codecs() {
            string fixture = Path.Combine(Runtime.Root, "fixtures", "codecs.mkv");
            if (!File.Exists(fixture))
                throw new Exception("Generate the Windows fixtures before running full checks.");
            using (var backend = new MpvBackend()) {
                try {
                    await backend.Open(fixture, Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot()), IntPtr.Zero, true, true, 0);
                    object[] tracks = Json.Array(backend.Property("track-list"));
                    var audio = tracks.Where(track => Json.Text(Json.Get(track, "type")) == "audio").ToArray();
                    Assert(audio.Length == 6, "fixture exposes six independently selectable audio codecs");
                    Assert(Json.Array(backend.Property("chapter-list")).Length == 2, "embedded chapters detected");
                    IPlaybackBackend contract = backend;
                    Assert(contract.Tracks.Count(t => t.Kind == TrackKind.Audio) == 6 && contract.Tracks.Count(t => t.Kind == TrackKind.Video) == 1 && contract.Tracks.Count(t => t.Kind == TrackKind.Subtitle) == 1, "typed backend contract reports the fixture's tracks without backend property names");
                    Assert(contract.Chapters.Count == 2 && contract.Chapters[1].Time > contract.Chapters[0].Time && (contract.Duration ?? 0) > 7 && contract.Seekable, "typed backend contract reports chapters, duration and seekability");
                    Assert(contract.Container != null && contract.Observations().Count > 0 && SourcePresentation.From(contract).HeaderFormats.Length == 6, "presentation and diagnostics are built from the contract alone");
                    foreach (object track in audio) {
                        await backend.Seek(1, true);
                        await backend.SelectAudio((int)Json.Get(track, "id"));
                        await backend.Set("pause", false);
                        var wait = Stopwatch.StartNew();
                        while (Json.Number(Json.Get(backend.Property("audio-params"), "channel-count"), 0) != 6 && wait.ElapsedMilliseconds < 3000)
                            await Task.Delay(50);
                        await Task.Delay(250);
                        await backend.Set("pause", true);
                        await backend.Get("audio-params");
                        string codec = Json.Text(Json.Get(track, "codec"));
                        report.AppendLine(codec + " decoded parameters: " + Json.Write(backend.Property("audio-params")));
                        if (backend.Property("audio-params") == null)
                            report.AppendLine("Switch state: " + Json.Write(new {
                                time = backend.Property("time-pos"),
                                eof = backend.Property("eof-reached"),
                                pause = backend.Property("pause"),
                                codec = backend.Property("audio-codec-name"),
                                ao = backend.Property("current-ao"),
                                seeking = backend.Property("seeking"),
                                tracks = backend.Property("track-list")
                            }));
                        Assert(Object.Equals(backend.Property("aid"), Json.Get(track, "id")), codec + " track selected");
                        Assert(Json.Number(Json.Get(backend.Property("audio-params"), "channel-count"), 0) == 6, codec + " decodes to six-channel PCM");
                        await backend.Seek(4.5, true);
                    }
                    object sub = tracks.First(track => Json.Text(Json.Get(track, "type")) == "sub");
                    await backend.Set("sid", Json.Get(sub, "id"));
                    Assert(Object.Equals(await backend.Request(new object[] { "get_property", "sid" }, 3000), Json.Get(sub, "id")), "embedded subtitle track enables without external files");
                    await backend.Seek(4, true);
                    await backend.Set("pause", false);
                    await Task.Delay(300);
                    await backend.Set("pause", true);
                    Assert(Json.Number(backend.Property("time-pos"), 0) >= 3.9, "chapter timestamp seek resumes");
                    report.AppendLine("Codec fixture source: " + Diagnostics.Source(backend));
                } catch { report.AppendLine("Codec helper log: " + backend.HelperLog); throw; }
            }
        }
        static Task Renderer() {
            var complete = new TaskCompletionSource<bool>();
            var thread = new Thread(delegate () {
                var form = new Form { Text = "CineAdapt muted renderer check", Size = new Size(720, 480), Opacity = 0, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
                var panel = new Panel { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                MpvBackend active = null;
                form.FormClosed += delegate {
                    if (active != null)
                        active.Dispose();
                };
                form.Shown += async delegate {
                    try {
                        var audio = AudioProfiler.Read();
                        var display = DisplayProfiler.Read(Screen.FromControl(form).DeviceName);
                        foreach (string name in new[] { "codecs.mkv", "hdr10.mkv" }) {
                            using (var backend = new MpvBackend()) {
                                active = backend;
                                try {
                                    await backend.Open(Path.Combine(Runtime.Root, "fixtures", name), Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, audio, display), panel.Handle, false, true, 0);
                                    await Task.Delay(1300);
                                    Assert(backend.Failure == null, name + " isolated GPU playback has no backend failure");
                                    Assert(Json.Text(backend.Property("current-vo")) == "gpu-next", name + " uses GPU renderer");
                                    Assert(Json.Number(backend.Property("time-pos"), 0) > 0.5, name + " presentation clock advances");
                                    Assert(Json.Text(backend.Property("current-ao")) == "wasapi", name + " negotiates WASAPI output while muted");
                                    report.AppendLine(name + " GPU evidence: " + Diagnostics.Report(backend, audio, display, PictureMode.Automatic, SoundMode.Pcm));
                                    await backend.Seek(6, true);
                                    await Task.Delay(350);
                                    Assert(Json.Number(backend.Property("time-pos"), 0) >= 5.9, name + " late GPU seek resumes");
                                } catch { report.AppendLine("GPU helper log: " + backend.HelperLog); throw; }
                            }
                        }
                        complete.TrySetResult(true);
                    } catch (Exception ex) { complete.TrySetException(ex); } finally { form.Close(); }
                };
                Application.Run(form);
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return complete.Task;
        }
        // A hung or hostile renderer must not freeze the broker's UI thread. Freeze the
        // helper completely, then exercise every UI operation that touches its surface.
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
        static Task HungHelper() {
            var complete = new TaskCompletionSource<bool>();
            var thread = new Thread(delegate () {
                var form = new Form { Text = "CineAdapt hung-helper check", Size = new Size(720, 480), Opacity = 0, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
                var panel = new Panel { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                MpvBackend active = null;
                form.FormClosed += delegate {
                    if (active != null)
                        active.Dispose();
                };
                form.Shown += async delegate {
                    try {
                        var audio = AudioProfiler.Read();
                        var display = DisplayProfiler.Read(Screen.FromControl(form).DeviceName);
                        using (var backend = new MpvBackend()) {
                            active = backend;
                            try {
                                await backend.Open(Path.Combine(Runtime.Root, "fixtures", "hdr10.mkv"), Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, audio, display), panel.Handle, false, true, 0);
                                await Task.Delay(800);
                                backend.PlaceVideo(panel.RectangleToScreen(panel.ClientRectangle), true, true);
                                await Task.Delay(400);
                                var renderer = backend.VideoWindow;
                                Assert(renderer != IntPtr.Zero && GetWindow(renderer, 4) == IntPtr.Zero,
                                    "renderer keeps an independent unowned window while operations on a hung helper are exercised");
                                backend.SuspendForCheck();
                                var clock = Stopwatch.StartNew();
                                long mark = 0;
                                Action<string> lap = delegate (string step) {
                                    report.AppendLine("  " + step + ": " + (clock.ElapsedMilliseconds - mark) + " ms");
                                    mark = clock.ElapsedMilliseconds;
                                };
                                form.ClientSize = new Size(640, 400);
                                lap("resize form");
                                backend.PlaceVideo(panel.RectangleToScreen(panel.ClientRectangle), true, false);
                                lap("publish placement");
                                form.WindowState = FormWindowState.Minimized;
                                Application.DoEvents();
                                lap("minimize");
                                form.WindowState = FormWindowState.Normal;
                                Application.DoEvents();
                                lap("restore");
                                form.ClientSize = new Size(800, 500);
                                backend.PlaceVideo(panel.RectangleToScreen(panel.ClientRectangle), true, false);
                                Application.DoEvents();
                                lap("resize again");
                                clock.Stop();
                                report.AppendLine("UI operations with frozen helper: " + clock.ElapsedMilliseconds + " ms");
                                Assert(clock.ElapsedMilliseconds < 1000, "frozen renderer cannot block UI resize, minimize or restore");
                            } catch { report.AppendLine("Hung-helper log: " + backend.HelperLog); throw; }
                        }
                        complete.TrySetResult(true);
                    } catch (Exception ex) { complete.TrySetException(ex); } finally { form.Close(); }
                };
                Application.Run(form);
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return complete.Task;
        }
        // Runtime integrity must survive between verification and launch, and the folder grants
        // the sandbox needs must be fully reversible.
        static Task RuntimeTrust() {
            Runtime.Verify("mpv.exe");
            int pinned = Json.Array(Json.Get(Json.Read(File.ReadAllText(Path.Combine(Runtime.Root, "runtime-lock.json"))), "files")).Length;
            Assert(pinned > 0 && Runtime.HeldFiles == pinned + 1, "every pinned runtime file and the lock itself are held open for the process lifetime");
            string mpv = Path.Combine(Runtime.Root, "runtime", "mpv.exe");
            bool writeBlocked = false;
            try {
                using (File.Open(mpv, FileMode.Open, FileAccess.Write, FileShare.None)) {
                }
            } catch (IOException) { writeBlocked = true; }
            Assert(writeBlocked, "a verified executable cannot be opened for writing after verification");
            bool deleteBlocked = false;
            try {
                File.Move(mpv, mpv + ".swap");
                File.Move(mpv + ".swap", mpv);
            } catch (IOException) { deleteBlocked = true; }
            Assert(deleteBlocked, "a verified executable cannot be renamed or replaced after verification");
            Assert(SandboxedProcess.HasGrants(Runtime.Root), "helper launches granted the AppContainer read access to the runtime");
            using (var backend = new MpvBackend()) {
                backend.Open(Path.Combine(Runtime.Root, "silent-check.wav"), Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot()), IntPtr.Zero, true, true, 0).GetAwaiter().GetResult();
            }
            int changed = SandboxedProcess.RevokeGrants(Runtime.Root);
            report.AppendLine("Directories revoked: " + changed);
            Assert(changed > 0 && !SandboxedProcess.HasGrants(Runtime.Root), "cleanup removes every AppContainer grant from the runtime directories");
            using (var backend = new MpvBackend()) {
                backend.Open(Path.Combine(Runtime.Root, "silent-check.wav"), Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, new AudioSnapshot()), IntPtr.Zero, true, true, 0).GetAwaiter().GetResult();
                Assert(Json.Array(backend.Property("track-list")).Length == 1, "playback re-establishes its sandbox grants after a cleanup");
            }
            return Task.FromResult(true);
        }
        static void WriteWave(string path) {
            int bytes = 48000 * 2 * 2 * 10;
            using (var output = new BinaryWriter(File.Create(path))) {
                output.Write(Encoding.ASCII.GetBytes("RIFF"));
                output.Write(36 + bytes);
                output.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                output.Write(16);
                output.Write((short)1);
                output.Write((short)2);
                output.Write(48000);
                output.Write(192000);
                output.Write((short)4);
                output.Write((short)16);
                output.Write(Encoding.ASCII.GetBytes("data"));
                output.Write(bytes);
                output.Write(new byte[bytes]);
            }
        }
    }
}
