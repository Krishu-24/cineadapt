using System;
using System.IO;

namespace CineAdapt.Windows {
    // Development checks and tools. Results go to files beside the exe (WindowsBuild), as before.
    internal static class Program {
        [STAThread]
        static int Main(string[] args) {
            Native.SetErrorMode(0x0001 | 0x0002 | 0x8000);
            Native.WerSetFlags(32);
            string command = args.Length > 0 ? args[0] : "";
            switch (command) {
                case "self-test":
                    return Checks.Run();
                case "isolation":
                    return Checks.RunIsolation();
                case "skip":
                    return Checks.RunSkip();
                case "scan":
                    if (args.Length == 5)
                        return FrameDump.Scan(args[1], Double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), Double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture), Double.Parse(args[4], System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "frames":
                    if (args.Length == 4)
                        return FrameDump.Run(args[1], Double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), Double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "objects":
                    return Checks.RunObjects();
                case "scale":
                    return Checks.RunScale();
                case "build-objects":
                    return ObjectBuild.Run();
                case "new-runtime-key":
                    if (args.Length == 2)
                        return RuntimeSigning.NewKey(args[1]);
                    break;
                case "sign-runtime":
                    if (args.Length == 2)
                        return RuntimeSigning.Sign(args[1]);
                    break;
                case "baseline":
                    return BaselineCommand.Run();
                case "dolby-vision":
                    if (args.Length == 2 || args.Length == 3)
                        return DolbyVisionCheck.Run(args[1], args.Length == 3 ? args[2] : null);
                    break;
                case "audio-passthrough":
                    if (args.Length >= 2) {
                        int seconds; double startAt;
                        return AudioPassthroughCheck.Run(args[1], args.Length >= 3 && Int32.TryParse(args[2], out seconds) && seconds > 0 && seconds <= 120 ? seconds : 20, args.Length >= 4 ? args[3] : null, args.Length >= 5 && Double.TryParse(args[4], out startAt) && startAt >= 0 ? startAt : 900, args.Length == 6 ? args[5] : null);
                    }
                    break;
                case "library-selection":
                    if (args.Length == 2 || (args.Length == 3 && args[2] == "metadata-only"))
                        return LibrarySelectionCheck.Run(args[1], args.Length == 3);
                    break;
                case "player-freeze":
                    if (args.Length >= 3) return PlayerFreezeCheck.Run(args[1], args[2], args.Length >= 4 ? args[3] : null);
                    break;
                case "responsiveness":
                    if (args.Length == 2) return ResponsivenessCheck.Run(args[1]);
                    break;
                case "picture-switch":
                    if (args.Length == 2) return PictureSwitchCheck.Run(args[1]);
                    break;
                case "remote":
                    if (args.Length == 2) return RemoteCheck.Run(args[1]);
                    break;
                case "library-cards":
                    if (args.Length == 2) return LibraryCardsCheck.Run(args[1]);
                    break;
                case "probe-loop":
                    if (args.Length == 3) return ResponsivenessCheck.ProbeLoop(args[1], Int32.Parse(args[2]));
                    break;
                case "movies":
                    if (args.Length == 2)
                        return MovieCheck.Run(args[1]);
                    break;
            }
            File.WriteAllText(Path.Combine(Runtime.Root, "checks-usage.txt"), "Commands: self-test | skip | isolation | objects | scale | build-objects | baseline | dolby-vision <file> [display] | audio-passthrough <file> [seconds] [codec] [startSeconds] [display] | new-runtime-key <dir> | sign-runtime <key.pem> | player-freeze <file> <open|controls|audio|bitstream|pcm> [codec] | movies <folder>\r\n");
            return 2;
        }
    }
}
