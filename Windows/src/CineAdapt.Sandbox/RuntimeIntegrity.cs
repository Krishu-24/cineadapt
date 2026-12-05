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
using System.Security.Cryptography;

namespace CineAdapt.Windows {
    internal static class Runtime {
        internal static readonly string Root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        // Verified files stay open for the life of the process with writes, renames and deletes
        // denied. Verification therefore cannot be undone between the hash and the launch, and
        // each file is hashed once per process rather than on every helper start.
        static readonly Dictionary<string, FileStream> held = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
        static readonly object holdGate = new object();
        static FileStream Hold(string path, string expectedSha256) {
            lock (holdGate) {
                FileStream stream;
                if (held.TryGetValue(path, out stream))
                    return stream;
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
                try {
                    if (expectedSha256 != null) {
                        using (var hash = SHA256.Create()) {
                            string actual = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                            if (actual != expectedSha256)
                                throw new IOException("A playback component changed. Recreate the pinned runtime.");
                        }
                        stream.Position = 0;
                    }
                } catch { stream.Dispose(); throw; }
                held[path] = stream;
                return stream;
            }
        }
        internal static int HeldFiles {
            get {
                lock (holdGate)
                    return held.Count;
            }
        }
        internal static string Verify(string executable) {
            string directory = Path.Combine(Root, "runtime");
            string lockPath = Path.Combine(Root, "runtime-lock.json");
            if (!File.Exists(lockPath))
                throw new IOException("Playback components are missing. Run Windows/setup-runtime.ps1 -Approved after approving the download.");
            string lockText; byte[] lockBytes;
            lock (holdGate) {
                var lockStream = Hold(lockPath, null);
                lockStream.Position = 0;
                if (lockStream.Length > 1048576) throw new IOException("Invalid runtime lock.");
                lockBytes = new byte[lockStream.Length];
                int read = 0; while (read < lockBytes.Length) { int n = lockStream.Read(lockBytes, read, lockBytes.Length - read); if (n <= 0) break; read += n; }
                lockStream.Position = 0;
                lockText = new UTF8Encoding(false, true).GetString(lockBytes);
            }
            // The bytes that were verified are the bytes that are parsed and the file is held open from here on.
            RuntimeTrust.Require(Root, lockBytes);
            var files = Json.Array(Json.Get(Json.Read(lockText), "files"));
            if (files.Length == 0 || files.Length > 128)
                throw new IOException("Invalid runtime lock.");
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object file in files) {
                string relative = Json.Text(Json.Get(file, "path"));
                string path = Path.GetFullPath(Path.Combine(directory, relative));
                if (!path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Invalid runtime path.");
                Hold(path, Json.Text(Json.Get(file, "sha256")));
                allowed.Add(path);
            }
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)) {
                string ext = Path.GetExtension(file);
                if ((ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)) && !allowed.Contains(file))
                    throw new IOException("Unreviewed executable in runtime directory.");
            }
            string result = Path.Combine(directory, executable);
            if (!allowed.Contains(result))
                throw new IOException("Requested component is not pinned.");
            return result;
        }
    }
}
