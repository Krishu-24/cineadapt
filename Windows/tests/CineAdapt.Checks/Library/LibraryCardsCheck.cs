using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace CineAdapt.Windows {
    // Opt-in: selects every movie in a folder in the real library window and checks that its playback path filled in
    // (source, planned and device for picture and sound) instead of a read error or dashes. Titles go only to the console.
    internal static class LibraryCardsCheck {
        static string Text(LibraryWindow library, string field) {
            var value = typeof(LibraryWindow).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(library) as TextBlock;
            return value?.Text ?? "";
        }
        internal static int Run(string folder) {
            int failures = 0;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Cinema.Resource("Styles.xaml");
            System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
            var library = new LibraryWindow { ShowActivated = false };
            library.ContentRendered += async delegate {
                try {
                    var list = (ListBox)((Grid)library.Content).FindName("Movies");
                    await library.LoadFolder(folder, false);
                    var entries = list.Items.OfType<LibraryEntry>().ToList();
                    Console.WriteLine(entries.Count + " movies");
                    foreach (var entry in entries) {
                        var watch = Stopwatch.StartNew();
                        list.SelectedItem = entry;
                        string[] fields = { "pictureSource", "pictureProcessing", "pictureDevice", "soundSource", "soundProcessing", "soundDevice" };
                        Func<bool> done = () => {
                            string n = Text(library, "inspectionNotice"), p = Text(library, "pictureSource");
                            bool devices = !Text(library, "pictureDevice").EndsWith("unavailable") || watch.ElapsedMilliseconds > 8000;
                            return devices && !n.StartsWith("Inspecting") && (n.Length > 0 || (p.Length > 0 && p != "—" && !p.StartsWith("Reading")));
                        };
                        while (!done() && watch.ElapsedMilliseconds < 25000) await Task.Delay(50);
                        var values = fields.Select(f => Text(library, f)).ToArray();
                        string notice = Text(library, "inspectionNotice");
                        bool ok = notice.Length == 0 && values.All(v => v.Length > 0 && v != "—" && !v.StartsWith("Reading") && !v.Contains("could not") && !v.StartsWith("Needs") && !v.StartsWith("Waiting"));
                        if (!ok) failures++;
                        string name = entry.Name.Length > 32 ? entry.Name.Substring(0, 32) + "…" : entry.Name;
                        Console.WriteLine((ok ? "PASS " : "FAIL ") + name + " (" + watch.ElapsedMilliseconds + " ms)" + (notice.Length > 0 ? " notice: " + notice : ""));
                        Console.WriteLine("     picture: " + values[0] + " → " + values[1] + " → " + values[2]);
                        Console.WriteLine("     sound:   " + values[3] + " → " + values[4] + " → " + values[5]);
                    }
                } catch (Exception ex) { failures++; Console.WriteLine("FAIL " + ex.Message); }
                finally { library.Close(); app.Shutdown(); }
            };
            app.Run(library);
            Console.WriteLine(failures == 0 ? "All cards complete." : failures + " card(s) incomplete.");
            return failures == 0 ? 0 : 1;
        }
    }
}
