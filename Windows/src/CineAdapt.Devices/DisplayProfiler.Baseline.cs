using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using CineAdapt.Core;
using Microsoft.Win32;

namespace CineAdapt.Windows {
    // Read-only inventory of every attached output for the hardware baseline: DXGI's description, Windows'
    // per-target display-config readings (technology, refresh, advanced colour) and the display's own EDID.
    internal static partial class DisplayProfiler {
        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, IntPtr pathArray, ref uint modes, IntPtr modeArray, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(IntPtr packet);

        const int PathSize = 72, ModeSize = 64;

        sealed class Target {
            internal string GdiName, FriendlyName, DevicePath, Technology, ColorEncoding;
            internal double? RefreshHz, SdrWhiteNits; internal bool? Supported, Enabled, WideColor; internal int? BitsPerChannel;
        }

        internal static List<OutputBaseline> ReadOutputs() {
            var outputs = new List<OutputBaseline>();
            var targets = ReadTargets();
            IntPtr factory = IntPtr.Zero;
            try {
                Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref iid, out factory));
                var adapters = Slot<EnumDelegate>(factory, 12);
                for (uint a = 0; a < 16; a++) {
                    IntPtr adapter;
                    if (adapters(factory, a, out adapter) != 0) break;
                    try {
                        string adapterName = AdapterName(adapter);
                        var enumerate = Slot<EnumDelegate>(adapter, 7);
                        for (uint o = 0; o < 16; o++) {
                            IntPtr output;
                            if (enumerate(adapter, o, out output) != 0) break;
                            IntPtr output6 = IntPtr.Zero;
                            try {
                                Guid outId = new Guid("068346e8-aaec-4b84-add7-137f513f77a1");
                                if (Marshal.QueryInterface(output, ref outId, out output6) != 0) continue;
                                OutputDesc desc;
                                if (Slot<DescDelegate>(output6, 27)(output6, out desc) != 0 || desc.Attached == 0) continue;
                                var item = new OutputBaseline {
                                    GdiName = desc.Name, Adapter = adapterName, Width = desc.Rect.Right - desc.Rect.Left, Height = desc.Rect.Bottom - desc.Rect.Top, Bits = (int)desc.Bits,
                                    ColorSpace = (int)desc.ColorSpace, ColorSpaceName = ColorSpaceName((int)desc.ColorSpace), MinLuminance = desc.Min, MaxLuminance = desc.Max, FullFrameLuminance = desc.FullFrame
                                };
                                Target target;
                                if (targets.TryGetValue(desc.Name.ToUpperInvariant(), out target)) {
                                    item.FriendlyName = target.FriendlyName; item.Technology = target.Technology; item.RefreshHz = target.RefreshHz; item.ColorEncoding = target.ColorEncoding;
                                    item.AdvancedColorSupported = target.Supported; item.AdvancedColorEnabled = target.Enabled; item.WideColorEnforced = target.WideColor;
                                    item.BitsPerColorChannel = target.BitsPerChannel; item.SdrWhiteNits = target.SdrWhiteNits;
                                    ReadEdid(target.DevicePath, item);
                                } else item.EdidError = "Display-config target not matched to this output";
                                outputs.Add(item);
                            } finally { if (output6 != IntPtr.Zero) Marshal.Release(output6); Marshal.Release(output); }
                        }
                    } finally { Marshal.Release(adapter); }
                }
            } catch (Exception) { /* partial results stay; the report states what was not read */ } finally { if (factory != IntPtr.Zero) Marshal.Release(factory); }
            return outputs;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AdapterDescDelegate(IntPtr self, IntPtr desc);
        // IDXGIAdapter::GetDesc; the description string is the first field of DXGI_ADAPTER_DESC.
        static string AdapterName(IntPtr adapter) {
            IntPtr buffer = Marshal.AllocCoTaskMem(512);
            try {
                for (int i = 0; i < 512; i++) Marshal.WriteByte(buffer, i, 0);
                return Slot<AdapterDescDelegate>(adapter, 8)(adapter, buffer) == 0 ? Marshal.PtrToStringUni(buffer) : null;
            } catch (Exception) { return null; } finally { Marshal.FreeCoTaskMem(buffer); }
        }

