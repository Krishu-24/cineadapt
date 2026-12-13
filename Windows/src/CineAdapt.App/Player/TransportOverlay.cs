using System;
using System.Linq;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Automation;

namespace CineAdapt.Windows {
    internal sealed class TransportOverlay : Window {
        readonly PlayerWindow player; readonly System.Windows.Controls.Border root; readonly Slider seek; readonly TextBlock status, elapsed, duration, diagnostic;
        readonly Button toggle; readonly Popup advanced, seekPreview; readonly ComboBox picture, sound, audio, subtitles, chapters;
        readonly System.Windows.Controls.Border statusChip; readonly TextBlock seekPreviewText; readonly StackPanel badgeHost; string badgeInputs, badgeSignature, panelBadgeSignature, shownToggle, shownFull;
        readonly Canvas skipMarks; readonly Button skipIndicator; readonly CheckBox skipMarked; string skipSignature, skipNotice; int shownJumps; DateTime skipNoticeUntil; bool editing;
        bool updating, dragging, keepVisible; DateTime motion = DateTime.UtcNow, lastAdvanced = DateTime.MinValue; System.Drawing.Point pointer = Forms.Cursor.Position; string trackSignature, chapterSignature;
        internal TransportOverlay(PlayerWindow player) {
            this.player = player;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.Height;
            Width = 820;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            FontFamily = new FontFamily("Segoe UI");
            root = (System.Windows.Controls.Border)Cinema.Resource("Transport.xaml");
            Content = root;
            seek = Find<Slider>("Seek");
            status = Find<TextBlock>("Status");
            elapsed = Find<TextBlock>("Elapsed");
            duration = Find<TextBlock>("Duration");
            diagnostic = Find<TextBlock>("Diagnostics");
            toggle = Find<Button>("Toggle");
            statusChip = Find<System.Windows.Controls.Border>("StatusChip");
            seekPreview = Find<Popup>("SeekPreview");
            seekPreviewText = Find<TextBlock>("SeekPreviewText");
            badgeHost = Find<StackPanel>("BadgeHost");
            advanced = Find<Popup>("Advanced");
            advanced.PlacementTarget = root;
            skipMarks = Find<Canvas>("SkipMarks");
            skipIndicator = Find<Button>("SkipIndicator");
            skipMarked = Find<CheckBox>("SkipMarked");
            // The bar shows whether skipping is on; clicking it (or OK on a remote) switches it for every movie.
            skipIndicator.Click += delegate { SkipStore.Shared.Enabled = !SkipStore.Shared.Enabled; };
            skipMarked.Click += delegate { SkipStore.Shared.Enabled = skipMarked.IsChecked == true; };
            Find<Button>("EditMarked").Click += delegate {
                advanced.IsOpen = false;
                editing = true;
                try {
                    FamilyModeEditor.Show(this, player.Movie, player.CurrentBackend == null ? 0 : player.CurrentBackend.Duration ?? 0);
                } finally { editing = false; motion = DateTime.UtcNow; }
            };
            Find<Button>("Back").Content = SkipIcon("back");
            Find<Button>("Forward").Content = SkipIcon("forward");
            Find<Button>("Fullscreen").Content = Cinema.Icon("full", 20, Brushes.White);
            Find<Button>("AdvancedButton").Content = Cinema.Icon("settings", 20, Brushes.White);
            Find<Button>("Back").Click += async delegate { if (player.CurrentBackend != null) await player.Act(() => player.CurrentBackend.Seek(-10, false)); };
            Find<Button>("Forward").Click += async delegate { if (player.CurrentBackend != null) await player.Act(() => player.CurrentBackend.Seek(10, false)); };
            toggle.Click += async delegate { if (player.CurrentBackend == null) await player.Restart(true); else if (player.CurrentBackend.EndReached) await player.Act(async delegate { await player.CurrentBackend.Seek(0, true); await player.CurrentBackend.SetPaused(false); }); else await player.Act(() => player.CurrentBackend.TogglePause()); };
            Find<Button>("Fullscreen").Click += delegate {
                player.ToggleFullscreen();
            };
            Find<Button>("AdvancedButton").Click += delegate {
                advanced.IsOpen = !advanced.IsOpen;
            };
            seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(delegate {
                dragging = true;
            }));
            seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(async delegate { if (dragging) { dragging = false; await CommitSeek(); } }));
            // A click anywhere on the bar moves the handle there (IsMoveToPoint) and the slider marks that click as handled, so
            // plain handlers never see it. These two listen even to handled events: that is what makes a single click seek.
            seek.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(delegate {
                dragging = true;
            }), true);
            seek.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(async delegate { if (dragging) { dragging = false; await CommitSeek(); } }), true);
            // Only keys that move the slider commit a seek; releasing Space or Tab on it must not re-seek to the same spot.
            seek.KeyUp += async delegate (object sender, System.Windows.Input.KeyEventArgs e) {
                if (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.PageUp || e.Key == Key.PageDown || e.Key == Key.Home || e.Key == Key.End)
                    await CommitSeek();
            };
            // Time under the pointer, so a target can be chosen before committing to it.
            seek.MouseMove += delegate (object sender, System.Windows.Input.MouseEventArgs e) {
                double x = e.GetPosition(seek).X, usable = Math.Max(1, seek.ActualWidth - 24);
                double ratio = Math.Max(0, Math.Min(1, (x - 12) / usable));
                double hovered = ratio * seek.Maximum;
                bool marked = SkipStore.Shared.Enabled && SkipRanges.Containing(SkipRanges.Merge(SkipStore.Shared.Ranges(player.Movie.Path, player.Movie.Bytes)), hovered) >= 0;
                seekPreviewText.Text = Clock(hovered) + (marked ? " · skipped by Family mode" : "");
                seekPreview.PlacementTarget = seek;
                seekPreview.HorizontalOffset = x - 32;
                seekPreview.VerticalOffset = -44;
                if (seek.IsEnabled && !seekPreview.IsOpen) seekPreview.IsOpen = true;
            };
            seek.MouseLeave += delegate { seekPreview.IsOpen = false; };
            picture = Find<ComboBox>("Picture");
            sound = Find<ComboBox>("Sound");
            audio = Find<ComboBox>("Audio");
            subtitles = Find<ComboBox>("Subtitles");
            chapters = Find<ComboBox>("Chapters");
            // Audio rows lead with the format badge(s), then language and layout.
            var rowFactory = new FrameworkElementFactory(typeof(StackPanel));
            rowFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var stripFactory = new FrameworkElementFactory(typeof(BadgeStrip));
            stripFactory.SetValue(BadgeStrip.BadgeHeightProperty, 24.0);
            stripFactory.SetBinding(BadgeStrip.KeysProperty, new Binding("Keys"));
            stripFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 12, 0));
            stripFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            var captionFactory = new FrameworkElementFactory(typeof(TextBlock));
            captionFactory.SetBinding(TextBlock.TextProperty, new Binding("Label"));
            captionFactory.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
            captionFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            rowFactory.AppendChild(stripFactory);
            rowFactory.AppendChild(captionFactory);
            rowFactory.SetBinding(FrameworkElement.ToolTipProperty, new Binding("Tip"));
            audio.ItemTemplate = new DataTemplate { VisualTree = rowFactory };
            picture.Items.Add(new TrackChoice { Id = PictureMode.Automatic, Label = "Automatic" });
            picture.Items.Add(new TrackChoice { Id = PictureMode.Hdr10Base, Label = "HDR10 Base" });
            picture.Items.Add(new TrackChoice { Id = PictureMode.Sdr, Label = "SDR (Tone Mapped)" });
            picture.SelectedIndex = 0;
            sound.Items.Add("Automatic");
            sound.Items.Add("Channel PCM");
            sound.Items.Add("Bitstream when supported");
            sound.SelectedIndex = 0;
            picture.SelectionChanged += async delegate { if (updating || !(picture.SelectedItem is TrackChoice choice)) return; player.Picture = (PictureMode)choice.Id; await player.Restart(false); };
            sound.SelectionChanged += async delegate { if (updating) return; player.Sound = (SoundMode)sound.SelectedIndex; await player.Restart(false); };
            audio.SelectionChanged += async delegate { var item = audio.SelectedItem as TrackChoice; if (!updating && item != null && player.CurrentBackend != null) await player.Act(() => player.CurrentBackend.SelectAudio((int)item.Id)); };
            subtitles.SelectionChanged += async delegate { var item = subtitles.SelectedItem as TrackChoice; if (!updating && item != null && player.CurrentBackend != null) await player.Act(() => player.CurrentBackend.SelectSubtitle(item.Id is int ? (int?)(int)item.Id : null)); };
            chapters.SelectionChanged += async delegate { var item = chapters.SelectedItem as TrackChoice; if (!updating && item != null && item.Id is double && player.CurrentBackend != null) await player.Act(() => player.CurrentBackend.Seek((double)item.Id, true)); };
            Find<CheckBox>("KeepVisible").Click += delegate {
                keepVisible = Find<CheckBox>("KeepVisible").IsChecked == true;
            };
            Find<CheckBox>("ShowDiagnostics").Click += delegate {
                diagnostic.Visibility = Find<CheckBox>("ShowDiagnostics").IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            };
            PreviewKeyDown += delegate (object sender, System.Windows.Input.KeyEventArgs e) {
                if (e.Key == Key.Escape) {
                    if (advanced.IsOpen)
                        advanced.IsOpen = false;
                    else if (player.Fullscreen)
                        player.ToggleFullscreen();
                    e.Handled = true;
                }
                if (e.Key == Key.F11) {
                    player.ToggleFullscreen();
                    e.Handled = true;
                }
            };
        }
        T Find<T>(string name) where T : class {
            return root.FindName(name) as T;
        }
        static FrameworkElement SkipIcon(string icon) {
            var grid = new Grid();
            grid.Children.Add(Cinema.Icon(icon, 30, Brushes.White));
            var label = Cinema.Text("10", 10, Brushes.White);
            label.FontWeight = FontWeights.SemiBold;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 1, 0, 0);
            grid.Children.Add(label);
            return grid;
        }
        internal IntPtr WindowHandle => new WindowInteropHelper(this).Handle;
        internal void Open() {
            new WindowInteropHelper(this).Owner = player.Handle;
            SizeChanged += delegate { Arrange(); };
            Show();
            Arrange();
        }
        internal void Reveal() {
            motion = DateTime.UtcNow;
            if (!IsVisible)
                Show();
            Arrange();
        }
        internal void Arrange() {
            if (player.IsDisposed)
                return;
            if (player.WindowState == Forms.FormWindowState.Minimized) {
                Hide();
                return;
            }
            var source = PresentationSource.FromVisual(this);
            if (source == null)
                return;
            var transform = source.CompositionTarget.TransformFromDevice;
            System.Drawing.Point origin = player.PointToScreen(System.Drawing.Point.Empty);
            var top = transform.Transform(new System.Windows.Point(origin.X, origin.Y));
            var size = transform.Transform(new System.Windows.Point(player.ClientSize.Width, player.ClientSize.Height));
            Width = Math.Max(320, size.X);
            Left = top.X;
            Top = top.Y + size.Y - ActualHeight;
            advanced.HorizontalOffset = Math.Max(0, root.ActualWidth - 380 - 32);
            Find<ScrollViewer>("AdvancedScroll").MaxHeight = Math.Max(100, Math.Min(650, size.Y - ActualHeight - 100));
            badgeHost.Visibility = Width >= 640 ? Visibility.Visible : Visibility.Collapsed;
        }
        async Task CommitSeek() {
            if (!updating && player.CurrentBackend != null)
                await player.Act(() => player.CurrentBackend.Seek(seek.Value, true));
        }
        static string Clock(double value) {
            var time = TimeSpan.FromSeconds(Math.Max(0, value));
            return (int)time.TotalHours + time.ToString(@"\:mm\:ss");
        }
        internal void Update() {
            if (player.IsDisposed)
                return;
            var backend = player.CurrentBackend;
            System.Drawing.Point position = Forms.Cursor.Position;
            if (position != pointer && player.Bounds.Contains(position))
                motion = DateTime.UtcNow;
            pointer = position;
            bool paused = backend == null || backend.Paused || backend.EndReached;
            // While the marked-scene editor is open the transport (its owner) must stay shown, or the dialog would hide with it.
            bool visible = !player.Fullscreen || IsMouseOver || advanced.IsOpen || dragging || keepVisible || editing || paused || player.Busy || DateTime.UtcNow - motion < TimeSpan.FromSeconds(3);
            // The owned transport follows the frame in desktop z-order. A transient
            // focus transfer to a menu, tooltip or another app must not dismiss it.
            if (player.WindowState == Forms.FormWindowState.Minimized) {
                advanced.IsOpen = false;
                visible = false;
            }
            if (visible && !IsVisible) {
                Show();
                Arrange();
            }
            else if (!visible && IsVisible)
                Hide();

            updating = true;
            try {
                double total = backend == null ? 0 : (backend.Duration ?? 0), current = backend == null ? 0 : (backend.PendingSeek ?? backend.Position ?? 0);
                if (player.Preview)
                    total = Math.Min(30, total);
                bool incomplete = backend != null && backend.Container != null && backend.Container.Incomplete;
                if (incomplete)
                    total = Math.Min(total, backend.AvailableSeekLimit);
                if (!dragging) {
                    seek.Maximum = Math.Max(.001, total);
                    seek.Value = Math.Min(seek.Maximum, current);
                }
                elapsed.Text = Clock(dragging ? seek.Value : current);
                duration.Text = Clock(total);
                seek.IsEnabled = backend != null && !player.Busy && backend.Seekable;
                if (!seek.IsEnabled) seekPreview.IsOpen = false;
                UpdateBarBadges(backend);
                string toggleIcon = backend == null ? "retry" : paused ? "play" : "pause";
                if (toggleIcon != shownToggle) { shownToggle = toggleIcon; toggle.Content = Cinema.Icon(toggleIcon, 26, Cinema.Color("#1A1408")); }
                string fullIcon = player.Fullscreen ? "exit-full" : "full";
                if (fullIcon != shownFull) { shownFull = fullIcon; Find<Button>("Fullscreen").Content = Cinema.Icon(fullIcon, 20, Brushes.White); }
                string text = player.Busy ? "Opening movie…" : backend == null ? player.Fallback ?? "Playback unavailable" : backend.Failure ?? player.Fallback;
                text = UpdateSkip(backend, total) ?? text;
                if (backend != null && backend.EndReached)
                    text = "End of available media";
                if (incomplete)
                    text = "Incomplete file · available " + Clock(total) + " of " + Clock(backend.Duration ?? 0);
                status.Text = text ?? "";
                statusChip.Visibility = String.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
                picture.IsEnabled = sound.IsEnabled = !player.Busy;
                Find<Button>("Back").IsEnabled = Find<Button>("Forward").IsEnabled = seek.IsEnabled;
                if (backend != null && advanced.IsOpen && DateTime.UtcNow - lastAdvanced >= TimeSpan.FromMilliseconds(500)) {
                    lastAdvanced = DateTime.UtcNow;
                    RefreshTracks(backend);
                    var source = SourcePresentation.From(backend);
                    // Badges say what the file contains and what is being sent; one quiet line of text under each.
                    bool bitstream = source.AudioDelivery != null && source.AudioDelivery.StartsWith("Compressed", StringComparison.Ordinal);
                    string[] soundOut = bitstream ? source.SoundBadges : new[] { "text:PCM" };
                    string panelSignature = String.Join("|", source.PictureBadges) + "/" + String.Join("|", source.SoundBadges) + "/" + String.Join("|", soundOut);
                    if (panelSignature != panelBadgeSignature) {
                        panelBadgeSignature = panelSignature;
                        Fill(Find<StackPanel>("PictureBadges"), source.PictureBadges, 28);
                        Fill(Find<StackPanel>("SoundSourceBadges"), source.SoundBadges, 28);
                        Fill(Find<StackPanel>("SoundOutBadges"), soundOut, 28);
                    }
                    Find<TextBlock>("PictureSummary").Text = (source.PictureDetail == null ? "" : source.PictureDetail + " · ") + source.VideoDelivery;
                    Find<TextBlock>("PictureSummary").ToolTip = source.VideoDetail;
                    var note = Find<TextBlock>("PictureNote");
                    note.Visibility = source.PictureNote == null ? Visibility.Collapsed : Visibility.Visible;
                    note.Text = source.PictureNoteShort ?? "";
                    note.ToolTip = source.PictureNote;
                    // Where the Mac offers "Dolby Vision", show why it is absent here instead of hiding the row. Disabled, never selectable.
                    var unavailable = picture.Items.OfType<ComboBoxItem>().FirstOrDefault();
                    if (source.PictureNote != null && unavailable == null)
                        picture.Items.Insert(1, new ComboBoxItem { Content = "Dolby Vision (not available on Windows)", IsEnabled = false, Opacity = 0.55 });
                    else if (source.PictureNote == null && unavailable != null)
                        picture.Items.Remove(unavailable);
                    note.Foreground = (Brush)System.Windows.Application.Current.FindResource(source.PictureNoteIsLoss ? "Issue" : "Muted");
                    Find<TextBlock>("SoundSummary").Text = (bitstream ? "Sent unchanged to your receiver" : source.AudioDelivery) + " · " + (source.AudioDetail ?? "");
                    var loss = Find<TextBlock>("Loss");
                    bool objectCodec = source.Sound.Contains("TrueHD") || source.Sound.Contains("DTS") || source.Sound.Contains("E-AC-3");
                    loss.Visibility = objectCodec && !bitstream ? Visibility.Visible : Visibility.Collapsed;
                    loss.Text = "Channel PCM omits any Atmos or DTS:X object presentation.";
                    if (diagnostic.Visibility == Visibility.Visible)
                        diagnostic.Text = player.Display.Summary + "\n" + player.Audio.Summary + "\n" + player.Audio.SpatialSummary + "\nSource cadence: " + SourcePresentation.Reading(backend.ContainerFps) + " fps nominal\nRenderer drops: " + SourcePresentation.Reading(backend.FramesDropped) + " · Rebuffers: " + backend.Rebuffers + "\nLatest seek: " + backend.LastSeekMilliseconds.ToString("0") + " ms\nBackend A/V offset: " + SourcePresentation.Reading(backend.AvSyncSeconds) + " s\n" + ResourceBudget.Summary + "\nPhysical output and audible sync remain unverified.";
                }
            } finally { updating = false; }
        }
        // Marked scenes: the bar pill, the panel row, the timeline marks, and a short notice after each skip. Returns a status
        // line to show instead of the usual one (a skip just happened, or skipping failed), or null.
        string UpdateSkip(IPlaybackBackend backend, double total) {
            var store = SkipStore.Shared;
            var saved = SkipRanges.Clip(store.Ranges(player.Movie.Path, player.Movie.Bytes), total);
            bool on = store.Enabled;
            skipIndicator.Visibility = saved.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            skipMarked.IsChecked = on;
            Find<TextBlock>("SkipSummary").Text = FamilyModeStatus.Describe(player.Movie);
            string signature = on + "/" + total.ToString("0.000") + "/" + skipMarks.ActualWidth.ToString("0") + "/" + String.Join(";", saved.Select(r => r.ToString()));
            if (signature != skipSignature) {
                skipSignature = signature;
                var pill = Find<System.Windows.Controls.Border>("SkipPill");
                var label = Find<TextBlock>("SkipPillText");
                label.Text = on ? "Family mode · " + saved.Count + (saved.Count == 1 ? " scene" : " scenes") : "Family mode off";
                label.Foreground = on ? Cinema.Gold : Cinema.Muted;
                pill.Background = on ? Cinema.Color("#26F7E0C2") : Brushes.Transparent;
                pill.BorderBrush = on ? Cinema.Color("#80F7E0C2") : Cinema.Color("#40FFFFFF");
                skipIndicator.ToolTip = on ? "Family mode is on: " + SkipRanges.Summary(saved) + ", skipped. Select to turn it off for every movie." : "Family mode is off: these scenes play. Select to turn it on.";
                AutomationProperties.SetName(skipIndicator, on ? "Family mode: on" : "Family mode: off");
                skipMarks.Children.Clear();
                // The slider's track runs 12 px in from each side (the thumb's half width).
                double width = Math.Max(0, skipMarks.ActualWidth - 24);
                if (total > 0 && width > 0)
                    foreach (var range in saved) {
                        double left = 12 + range.Start / total * width, right = 12 + Math.Min(total, range.End) / total * width;
                        var mark = new System.Windows.Shapes.Rectangle { Width = Math.Max(2, right - left), Height = 4, RadiusX = 2, RadiusY = 2, Fill = on ? Cinema.Color("#E6FF7075") : Cinema.Color("#59FFFFFF") };
                        Canvas.SetLeft(mark, left);
                        skipMarks.Children.Add(mark);
                    }
            }
            if (backend == null)
                return null;
            var report = backend.Skip;
            if (report.Fault != null)
                return report.Fault;
            if (report.Jumps != shownJumps) {
                shownJumps = report.Jumps;
                if (report.Last.HasValue) {
                    skipNotice = "Family mode skipped " + Clock(report.Last.Value.Start) + " – " + Clock(report.Last.Value.End);
                    skipNoticeUntil = DateTime.UtcNow.AddSeconds(4);
                }
            }
            return DateTime.UtcNow < skipNoticeUntil && !player.Busy ? skipNotice : null;
        }
        static void Fill(StackPanel host, string[] keys, double height) {
            host.Children.Clear();
            foreach (string key in keys.Take(4)) {
                var badge = Badges.Create(key, height);
                badge.Margin = new Thickness(host.Children.Count == 0 ? 0 : 6, 0, 0, 0);
                host.Children.Add(badge);
            }
        }
        // Formats of the file being played, shown in the bar: picture on the left, a divider, then the selected audio track.
        void UpdateBarBadges(IPlaybackBackend backend) {
            if (backend == null) { if (badgeSignature != "") { badgeInputs = null; badgeSignature = ""; badgeHost.Children.Clear(); } return; }
            var tracks = backend.Tracks;
            MediaTrack video = tracks.FirstOrDefault(t => t.Kind == TrackKind.Video), sound = tracks.FirstOrDefault(t => t.Kind == TrackKind.Audio && t.Id == backend.AudioTrackId);
            if (sound == null) { var audioTracks = tracks.Where(t => t.Kind == TrackKind.Audio).ToArray(); if (audioTracks.Length == 1) sound = audioTracks[0]; }
            VideoFormat parameters = backend.SourceVideo;
            string[] pictureKeys = FormatBadges.Picture(video, parameters == null ? null : parameters.Gamma), soundKeys = sound == null ? new string[0] : FormatBadges.Audio(sound);
            // Room on the left of the centred transport cluster (padding 64 + cluster 172); drop picture badges first, then audio, until they fit.
            double room = Math.Max(0, (ActualWidth - 64 - 172) / 2 - 12);
            string inputs = String.Join("|", pictureKeys) + "/" + String.Join("|", soundKeys) + "/" + room;
            if (inputs == badgeInputs) return;
            badgeInputs = inputs;
            var picture = pictureKeys.Take(3).ToList(); var audioKeys = soundKeys.Take(2).ToList();
            Func<double> used = delegate {
                double total = 0;
                foreach (string key in picture.Concat(audioKeys)) { var b = Badges.Create(key, 24); b.Measure(new System.Windows.Size(Double.PositiveInfinity, 24)); total += b.DesiredSize.Width + 6; }
                return total + (picture.Count > 0 && audioKeys.Count > 0 ? 25 : 0);
            };
            // Least informative first: plain text badges (4K, SDR), then HDR10 (implied by Dolby Vision's base layer), then the rest.
            while ((picture.Count > 0 || audioKeys.Count > 0) && used() > room) {
                if (picture.Count > 0) { int drop = picture.FindIndex(k => k.StartsWith("text:", StringComparison.Ordinal)); if (drop < 0) drop = picture.IndexOf(FormatBadges.Hdr10); picture.RemoveAt(drop < 0 ? 0 : drop); }
                else audioKeys.RemoveAt(audioKeys.Count - 1);
            }
            string signature = String.Join("|", picture) + "/" + String.Join("|", audioKeys);
            if (signature == badgeSignature) return;
            badgeSignature = signature;
            badgeHost.Children.Clear();
            foreach (string key in picture) badgeHost.Children.Add(Spaced(Badges.Create(key, 24)));
            if (picture.Count > 0 && audioKeys.Count > 0) badgeHost.Children.Add(new System.Windows.Controls.Border { Width = 1, Height = 18, Background = Cinema.Color("#40FFFFFF"), Margin = new Thickness(10, 0, 4, 0) });
            foreach (string key in audioKeys) badgeHost.Children.Add(Spaced(Badges.Create(key, 24)));
        }
        FrameworkElement Spaced(FrameworkElement badge) {
            badge.Margin = new Thickness(badgeHost.Children.Count == 0 ? 0 : 6, 0, 0, 0);
            return badge;
        }
        void RefreshTracks(IPlaybackBackend backend) {
            var tracks = backend.Tracks;
            string signature = String.Join("|", tracks.Take(64).Select(t => t.Id + ":" + t.Kind + ":" + t.Codec + ":" + t.Language)) + "/" + backend.AudioTrackId + "/" + backend.SubtitleTrackId;
            if (signature != trackSignature) {
                trackSignature = signature;
                audio.Items.Clear();
                subtitles.Items.Clear();
                subtitles.Items.Add(new TrackChoice { Id = "no", Label = "Off" });
                subtitles.SelectedIndex = 0;
                foreach (MediaTrack track in tracks.Take(64)) {
                    string label = track.Kind == TrackKind.Audio ? SourcePresentation.AudioCaption(track) : SourcePresentation.SubtitleLabel(track);
                    var choice = new TrackChoice { Id = track.Id, Label = label, Keys = track.Kind == TrackKind.Audio ? String.Join("|", FormatBadges.Audio(track)) : null, Tip = "Track " + track.Id + " · " + SourcePresentation.TrackLabel(track) };
                    if (track.Kind == TrackKind.Audio) {
                        audio.Items.Add(choice);
                        if (backend.AudioTrackId == track.Id)
                            audio.SelectedItem = choice;
                    } else if (track.Kind == TrackKind.Subtitle) {
                        subtitles.Items.Add(choice);
                        if (backend.SubtitleTrackId == track.Id)
                            subtitles.SelectedItem = choice;
                    }
                }
                Find<StackPanel>("AudioRow").Visibility = audio.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                Find<StackPanel>("SubtitleRow").Visibility = subtitles.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            }
            var chapterList = backend.Chapters;
            string chapterKey = String.Join("|", chapterList.Take(1024).Select(c => c.Time.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + c.Title));
            if (chapterKey != chapterSignature) {
                chapterSignature = chapterKey;
                chapters.Items.Clear();
                chapters.Items.Add(new TrackChoice { Label = "Choose chapter" });
                chapters.SelectedIndex = 0;
                int index = 0;
                foreach (Chapter chapter in chapterList.Take(1024)) {
                    index++;
                    chapters.Items.Add(new TrackChoice { Id = chapter.Time, Label = Clock(chapter.Time) + " · " + (chapter.Title == null ? "Chapter " + index : chapter.Title) });
                }
                Find<StackPanel>("ChapterRow").Visibility = chapters.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }
}
