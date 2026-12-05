using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace CineAdapt.Windows {
    internal sealed class ContainerEvidence {
        internal bool SegmentSizeKnown,Incomplete;internal long FileBytes,DeclaredEnd; internal double IndexedSeconds;
        internal string Summary { get { return Incomplete ? "Incomplete MKV: declared segment extends beyond the available file. Seeking is limited to observed media." : SegmentSizeKnown ? "Declared MKV segment fits the file; frame completeness remains unverified." : "Container completeness unknown (no bounded segment size)."; } }
        internal static Task<ContainerEvidence> Read(FileStream input,Func<bool> canceled) {
            return Task.Run(delegate {
                string executable=Path.Combine(Runtime.Root,"container-runtime","ContainerProbe.exe");
                using(var child=SandboxedProcess.Start(executable,new string[0],input,IntPtr.Zero,128L*1024*1024)) {
                    var output=Task.Run(delegate { var result=new StringBuilder();using(var reader=new StreamReader(child.Output)) { var bytes=new char[512];int count;while((count=reader.Read(bytes,0,bytes.Length))>0) { if(result.Length+count>4096) { child.Kill();throw new IOException("Container evidence exceeded its output budget."); }result.Append(bytes,0,count); } }return result.ToString(); });
                    int elapsed=0;while(!child.Wait(50)) { elapsed+=50;if(canceled()||elapsed>=3000) { child.Kill();throw new IOException("Container header check canceled or exceeded three seconds."); } }
                    if(child.ExitCode!=0)throw new IOException("The isolated container header check failed.");
                    object evidence=Json.Read(output.GetAwaiter().GetResult());
                    return new ContainerEvidence { IndexedSeconds=Json.Number(Json.Get(evidence,"indexedSeconds"),0),SegmentSizeKnown=Object.Equals(Json.Get(evidence,"segmentSizeKnown"),true),Incomplete=Object.Equals(Json.Get(evidence,"incomplete"),true),FileBytes=(long)Json.Number(Json.Get(evidence,"fileBytes"),0),DeclaredEnd=(long)Json.Number(Json.Get(evidence,"declaredEnd"),0) };
                }
            });
        }
    }
}
