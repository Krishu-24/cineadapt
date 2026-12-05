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
    // Reads the MKV segment header inside the isolated container probe; never parses in-process.
    internal static class ContainerProbe {
        // The probe stays sandboxed and bounded. Ten seconds covers a USB drive waking from idle and an incomplete file's tail scan;
        // the earlier three seconds timed out on a cold external SSD.
        const int HeaderDeadlineMilliseconds = 10000;
        internal static Task<ContainerEvidence> Read(FileStream input, Func<bool> canceled) {
            return Task.Run(delegate {
                string executable = Path.Combine(Runtime.Root, "container-runtime", "ContainerProbe.exe");
                using (var child = SandboxedProcess.Start(executable, new string[0], input, IntPtr.Zero, 128L * 1024 * 1024)) {
                    var output = Task.Run(delegate {
                        var result = new StringBuilder();
                        using (var reader = new StreamReader(child.Output)) {
                            var bytes = new char[512];
                            int count;
                            while ((count = reader.Read(bytes, 0, bytes.Length)) > 0) {
                                if (result.Length + count > 4096) {
                                    child.Kill();
                                    throw new IOException("Container evidence exceeded its output budget.");
                                }
                                result.Append(bytes, 0, count);
                            }
                        }
                        return result.ToString();
                    });
                    int elapsed = 0;
                    while (!child.Wait(50)) {
                        elapsed += 50;
                        if (canceled() || elapsed >= HeaderDeadlineMilliseconds) {
                            child.Kill();
                            throw new IOException("Container header check canceled or exceeded " + HeaderDeadlineMilliseconds / 1000 + " seconds (the drive may still be waking from idle).");
                        }
                    }
                    if (child.ExitCode != 0)
                        throw new IOException("The isolated container header check failed.");
                    object evidence = Json.Read(output.GetAwaiter().GetResult());
                    return new ContainerEvidence { IndexedSeconds = Json.Number(Json.Get(evidence, "indexedSeconds"), 0), SegmentSizeKnown = Object.Equals(Json.Get(evidence, "segmentSizeKnown"), true), Incomplete = Object.Equals(Json.Get(evidence, "incomplete"), true), FileBytes = (long)Json.Number(Json.Get(evidence, "fileBytes"), 0), DeclaredEnd = (long)Json.Number(Json.Get(evidence, "declaredEnd"), 0) };
                }
            });
        }
    }
}
