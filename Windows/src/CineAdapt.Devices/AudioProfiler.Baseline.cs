using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using CineAdapt.Core;

namespace CineAdapt.Windows {
    // Read-only inventory of every active render endpoint for the hardware baseline.
    // Format queries ask the driver whether a format would be accepted in exclusive mode;
    // nothing is initialised, no stream is opened and no setting changes.
    internal static partial class AudioProfiler {
        static readonly Guid PcmSubtype = new Guid("00000001-0000-0010-8000-00aa00389b71");

        internal static List<EndpointBaseline> ReadEndpoints() {
            var list = new List<EndpointBaseline>();
            object enumerator = null;
            IMMDeviceCollection collection = null;
            IMMDevice defaultDevice = null;
            try {
                enumerator = new DeviceEnumerator();
                var api = (IMMDeviceEnumerator)enumerator;
                string defaultId = null;
                if (api.GetDefaultAudioEndpoint(0, 1, out defaultDevice) == 0) defaultDevice.GetId(out defaultId);
                Marshal.ThrowExceptionForHR(api.EnumAudioEndpoints(0, 1, out collection));
                uint count; Marshal.ThrowExceptionForHR(collection.GetCount(out count));
                for (uint i = 0; i < count && i < 32; i++) {
                    IMMDevice device;
                    if (collection.Item(i, out device) != 0) continue;
                    try { list.Add(ReadEndpoint(device, defaultId)); } finally { Release(device); }
                }
            } catch (Exception ex) {
                list.Add(new EndpointBaseline { Name = "Endpoint enumeration unavailable", FormFactor = "unknown", Error = "CoreAudio enumeration failed (0x" + ex.HResult.ToString("X8") + "); no support inferred." });
            } finally { Release(collection); Release(defaultDevice); Release(enumerator); }
            return list;
        }

