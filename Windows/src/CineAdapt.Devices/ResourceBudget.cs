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
    internal static class ResourceBudget {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct Memory {
            public uint Size, Load; public ulong Physical, Available, Page, AvailablePage, Virtual, AvailableVirtual, Extended;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory memory);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct PowerStatus {
            public byte AC, Battery, Percent, EnergySaver; public uint Remaining, Full;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStatus power);
        internal static bool EnergySaver {
            get {
                PowerStatus power;
                return GetSystemPowerStatus(out power) && power.EnergySaver == 1;
            }
        }
        internal static ulong AvailableMemory() {
            var memory = new Memory { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Memory)) };
            return GlobalMemoryStatusEx(ref memory) ? memory.Available : 2UL * 1024 * 1024 * 1024;
        }
        internal static long ProcessLimit {
            get {
                return (long)Math.Max(1024UL * 1024 * 1024, Math.Min(8UL * 1024 * 1024 * 1024, AvailableMemory() / 2));
            }
        }
        internal static int CacheMiB {
            get {
                return EnergySaver || AvailableMemory() < 4UL * 1024 * 1024 * 1024 ? 128 : 512;
            }
        }
        internal static string Summary {
            get {
                return (EnergySaver ? "Energy Saver · reduced read-ahead" : "Adaptive read-ahead") + " · " + CacheMiB + " MiB cache cap · " + System.Environment.ProcessorCount + " logical CPUs";
            }
        }
    }
}
