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
    internal static partial class DisplayProfiler {
        [StructLayout(LayoutKind.Sequential)]
        struct Rect {
            public int Left, Top, Right, Bottom;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OutputDesc {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public Rect Rect; public int Attached, Rotation; public IntPtr Monitor;
            public uint Bits, ColorSpace; public float Rx, Ry, Gx, Gy, Bx, By, Wx, Wy, Min, Max, FullFrame;
        }
        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumDelegate(IntPtr self, uint index, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DescDelegate(IntPtr self, out OutputDesc value);
        static T Slot<T>(IntPtr self, int index) where T : class {
            return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), index * IntPtr.Size), typeof(T)) as T;
        }
        internal static DisplaySnapshot Read(string device) {
            IntPtr factory = IntPtr.Zero;
            var result = new DisplaySnapshot();
            try {
                Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref iid, out factory));
                var adapters = Slot<EnumDelegate>(factory, 12);
                for (uint a = 0; a < 16; a++) {
                    IntPtr adapter;
                    if (adapters(factory, a, out adapter) != 0)
                        break;
                    try {
                        var outputs = Slot<EnumDelegate>(adapter, 7);
                        for (uint o = 0; o < 16; o++) {
                            IntPtr output;
                            if (outputs(adapter, o, out output) != 0)
                                break;
                            IntPtr output6 = IntPtr.Zero;
                            try {
                                Guid outId = new Guid("068346e8-aaec-4b84-add7-137f513f77a1");
                                if (Marshal.QueryInterface(output, ref outId, out output6) != 0)
                                    continue;
                                OutputDesc desc;
                                if (Slot<DescDelegate>(output6, 27)(output6, out desc) != 0 || desc.Attached == 0)
                                    continue;
                                if (device != null && !String.Equals(device, desc.Name, StringComparison.OrdinalIgnoreCase))
                                    continue;
                                return new DisplaySnapshot { Name = desc.Name, Width = desc.Rect.Right - desc.Rect.Left, Height = desc.Rect.Bottom - desc.Rect.Top, Bits = (int)desc.Bits, Hdr = desc.ColorSpace == 12, Peak = desc.Max };
                            } finally { if (output6 != IntPtr.Zero) Marshal.Release(output6); Marshal.Release(output); }
                        }
                    } finally { Marshal.Release(adapter); }
                }
                result.Error = "DXGI output reading unavailable; HDR remains unknown.";
            } catch (Exception) { result.Error = "DXGI output reading unavailable; HDR remains unknown."; } finally { if (factory != IntPtr.Zero) Marshal.Release(factory); }
            return result;
        }
    }
}
