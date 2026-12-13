using System;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    // Runs a check's window and keeps its thread's message loop alive for a short while after the window closes.
    //
    // The player's handlers await device reads and backend replies on the UI thread. One that is in flight when the window
    // closes resumes afterwards; if the message loop had already ended, that resume has no UI thread to run on and the process
    // dies (measured: "Invoke or BeginInvoke cannot be called on a control until the window handle has been created" after all
    // checks passed). The app's own loop outlives its player windows, so this matters only where a check ends the loop.
    internal static class MessageLoop {
        internal static void Run(Form window, int settleMilliseconds = 2000) {
            var context = new ApplicationContext();
            window.FormClosed += delegate {
                var settle = new Timer { Interval = settleMilliseconds };
                settle.Tick += delegate {
                    settle.Dispose();
                    context.ExitThread();
                };
                settle.Start();
            };
            window.Show();
            Application.Run(context);
        }
    }
}
