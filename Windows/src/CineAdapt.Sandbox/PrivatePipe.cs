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
    internal sealed class PrivatePipe : IDisposable {
        internal IntPtr Handle;
        internal static PrivatePipe Create(string name) {
            IntPtr descriptor;
            uint size;
            string sddl = "D:P(A;;GA;;;SY)(A;;GA;;;" + WindowsIdentity.GetCurrent().User.Value + ")";
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out descriptor, out size))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try {
                var security = new Native.SECURITY_ATTRIBUTES { Length = Marshal.SizeOf(typeof(Native.SECURITY_ATTRIBUTES)), Descriptor = descriptor, Inherit = true };
                IntPtr pipe = CreateNamedPipe(@"\\.\pipe\" + name, 0x40080003, 8, 1, 65536, 65536, 2000, ref security);
                if (pipe == new IntPtr(-1))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                return new PrivatePipe { Handle = pipe };
            } finally { LocalFree(descriptor); }
        }
        internal void Connected() {
            if (!ConnectNamedPipe(Handle, IntPtr.Zero) && Marshal.GetLastWin32Error() != 535)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        public void Dispose() {
            if (Handle != IntPtr.Zero) {
                Native.CloseHandle(Handle);
                Handle = IntPtr.Zero;
            }
        }
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, uint revision, out IntPtr descriptor, out uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateNamedPipe(string name, uint mode, uint pipeMode, uint instances, uint output, uint input, uint timeout, ref Native.SECURITY_ATTRIBUTES security);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ConnectNamedPipe(IntPtr pipe, IntPtr overlapped);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr pointer);
    }
}
