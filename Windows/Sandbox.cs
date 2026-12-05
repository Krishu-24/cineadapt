using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CineAdapt.Windows {
    // Media parsers never receive a filesystem grant. Only the selected read-only
    // file handle, private IPC handle and bounded diagnostic pipe are inherited.
    internal sealed class SandboxedProcess : IDisposable {
        internal const string ContainerName = "CineAdapt.Windows.Playback.v1";
        internal static Action<string> Trace { get; set; }
        // PROCESS_CREATION_MITIGATION_POLICY_*: DEP, SEHOP, heap termination, bottom-up and
        // high-entropy ASLR, strict handle checks, extension points off, CFG, no remote or
        // low-integrity image loads.
        internal const ulong HelperMitigations = 0x1UL | 0x4UL | (1UL << 12) | (1UL << 16) | (1UL << 20) | (1UL << 24) | (1UL << 32) | (1UL << 40) | (1UL << 52) | (1UL << 56);
        // JOB_OBJECT_UILIMIT_*: HANDLES (no USER handles of processes outside the job),
        // READ/WRITECLIPBOARD, SYSTEMPARAMETERS, DISPLAYSETTINGS, GLOBALATOMS, DESKTOP,
        // EXITWINDOWS. HANDLES is safe because the video window shares no window tree with
        // the broker.
        internal const uint HelperUiRestrictions = 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x20 | 0x40 | 0x80;
        internal void Suspend() { if (process != IntPtr.Zero) Native.NtSuspendProcess(process); }
        static void Mark(string stage) { if(Trace!=null) Trace(stage); }
        IntPtr process, job;
        internal FileStream Output;
        internal int Id;
        internal bool HasExited { get { return process == IntPtr.Zero || Native.WaitForSingleObject(process, 0) == 0; } }
        internal int ExitCode { get { uint code; return process != IntPtr.Zero && Native.GetExitCodeProcess(process, out code) ? (int)code : -1; } }
        internal bool Wait(int ms) { return process == IntPtr.Zero || Native.WaitForSingleObject(process, (uint)ms) == 0; }
        internal void Kill() { if (job != IntPtr.Zero) Native.TerminateJobObject(job, 1); }

        internal static string Quote(string argument) {
            if (argument == null || argument.IndexOf('\0') >= 0) throw new ArgumentException("Invalid process argument");
            var value = new StringBuilder("\""); int slashes = 0;
            foreach (char c in argument) {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') value.Append('\\', slashes * 2 + 1);
                else value.Append('\\', slashes);
                value.Append(c); slashes = 0;
            }
            return value.Append('\\', slashes * 2).Append('"').ToString();
        }

        internal static FileStream OpenMedia(string path) {
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\") || full.IndexOf(':', 2) >= 0 || !Path.IsPathRooted(full)) throw new IOException("Select a local regular movie file.");
            var drive = new DriveInfo(Path.GetPathRoot(full));
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) throw new IOException("Network and virtual media sources are disabled.");
            if ((File.GetAttributes(full) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw new IOException("Select a regular file, not a link.");
            var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
            try {
                Mark("Create container profile");
                var final = new StringBuilder(32768);
                uint count = Native.GetFinalPathNameByHandle(stream.SafeFileHandle, final, final.Capacity, 0);
                if (count == 0 || count >= final.Capacity) throw new IOException("Cannot verify selected file.");
                string actual = final.ToString();
                if (actual.StartsWith(@"\\?\")) actual = actual.Substring(4);
                if (!String.Equals(full, actual, StringComparison.OrdinalIgnoreCase)) throw new IOException("Linked paths are not admitted.");
                if (stream.Length == 0) throw new IOException("The selected file is empty.");
                return stream;
            } catch { stream.Dispose(); throw; }
        }

        internal static SandboxedProcess Start(string executable, IList<string> arguments, FileStream media, IntPtr ipc, long memoryLimit,ObjectBuildPolicy build=null) {
            var result = new SandboxedProcess();
            IntPtr sid = IntPtr.Zero, attrs = IntPtr.Zero, caps = IntPtr.Zero, handles = IntPtr.Zero, env = IntPtr.Zero;
            IntPtr input = IntPtr.Zero, outputRead = IntPtr.Zero, outputWrite = IntPtr.Zero;
            bool initialized = false;
            Native.PROCESS_INFORMATION pi = new Native.PROCESS_INFORMATION();
            try {
                string container=ContainerName+(build==null ? "" : ".Build");
                int hr = Native.CreateAppContainerProfile(container,"CineAdapt isolated helper","Local helper without network capabilities",IntPtr.Zero,0,out sid);
                if (hr == unchecked((int)0x800700b7)) hr = Native.DeriveAppContainerSidFromAppContainerName(container, out sid);
                if (hr != 0) throw new IOException("Cannot create playback AppContainer profile (HRESULT "+hr.ToString("x8")+").");
                Mark("Grant runtime read/execute"); GrantRuntime(Path.GetDirectoryName(executable), new SecurityIdentifier(sid));
                if(build!=null) {
                    if(!String.Equals(Path.GetFullPath(build.Root),Path.Combine(Runtime.Root,"objects"),StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid isolated build workspace.");
                    GrantDirectory(build.Root,new SecurityIdentifier(sid),FileSystemRights.ReadAndExecute);
                    foreach(string name in new[]{"target","tmp","cargo-home","probe"}) GrantDirectory(Path.Combine(build.Root,name),new SecurityIdentifier(sid),FileSystemRights.Modify);
                }
                var security = new Native.SECURITY_ATTRIBUTES { Length = Marshal.SizeOf(typeof(Native.SECURITY_ATTRIBUTES)), Inherit = true };
                Check(Native.CreatePipe(out outputRead, out outputWrite, ref security, 65536));
                Check(Native.SetHandleInformation(outputRead, 1, 0));
                Mark("Duplicate selected handle");
                IntPtr current = Native.GetCurrentProcess();
                // Only duplicate the selected file handle; do not inherit any other UI handle.
                Check(Native.DuplicateHandle(current, media.SafeFileHandle.DangerousGetHandle(), current, out input, 0, true, 2));
                var inherited = new List<IntPtr> { input, outputWrite };
                if (ipc != IntPtr.Zero) inherited.Add(ipc);
                handles = Marshal.AllocHGlobal(inherited.Count * IntPtr.Size);
                Marshal.Copy(inherited.ToArray(), 0, handles, inherited.Count);
                IntPtr size = IntPtr.Zero;
                Native.InitializeProcThreadAttributeList(IntPtr.Zero, 4, 0, ref size);
                attrs = Marshal.AllocHGlobal(size);
                Check(Native.InitializeProcThreadAttributeList(attrs, 4, 0, ref size)); initialized = true;
                Mark("Set process attributes");
                var capabilities = new Native.SECURITY_CAPABILITIES { AppContainerSid = sid };
                caps = Marshal.AllocHGlobal(Marshal.SizeOf(capabilities)); Marshal.StructureToPtr(capabilities, caps, false);
                Check(Native.UpdateProcThreadAttribute(attrs, 0, (IntPtr)0x20009, caps, (IntPtr)Marshal.SizeOf(capabilities), IntPtr.Zero, IntPtr.Zero));
                Check(Native.UpdateProcThreadAttribute(attrs, 0, (IntPtr)0x20002, handles, (IntPtr)(inherited.Count * IntPtr.Size), IntPtr.Zero, IntPtr.Zero));
                IntPtr childPolicy = Marshal.AllocHGlobal(4);
                IntPtr mitigation = Marshal.AllocHGlobal(8);
                try {
                    Marshal.WriteInt32(childPolicy, 1); // PROCESS_CREATION_CHILD_PROCESS_RESTRICTED
                    if(build==null) {
                        Check(Native.UpdateProcThreadAttribute(attrs, 0, (IntPtr)0x2000e, childPolicy, (IntPtr)4, IntPtr.Zero, IntPtr.Zero));
                        // Exploit-mitigation baseline for parser/renderer helpers. Dynamic-code
                        // prohibition, Win32k lockdown and signature-only loading are excluded
                        // because GPU drivers and the window surface need them.
                        Marshal.WriteInt64(mitigation, unchecked((long)HelperMitigations));
                        Check(Native.UpdateProcThreadAttribute(attrs, 0, (IntPtr)0x20007, mitigation, (IntPtr)8, IntPtr.Zero, IntPtr.Zero));
                    }
                    var startup = new Native.STARTUPINFOEX();
                    startup.Startup.cb = Marshal.SizeOf(startup); startup.Startup.flags = 0x100;
                    startup.Startup.stdin = input; startup.Startup.stdout = outputWrite; startup.Startup.stderr = outputWrite;
                    startup.Attributes = attrs;
                    // No secrets, inherited config directories or user PATH in helper environment.
                    string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                    var variables=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    foreach(string key in new[]{"SystemRoot","SystemDrive","WINDIR","USERPROFILE","APPDATA","LOCALAPPDATA","TEMP","TMP","ProgramData","ProgramFiles","ProgramFiles(x86)"}) { string value=Environment.GetEnvironmentVariable(key); if(value!=null) variables[key]=value; }
                    variables["PATH"]=windows+"\\System32";
                    if(build!=null) foreach(var variable in build.Environment()) variables[variable.Key]=variable.Value;
                    string environment=String.Join("\0",variables.Select(pair=>pair.Key+"="+pair.Value))+"\0\0";
                    env = Marshal.StringToHGlobalUni(environment);
                    var command = new StringBuilder(Quote(executable) + " " + String.Join(" ", arguments.Select(Quote)));
                    Mark("Create suspended process");
                    if(!Native.CreateProcess(executable, command, IntPtr.Zero, IntPtr.Zero, true, 0x00080000 | 0x00000400 | 0x08000000 | 0x00000004, env, Path.GetDirectoryName(executable), ref startup, out pi)) throw new Win32Exception(Marshal.GetLastWin32Error(),"AppContainer process creation failed (Win32 "+Marshal.GetLastWin32Error()+").");
                } finally { Marshal.FreeHGlobal(childPolicy); Marshal.FreeHGlobal(mitigation); }
                result.process = pi.Process; result.Id = (int)pi.ProcessId;
                Mark("Create job");
                result.job = Native.CreateJobObject(IntPtr.Zero, null); Check(result.job != IntPtr.Zero);
                var limits = new Native.JOB_EXTENDED_LIMIT();
                limits.Basic.Flags = 0x2000 | 0x8 | 0x200; // kill-on-close, one process, job memory
                limits.Basic.ActiveProcessLimit = build==null ? 1U : 16U;
                limits.JobMemoryLimit = (UIntPtr)(ulong)memoryLimit;
                IntPtr limitPointer = Marshal.AllocHGlobal(Marshal.SizeOf(limits));
                try { Marshal.StructureToPtr(limits, limitPointer, false); Check(Native.SetInformationJobObject(result.job, 9, limitPointer, (uint)Marshal.SizeOf(limits))); }
                finally { Marshal.FreeHGlobal(limitPointer); }
                if(build==null) {
                    // JobObjectBasicUIRestrictions: no clipboard, system parameters, display
                    // settings, global atoms, desktop switching or logoff/shutdown.
                    IntPtr ui = Marshal.AllocHGlobal(4);
                    try { Marshal.WriteInt32(ui, (int)HelperUiRestrictions); Check(Native.SetInformationJobObject(result.job, 4, ui, 4)); }
                    finally { Marshal.FreeHGlobal(ui); }
                }
                Check(Native.AssignProcessToJobObject(result.job, pi.Process));
                Mark("Resume process");
                if (Native.ResumeThread(pi.Thread) == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error(),"Cannot resume isolated helper.");
                result.Output = new FileStream(new SafeFileHandle(outputRead, true), FileAccess.Read, 4096, false); outputRead = IntPtr.Zero;
                Mark("Helper ready");
                return result;
            } catch { if (pi.Process != IntPtr.Zero) Native.TerminateProcess(pi.Process, 1); result.Dispose(); throw; }
            finally {
                Mark("Cleanup thread/parent handles");
                if (pi.Thread != IntPtr.Zero) Native.CloseHandle(pi.Thread);
                if (input != IntPtr.Zero) Native.CloseHandle(input);
                if (outputRead != IntPtr.Zero) Native.CloseHandle(outputRead);
                if (outputWrite != IntPtr.Zero) Native.CloseHandle(outputWrite);
                Mark("Cleanup attribute list"); if (initialized) Native.DeleteProcThreadAttributeList(attrs);
                if (attrs != IntPtr.Zero) Marshal.FreeHGlobal(attrs);
                if (caps != IntPtr.Zero) Marshal.FreeHGlobal(caps);
                if (handles != IntPtr.Zero) Marshal.FreeHGlobal(handles);
                if (env != IntPtr.Zero) Marshal.FreeHGlobal(env);
                Mark("Cleanup SID"); if (sid != IntPtr.Zero) Native.FreeSid(sid); Mark("Launch cleanup complete");
            }
        }

        static readonly object aclGate = new object();
        static void GrantRuntime(string directory, SecurityIdentifier sid) {
            GrantDirectory(directory,sid,FileSystemRights.ReadAndExecute);
        }
        static void GrantDirectory(string directory, SecurityIdentifier sid,FileSystemRights rights) {
            // This grant applies only to project-local trusted runtime binaries,
            // never to media or the user's directories. No container capabilities.
            // The ACL is rewritten only when the exact grant is missing.
            lock (aclGate) {
                var info = new DirectoryInfo(directory); var acl = info.GetAccessControl();
                foreach (FileSystemAccessRule existing in acl.GetAccessRules(true, false, typeof(SecurityIdentifier)))
                    if (existing.IdentityReference.Equals(sid) && existing.AccessControlType == AccessControlType.Allow && (existing.FileSystemRights & rights) == rights
                        && existing.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)) return;
                var rule = new FileSystemAccessRule(sid, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow);
                acl.SetAccessRule(rule); info.SetAccessControl(acl);
            }
        }
        internal static readonly string[] ContainerNames = { ContainerName, ContainerName + ".Build" };
        // Reverses every grant this class makes: removes the helper AppContainers' ACEs from
        // the project-local runtime directories and deletes the container profiles.
        // Returns the number of directories whose ACLs were changed.
        internal static int RevokeGrants(string root) {
            int changed = 0;
            foreach (string name in ContainerNames) {
                IntPtr raw;
                if (Native.DeriveAppContainerSidFromAppContainerName(name, out raw) != 0) continue;
                SecurityIdentifier sid;
                try { sid = new SecurityIdentifier(raw); } finally { Native.FreeSid(raw); }
                var directories = new List<string>();
                foreach (string top in new[] { "runtime", "container-runtime", "probe-runtime", "object-runtime", "objects" }) {
                    string path = Path.Combine(root, top);
                    if (!Directory.Exists(path)) continue;
                    directories.Add(path);
                    if (top == "objects") foreach (string child in new[] { "target", "tmp", "cargo-home", "probe" }) { string sub = Path.Combine(path, child); if (Directory.Exists(sub)) directories.Add(sub); }
                }
                lock (aclGate) {
                    foreach (string directory in directories) {
                        var info = new DirectoryInfo(directory); var acl = info.GetAccessControl();
                        bool present = false;
                        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, false, typeof(SecurityIdentifier))) if (rule.IdentityReference.Equals(sid)) present = true;
                        if (!present) continue;
                        acl.PurgeAccessRules(sid); info.SetAccessControl(acl); changed++;
                    }
                }
                Native.DeleteAppContainerProfile(name);
            }
            return changed;
        }
        // True when any of the given directories still carries an ACE for a helper AppContainer.
        internal static bool HasGrants(string root) {
            foreach (string name in ContainerNames) {
                IntPtr raw;
                if (Native.DeriveAppContainerSidFromAppContainerName(name, out raw) != 0) continue;
                SecurityIdentifier sid;
                try { sid = new SecurityIdentifier(raw); } finally { Native.FreeSid(raw); }
                foreach (string top in new[] { "runtime", "container-runtime", "probe-runtime", "object-runtime" }) {
                    string path = Path.Combine(root, top); if (!Directory.Exists(path)) continue;
                    foreach (FileSystemAccessRule rule in new DirectoryInfo(path).GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier))) if (rule.IdentityReference.Equals(sid)) return true;
                }
            }
            return false;
        }
        static void Check(bool value,[System.Runtime.CompilerServices.CallerLineNumber] int line=0) { if (!value) { int error=Marshal.GetLastWin32Error(); throw new Win32Exception(error,"Sandbox native call failed at line "+line+" (Win32 "+error+")."); } }
        public void Dispose() {
            if (job != IntPtr.Zero) { Native.CloseHandle(job); job = IntPtr.Zero; }
            if (process != IntPtr.Zero) { Native.CloseHandle(process); process = IntPtr.Zero; }
            if (Output != null) { Output.Dispose(); Output = null; }
        }
    }

    internal static class Native {
        [DllImport("kernel32.dll")] internal static extern uint SetErrorMode(uint mode);
        [DllImport("kernel32.dll")] internal static extern int WerSetFlags(uint flags);
        [DllImport("ntdll.dll")] internal static extern int NtSuspendProcess(IntPtr process);
        [StructLayout(LayoutKind.Sequential)] internal struct SECURITY_ATTRIBUTES { public int Length; public IntPtr Descriptor; [MarshalAs(UnmanagedType.Bool)] public bool Inherit; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct STARTUPINFO {
            public int cb; public string reserved, desktop, title; public int x,y,cx,cy,charsX,charsY,fill,flags; public short show, reservedSize; public IntPtr reservedPointer, stdin,stdout,stderr;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct STARTUPINFOEX { public STARTUPINFO Startup; public IntPtr Attributes; }
        [StructLayout(LayoutKind.Sequential)] internal struct PROCESS_INFORMATION { public IntPtr Process,Thread; public uint ProcessId,ThreadId; }
        [StructLayout(LayoutKind.Sequential)] internal struct SECURITY_CAPABILITIES { public IntPtr AppContainerSid,Capabilities; public uint Count,Reserved; }
        [StructLayout(LayoutKind.Sequential)] internal struct JOB_BASIC_LIMIT { public long ProcessTime,JobTime; public uint Flags; public UIntPtr MinWorkingSet,MaxWorkingSet; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint Priority,Scheduling; }
        [StructLayout(LayoutKind.Sequential)] internal struct IO_COUNTERS { public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes; }
        [StructLayout(LayoutKind.Sequential)] internal struct JOB_EXTENDED_LIMIT { public JOB_BASIC_LIMIT Basic; public IO_COUNTERS IO; public UIntPtr ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemory,PeakJobMemory; }
        [DllImport("userenv.dll", CharSet=CharSet.Unicode)] internal static extern int DeriveAppContainerSidFromAppContainerName(string name, out IntPtr sid);
        [DllImport("userenv.dll", CharSet=CharSet.Unicode)] internal static extern int CreateAppContainerProfile(string name,string display,string description,IntPtr capabilities,uint count,out IntPtr sid);
        [DllImport("userenv.dll", CharSet=CharSet.Unicode)] internal static extern int DeleteAppContainerProfile(string name);
        [DllImport("advapi32.dll")] internal static extern IntPtr FreeSid(IntPtr sid);
        [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool InitializeProcThreadAttributeList(IntPtr list,int count,int flags,ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool UpdateProcThreadAttribute(IntPtr list,uint flags,IntPtr attribute,IntPtr value,IntPtr size,IntPtr previous,IntPtr returned);
        [DllImport("kernel32.dll")] internal static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, EntryPoint="CreateProcessW")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool CreateProcess(string app,StringBuilder command,IntPtr pa,IntPtr ta,bool inherit,uint flags,IntPtr environment,string directory,ref STARTUPINFOEX startup,out PROCESS_INFORMATION process);
        [DllImport("kernel32.dll", SetLastError=true)] internal static extern bool CreatePipe(out IntPtr read,out IntPtr write,ref SECURITY_ATTRIBUTES attributes,uint size);
        [DllImport("kernel32.dll", SetLastError=true)] internal static extern bool SetHandleInformation(IntPtr handle,uint mask,uint flags);
        [DllImport("kernel32.dll")] internal static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError=true)] internal static extern bool DuplicateHandle(IntPtr sourceProcess,IntPtr source,IntPtr targetProcess,out IntPtr target,uint access,bool inherit,uint options);
        [DllImport("kernel32.dll", SetLastError=true)] internal static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll", SetLastError=true)] internal static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] internal static extern uint WaitForSingleObject(IntPtr handle,uint timeout);
        [DllImport("kernel32.dll")] internal static extern bool GetExitCodeProcess(IntPtr handle,out uint code);
        [DllImport("kernel32.dll")] internal static extern bool TerminateProcess(IntPtr process,uint code);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] internal static extern IntPtr CreateJobObject(IntPtr attributes,string name);
        [DllImport("kernel32.dll", SetLastError=true)] internal static extern bool SetInformationJobObject(IntPtr job,int type,IntPtr info,uint size);
        [DllImport("kernel32.dll", SetLastError=true)] internal static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
        [DllImport("kernel32.dll")] internal static extern bool TerminateJobObject(IntPtr job,uint code);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] internal static extern uint GetFinalPathNameByHandle(SafeFileHandle handle,StringBuilder path,int capacity,uint flags);
    }
}
