using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

namespace CineAdapt.Windows {
    internal static class Cinema {
        internal static readonly Brush Ink = Color("#F0F0F2"), Muted = Color("#A2A2A9"), Gold = Color("#F7E0C2"), Edge = Color("#1AFFFFFF"), Issue = Color("#FF7075");
        internal static Brush Color(string text) {
            return (Brush)new BrushConverter().ConvertFromString(text);
        }
        internal static object Resource(string name) {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CineAdapt." + name)) {
                if (stream == null)
                    throw new IOException("Missing interface resource: " + name);
                return XamlReader.Load(stream);
            }
        }
        internal static TextBlock Text(string value, double size, Brush color) {
            return new TextBlock { Text = value, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap };
        }
        // The type scale. Hierarchy comes from size, weight and tone together, never from colour alone:
        // display 30 / title 22 / headline 15 / body 13 / caption 12 / overline 11 (upper case, semibold, muted).
        internal static TextBlock Role(string value, string role) {
            switch (role) {
                case "display": { var t = Text(value, 30, Ink); t.FontWeight = FontWeights.SemiBold; return t; }
                case "title": { var t = Text(value, 22, Ink); t.FontWeight = FontWeights.SemiBold; return t; }
                case "headline": { var t = Text(value, 15, Ink); t.FontWeight = FontWeights.SemiBold; return t; }
                case "caption": return Text(value, 12, Muted);
                case "overline": { var t = Text(value == null ? null : value.ToUpperInvariant(), 11, Muted); t.FontWeight = FontWeights.SemiBold; return t; }
                default: return Text(value, 13, Ink);
            }
        }
        // Icons come from the Windows icon font (Segoe Fluent Icons), the same glyphs Windows itself uses, so they stay crisp at
        // any scale and follow the system look. If the font is missing the hand-drawn outline set below is used instead.
        static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons");
        static readonly bool HasIconFont = Fonts.SystemFontFamilies.Any(f => f.Source == "Segoe Fluent Icons");
        static string Glyph(string name) {
            switch (name) {
                case "play": return "";
                case "pause": return "";
                case "folder": return "";
                case "search": return "";
                case "pin": return "";
                case "pin-filled": return "";
                case "speaker": return "";
                case "display": return "";
                case "options": return "";
                case "settings": return "";
                case "full": return "";
                case "exit-full": return "";
                case "add": return "\uE710";
                case "remove": return "\uE711";
                case "back": case "forward": case "retry": return "";
                default: return ""; // film
            }
        }
        internal static FrameworkElement Icon(string name, double size, Brush color) {
            if (!HasIconFont) return PathIcon(name, size, color);
            var glyph = new TextBlock { Text = Glyph(name), FontFamily = IconFont, FontSize = size, Foreground = color, Width = size * 1.15, Height = size * 1.15, TextAlignment = TextAlignment.Center, LineHeight = size * 1.15, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextWrapping = TextWrapping.NoWrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true, Focusable = false };
            if (name == "forward") { glyph.RenderTransformOrigin = new Point(.5, .5); glyph.RenderTransform = new ScaleTransform(-1, 1); }
            return glyph;
        }
        static System.Windows.Shapes.Path PathIcon(string name, double size, Brush color) {
            string path;
            switch (name) {
                case "folder":
                    path = "M2,6 L9,6 11,9 22,9 22,21 2,21 Z M2,12 L22,12";
                    break;
                case "search":
                    path = "M17,10 A7,7 0 1 1 3,10 A7,7 0 1 1 17,10 M15,15 L22,22";
                    break;
                case "pin":
                    path = "M8,3 L18,3 M10,3 L10,9 6,14 20,14 16,9 16,3 M13,14 L13,23";
                    break;
                case "play":
                    path = "M7,3 L21,12 7,21 Z";
                    break;
                case "pause":
                    path = "M7,3 L7,21 M17,3 L17,21";
                    break;
                case "speaker":
                    path = "M2,9 L7,9 12,4 12,22 7,17 2,17 Z M16,8 Q21,13 16,18 M19,4 Q27,13 19,22";
                    break;
                case "display":
                    path = "M2,3 L24,3 24,18 2,18 Z M13,18 L13,23 M7,23 L19,23";
                    break;
                case "options":
                    path = "M13,1 A12,12 0 1 1 12.99,1 M6,13 L7,13 M12,13 L13,13 M18,13 L19,13";
                    break;
                case "settings":
                    path = "M2,5 L24,5 M2,13 L24,13 M2,21 L24,21 M8,2 L8,8 M18,10 L18,16 M10,18 L10,24";
                    break;
                case "full":
                    path = "M2,10 L2,2 10,2 M16,2 L24,2 24,10 M24,16 L24,24 16,24 M10,24 L2,24 2,16";
                    break;
                case "back":
                    path = "M7,3 L2,8 8,8 M3,8 A10,10 0 1 1 4,19";
                    break;
                case "forward":
                    path = "M19,3 L24,8 18,8 M23,8 A10,10 0 1 0 22,19";
                    break;
                case "add":
                    path = "M13,4 L13,22 M4,13 L22,13";
                    break;
                case "remove":
                    path = "M6,6 L20,20 M20,6 L6,20";
                    break;
                case "retry":
                    path = "M7,3 L2,8 8,8 M3,8 A10,10 0 1 1 4,19";
                    break;
                default:
                    path = "M3,3 L23,3 23,23 3,23 Z M8,3 L8,23 M18,3 L18,23 M3,8 L8,8 M3,13 L8,13 M3,18 L8,18 M18,8 L23,8 M18,13 L23,13 M18,18 L23,18";
                    break;
            }
            return new System.Windows.Shapes.Path { Data = Geometry.Parse(path), Stroke = color, StrokeThickness = name == "pause" ? 3 : 1.5, Fill = name == "play" ? color : Brushes.Transparent, Width = size, Height = size, Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
        }
        internal static StackPanel Label(string icon, string label, Brush brush) {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Icon(icon, 15, brush));
            var text = Text(label, 13, brush);
            text.Margin = new Thickness(8, 0, 0, 0);
            text.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(text);
            return row;
        }
        internal static Button Button(string label, string style, RoutedEventHandler action) {
            var button = new Button { Content = label, Style = (Style)Application.Current.FindResource(style) };
            button.Click += action;
            return button;
        }
        // Mac rows use middle truncation so the end of a release name (resolution, audio) stays visible. WPF only trims the
        // end, so the middle is cut by character count; the full name stays in the tooltip.
        internal static string Middle(string text, int max) {
            if (text == null || text.Length <= max) return text;
            int head = (max - 1) / 2 + 1, tail = max - 1 - head;
            return text.Substring(0, head).TrimEnd() + "…" + text.Substring(text.Length - tail).TrimStart();
        }
        internal static void DarkTitle(Window window) {
            window.SourceInitialized += delegate {
                int on = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref on, 4);
            };
        }
        internal static void DarkTitle(IntPtr window) {
            int on = 1;
            DwmSetWindowAttribute(window, 20, ref on, 4);
        }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }
}
