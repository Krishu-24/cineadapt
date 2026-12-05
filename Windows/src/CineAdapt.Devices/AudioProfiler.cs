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
    internal static partial class AudioProfiler {
        internal static object CreateEnumerator() {
            return new DeviceEnumerator();
        }
        internal static int Register(object enumerator, IEndpointNotifications callback) {
            return ((IMMDeviceEnumerator)enumerator).RegisterEndpointNotificationCallback(callback);
        }
        internal static int Unregister(object enumerator, IEndpointNotifications callback) {
            return ((IMMDeviceEnumerator)enumerator).UnregisterEndpointNotificationCallback(callback);
        }
        internal static AudioSnapshot Read() {
            var result = new AudioSnapshot();
            object enumerator = null;
            IMMDevice device = null;
            IPropertyStore store = null;
            object clientObject = null, spatialObject = null;
            string stage = "endpoint enumerator";
            try {
                enumerator = new DeviceEnumerator();
                var api = (IMMDeviceEnumerator)enumerator;
                stage = "default endpoint";
                Marshal.ThrowExceptionForHR(api.GetDefaultAudioEndpoint(0, 1, out device));
                stage = "endpoint identity";
                Marshal.ThrowExceptionForHR(device.GetId(out result.Id));
                stage = "endpoint properties";
                Marshal.ThrowExceptionForHR(device.OpenPropertyStore(0, out store));
                var nameKey = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
                var formKey = new PropertyKey { Format = new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), Id = 0 };
                PropVariant value;
                if (store.GetValue(ref nameKey, out value) == 0) {
                    try {
                        if (value.Type == 31)
                            result.Name = Marshal.PtrToStringUni(value.Pointer);
                    } finally { PropVariantClear(ref value); }
                }
                if (store.GetValue(ref formKey, out value) == 0) {
                    try {
                        result.DigitalDisplay = value.Type == 19 && value.Integer == 9;
                    } finally { PropVariantClear(ref value); }
                }
                Guid iid = new Guid("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2");
                stage = "audio client";
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out clientObject));
                var client = (IAudioClient)clientObject;
                IntPtr format;
                if (client.GetMixFormat(out format) == 0) {
                    try {
                        result.Channels = (ushort)Marshal.ReadInt16(format, 2);
                        result.Rate = Marshal.ReadInt32(format, 4);
                    } finally { Marshal.FreeCoTaskMem(format); }
                }
                stage = "spatial capacity";
                Guid spatialId = new Guid("bbf8e066-aaaa-49be-9a4d-fd2a858ea27f");
                if (device.Activate(ref spatialId, 1, IntPtr.Zero, out spatialObject) == 0) {
                    uint objects;
                    if (((ISpatialAudioClient)spatialObject).GetMaxDynamicObjectCount(out objects) == 0)
                        result.DynamicObjects = objects;
                }
                // Probe only on an API-reported HDMI/DisplayPort endpoint. This
                // queries the driver; no audio stream or system setting is opened.
                if (result.DigitalDisplay) {
                    ProbeEncoded(client, result);
                }
            } catch (Exception ex) { result.Error = "CoreAudio " + stage + " unavailable (0x" + ex.HResult.ToString("X8") + "); no support inferred."; } finally { Release(spatialObject); Release(clientObject); Release(store); Release(device); Release(enumerator); }
            return result;
        }
        // The IEC 61937 transport formats checked on every digital route, in one place for the
        // player's route decision and the hardware baseline.
        static void ProbeEncoded(IAudioClient client, AudioSnapshot result) {
            Probe(client, result, "ac3", new Guid("00000092-0000-0010-8000-00aa00389b71"), 2, 48000);
            Probe(client, result, "dts", new Guid("00000008-0000-0010-8000-00aa00389b71"), 2, 48000);
            Probe(client, result, "eac3", new Guid("0000000a-0cea-0010-8000-00aa00389b71"), 2, 192000);
            Probe(client, result, "dts-hd", new Guid("0000000b-0cea-0010-8000-00aa00389b71"), 8, 192000);
            Probe(client, result, "truehd", new Guid("0000000c-0cea-0010-8000-00aa00389b71"), 8, 192000);
        }
        static void Probe(IAudioClient client, AudioSnapshot result, string codec, Guid subtype, int channels, int rate) {
            // WAVEFORMATEXTENSIBLE transport query. Exact source-specific transport
            // formats can still be rejected at playback time; PCM remains available.
            bool highDefinition = codec == "eac3" || codec == "truehd" || codec == "dts-hd";
            int size = highDefinition ? 52 : 40;
            IntPtr format = Marshal.AllocCoTaskMem(size);
            IntPtr closest = IntPtr.Zero;
            try {
                for (int i = 0; i < size; i++)
                    Marshal.WriteByte(format, i, 0);
                Marshal.WriteInt16(format, 0, unchecked((short)0xfffe));
                Marshal.WriteInt16(format, 2, (short)channels);
                Marshal.WriteInt32(format, 4, rate);
                Marshal.WriteInt32(format, 8, rate * channels * 2);
                Marshal.WriteInt16(format, 12, (short)(channels * 2));
                Marshal.WriteInt16(format, 14, 16);
                Marshal.WriteInt16(format, 16, (short)(size - 18));
                Marshal.WriteInt16(format, 18, 16);
                Marshal.WriteInt32(format, 20, channels == 8 ? 0x63f : 3);
                Marshal.Copy(subtype.ToByteArray(), 0, IntPtr.Add(format, 24), 16);
                if (highDefinition) {
                    Marshal.WriteInt32(format, 40, 48000);
                    Marshal.WriteInt32(format, 44, codec == "eac3" ? 6 : 8);
                }
                if (client.IsFormatSupported(1, format, out closest) == 0)
                    result.Encoded.Add(codec);
            } finally { if (closest != IntPtr.Zero) Marshal.FreeCoTaskMem(closest); Marshal.FreeCoTaskMem(format); }
        }
        static void Release(object value) {
            if (value != null && Marshal.IsComObject(value))
                Marshal.ReleaseComObject(value);
        }
        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey {
            public Guid Format; public uint Id;
        }
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct PropVariant {
            [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Pointer; [FieldOffset(8)] public uint Integer; [FieldOffset(16)] public IntPtr BlobData;
        }
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant value);
        [ComImport, Guid("bcde0395-e52f-467c-8e3d-c4579291692e")]
        class DeviceEnumerator {
        }
        [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IEndpointNotifications callback);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IEndpointNotifications callback);
        }
        [ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }
        [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice {
            [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out uint state);
        }
        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }
        [ComImport, Guid("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient {
            [PreserveSig] int Initialize(int mode, uint flags, long duration, long periodicity, IntPtr format, IntPtr session);
            [PreserveSig] int GetBufferSize(out uint frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint padding);
            [PreserveSig] int IsFormatSupported(int mode, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
        }
        [ComImport, Guid("bbf8e066-aaaa-49be-9a4d-fd2a858ea27f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISpatialAudioClient {
            [PreserveSig] int GetStaticObjectPosition(uint type, out float x, out float y, out float z);
            [PreserveSig] int GetNativeStaticObjectTypeMask(out uint mask);
            [PreserveSig] int GetMaxDynamicObjectCount(out uint value);
        }
    }
}
