using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CineAdapt.Core;

namespace CineAdapt.Windows {
    // Runs the TrueHD object decoder in the AppContainer helper and returns validated blocks.
    // The untrusted stream is parsed only inside the helper; this side receives fixed-size records and
    // re-validates every field before the renderer sees it. A raw TrueHD/MLP file (up to 2 MiB) goes in via
    // the descriptor-only handle; there is no container demux on Windows yet, so this is not wired into playback.
    internal static class ObjectDecode {
        const int OutputLimit = 64 * 1024 * 1024;

        internal static List<ObjectBlock> Blocks(string rawTrueHdPath, int deadlineMs) {
            string probe = Path.Combine(Runtime.Root, "object-runtime", "ObjectDecoderProbe.exe");
            using (var input = SandboxedProcess.OpenMedia(rawTrueHdPath))
            using (var child = SandboxedProcess.Start(probe, new[] { "--blocks" }, input, IntPtr.Zero, 512L * 1024 * 1024)) {
                var collected = Task.Run(() => {
                    var memory = new MemoryStream();
                    var buffer = new byte[65536]; int n;
                    while ((n = child.Output.Read(buffer, 0, buffer.Length)) > 0) {
                        if (memory.Length + n > OutputLimit) { child.Kill(); throw new IOException("Object decoder output exceeded its cap."); }
                        memory.Write(buffer, 0, n);
                    }
                    return memory;
                });
                if (!child.Wait(deadlineMs)) { child.Kill(); throw new TimeoutException("Object decoder exceeded its deadline."); }
                var bytes = collected.GetAwaiter().GetResult();
                if (child.ExitCode != 0) throw new InvalidDataException("Object decoder rejected the stream (exit " + child.ExitCode + ").");
                return ObjectBlocks.Parse(bytes.GetBuffer(), (int)bytes.Length);
            }
        }
    }
}
