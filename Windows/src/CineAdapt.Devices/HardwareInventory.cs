using System;
using CineAdapt.Core;

namespace CineAdapt.Windows {
    // Collects the read-only hardware baseline. Never changes a setting or opens an audio stream.
    internal static class HardwareInventory {
        internal static HardwareBaseline Read() {
            var baseline = new HardwareBaseline { OperatingSystem = "Windows " + Environment.OSVersion.Version };
            try { baseline.Outputs.AddRange(DisplayProfiler.ReadOutputs()); } catch (Exception ex) { baseline.Error = "Display inventory failed (" + ex.GetType().Name + "). "; }
            try { baseline.Endpoints.AddRange(AudioProfiler.ReadEndpoints()); } catch (Exception ex) { baseline.Error += "Audio inventory failed (" + ex.GetType().Name + ")."; }
            return baseline;
        }
    }
}
