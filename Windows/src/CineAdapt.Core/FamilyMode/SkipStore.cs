using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CineAdapt.Core {
    // Family mode: the scenes to skip saved on this PC, per movie file, plus the on/off setting that applies to every movie.
    // The file keeps its first name (marked-scenes.json) so scenes saved before the feature was renamed carry over.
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
                        throw new InvalidOperationException("Family mode scenes are saved for " + MaxMovies + " movies already. Clear some before adding more.");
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
