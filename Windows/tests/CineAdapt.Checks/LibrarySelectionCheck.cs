using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CineAdapt.Windows {
    // Drive routed events without moving the system cursor or taking keyboard focus.
    internal static class LibrarySelectionCheck {
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        static async Task Until(Func<bool> ready, string label) {
            var time = Stopwatch.StartNew();
            while (!ready()) {
                if (time.Elapsed.TotalSeconds > 35) throw new TimeoutException(label);
                await Task.Delay(25);
            }
        }
        internal static int Run(string path, bool metadataOnly) {
            int result = 0;
            var report = new StringBuilder();
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Cinema.Resource("Styles.xaml");
            System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
            var library = new MacLibraryWindow();
            if (metadataOnly) { library.Opacity = 0; library.ShowActivated = false; library.ShowInTaskbar = false; }
            library.ContentRendered += async delegate {
                try {
                    var root = (Grid)library.Content;
                    var list = (ListBox)root.FindName("Movies");
                    var details = (StackPanel)root.FindName("Details");
                    library.LoadSamples();
                    if (list.SelectedItem != null) throw new Exception("Collection auto-selected a title");
                    list.SelectedIndex = 0;
                    var card = details.Children[0];
                    var other = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
                    if (other == null) {
                        list.UpdateLayout();
                        other = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
                    }
                    other.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseMoveEvent });
                    await Task.Delay(350);
                    if (details.Children[0] != card) throw new Exception("Hover replaced the selected card");
                    ((TextBox)root.FindName("Search")).Text = "Dolby";
                    if (list.SelectedItem != null) throw new Exception("Search selected a different title");
                    report.AppendLine("PASS folder, hover and filter selection");
                    await library.LoadFolder(Path.GetDirectoryName(path), false);
                    var entry = list.Items.OfType<LibraryEntry>().Single(x => String.Equals(x.Movie.Path, path, StringComparison.OrdinalIgnoreCase));
                    var time = Stopwatch.StartNew();
                    list.SelectedItem = entry;
                    var title = ((Border)details.Children[0]).Child as StackPanel;
                    if ((title?.Children[0] as TextBlock)?.Text != entry.Name) throw new Exception("Selected title missing");
                    await Dispatcher.Yield(DispatcherPriority.Loaded);
                    report.AppendLine("Selected card layout: " + time.ElapsedMilliseconds + " ms");
                    var notice = details.Children.OfType<TextBlock>().Single(t => t.Text == "Inspecting container…" || t.Text.Length == 0);
                    await Until(() => notice.Text != "Inspecting container…", "source inspection");
                    if (notice.Text.Length != 0) throw new Exception(notice.Text);
                    report.AppendLine("Source details ready: " + time.ElapsedMilliseconds + " ms");
                    var lookup = details.Children.OfType<Expander>().First();
                    if (lookup.Content != null) throw new Exception("Collapsed lookup built eagerly");
                    lookup.IsExpanded = true;
                    if (lookup.Content == null) throw new Exception("Expanded lookup empty");
                    if (metadataOnly) return;
                    time.Restart();
                    var actions = title.Children.OfType<StackPanel>().Last();
                    var play = actions.Children.OfType<Button>().First();
                    play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var player = System.Windows.Forms.Application.OpenForms.OfType<PlayerWindow>().Single();
                    await Until(() => !player.Busy && (player.CurrentBackend != null || player.Fallback != null), "movie startup");
                    if (player.CurrentBackend?.VideoWindow == IntPtr.Zero || player.CurrentBackend == null)
                        throw new Exception(player.Fallback ?? "No video surface");
                    await Until(() => player.CurrentBackend.Position > 0, "advancing movie");
                    report.AppendLine("Play to advancing clock: " + time.ElapsedMilliseconds + " ms");
                    if (player.Region != null || (GetWindowLong(player.Handle, -20) & 0x00200000) == 0)
                        throw new Exception("Unexpected frame: shaped=" + (player.Region != null) + ", style=" + GetWindowLong(player.Handle, -20).ToString("X"));
                    if (DwmGetWindowAttribute(player.Handle, 1, out int nativeFrame, 4) != 0 || nativeFrame == 0)
                        throw new Exception("DWM caption rendering unavailable");
                    report.AppendLine("PASS native frame and active renderer");
                    var transport = app.Windows.OfType<TransportOverlay>().Single();
                    var bar = (FrameworkElement)transport.Content;
                    void Click(string name) {
                        if (!transport.IsVisible) throw new Exception("Transport hidden before " + name);
                        ((Button)bar.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    Click("Toggle");
                    await Until(() => player.CurrentBackend.Paused, "pause");
                    Click("Toggle");
                    await Until(() => !player.CurrentBackend.Paused, "resume");
                    Click("Fullscreen");
                    await Until(() => player.Fullscreen, "enter fullscreen");
                    Click("Fullscreen");
                    await Until(() => !player.Fullscreen, "exit fullscreen");
                    if (!transport.IsVisible || (GetWindowLong(player.Handle, -20) & 0x00200000) == 0)
                        throw new Exception("Transport or native window lost after returning from fullscreen");
                    report.AppendLine("PASS pause, resume and fullscreen controls");
                    player.Close();
                } catch (Exception ex) { result = 1; report.AppendLine(ex.ToString()); }
                finally { library.Close(); app.Shutdown(); }
            };
            app.Run(library);
            File.WriteAllText(Path.Combine(Runtime.Root, "library-selection-check.txt"), report.ToString());
            return result;
        }
    }
}

