using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace CineAdapt.Windows {
    internal static class ObjectBuild {
        internal static int Run() {
            string logPath = Path.Combine(Runtime.Root, "object-build.log");
            var log = new StringBuilder();
            try {
                var policy = new ObjectBuildPolicy();
                string input = Path.Combine(policy.Root, "build-input.txt");
                File.WriteAllText(input, "CineAdapt offline build");
                string executable = Path.Combine(policy.Root, "toolchain", "bin", "cargo.exe");
                foreach (string command in new[] { "generate-lockfile", "build" }) {
                    var args = new List<string> { command, "--offline", "--manifest-path", Path.Combine(policy.Root, "probe", "Cargo.toml") };
                    if (command == "build") {
                        args.Add("--locked");
                        args.Add("--release");
                        args.Add("--jobs");
                        args.Add("2");
                    }
                    using (var media = SandboxedProcess.OpenMedia(input))
                    using (var process = SandboxedProcess.Start(executable, args, media, IntPtr.Zero, 6L * 1024 * 1024 * 1024, policy)) {
                        var output = Task.Run(delegate {
                            byte[] bytes = new byte[4096];
                            int count, total = 0;
                            while ((count = process.Output.Read(bytes, 0, bytes.Length)) > 0) {
                                total += count;
                                if (total > 8 * 1024 * 1024) {
                                    process.Kill();
                                    throw new IOException("Object build exceeded output limit.");
                                }
                                lock (log)
                                    log.Append(Encoding.UTF8.GetString(bytes, 0, count));
                            }
                        });
                        if (!process.Wait(180000)) {
                            process.Kill();
                            throw new TimeoutException("Offline object build exceeded three minutes.");
                        }
                        output.GetAwaiter().GetResult();
                        if (process.ExitCode != 0)
                            throw new IOException("Offline " + command + " failed (exit " + process.ExitCode.ToString("x8") + ").");
                    }
                }
                log.AppendLine("PASS: Windows object decoder compiled offline in AppContainer.");
                File.WriteAllText(logPath, log.ToString());
                return 0;
            } catch (Exception ex) { log.AppendLine(ex.ToString()); File.WriteAllText(logPath, log.ToString()); return 1; }
        }
    }
}
