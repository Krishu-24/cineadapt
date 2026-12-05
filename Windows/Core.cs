using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace CineAdapt.Windows {
    internal static class Json {
        internal static string Write(object value) { return new JavaScriptSerializer { MaxJsonLength=2097152, RecursionLimit=48 }.Serialize(value); }
        internal static object Read(string value) { return new JavaScriptSerializer { MaxJsonLength=2097152, RecursionLimit=48 }.DeserializeObject(value); }
        internal static object Get(object value, string key) { var map=value as Dictionary<string,object>; object item; return map != null && map.TryGetValue(key,out item) ? item : null; }
        internal static string Text(object value) { return value == null ? "Unavailable" : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture); }
        internal static double Number(object value, double fallback) { double result; return value != null && Double.TryParse(Text(value),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out result) && !Double.IsNaN(result) && !Double.IsInfinity(result) ? result : fallback; }
        internal static object[] Array(object value) { return value as object[] ?? new object[0]; }
    }
    internal static class Runtime {
        internal static readonly string Root=AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        // Verified files stay open for the life of the process with writes, renames and deletes
        // denied. Verification therefore cannot be undone between the hash and the launch, and
        // each file is hashed once per process rather than on every helper start.
        static readonly Dictionary<string,FileStream> held=new Dictionary<string,FileStream>(StringComparer.OrdinalIgnoreCase);
        static readonly object holdGate=new object();
        static FileStream Hold(string path,string expectedSha256) {
            lock(holdGate) {
                FileStream stream;
                if(held.TryGetValue(path,out stream)) return stream;
                stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.SequentialScan);
                try {
                    if(expectedSha256!=null) {
                        using(var hash=SHA256.Create()) {
                            string actual=BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
                            if(actual!=expectedSha256) throw new IOException("A playback component changed. Recreate the pinned runtime.");
                        }
                        stream.Position=0;
                    }
                } catch { stream.Dispose(); throw; }
                held[path]=stream; return stream;
            }
        }
        internal static int HeldFiles { get { lock(holdGate) return held.Count; } }
        internal static string Verify(string executable) {
            string directory=Path.Combine(Root,"runtime");
            string lockPath=Path.Combine(Root,"runtime-lock.json");
            if (!File.Exists(lockPath)) throw new IOException("Playback components are missing. Run Windows/setup-runtime.ps1 -Approved after approving the download.");
            string lockText;
            lock(holdGate) { var lockStream=Hold(lockPath,null); lockStream.Position=0; using(var reader=new StreamReader(lockStream,new UTF8Encoding(false),true,4096,true)) lockText=reader.ReadToEnd(); lockStream.Position=0; }
            var files=Json.Array(Json.Get(Json.Read(lockText),"files"));
            if (files.Length == 0 || files.Length > 128) throw new IOException("Invalid runtime lock.");
            var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object file in files) {
                string relative=Json.Text(Json.Get(file,"path")); string path=Path.GetFullPath(Path.Combine(directory,relative));
                if (!path.StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid runtime path.");
                Hold(path,Json.Text(Json.Get(file,"sha256")));
                allowed.Add(path);
            }
            foreach(string file in Directory.EnumerateFiles(directory,"*",SearchOption.AllDirectories)) {
                string ext=Path.GetExtension(file);
                if ((ext.Equals(".exe",StringComparison.OrdinalIgnoreCase) || ext.Equals(".dll",StringComparison.OrdinalIgnoreCase)) && !allowed.Contains(file)) throw new IOException("Unreviewed executable in runtime directory.");
            }
            string result=Path.Combine(directory,executable);
            if (!allowed.Contains(result)) throw new IOException("Requested component is not pinned.");
            return result;
        }
    }
    internal sealed class Movie {
        internal string Path; internal string Name; internal long Bytes;
        public override string ToString() { return Name; }
    }
    internal static class Library {
        internal static List<Movie> Scan(string folder) {
            string full=Path.GetFullPath(folder);
            if (full.StartsWith(@"\\") || (File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0) throw new IOException("Choose a local folder, not a link or network share.");
            var result=new List<Movie>(); int entries=0;
            foreach(string path in Directory.EnumerateFiles(full,"*",SearchOption.TopDirectoryOnly)) {
                if (++entries > 50000) break;
                var file=new FileInfo(path);
                if ((file.Attributes&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint))!=0 || !file.Extension.Equals(".mkv",StringComparison.OrdinalIgnoreCase)) continue;
                if (result.Count==5000) break;
                result.Add(new Movie { Path=file.FullName,Name=System.IO.Path.GetFileNameWithoutExtension(file.Name),Bytes=file.Length });
            }
            return result.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }
    internal enum PictureMode { Automatic, Hdr10Base, Sdr }
    internal enum SoundMode { Automatic, Pcm, Bitstream }
    internal sealed class PlaybackPlan {
        internal PictureMode Picture; internal SoundMode Sound;
        internal string[] BitstreamCodecs=new string[0];
        internal string Reason;
        internal bool HdrAvailable;
        internal bool Verified { get { return false; } }
    }
    internal static class Optimizer {
        internal static PlaybackPlan Decide(PictureMode picture,SoundMode sound,AudioSnapshot audio) { return Decide(picture,sound,audio,null); }
        internal static PlaybackPlan Decide(PictureMode picture,SoundMode sound,AudioSnapshot audio,DisplaySnapshot display) {
            bool digital=audio != null && audio.DigitalDisplay;
            string[] codecs=audio == null ? new string[0] : audio.Encoded.ToArray();
            bool eligible=digital && codecs.Length>0;
            var plan=new PlaybackPlan { Picture=picture, Sound=sound, HdrAvailable=display!=null&&display.Hdr&&display.Error==null, BitstreamCodecs=(sound!=SoundMode.Pcm && eligible) ? codecs : new string[0] };
            plan.Reason=plan.BitstreamCodecs.Length>0 ? "Driver accepted encoded-format queries. Request unchanged bitstream; receiver confirmation is unavailable." : "Decode to channel PCM; WASAPI negotiates the active output. Object presentation is not preserved by channel PCM.";
            if(sound==SoundMode.Bitstream && !eligible) plan.Reason="Bitstream unavailable on the measured route; using channel PCM. A receiver or encoded-format advertisement has not been confirmed.";
            return plan;
        }
    }
    internal static class ResourceBudget {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] internal struct Memory { public uint Size,Load; public ulong Physical,Available,Page,AvailablePage,Virtual,AvailableVirtual,Extended; }
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory memory);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct PowerStatus { public byte AC,Battery,Percent,EnergySaver;public uint Remaining,Full; }
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStatus power);
        internal static bool EnergySaver { get { PowerStatus power;return GetSystemPowerStatus(out power)&&power.EnergySaver==1; } }
        internal static ulong AvailableMemory() { var memory=new Memory { Size=(uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Memory)) }; return GlobalMemoryStatusEx(ref memory) ? memory.Available : 2UL*1024*1024*1024; }
        internal static long ProcessLimit { get { return (long)Math.Max(1024UL*1024*1024,Math.Min(8UL*1024*1024*1024,AvailableMemory()/2)); } }
        internal static int CacheMiB { get { return EnergySaver||AvailableMemory()<4UL*1024*1024*1024 ? 128 : 512; } }
        internal static string Summary { get { return (EnergySaver ? "Energy Saver · reduced read-ahead" : "Adaptive read-ahead")+" · "+CacheMiB+" MiB cache cap · "+System.Environment.ProcessorCount+" logical CPUs"; } }
    }
}
