using System;
using System.Collections.Generic;
using Size = System.Drawing.Size;
using Rectangle = System.Drawing.Rectangle;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace CineAdapt.Windows {
    internal sealed class PlayerWindow : Forms.Form {
        readonly Movie movie; readonly bool preview; readonly LoadingBackdrop backdrop = new LoadingBackdrop();
        readonly Forms.Timer timer = new Forms.Timer { Interval = 100 };
        IPlaybackBackend backend; TransportOverlay transport; bool busy, closing, fullScreen, routeBusy; int routeTicks, stableRoute; string pendingRoute, fallback;
        AudioSnapshot audio = new AudioSnapshot(); DisplaySnapshot display = new DisplaySnapshot();
        Rectangle normalBounds; Forms.FormWindowState normalState; Forms.FormBorderStyle normalBorder; string displayCandidate; int stableDisplay;
        DeviceNotifications notifications; volatile bool devicesDirty; DateTime lastDevices = DateTime.MinValue; int cacheMiB = ResourceBudget.CacheMiB;
        internal PictureMode Picture = PictureMode.Automatic; internal SoundMode Sound = SoundMode.Automatic;
        internal bool MuteForCheck; // development checks only
        // Device readings the library took moments ago; the first open uses them instead of profiling again (about 0.6 s).
        AudioSnapshot seededAudio; DisplaySnapshot seededDisplay; string seededDevice; DateTime seededAt;
        internal void Seed(AudioSnapshot audio, DisplaySnapshot display, string device, DateTime takenAt) {
            seededAudio = audio;
            seededDisplay = display;
            seededDevice = device;
            seededAt = takenAt;
        }
        internal string MoviePath {
            get {
                return movie.Path;
            }
        }
        internal Movie Movie {
            get {
                return movie;
            }
        }
        // Marked scenes the backend must enforce for this movie right now (none while Family mode is off).
        internal IReadOnlyList<SkipRange> ActiveSkip {
            get {
                return SkipStore.Shared.Active(movie.Path, movie.Bytes);
            }
        }
        bool skipDirty; EventHandler skipChanged;
        // Applies a change of the setting or of the ranges to the running backend; a restart in progress picks it up when done.
        internal async Task ApplySkip() {
            if (closing)
                return;
            if (backend == null || busy) {
                skipDirty = true;
                return;
            }
            skipDirty = false;
            var current = backend;
            try {
                await current.SetSkipRanges(ActiveSkip);
            } catch (Exception ex) { fallback = ex.Message; }
        }
        // Remote and keyboard media commands (WM_APPCOMMAND): fast forward / rewind use the same clamped seek as every other route.
        protected override void WndProc(ref Forms.Message m) {
            if (m.Msg == 0x0319 && backend != null) {
                int command = (int)(((long)m.LParam >> 16) & 0x0FFF);
                if (command == 49 || command == 50) {
                    double delta = command == 49 ? 10 : -10;
                    var ignored = Act(() => backend.Seek(delta, false));
                    m.Result = (IntPtr)1;
                    return;
                }
                if (command == 14) {
                    var ignored = Act(() => backend.TogglePause());
                    m.Result = (IntPtr)1;
                    return;
                }
            }
            base.WndProc(ref m);
        }
        internal IPlaybackBackend CurrentBackend {
            get {
                return backend;
            }
        }
        internal bool Fullscreen {
            get {
                return fullScreen;
            }
        }
        internal bool Busy {
            get {
                return busy;
            }
        }
        internal AudioSnapshot Audio {
            get {
                return audio;
            }
        }
        internal DisplaySnapshot Display {
            get {
                return display;
            }
        }
        internal string Fallback {
            get {
                return fallback;
            }
        }
        internal bool Preview {
            get {
                return preview;
            }
        }
        // Give loading, error and audio-only states an opaque client surface of their own.
        // The title bar remains on the same native window throughout playback.
        sealed class LoadingBackdrop : Forms.Panel {
            protected override Forms.CreateParams CreateParams {
                get {
                    var parameters = base.CreateParams;
                    parameters.ExStyle |= 0x00080000; // WS_EX_LAYERED
                    return parameters;
                }
            }
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
            protected override void OnHandleCreated(EventArgs e) {
                base.OnHandleCreated(e);
                SetLayeredWindowAttributes(Handle, 0, 255, 2); // LWA_ALPHA
            }
        }
        protected override Forms.CreateParams CreateParams {
            get {
                var parameters = base.CreateParams;
                // DWM composes the native caption separately. During playback the client
                // needs no GDI backing bitmap: the isolated renderer supplies its picture.
                parameters.ExStyle |= 0x00200000; // WS_EX_NOREDIRECTIONBITMAP
                return parameters;
            }
        }
        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            Cinema.DarkTitle(Handle);
        }
        internal PlayerWindow(Movie movie, bool preview) {
            this.movie = movie;
            this.preview = preview;
            Text = movie.Name;
            BackColor = System.Drawing.Color.Black;
            ClientSize = new Size(940, 610);
            MinimumSize = new Size(480, 320);
            StartPosition = Forms.FormStartPosition.CenterScreen;
            KeyPreview = true;
            backdrop.Dock = Forms.DockStyle.Fill;
            backdrop.BackColor = System.Drawing.Color.Black;
            Controls.Add(backdrop);
            backdrop.DoubleClick += delegate { ToggleFullscreen(); };
            DoubleClick += delegate { ToggleFullscreen(); };
            Shown += async delegate {
                transport = new TransportOverlay(this);
                transport.Open();
                timer.Start();
                await Restart(true);
            };
            Shown += async delegate {
                notifications = await DeviceNotifications.OpenAsync(() => devicesDirty = true, () => closing);
            };
            Shown += delegate {
                skipChanged = delegate { if (!closing && IsHandleCreated) BeginInvoke(new Action(async () => await ApplySkip())); };
                SkipStore.Shared.Changed += skipChanged;
            };
            timer.Tick += async delegate { if (closing) return; if (backend != null && backdrop.Visible && backend.PictureReady) SyncVideo(); if (backend != null) { var action = backend.ConsumeUiAction(); if (action == PlayerAction.EnterFullscreen || (action == PlayerAction.ExitFullscreen && fullScreen)) ToggleFullscreen(); double delta = backend.ConsumeSeekDelta(); if (delta != 0) await Act(() => backend.Seek(delta, false)); } if (transport != null) transport.Update(); bool settling = stableRoute > 0 || stableDisplay > 0; int audit = notifications != null && notifications.Available && !settling ? 300 : 30; if ((devicesDirty && DateTime.UtcNow - lastDevices > TimeSpan.FromSeconds(1)) || ++routeTicks >= audit) { routeTicks = 0; devicesDirty = false; lastDevices = DateTime.UtcNow; await RefreshRoute(); } };
            Move += delegate {
                devicesDirty = true;
                SyncVideo();
                if (transport != null)
                    transport.Arrange();
            };
            Resize += delegate {
                SyncVideo();
                if (transport != null)
                    transport.Arrange();
            };
            KeyDown += async delegate (object sender, Forms.KeyEventArgs e) {
                if (e.KeyCode == Forms.Keys.F11 || (e.Control && e.KeyCode == Forms.Keys.Enter)) {
                    ToggleFullscreen();
                    e.Handled = true;
                    return;
                }
                if (e.KeyCode == Forms.Keys.Escape && fullScreen) {
                    ToggleFullscreen();
                    e.Handled = true;
                    return;
                }
                if (backend == null)
                    return;
                // The Play/Pause media key is left to WM_APPCOMMAND, which Windows also generates from it (and which remotes
                // send directly): handling both toggled twice, so the key appeared to do nothing.
                if (e.KeyCode == Forms.Keys.Space) {
                    e.SuppressKeyPress = true;
                    await Act(() => backend.TogglePause());
                } else if (e.KeyCode == Forms.Keys.Left || e.KeyCode == Forms.Keys.Right) {
                    e.Handled = true;
                    await Act(() => backend.Seek(e.KeyCode == Forms.Keys.Left ? -10 : 10, false));
                } else {
                    int digit = (int)e.KeyCode - (int)Forms.Keys.D1;
                    if (digit < 0 || digit > 3)
                        digit = (int)e.KeyCode - (int)Forms.Keys.NumPad1;
                    if (digit >= 0 && digit < 4) {
                        double seek = new[] { 3.0, 10, 60, 300 }[digit] * (e.Shift ? -1 : 1);
                        e.Handled = true;
                        await Act(() => backend.Seek(seek, false));
                    }
                }
            };
            Activated += delegate {
                SyncVideo(true);
            };
            FormClosing += delegate {
                closing = true;
                if (skipChanged != null)
                    SkipStore.Shared.Changed -= skipChanged;
                timer.Stop();
                timer.Dispose();
                if (notifications != null)
                    notifications.Dispose();
                if (transport != null)
                    transport.Close();
                if (backend != null)
                    backend.Dispose();
            };
        }
        // Publishes the video area's screen rectangle to the isolated renderer's window.
        internal void SyncVideo(bool raise = false) {
            if (closing || IsDisposed || !IsHandleCreated)
                return;
            var viewport = RectangleToScreen(ClientRectangle);
            bool visible = Visible && WindowState != Forms.FormWindowState.Minimized;
            bool hasVideo = backend != null && backend.VideoWindow != IntPtr.Zero && backend.PictureReady;
            if (backdrop.Visible != !hasVideo) {
                backdrop.Visible = !hasVideo;
                if (!hasVideo)
                    backdrop.Refresh(); // paint now: the renderer that covered this area is already gone
            }
            backend?.PlaceVideo(viewport, visible, raise);
        }
        internal async Task Act(Func<Task> action) {
            try {
                if (!busy)
                    await action();
            } catch (Exception ex) { fallback = ex.Message; }
        }
        internal async Task Restart(bool beginning) {
            if (busy || closing)
                return;
            busy = true;
            double position = beginning || backend == null ? 0 : (backend.Position ?? 0);
            int? aid = backend == null ? null : backend.AudioTrackId, sid = backend == null ? null : backend.SubtitleTrackId;
            bool paused = !beginning && backend != null && backend.Paused;
            if (backend != null)
                backend.Dispose();
            var next = Backends.Create();
            backend = next;
            SyncVideo();
            try {
                string device = Forms.Screen.FromControl(this).DeviceName;
                bool seeded = seededAudio != null && seededDisplay != null && seededAudio.Error == null && seededDisplay.Error == null && seededDevice == device && DateTime.UtcNow - seededAt < TimeSpan.FromSeconds(30);
                if (seeded) {
                    audio = seededAudio;
                    display = seededDisplay;
                } else {
                    var audioRead = Task.Run(() => AudioProfiler.Read());
                    var displayRead = Task.Run(() => DisplayProfiler.Read(device));
                    await Task.WhenAll(audioRead, displayRead);
                    audio = await audioRead;
                    display = await displayRead;
                }
                // Used once: restarts (route or picture changes) always read the devices fresh.
                seededAudio = null;
                seededDisplay = null;
                SandboxedProcess.Trace?.Invoke("player: devices profiled");
                if (closing)
                    return;
                var plan = Optimizer.Decide(Picture, Sound, audio, display);
                bool retry = false;
                // Marked scenes are handed over before opening, so a restart (picture, sound or route change) never shows one.
                skipDirty = false;
                await next.SetSkipRanges(ActiveSkip);
                try {
                    await next.Open(movie.Path, plan, Handle, false, MuteForCheck, position, preview ? 30 : 0);
                } catch { if (plan.BitstreamCodecs.Length == 0 || closing) throw; retry = true; }
                if (retry) {
                    next.Dispose();
                    next = Backends.Create();
                    backend = next;
                    fallback = "Encoded output rejected playback. Using channel PCM; objects are omitted.";
                    await next.SetSkipRanges(ActiveSkip);
                    await next.Open(movie.Path, Optimizer.Decide(Picture, SoundMode.Pcm, audio, display), Handle, false, MuteForCheck, position, preview ? 30 : 0);
                }
                if (closing)
                    return;
                SyncVideo(true);
                // Only switch tracks that differ from what the player chose by itself (a switch is a seek), then set the pause state
                // explicitly: a restart must resume exactly as it was, playing or paused.
                if (aid.HasValue && next.AudioTrackId != aid)
                    await next.SelectAudio(aid.Value);
                if (sid.HasValue && next.SubtitleTrackId != sid)
                    await next.SelectSubtitle(sid);
                await next.SetPaused(paused);
                if (Sound == SoundMode.Bitstream && plan.BitstreamCodecs.Length == 0)
                    fallback = plan.Reason;
            } catch (Exception ex) { fallback = "CineAdapt couldn’t open the selected movie. " + ex.Message; next.Dispose(); backend = null; SyncVideo(); } finally { busy = false; }
            if (skipDirty && !closing)
                await ApplySkip();
        }
        async Task RefreshRoute() {
            if (routeBusy || busy || closing)
                return;
            routeBusy = true;
            try {
                var fresh = await Task.Run(() => AudioProfiler.Read());
                if (closing)
                    return;
                string device = Forms.Screen.FromControl(this).DeviceName;
                var nextDisplay = await Task.Run(() => DisplayProfiler.Read(device));
                if (closing) return;
                string nextSignature = nextDisplay.Name + "/" + nextDisplay.Hdr + "/" + nextDisplay.Bits;
                bool displayChanged = nextDisplay.Error == null && (display.Name != nextDisplay.Name || display.Hdr != nextDisplay.Hdr || display.Bits != nextDisplay.Bits);
                if (displayChanged) {
                    if (displayCandidate == nextSignature)
                        stableDisplay++;
                    else {
                        displayCandidate = nextSignature;
                        stableDisplay = 1;
                    }
                    if (stableDisplay >= 2) {
                        stableDisplay = 0;
                        display = nextDisplay;
                        await Restart(false);
                        return;
                    }
                } else {
                    display = nextDisplay;
                    stableDisplay = 0;
                }
                if (fresh.Error == null && fresh.Id != null && audio.Id != null && fresh.PlaybackSignature != audio.PlaybackSignature) {
                    string signature = fresh.PlaybackSignature;
                    if (pendingRoute == signature)
                        stableRoute++;
                    else {
                        pendingRoute = signature;
                        stableRoute = 1;
                    }
                    if (stableRoute >= 2) {
                        stableRoute = 0;
                        await Restart(false);
                    }
                } else if (fresh.Error == null) {
                    audio = fresh;
                    stableRoute = 0;
                }
                int desiredCache = ResourceBudget.CacheMiB;
                if (backend != null && desiredCache != cacheMiB) {
                    await Act(() => backend.SetCacheLimitMiB(desiredCache));
                    cacheMiB = desiredCache;
                }
            } finally { routeBusy = false; }
        }
        internal void ToggleFullscreen() {
            if (!fullScreen) {
                normalBounds = Bounds;
                normalState = WindowState;
                normalBorder = FormBorderStyle;
                WindowState = Forms.FormWindowState.Normal;
                FormBorderStyle = Forms.FormBorderStyle.None;
                Bounds = Forms.Screen.FromControl(this).Bounds;
                fullScreen = true;
            } else {
                FormBorderStyle = normalBorder;
                Bounds = normalBounds;
                WindowState = normalState;
                fullScreen = false;
            }
            if (transport != null)
                transport.Reveal();
        }
    }
}
