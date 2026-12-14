using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;

namespace CineAdapt.Core {
    internal enum TrackKind {
        Video, Audio, Subtitle, Other
    }

    // Something the isolated player asked the broker to do (a key or mouse gesture inside the video window).
    internal enum PlayerAction {
        None, EnterFullscreen, ExitFullscreen
    }

    // One stream reported by the backend. Zero / null mean "not reported"; nothing is guessed.
    internal sealed class MediaTrack {
        internal int Id; internal TrackKind Kind; internal string Codec, Profile, Language, Title;
        internal double Width, Height, FramesPerSecond, SampleRate; internal int Channels;
        // Dolby Vision configuration the demuxer read from the container (0 = none reported). A source fact, not an output.
        internal int DolbyVisionProfile, DolbyVisionLevel;
    }

    // What the backend did about marked scenes. Jumps counts boundaries it moved past during playback (not clamped seeks).
    internal sealed class SkipReport {
        internal bool Active; internal int Ranges, Jumps; internal SkipRange? Last; internal DateTime LastAt; internal string Fault;
    }

    internal sealed class Chapter {
        internal double Time; internal string Title;
    }

    // Colour description of a picture stage (source, decoder output, or renderer target).
    internal sealed class VideoFormat {
        internal string Primaries, Gamma, Levels, PixelFormat;
    }

    // Description of the audio the backend submits to the output.
    internal sealed class AudioFormat {
        internal string Channels, Format; internal double SampleRate;
    }

    // The replaceable playback adapter from AGENTS.md ("external mpv first, libmpv or native later").
    // UI, optimizer and diagnostics speak only this contract: no mpv property names, option strings
    // or JSON leak past an implementation. Everything read here is *observed* by the backend; what
    // was requested lives in PlaybackPlan, and receiver-confirmed output is never claimed here.
    internal interface IPlaybackBackend : IDisposable {
        Task Open(string path, PlaybackPlan plan, IntPtr window, bool headless, bool muted, double start, double endAt = 0);

        // Observed state. Snapshots are cheap, thread-safe and may be stale by one backend update.
        double? Position {
            get;
        }
        double? Duration {
            get;
        }
        bool Paused {
            get;
        }
        bool EndReached {
            get;
        }
        bool Seekable {
            get;
        }
        int? AudioTrackId {
            get;
        }
        int? SubtitleTrackId {
            get;
        }
        IReadOnlyList<MediaTrack> Tracks {
            get;
        }
        IReadOnlyList<Chapter> Chapters {
            get;
        }
        ContainerEvidence Container {
            get;
        }
        string Failure {
            get;
        }
        // Seconds that can be sought to right now; the full duration unless the file is incomplete.
        double AvailableSeekLimit {
            get;
        }
        int Rebuffers {
            get;
        }
        double LastSeekMilliseconds {
            get;
        }

        // Output evidence. Null means the backend did not report it.
        string HardwareDecoder {
            get;
        }
        VideoFormat SourceVideo {
            get;
        }
        VideoFormat VideoTarget {
            get;
        }
        AudioFormat AudioOutput {
            get;
        }
        double? ContainerFps {
            get;
        }
        double? FramesDropped {
            get;
        }
        double? AvSyncSeconds {
            get;
        }
        // Labelled raw backend readings for the diagnostics report. Names are backend-specific.
        IReadOnlyList<KeyValuePair<string, string>> Observations();

        // Marked scenes (see SkipRanges): the backend never presents them. An empty list turns skipping off. May be called
        // before Open so the first frame already respects them. Every Seek is clamped by the same rules.
        Task SetSkipRanges(IReadOnlyList<SkipRange> ranges);
        SkipReport Skip {
            get;
        }

        // Seeks are queued, not stacked: while one is in flight, further requests replace its successor, and a relative request
        // counts from the latest requested destination. So five quick "+10 s" presses are one seek to +50 s, and the returned
        // task completes when the player has settled on the final destination.
        Task Seek(double seconds, bool absolute);
        // Where a queued or running seek is going (null when none): the UI shows this instead of the old position meanwhile.
        double? PendingSeek {
            get;
        }
        Task TogglePause();
        Task SetPaused(bool paused);
        Task SelectAudio(int trackId);
        Task SelectSubtitle(int? trackId);
        Task SetCacheLimitMiB(int mebibytes);

        // Video window placement and gestures; the video lives in the helper, the UI only publishes geometry.
        void PlaceVideo(Rectangle screenBounds, bool visible, bool raiseToTop);
        IntPtr VideoWindow { get; }
        bool PictureReady { get; } // the video window has drawn a frame (until then the player shows its black backdrop)
        PlayerAction ConsumeUiAction();
        double ConsumeSeekDelta();
    }
}
