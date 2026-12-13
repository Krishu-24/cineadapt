using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace CineAdapt.Windows {
    // Developer tools and checks for the signed runtime lock. The private key never lives in the repository.
    internal static class RuntimeSigning {
        // new-runtime-key <directory>: writes runtime-signing-key.pem (private, current user only) and prints the public key.
        internal static int NewKey(string directory) {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "runtime-signing-key.pem");
            if (File.Exists(path)) { Console(directory, "A signing key already exists there; it was not replaced."); return 1; }
            using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256)) {
                File.WriteAllText(path, key.ExportPkcs8PrivateKeyPem());
                var info = new FileInfo(path); var security = info.GetAccessControl();
                security.SetAccessRuleProtection(true, false);
                foreach (FileSystemAccessRule rule in security.GetAccessRules(true, false, typeof(SecurityIdentifier))) security.RemoveAccessRule(rule);
                security.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.FullControl, AccessControlType.Allow));
                info.SetAccessControl(security);
                File.WriteAllText(Path.Combine(directory, "runtime-public-key.txt"), RuntimeTrust.NewPublicKeyFor(key));
            }
            Console(directory, "Private key written (current user only). Keep it off this machine's shared folders. Public key: runtime-public-key.txt");
            return 0;
        }

        // sign-runtime <private-key.pem>: signs WindowsBuild\runtime-lock.json into runtime-lock.sig.
        internal static int Sign(string privateKeyPath) {
            byte[] lockBytes = File.ReadAllBytes(Path.Combine(Runtime.Root, "runtime-lock.json"));
            using (var key = ECDsa.Create()) {
                key.ImportFromPem(File.ReadAllText(privateKeyPath));
                File.WriteAllText(Path.Combine(Runtime.Root, RuntimeTrust.SignatureFile), RuntimeTrust.Sign(lockBytes, key));
            }
            Console(Runtime.Root, "Signed runtime-lock.json.");
            return 0;
        }

        static void Console(string directory, string message) { File.WriteAllText(Path.Combine(Runtime.Root, "runtime-signing.txt"), message + "\r\n"); }

        internal static void Verify(Action<bool, string> assert) {
            var lockBytes = Encoding.UTF8.GetBytes("{\"files\":[{\"path\":\"mpv.exe\",\"sha256\":\"00\"}]}");
            using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256)) using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP256)) {
                string publicKey = RuntimeTrust.NewPublicKeyFor(key), signature = RuntimeTrust.Sign(lockBytes, key);
                var tampered = (byte[])lockBytes.Clone(); tampered[10] ^= 1;
                assert(RuntimeTrust.Verify(lockBytes, signature, publicKey), "a runtime lock signed by the publisher key verifies");
                assert(!RuntimeTrust.Verify(tampered, signature, publicKey) && !RuntimeTrust.Verify(lockBytes, signature, RuntimeTrust.NewPublicKeyFor(other)) && !RuntimeTrust.Verify(lockBytes, "AAAA", publicKey) && !RuntimeTrust.Verify(lockBytes, signature, "not a key"), "a changed lock, a different key, a malformed signature or a malformed key is rejected");
                // Enforcement through Runtime.Verify against the real lock, with the test key pinned.
                string signaturePath = Path.Combine(Runtime.Root, RuntimeTrust.SignatureFile); string keep = File.Exists(signaturePath) ? File.ReadAllText(signaturePath) : null;
                bool refusedUnsigned = false, refusedForged = false, acceptedSigned = false;
                try {
                    RuntimeTrust.PublisherKeyOverride = publicKey;
                    if (File.Exists(signaturePath)) File.Delete(signaturePath);
                    try { Runtime.Verify("mpv.exe"); } catch (IOException) { refusedUnsigned = true; }
                    File.WriteAllText(signaturePath, RuntimeTrust.Sign(lockBytes, key));
                    try { Runtime.Verify("mpv.exe"); } catch (IOException) { refusedForged = true; }
                    File.WriteAllText(signaturePath, RuntimeTrust.Sign(File.ReadAllBytes(Path.Combine(Runtime.Root, "runtime-lock.json")), key));
                    acceptedSigned = Runtime.Verify("mpv.exe").EndsWith("mpv.exe", StringComparison.OrdinalIgnoreCase);
                } finally {
                    RuntimeTrust.PublisherKeyOverride = null;
                    if (keep != null) File.WriteAllText(signaturePath, keep); else if (File.Exists(signaturePath)) File.Delete(signaturePath);
                }
                assert(refusedUnsigned && refusedForged && acceptedSigned, "with a publisher key pinned, an unsigned or wrongly signed runtime lock is refused and a correctly signed one is accepted");
            }
            string temp = Path.Combine(Path.GetTempPath(), "cineadapt-acl-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try { assert(RuntimeTrust.WritableByStandardUsers(temp) && RuntimeTrust.Describe(Runtime.Root).Contains("lock signature"), "a user-writable folder is reported as writable and the runtime trust line renders"); }
            finally { Directory.Delete(temp, true); }
        }
    }
}
