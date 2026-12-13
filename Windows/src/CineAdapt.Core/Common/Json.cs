using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CineAdapt.Core {
    // Bounded JSON helpers for untrusted helper output. Reading yields the same loosely typed shapes
    // the UI and diagnostics already consume: Dictionary<string,object>, object[], string, bool, null,
    // int/long for integer literals and double for everything else.
    internal static class Json {
        const int MaxCharacters = 2097152, MaxDepth = 48;
        static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions { MaxDepth = MaxDepth, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        static readonly JsonDocumentOptions ReadOptions = new JsonDocumentOptions { MaxDepth = MaxDepth, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false };

        internal static string Write(object value) {
            string text = JsonSerializer.Serialize(value, value == null ? typeof(object) : value.GetType(), WriteOptions);
            if (text.Length > MaxCharacters)
                throw new InvalidOperationException("JSON exceeds the diagnostic budget.");
            return text;
        }

        internal static object Read(string value) {
            if (value == null || value.Length > MaxCharacters)
                throw new ArgumentException("JSON exceeds the diagnostic budget.");
            if (value.Trim().Length == 0)
                return null;
            using (JsonDocument document = JsonDocument.Parse(value, ReadOptions))
                return Convert(document.RootElement);
        }

        static object Convert(JsonElement element) {
            switch (element.ValueKind) {
                case JsonValueKind.Object: {
                        var map = new Dictionary<string, object>();
                        foreach (JsonProperty property in element.EnumerateObject())
                            map[property.Name] = Convert(property.Value);
                        return map;
                    }
                case JsonValueKind.Array: {
                        var items = new List<object>();
                        foreach (JsonElement item in element.EnumerateArray())
                            items.Add(Convert(item));
                        return items.ToArray();
                    }
                case JsonValueKind.String:
                    return element.GetString();
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                case JsonValueKind.Number: {
                        string raw = element.GetRawText();
                        bool integral = raw.IndexOf('.') < 0 && raw.IndexOf('e') < 0 && raw.IndexOf('E') < 0;
                        int small;
                        long large;
                        if (integral && element.TryGetInt32(out small))
                            return small;
                        if (integral && element.TryGetInt64(out large))
                            return large;
                        return element.GetDouble();
                    }
                default:
                    return null;
            }
        }

        internal static object Get(object value, string key) {
            var map = value as Dictionary<string, object>;
            object item;
            return map != null && map.TryGetValue(key, out item) ? item : null;
        }
        internal static string Text(object value) {
            return value == null ? "Unavailable" : System.Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        internal static double Number(object value, double fallback) {
            double result;
            return value != null && Double.TryParse(Text(value), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result) && !Double.IsNaN(result) && !Double.IsInfinity(result) ? result : fallback;
        }
        internal static object[] Array(object value) {
            return value as object[] ?? new object[0];
        }
    }
}
