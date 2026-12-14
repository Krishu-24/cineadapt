using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace CineAdapt.Windows {
    // Presents the isolated renderer's own top-level window over the player's video area.
    //
    // The helper's window is deliberately neither a child nor an owned window of the
    // broker's. Either relation joins the two processes' window management: the system
    // then sends synchronous messages to the helper on resize, show, hide and minimize,
    // and each blocks the broker's UI thread for as long as the helper takes to answer.
    // Instead the helper keeps an independent borderless, non-activating popup, and a
    // dedicated worker thread applies every cross-process window call. The UI thread
    // only publishes the wanted rectangle, so a hung renderer cannot freeze it.
    // The broker frame and its owned transport stay above the renderer.
    internal sealed class VideoSurface : IDisposable {
        readonly object gate = new object();
        readonly AutoResetEvent signal = new AutoResetEvent(false);
        readonly ManualResetEventSlim attached = new ManualResetEventSlim(false);
        readonly int process; readonly IntPtr host, frame;
        IntPtr window; Rectangle desired; bool visible = true, dirty, raise, disposed; Exception failure;
        internal IntPtr Handle {
            get {
                return window;
            }
        }

        VideoSurface(int process, IntPtr host) {
            this.process = process;
            this.host = host;
            frame = GetAncestor(host, 2); // GA_ROOT
        }

        internal static VideoSurface Attach(int process, IntPtr host) {
            var surface = new VideoSurface(process, host);
            surface.desired = surface.HostScreenBounds();
            var worker = new Thread(surface.Run) { IsBackground = true, Name = "CineAdapt video surface" };
            worker.Start();
            if (!surface.attached.Wait(5000)) {
                surface.Dispose();
                throw new IOException("The isolated renderer did not expose its video surface.");
            }
            if (surface.failure != null) {
                var error = surface.failure;
                surface.Dispose();
                throw new IOException("The isolated video surface could not be presented. " + error.Message);
            }
            return surface;
        }

        Rectangle HostScreenBounds() {
            Rect client;
            var origin = new Point(0, 0);
            if (!GetClientRect(host, out client) || !ClientToScreen(host, ref origin))
                return Rectangle.Empty;
            return new Rectangle(origin.X, origin.Y, client.Right, client.Bottom);
        }

        // UI thread: publish the wanted placement. Never touches the helper's window.
        // On activation, place the renderer immediately underneath the player frame.
        internal void Place(Rectangle screenBounds, bool show, bool raiseToTop) {
            lock (gate) {
                if (disposed || (screenBounds == desired && show == visible && !raiseToTop))
                    return;
                desired = screenBounds;
                visible = show;
                dirty = true;
                raise |= raiseToTop;
            }
            signal.Set();
        }

        void Run() {
            try {
                IntPtr target = IntPtr.Zero;
                var deadline = System.Diagnostics.Stopwatch.StartNew();
                while (target == IntPtr.Zero && deadline.ElapsedMilliseconds < 4000 && !disposed) {
                    EnumWindows(delegate (IntPtr candidate, IntPtr unused) {
                        uint pid;
                        GetWindowThreadProcessId(candidate, out pid);
                        var name = new StringBuilder(64);
                        GetClassName(candidate, name, name.Capacity);
                        if (pid == (uint)process && name.ToString() == "mpv") {
                            target = candidate;
                            return false;
                        }
                        return true;
                    }, IntPtr.Zero);
                    if (target == IntPtr.Zero)
                        Thread.Sleep(25);
                }
                if (target == IntPtr.Zero)
                    throw new IOException("window not found");
                window = target;
                // Borderless popup that never takes activation or a taskbar slot.
                long style = GetWindowLongPtr(target, -16).ToInt64();
                style = (style & ~(0x40000000L | 0x00cf0000L | 0x00080000L)) | 0x80000000L | 0x10000000L;
                SetWindowLongPtr(target, -16, (IntPtr)style);
                long extended = GetWindowLongPtr(target, -20).ToInt64();
                extended = (extended & ~0x00040000L) | 0x08000000L | 0x00000080L;
                SetWindowLongPtr(target, -20, (IntPtr)extended);
                lock (gate) {
                    raise = true;
                }
                Apply(true);
                attached.Set();
                var since = System.Diagnostics.Stopwatch.StartNew();
                while (true) {
                    // Watch closely while the renderer starts (it may still move or resize its own window), then relax.
                    signal.WaitOne(since.ElapsedMilliseconds < 5000 ? 50 : 500);
                    lock (gate) {
                        if (disposed)
                            return;
                        if (!dirty && shown && Drifted())
                            dirty = true;
                    }
                    Apply(false);
                }
            } catch (Exception ex) { failure = ex; attached.Set(); }
        }

        // Reading another process's window rectangle sends it no message, so this never waits on the helper.
        bool Drifted() {
            Rect actual;
            if (desired.Width <= 0 || desired.Height <= 0 || !GetWindowRect(window, out actual))
                return false;
            return actual.Left != desired.X || actual.Top != desired.Y || actual.Right - actual.Left != desired.Width || actual.Bottom - actual.Top != desired.Height;
        }

        bool shown;
        void Apply(bool force) {
            Rectangle bounds;
            bool show, top;
            lock (gate) {
                if (!dirty && !force)
                    return;
                dirty = false;
                bounds = desired;
                show = visible;
                top = raise;
                raise = false;
            }
            if (bounds.Width <= 0 || bounds.Height <= 0)
                show = false;
            // DWM composes the native frame above this video surface. Keep the renderer directly
            // beneath that frame and its owned transport, in the ordinary desktop window band.
            const uint noActivate = 0x0010, noZOrder = 0x0004, frameChanged = 0x0020, showWindow = 0x0040;
            if (show) {
                uint flags = noActivate | (!shown || force ? showWindow : 0) |
                    (top || !shown || force ? 0 : noZOrder) | (force ? frameChanged : 0);
                SetWindowPos(window, frame, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags);
            } else if (shown || force) {
                ShowWindowAsync(window, 0);
            }
            shown = show;
        }

        public void Dispose() {
            lock (gate) {
                disposed = true;
            }
            signal.Set();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Rect {
            public int Left, Top, Right, Bottom;
        }
        delegate bool EnumCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
        [DllImport("kernel32.dll")] static extern void SetLastError(uint error);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window, ref Point point);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int command);
    }
}
