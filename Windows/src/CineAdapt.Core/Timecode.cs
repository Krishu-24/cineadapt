using System;

namespace CineAdapt.Core {
    internal static class Timecode {
        internal static string Clock(double seconds) {
            if (seconds < 0 || Double.IsNaN(seconds) || Double.IsInfinity(seconds))
                return "--:--";
            var t = TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.MaxValue.TotalSeconds / 2));
            return t.TotalHours >= 1 ? ((int)t.TotalHours) + t.ToString(@"\:mm\:ss") : t.ToString(@"mm\:ss");
        }
    }
}
