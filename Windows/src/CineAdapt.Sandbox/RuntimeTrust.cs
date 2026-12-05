using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace CineAdapt.Windows {
    // Optional publisher signature over runtime-lock.json, and an honest report of who can change the runtime.
    //
    // The lock lists the SHA-256 of every pinned executable. On its own it only detects change after it was
    // written: anyone who can write the runtime folder can rewrite the lock too. A signature closes that
    // only if (a) the matching public key is pinned into this build (RuntimePublicKey metadata, empty in
    // development builds) and (b) the private key is kept off this machine. A user-writable install folder
    // still lets same-user malware replace the app itself, so signing is necessary, not sufficient;
    // an admin-only install location is the other half and is a packaging step that is not done here.
    internal static class RuntimeTrust {
        internal const string SignatureFile = "runtime-lock.sig";
        // Tests may substitute a key; null means "use the one pinned at build time".
        internal static string PublisherKeyOverride;

        internal static string PinnedPublicKey {
            get {
                if (PublisherKeyOverride != null) return PublisherKeyOverride;
                foreach (var attribute in typeof(RuntimeTrust).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
                    if (attribute.Key == "CineAdapt.RuntimePublicKey") return attribute.Value ?? "";
                return "";
            }
        }
        internal static bool Enforced { get { return PinnedPublicKey.Length > 0; } }

        // ECDSA P-256 over SHA-256; the signature is IEEE P1363 (r || s), 64 bytes, stored base64.
        internal static string Sign(byte[] lockBytes, ECDsa privateKey) {
            return Convert.ToBase64String(privateKey.SignData(lockBytes, HashAlgorithmName.SHA256));
        }

        internal static bool Verify(byte[] lockBytes, string signatureBase64, string publicKeyBase64) {
            try {
                byte[] signature = Convert.FromBase64String((signatureBase64 ?? "").Trim());
                if (signature.Length != 64) return false;
                using (var key = ECDsa.Create()) {
                    key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
                    if (key.KeySize != 256) return false;
                    return key.VerifyData(lockBytes, signature, HashAlgorithmName.SHA256);
                }
            } catch (Exception) { return false; }
        }

        // Called by Runtime.Verify with the lock bytes it is holding open. A no-op in development builds.
        internal static void Require(string runtimeRoot, byte[] lockBytes) {
            string key = PinnedPublicKey;
            if (key.Length == 0) return;
            string path = Path.Combine(runtimeRoot, SignatureFile);
            if (!File.Exists(path)) throw new IOException("The runtime lock is not signed by the pinned publisher key. Playback components are not trusted.");
            if (new FileInfo(path).Length > 4096) throw new IOException("Invalid runtime lock signature.");
            if (!Verify(lockBytes, File.ReadAllText(path), key)) throw new IOException("The runtime lock signature does not match the pinned publisher key. Playback components are not trusted.");
        }

        internal static string NewPublicKeyFor(ECDsa key) { return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()); }

        // True when the current account or a broad group (Users, Authenticated Users, Everyone) has an inherited or
        // explicit allow that lets it change, add or delete entries. Deny rules are not evaluated, so this can overstate.
        internal static bool WritableByStandardUsers(string path) {
            FileSystemSecurity acl = Directory.Exists(path) ? (FileSystemSecurity)new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
            var broad = new[] { new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), new SecurityIdentifier(WellKnownSidType.WorldSid, null) };
            var current = WindowsIdentity.GetCurrent().User;
            const FileSystemRights change = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier))) {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                var sid = (SecurityIdentifier)rule.IdentityReference;
                if ((broad.Contains(sid) || sid.Equals(current)) && (rule.FileSystemRights & change) != 0) return true;
            }
            return false;
        }

        // One line for diagnostics and the checks report.
        internal static string Describe(string runtimeRoot) {
            string state;
            try { state = WritableByStandardUsers(runtimeRoot) || WritableByStandardUsers(Path.Combine(runtimeRoot, "runtime")) ? "writable by the current user or a broad group (a change by same-user code is possible)" : "not writable by standard users"; }
            catch (Exception) { state = "writability not readable"; }
            return "Runtime folder: " + state + " · lock signature: " + (Enforced ? "required (publisher key pinned)" : "not enforced (development build, no key pinned)");
        }
    }
}
