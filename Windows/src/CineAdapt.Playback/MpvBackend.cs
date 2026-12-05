using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace CineAdapt.Windows {
    // The external-mpv implementation of IPlaybackBackend. mpv property names, option strings and JSON
    // stay inside this class; callers see the typed contract in CineAdapt.Core.
    internal sealed class MpvBackend : IPlaybackBackend {
        SandboxedProcess process;
        NamedPipeClientStream client;
        StreamWriter writer;
        readonly SemaphoreSlim commands = new SemaphoreSlim(1, 1);
        readonly object gate = new object();
        readonly Dictionary<int, TaskCompletionSource<object>> pending = new Dictionary<int, TaskCompletionSource<object>>();
        readonly Dictionary<string, object> properties = new Dictionary<string, object>();
        int nextId, restarts, seekGeneration; volatile bool disposed, loaded;
        int rebuffers; double lastSeekMilliseconds;
        public int Rebuffers {
            get {
                lock (gate)
                    return rebuffers;
            }
        }
        public double LastSeekMilliseconds {
            get {
                lock (gate)
                    return lastSeekMilliseconds;
            }
        }
        Stopwatch seekClock; bool seenPlaying, lastBuffer;
        string failure;
        public ContainerEvidence Container {
            get; private set;
        }
        double availableEnd, seekDelta;
        public double AvailableSeekLimit {
            get {
                lock (gate) {
                    double duration = Json.Number(Property("duration"), 0);
                    return Container != null && Container.Incomplete ? Math.Max(0, Math.Min(duration, Math.Max(availableEnd, Container.IndexedSeconds - Math.Max(0, Json.Number(Property("demuxer-start-time"), 0)))) - .05) : duration;
                }
            }
        }
        public double ConsumeSeekDelta() {
            lock (gate) {
                double value = seekDelta;
                seekDelta = 0;
                return value;
            }
        }
        VideoSurface surface; PlayerAction uiAction;
        public PlayerAction ConsumeUiAction() {
            lock (gate) {
                var result = uiAction;
                uiAction = PlayerAction.None;
                return result;
            }
        }
        // Publishes where the isolated video window belongs; never blocks on the helper.
        public void PlaceVideo(System.Drawing.Rectangle screenBounds, bool visible, bool raiseToTop) {
            var current = surface;
            if (current != null)
                current.Place(screenBounds, visible, raiseToTop);
        }
        public bool VideoAbove(IntPtr window) {
            var current = surface;
            return current == null || current.IsAbove(window);
        }
        readonly StringBuilder logTail = new StringBuilder();
        internal string HelperLog {
            get {
                lock (gate)
                    return logTail.ToString();
            }
        }
        internal bool Ended {
            get {
                return process != null && process.HasExited;
            }
        }
        // Check hook: freezes every helper thread so UI isolation can be measured.
        internal void SuspendForCheck() {
            if (process != null)
                process.Suspend();
        }
        public string Failure {
            get {
                lock (gate)
                    return failure;
            }
        }
        internal object Property(string key) {
            lock (gate) {
                object value;
                return properties.TryGetValue(key, out value) ? value : null;
            }
        }
        internal Dictionary<string, object> Snapshot() {
            lock (gate)
                return new Dictionary<string, object>(properties);
        }
        // ---- Typed view of the observed mpv properties (the IPlaybackBackend contract) ----
        double? Real(string key) {
            object value = Property(key);
            if (value == null)
                return null;
            double number = Json.Number(value, Double.NaN);
            return Double.IsNaN(number) ? (double?)null : number;
        }
        bool Flag(string key) {
            return Object.Equals(Property(key), true);
        }
        static int? Identifier(object value) {
            if (value is int)
                return (int)value;
            if (value is long && (long)value >= Int32.MinValue && (long)value <= Int32.MaxValue)
                return (int)(long)value;
            return null;
        }
        static string Label(object value) {
            return value == null ? null : Json.Text(value);
        }
        public double? Position {
            get {
                return Real("time-pos");
            }
        }
        public double? Duration {
            get {
                return Real("duration");
            }
        }
        public bool Paused {
            get {
                return Flag("pause");
            }
        }
        public bool EndReached {
            get {
                return Flag("eof-reached");
            }
        }
        public bool Seekable {
            get {
                return Flag("seekable");
            }
        }
        public int? AudioTrackId {
            get {
                return Identifier(Property("aid"));
            }
        }
        public int? SubtitleTrackId {
            get {
                return Identifier(Property("sid"));
            }
        }
        public string HardwareDecoder {
            get {
                return Label(Property("hwdec-current"));
            }
        }
        public double? ContainerFps {
            get {
                return Real("container-fps");
            }
        }
        public double? FramesDropped {
            get {
                return Real("frame-drop-count");
            }
        }
        public double? AvSyncSeconds {
            get {
                return Real("avsync");
            }
        }
        object trackSource, chapterSource; IReadOnlyList<MediaTrack> trackView = new MediaTrack[0]; IReadOnlyList<Chapter> chapterView = new Chapter[0];
        // Parsed once per backend update: the property object is replaced, never mutated.
        public IReadOnlyList<MediaTrack> Tracks {
            get {
                lock (gate) {
                    object raw;
                    properties.TryGetValue("track-list", out raw);
                    if (!Object.ReferenceEquals(raw, trackSource)) {
                        trackSource = raw;
                        trackView = ParseTracks(raw);
                    }
                    return trackView;
                }
            }
        }
        public IReadOnlyList<Chapter> Chapters {
            get {
                lock (gate) {
                    object raw;
                    properties.TryGetValue("chapter-list", out raw);
                    if (!Object.ReferenceEquals(raw, chapterSource)) {
                        chapterSource = raw;
                        chapterView = ParseChapters(raw);
                    }
                    return chapterView;
                }
            }
        }
        internal static IReadOnlyList<MediaTrack> ParseTracks(object raw) {
            var list = new List<MediaTrack>();
            foreach (object item in Json.Array(raw)) {
                if (list.Count >= 512)
                    break;
                int? id = Identifier(Json.Get(item, "id"));
                if (id == null)
                    continue;
                string type = Json.Text(Json.Get(item, "type"));
                list.Add(new MediaTrack {
                    Id = id.Value,
                    Kind = type == "video" ? TrackKind.Video : type == "audio" ? TrackKind.Audio : type == "sub" ? TrackKind.Subtitle : TrackKind.Other,
                    Codec = Label(Json.Get(item, "codec")),
                    Profile = Label(Json.Get(item, "codec-profile")),
                    Language = Label(Json.Get(item, "lang")),
                    Title = Label(Json.Get(item, "title")),
                    Width = Json.Number(Json.Get(item, "demux-w"), 0),
                    Height = Json.Number(Json.Get(item, "demux-h"), 0),
                    FramesPerSecond = Json.Number(Json.Get(item, "demux-fps"), 0),
                    Channels = (int)Json.Number(Json.Get(item, "demux-channel-count"), 0),
                    SampleRate = Json.Number(Json.Get(item, "demux-samplerate"), 0),
                    DolbyVisionProfile = (int)Json.Number(Json.Get(item, "dolby-vision-profile"), 0),
                    DolbyVisionLevel = (int)Json.Number(Json.Get(item, "dolby-vision-level"), 0)
                });
            }
            return list;
        }
        static IReadOnlyList<Chapter> ParseChapters(object raw) {
            var list = new List<Chapter>();
            foreach (object item in Json.Array(raw)) {
                if (list.Count >= 1024)
                    break;
                double time = Json.Number(Json.Get(item, "time"), -1);
                if (time < 0)
                    continue;
                list.Add(new Chapter { Time = time, Title = Label(Json.Get(item, "title")) });
            }
            return list;
        }
        static VideoFormat ReadVideo(object parameters) {
            if (parameters == null)
                return null;
            return new VideoFormat { Primaries = Label(Json.Get(parameters, "primaries")), Gamma = Label(Json.Get(parameters, "gamma")), Levels = Label(Json.Get(parameters, "colorlevels")), PixelFormat = Label(Json.Get(parameters, "hw-pixelformat") ?? Json.Get(parameters, "pixelformat")) };
        }
        public VideoFormat SourceVideo {
            get {
                return ReadVideo(Property("video-params"));
            }
        }
        public VideoFormat VideoTarget {
            get {
                return ReadVideo(Property("video-target-params"));
            }
        }
        public AudioFormat AudioOutput {
            get {
                object output = Property("audio-out-params");
                return output == null ? null : new AudioFormat { Channels = Label(Json.Get(output, "channels")), Format = Label(Json.Get(output, "format")), SampleRate = Json.Number(Json.Get(output, "samplerate"), 0) };
            }
        }
        static readonly string[] reportedProperties = { "hwdec-current", "current-vo", "current-ao", "video-dec-params", "video-out-params", "video-target-params", "audio-codec-name", "audio-params", "audio-out-params", "audio-device", "container-fps", "estimated-vf-fps", "display-fps", "avsync", "frame-drop-count", "decoder-frame-drop-count", "mistimed-frame-count", "vo-delayed-frame-count", "seekable", "demuxer-cache-state" };
        public IReadOnlyList<KeyValuePair<string, string>> Observations() {
            var list = new List<KeyValuePair<string, string>>();
            foreach (string key in reportedProperties)
                list.Add(new KeyValuePair<string, string>(key, Json.Write(Property(key))));
            return list;
        }

        public Task Open(string path, PlaybackPlan plan, IntPtr window, bool headless, bool muted, double start, double endAt = 0) {
            return OpenCore(path, plan, window, headless, muted, start, endAt, false);
        }
        // Development check only: demux a raw TrueHD elementary stream.
        internal Task OpenRawTrueHdReference(string path, PlaybackPlan plan) {
            return OpenCore(path, plan, IntPtr.Zero, true, true, 0, 0, true);
        }
        async Task OpenCore(string path, PlaybackPlan plan, IntPtr window, bool headless, bool muted, double start, double endAt, bool rawTrueHdReference) {
            string executable = await Task.Run(() => Runtime.Verify("mpv.exe"));
            if (disposed)
                throw new OperationCanceledException();
            string pipe = "cineadapt-" + Guid.NewGuid().ToString("N");
            // Never bind the inherited server handle to the CLR completion port:
            // mpv issues its own OVERLAPPED operations in a different address space.
            using (var server = PrivatePipe.Create(pipe)) {
                client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                client.Connect(2000);
                server.Connected();
                using (var media = SandboxedProcess.OpenMedia(path)) {
                    Container = await ContainerProbe.Read(media, () => disposed);
                    media.Seek(0, SeekOrigin.Begin);
                    var args = Options(plan, window, headless, muted, Container.Incomplete ? 0 : start);
                    if (rawTrueHdReference) {
                        args.Add("--demuxer=lavf");
                        args.Add("--demuxer-lavf-format=truehd");
                    }
                    if (endAt > 0)
                        args.Add("--end=" + endAt.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    args.Add("--input-ipc-client=handle://" + server.Handle.ToInt64().ToString());
                    args.Add("--");
                    args.Add("fd://0");
                    lock (gate) {
                        if (disposed)
                            throw new OperationCanceledException();
                        process = SandboxedProcess.Start(executable, args, media, server.Handle, ResourceBudget.ProcessLimit);
                    }
                }
            }
            writer = new StreamWriter(client, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            if (SandboxedProcess.Trace != null)
                SandboxedProcess.Trace("IPC writer ready");
            Task reader = Task.Run((Func<Task>)ReadLoop);
            Task log = Task.Run(() => DrainLog());
            await Request(new object[] { "request_log_messages", "info" }, 3000);
            if (!headless) {
                string[][] bindings = { new[] { "SPACE", "cycle pause" }, new[] { "LEFT", "seek -10 relative+exact" }, new[] { "RIGHT", "seek 10 relative+exact" }, new[] { "1", "seek 3 relative+exact" }, new[] { "2", "seek 10 relative+exact" }, new[] { "3", "seek 60 relative+exact" }, new[] { "4", "seek 300 relative+exact" }, new[] { "!", "seek -3 relative+exact" }, new[] { "@", "seek -10 relative+exact" }, new[] { "#", "seek -60 relative+exact" }, new[] { "$", "seek -300 relative+exact" }, new[] { "F11", "script-message cineadapt-fullscreen" }, new[] { "ESC", "script-message cineadapt-exit-fullscreen" }, new[] { "MBTN_LEFT_DBL", "script-message cineadapt-fullscreen" } };
                foreach (string[] binding in bindings) {
                    if (binding[1].StartsWith("seek ", StringComparison.Ordinal))
                        binding[1] = "script-message cineadapt-seek " + binding[1].Split(' ')[1];
                    await Request(new object[] { "keybind", binding[0], binding[1] }, 3000);
                }
                await Set("input-vo-keyboard", true);
                await Set("input-cursor", true);
            }
            if (SandboxedProcess.Trace != null)
                SandboxedProcess.Trace("IPC readers running");
            // Properties are bounded, coalesced and never persisted as playback history.
            string[] observed = { "demuxer-start-time", "time-pos", "duration", "pause", "eof-reached", "idle-active", "seeking", "paused-for-cache", "demuxer-cache-state", "track-list", "chapter-list", "aid", "sid", "chapter", "video-codec", "video-params", "video-out-params", "video-dec-params", "hwdec-current", "current-vo", "current-ao", "audio-codec-name", "audio-params", "audio-out-params", "audio-device", "audio-device-list", "display-fps", "estimated-vf-fps", "container-fps", "frame-drop-count", "decoder-frame-drop-count", "mistimed-frame-count", "vo-delayed-frame-count", "avsync", "speed", "volume", "mute", "seekable", "video-target-params" };
            for (int i = 0; i < observed.Length; i++) {
                if (SandboxedProcess.Trace != null)
                    SandboxedProcess.Trace("Observe " + observed[i]);
                await Request(new object[] { "observe_property", i + 1, observed[i] }, 3000);
            }
            var watch = Stopwatch.StartNew();
            while ((!loaded || Json.Array(Property("track-list")).Length == 0) && watch.ElapsedMilliseconds < 12000 && !Ended && Failure == null)
                await Task.Delay(50);
            if (Property("track-list") == null || Json.Array(Property("track-list")).Length == 0)
                throw new IOException("The isolated player could not open this media. " + (Failure ?? "No supported tracks were reported."));
            if (!headless && Json.Array(Property("track-list")).Any(track => Json.Text(Json.Get(track, "type")) == "video")) {
                var ready = Stopwatch.StartNew();
                while (Property("current-vo") == null && ready.ElapsedMilliseconds < 6000 && !Ended && Failure == null)
                    await Task.Delay(50);
                if (Property("current-vo") == null)
                    throw new IOException("The GPU renderer could not initialize. Playback remains stopped.");
                surface = VideoSurface.Attach(process.Id, window);
            }
            if (!headless)
                await Set("pause", false);
            if (Container.Incomplete && start > 0)
                await Seek(start, true);
            Task heartbeat = Task.Run(async delegate {
                while (!disposed) {
                    await Task.Delay(2000);
                    if (disposed)
                        break;
                    try {
                        await Request(new object[] { "get_property", "mpv-version" }, 3000);
                        foreach (string key in new[] { "time-pos", "audio-params", "audio-out-params", "audio-codec-name", "video-target-params" }) {
                            try {
                                await Get(key);
                            } catch (IOException) { lock (gate) properties[key] = null; }
                        }
                    } catch { if (!disposed) { Fail("Playback helper stopped responding. Retry reopens the selected file."); process.Kill(); } break; }
                }
            });
        }
        internal static List<string> Options(PlaybackPlan plan, IntPtr window, bool headless, bool muted, double start) {
            var args = new List<string> { "--no-config", "--load-scripts=no", "--scripts=", "--ytdl=no", "--osc=no", "--load-stats-overlay=no", "--load-osd-console=no", "--load-auto-profiles=no", "--load-select=no", "--load-positioning=no", "--input-default-bindings=no", "--input-conf=", "--input-terminal=no", "--input-vo-keyboard=no", "--input-media-keys=no", "--input-cursor=no", "--access-references=no", "--autoload-files=no", "--sub-auto=no", "--audio-file-auto=no", "--cover-art-auto=no", "--embeddedfonts=no", "--sub-ass=no", "--use-filedir-conf=no", "--save-position-on-quit=no", "--resume-playback=no", "--write-filename-in-watch-later-config=no", "--watch-later-options=", "--cookies=no", "--cache-on-disk=no", "--demuxer-max-bytes=" + ResourceBudget.CacheMiB + "MiB", "--demuxer-max-back-bytes=64MiB", "--demuxer-readahead-secs=20", "--demuxer-lavf-o=protocol_whitelist=pipe", "--demuxer-mkv-subtitle-preroll=yes", "--hwdec=auto-safe", "--vd-lavc-threads=0", "--video-sync=audio", "--interpolation=no", "--keep-open=yes", "--idle=yes", "--pause=yes", "--sid=no", "--ao=wasapi", "--audio-channels=auto", "--volume=100", "--volume-max=100", "--msg-level=all=warn,ao=info,ad=info,cplayer=info", "--terminal=no" };
            if (headless) {
                args.Add("--vo=null");
                args.Add("--ao=null");
                args.Add("--hwdec=no");
            } else {
                args.Add("--vo=gpu-next");
                args.Add("--gpu-api=d3d11");
                args.Add("--gpu-context=d3d11");
                args.Add("--force-window=yes");
                args.Add("--geometry=1x1+0+0");
                args.Add("--border=no");
                args.Add("--title=CineAdapt video");
                args.Add("--target-colorspace-hint=auto");
            }
            if (plan.Picture == PictureMode.Sdr || !plan.HdrAvailable) {
                args.Add("--target-trc=bt.1886");
                args.Add("--target-prim=bt.709");
            }
            if (plan.Picture == PictureMode.Hdr10Base)
                args.Add("--vf=format=dolbyvision=no:enhancement-layer=no:hdr10plus=no");
            if (plan.BitstreamCodecs.Length > 0) {
                args.Add("--audio-spdif=" + String.Join(",", plan.BitstreamCodecs));
                args.Add("--audio-exclusive=yes");
            }
            if (muted)
                args.Add("--mute=yes");
            if (start > 0)
                args.Add("--start=" + start.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return args;
        }
        async Task ReadLoop() {
            try {
                if (SandboxedProcess.Trace != null)
                    SandboxedProcess.Trace("Read loop entered");
                using (var reader = new StreamReader(client, new UTF8Encoding(false, true), false, 4096, true)) {
                    var line = new StringBuilder();
                    var buffer = new char[4096];
                    while (!disposed) {
                        int count = await reader.ReadAsync(buffer, 0, buffer.Length);
                        if (count == 0)
                            break;
                        for (int i = 0; i < count; i++) {
                            if (buffer[i] == '\n') {
                                Handle(Json.Read(line.ToString()));
                                line.Clear();
                            } else {
                                if (line.Length >= 2097152)
                                    throw new IOException("Playback reply exceeds the diagnostic budget.");
                                line.Append(buffer[i]);
                            }
                        }
                    }
                }
                if (!disposed)
                    Fail("Playback helper disconnected.");
            } catch (Exception) { if (!disposed) Fail("Playback communication failed or exceeded its bounds."); }
        }
        void Handle(object message) {
            int id = (int)Json.Number(Json.Get(message, "request_id"), 0);
            lock (gate) {
                if (id > 0) {
                    TaskCompletionSource<object> task;
                    if (pending.TryGetValue(id, out task)) {
                        pending.Remove(id);
                        if (Json.Text(Json.Get(message, "error")) == "success")
                            task.TrySetResult(Json.Get(message, "data"));
                        else
                            task.TrySetException(new IOException("Playback command rejected: " + Json.Text(Json.Get(message, "error"))));
                    }
                }
                string evt = Json.Text(Json.Get(message, "event"));
                if (evt == "log-message" && logTail.Length < 65536) {
                    string text = Json.Text(Json.Get(message, "text"));
                    logTail.Append(text.Substring(0, Math.Min(text.Length, 65536 - logTail.Length)));
                }
                if (evt == "file-loaded")
                    loaded = true;
                if (evt == "playback-restart")
                    restarts++;
                if (evt == "client-message") {
                    object[] args = Json.Array(Json.Get(message, "args"));
                    if (args.Length == 1) {
                        string command = Json.Text(args[0]);
                        if (command == "cineadapt-fullscreen")
                            uiAction = PlayerAction.EnterFullscreen;
                        else if (command == "cineadapt-exit-fullscreen")
                            uiAction = PlayerAction.ExitFullscreen;
                    }
                }
                if (evt == "client-message") {
                    object[] args = Json.Array(Json.Get(message, "args"));
                    if (args.Length == 2 && Json.Text(args[0]) == "cineadapt-seek") {
                        double value;
                        if (Double.TryParse(Json.Text(args[1]), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) && new[] { 3.0, 10, 60, 300, -3, -10, -60, -300 }.Contains(value))
                            seekDelta = Math.Max(-3600, Math.Min(3600, seekDelta + value));
                    }
                }
                if (evt == "property-change") {
                    string name = Json.Text(Json.Get(message, "name"));
                    object value = Json.Get(message, "data");
                    properties[name] = value;
                    if (name == "demuxer-cache-state")
                        availableEnd = Math.Max(availableEnd, Json.Number(Json.Get(value, "cache-end"), 0));
                    if (name == "time-pos" && Json.Number(value, 0) > 0.1)
                        seenPlaying = true;
                    if (name == "paused-for-cache") {
                        bool buffering = value is bool && (bool)value;
                        if (buffering && !lastBuffer && seenPlaying)
                            rebuffers++;
                        lastBuffer = buffering;
                    }
                    if (name == "seeking" && value is bool && !(bool)value && seekClock != null) {
                        lastSeekMilliseconds = seekClock.Elapsed.TotalMilliseconds;
                        seekClock = null;
                    }
                }
                if (evt == "end-file" && Json.Text(Json.Get(message, "reason")) == "error")
                    failure = "The decoder or output rejected playback. Try channel PCM or SDR, then Retry.";
            }
        }
        void DrainLog() {
            try {
                byte[] buffer = new byte[4096];
                int total = 0, count;
                while (!disposed && (count = process.Output.Read(buffer, 0, buffer.Length)) > 0) {
                    total += count;
                    lock (gate) {
                        if (logTail.Length < 65536)
                            logTail.Append(Encoding.UTF8.GetString(buffer, 0, Math.Min(count, 65536 - logTail.Length)));
                    }
                    if (total > 1048576) {
                        Fail("Playback exceeded its diagnostic output budget.");
                        process.Kill();
                        break;
                    }
                }
            } catch { }
        }
        void Fail(string message) {
            lock (gate) {
                failure = message;
                foreach (var item in pending.Values)
                    item.TrySetException(new IOException(message));
                pending.Clear();
            }
        }
        internal async Task<object> Request(object[] command, int timeout) {
            if (disposed || writer == null)
                throw new IOException("Playback is closed.");
            int id = Interlocked.Increment(ref nextId);
            var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (gate) {
                if (pending.Count >= 64)
                    throw new IOException("Playback command queue is full.");
                pending.Add(id, completion);
            }
            try {
                await commands.WaitAsync();
                try {
                    await writer.WriteLineAsync(Json.Write(new {
                        command = command,
                        request_id = id
                    }));
                } finally { commands.Release(); }
                if (await Task.WhenAny(completion.Task, Task.Delay(timeout)) != completion.Task)
                    throw new TimeoutException("Playback helper did not respond.");
                return await completion.Task;
            } finally { lock (gate) pending.Remove(id); }
        }
        internal Task<object> Set(string property, object value) {
            return Request(new object[] { "set_property", property, value }, 3000);
        }
        internal async Task<object> Get(string property) {
            object value = await Request(new object[] { "get_property", property }, 3000);
            lock (gate)
                properties[property] = value;
            return value;
        }
        public async Task TogglePause() {
            await Request(new object[] { "cycle", "pause" }, 3000);
        }
        public async Task SetPaused(bool paused) {
            await Set("pause", paused);
        }
        public async Task SetCacheLimitMiB(int mebibytes) {
            if (mebibytes <= 0 || mebibytes > 65536)
                throw new ArgumentOutOfRangeException("mebibytes");
            await Set("demuxer-max-bytes", (long)mebibytes * 1024 * 1024);
        }
        public async Task SelectSubtitle(int? trackId) {
            await Set("sid", trackId.HasValue ? (object)trackId.Value : "no");
        }
        // A seek into a cold, multi-gigabyte remux or a track switch that reopens an exclusive bitstream device can take
        // longer than five seconds; the wait stays bounded so a real stall still surfaces as an error.
        const int SeekDeadlineMilliseconds = 20000;
        public async Task Seek(double seconds, bool absolute) {
            if (Double.IsNaN(seconds) || Double.IsInfinity(seconds))
                throw new ArgumentException("Invalid seek");
            if (Container != null && Container.Incomplete) {
                seconds = Math.Max(0, Math.Min(AvailableSeekLimit, absolute ? seconds : Json.Number(Property("time-pos"), 0) + seconds));
                absolute = true;
            }
            int previous, generation = Interlocked.Increment(ref seekGeneration);
            lock (gate) {
                seekClock = Stopwatch.StartNew();
                previous = restarts;
            }
            await Request(new object[] { "seek", seconds, absolute ? "absolute+exact" : "relative+exact" }, 3000);
            var deadline = Stopwatch.StartNew();
            while (!disposed && generation == seekGeneration && deadline.ElapsedMilliseconds < SeekDeadlineMilliseconds) {
                lock (gate) {
                    if (restarts > previous)
                        return;
                }
                await Task.Delay(20);
            }
            if (!disposed && generation == seekGeneration)
                throw new TimeoutException("The seek did not restart playback within " + SeekDeadlineMilliseconds / 1000 + " seconds (cold reads of very large files and exclusive bitstream devices can be slow).");
        }
        public async Task SelectAudio(int trackId) {
            // The pause state is read from the player itself, not from the observed-property cache: right after open the cache can still hold
            // the initial paused value, and restoring that would leave playback frozen. It is restored even when the seek fails or times out.
            double position = 0;
            try { position = Json.Number(await Get("time-pos"), 0); } catch (IOException) { position = Json.Number(Property("time-pos"), 0); }
            bool wasPaused = Object.Equals(await Get("pause"), true);
            await Set("pause", true);
            try {
                await Set("aid", trackId);
                await Seek(position, true);
            } finally {
                try { await Set("pause", wasPaused); } catch (IOException) { } catch (ObjectDisposedException) { }
            }
            var deadline = Stopwatch.StartNew();
            while (deadline.ElapsedMilliseconds < 3000) {
                try {
                    if (await Get("audio-params") != null)
                        return;
                } catch (IOException) { }
                await Task.Delay(50);
            }
            throw new IOException("The selected audio track did not initialize. Select another track or Retry.");
        }
        public void Dispose() {
            disposed = true;
            Fail("Playback closed.");
            if (surface != null)
                surface.Dispose();
            if (process != null) {
                process.Kill();
                process.Dispose();
            }
            if (client != null)
                client.Dispose();
        }
    }
}