        static string ColorSpaceName(int value) {
            switch (value) {
                case 0: return "RGB full range, gamma 2.2, BT.709 (SDR)"; case 1: return "RGB full range, linear, BT.709 (scRGB)"; case 2: return "RGB limited range, gamma 2.2, BT.709";
                case 12: return "RGB full range, PQ (ST 2084), BT.2020 (HDR10)"; case 13: return "YCbCr limited range, PQ, BT.2020 (HDR10)"; case 14: return "RGB limited range, PQ, BT.2020 (HDR10)";
                case 18: return "YCbCr limited range, HLG, BT.2020"; case 19: return "YCbCr full range, HLG, BT.2020"; case 17: return "RGB full range, gamma 2.2, BT.2020";
                default: return "DXGI colour space " + value;
            }
        }

        static string TechnologyName(int value) {
            switch (unchecked((uint)value)) {
                case 0: return "VGA"; case 1: return "S-Video"; case 2: return "Composite"; case 3: return "Component"; case 4: return "DVI"; case 5: return "HDMI"; case 6: return "LVDS (internal panel)";
                case 8: return "D-Jpn"; case 9: return "SDI"; case 10: return "DisplayPort (external)"; case 11: return "DisplayPort (embedded)"; case 12: return "UDI (external)"; case 13: return "UDI (embedded)";
                case 14: return "SDTV dongle"; case 15: return "Miracast"; case 16: return "Indirect (wired)"; case 17: return "Indirect (virtual)"; case 18: return "DisplayPort over USB";
                case 0x80000000: return "Internal"; default: return "technology " + value;
            }
        }

