using System;
using System.IO;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    internal static class Program {
        [STAThread]
        static int Main(string[] args) {
            Native.SetErrorMode(0x0001 | 0x0002 | 0x8000);
            Native.WerSetFlags(32);
            // Removes the helper AppContainers' folder grants and profiles (uninstall / reset).
            if (args.Length == 1 && args[0] == "--cleanup-sandbox") {
                int changed = SandboxedProcess.RevokeGrants(Runtime.Root);
                File.WriteAllText(Path.Combine(Runtime.Root, "cleanup-results.txt"), "Directories changed: " + changed + "\r\nGrants remaining: " + SandboxedProcess.HasGrants(Runtime.Root) + "\r\n");
                return SandboxedProcess.HasGrants(Runtime.Root) ? 1 : 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate (object sender, System.Threading.ThreadExceptionEventArgs e) {
                MessageBox.Show("CineAdapt could not complete that action. Close playback and retry.", "CineAdapt");
            };
            var application = new System.Windows.Application();
            application.Resources = (System.Windows.ResourceDictionary)Cinema.Resource("Styles.xaml");
            System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
            var library = new MacLibraryWindow();
            if (args.Length == 1 && args[0] == "--review-fixture")
                library.ContentRendered += delegate {
                    library.ReviewFixture();
                };
            // Development aid: open one movie directly (the same path the Open Movie dialog takes).
            if (args.Length == 2 && args[0] == "--review-movie")
                library.ContentRendered += delegate {
                    library.ReviewMovie(args[1]);
                };
            // Development aid: show one movie's card (with its marked-scene controls) without starting playback.
            if (args.Length == 2 && args[0] == "--review-card")
                library.ContentRendered += delegate {
                    library.ReviewCard(args[1]);
                };
            if (args.Length == 1 && args[0] == "--review-library")
                library.ContentRendered += delegate {
                    library.LoadSamples();
                };
            application.Run(library);
            return 0;
        }
    }
}
