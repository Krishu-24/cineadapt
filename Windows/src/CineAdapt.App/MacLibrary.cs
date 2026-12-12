using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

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
        internal static Border Symbol(string icon) {
            return new Border { Width = 51, Height = 51, CornerRadius = new CornerRadius(14), Background = Color("#1AF7E0C2"), BorderBrush = Color("#33F7E0C2"), BorderThickness = new Thickness(1), Child = Icon(icon, 23, Gold), HorizontalAlignment = HorizontalAlignment.Center };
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
    internal sealed class LibraryEntry {
        internal Movie Movie; public string Name {
            get {
                return Movie.Name;
            }
        }
        public string Display {
            get {
                return Cinema.Middle(Movie.Name, 34);
            }
        }
        public object Icon {
            get {
                return Cinema.Icon("film", 15, Cinema.Muted);
            }
        }
        public override string ToString() {
            return Name;
        }
    }
    internal sealed class MacLibraryWindow : Window {
        Grid root; ListBox list; TextBox search; StackPanel details; TextBlock count, notice; List<LibraryEntry> entries = new List<LibraryEntry>();
        Movie displayed; bool refiltering; string folder; bool demo, closed, refreshing; int version;
        IPlaybackBackend inspector; SourcePresentation source; PlayerWindow player;
        AudioSnapshot audio = new AudioSnapshot(); DisplaySnapshot display = new DisplaySnapshot(); DeviceNotifications notifications; volatile bool devicesDirty = true; DateTime lastDevices = DateTime.MinValue;
        readonly DispatcherTimer deviceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        TextBlock pictureSource, pictureInfo, pictureProcessing, pictureProcessingInfo, pictureDevice, pictureDeviceInfo, soundSource, soundInfo, soundProcessing, soundProcessingInfo, soundDevice, soundDeviceInfo, pathCaption, inspectionNotice;
        CheckBox skipToggle; TextBlock skipStatus; Movie skipMovie;
        Button play; Expander formatLookup, sourceDisclosure; string formatSignature; StackPanel heroBadges; readonly Dictionary<TextBlock, StackPanel> nodeBadges = new Dictionary<TextBlock, StackPanel>();
        internal MacLibraryWindow() {
            Title = "CineAdapt";
            Width = 1080;
            Height = 730;
            MinWidth = 760;
            MinHeight = 500;
            Background = Cinema.Color("#0C0D0F");
            Foreground = Cinema.Ink;
            FontFamily = new FontFamily("Segoe UI");
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Cinema.DarkTitle(this);
            root = (Grid)Cinema.Resource("Library.xaml");
            Content = root;
            list = Find<ListBox>("Movies");
            search = Find<TextBox>("Search");
            details = Find<StackPanel>("Details");
            count = Find<TextBlock>("Count");
            notice = Find<TextBlock>("CollectionNotice");
            Find<ContentControl>("BrandIcon").Content = Cinema.Icon("film", 18, Cinema.Gold);
            Find<ContentControl>("EmptyIcon").Content = Cinema.Icon("film", 25, Cinema.Gold);
            Find<ContentControl>("OptionsIcon").Content = Cinema.Icon("options", 18, Cinema.Muted);
            Find<ContentControl>("DropIcon").Content = Cinema.Icon("folder", 17, Cinema.Muted);
            Find<ContentControl>("SearchIcon").Content = Cinema.Icon("search", 14, Cinema.Muted);
            Find<Button>("ChooseEmpty").Content = Cinema.Label("folder", "Choose Folder…", Cinema.Color("#1A1408"));
            Find<Button>("ChooseEmpty").Click += Choose;
            Find<Button>("ChooseHeader").Click += Choose;
            Find<Button>("Samples").Click += delegate {
                LoadSamples();
            };
            var menu = new ContextMenu { Background = Cinema.Color("#242426"), Foreground = Cinema.Ink, BorderBrush = Cinema.Edge };
            var preview = new MenuItem { Header = "Playback Preview…" };
            preview.Click += delegate {
                PreviewMenu();
            };
            menu.Items.Add(preview);
            var open = new MenuItem { Header = "Open Movie…", InputGestureText = "Ctrl+Shift+O" };
            open.Click += delegate {
                OpenMovie();
            };
            menu.Items.Add(open);
            menu.Items.Add(new Separator());
            var forget = new MenuItem { Header = "Forget Collection" };
            forget.Click += delegate {
                Clear();
            };
            menu.Items.Add(forget);
            Find<Button>("Options").Click += delegate {
                menu.PlacementTarget = Find<Button>("Options");
                menu.IsOpen = true;
            };
            foreach (string name in new[] { "EmptyDrop", "SidebarDrop" }) {
                Border drop = Find<Border>(name);
                drop.DragOver += delegate (object sender, DragEventArgs e) {
                    var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                    e.Effects = paths != null && paths.Length == 1 && Directory.Exists(paths[0]) ? DragDropEffects.Copy : DragDropEffects.None;
                    drop.Background = Cinema.Color("#26F7E0C2");
                    e.Handled = true;
                };
                drop.DragLeave += delegate {
                    drop.Background = Cinema.Color("#0FFFFFFF");
                };
                drop.Drop += async delegate (object sender, DragEventArgs e) { drop.Background = Cinema.Color("#0FFFFFFF"); var paths = e.Data.GetData(DataFormats.FileDrop) as string[]; if (paths == null || paths.Length != 1 || !Directory.Exists(paths[0])) { SetNotice("Drop the folder containing the MKVs."); return; } await LoadFolder(paths[0], true); };
            }
            search.TextChanged += delegate {
                Find<TextBlock>("SearchHint").Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Refilter();
            };
            list.SelectionChanged += async delegate {
                if (!closed && !refiltering) await InspectSelection();
            };
            list.MouseDoubleClick += delegate (object sender, MouseButtonEventArgs e) {
                if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListBoxItem row &&
                    row.DataContext is LibraryEntry entry) Start(entry.Movie, false);
            };
            deviceTimer.Tick += async delegate { if (refreshing || closed) return; if (IsPlaying(displayed) || showingLive) RefreshPath(); bool expired = DateTime.UtcNow - lastDevices > TimeSpan.FromSeconds(notifications != null && notifications.Available ? 30 : 5); if (!devicesDirty && !expired) return; refreshing = true; devicesDirty = false; lastDevices = DateTime.UtcNow; try { string device = Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).DeviceName; audio = await Task.Run(() => AudioProfiler.Read()); display = await Task.Run(() => DisplayProfiler.Read(device)); RefreshPath(); } finally { refreshing = false; } };
            // The setting and the ranges can also change from the player's panel.
            EventHandler skipChanged = delegate { Dispatcher.BeginInvoke(new Action(RefreshSkip)); };
            SkipStore.Shared.Changed += skipChanged;
            Closed += delegate { SkipStore.Shared.Changed -= skipChanged; };
            Loaded += async delegate {
                deviceTimer.Start();
                notifications = await DeviceNotifications.OpenAsync(() => devicesDirty = true, () => closed);
            };
            Closed += delegate {
                closed = true;
                version++;
                deviceTimer.Stop();
                if (notifications != null)
                    notifications.Dispose();
                if (inspector != null)
                    inspector.Dispose();
                if (player != null && !player.IsDisposed)
                    player.Close();
            };
            PreviewKeyDown += delegate (object sender, KeyEventArgs e) {
                if (e.Key == Key.O && (Keyboard.Modifiers & ModifierKeys.Control) != 0) {
                    if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                        OpenMovie();
                    else
                        Choose(this, null);
                    e.Handled = true;
                }
            };
        }
        T Find<T>(string name) where T : class {
            return root.FindName(name) as T;
        }
        void SetNotice(string text) {
            notice.Text = text;
            Find<TextBlock>("EmptyNotice").Text = text;
        }
        void Clear() {
            version++;
            if (inspector != null)
                inspector.Dispose();
            entries.Clear();
            displayed = null;
            nodeBadges.Clear();
            folder = null;
            source = null;
            demo = false;
            search.Text = "";
            list.ItemsSource = null;
            details.Children.Clear();
            SetNotice("");
            Find<Grid>("Empty").Visibility = Visibility.Visible;
            Find<Grid>("Collection").Visibility = Visibility.Collapsed;
            Find<Button>("ChooseHeader").Visibility = Visibility.Collapsed;
        }
        void ShowCollection(string name) {
            Find<TextBlock>("FolderName").Text = name;
            Find<Grid>("Empty").Visibility = Visibility.Collapsed;
            Find<Grid>("Collection").Visibility = Visibility.Visible;
            Find<Button>("ChooseHeader").Visibility = Visibility.Visible;
        }
        async void Choose(object sender, RoutedEventArgs e) {
            using (var picker = new Forms.FolderBrowserDialog { Description = "Choose Folder", ShowNewFolderButton = false })
            if (picker.ShowDialog() == Forms.DialogResult.OK)
                await LoadFolder(picker.SelectedPath, false);
        }
        internal async Task LoadFolder(string path, bool dropped) {
            Clear();
            folder = path;
            ShowCollection(new DirectoryInfo(path).Name);
            SetNotice("Reading folder…");
            int current = version;
            try {
                var movies = await Task.Run(() => Library.Scan(path));
                if (closed || current != version)
                    return;
                entries = movies.Select(m => new LibraryEntry { Movie = m }).ToList();
                Refilter();
                SetNotice(dropped ? "Opened " + new DirectoryInfo(path).Name + " from Explorer." : entries.Count == 5000 ? "Showing the first 5,000 movies." : "");
            } catch { SetNotice("Could not read this folder. Choose it again to retry."); }
        }
        void Refilter() {
            var visible = entries.Where(x => x.Name.IndexOf(search.Text, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            var previous = list.SelectedItem as LibraryEntry;
            refiltering = true;
            try {
                list.ItemsSource = visible;
                list.SelectedItem = previous != null && visible.Contains(previous) ? previous : null;
            } finally { refiltering = false; }
            count.Text = visible.Count.ToString();
            if (list.SelectedItem == null) {
                if (displayed != null) {
                    ++version;
                    inspector?.Dispose();
                    inspector = null;
                    displayed = null;
                    source = null;
                }
                details.Children.Clear();
                nodeBadges.Clear();
                details.Children.Add(Cinema.Text(visible.Count > 0 ? "Select a movie to see its details." :
                    search.Text.Length == 0 ? "No MKVs in this folder." : "No matching movies.", 14, Cinema.Muted));
            }
        }
        void OpenMovie() {
            var picker = new Microsoft.Win32.OpenFileDialog { Title = "Open Movie", Filter = "Local movies|*.mkv;*.mp4;*.mov;*.webm;*.avi;*.m4v", CheckFileExists = true };
            if (picker.ShowDialog(this) == true)
                AddMovie(picker.FileName);
        }
        void AddMovie(string path) {
            Clear();
            try {
                using (var input = SandboxedProcess.OpenMedia(path)) {
                }
                folder = System.IO.Path.GetDirectoryName(path);
                entries.Add(new LibraryEntry { Movie = new Movie { Path = path, Name = System.IO.Path.GetFileNameWithoutExtension(path), Bytes = new FileInfo(path).Length } });
                ShowCollection(new DirectoryInfo(folder).Name);
                Refilter();
                list.SelectedIndex = 0;
            } catch (Exception ex) { SetNotice(ex.Message); }
        }
        async Task InspectSelection() {
            var movie = (list.SelectedItem as LibraryEntry)?.Movie;
            if (movie == null || movie == displayed) return;
            displayed = movie;
            source = null;
            int current = ++version;
            if (inspector != null)
                inspector.Dispose();
            nodeBadges.Clear();
            showingLive = false;
            BuildDetails(movie);
            if (demo) {
                bool dv = movie.Name.Contains("Dolby");
                source = new SourcePresentation { Picture = "HEVC · 3840 × 2160 · 10-bit · " + (dv ? "Dolby Vision P7" : "PQ"), PictureCore = "HEVC · 3840 × 2160 · 10-bit", PictureBadges = dv ? new[] { "text:4K", FormatBadges.DolbyVision, FormatBadges.Hdr10 } : new[] { "text:4K", FormatBadges.Hdr10 }, SoundBadges = new[] { FormatBadges.DolbyTrueHd }, Sound = "Dolby TrueHD", SoundDetail = "8 channels · 48 kHz", Tracks = new MediaTrack[0], SourceDetails = "Sample metadata for exploring the interface. No movie is loaded." };
                RefreshPath();
                return;
            }
            // Paint the card immediately; a double-click starts playback and supplies its own metadata.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (closed || current != version || IsPlaying(movie)) return;
            var backend = Backends.Create();
            inspector = backend;
            try {
                var opening = backend.Open(movie.Path, Optimizer.Decide(PictureMode.Automatic, SoundMode.Pcm, audio), IntPtr.Zero, true, true, 0);
                if (await Task.WhenAny(opening, Task.Delay(20000)) != opening)
                    throw new TimeoutException("Container inspection exceeded its time limit.");
                await opening;
                if (closed || current != version)
                    return;
                source = SourcePresentation.From(backend);
                RefreshPath();
                BuildSourceDetails(movie);
            } catch (Exception ex) { if (!closed && current == version) inspectionNotice.Text = ex.Message; } finally { if (ReferenceEquals(inspector, backend)) inspector = null; backend.Dispose(); }
        }
        void BuildDetails(Movie movie) {
            details.Children.Clear();
            var heroContents = new StackPanel { Margin = new Thickness(28, 30, 28, 30) };
            var title = Cinema.Role(movie.Name, "display");
            title.TextAlignment = TextAlignment.Center;
            // At most three lines, like the Mac's lineLimit(3); the full name stays in the tooltip.
            title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            title.LineHeight = 38;
            title.MaxHeight = 114;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.ToolTip = movie.Name;
            title.Margin = new Thickness(0, 0, 0, 12);
            heroContents.Children.Add(title);
            if (!demo) {
                var size = Cinema.Role("MKV · " + (movie.Bytes / (1024.0 * 1024 * 1024)).ToString("0.##") + " GB", "caption");
                size.TextAlignment = TextAlignment.Center;
                size.Margin = new Thickness(0, 0, 0, 14);
                heroContents.Children.Add(size);
            }
            // Formats in this file, as badges, once the container has been read.
            heroBadges = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, MinHeight = 28, Margin = new Thickness(0, 0, 0, 22) };
            heroContents.Children.Add(heroBadges);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            play = Cinema.Button("", "PillButton", delegate {
                Start(movie, false);
            });
            play.Content = Cinema.Label("play", IsPlaying(movie) ? "Show Player" : "Play MKV", Cinema.Color("#1A1408"));
            play.Visibility = demo ? Visibility.Collapsed : Visibility.Visible;
            actions.Children.Add(play);
            heroContents.Children.Add(actions);
            if (!demo)
                heroContents.Children.Add(SkipRow(movie));
            var hero = new Border { CornerRadius = new CornerRadius(19), BorderBrush = Cinema.Edge, BorderThickness = new Thickness(1), Child = heroContents, Margin = new Thickness(0, 0, 0, 28), Background = new RadialGradientBrush(System.Windows.Media.Color.FromRgb(46, 43, 37), System.Windows.Media.Color.FromRgb(16, 17, 18)) { Center = new Point(.5, 0), GradientOrigin = new Point(.5, 0), RadiusX = .9, RadiusY = 1.5, ColorInterpolationMode = ColorInterpolationMode.SRgbLinearInterpolation } };
            details.Children.Add(hero);
            var pathHeading = Cinema.Role("Playback path", "title");
            pathHeading.HorizontalAlignment = HorizontalAlignment.Center;
            details.Children.Add(pathHeading);
            pathCaption = Cinema.Role("Estimated from file headers", "caption");
            pathCaption.HorizontalAlignment = HorizontalAlignment.Center;
            pathCaption.Margin = new Thickness(0, 4, 0, 20);
            details.Children.Add(pathCaption);
            inspectionNotice = Cinema.Role(demo ? "Sample details" : "Inspecting container…", "caption");
            inspectionNotice.HorizontalAlignment = HorizontalAlignment.Center;
            inspectionNotice.Margin = new Thickness(0, 0, 0, 12);
            details.Children.Add(inspectionNotice);
            details.Children.Add(Flow("Picture", "display", out pictureSource, out pictureInfo, out pictureProcessing, out pictureProcessingInfo, out pictureDevice, out pictureDeviceInfo));
            details.Children.Add(Flow("Sound", "speaker", out soundSource, out soundInfo, out soundProcessing, out soundProcessingInfo, out soundDevice, out soundDeviceInfo));
            formatLookup = new Expander { Header = Cinema.Label("film", "Audio format lookup", Cinema.Ink), Margin = new Thickness(0, 0, 0, 13) };
            details.Children.Add(formatLookup);
            formatSignature = null;
            formatLookup.Expanded += delegate { BuildFormatLookup(); };
            sourceDisclosure = new Expander { Header = "Source and device details" };
            sourceDisclosure.Expanded += delegate { BuildSourceDetails(movie); };
            details.Children.Add(sourceDisclosure);
        }
        // "Skip marked scenes" (applies to every movie) and this movie's ranges, reachable before pressing Play.
        FrameworkElement SkipRow(Movie movie) {
            skipMovie = movie;
            var column = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            KeyboardNavigation.SetDirectionalNavigation(row, KeyboardNavigationMode.Contained);
            skipToggle = new CheckBox { Content = "Skip marked scenes", IsChecked = SkipStore.Shared.Enabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Applies to every movie. Turning it off keeps the saved ranges." };
            skipToggle.Click += delegate { SkipStore.Shared.Enabled = skipToggle.IsChecked == true; };
            row.Children.Add(skipToggle);
            var edit = Cinema.Button("Edit marked scenes…", "PlainButton", delegate { MarkedScenesEditor.Show(this, movie, 0); RefreshSkip(); });
            edit.Margin = new Thickness(16, 0, 0, 0);
            edit.Background = Cinema.Color("#14FFFFFF");
            row.Children.Add(edit);
            column.Children.Add(row);
            skipStatus = Cinema.Role("", "caption");
            skipStatus.HorizontalAlignment = HorizontalAlignment.Center;
            skipStatus.Margin = new Thickness(0, 6, 0, 0);
            column.Children.Add(skipStatus);
            RefreshSkip();
            return column;
        }
        void RefreshSkip() {
            if (skipToggle == null || skipMovie == null) return;
            skipToggle.IsChecked = SkipStore.Shared.Enabled;
            skipStatus.Text = MarkedScenes.Status(skipMovie);
            skipStatus.Foreground = SkipStore.Shared.Enabled && SkipStore.Shared.Ranges(skipMovie.Path, skipMovie.Bytes).Count > 0 ? Cinema.Gold : Cinema.Muted;
        }
        FrameworkElement Flow(string label, string icon, out TextBlock a, out TextBlock ad, out TextBlock b, out TextBlock bd, out TextBlock c, out TextBlock cd) {
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 24) };
            var heading = Cinema.Label(icon, label, Cinema.Gold);
            ((TextBlock)heading.Children[1]).FontSize = 15;
            ((TextBlock)heading.Children[1]).FontWeight = FontWeights.SemiBold;
            stack.Children.Add(heading);
            var row = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            for (int i = 0; i < 5; i++)
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = i % 2 == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(28) });
            var left = Node("SOURCE", false, out a, out ad);
            var middle = Node("PLANNED", true, out b, out bd);
            var right = Node("DEVICE", false, out c, out cd);
            Grid.SetColumn(left, 0);
            Grid.SetColumn(middle, 2);
            Grid.SetColumn(right, 4);
            row.Children.Add(left);
            row.Children.Add(middle);
            row.Children.Add(right);
            foreach (int column in new[] { 1, 3 }) {
                var arrow = Cinema.Text("›", 20, Cinema.Color("#66FFFFFF"));
                arrow.HorizontalAlignment = HorizontalAlignment.Center;
                arrow.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(arrow, column);
                row.Children.Add(arrow);
            }
            stack.Children.Add(row);
            return stack;
        }
        // One stage of the path: overline label, a badge row (formats), the main fact, then one muted detail line.
        Border Node(string label, bool emphasis, out TextBlock title, out TextBlock detail) {
            var stack = new StackPanel();
            var caption = Cinema.Role(label, "overline");
            if (emphasis) caption.Foreground = Cinema.Gold;
            caption.Margin = new Thickness(0, 0, 0, 10);
            stack.Children.Add(caption);
            var badges = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 26, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed };
            stack.Children.Add(badges);
            title = Cinema.Text("—", 13, Cinema.Ink);
            title.Tag = caption;
            title.FontWeight = FontWeights.SemiBold;
            nodeBadges[title] = badges;
            stack.Children.Add(title);
            detail = Cinema.Text("", 12, Cinema.Muted);
            detail.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(detail);
            return new Border { Child = stack, CornerRadius = new CornerRadius(12), Padding = new Thickness(14), MinHeight = 120, Background = Cinema.Color(emphasis ? "#17F7E0C2" : "#0DFFFFFF"), BorderBrush = Cinema.Color(emphasis ? "#38F7E0C2" : "#14FFFFFF"), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top };
        }
        void ShowBadges(TextBlock node, string[] keys, double height) {
            StackPanel host;
            if (!nodeBadges.TryGetValue(node, out host)) return;
            string signature = String.Join("|", keys);
            if (Equals(host.Tag, signature)) return;
            host.Tag = signature;
            host.Children.Clear();
            host.Visibility = keys.Length > 0 ? Visibility.Visible : Visibility.Collapsed; // no empty gap where a stage has no format
            foreach (string key in keys.Take(3)) {
                var badge = Badges.Create(key, height);
                badge.Margin = new Thickness(host.Children.Count == 0 ? 0 : 6, 0, 0, 0);
                host.Children.Add(badge);
            }
        }
        bool showingLive;
        bool IsPlaying(Movie movie) {
            return movie != null && player != null && !player.IsDisposed && player.MoviePath == movie.Path;
        }
        void RefreshPath() {
            if (displayed == null || pictureSource == null)
                return;
            bool live = IsPlaying(displayed) && player.CurrentBackend != null && !player.Busy;
            showingLive = live;
            SourcePresentation info = live ? SourcePresentation.From(player.CurrentBackend) : source;
            AudioSnapshot audio = live ? player.Audio : this.audio;
            DisplaySnapshot display = live ? player.Display : this.display;
            if (live) source = info;
            if (info == null)
                return;
            inspectionNotice.Text = demo ? "Sample metadata · no movie loaded" : "";
            pathCaption.Text = live ? "Current playback" : "Estimated from file headers";
            pathCaption.Foreground = live ? Cinema.Gold : Cinema.Muted;
            ((TextBlock)pictureProcessing.Tag).Text = ((TextBlock)soundProcessing.Tag).Text = live ? "TO SYSTEM" : "PLANNED";
            pictureSource.Text = info.PictureCore ?? info.Picture;
            ShowBadges(pictureSource, info.PictureBadges, 26);
            ShowBadges(pictureProcessing, new string[0], 26);
            ShowBadges(pictureDevice, new string[0], 26);
            ShowBadges(soundSource, info.SoundBadges, 26);
            bool sentAsIs = live && info.AudioDelivery != null && info.AudioDelivery.StartsWith("Compressed", StringComparison.Ordinal);
            ShowBadges(soundProcessing, sentAsIs ? info.SoundBadges : new[] { "text:PCM" }, 26);
            ShowBadges(soundDevice, new string[0], 26);
            // Hero badges: the formats in this file.
            string heroSignature = String.Join("|", info.PictureBadges.Concat(info.SoundBadges).Take(6));
            if (heroBadges != null && !Equals(heroBadges.Tag, heroSignature)) {
                heroBadges.Tag = heroSignature;
                heroBadges.Children.Clear();
                foreach (string key in info.PictureBadges.Concat(info.SoundBadges).Take(6)) {
                    var badge = Badges.Create(key, 26);
                    badge.Margin = new Thickness(heroBadges.Children.Count == 0 ? 0 : 8, 0, 0, 0);
                    heroBadges.Children.Add(badge);
                }
            }
            pictureInfo.Text = info.PictureDetail ?? "";
            pictureProcessing.Text = live ? info.VideoDelivery : info.Picture.Contains("PQ") || info.Picture.Contains("Dolby") ? display.Hdr ? "HDR presentation requested" : "SDR tone mapping" : "Hardware decode preferred";
            pictureProcessingInfo.Text = live ? info.VideoDetail : "Source color and decoder checked during playback";
            pictureDevice.Text = display.Width > 0 ? display.Width + " × " + display.Height + " display" : "Display unavailable";
            pictureDeviceInfo.Text = display.Error ?? (display.Hdr ? "HDR active · " + display.Bits + " bits per color" : "SDR output · " + display.Bits + " bits per color");
            soundSource.Text = info.Sound;
            soundInfo.Text = info.SoundDetail ?? "";
            soundProcessing.Text = live ? info.AudioDelivery : "Channel PCM";
            soundProcessingInfo.Text = live ? info.AudioDetail : "Layout and rate checked when playback starts";
            soundDevice.Text = audio.Name;
            soundDeviceInfo.Text = audio.Channels > 0 ? audio.Channels + " device channels · " + (audio.Rate / 1000.0).ToString("0.###") + " kHz" : "Audio format unavailable";
            if (!Equals(play.Tag, live)) {
                play.Tag = live;
                play.Content = Cinema.Label(live ? "display" : "play", live ? "Show Player" : "Play MKV", Cinema.Color("#1A1408"));
            }
            string signature = live + "/" + info.Sound + "/" + info.AudioDelivery;
            if (formatLookup.IsExpanded && signature != formatSignature) {
                formatSignature = signature;
                BuildFormatLookup();
            }
        }
        void BuildFormatLookup() {
            var content = new StackPanel();
            bool live = IsPlaying(displayed) && player.CurrentBackend != null && !player.Busy;
            var data = live ? SourcePresentation.From(player.CurrentBackend) : source;
            if (data != null && data.AudioTrackDescriptions.Length > 0) {
                var heading = Cinema.Role("Tracks in this file", "overline");
                heading.Margin = new Thickness(0, 0, 0, 6);
                content.Children.Add(heading);
                foreach (string description in data.AudioTrackDescriptions) {
                    var line = Cinema.Text(description, 11, Cinema.Muted);
                    line.Margin = new Thickness(0, 0, 0, 6);
                    content.Children.Add(line);
                }
            }
            var explanation = Cinema.Text(live && data != null ? data.Sound + " → " + data.AudioDelivery : "Atmos and DTS profiles are checked when playback starts.", 11, live ? Cinema.Gold : Cinema.Muted);
            explanation.Margin = new Thickness(0, 0, 0, 12);
            content.Children.Add(explanation);
            string[][] formats = { new[] { "Source format", "Encoding", "CineAdapt output" }, new[] { "FLAC", "Lossless channel audio", "Channel PCM" }, new[] { "AAC", "Lossy", "Channel PCM" }, new[] { "Dolby Digital (AC-3)", "Lossy", "PCM or eligible bitstream" }, new[] { "Dolby Digital Plus (E-AC-3)", "Lossy", "PCM or eligible bitstream" }, new[] { "Dolby Digital Plus with Atmos (JOC)", "Lossy + objects", "PCM omits objects; eligible bitstream" }, new[] { "Dolby TrueHD", "Lossless channel audio", "PCM or eligible bitstream" }, new[] { "Dolby TrueHD with Atmos", "Lossless + objects", "PCM omits objects; eligible bitstream" }, new[] { "DTS family", "Profile checked at playback", "PCM or eligible bitstream" }, new[] { "DTS-HD Master Audio", "Lossless channel audio", "PCM or eligible bitstream" }, new[] { "DTS:X (DTS-HD MA)", "Lossless + objects", "PCM omits objects; eligible bitstream" }, new[] { "PCM, Opus, Vorbis, MP3", "Codec dependent", "Windows backend decoding; unverified fixtures" }, new[] { "Dolby AC-4", "Lossy", "Unverified in this build" } };
            var table = new Grid();
            for (int i = 0; i < 3; i++)
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var badgeKeys = new Dictionary<string, string[]> {
                { "FLAC", new[] { "text:FLAC" } }, { "AAC", new[] { "text:AAC" } }, { "Dolby Digital (AC-3)", new[] { FormatBadges.DolbyDigital } }, { "Dolby Digital Plus (E-AC-3)", new[] { FormatBadges.DolbyDigitalPlus } },
                { "Dolby Digital Plus with Atmos (JOC)", new[] { FormatBadges.DolbyDigitalPlus, FormatBadges.DolbyAtmos } }, { "Dolby TrueHD", new[] { FormatBadges.DolbyTrueHd } }, { "Dolby TrueHD with Atmos", new[] { FormatBadges.DolbyTrueHd, FormatBadges.DolbyAtmos } },
                { "DTS family", new[] { FormatBadges.Dts } }, { "DTS-HD Master Audio", new[] { FormatBadges.DtsHdMa } }, { "DTS:X (DTS-HD MA)", new[] { FormatBadges.DtsX } }, { "PCM, Opus, Vorbis, MP3", new[] { "text:PCM", "text:OPUS", "text:MP3" } }, { "Dolby AC-4", new[] { "text:AC-4" } } };
            for (int r = 0; r < formats.Length; r++) {
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int c = 0; c < 3; c++) {
                    string value = formats[r][c];
                    bool active = data != null && live && data.Sound == value;
                    bool header = data != null && data.HeaderFormats.Contains(value);
                    FrameworkElement cell;
                    if (c == 0 && r > 0 && badgeKeys.ContainsKey(value)) {
                        // The first column is the format badge, so formats are matched by shape; the marker says whether this file has it.
                        var stack = new StackPanel();
                        stack.Children.Add(BadgeStrip.Of(badgeKeys[value], 24));
                        if (active || header) {
                            var marker = Cinema.Text(active ? "▶ Active track" : "In this file", 11, active ? Cinema.Gold : Cinema.Muted);
                            marker.Margin = new Thickness(0, 5, 0, 0);
                            stack.Children.Add(marker);
                        }
                        cell = stack;
                    } else {
                        var text = Cinema.Text(value, 12, Cinema.Muted);
                        if (r == 0) { text.FontSize = 11; text.FontWeight = FontWeights.SemiBold; text.Text = value.ToUpperInvariant(); }
                        cell = text;
                    }
                    cell.Margin = new Thickness(0, 0, 12, r == 0 ? 8 : 14);
                    cell.VerticalAlignment = VerticalAlignment.Top;
                    Grid.SetRow(cell, r);
                    Grid.SetColumn(cell, c);
                    table.Children.Add(cell);
                }
            }
            content.Children.Add(table);
            content.Children.Add(Cinema.Text("Device channel count and sample rate describe the system route. Windows can mix, resample or spatialize PCM for that device. Bitstream submission does not confirm receiver rendering.", 11, Cinema.Muted));
            formatLookup.Content = content;
        }
        void BuildSourceDetails(Movie movie) {
            if (sourceDisclosure == null || !sourceDisclosure.IsExpanded)
                return;
            var content = new StackPanel();
            content.Children.Add(Cinema.Text(source == null ? "Source details appear after inspection." : source.SourceDetails, 11, Cinema.Muted));
            content.Children.Add(Cinema.Text(display.Summary + "\n" + audio.Summary, 11, Cinema.Muted));
            if (!demo) {
                var button = Cinema.Button("Preview selected MKV", "PlainButton", delegate {
                    Start(true);
                });
                button.HorizontalAlignment = HorizontalAlignment.Left;
                button.Margin = new Thickness(0, 8, 0, 0);
                content.Children.Add(button);
            }
            sourceDisclosure.Content = content;
        }
        void Start(bool preview) {
            Start((list.SelectedItem as LibraryEntry)?.Movie, preview);
        }
        void Start(Movie movie, bool preview) {
            if (movie == null || demo)
                return;
            if (IsPlaying(movie) && !preview) {
                player.Activate();
                return;
            }
            if (player != null && !player.IsDisposed)
                player.Close();
            // Playback owns this file now. Drop a pending inspection before it competes for the disk.
            if (movie == displayed) {
                ++version;
                inspector?.Dispose();
                inspector = null;
            }
            var opened = new PlayerWindow(movie, preview);
            player = opened;
            opened.FormClosed += delegate {
                Dispatcher.BeginInvoke(new Action(async () => {
                    if (closed || player != opened || displayed != movie) return;
                    if (source == null) {
                        displayed = null;
                        await InspectSelection();
                    } else RefreshPath();
                }));
            };
            opened.Show();
            RefreshPath();
        }
        void PreviewMenu() {
            var window = new Window { Title = "Playback Preview", Width = 480, Height = 340, Owner = this, Background = Cinema.Color("#121315"), Foreground = Cinema.Ink, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            Cinema.DarkTitle(window);
            var stack = new StackPanel { Margin = new Thickness(28) };
            stack.Children.Add(Cinema.Text("Playback Preview", 23, Cinema.Ink));
            stack.Children.Add(Cinema.Text("Short local playback through the Windows video and audio path.", 13, Cinema.Muted));
            foreach (string name in new[] { "Stereo · HEVC HDR10 reference", "5.1 PCM · codec reference" }) {
                string path = System.IO.Path.Combine(Runtime.Root, "fixtures", name.StartsWith("Stereo") ? "hdr10.mkv" : "codecs.mkv");
                var button = Cinema.Button(name, "PlainButton", delegate {
                    if (File.Exists(path)) {
                        var movie = new Movie { Path = path, Name = name, Bytes = new FileInfo(path).Length };
                        if (player != null && !player.IsDisposed)
                            player.Close();
                        player = new PlayerWindow(movie, true);
                        player.Show();
                    }
                });
                button.Margin = new Thickness(0, 14, 0, 0);
                button.IsEnabled = File.Exists(path);
                stack.Children.Add(button);
            }
            window.Content = stack;
            window.Show();
        }
        internal void LoadSamples() {
            Clear();
            demo = true;
            ShowCollection("Sample collection");
            entries = new List<LibraryEntry> { new LibraryEntry { Movie = new Movie { Name = "HDR10 reference", Path = "sample-hdr" } }, new LibraryEntry { Movie = new Movie { Name = "Dolby Vision reference", Path = "sample-dv" } } };
            Refilter();
        }
        internal void ReviewCard(string path) {
            if (File.Exists(path)) AddMovie(path);
        }
        internal void ReviewMovie(string path) {
            if (!File.Exists(path)) return;
            AddMovie(path);
            Start(false);
        }
        internal async void ReviewFixture() {
            AddMovie(System.IO.Path.Combine(Runtime.Root, "fixtures", "codecs.mkv"));
            Start(false);
            await Task.Delay(3500);
            if (!closed && player != null && !player.IsDisposed)
                File.WriteAllText(System.IO.Path.Combine(Runtime.Root, "review-fixture.txt"), player.Audio.Summary + "\n" + player.Display.Summary + "\n" + (player.CurrentBackend == null ? player.Fallback : "Generated fixture backend active"));
        }
    }
}
