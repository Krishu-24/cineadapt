using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace CineAdapt.Windows {
    // Format badges: a small outlined mark per format, so formats are recognised by shape before they are read.
    //
    // Official artwork, when present, is used first. Where it is missing, the marks drawn here are CineAdapt's own vector
    // approximations built from simple geometry and type; they are not the official Dolby or DTS artwork, which is licensed. If licensed artwork is placed at <runtime>\badges\<key>.png
    // (for example badges\dolby-atmos.png, key names in FormatBadges) that image is used instead.
    // Every badge carries its full name as a tooltip and automation name, so a logo is never the only description.
    internal static class Badges {
        static readonly Brush Line = Frozen("#8CFFFFFF"), Ink = Frozen("#F2F2F4");
        static Brush Frozen(string color) {
            var brush = (Brush)new BrushConverter().ConvertFromString(color);
            brush.Freeze();
            return brush;
        }

        // One height for every badge everywhere (bar, panel, menus, library), so marks read as one family.
        // Callers may still pass a size; it is ignored on purpose.
        internal const double Height = 24;
        internal static FrameworkElement Create(string key, double requested) {
            double height = Height;
            FrameworkElement badge = Official(key, height) ?? Drawn(key, height);
            string name = CineAdapt.Core.FormatBadges.Name(key);
            badge.ToolTip = name;
            AutomationProperties.SetName(badge, name);
            return badge;
        }

        static FrameworkElement Official(string key, double height) {
            try {
                if (key == null || key.IndexOf(':') >= 0 || key.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return null;
                string file = System.IO.Path.Combine(CineAdapt.Windows.Runtime.Root, "badges", key + ".png");
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > 1024 * 1024) return null;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelHeight = (int)Math.Ceiling(height * 4);
                image.UriSource = new Uri(file);
                image.EndInit();
                image.Freeze();
                // Official marks are one solid colour on transparency (usually black). Drawn as a white silhouette through the
                // image's own alpha, so they read on the dark interface without altering the supplied file.
                // Every official mark is fitted into the same 100 x 28 box (not forced to one height), so a wide Dolby lock-up and a
                // squarer DTS or Vision mark carry the same visual weight.
                double scale = Math.Min(100.0 / image.PixelWidth, 28.0 / image.PixelHeight), shownWidth = image.PixelWidth * scale, shown = image.PixelHeight * scale;
                var mark = new Rectangle { Fill = Ink, OpacityMask = new ImageBrush(image) { Stretch = Stretch.Uniform }, Height = shown, Width = shownWidth, SnapsToDevicePixels = true, Focusable = false };
                RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);
                return mark;
            } catch { return null; }
        }

        static FrameworkElement Drawn(string key, double height) {
            string lead = null, tail = null; bool dolby = false, dts = false;
            switch (key) {
                case "dolby-digital": dolby = true; tail = "DIGITAL"; break;
                case "dolby-digital-plus": dolby = true; tail = "DIGITAL PLUS"; break;
                case "dolby-truehd": dolby = true; tail = "TRUEHD"; break;
                case "dolby-atmos": dolby = true; tail = "ATMOS"; break;
                case "dolby-vision": dolby = true; tail = "VISION"; break;
                case "dts": dts = true; lead = "DTS"; break;
                case "dts-hd-ma": dts = true; lead = "DTS"; tail = "-HD MA"; break;
                case "dts-hd-hra": dts = true; lead = "DTS"; tail = "-HD HRA"; break;
                case "dts-x": dts = true; lead = "DTS"; tail = ":X"; break;
                case "hdr10": lead = "HDR10"; break;
                case "hlg": lead = "HLG"; break;
                default: lead = key != null && key.StartsWith("text:", StringComparison.Ordinal) ? key.Substring(5) : key; break;
            }
            double size = Math.Round(height * 0.44, 1);
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (dolby) {
                // Two back-to-back D shapes: the Dolby double-D idea drawn from two half discs.
                var symbol = new System.Windows.Shapes.Path { Data = Geometry.Parse("M13,0 H8 A8,8 0 0 0 8,16 H13 Z M15,0 H20 A8,8 0 0 1 20,16 H15 Z"), Fill = Ink, Height = height * 0.5, Stretch = Stretch.Uniform };
                row.Children.Add(symbol);
            }
            if (lead != null)
                row.Children.Add(new TextBlock { Text = lead, FontSize = size, FontWeight = dts ? FontWeights.Black : FontWeights.Bold, FontStyle = dts ? FontStyles.Italic : FontStyles.Normal, Foreground = Ink, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center });
            if (tail != null)
                row.Children.Add(new TextBlock { Text = tail, FontSize = size, FontWeight = dts ? FontWeights.Normal : FontWeights.SemiBold, Foreground = Ink, Margin = new Thickness(dolby ? height * 0.24 : 1, 0, 0, 0), TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center });
            return new Border { Height = height, MinWidth = height * 1.4, CornerRadius = new CornerRadius(height * 0.2), BorderBrush = Line, BorderThickness = new Thickness(1), Padding = new Thickness(height * 0.3, 0, height * 0.3, 0), Child = row, SnapsToDevicePixels = true, Focusable = false };
        }
    }

    // A row of badges built from a "|" separated key list. Usable from a data template (Keys can be bound).
    internal sealed class BadgeStrip : StackPanel {
        public static readonly DependencyProperty KeysProperty = DependencyProperty.Register("Keys", typeof(string), typeof(BadgeStrip), new PropertyMetadata("", delegate (DependencyObject d, DependencyPropertyChangedEventArgs e) { ((BadgeStrip)d).Rebuild(); }));
        public static readonly DependencyProperty BadgeHeightProperty = DependencyProperty.Register("BadgeHeight", typeof(double), typeof(BadgeStrip), new PropertyMetadata(24.0, delegate (DependencyObject d, DependencyPropertyChangedEventArgs e) { ((BadgeStrip)d).Rebuild(); }));
        public string Keys { get { return (string)GetValue(KeysProperty); } set { SetValue(KeysProperty, value); } }
        public double BadgeHeight { get { return (double)GetValue(BadgeHeightProperty); } set { SetValue(BadgeHeightProperty, value); } }
        public BadgeStrip() { Orientation = Orientation.Horizontal; }
        void Rebuild() {
            Children.Clear();
            if (String.IsNullOrEmpty(Keys)) return;
            foreach (string key in Keys.Split('|').Where(k => k.Length > 0).Take(8)) {
                var badge = Badges.Create(key, BadgeHeight);
                badge.Margin = new Thickness(Children.Count == 0 ? 0 : 6, 0, 0, 0);
                Children.Add(badge);
            }
        }
        internal static BadgeStrip Of(string[] keys, double height) {
            return new BadgeStrip { BadgeHeight = height, Keys = String.Join("|", keys) };
        }
    }
}
