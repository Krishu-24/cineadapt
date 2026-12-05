using System;
using System.Collections.Generic;
using System.Text;

namespace CineAdapt.Core {
    // One active audio render endpoint as the driver reports it. Probes ask the driver whether a format
    // would be accepted; no audio stream is opened and no setting is changed.
    internal sealed class EndpointBaseline {
        internal string Name, FormFactor, MixFormat, DeviceFormat, Error;
        internal bool IsDefault, DigitalDisplay;
        internal readonly List<string> ExclusivePcm = new List<string>(), Encoded = new List<string>();
        internal uint? DynamicObjects, StaticObjectMask;
    }

    // One attached display output: DXGI description, Windows' per-target readings and the sink's EDID.
    internal sealed class OutputBaseline {
        internal string GdiName, Adapter, FriendlyName, Technology, ColorSpaceName, ColorEncoding, EdidError;
        internal int Width, Height, Bits, ColorSpace; internal double? RefreshHz;
        internal float MinLuminance, MaxLuminance, FullFrameLuminance;
        internal bool? AdvancedColorSupported, AdvancedColorEnabled, WideColorEnforced;
        internal int? BitsPerColorChannel; internal double? SdrWhiteNits;
        internal EdidInfo Edid;
        // Per Microsoft's DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO: advanced colour on with wideColorEnforced set is automatic colour
        // management (SDR, wide gamut), not HDR. HDR is advanced colour on without it. This is Windows' setting, not the signal on the wire.
        internal string WindowsColorMode {
            get {
                if (!AdvancedColorEnabled.HasValue) return "not reported";
                if (!AdvancedColorEnabled.Value) return "standard SDR (advanced colour off)";
                return WideColorEnforced == true ? "automatic colour management (SDR, wide gamut) — HDR is off" : "HDR on";
            }
        }
    }

    internal sealed class HardwareBaseline {
        internal DateTime Taken = DateTime.Now; internal string OperatingSystem, Error;
        internal readonly List<EndpointBaseline> Endpoints = new List<EndpointBaseline>();
        internal readonly List<OutputBaseline> Outputs = new List<OutputBaseline>();

        internal bool HasDigitalRoute {
            get {
                foreach (var endpoint in Endpoints) if (endpoint.DigitalDisplay) return true;
                foreach (var output in Outputs) if (output.Technology != null && (output.Technology.StartsWith("HDMI") || output.Technology.StartsWith("DisplayPort"))) return true;
                return false;
            }
        }