        static EndpointBaseline ReadEndpoint(IMMDevice device, string defaultId) {
            var result = new EndpointBaseline { Name = "Unnamed endpoint", FormFactor = "not reported" };
            IPropertyStore store = null; object clientObject = null, spatialObject = null;
            try {
                string id; if (device.GetId(out id) == 0) result.IsDefault = String.Equals(id, defaultId, StringComparison.Ordinal);
                if (device.OpenPropertyStore(0, out store) == 0) {
                    var nameKey = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
                    var formKey = new PropertyKey { Format = new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), Id = 0 };
                    var deviceFormatKey = new PropertyKey { Format = new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), Id = 0 };
                    PropVariant value;
                    if (store.GetValue(ref nameKey, out value) == 0) { try { if (value.Type == 31) result.Name = Marshal.PtrToStringUni(value.Pointer); } finally { PropVariantClear(ref value); } }
                    if (store.GetValue(ref formKey, out value) == 0) { try { if (value.Type == 19) { result.FormFactor = FormFactorName(value.Integer); result.DigitalDisplay = value.Integer == 9; } } finally { PropVariantClear(ref value); } }
                    if (store.GetValue(ref deviceFormatKey, out value) == 0) { try { if (value.Type == 65 && value.BlobData != IntPtr.Zero && value.Integer >= 18) result.DeviceFormat = DescribeFormat(value.BlobData); } finally { PropVariantClear(ref value); } }
                }
                Guid iid = new Guid("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2");
                int hr = device.Activate(ref iid, 23, IntPtr.Zero, out clientObject);
                if (hr != 0) { result.Error = "Audio client unavailable (0x" + hr.ToString("X8") + "); no format support inferred."; return result; }
                var client = (IAudioClient)clientObject;
                IntPtr mix;
                if (client.GetMixFormat(out mix) == 0) { try { result.MixFormat = DescribeFormat(mix); } finally { Marshal.FreeCoTaskMem(mix); } }
                Guid spatialId = new Guid("bbf8e066-aaaa-49be-9a4d-fd2a858ea27f");
                if (device.Activate(ref spatialId, 1, IntPtr.Zero, out spatialObject) == 0) {
                    uint objects, mask; var spatial = (ISpatialAudioClient)spatialObject;
                    if (spatial.GetMaxDynamicObjectCount(out objects) == 0) result.DynamicObjects = objects;
                    if (spatial.GetNativeStaticObjectTypeMask(out mask) == 0) result.StaticObjectMask = mask;
                }
                ProbePcm(client, result);
                // Asked on every endpoint, not only HDMI/DisplayPort ones, so S/PDIF and USB routes are recorded too.
                var encoded = new AudioSnapshot();
                ProbeEncoded(client, encoded);
                result.Encoded.AddRange(encoded.Encoded);
            } catch (Exception ex) { result.Error = "Endpoint reading failed (0x" + ex.HResult.ToString("X8") + "); no support inferred."; } finally { Release(spatialObject); Release(clientObject); Release(store); }
            return result;
        }

        static string FormFactorName(uint code) {
            switch (code) {
                case 0: return "remote network device"; case 1: return "speakers"; case 2: return "line level"; case 3: return "headphones"; case 4: return "microphone";
                case 5: return "headset"; case 6: return "handset"; case 7: return "unknown digital passthrough"; case 8: return "S/PDIF"; case 9: return "digital audio display (HDMI/DisplayPort)";
                default: return "form factor " + code;
            }
        }

        // Shared-mode mix and device formats are WAVEFORMATEX or WAVEFORMATEXTENSIBLE.
        static string DescribeFormat(IntPtr format) {
            int tag = (ushort)Marshal.ReadInt16(format, 0), channels = (ushort)Marshal.ReadInt16(format, 2), rate = Marshal.ReadInt32(format, 4), bits = (ushort)Marshal.ReadInt16(format, 14);
            string kind = tag == 3 ? "float" : tag == 1 ? "PCM" : tag == 0xFFFE ? "extensible" : "tag 0x" + tag.ToString("X");
            string text = channels + " ch · " + rate + " Hz · " + bits + "-bit " + kind;
            if (tag == 0xFFFE) {
                int valid = (ushort)Marshal.ReadInt16(format, 18), mask = Marshal.ReadInt32(format, 20); var sub = new byte[16]; Marshal.Copy(IntPtr.Add(format, 24), sub, 0, 16);
                var subtype = new Guid(sub);
                text = channels + " ch (mask 0x" + mask.ToString("X") + ") · " + rate + " Hz · " + bits + "-bit container, " + valid + " valid · " + (subtype == PcmSubtype ? "PCM" : subtype == new Guid("00000003-0000-0010-8000-00aa00389b71") ? "float" : subtype.ToString());
            }
            return text;
        }

        // Exclusive-mode PCM matrix: channel count x rate x container/valid bits.
        static void ProbePcm(IAudioClient client, EndpointBaseline result) {
            var layouts = new[] { new[] { 2, 3 }, new[] { 6, 0x3F }, new[] { 8, 0x63F } };
            var rates = new[] { 44100, 48000, 96000, 192000 };
            var depths = new[] { new[] { 16, 16, 16 }, new[] { 24, 24, 24 }, new[] { 24, 32, 24 }, new[] { 32, 32, 32 } };
            string[] depthNames = { "16-bit", "24-bit packed", "24-bit in 32", "32-bit" };
            foreach (var layout in layouts) {
                var parts = new List<string>();
                for (int d = 0; d < depths.Length; d++) {
                    var supported = new List<string>();
                    foreach (int rate in rates) if (PcmAccepted(client, layout[0], layout[1], rate, depths[d][1], depths[d][2])) supported.Add((rate / 1000.0).ToString("0.#"));
                    if (supported.Count > 0) parts.Add(depthNames[d] + ": " + String.Join("/", supported) + " kHz");
                }
                if (parts.Count > 0) result.ExclusivePcm.Add(layout[0] + " ch — " + String.Join("; ", parts));
            }
        }

        static bool PcmAccepted(IAudioClient client, int channels, int mask, int rate, int container, int valid) {
            IntPtr format = Marshal.AllocCoTaskMem(40), closest = IntPtr.Zero;
            try {
                for (int i = 0; i < 40; i++) Marshal.WriteByte(format, i, 0);
                Marshal.WriteInt16(format, 0, unchecked((short)0xfffe)); Marshal.WriteInt16(format, 2, (short)channels); Marshal.WriteInt32(format, 4, rate);
                Marshal.WriteInt32(format, 8, rate * channels * container / 8); Marshal.WriteInt16(format, 12, (short)(channels * container / 8)); Marshal.WriteInt16(format, 14, (short)container);
                Marshal.WriteInt16(format, 16, 22); Marshal.WriteInt16(format, 18, (short)valid); Marshal.WriteInt32(format, 20, mask); Marshal.Copy(PcmSubtype.ToByteArray(), 0, IntPtr.Add(format, 24), 16);
                return client.IsFormatSupported(1, format, out closest) == 0;
            } finally { if (closest != IntPtr.Zero) Marshal.FreeCoTaskMem(closest); Marshal.FreeCoTaskMem(format); }
        }
    }
}
