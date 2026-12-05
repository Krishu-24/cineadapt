using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace CineAdapt.Core {
    internal sealed class AudioSnapshot {
        internal string Id, Name = "Audio device unavailable", Error;
        internal int Channels, Rate;
        internal bool DigitalDisplay;
        internal uint? DynamicObjects;
        internal string SpatialSummary {
            get {
                return !DynamicObjects.HasValue ? "Windows Spatial Audio capability unavailable" : DynamicObjects.Value == 0 ? "Windows Spatial Audio reports no dynamic objects on this route" : "Windows Spatial Audio reports capacity for " + DynamicObjects.Value + " dynamic objects; rendering unverified";
            }
        }
        internal readonly List<string> Encoded = new List<string>();
        internal string PlaybackSignature {
            get {
                return Json.Write(new {
                    Id = Id,
                    Channels = Channels,
                    Rate = Rate,
                    DigitalDisplay = DigitalDisplay,
                    Encoded = Encoded.OrderBy(value => value, StringComparer.Ordinal).ToArray()
                });
            }
        }
        internal string Summary {
            get {
                return Name + " · " + (Channels > 0 ? Channels + " device channels · " + Rate + " Hz" : "mix format unavailable") + "\r\n" + (Encoded.Count > 0 ? "Driver accepts: " + String.Join(", ", Encoded) : "No accepted HDMI encoded formats measured") + (Error == null ? "" : "\r\n" + Error);
            }
        }
    }

    internal sealed class DisplaySnapshot {
        internal string Name = "Display unavailable", Error;
        internal int Width, Height, Bits; internal bool Hdr;
        internal float Peak;
        internal string Summary {
            get {
                return Name + " · " + Width + " × " + Height + " · " + (Bits > 0 ? Bits + " bits per color" : "bit depth unavailable") + "\r\n" + (Error ?? (Hdr ? "DXGI reports an active PQ/BT.2020 output" : "DXGI does not report an active HDR PQ output"));
            }
        }
    }
}
