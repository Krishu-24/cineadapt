using CineAdapt.Core;

namespace CineAdapt.Windows {
    // The one place that chooses the playback implementation. A libmpv-in-process or native renderer
    // would be added here behind the same contract, with its own isolation review.
    internal static class Backends {
        internal static IPlaybackBackend Create() {
            return new MpvBackend();
        }
    }
}