        static Dictionary<string, Target> ReadTargets() {
            var result = new Dictionary<string, Target>();
            IntPtr paths = IntPtr.Zero, modes = IntPtr.Zero;
            try {
                uint pathCount = 0, modeCount = 0; int status = 122;
                for (int attempt = 0; attempt < 3 && status == 122; attempt++) {
                    if (GetDisplayConfigBufferSizes(2, out pathCount, out modeCount) != 0) return result;
                    if (pathCount > 64 || modeCount > 128) return result;
                    if (paths != IntPtr.Zero) Marshal.FreeHGlobal(paths); if (modes != IntPtr.Zero) Marshal.FreeHGlobal(modes);
                    paths = Marshal.AllocHGlobal((int)pathCount * PathSize + 8); modes = Marshal.AllocHGlobal((int)modeCount * ModeSize + 8);
                    status = QueryDisplayConfig(2, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
                }
                if (status != 0) return result;
                for (int i = 0; i < pathCount; i++) {
                    IntPtr path = IntPtr.Add(paths, i * PathSize);
                    int sourceLow = Marshal.ReadInt32(path, 0), sourceHigh = Marshal.ReadInt32(path, 4); uint sourceId = (uint)Marshal.ReadInt32(path, 8);
                    int targetLow = Marshal.ReadInt32(path, 20), targetHigh = Marshal.ReadInt32(path, 24); uint targetId = (uint)Marshal.ReadInt32(path, 28);
                    int technology = Marshal.ReadInt32(path, 36); uint refreshNumerator = (uint)Marshal.ReadInt32(path, 48), refreshDenominator = (uint)Marshal.ReadInt32(path, 52);
                    var target = new Target { Technology = TechnologyName(technology) };
                    if (refreshDenominator != 0) target.RefreshHz = refreshNumerator / (double)refreshDenominator;
                    byte[] name = Query(1, 84, sourceLow, sourceHigh, sourceId);
                    if (name == null) continue;
                    target.GdiName = Encoding.Unicode.GetString(name, 20, 64).TrimEnd('\0');
                    byte[] friendly = Query(2, 420, targetLow, targetHigh, targetId);
                    if (friendly != null) {
                        target.FriendlyName = Encoding.Unicode.GetString(friendly, 36, 128).TrimEnd('\0'); if (target.FriendlyName.Length == 0) target.FriendlyName = null;
                        target.DevicePath = Encoding.Unicode.GetString(friendly, 164, 256).TrimEnd('\0');
                    }
                    byte[] color = Query(9, 32, targetLow, targetHigh, targetId);
                    if (color != null) {
                        uint bits = BitConverter.ToUInt32(color, 20);
                        target.Supported = (bits & 1) != 0; target.Enabled = (bits & 2) != 0; target.WideColor = (bits & 4) != 0;
                        int encoding = BitConverter.ToInt32(color, 24); target.BitsPerChannel = BitConverter.ToInt32(color, 28);
                        target.ColorEncoding = encoding == 0 ? "RGB" : encoding == 1 ? "YCbCr 4:4:4" : encoding == 2 ? "YCbCr 4:2:2" : encoding == 3 ? "YCbCr 4:2:0" : encoding == 4 ? "intensity" : "encoding " + encoding;
                    }
                    byte[] white = Query(11, 24, targetLow, targetHigh, targetId);
                    if (white != null && target.Enabled == true && target.WideColor != true) target.SdrWhiteNits = BitConverter.ToUInt32(white, 20) / 1000.0 * 80.0;
                    result[target.GdiName.ToUpperInvariant()] = target;
                }
            } catch (Exception) { /* leave what was read */ } finally { if (paths != IntPtr.Zero) Marshal.FreeHGlobal(paths); if (modes != IntPtr.Zero) Marshal.FreeHGlobal(modes); }
            return result;
        }

        // DISPLAYCONFIG_DEVICE_INFO_HEADER: type, size, adapter LUID (low, high), id.
        static byte[] Query(int type, int size, int luidLow, int luidHigh, uint id) {
            IntPtr packet = Marshal.AllocHGlobal(size);
            try {
                for (int i = 0; i < size; i++) Marshal.WriteByte(packet, i, 0);
                Marshal.WriteInt32(packet, 0, type); Marshal.WriteInt32(packet, 4, size); Marshal.WriteInt32(packet, 8, luidLow); Marshal.WriteInt32(packet, 12, luidHigh); Marshal.WriteInt32(packet, 16, unchecked((int)id));
                if (DisplayConfigGetDeviceInfo(packet) != 0) return null;
                var copy = new byte[size]; Marshal.Copy(packet, copy, 0, size); return copy;
            } finally { Marshal.FreeHGlobal(packet); }
        }

        // \\?\DISPLAY#BOE0CE7#5&abc&0&UID512#{guid} -> Enum\DISPLAY\BOE0CE7\5&abc&0&UID512. Read-only registry access.
        static void ReadEdid(string devicePath, OutputBaseline output) {
            if (String.IsNullOrEmpty(devicePath)) { output.EdidError = "Monitor device path not reported"; return; }
            string[] parts = devicePath.Split('#');
            if (parts.Length < 3 || !String.Equals(parts[0], @"\\?\DISPLAY", StringComparison.OrdinalIgnoreCase)) { output.EdidError = "Monitor is not an enumerated DISPLAY device (virtual or indirect output)"; return; }
            try {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + parts[1] + @"\" + parts[2] + @"\Device Parameters")) {
                    byte[] edid = key == null ? null : key.GetValue("EDID") as byte[];
                    if (edid == null) { output.EdidError = "No EDID stored for this monitor"; return; }
                    output.Edid = EdidInfo.Parse(edid);
                    if (output.Edid == null) output.EdidError = "Stored EDID is not valid";
                }
            } catch (Exception ex) { output.EdidError = "EDID read failed (" + ex.GetType().Name + ")"; }
        }
    }
}
