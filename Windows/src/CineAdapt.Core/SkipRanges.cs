using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CineAdapt.Core {
    // One marked scene: playback never presents [Start, End). End is exclusive, so landing exactly on End is safe.
    internal struct SkipRange {
        internal double Start, End;
        internal SkipRange(double start, double end) {
            Start = start;
            End = end;
        }
        internal double Length {
            get { return End - Start; }
        }
        public override string ToString() {
            return SkipRanges.Time(Start) + " - " + SkipRanges.Time(End);
        }
    }

    internal sealed class SkipParse {
        internal readonly List<SkipRange> Ranges = new List<SkipRange>();
        internal readonly List<string> Errors = new List<string>();
        // Number of entered ranges absorbed by merging overlapping or touching ones.
        internal int Merged;
        internal bool Valid {
            get { return Errors.Count == 0; }
        }
    }

    // Pure rules for marked scenes: parsing, merging and where a seek may land. No playback, no UI.
    internal static class SkipRanges {
        internal const int MaxRanges = 500;
        // A backward seek that would land inside a range stops this far before it, so playback does not bounce straight back over it.
        internal const double BeforeMargin = 2.0;
        // Ranges are compared with this tolerance (one millisecond is the finest the editor can express).
        const double Epsilon = 0.0005;

        // "h:mm:ss", "hh:mm:ss", "mm:ss" or "m:ss", each with an optional ".fff" fraction.
        internal static bool TryParseTime(string text, out double seconds, out string problem) {
            seconds = 0;
            problem = null;
            text = (text ?? "").Trim();
            if (text.Length == 0) { problem = "a time is missing"; return false; }
            string[] parts = text.Split(':');
            if (parts.Length < 2 || parts.Length > 3) { problem = "'" + text + "' is not a time like 00:12:30"; return false; }
            double total = 0;
            for (int i = 0; i < parts.Length; i++) {
                string part = parts[i];
                bool last = i == parts.Length - 1;
                if (part.Length == 0 || part.Length > (i == 0 ? 3 : last ? 6 : 2) || part.Any(c => !(Char.IsDigit(c) || (last && c == '.')))) { problem = "'" + text + "' is not a time like 00:12:30"; return false; }
                double value;
                if (!Double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) { problem = "'" + text + "' is not a time like 00:12:30"; return false; }
                if (i > 0 && value >= 60) { problem = "'" + text + "': minutes and seconds must be below 60"; return false; }
                if (last && part.Contains('.') && part.Length - part.IndexOf('.') - 1 > 3) { problem = "'" + text + "': use at most three decimal places"; return false; }
                total = total * 60 + value;
            }
            if (total > 100 * 3600) { problem = "'" + text + "' is longer than any movie"; return false; }
            seconds = Math.Round(total, 3);
            return true;
        }

        // One "start - end" range per line. Blank lines and lines starting with # are ignored.
        internal static SkipParse Parse(string text) {
            var result = new SkipParse();
            var entered = new List<SkipRange>();
            string[] lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
            for (int index = 0; index < lines.Length; index++) {
                string line = lines[index].Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                    continue;
                string label = "Line " + (index + 1) + ": ";
                if (line.Length > 80) { result.Errors.Add(label + "too long"); continue; }
                string normalized = line.Replace('–', '-').Replace('—', '-');
                int dash = normalized.IndexOf('-');
                if (dash < 0 || normalized.IndexOf('-', dash + 1) >= 0) { result.Errors.Add(label + "expected one start - end range, like 00:12:30 - 00:13:48"); continue; }
                double start, end; string problem;
                if (!TryParseTime(normalized.Substring(0, dash), out start, out problem)) { result.Errors.Add(label + "start " + problem); continue; }
                if (!TryParseTime(normalized.Substring(dash + 1), out end, out problem)) { result.Errors.Add(label + "end " + problem); continue; }
                if (end <= start) { result.Errors.Add(label + "the end (" + Time(end) + ") must be after the start (" + Time(start) + ")"); continue; }
                entered.Add(new SkipRange(start, end));
            }
            if (entered.Count > MaxRanges)
                result.Errors.Add("At most " + MaxRanges + " ranges per movie.");
            var merged = Merge(entered);
            result.Merged = entered.Count - merged.Count;
            result.Ranges.AddRange(merged);
            return result;
        }

        // Sorted, with overlapping or touching ranges joined.
        internal static List<SkipRange> Merge(IEnumerable<SkipRange> ranges) {
            var sorted = (ranges ?? new SkipRange[0]).Where(r => r.End > r.Start && !Double.IsNaN(r.Start) && !Double.IsNaN(r.End)).OrderBy(r => r.Start).ToList();
            var result = new List<SkipRange>();
            foreach (var range in sorted) {
                if (result.Count > 0 && range.Start <= result[result.Count - 1].End + Epsilon) {
                    var last = result[result.Count - 1];
                    result[result.Count - 1] = new SkipRange(last.Start, Math.Max(last.End, range.End));
                } else result.Add(new SkipRange(Math.Max(0, range.Start), range.End));
            }
            return result;
        }

        // Ranges that start at or after the end of the movie are dropped; ends past it are clipped. Unknown duration (<= 0) keeps all.
        internal static List<SkipRange> Clip(IEnumerable<SkipRange> ranges, double duration) {
            var merged = Merge(ranges);
            if (!(duration > 0)) return merged;
            return merged.Where(r => r.Start < duration - Epsilon).Select(r => new SkipRange(r.Start, Math.Min(r.End, duration))).ToList();
        }

        internal static string Time(double seconds) {
            seconds = Math.Max(0, Math.Round(seconds, 3));
            long whole = (long)Math.Floor(seconds);
            int millis = (int)Math.Round((seconds - whole) * 1000);
            if (millis == 1000) { whole++; millis = 0; }
            string text = (whole / 3600).ToString("00", CultureInfo.InvariantCulture) + ":" + (whole / 60 % 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (whole % 60).ToString("00", CultureInfo.InvariantCulture);
            return millis == 0 ? text : text + "." + millis.ToString("000", CultureInfo.InvariantCulture);
        }

        internal static string Format(IEnumerable<SkipRange> ranges) {
            return String.Join(Environment.NewLine, Merge(ranges).Select(r => r.ToString()));
        }

        internal static string Summary(IReadOnlyList<SkipRange> ranges) {
            if (ranges == null || ranges.Count == 0) return "No marked scenes";
            double total = ranges.Sum(r => r.Length);
            var span = TimeSpan.FromSeconds(Math.Round(total));
            string length = span.TotalHours >= 1 ? (int)span.TotalHours + " h " + span.Minutes + " min" : span.TotalMinutes >= 1 ? (int)span.TotalMinutes + " min " + span.Seconds + " s" : span.Seconds + " s";
            return ranges.Count + (ranges.Count == 1 ? " marked scene · " : " marked scenes · ") + length;
        }

        // Index of the range containing t (Start <= t < End), or -1.
        internal static int Containing(IReadOnlyList<SkipRange> ranges, double t) {
            for (int i = 0; i < ranges.Count; i++)
                if (t >= ranges[i].Start - Epsilon && t < ranges[i].End - Epsilon)
                    return i;
            return -1;
        }

        // Index of the first range starting after t, or -1.
        internal static int NextAfter(IReadOnlyList<SkipRange> ranges, double t) {
            for (int i = 0; i < ranges.Count; i++)
                if (ranges[i].Start > t + Epsilon)
                    return i;
            return -1;
        }

        // Where a seek from `current` to `target` lands. A destination in safe content is kept. Inside a range, a forward seek
        // lands at its end and a backward seek just before its start; a range at the very beginning can only be left forwards.
        internal static double Land(IReadOnlyList<SkipRange> ranges, double current, double target) {
            if (ranges == null || ranges.Count == 0) return target;
            int inside = Containing(ranges, target);
            if (inside < 0) return target;
            var range = ranges[inside];
            bool backward = target < current - Epsilon;
            if (!backward || range.Start <= Epsilon)
                return range.End;
            double previousEnd = inside > 0 ? ranges[inside - 1].End : 0;
            return Math.Max(previousEnd, Math.Max(0, range.Start - BeforeMargin));
        }
    }

    // Marked scenes saved on this PC, per movie file, plus the "Skip marked scenes" setting that applies to every movie.
    //
    // Retention: ranges stay until the user clears them in the editor (or deletes the file below). Only times are stored. A movie is
    // identified by a SHA-256 of its file name and size, so no name or path is written and a moved file keeps its ranges.
    // File: %LOCALAPPDATA%\CineAdapt\marked-scenes.json. Reads are bounded (1 MiB, 5,000 movies, 500 ranges each); a damaged
    // file is treated as empty and replaced on the next save.
    internal sealed class SkipStore {
        internal const int MaxMovies = 5000;
        static SkipStore shared;
        readonly string path; readonly object gate = new object();
        bool enabled = true; Dictionary<string, List<SkipRange>> movies = new Dictionary<string, List<SkipRange>>(); bool loaded;
        // Raised after any change (setting or ranges); handlers may run on any thread.
        internal event EventHandler Changed;

        internal SkipStore(string path) {
            this.path = path;
        }
        internal static SkipStore Shared {
            get {
                if (shared == null)
                    shared = new SkipStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CineAdapt", "marked-scenes.json"));
                return shared;
            }
            // Development checks substitute a temporary store so they never read or change the user's saved ranges.
            set {
                shared = value;
            }
        }
        internal string FilePath {
            get { return path; }
        }

        internal static string Key(string moviePath, long bytes) {
            string name = Path.GetFileName(moviePath ?? "").ToLowerInvariant();
            using (var sha = SHA256.Create())
                return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(name + "\n" + bytes.ToString(CultureInfo.InvariantCulture)))).ToLowerInvariant();
        }

        internal bool Enabled {
            get { lock (gate) { Load(); return enabled; } }
            set {
                lock (gate) {
                    Load();
                    if (enabled == value) return;
                    enabled = value;
                    Save();
                }
                Raise();
            }
        }

        internal IReadOnlyList<SkipRange> Ranges(string moviePath, long bytes) {
            lock (gate) {
                Load();
                List<SkipRange> list;
                return movies.TryGetValue(Key(moviePath, bytes), out list) ? list.ToArray() : new SkipRange[0];
            }
        }

        // What playback should enforce right now: the saved ranges when skipping is on, otherwise none.
        internal IReadOnlyList<SkipRange> Active(string moviePath, long bytes) {
            return Enabled ? Ranges(moviePath, bytes) : new SkipRange[0];
        }

        // Saving an empty list removes the movie's entry.
        internal void SetRanges(string moviePath, long bytes, IEnumerable<SkipRange> ranges) {
            var merged = SkipRanges.Merge(ranges).Take(SkipRanges.MaxRanges).ToList();
            lock (gate) {
                Load();
                string key = Key(moviePath, bytes);
                if (merged.Count == 0)
                    movies.Remove(key);
                else {
                    if (!movies.ContainsKey(key) && movies.Count >= MaxMovies)
                        throw new InvalidOperationException("Marked scenes are saved for " + MaxMovies + " movies already. Clear some before adding more.");
                    movies[key] = merged;
                }
                Save();
            }
            Raise();
        }

        internal int MovieCount {
            get { lock (gate) { Load(); return movies.Count; } }
        }

        void Raise() {
            var handler = Changed;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        void Load() {
            if (loaded) return;
            loaded = true;
            try {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > 1024 * 1024) return;
                using (var document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 8 })) {
                    var root = document.RootElement;
                    JsonElement value;
                    if (root.TryGetProperty("enabled", out value) && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False))
                        enabled = value.GetBoolean();
                    if (!root.TryGetProperty("movies", out value) || value.ValueKind != JsonValueKind.Object) return;
                    foreach (var movie in value.EnumerateObject()) {
                        if (movies.Count >= MaxMovies) break;
                        if (movie.Name.Length != 64 || movie.Name.Any(c => !Uri.IsHexDigit(c)) || movie.Value.ValueKind != JsonValueKind.Array) continue;
                        var list = new List<SkipRange>();
                        foreach (var item in movie.Value.EnumerateArray()) {
                            if (list.Count >= SkipRanges.MaxRanges) break;
                            if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 2) continue;
                            double start, end;
                            if (!item[0].TryGetDouble(out start) || !item[1].TryGetDouble(out end) || !(start >= 0) || !(end > start) || end > 100 * 3600) continue;
                            list.Add(new SkipRange(start, end));
                        }
                        var merged = SkipRanges.Merge(list);
                        if (merged.Count > 0) movies[movie.Name] = merged;
                    }
                }
            } catch (Exception) { movies.Clear(); enabled = true; }
        }

        void Save() {
            string folder = Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            string temporary = path + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true })) {
                json.WriteStartObject();
                json.WriteNumber("version", 1);
                json.WriteBoolean("enabled", enabled);
                json.WriteStartObject("movies");
                foreach (var movie in movies.OrderBy(m => m.Key, StringComparer.Ordinal)) {
                    json.WriteStartArray(movie.Key);
                    foreach (var range in movie.Value) {
                        json.WriteStartArray();
                        json.WriteNumberValue(Math.Round(range.Start, 3));
                        json.WriteNumberValue(Math.Round(range.End, 3));
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                }
                json.WriteEndObject();
                json.WriteEndObject();
            }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
    }
}
