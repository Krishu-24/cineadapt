using System;
using System.IO;

namespace CineAdapt.Windows {
    // `CineAdapt.Checks.exe baseline`: records the connected displays and audio endpoints as a
    // run record in WindowsBuild. Read-only; no system setting changes and no media is opened.
    internal static class BaselineCommand {
        internal static int Run() {
            var baseline = HardwareInventory.Read();
            string markdown = baseline.Markdown();
            string stamp = baseline.Taken.ToString("yyyyMMdd-HHmmss");
            File.WriteAllText(Path.Combine(Runtime.Root, "hdmi-baseline.md"), markdown);
            File.WriteAllText(Path.Combine(Runtime.Root, "hdmi-baseline-" + stamp + ".md"), markdown);
            return baseline.HasDigitalRoute ? 0 : 3;
        }
    }
}
