using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CineAdapt.Windows {
    // Family mode editor for one movie's scenes to skip: a table with one row per scene (Start, End, Length, remove), checked as you type.
    //
    // Reachable by mouse, keyboard and a remote's arrow/OK keys:
    //   Up/Down      same field in the previous/next row; below the last row comes "Add scene", then the setting, then the buttons.
    //   Left/Right   between Start, End and the remove button when the caret is at the edge of the text.
    //   Enter        Start -> End -> next row's Start; on the last row it adds a row.
    //   Esc / Back   cancel. Ctrl+S or Ctrl+Enter saves.
    // Pasting "00:12:30 - 00:13:48" lines (the previous text format) into any field fills one row per line.
    internal sealed class FamilyModeEditor : Window {
        // Shared column layout of the header and every row: index, start, dash, end, length, remove.
        static readonly GridLength[] Columns = { new GridLength(28), new GridLength(1, GridUnitType.Star), new GridLength(28), new GridLength(1, GridUnitType.Star), new GridLength(92), new GridLength(44) };

        sealed class Row {
            internal StackPanel Panel;
            internal TextBlock Index, Length, Note;
            internal TextBox Start, End;
            internal Button Remove;
        }

        readonly Movie movie; readonly double duration; readonly SkipStore store = SkipStore.Shared;
        readonly List<Row> rows = new List<Row>();
        readonly StackPanel table; readonly ScrollViewer scroller; readonly TextBlock empty, problems, summary; readonly Button add, save, clear; readonly CheckBox setting;

        internal static bool Show(Window owner, Movie movie, double duration) {
            if (movie == null) return false;
            var editor = new FamilyModeEditor(movie, duration);
            if (owner != null && owner.IsVisible) editor.Owner = owner;
            else editor.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return editor.ShowDialog() == true;
        }

        FamilyModeEditor(Movie movie, double duration) {
            this.movie = movie;
            this.duration = duration;
            Title = "Family mode";
            Width = 640;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = Cinema.Color("#121315");
            Foreground = Cinema.Ink;
            FontFamily = new FontFamily("Segoe UI");
            Cinema.DarkTitle(this);
            var stack = new StackPanel { Margin = new Thickness(32, 28, 32, 28) };

            var heading = Cinema.Role("Family mode", "title");
            heading.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(heading);
            var name = Cinema.Role(movie.Name, "caption");
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.ToolTip = movie.Name;
            name.Margin = new Thickness(0, 4, 0, 6);
            stack.Children.Add(name);
            var help = Cinema.Role("One row per scene to skip while Family mode is on. Times are h:mm:ss or mm:ss, like 1:02:30.5" + (duration > 0 ? " · the movie runs " + SkipRanges.Time(duration) : ""), "caption");
            help.TextAlignment = TextAlignment.Center;
            help.Margin = new Thickness(0, 0, 0, 20);
            stack.Children.Add(help);

            // Table: header, rows (scrolling past about seven), empty state.
            var header = Line();
            header.Margin = new Thickness(0, 0, 0, 6);
            Place(header, Overline("#"), 0, HorizontalAlignment.Left);
            Place(header, Overline("Start"), 1, HorizontalAlignment.Center);
            Place(header, Overline("End"), 3, HorizontalAlignment.Center);
            Place(header, Overline("Length"), 4, HorizontalAlignment.Right, 0, 12);
            stack.Children.Add(header);
            stack.Children.Add(new Border { Height = 1, Background = Cinema.Edge, Margin = new Thickness(0, 0, 0, 6) });
            table = new StackPanel();
            KeyboardNavigation.SetTabNavigation(table, KeyboardNavigationMode.Continue);
            scroller = new ScrollViewer { Content = table, MaxHeight = 7 * 50, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            stack.Children.Add(scroller);
            empty = Cinema.Role("No scenes to skip yet. Add one for each scene Family mode should hide.", "caption");
            empty.TextAlignment = TextAlignment.Center;
            empty.Margin = new Thickness(0, 14, 0, 10);
            stack.Children.Add(empty);

            add = Cinema.Button("", "PlainButton", delegate { Focus(AddRow("", ""), 0); });
            add.Content = Cinema.Label("add", "Add scene", Cinema.Ink);
            add.Background = Cinema.Color("#14FFFFFF");
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Margin = new Thickness(28, 10, 0, 0);
            add.Padding = new Thickness(14, 0, 16, 0);
            AutomationProperties.SetName(add, "Add scene");
            stack.Children.Add(add);

            problems = Cinema.Text("", 12, Cinema.Issue);
            problems.Margin = new Thickness(0, 14, 0, 0);
            problems.TextAlignment = TextAlignment.Center;
            problems.Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(problems, AutomationLiveSetting.Assertive);
            stack.Children.Add(problems);
            summary = Cinema.Role("", "caption");
            summary.Margin = new Thickness(0, 14, 0, 0);
            summary.TextAlignment = TextAlignment.Center;
            AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
            stack.Children.Add(summary);

            stack.Children.Add(new Border { Height = 1, Background = Cinema.Edge, Margin = new Thickness(0, 18, 0, 12) });
            setting = new CheckBox { Content = "Family mode (applies to every movie)", IsChecked = store.Enabled, HorizontalAlignment = HorizontalAlignment.Center };
            setting.Click += delegate { store.Enabled = setting.IsChecked == true; Validate(); };
            stack.Children.Add(setting);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
            KeyboardNavigation.SetDirectionalNavigation(buttons, KeyboardNavigationMode.Cycle);
            save = Cinema.Button("", "PillButton", delegate { Save(); });
            // Explicit ink: the app-wide TextBlock style would otherwise paint a plain string label light on the light capsule.
            var saveLabel = Cinema.Text("Save", 13, Cinema.Color("#1A1408"));
            saveLabel.FontWeight = FontWeights.SemiBold;
            save.Content = saveLabel;
            save.MinWidth = 132;
            AutomationProperties.SetName(save, "Save");
            clear = Cinema.Button("Clear all", "PlainButton", delegate { Clear(); });
            clear.Margin = new Thickness(12, 0, 0, 0);
            clear.Height = 44;
            clear.Padding = new Thickness(18, 0, 18, 0);
            clear.Background = Cinema.Color("#14FFFFFF");
            var cancel = Cinema.Button("Cancel", "PlainButton", delegate { DialogResult = false; });
            cancel.Margin = new Thickness(8, 0, 0, 0);
            cancel.Height = 44;
            cancel.Padding = new Thickness(18, 0, 18, 0);
            cancel.IsCancel = true;
            buttons.Children.Add(save);
            buttons.Children.Add(clear);
            buttons.Children.Add(cancel);
            stack.Children.Add(buttons);
            Content = stack;

            foreach (var range in store.Ranges(movie.Path, movie.Bytes))
                AddRow(SkipRanges.Time(range.Start), SkipRanges.Time(range.End));

            add.PreviewKeyDown += delegate (object sender, KeyEventArgs e) {
                if (e.Key == Key.Up && rows.Count > 0) { Focus(rows[rows.Count - 1], 0); e.Handled = true; }
                else if (e.Key == Key.Down) { setting.Focus(); e.Handled = true; }
            };
            setting.PreviewKeyDown += delegate (object sender, KeyEventArgs e) {
                if (e.Key == Key.Down) { save.Focus(); e.Handled = true; }
                else if (e.Key == Key.Up) { add.Focus(); e.Handled = true; }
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
                if (rows.Count > 0) Focus(rows[rows.Count - 1], 1);
                else add.Focus();
                Validate();
            };
        }

        static Grid Line() {
            var grid = new Grid();
            foreach (var width in Columns)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            return grid;
        }
        static void Place(Grid grid, FrameworkElement element, int column, HorizontalAlignment alignment, double left = 0, double right = 0) {
            Grid.SetColumn(element, column);
            element.HorizontalAlignment = alignment;
            element.VerticalAlignment = VerticalAlignment.Center;
            element.Margin = new Thickness(left, 0, right, 0);
            grid.Children.Add(element);
        }
        static TextBlock Overline(string text) {
            return Cinema.Role(text, "overline");
        }

        Row AddRow(string start, string end) {
            var row = new Row { Panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) } };
            var line = Line();
            row.Index = Cinema.Role("", "caption");
            Place(line, row.Index, 0, HorizontalAlignment.Left);
            row.Start = Field(start);
            Place(row.Start, 1);
            line.Children.Add(row.Start);
            var dash = Cinema.Text("–", 14, Cinema.Muted);
            Place(line, dash, 2, HorizontalAlignment.Center);
            row.End = Field(end);
            Place(row.End, 3);
            line.Children.Add(row.End);
            row.Length = Cinema.Text("", 13, Cinema.Muted);
            row.Length.TextWrapping = TextWrapping.NoWrap;
            Place(line, row.Length, 4, HorizontalAlignment.Right, 0, 12);
            row.Remove = Cinema.Button("", "IconButton", delegate { RemoveRow(row); });
            row.Remove.Content = Cinema.Icon("remove", 12, Cinema.Muted);
            Place(line, row.Remove, 5, HorizontalAlignment.Right);
            row.Panel.Children.Add(line);
            row.Note = Cinema.Text("", 12, Cinema.Issue);
            row.Note.Margin = new Thickness(Columns[0].Value + 2, 5, 0, 0);
            row.Note.Visibility = Visibility.Collapsed;
            row.Panel.Children.Add(row.Note);
            rows.Add(row);
            table.Children.Add(row.Panel);

            row.Start.TextChanged += delegate { Validate(); };
            row.End.TextChanged += delegate { Validate(); };
            row.Start.PreviewKeyDown += delegate (object sender, KeyEventArgs e) { FieldKey(row, 0, e); };
            row.End.PreviewKeyDown += delegate (object sender, KeyEventArgs e) { FieldKey(row, 1, e); };
            row.Remove.PreviewKeyDown += delegate (object sender, KeyEventArgs e) { FieldKey(row, 2, e); };
            DataObject.AddPastingHandler(row.Start, (sender, e) => Paste(row, e));
            DataObject.AddPastingHandler(row.End, (sender, e) => Paste(row, e));
            Renumber();
            if (IsLoaded) Validate();
            return row;
        }
        TextBox Field(string text) {
            var field = new TextBox { Text = text, Style = (Style)Application.Current.FindResource("Field"), FontFamily = new FontFamily("Cascadia Mono, Consolas"), MaxLength = 16, TextAlignment = TextAlignment.Center };
            return field;
        }
        static void Place(TextBox field, int column) {
            Grid.SetColumn(field, column);
            field.VerticalAlignment = VerticalAlignment.Center;
        }
        void Renumber() {
            for (int i = 0; i < rows.Count; i++) {
                var row = rows[i];
                row.Index.Text = (i + 1).ToString();
                AutomationProperties.SetName(row.Start, "Scene " + (i + 1) + " start");
                AutomationProperties.SetName(row.End, "Scene " + (i + 1) + " end");
                AutomationProperties.SetName(row.Remove, "Remove scene " + (i + 1));
                row.Remove.ToolTip = "Remove scene " + (i + 1);
            }
            empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void RemoveRow(Row row) {
            int index = rows.IndexOf(row);
            if (index < 0) return;
            rows.RemoveAt(index);
            table.Children.Remove(row.Panel);
            Renumber();
            Validate();
            if (rows.Count == 0) add.Focus();
            else rows[Math.Min(index, rows.Count - 1)].Remove.Focus();
        }
        // column: 0 start, 1 end, 2 remove button.
        void Focus(Row row, int column) {
            Control target = column == 0 ? (Control)row.Start : column == 1 ? row.End : row.Remove;
            row.Panel.BringIntoView();
            target.Focus();
            var field = target as TextBox;
            if (field != null) field.CaretIndex = field.Text.Length;
        }
        void FieldKey(Row row, int column, KeyEventArgs e) {
            int index = rows.IndexOf(row);
            var field = column == 0 ? row.Start : column == 1 ? row.End : null;
            bool atStart = field == null || (field.CaretIndex == 0 && field.SelectionLength == 0);
            bool atEnd = field == null || (field.CaretIndex == field.Text.Length && field.SelectionLength == 0);
            switch (e.Key) {
                case Key.Up:
                    if (index > 0) Focus(rows[index - 1], column);
                    e.Handled = true;
                    break;
                case Key.Down:
                    if (index < rows.Count - 1) Focus(rows[index + 1], column);
                    else add.Focus();
                    e.Handled = true;
                    break;
                case Key.Left:
                    if (column > 0 && atStart) { Focus(row, column - 1); e.Handled = true; }
                    break;
                case Key.Right:
                    if (column < 2 && atEnd) { Focus(row, column + 1); e.Handled = true; }
                    break;
                case Key.Enter:
                    if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 || column == 2) break;
                    if (column == 0) Focus(row, 1);
                    else if (index < rows.Count - 1) Focus(rows[index + 1], 0);
                    else Focus(AddRow("", ""), 0);
                    e.Handled = true;
                    break;
                case Key.Delete:
                    if (column == 2) { RemoveRow(row); e.Handled = true; }
                    break;
            }
        }
        // Pasted "start - end" lines (one per line) fill this row and add rows for the rest; a single time pastes normally.
        void Paste(Row row, DataObjectPastingEventArgs e) {
            string text = e.DataObject.GetDataPresent(DataFormats.UnicodeText) ? e.DataObject.GetData(DataFormats.UnicodeText) as string : null;
            if (text == null) return;
            var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal)).Take(SkipRanges.MaxRanges).ToList();
            if (lines.Count == 0 || !lines.Any(l => l.Replace('–', '-').Replace('—', '-').Contains('-'))) return;
            e.CancelCommand();
            var target = row;
            foreach (string line in lines) {
                string normalized = line.Replace('–', '-').Replace('—', '-');
                int dash = normalized.IndexOf('-');
                string start = dash < 0 ? normalized : normalized.Substring(0, dash).Trim();
                string end = dash < 0 ? "" : normalized.Substring(dash + 1).Trim();
                if (target == null) target = AddRow(start, end);
                else {
                    target.Start.Text = start;
                    target.End.Text = end;
                }
                target = null;
            }
            Focus(rows[rows.Count - 1], 1);
        }

        // Checks every row; returns the ranges to save, or null if any row needs fixing.
        List<SkipRange> Validate() {
            if (summary == null) return null;
            var valid = new List<KeyValuePair<Row, SkipRange>>();
            int invalid = 0;
            foreach (var row in rows) {
                string note = null, startText = row.Start.Text.Trim(), endText = row.End.Text.Trim();
                bool badStart = false, badEnd = false;
                double start = 0, end = 0;
                string problem;
                row.Length.Text = "";
                if (startText.Length == 0 && endText.Length == 0) {
                    note = null; // an empty row is ignored when saving
                } else if (!SkipRanges.TryParseTime(startText, out start, out problem)) {
                    badStart = true;
                    note = "Start: " + problem;
                } else if (!SkipRanges.TryParseTime(endText, out end, out problem)) {
                    badEnd = true;
                    note = "End: " + problem;
                } else if (end <= start) {
                    badEnd = true;
                    note = "The end must be after the start.";
                } else if (duration > 0 && start >= duration) {
                    badStart = true;
                    note = "Starts after the movie ends (" + SkipRanges.Time(duration) + ").";
                } else {
                    var range = new SkipRange(start, end);
                    valid.Add(new KeyValuePair<Row, SkipRange>(row, range));
                    row.Length.Text = Length(range.Length);
                }
                row.Start.Tag = badStart ? "invalid" : null;
                row.End.Tag = badEnd ? "invalid" : null;
                if (note != null) invalid++;
                row.Note.Text = note ?? "";
                row.Note.Foreground = Cinema.Issue;
                row.Note.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
            }
            // Overlaps are allowed (they are merged when saved); say which rows will join.
            foreach (var entry in valid) {
                var others = valid.Where(o => o.Key != entry.Key && o.Value.Start <= entry.Value.End + 0.0005 && entry.Value.Start <= o.Value.End + 0.0005).Select(o => rows.IndexOf(o.Key) + 1).ToList();
                if (others.Count == 0) continue;
                entry.Key.Note.Text = "Overlaps or touches scene " + String.Join(", ", others) + "; they are joined when saved.";
                entry.Key.Note.Foreground = Cinema.Muted;
                entry.Key.Note.Visibility = Visibility.Visible;
            }
            var merged = SkipRanges.Merge(valid.Select(v => v.Value));
            var errors = new List<string>();
            if (merged.Count > SkipRanges.MaxRanges) errors.Add("At most " + SkipRanges.MaxRanges + " scenes per movie.");
            problems.Text = String.Join("\n", errors);
            problems.Visibility = errors.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            string text;
            if (invalid > 0) text = invalid == 1 ? "Fix the highlighted row to save." : "Fix the " + invalid + " highlighted rows to save.";
            else {
                text = SkipRanges.Summary(merged);
                if (merged.Count > 0) text += store.Enabled ? " · skipped while Family mode is on" : " · they play while Family mode is off";
            }
            summary.Text = text;
            // The empty state already says there is nothing marked.
            summary.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            bool ok = invalid == 0 && errors.Count == 0;
            save.IsEnabled = ok;
            return ok ? merged : null;
        }
        static string Length(double seconds) {
            if (seconds < 60) return seconds.ToString(seconds < 10 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture) + " s";
            var span = TimeSpan.FromSeconds(Math.Round(seconds));
            return span.TotalHours >= 1 ? (int)span.TotalHours + " h " + span.Minutes + " min" : (int)span.TotalMinutes + " min " + span.Seconds + " s";
        }

        void Save() {
            var ranges = Validate();
            if (ranges == null) {
                var first = rows.FirstOrDefault(r => r.Note.Visibility == Visibility.Visible && r.Note.Foreground == Cinema.Issue);
                if (first != null) Focus(first, first.Start.Tag != null ? 0 : 1);
                return;
            }
            try {
                store.SetRanges(movie.Path, movie.Bytes, ranges);
                DialogResult = true;
            } catch (Exception ex) {
                problems.Text = "Could not save: " + ex.Message;
                problems.Visibility = Visibility.Visible;
            }
        }

        void Clear() {
            int saved = store.Ranges(movie.Path, movie.Bytes).Count;
            if (saved > 0 && MessageBox.Show(this, "Remove the " + saved + (saved == 1 ? " scene" : " scenes") + " to skip saved for this movie? Other movies keep theirs.", "Clear Family mode scenes", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            try {
                store.SetRanges(movie.Path, movie.Bytes, new SkipRange[0]);
                DialogResult = true;
            } catch (Exception ex) {
                problems.Text = "Could not clear: " + ex.Message;
                problems.Visibility = Visibility.Visible;
            }
        }
    }
}
