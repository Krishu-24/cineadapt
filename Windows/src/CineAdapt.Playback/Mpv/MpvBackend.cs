using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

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
        // ---- Marked scenes ----
        // The boundary is enforced inside mpv: its `end` option is armed at the start of the next marked range, so the player core
        // clips audio and video exactly there (verified sample- and frame-exact on a generated fixture). A guard in this class, not
        // a UI timer, then seeks past the range. Seeks are planned so the player never decodes-and-shows a frame inside a range.
        IReadOnlyList<SkipRange> skip = new SkipRange[0]; double hardEnd; double? armedEnd; double armedStart = -1; volatile bool opened;
        readonly SemaphoreSlim skipGate = new SemaphoreSlim(1, 1), skipSignal = new SemaphoreSlim(0, 1);
        int skipJumps; SkipRange? lastSkip; DateTime lastSkipAt; string skipFault; readonly Queue<DateTime> recentJumps = new Queue<DateTime>();
        // Development checks only: write what the headless helper presented (frames and audio) to the sandbox capture folder.
        internal string CaptureForCheck;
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
        volatile VideoSurface surface; PlayerAction uiAction;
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
        public IntPtr VideoWindow => surface?.Handle ?? IntPtr.Zero;
        // The renderer's window exists before it has drawn anything; until it has, it shows whatever is behind it.
        // Ready once a frame was shown after the window appeared (a playback restart, or the clock moving), or after 2 s.
        int restartsAtAttach; double? positionAtAttach; Stopwatch attachClock;
        public bool PictureReady {
            get {
                if (surface == null || attachClock == null) return false;
                if (Volatile.Read(ref restarts) > restartsAtAttach || attachClock.ElapsedMilliseconds > 2000) return true;
                double? now = Real("time-pos");
                return now.HasValue && positionAtAttach.HasValue && Math.Abs(now.Value - positionAtAttach.Value) > 0.04 && !Flag("seeking");
            }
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
                if (!Flag("eof-reached")) {
                    // Opened paused at the start of a marked ending, mpv shows the last safe frame without reporting end of file.
                    double? end, at = Real("time-pos");
                    double start;
                    lock (gate) {
                        end = armedEnd;
                        start = armedStart;
                    }
                    if (start < 0 || !end.HasValue || !at.HasValue || at.Value < end.Value - 0.1 || Flag("seeking"))
                        return false;
                    var armedRanges = Effective();
                    int armedIndex = IndexOfStart(armedRanges, start);
                    return armedIndex >= 0 && Final(armedRanges, armedIndex);
                }
                // A stop at the start of a marked range that has safe content after it is not the end: the guard is moving past it.
                double? armedStop;
                lock (gate) {
                    if (skipFault != null || armedStart < 0 || skip.Count == 0)
                        return true;
                    armedStop = armedEnd;
                }
                // While the guard jumps past one range it arms the next before mpv clears the old stop, so for a moment the stale
                // stop is paired with the next range (measured: a marked ending, reported as the end at 22.5 s of 40). A stop counts
                // only where the armed boundary is.
                double? position = Real("time-pos");
                if (armedStop.HasValue && position.HasValue && position.Value < armedStop.Value - 0.75)
                    return false;
                var ranges = Effective();
                int index = IndexOfStart(ranges, armedStart);
                return index < 0 || Final(ranges, index);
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

        public SkipReport Skip {
            get {
                lock (gate)
                    return new SkipReport { Active = skip.Count > 0, Ranges = skip.Count, Jumps = skipJumps, Last = lastSkip, LastAt = lastSkipAt, Fault = skipFault };
            }
        }
        bool SkipActive {
            get {
                lock (gate)
                    return skip.Count > 0;
            }
        }
        // The saved ranges clipped to the movie (a range past the end is ignored, one running past it ends there).
        IReadOnlyList<SkipRange> Effective() {
            IReadOnlyList<SkipRange> current;
            lock (gate)
                current = skip;
            return SkipRanges.Clip(current, Real("duration") ?? 0);
        }
        static int IndexOfStart(IReadOnlyList<SkipRange> ranges, double start) {
            for (int i = 0; i < ranges.Count; i++)
                if (Math.Abs(ranges[i].Start - start) < 0.002)
                    return i;
            return -1;
        }
        // A range that runs to the end of the movie: reaching it is the end of playback.
        bool Final(IReadOnlyList<SkipRange> ranges, int index) {
            double duration = Real("duration") ?? 0;
            return duration > 0 && ranges[index].End >= duration - 0.05;
        }
        // Matroska stores timestamps in whole milliseconds, so a frame's decoded time can be up to half a millisecond early. The
        // boundary is armed 2 ms before a range starts as a margin for that (2 ms of safe content is not played). Measured on the
        // timecoded fixture: video stops on the last frame before the range and audio before its first sample. After a jump, video
        // resumes on the range's end frame exactly; mpv aligns audio to that frame, which can let one sample (about 0.02 ms) from
        // just before the end through.
        const double Guard = 0.002;
        static double Stop(SkipRange range) {
            return Math.Max(0, range.Start - Guard);
        }
        static string Seconds(double value) {
            return value.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        }
        public async Task SetSkipRanges(IReadOnlyList<SkipRange> ranges) {
            var merged = SkipRanges.Merge(ranges ?? new SkipRange[0]);
            lock (gate) {
                skip = merged;
                skipFault = null;
                recentJumps.Clear();
            }
            if (!opened || disposed)
                return;
            await skipGate.WaitAsync();
            try {
                await Rearm();
            } finally { skipGate.Release(); }
        }
        async Task<double> FreshPosition() {
            try {
                return Json.Number(await Get("time-pos"), Real("time-pos") ?? armedEnd ?? 0);
            } catch (IOException) { return Real("time-pos") ?? armedEnd ?? 0; }
        }
        async Task Arm(double? end, double start) {
            await Set("end", end.HasValue ? Seconds(end.Value) : "none");
            lock (gate) {
                armedEnd = end;
                armedStart = start;
            }
        }
        // Where the player really goes for a landing point, and which `end` to arm. Never seeks into a marked range: a landing
        // inside one (only possible when an incomplete file caps seeking) or at the very end of a movie whose ending is marked
        // stops at that range's start instead, so nothing of it is presented.
        void Plan(IReadOnlyList<SkipRange> ranges, double landed, out double target, out double? end, out double start) {
            double duration = Real("duration") ?? 0;
            target = landed;
            int armed;
            int inside = SkipRanges.Containing(ranges, landed);
            if (inside >= 0) {
                target = ranges[inside].Start;
                armed = inside;
            } else if (duration > 0 && landed >= duration - 0.05 && ranges.Count > 0 && Final(ranges, ranges.Count - 1)) {
                armed = ranges.Count - 1;
                target = ranges[armed].Start;
            } else armed = SkipRanges.NextAfter(ranges, landed);
            end = armed >= 0 ? Stop(ranges[armed]) : (double?)null;
            start = armed >= 0 ? ranges[armed].Start : -1;
            if (hardEnd > 0 && (end == null || hardEnd < end.Value)) {
                end = hardEnd;
                start = -1;
            }
        }
        // Moves from `current` towards `target` under the skip rules. Caller holds skipGate.
        async Task SeekCore(double current, double target) {
            var ranges = Effective();
            double landed = SkipRanges.Land(ranges, current, target);
            if (Container != null && Container.Incomplete)
                landed = Math.Max(0, Math.Min(AvailableSeekLimit, landed));
            double destination, start; double? end;
            Plan(ranges, landed, out destination, out end, out start);
            double? previous;
            lock (gate)
                previous = armedEnd;
            bool later = !Nullable.Equals(previous, end) && previous.HasValue && (!end.HasValue || end.Value > previous.Value);
            // Moving the boundary later while playback is about to reach the old one could let the old range start before the
            // seek takes effect; pause around that switch (and restore playing afterwards).
            // Likewise when the new boundary is armed after the seek and lies just after the destination.
            bool playing = !Flag("pause") && !Flag("eof-reached");
            bool hold = playing && ((later && current < previous.Value && previous.Value - current < 1.5) || (end.HasValue && end.Value < current && end.Value - destination < 1.5));
            if (hold)
                await Set("pause", true);
            try {
                if (end.HasValue && end.Value < current) {
                    // An earlier boundary than the present position: seek first so the player is not stopped mid-seek.
                    await SeekRaw(destination, () => Arm(end, start));
                } else {
                    await Arm(end, start);
                    await SeekRaw(destination, null);
                }
            } finally {
                if (hold)
                    try { await Set("pause", false); } catch (IOException) { } catch (TimeoutException) { }
            }
            try { await Get("eof-reached"); } catch (IOException) { }
        }
        // After the ranges or the setting changed. Caller holds skipGate.
        async Task Rearm() {
            var ranges = Effective();
            await Set("keep-open-pause", ranges.Count == 0);
            double position = await FreshPosition();
            bool stopped = Object.Equals(await Get("eof-reached"), true);
            double duration = Real("duration") ?? 0;
            if (ranges.Count == 0) {
                await Arm(hardEnd > 0 ? hardEnd : (double?)null, -1);
                // Stopped at a former boundary with the movie still going: continue from there.
                if (stopped && (duration <= 0 || position < duration - 0.25) && (hardEnd <= 0 || position < hardEnd - 0.25))
                    await SeekRaw(position, null);
                return;
            }
            int inside = SkipRanges.Containing(ranges, position);
            if (inside >= 0) {
                await SeekCore(position, ranges[inside].End);
                return;
            }
            double destination, start; double? end;
            Plan(ranges, position, out destination, out end, out start);
            await Arm(end, start);
            if (stopped && (duration <= 0 || position < duration - 0.25) && (!end.HasValue || end.Value > position + 0.01))
                await SeekRaw(position, null);
        }
        // Runs at every stop while skipping is on. A stop at a marked range's start moves past the range; a stop at the start of a
        // range that runs to the end of the movie is the end of playback. Caller holds skipGate.
        async Task GuardOnce() {
            if (!SkipActive || !Flag("eof-reached") || Flag("seeking"))
                return;
            if (!Object.Equals(await Get("eof-reached"), true))
                return;
            var ranges = Effective();
            double position = await FreshPosition(), duration = Real("duration") ?? 0, target;
            double? end; double start;
            lock (gate) {
                end = armedEnd;
                start = armedStart;
            }
            int index = SkipRanges.Containing(ranges, position);
            if (index < 0 && start >= 0 && end.HasValue && position >= end.Value - 0.75)
                index = IndexOfStart(ranges, start);
            // A seek that bypassed the planner past the armed boundary stops immediately, and mpv then reports a meaningless time
            // (measured: near 0). The stop still came from the armed range, so continue after it rather than trust that time.
            bool implausible = start >= 0 && end.HasValue && position < end.Value - 0.75 && !(Container != null && Container.Incomplete);
            if (implausible)
                index = IndexOfStart(ranges, start);
            Note("stop at " + Seconds(position) + " s, armed " + (end.HasValue ? Seconds(end.Value) : "none") + (implausible ? " (time not plausible)" : "") + ", range " + (index >= 0 ? ranges[index].ToString() : "none"));
            if (index >= 0) {
                if (Final(ranges, index))
                    return;
                target = implausible ? ranges[index].End : Math.Max(position, ranges[index].End);
            } else if (end.HasValue && position > end.Value + 0.25 && (duration <= 0 || position < duration - 0.25)) {
                target = position; // an unplanned seek passed the boundary into safe content: re-arm and continue
            } else return; // the real end of the file or of a preview
            lock (gate) {
                DateTime now = DateTime.UtcNow;
                recentJumps.Enqueue(now);
                while (recentJumps.Count > 0 && now - recentJumps.Peek() > TimeSpan.FromSeconds(3))
                    recentJumps.Dequeue();
                if (recentJumps.Count > 12) {
                    skipFault = "Family mode stopped skipping: the movie kept reaching scenes to skip faster than it could play. Check the scenes.";
                    return;
                }
            }
            await SeekCore(implausible ? ranges[index].Start : position, target);
            if (index >= 0)
                lock (gate) {
                    skipJumps++;
                    lastSkip = ranges[index];
                    lastSkipAt = DateTime.UtcNow;
                }
        }
        void Note(string text) {
            lock (gate) {
                if (logTail.Length < 65536)
                    logTail.Append("[family mode] " + text + "\n");
            }
        }
        async Task GuardLoop() {
            while (!disposed) {
                await skipSignal.WaitAsync(150);
                if (disposed)
                    break;
                if (!SkipActive || !Flag("eof-reached"))
                    continue;
                lock (gate) {
                    if (skipFault != null)
                        continue;
                }
                await skipGate.WaitAsync();
                try {
                    await GuardOnce();
                } catch (Exception) { } finally { skipGate.Release(); }
            }
        }

        public Task Open(string path, PlaybackPlan plan, IntPtr window, bool headless, bool muted, double start, double endAt = 0) {
            return Task.Run(() => OpenCore(path, plan, window, headless, muted, start, endAt, false));
        }
        // Development check only: demux a raw TrueHD elementary stream.
        internal Task OpenRawTrueHdReference(string path, PlaybackPlan plan) {
            return Task.Run(() => OpenCore(path, plan, IntPtr.Zero, true, true, 0, 0, true));
        }
        async Task OpenCore(string path, PlaybackPlan plan, IntPtr window, bool headless, bool muted, double start, double endAt, bool rawTrueHdReference) {
            string executable = Runtime.Verify("mpv.exe");
            if (disposed)
                throw new OperationCanceledException();
            string pipe = "cineadapt-" + Guid.NewGuid().ToString("N");
            // Never bind the inherited server handle to the CLR completion port:
            // mpv issues its own OVERLAPPED operations in a different address space.
            using (var server = PrivatePipe.Create(pipe)) {
                lock (gate) {
                    if (disposed) throw new OperationCanceledException();
                    client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                }
                client.Connect(2000);
                server.Connected();
                using (var media = SandboxedProcess.OpenMedia(path)) {
                    Readable(media);
                    Mark("media readable");
                    Container = await ContainerProbe.Read(media, () => disposed);
                    Mark("container header read");
                    media.Seek(0, SeekOrigin.Begin);
                    // Marked scenes apply from the first frame: a start inside a range opens stopped at that range's start (nothing of
                    // it is shown) and the guard moves past it once the duration is known; otherwise `end` is armed at the next range.
                    double begin = Container.Incomplete ? 0 : start;
                    hardEnd = endAt > 0 ? endAt : 0;
                    List<SkipRange> initial;
                    lock (gate)
                        initial = SkipRanges.Merge(skip);
                    double? initialEnd = null; double initialStart = -1;
                    if (initial.Count > 0) {
                        int inside = SkipRanges.Containing(initial, begin);
                        if (inside >= 0)
                            begin = initial[inside].Start;
                        int next = inside >= 0 ? inside : SkipRanges.NextAfter(initial, begin);
                        if (next >= 0) {
                            initialEnd = Stop(initial[next]);
                            initialStart = initial[next].Start;
                        }
                    }
                    if (hardEnd > 0 && (initialEnd == null || hardEnd < initialEnd.Value)) {
                        initialEnd = hardEnd;
                        initialStart = -1;
                    }
                    var args = Options(plan, window, headless, muted, begin);
                    if (rawTrueHdReference) {
                        args.Add("--demuxer=lavf");
                        args.Add("--demuxer-lavf-format=truehd");
                    }
                    if (initialEnd.HasValue)
                        args.Add("--end=" + Seconds(initialEnd.Value));
                    if (initial.Count > 0)
                        args.Add("--keep-open-pause=no");
                    lock (gate) {
                        armedEnd = initialEnd;
                        armedStart = initialStart;
                    }
                    if (CaptureForCheck != null && headless) {
                        args[args.IndexOf("--vo=null")] = "--vo=image";
                        args[args.IndexOf("--ao=null")] = "--ao=pcm";
                        args.Add("--vo-image-format=png");
                        args.Add("--vo-image-outdir=" + Path.Combine(CaptureForCheck, "frames"));
                        args.Add("--ao-pcm-file=" + Path.Combine(CaptureForCheck, "audio.wav"));
                    }
                    args.Add("--input-ipc-client=handle://" + server.Handle.ToInt64().ToString());
                    args.Add("--");
                    args.Add("fd://0");
                    if (disposed) throw new OperationCanceledException();
                    // Creating the AppContainer and launching a helper can take time. Never hold
                    // the state lock here: the UI reads playback properties and can close mid-open.
                    var launched = SandboxedProcess.Start(executable, args, media, server.Handle, ResourceBudget.ProcessLimit, null, CaptureForCheck);
                    lock (gate) {
                        if (disposed) {
                            launched.Dispose(); // release the kill-on-close job
                            throw new OperationCanceledException();
                        }
                        process = launched;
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
                string[][] bindings = { new[] { "SPACE", "cycle pause" }, new[] { "LEFT", "seek -10 relative+exact" }, new[] { "RIGHT", "seek 10 relative+exact" }, new[] { "1", "seek 3 relative+exact" }, new[] { "2", "seek 10 relative+exact" }, new[] { "3", "seek 60 relative+exact" }, new[] { "4", "seek 300 relative+exact" }, new[] { "!", "seek -3 relative+exact" }, new[] { "@", "seek -10 relative+exact" }, new[] { "#", "seek -60 relative+exact" }, new[] { "$", "seek -300 relative+exact" }, new[] { "FORWARD", "seek 10 relative+exact" }, new[] { "REWIND", "seek -10 relative+exact" }, new[] { "F11", "script-message cineadapt-fullscreen" }, new[] { "ESC", "script-message cineadapt-exit-fullscreen" }, new[] { "MBTN_LEFT_DBL", "script-message cineadapt-fullscreen" } };
                foreach (string[] binding in bindings)
                    if (binding[1].StartsWith("seek ", StringComparison.Ordinal))
                        binding[1] = "script-message cineadapt-seek " + binding[1].Split(' ')[1];
                // Sent together (replies carry request IDs): one round trip instead of eighteen while mpv is still starting.
                await Task.WhenAll(bindings.Select(binding => Request(new object[] { "keybind", binding[0], binding[1] }, 3000))
                    .Concat(new[] { Set("input-vo-keyboard", true), Set("input-cursor", true) }));
            }
            if (SandboxedProcess.Trace != null)
                SandboxedProcess.Trace("IPC readers running");
            // Properties are bounded, coalesced and never persisted as playback history.
            string[] observed = { "demuxer-start-time", "time-pos", "duration", "pause", "eof-reached", "idle-active", "seeking", "paused-for-cache", "demuxer-cache-state", "track-list", "chapter-list", "aid", "sid", "chapter", "video-codec", "video-params", "video-out-params", "video-dec-params", "hwdec-current", "current-vo", "current-ao", "audio-codec-name", "audio-params", "audio-out-params", "audio-device", "audio-device-list", "display-fps", "estimated-vf-fps", "container-fps", "frame-drop-count", "decoder-frame-drop-count", "mistimed-frame-count", "vo-delayed-frame-count", "avsync", "speed", "volume", "mute", "seekable", "video-target-params" };
            // Writes are serialized by Request and replies carry individual request IDs.
            // Register this fixed set together instead of waiting a round trip for each one.
            await Task.WhenAll(observed.Select((name, index) =>
                Request(new object[] { "observe_property", index + 1, name }, 3000)));
            Mark("helper connected");
            var watch = Stopwatch.StartNew();
            // Observation replays current property values even if the client connected
            // after file-loaded. A ready decoder must not wait for a past event.
            while ((Json.Array(Property("track-list")).Length == 0 ||
                    (!loaded && Property("time-pos") == null && Property("current-vo") == null && Property("current-ao") == null)) &&
                    watch.ElapsedMilliseconds < 12000 && !disposed && !Ended && Failure == null)
                await Task.Delay(50);
            if (Property("track-list") == null || Json.Array(Property("track-list")).Length == 0)
                throw new IOException("The isolated player could not open this media. " + (Failure ?? "No supported tracks were reported."));
            Mark("tracks reported");
            if (!headless && Json.Array(Property("track-list")).Any(track => Json.Text(Json.Get(track, "type")) == "video")) {
                var ready = Stopwatch.StartNew();
                while (Property("current-vo") == null && ready.ElapsedMilliseconds < 6000 && !Ended && Failure == null)
                    await Task.Delay(50);
                if (Property("current-vo") == null)
                    throw new IOException("The GPU renderer could not initialize. Playback remains stopped.");
                var attached = VideoSurface.Attach(process.Id, window);
                lock (gate) {
                    if (disposed) {
                        attached.Dispose();
                        throw new OperationCanceledException();
                    }
                    restartsAtAttach = restarts;
                    positionAtAttach = Real("time-pos");
                    attachClock = Stopwatch.StartNew();
                    surface = attached;
                }
            }
            Mark("video ready");
            if (!headless)
                await Set("pause", false);
            opened = true;
            Task guard = Task.Run((Func<Task>)GuardLoop);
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
        static void Mark(string stage) {
            var trace = SandboxedProcess.Trace;
            if (trace != null)
                trace("backend: " + stage);
        }
        // The broker reads (never parses) the first block itself, so a drive that refuses reads is reported as that, not as a
        // parser or decoder failure, and before a helper is started.
        internal static void Readable(FileStream media) {
            try {
                media.Seek(0, SeekOrigin.Begin);
                var block = new byte[65536];
                int got = media.Read(block, 0, block.Length);
                if (got == 0 && media.Length > 0)
                    throw new IOException("no bytes");
                media.Seek(0, SeekOrigin.Begin);
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                throw new IOException(DriveReadFailure);
            }
        }
        internal const string DriveReadFailure = "Windows could not read this file: the drive reported a read error. Reconnect the drive (or copy the movie to the internal disk) and try again.";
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
                // The broker owns this window's size and place; mpv must not resize it when the first frame arrives
                // (after a restart that happens after placement and left the picture at the screen corner).
                args.Add("--auto-window-resize=no");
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
                    Interlocked.Increment(ref restarts);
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
                    if (name == "eof-reached" && Object.Equals(value, true) && skipSignal.CurrentCount == 0)
                        try { skipSignal.Release(); } catch (SemaphoreFullException) { }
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
        // ---- Seek queue ----
        readonly object seekLock = new object();
        double? queuedSeek, runningSeek; Task seekPump;
        public double? PendingSeek {
            get {
                lock (seekLock)
                    return queuedSeek ?? runningSeek;
            }
        }
        public Task Seek(double seconds, bool absolute) {
            if (Double.IsNaN(seconds) || Double.IsInfinity(seconds))
                throw new ArgumentException("Invalid seek");
            lock (seekLock) {
                double basis = queuedSeek ?? runningSeek ?? Real("time-pos") ?? 0;
                double target = Math.Max(0, absolute ? seconds : basis + seconds), duration = Real("duration") ?? 0;
                if (duration > 0)
                    target = Math.Min(duration, target);
                queuedSeek = target;
                if (seekPump == null)
                    seekPump = Task.Run((Func<Task>)PumpSeeks);
                return seekPump;
            }
        }
        // Runs queued seeks one at a time, always to the latest destination; ends (under the lock) when the queue is empty.
        async Task PumpSeeks() {
            while (true) {
                double target;
                lock (seekLock) {
                    if (queuedSeek == null || disposed) {
                        queuedSeek = runningSeek = null;
                        seekPump = null;
                        return;
                    }
                    target = queuedSeek.Value;
                    queuedSeek = null;
                    runningSeek = target;
                }
                try {
                    await SeekTo(target);
                } catch {
                    lock (seekLock) {
                        // A newer destination is still worth trying; otherwise report the failure to every waiting caller.
                        if (queuedSeek != null && !disposed)
                            continue;
                        queuedSeek = runningSeek = null;
                        seekPump = null;
                    }
                    throw;
                }
            }
        }
        async Task SeekTo(double target) {
            if (opened && SkipActive) {
                // Seek bar, chapters, keys and remote buttons all arrive here: the destination follows the marked-scene rules.
                await skipGate.WaitAsync();
                try {
                    await SeekCore(await FreshPosition(), target);
                } finally { skipGate.Release(); }
                return;
            }
            if (Container != null && Container.Incomplete)
                target = Math.Max(0, Math.Min(AvailableSeekLimit, target));
            await SeekCommand(target, true, null);
        }
        Task SeekRaw(double seconds, Func<Task> afterCommand) {
            return SeekCommand(seconds, true, afterCommand);
        }
        // Issues one exact seek and waits for playback to restart. afterCommand runs once the player has accepted the seek and
        // before it resumes (mpv applies the seek in its next playback iteration, after already-queued commands).
        async Task SeekCommand(double seconds, bool absolute, Func<Task> afterCommand) {
            int previous, generation = Interlocked.Increment(ref seekGeneration);
            lock (gate) {
                seekClock = Stopwatch.StartNew();
                previous = restarts;
            }
            await Request(new object[] { "seek", seconds, absolute ? "absolute+exact" : "relative+exact" }, 3000);
            if (afterCommand != null)
                await afterCommand();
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
            lock (gate) {
                if (disposed) return;
                disposed = true;
            }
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
