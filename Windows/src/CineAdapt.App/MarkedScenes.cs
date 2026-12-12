using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CineAdapt.Windows {
    // Editor for one movie's marked scenes. Reachable by mouse, keyboard and a remote's arrow/OK keys: Up on the first line and
    // Down on the last line leave the text box, Esc cancels, Ctrl+S or Ctrl+Enter saves.
    internal sealed class MarkedScenesEditor : Window {
        readonly Movie movie; readonly double duration; readonly SkipStore store = SkipStore.Shared;
        readonly TextBox ranges; readonly TextBlock problems, summary; readonly Button save, clear;

        internal static bool Show(Window owner, Movie movie, double duration) {
            if (movie == null) return false;
            var editor = new MarkedScenesEditor(movie, duration);
            if (owner != null && owner.IsVisible) editor.Owner = owner;
            else editor.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return editor.ShowDialog() == true;
        }

        MarkedScenesEditor(Movie movie, double duration) {
            this.movie = movie;
            this.duration = duration;
            Title = "Marked scenes";
            Width = 600;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = Cinema.Color("#121315");
            Foreground = Cinema.Ink;
            FontFamily = new FontFamily("Segoe UI");
            Cinema.DarkTitle(this);
            var stack = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
            stack.Children.Add(Cinema.Role("Marked scenes", "title"));
            var name = Cinema.Role(movie.Name, "caption");
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.ToolTip = movie.Name;
            name.Margin = new Thickness(0, 4, 0, 16);
            stack.Children.Add(name);
            var help = Cinema.Role("One range per line: start - end, for example 00:12:30 - 00:13:48. Times are h:mm:ss or mm:ss and may have up to three decimals. Overlapping or touching ranges are merged when saved. Lines starting with # are ignored.", "caption");
            help.Margin = new Thickness(0, 0, 0, 10);
            stack.Children.Add(help);
            ranges = new TextBox {
                Text = SkipRanges.Format(store.Ranges(movie.Path, movie.Bytes)), AcceptsReturn = true, AcceptsTab = false, TextWrapping = TextWrapping.NoWrap,
                FontFamily = new FontFamily("Consolas"), FontSize = 15, Height = 230, Padding = new Thickness(10, 8, 10, 8),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Cinema.Color("#14FFFFFF"), Foreground = Cinema.Ink, CaretBrush = Cinema.Gold, SelectionBrush = Cinema.Gold, BorderBrush = Cinema.Color("#33FFFFFF"), BorderThickness = new Thickness(1)
            };
            AutomationProperties.SetName(ranges, "Marked scene ranges, one start - end range per line");
            stack.Children.Add(ranges);
            problems = Cinema.Text("", 12, Cinema.Issue);
            problems.Margin = new Thickness(0, 10, 0, 0);
            problems.Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(problems, AutomationLiveSetting.Assertive);
            stack.Children.Add(problems);
            summary = Cinema.Role("", "caption");
            summary.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(summary);
            var setting = new CheckBox { Content = "Skip marked scenes (applies to every movie)", IsChecked = store.Enabled, Margin = new Thickness(0, 14, 0, 0) };
            setting.Click += delegate { store.Enabled = setting.IsChecked == true; Validate(); };
            stack.Children.Add(setting);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 22, 0, 0) };
            KeyboardNavigation.SetDirectionalNavigation(buttons, KeyboardNavigationMode.Cycle);
            save = Cinema.Button("", "PillButton", delegate { Save(); });
            // Explicit ink: the app-wide TextBlock style would otherwise paint a plain string label light on the light capsule.
            var saveLabel = Cinema.Text("Save", 13, Cinema.Color("#1A1408"));
            saveLabel.FontWeight = FontWeights.SemiBold;
            save.Content = saveLabel;
            save.MinWidth = 120;
            AutomationProperties.SetName(save, "Save");
            clear = Cinema.Button("Clear all", "PlainButton", delegate { Clear(); });
            clear.Margin = new Thickness(12, 0, 0, 0);
            clear.Background = Cinema.Color("#14FFFFFF");
            var cancel = Cinema.Button("Cancel", "PlainButton", delegate { DialogResult = false; });
            cancel.Margin = new Thickness(8, 0, 0, 0);
            cancel.IsCancel = true;
            buttons.Children.Add(save);
            buttons.Children.Add(clear);
            buttons.Children.Add(cancel);
            stack.Children.Add(buttons);
            Content = stack;
            ranges.TextChanged += delegate { Validate(); };
            ranges.PreviewKeyDown += delegate (object sender, KeyEventArgs e) {
                // A remote has arrows and OK, not Tab: let Up/Down leave the box at its first/last line.
                int line = ranges.GetLineIndexFromCharacterIndex(ranges.CaretIndex);
                if (e.Key == Key.Down && (line < 0 || line >= ranges.LineCount - 1)) { setting.Focus(); e.Handled = true; }
                else if (e.Key == Key.Up && line <= 0) { e.Handled = true; }
            };
            setting.PreviewKeyDown += delegate (object sender, KeyEventArgs e) {
                if (e.Key == Key.Down) { save.Focus(); e.Handled = true; }
                else if (e.Key == Key.Up) { ranges.Focus(); ranges.CaretIndex = ranges.Text.Length; e.Handled = true; }
            };
            buttons.PreviewKeyDown += delegate (object sender, KeyEventArgs e) {
                if (e.Key == Key.Up) { setting.Focus(); e.Handled = true; }
            };
            PreviewKeyDown += delegate (object sender, KeyEventArgs e) {
                if ((e.Key == Key.S || e.Key == Key.Enter) && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { Save(); e.Handled = true; }
                // Remote "back" keys close the editor like Esc.
                if (e.Key == Key.BrowserBack) { DialogResult = false; e.Handled = true; }
            };
            Loaded += delegate {
                ranges.Focus();
                ranges.CaretIndex = ranges.Text.Length;
                Validate();
            };
        }

        SkipParse Validate() {
            var parsed = SkipRanges.Parse(ranges.Text);
            var errors = parsed.Errors.ToList();
            if (duration > 0)
                foreach (var range in parsed.Ranges.Where(r => r.Start >= duration))
                    errors.Add(range + " starts after the movie ends (" + SkipRanges.Time(duration) + ")");
            problems.Text = String.Join("\n", errors.Take(8)) + (errors.Count > 8 ? "\n… and " + (errors.Count - 8) + " more" : "");
            problems.Visibility = errors.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            string text = errors.Count > 0 ? "Fix the lines above to save." : SkipRanges.Summary(parsed.Ranges) + (parsed.Merged > 0 ? " · " + parsed.Merged + (parsed.Merged == 1 ? " overlapping range will be merged" : " overlapping ranges will be merged") : "");
            if (errors.Count == 0 && parsed.Ranges.Count > 0)
                text += store.Enabled ? " · skipped during playback" : " · not skipped while Skip marked scenes is off";
            summary.Text = text;
            save.IsEnabled = errors.Count == 0;
            return errors.Count == 0 ? parsed : null;
        }

        void Save() {
            var parsed = Validate();
            if (parsed == null) {
                ranges.Focus();
                return;
            }
            try {
                store.SetRanges(movie.Path, movie.Bytes, parsed.Ranges);
                DialogResult = true;
            } catch (Exception ex) {
                problems.Text = "Could not save: " + ex.Message;
                problems.Visibility = Visibility.Visible;
            }
        }

        void Clear() {
            int saved = store.Ranges(movie.Path, movie.Bytes).Count;
            if (saved > 0 && MessageBox.Show(this, "Remove the " + saved + (saved == 1 ? " marked scene" : " marked scenes") + " saved for this movie? Other movies keep theirs.", "Clear marked scenes", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            try {
                store.SetRanges(movie.Path, movie.Bytes, new SkipRange[0]);
                ranges.Text = "";
                DialogResult = true;
            } catch (Exception ex) {
                problems.Text = "Could not clear: " + ex.Message;
                problems.Visibility = Visibility.Visible;
            }
        }
    }

    // One line of status for a movie, shared by the library card and the playback panel.
    internal static class MarkedScenes {
        internal static string Status(Movie movie) {
            if (movie == null) return "";
            var store = SkipStore.Shared;
            var list = store.Ranges(movie.Path, movie.Bytes);
            if (list.Count == 0) return "No marked scenes for this movie";
            return SkipRanges.Summary(list) + (store.Enabled ? " · skipped" : " · skipping is off, they will play");
        }
    }
}
