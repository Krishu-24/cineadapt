using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace CineAdapt.Windows {
    internal sealed class PlaybackBackend : IDisposable {
        SandboxedProcess process;
        NamedPipeClientStream client;
        StreamWriter writer;
        readonly SemaphoreSlim commands=new SemaphoreSlim(1,1);
        readonly object gate=new object();
        readonly Dictionary<int,TaskCompletionSource<object>> pending=new Dictionary<int,TaskCompletionSource<object>>();
        readonly Dictionary<string,object> properties=new Dictionary<string,object>();
        int nextId,restarts,seekGeneration; volatile bool disposed,loaded;
        internal int Rebuffers; internal double LastSeekMilliseconds;
        Stopwatch seekClock; bool seenPlaying, lastBuffer;
        string failure;
        internal ContainerEvidence Container { get; private set; }
        double availableEnd,seekDelta;
        internal double AvailableSeekLimit { get { lock(gate) { double duration=Json.Number(Property("duration"),0);return Container!=null&&Container.Incomplete ? Math.Max(0,Math.Min(duration,Math.Max(availableEnd,Container.IndexedSeconds-Math.Max(0,Json.Number(Property("demuxer-start-time"),0))))-.05) : duration; } } }
        internal double ConsumeSeekDelta() { lock(gate) { double value=seekDelta;seekDelta=0;return value; } }
        IntPtr videoWindow;
        int videoWidth,videoHeight; string uiAction;
        internal string ConsumeUiAction() { lock(gate) { string result=uiAction; uiAction=null; return result; } }
        internal void ResizeVideo(int width,int height) { if(videoWindow!=IntPtr.Zero&&width>0&&height>0&&(width!=videoWidth||height!=videoHeight)) { WindowBridge.Resize(videoWindow,width,height); videoWidth=width; videoHeight=height; } }
        readonly StringBuilder logTail=new StringBuilder();
        internal string HelperLog { get { lock(gate) return logTail.ToString(); } }
        internal bool Ended { get { return process != null && process.HasExited; } }
        internal string Failure { get { lock(gate) return failure; } }
        internal object Property(string key) { lock(gate) { object value; return properties.TryGetValue(key,out value) ? value : null; } }
        internal Dictionary<string,object> Snapshot() { lock(gate) return new Dictionary<string,object>(properties); }
        internal async Task Open(string path,PlaybackPlan plan,IntPtr window,bool headless,bool muted,double start,double endAt=0,bool rawTrueHdReference=false) {
            string executable=await Task.Run(()=>Runtime.Verify("mpv.exe"));
            if(disposed) throw new OperationCanceledException();
            string pipe="cineadapt-"+Guid.NewGuid().ToString("N");
            // Never bind the inherited server handle to the CLR completion port:
            // mpv issues its own OVERLAPPED operations in a different address space.
            using(var server=PrivatePipe.Create(pipe)) {
                client=new NamedPipeClientStream(".",pipe,PipeDirection.InOut,PipeOptions.Asynchronous);
                client.Connect(2000); server.Connected();
                using(var media=SandboxedProcess.OpenMedia(path)) {
                    Container=await ContainerEvidence.Read(media,()=>disposed);media.Seek(0,SeekOrigin.Begin);
                    var args=Options(plan,window,headless,muted,Container.Incomplete ? 0 : start);
                    if(rawTrueHdReference) { args.Add("--demuxer=lavf");args.Add("--demuxer-lavf-format=truehd"); }
                    if(endAt>0) args.Add("--end="+endAt.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    args.Add("--input-ipc-client=handle://"+server.Handle.ToInt64().ToString());
                    args.Add("--"); args.Add("fd://0");
                    lock(gate) { if(disposed) throw new OperationCanceledException(); process=SandboxedProcess.Start(executable,args,media,server.Handle,ResourceBudget.ProcessLimit); }
                }
            }
            writer=new StreamWriter(client,new UTF8Encoding(false),4096,true) { AutoFlush=true };
            if(SandboxedProcess.Trace!=null) SandboxedProcess.Trace("IPC writer ready");
            Task reader=Task.Run((Func<Task>)ReadLoop);
            Task log=Task.Run(()=>DrainLog());
            await Request(new object[]{"request_log_messages","warn"},3000);
            if(!headless) {
                string[][] bindings={new[]{"SPACE","cycle pause"},new[]{"LEFT","seek -10 relative+exact"},new[]{"RIGHT","seek 10 relative+exact"},new[]{"1","seek 3 relative+exact"},new[]{"2","seek 10 relative+exact"},new[]{"3","seek 60 relative+exact"},new[]{"4","seek 300 relative+exact"},new[]{"!","seek -3 relative+exact"},new[]{"@","seek -10 relative+exact"},new[]{"#","seek -60 relative+exact"},new[]{"$","seek -300 relative+exact"},new[]{"F11","script-message cineadapt-fullscreen"},new[]{"ESC","script-message cineadapt-exit-fullscreen"},new[]{"MBTN_LEFT_DBL","script-message cineadapt-fullscreen"}};
                foreach(string[] binding in bindings) { if(binding[1].StartsWith("seek ",StringComparison.Ordinal))binding[1]="script-message cineadapt-seek "+binding[1].Split(' ')[1];await Request(new object[]{"keybind",binding[0],binding[1]},3000); }
                await Set("input-vo-keyboard",true); await Set("input-cursor",true);
            }
            if(SandboxedProcess.Trace!=null) SandboxedProcess.Trace("IPC readers running");
            // Properties are bounded, coalesced and never persisted as playback history.
            string[] observed={"demuxer-start-time","time-pos","duration","pause","eof-reached","idle-active","seeking","paused-for-cache","demuxer-cache-state","track-list","chapter-list","aid","sid","chapter","video-codec","video-params","video-out-params","video-dec-params","hwdec-current","current-vo","current-ao","audio-codec-name","audio-params","audio-out-params","audio-device","audio-device-list","display-fps","estimated-vf-fps","container-fps","frame-drop-count","decoder-frame-drop-count","mistimed-frame-count","vo-delayed-frame-count","avsync","speed","volume","mute","seekable","video-target-params"};
            for(int i=0;i<observed.Length;i++) { if(SandboxedProcess.Trace!=null) SandboxedProcess.Trace("Observe "+observed[i]); await Request(new object[]{"observe_property",i+1,observed[i]},3000); }
            var watch=Stopwatch.StartNew();
            while((!loaded||Json.Array(Property("track-list")).Length==0) && watch.ElapsedMilliseconds<12000 && !Ended && Failure==null) await Task.Delay(50);
            if(Property("track-list")==null || Json.Array(Property("track-list")).Length==0) throw new IOException("The isolated player could not open this media. " + (Failure ?? "No supported tracks were reported."));
            if(!headless&&Json.Array(Property("track-list")).Any(track=>Json.Text(Json.Get(track,"type"))=="video")) {
                var ready=Stopwatch.StartNew();
                while(Property("current-vo")==null&&ready.ElapsedMilliseconds<6000&&!Ended&&Failure==null) await Task.Delay(50);
                if(Property("current-vo")==null) throw new IOException("The GPU renderer could not initialize. Playback remains stopped.");
                videoWindow=WindowBridge.Attach(process.Id,window);
            }
            if(!headless) await Set("pause",false);
            if(Container.Incomplete&&start>0)await Seek(start,true);
            Task heartbeat=Task.Run(async delegate {
                while(!disposed) {
                    await Task.Delay(2000); if(disposed) break;
                    try {
                        await Request(new object[]{"get_property","mpv-version"},3000);
                        foreach(string key in new[]{"time-pos","audio-params","audio-out-params","audio-codec-name","video-target-params"}) {
                            try { await Get(key); } catch(IOException) { lock(gate) properties[key]=null; }
                        }
                    }
                    catch { if(!disposed) { Fail("Playback helper stopped responding. Retry reopens the selected file."); process.Kill(); } break; }
                }
            });
        }
        internal static List<string> Options(PlaybackPlan plan,IntPtr window,bool headless,bool muted,double start) {
            var args=new List<string>{"--no-config","--load-scripts=no","--scripts=","--ytdl=no","--osc=no","--load-stats-overlay=no","--load-osd-console=no","--load-auto-profiles=no","--load-select=no","--load-positioning=no","--input-default-bindings=no","--input-conf=","--input-terminal=no","--input-vo-keyboard=no","--input-media-keys=no","--input-cursor=no","--access-references=no","--autoload-files=no","--sub-auto=no","--audio-file-auto=no","--cover-art-auto=no","--embeddedfonts=no","--sub-ass=no","--use-filedir-conf=no","--save-position-on-quit=no","--resume-playback=no","--write-filename-in-watch-later-config=no","--watch-later-options=","--cookies=no","--cache-on-disk=no","--demuxer-max-bytes="+ResourceBudget.CacheMiB+"MiB","--demuxer-max-back-bytes=64MiB","--demuxer-readahead-secs=20","--demuxer-lavf-o=protocol_whitelist=pipe","--demuxer-mkv-subtitle-preroll=yes","--hwdec=auto-safe","--vd-lavc-threads=0","--video-sync=audio","--interpolation=no","--keep-open=yes","--idle=yes","--pause=yes","--sid=no","--ao=wasapi","--audio-channels=auto","--volume=100","--volume-max=100","--msg-level=all=warn","--terminal=no"};
            if(headless) { args.Add("--vo=null"); args.Add("--ao=null"); args.Add("--hwdec=no"); }
            else { args.Add("--vo=gpu-next"); args.Add("--gpu-api=d3d11"); args.Add("--gpu-context=d3d11"); args.Add("--force-window=yes"); args.Add("--geometry=1x1+0+0"); args.Add("--border=no"); args.Add("--title=CineAdapt video"); args.Add("--target-colorspace-hint=auto"); }
            if(plan.Picture==PictureMode.Sdr||!plan.HdrAvailable) { args.Add("--target-trc=bt.1886"); args.Add("--target-prim=bt.709"); }
            if(plan.Picture==PictureMode.Hdr10Base) args.Add("--vf=format=dolbyvision=no:enhancement-layer=no:hdr10plus=no");
            if(plan.BitstreamCodecs.Length>0) { args.Add("--audio-spdif="+String.Join(",",plan.BitstreamCodecs)); args.Add("--audio-exclusive=yes"); }
            if(muted) args.Add("--mute=yes");
            if(start>0) args.Add("--start="+start.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return args;
        }
        async Task ReadLoop() {
            try {
                if(SandboxedProcess.Trace!=null) SandboxedProcess.Trace("Read loop entered");
                using(var reader=new StreamReader(client,new UTF8Encoding(false,true),false,4096,true)) {
                    var line=new StringBuilder(); var buffer=new char[4096];
                    while(!disposed) {
                        int count=await reader.ReadAsync(buffer,0,buffer.Length); if(count==0) break;
                        for(int i=0;i<count;i++) {
                            if(buffer[i]=='\n') { Handle(Json.Read(line.ToString())); line.Clear(); }
                            else { if(line.Length>=2097152) throw new IOException("Playback reply exceeds the diagnostic budget."); line.Append(buffer[i]); }
                        }
                    }
                }
                if(!disposed) Fail("Playback helper disconnected.");
            } catch(Exception) { if(!disposed) Fail("Playback communication failed or exceeded its bounds."); }
        }
        void Handle(object message) {
            int id=(int)Json.Number(Json.Get(message,"request_id"),0);
            lock(gate) {
                if(id>0) {
                    TaskCompletionSource<object> task;
                    if(pending.TryGetValue(id,out task)) {
                        pending.Remove(id);
                        if(Json.Text(Json.Get(message,"error"))=="success") task.TrySetResult(Json.Get(message,"data"));
                        else task.TrySetException(new IOException("Playback command rejected: "+Json.Text(Json.Get(message,"error"))));
                    }
                }
                string evt=Json.Text(Json.Get(message,"event"));
                if(evt=="log-message" && logTail.Length<65536) { string text=Json.Text(Json.Get(message,"text")); logTail.Append(text.Substring(0,Math.Min(text.Length,65536-logTail.Length))); }
                if(evt=="file-loaded") loaded=true;
                if(evt=="playback-restart") restarts++;
                if(evt=="client-message") { object[] args=Json.Array(Json.Get(message,"args")); if(args.Length==1) { string command=Json.Text(args[0]); if(command=="cineadapt-fullscreen"||command=="cineadapt-exit-fullscreen") uiAction=command; } }
                if(evt=="client-message") { object[] args=Json.Array(Json.Get(message,"args"));if(args.Length==2&&Json.Text(args[0])=="cineadapt-seek") { double value; if(Double.TryParse(Json.Text(args[1]),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out value)&&new[]{3.0,10,60,300,-3,-10,-60,-300}.Contains(value))seekDelta=Math.Max(-3600,Math.Min(3600,seekDelta+value)); } }
                if(evt=="property-change") {
                    string name=Json.Text(Json.Get(message,"name")); object value=Json.Get(message,"data");
                    properties[name]=value;
                    if(name=="demuxer-cache-state")availableEnd=Math.Max(availableEnd,Json.Number(Json.Get(value,"cache-end"),0));
                    if(name=="time-pos" && Json.Number(value,0)>0.1) seenPlaying=true;
                    if(name=="paused-for-cache") { bool buffering=value is bool && (bool)value; if(buffering && !lastBuffer && seenPlaying) Rebuffers++; lastBuffer=buffering; }
                    if(name=="seeking" && value is bool && !(bool)value && seekClock!=null) { LastSeekMilliseconds=seekClock.Elapsed.TotalMilliseconds; seekClock=null; }
                }
                if(evt=="end-file" && Json.Text(Json.Get(message,"reason"))=="error") failure="The decoder or output rejected playback. Try channel PCM or SDR, then Retry.";
            }
        }
        void DrainLog() {
            try {
                byte[] buffer=new byte[4096]; int total=0,count;
                while(!disposed && (count=process.Output.Read(buffer,0,buffer.Length))>0) { total+=count; lock(gate) { if(logTail.Length<65536) logTail.Append(Encoding.UTF8.GetString(buffer,0,Math.Min(count,65536-logTail.Length))); } if(total>1048576) { Fail("Playback exceeded its diagnostic output budget."); process.Kill(); break; } }
            } catch { }
        }
        void Fail(string message) { lock(gate) { failure=message; foreach(var item in pending.Values) item.TrySetException(new IOException(message)); pending.Clear(); } }
        internal async Task<object> Request(object[] command,int timeout) {
            if(disposed || writer==null) throw new IOException("Playback is closed.");
            int id=Interlocked.Increment(ref nextId); var completion=new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock(gate) { if(pending.Count>=64) throw new IOException("Playback command queue is full."); pending.Add(id,completion); }
            try {
                await commands.WaitAsync();
                try { await writer.WriteLineAsync(Json.Write(new { command=command,request_id=id })); }
                finally { commands.Release(); }
                if(await Task.WhenAny(completion.Task,Task.Delay(timeout))!=completion.Task) throw new TimeoutException("Playback helper did not respond.");
                return await completion.Task;
            } finally { lock(gate) pending.Remove(id); }
        }
        internal Task<object> Set(string property,object value) { return Request(new object[]{"set_property",property,value},3000); }
        internal async Task<object> Get(string property) { object value=await Request(new object[]{"get_property",property},3000); lock(gate) properties[property]=value; return value; }
        internal Task<object> TogglePause() { return Request(new object[]{"cycle","pause"},3000); }
        internal async Task<object> Seek(double seconds,bool absolute) {
            if(Double.IsNaN(seconds)||Double.IsInfinity(seconds)) throw new ArgumentException("Invalid seek");
            if(Container!=null&&Container.Incomplete) { seconds=Math.Max(0,Math.Min(AvailableSeekLimit,absolute ? seconds : Json.Number(Property("time-pos"),0)+seconds));absolute=true; }
            int previous,generation=Interlocked.Increment(ref seekGeneration);
            lock(gate) { seekClock=Stopwatch.StartNew(); previous=restarts; }
            object result=await Request(new object[]{"seek",seconds,absolute ? "absolute+exact" : "relative+exact"},3000);
            var deadline=Stopwatch.StartNew();
            while(!disposed&&generation==seekGeneration&&deadline.ElapsedMilliseconds<5000) { lock(gate) { if(restarts>previous) return result; } await Task.Delay(20); }
            if(!disposed&&generation==seekGeneration) throw new TimeoutException("The seek did not restart playback within five seconds.");
            return result;
        }
        internal async Task<object> SelectAudio(object id) {
            if(!(id is int)) throw new ArgumentException("Invalid audio track identifier.");
            double position=Json.Number(Property("time-pos"),0);
            bool wasPaused=Object.Equals(Property("pause"),true);
            await Set("pause",true); object result=await Set("aid",id);
            await Seek(position,true); await Set("pause",wasPaused);
            var deadline=Stopwatch.StartNew();
            while(deadline.ElapsedMilliseconds<3000) {
                try { if(await Get("audio-params")!=null) return result; } catch(IOException) { }
                await Task.Delay(50);
            }
            throw new IOException("The selected audio track did not initialize. Select another track or Retry.");
        }
        public void Dispose() {
            disposed=true; Fail("Playback closed.");
            if(process!=null) { process.Kill(); process.Dispose(); }
            if(client!=null) client.Dispose();
        }
    }
    internal static class WindowBridge {
        internal static IntPtr Attach(int process,IntPtr parent) {
            IntPtr target=IntPtr.Zero;
            EnumWindows(delegate(IntPtr window,IntPtr unused) { uint pid; GetWindowThreadProcessId(window,out pid); var name=new StringBuilder(64); GetClassName(window,name,name.Capacity); if(pid==(uint)process&&name.ToString()=="mpv") { target=window; return false; } return true; },IntPtr.Zero);
            if(target==IntPtr.Zero) throw new IOException("The isolated renderer did not expose its video surface.");
            // The broker adopts only its own low-integrity child's window. The
            // parser is never granted permission to create children of UI windows.
            SetLastError(0); IntPtr old=SetParent(target,parent); int error=Marshal.GetLastWin32Error();
            if(old==IntPtr.Zero&&error!=0) throw new System.ComponentModel.Win32Exception(error,"Could not attach the isolated video surface.");
            long style=GetWindowLongPtr(target,-16).ToInt64();
            style=(style&~(0x80000000L|0x20000000L|0x00cf0000L))|0x40000000L|0x10000000L;
            SetWindowLongPtr(target,-16,(IntPtr)style); ShowWindow(target,9);
            Rect bounds; GetClientRect(parent,out bounds); Resize(target,bounds.Right,bounds.Bottom); return target;
        }
        internal static void Resize(IntPtr child,int width,int height) { SetWindowPos(child,IntPtr.Zero,0,0,width,height,0x0010|0x0004|0x0020); }
        internal static void Restore(IntPtr child) { ShowWindow(child,9); }
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left,Top,Right,Bottom; }
        delegate bool EnumCallback(IntPtr window,IntPtr parameter);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumCallback callback,IntPtr parameter);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder name,int capacity);
        [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetParent(IntPtr window,IntPtr parent);
        [DllImport("kernel32.dll")] static extern void SetLastError(uint error);
        [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
        [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr window,int index,IntPtr value);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out Rect rect);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window,int command);
    }
    internal sealed class PrivatePipe : IDisposable {
        internal IntPtr Handle;
        internal static PrivatePipe Create(string name) {
            IntPtr descriptor; uint size;
            string sddl="D:P(A;;GA;;;SY)(A;;GA;;;"+WindowsIdentity.GetCurrent().User.Value+")";
            if(!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl,1,out descriptor,out size)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try {
                var security=new Native.SECURITY_ATTRIBUTES { Length=Marshal.SizeOf(typeof(Native.SECURITY_ATTRIBUTES)),Descriptor=descriptor,Inherit=true };
                IntPtr pipe=CreateNamedPipe(@"\\.\pipe\"+name,0x40080003,8,1,65536,65536,2000,ref security);
                if(pipe==new IntPtr(-1)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                return new PrivatePipe { Handle=pipe };
            } finally { LocalFree(descriptor); }
        }
        internal void Connected() {
            if(!ConnectNamedPipe(Handle,IntPtr.Zero) && Marshal.GetLastWin32Error()!=535) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        public void Dispose() { if(Handle!=IntPtr.Zero) { Native.CloseHandle(Handle); Handle=IntPtr.Zero; } }
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text,uint revision,out IntPtr descriptor,out uint size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateNamedPipe(string name,uint mode,uint pipeMode,uint instances,uint output,uint input,uint timeout,ref Native.SECURITY_ATTRIBUTES security);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool ConnectNamedPipe(IntPtr pipe,IntPtr overlapped);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr pointer);
    }
}
