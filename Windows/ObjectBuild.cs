using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace CineAdapt.Windows {
    internal sealed class ObjectBuildPolicy {
        internal readonly string Root=Path.Combine(Runtime.Root,"objects");
        internal Dictionary<string,string> Environment() {
            string compiler=Path.Combine(Root,"toolchain","bin"); string microsoft=Path.Combine(Root,"microsoft");
            return new Dictionary<string,string> {
                {"CARGO_HOME",Path.Combine(Root,"cargo-home")},{"CARGO_TARGET_DIR",Path.Combine(Root,"target")},{"CARGO_NET_OFFLINE","true"},
                {"RUSTC",Path.Combine(compiler,"rustc.exe")},{"RUSTDOC",Path.Combine(compiler,"rustdoc.exe")},
                {"CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_LINKER",Path.Combine(microsoft,"bin","link.exe")},
                {"PATH",compiler+";"+Path.Combine(microsoft,"bin")+";"+System.Environment.GetFolderPath(System.Environment.SpecialFolder.System)},
                {"LIB",Path.Combine(microsoft,"vc-lib")+";"+Path.Combine(microsoft,"um-lib")+";"+Path.Combine(microsoft,"ucrt-lib")},
                {"TEMP",Path.Combine(Root,"tmp")},{"TMP",Path.Combine(Root,"tmp")},{"CARGO_BUILD_TARGET","x86_64-pc-windows-msvc"}
            };
        }
    }
    internal static class ObjectBuild {
        internal static int Run() {
            string logPath=Path.Combine(Runtime.Root,"object-build.log"); var log=new StringBuilder();
            try {
                var policy=new ObjectBuildPolicy();
                string input=Path.Combine(policy.Root,"build-input.txt"); File.WriteAllText(input,"CineAdapt offline build");
                string executable=Path.Combine(policy.Root,"toolchain","bin","cargo.exe");
                foreach(string command in new[]{"generate-lockfile","build"}) {
                    var args=new List<string>{command,"--offline","--manifest-path",Path.Combine(policy.Root,"probe","Cargo.toml")};
                    if(command=="build") { args.Add("--locked"); args.Add("--release"); args.Add("--jobs"); args.Add("2"); }
                    using(var media=SandboxedProcess.OpenMedia(input)) using(var process=SandboxedProcess.Start(executable,args,media,IntPtr.Zero,6L*1024*1024*1024,policy)) {
                        var output=Task.Run(delegate {
                            byte[] bytes=new byte[4096]; int count,total=0;
                            while((count=process.Output.Read(bytes,0,bytes.Length))>0) { total+=count; if(total>8*1024*1024) { process.Kill(); throw new IOException("Object build exceeded output limit."); } lock(log) log.Append(Encoding.UTF8.GetString(bytes,0,count)); }
                        });
                        if(!process.Wait(180000)) { process.Kill(); throw new TimeoutException("Offline object build exceeded three minutes."); }
                        output.GetAwaiter().GetResult();
                        if(process.ExitCode!=0) throw new IOException("Offline "+command+" failed (exit "+process.ExitCode.ToString("x8")+").");
                    }
                }
                log.AppendLine("PASS: Windows object decoder compiled offline in AppContainer."); File.WriteAllText(logPath,log.ToString()); return 0;
            } catch(Exception ex) { log.AppendLine(ex.ToString()); File.WriteAllText(logPath,log.ToString()); return 1; }
        }
    }
}
