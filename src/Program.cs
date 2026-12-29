using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows;

[assembly: AssemblyTitle("OneDeck")]
[assembly: AssemblyProduct("OneDeck")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace OneDeck
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            int code = Run();
            if (Setup.Restart != null) using (Process.Start(Setup.Restart)) { }
            return code;
        }

        static int Run()
        {
            string name = "OneDeck-" + Store.Root.ToLowerInvariant().Replace('\\', '/');
            // One copy per data folder: two would fight over the same browser windows.
            bool first;
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show"))
            using (new Mutex(true, name, out first))
            {
                if (Setup.Offer(first)) return 0;
                if (!first) { Native.AllowSetForegroundWindow(-1); show.Set(); return 0; }
                var app = new Application();
                MainWindow w = null;
                app.DispatcherUnhandledException += (s, e) =>
                {
                    try { File.AppendAllText(Path.Combine(Store.Root, "error.log"), DateTime.Now + "\r\n" + e.Exception + "\r\n\r\n"); } catch (IOException) { }
                    if (w != null) w.RevealAll();
                    MessageBox.Show("একটা সমস্যা হয়েছে: " + e.Exception.Message, "OneDeck");
                    e.Handled = w != null && w.IsLoaded;
                };
                w = new MainWindow();
                app.SessionEnding += delegate { w.WindowsIsClosing(); };
                ThreadPool.RegisterWaitForSingleObject(show, delegate { w.Dispatcher.BeginInvoke(new Action(w.Reappear)); }, null, -1, false);
                return app.Run(w);
            }
        }
    }
}