        // Markdown run record in the order docs/WINDOWS-BASELINE.md asks for. Everything below the
        // "Measured" headings is machine-read; the manual section stays blank until a person fills it in.
        internal string Markdown() {
            var text = new StringBuilder();
            text.AppendLine("# Windows hardware baseline");
            text.AppendLine();
            text.AppendLine("Taken " + Taken.ToString("yyyy-MM-dd HH:mm") + " · " + OperatingSystem);
            text.AppendLine();
            text.AppendLine("Read-only. Driver and Windows API readings, and what each display *advertises* in its EDID, are kept apart. None of it proves the receiver or panel got that signal: that needs the receiver's and TV's own signal screens (manual section).");
            text.AppendLine();
            text.AppendLine("Digital (HDMI/DisplayPort) route present: **" + (HasDigitalRoute ? "yes" : "no — only internal/analog outputs were found; connect the receiver and TV and run this again") + "**");
            if (Error != null) text.AppendLine("\nNote: " + Error);
            text.AppendLine();
            text.AppendLine("## Measured: display outputs");
            if (Outputs.Count == 0) text.AppendLine("\nNo attached output was reported.");
            foreach (var o in Outputs) {
                text.AppendLine();
                text.AppendLine("### " + o.GdiName + " — " + (o.FriendlyName ?? "unnamed") + " (" + (o.Technology ?? "technology not reported") + ")");
                text.AppendLine();
                text.AppendLine("| Reading | Value | Source |");
                text.AppendLine("|---|---|---|");
                text.AppendLine("| Adapter | " + (o.Adapter ?? "not reported") + " | DXGI |");
                text.AppendLine("| Desktop mode | " + o.Width + " × " + o.Height + (o.RefreshHz.HasValue ? " at " + o.RefreshHz.Value.ToString("0.###") + " Hz" : ", refresh not reported") + " | DXGI / DisplayConfig |");
                text.AppendLine("| Colour space | " + o.ColorSpaceName + " | DXGI output |");
                text.AppendLine("| Bits per colour | " + o.Bits + (o.BitsPerColorChannel.HasValue ? " (DXGI) · " + o.BitsPerColorChannel + " (DisplayConfig)" : " (DXGI)") + " | DXGI / DisplayConfig |");
                text.AppendLine("| Colour encoding | " + (o.ColorEncoding ?? "not reported") + " | DisplayConfig |");
                text.AppendLine("| Advanced colour flags | supported: " + Flag(o.AdvancedColorSupported) + " · enabled: " + Flag(o.AdvancedColorEnabled) + " · wide colour enforced: " + Flag(o.WideColorEnforced) + " | DisplayConfig |");
                text.AppendLine("| Windows colour mode (derived) | " + o.WindowsColorMode + " | DisplayConfig flags |");
                text.AppendLine("| SDR white level in HDR | " + (o.SdrWhiteNits.HasValue ? o.SdrWhiteNits.Value.ToString("0") + " nits" : "not reported") + " | DisplayConfig |");
                text.AppendLine("| Luminance (min / max / full-frame) | " + o.MinLuminance.ToString("0.####") + " / " + o.MaxLuminance.ToString("0") + " / " + o.FullFrameLuminance.ToString("0") + " nits | DXGI output (from EDID/driver) |");
                text.AppendLine();
                if (o.Edid != null) { text.AppendLine("EDID, as advertised by the display:"); text.AppendLine(); text.AppendLine("```"); text.Append(o.Edid.Summary); text.AppendLine("```"); }
                else text.AppendLine("EDID: " + (o.EdidError ?? "not available") + ".");
            }
            text.AppendLine();
            text.AppendLine("## Measured: audio render endpoints");
            if (Endpoints.Count == 0) text.AppendLine("\nNo active render endpoint was reported.");
            foreach (var e in Endpoints) {
                text.AppendLine();
                text.AppendLine("### " + e.Name + (e.IsDefault ? " — default" : ""));
                text.AppendLine();
                text.AppendLine("- Form factor: " + e.FormFactor + (e.DigitalDisplay ? " (HDMI/DisplayPort audio)" : ""));
                text.AppendLine("- Shared-mode mix format: " + (e.MixFormat ?? "not reported"));
                text.AppendLine("- Device format: " + (e.DeviceFormat ?? "not reported"));
                text.AppendLine("- Spatial audio API: " + (e.DynamicObjects.HasValue ? e.DynamicObjects + " dynamic objects" : "not available on this endpoint") + (e.StaticObjectMask.HasValue ? " · static object mask 0x" + e.StaticObjectMask.Value.ToString("X") : ""));
                text.AppendLine("- Driver accepts (exclusive-mode query) these PCM formats:");
                if (e.ExclusivePcm.Count == 0) text.AppendLine("  - none reported");
                foreach (string line in e.ExclusivePcm) text.AppendLine("  - " + line);
                text.AppendLine("- Driver accepts these encoded (IEC 61937) transports: " + (e.Encoded.Count == 0 ? "none" : String.Join(", ", e.Encoded)));
                if (e.Error != null) text.AppendLine("- Note: " + e.Error);
            }
            text.AppendLine();
            text.AppendLine("A driver accepting a format query is a capability reading. The submitted stream and what the receiver decodes are separate observations.");
            text.AppendLine();
            text.AppendLine("## Manual observations (fill in; leave blank if not observed)");
            text.AppendLine();
            text.AppendLine("| Evidence | Result |");
            text.AppendLine("|---|---|");
            text.AppendLine("| Physical route (laptop → … → TV) and cable/hub types | |");
            text.AppendLine("| TV model and selected HDMI input / input mode (e.g. enhanced) | |");
            text.AppendLine("| TV signal or info screen: resolution, refresh, HDR format, colour depth | |");
            text.AppendLine("| Receiver signal screen: input format, e.g. Dolby TrueHD / Atmos, DTS:X, PCM | |");
            text.AppendLine("| Windows display settings: signal mode, bit depth, colour format, HDR on/off | |");
            text.AppendLine("| Unplug/reconnect result: route loss, recovery, fallback | |");
            text.AppendLine();
            text.AppendLine("## Playback runs (one row per source and output mode)");
            text.AppendLine();
            text.AppendLine("| Source (no private paths) | Requested | Observed decoder / renderer / submitted audio (app Diagnostics) | Receiver / TV confirmed | Fallback or loss | Duration, drops, sync |");
            text.AppendLine("|---|---|---|---|---|---|");
            text.AppendLine("| | | | | | |");
            return text.ToString();
        }

        static string Flag(bool? value) { return value.HasValue ? (value.Value ? "yes" : "no") : "not reported"; }
    }
}
