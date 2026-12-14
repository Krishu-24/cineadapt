using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace CineAdapt.Windows {
    // Remote-control and keyboard path, with real key presses (SendInput) and the WM_APPCOMMAND messages a TV remote's
    // media buttons arrive as. Library: Down/Up move through the list, OK (Enter) plays. Player: Left/Right seek,
    // OK-adjacent Space and Play/Pause toggle pause, the remote's fast-forward / rewind / play-pause commands, number keys,
    // and all of it again after a picture-mode restart. Results go to WindowsBuild\remote.txt.
    internal static class RemoteCheck {
        [StructLayout(LayoutKind.Sequential)] struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; public uint Pad1, Pad2; }
        [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public KeyInput Key; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        // Real key presses go to whatever window is in front. Never send one unless a check window is: if the user is using the
        // PC, the step is reported as not verified instead of typing into their app.
        internal static IntPtr Expected;
        static void Press(ushort vk) {
            if (vk != 0x87 && Expected != IntPtr.Zero && GetForegroundWindow() != Expected)
                throw new InvalidOperationException("focus left the check window (someone else is using the PC); key presses stopped, rerun when idle");
            uint extended = vk >= 0xA6 && vk <= 0xB7 ? 1u : 0u; // media and browser keys are extended keys, as a keyboard or remote sends them
            var down = new Input { Type = 1, Key = new KeyInput { Vk = vk, Flags = extended } };
            var up = new Input { Type = 1, Key = new KeyInput { Vk = vk, Flags = 2 | extended } };
            uint sent = SendInput(2, new[] { down, up }, Marshal.SizeOf(typeof(Input)));
            if (sent != 2) LastError = "SendInput sent " + sent + " of 2, error " + Marshal.GetLastWin32Error() + ", size " + Marshal.SizeOf(typeof(Input));
        }
        internal static string LastError, Timeline;
        static void Foreground(IntPtr window) {
            Expected = window;
            if (GetForegroundWindow() == window) return;
            Press(0x87); // a key event (F24, unused) from this process lets it take the foreground; Alt would enter menu mode
            SetForegroundWindow(window);
        }
        static async Task Until(Func<bool> condition, int milliseconds, string label) {
            var watch = Stopwatch.StartNew();
            while (!condition()) {
                if (watch.ElapsedMilliseconds > milliseconds) throw new TimeoutException(label);
                await Task.Delay(20);
            }
        }

        internal static int Run(string folder) {
            int failures = 0;
            var report = new StringBuilder();
            Action<bool, string> result = (ok, label) => { if (!ok) failures++; report.AppendLine((ok ? "PASS " : "FAIL ") + label); };
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Cinema.Resource("Styles.xaml");
            Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
            var library = new LibraryWindow();
            library.ContentRendered += async delegate {
                PlayerWindow player = null;
                try {
                    var root = (Grid)library.Content;
                    var list = (ListBox)root.FindName("Movies");
                    await library.LoadFolder(folder, false);
                    await Until(() => list.Items.Count >= 2, 10000, "folder listed");
                    // Library with the remote: select, move down and up, then OK plays.
                    Foreground(new System.Windows.Interop.WindowInteropHelper(library).Handle);
                    list.SelectedIndex = 0;
                    list.UpdateLayout();
                    ((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0)).Focus();
                    await Task.Delay(300);
                    var libraryHandle = new System.Windows.Interop.WindowInteropHelper(library).Handle;
                    result(GetForegroundWindow() == libraryHandle, "library has keyboard focus (foreground " + GetForegroundWindow() + ", library " + libraryHandle + ")");
                    report.AppendLine("  focused: " + System.Windows.Input.Keyboard.FocusedElement + "; " + (LastError ?? "SendInput ok"));
                    Press(0x28); await Task.Delay(300);
                    result(list.SelectedIndex == 1, "library: Down moves to the next movie (index " + list.SelectedIndex + ")");
                    Press(0x26); await Task.Delay(300);
                    result(list.SelectedIndex == 0, "library: Up moves back (index " + list.SelectedIndex + ")");
                    string wanted = Path.Combine(folder, "seek-1080p-10min.mkv");
                    var target = list.Items.OfType<LibraryEntry>().FirstOrDefault(x => String.Equals(x.Movie.Path, wanted, StringComparison.OrdinalIgnoreCase));
                    list.SelectedItem = target;
                    list.UpdateLayout();
                    ((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(target)).Focus();
                    await Task.Delay(300);
                    Press(0x0D);
                    await Until(() => (player = Forms.Application.OpenForms.OfType<PlayerWindow>().FirstOrDefault()) != null, 5000, "OK opened no player");
                    result(true, "library: OK (Enter) on a movie opens the player");
                    player.MuteForCheck = true;
                    await Until(() => player.CurrentBackend != null && !player.Busy && (player.CurrentBackend.Position ?? 0) > 0.5, 60000, "player did not start");
                    await PlayerKeys(player, result, "");
                    // The same keys after a picture-mode change (the backend is replaced).
                    player.Picture = PictureMode.Hdr10Base;
                    await player.Restart(false);
                    await Until(() => player.CurrentBackend != null && !player.Busy && (player.CurrentBackend.Position ?? 0) > 0.5 && !player.CurrentBackend.Paused, 30000, "restart did not resume: backend " + (player.CurrentBackend != null) + ", busy " + player.Busy + ", at " + player.CurrentBackend?.Position + ", paused " + player.CurrentBackend?.Paused + ", fallback " + player.Fallback + ", failure " + player.CurrentBackend?.Failure);
                    await PlayerKeys(player, result, " (after switching to HDR10 Base)");
                } catch (Exception ex) { failures++; report.AppendLine("FAIL " + ex.Message); }
                finally {
                    if (player != null && !player.IsDisposed) player.Close();
                    library.Close();
                    app.Shutdown();
                }
            };
            app.Run(library);
            if (Timeline != null) report.AppendLine(Timeline);
            report.AppendLine(failures == 0 ? "All remote checks passed." : failures + " remote check(s) failed.");
            File.WriteAllText(Path.Combine(Runtime.Root, "remote.txt"), report.ToString());
            Console.Write(report.ToString());
            return failures == 0 ? 0 : 1;
        }

        sealed class Spy : Forms.IMessageFilter {
            internal string Seen = "";
            public bool PreFilterMessage(ref Forms.Message m) {
                if (m.Msg >= 0x100 && m.Msg <= 0x109 || m.Msg == 0x319 || m.Msg == 0x0312 || m.Msg == 0x00FF)
                    Seen += " 0x" + m.Msg.ToString("X") + "(" + m.WParam.ToInt64().ToString("X") + ")";
                return false;
            }
        }
        static async Task PlayerKeys(PlayerWindow player, Action<bool, string> result, string when) {
            Foreground(player.Handle);
            await Task.Delay(400);
            result(GetForegroundWindow() == player.Handle, "player has keyboard focus" + when);
            Func<double> at = () => player.CurrentBackend.Position ?? 0;
            Func<Func<Task>, double, string, Task> seek = async (act, expected, label) => {
                double before = at();
                await act();
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 3000 && Math.Abs(at() - before - expected) > 3) await Task.Delay(30);
                double moved = at() - before;
                result(Math.Abs(moved - expected) <= 3, label + when + ": moved " + moved.ToString("+0.0;-0.0") + " s (want " + expected.ToString("+0;-0") + ")");
                await Task.Delay(300);
            };
            Func<Func<Task>, bool, string, Task> pause = async (act, wanted, label) => {
                await act();
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 2000 && player.CurrentBackend.Paused != wanted) await Task.Delay(30);
                result(player.CurrentBackend.Paused == wanted, label + when + ": " + (wanted ? "paused" : "playing"));
                await Task.Delay(300);
            };
            Func<int, Task> command = c => { SendMessage(player.Handle, 0x0319, player.Handle, (IntPtr)(c << 16)); return Task.CompletedTask; };
            await seek(() => { Press(0x27); return Task.CompletedTask; }, 10, "Right arrow");
            await seek(() => { Press(0x25); return Task.CompletedTask; }, -10, "Left arrow");
            await seek(() => { Press(0x33); return Task.CompletedTask; }, 60, "number 3");
            await seek(() => command(49), 10, "remote fast-forward");
            await seek(() => command(50), -10, "remote rewind");
            await pause(() => { Press(0x20); return Task.CompletedTask; }, true, "Space");
            {
                var line = new StringBuilder("  Play/Pause key timeline (ms:paused):");
                var w = Stopwatch.StartNew(); bool? last = null;
                var spy = new Spy(); Forms.Application.AddMessageFilter(spy);
                Press(0xB3);
                while (w.ElapsedMilliseconds < 1500) { bool p = player.CurrentBackend.Paused; if (p != last) { line.Append(" " + w.ElapsedMilliseconds + ":" + p); last = p; } await Task.Delay(5); }
                Forms.Application.RemoveMessageFilter(spy);
                Timeline = line.ToString() + "\n  messages seen by the UI thread:" + spy.Seen;
                result(!player.CurrentBackend.Paused, "Play/Pause key" + when + ": playing");
                if (player.CurrentBackend.Paused) { await player.Act(() => player.CurrentBackend.SetPaused(false)); await Task.Delay(300); }
            }
            await pause(() => command(14), true, "remote play/pause");
            await pause(() => command(14), false, "remote play/pause again");
        }
    }
}
