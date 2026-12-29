using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading.Tasks;

namespace OneDeck
{
    // One running browser process that belongs to one profile.
    public class Session
    {
        public readonly ProfileItem Profile;
        public Process Proc;
        public IntPtr Docked;                 // the window that sits next to the sidebar
        public List<IntPtr> Windows = new List<IntPtr>(); // every browser window, e.g. sign-in popups
        public IntPtr HookSystem, HookLocation;
        public string PendingUrl;             // opened as soon as the browser window is up
        public DateTime Started = DateTime.UtcNow;

        public Session(ProfileItem p) { Profile = p; }

        public bool Exited { get { try { return Proc == null || Proc.HasExited; } catch (Exception) { return true; } } }

        static string BaseArgs(ProfileItem p)
        {
            string a = "--user-data-dir=\"" + Store.DirOf(p) + "\" --no-first-run --no-default-browser-check --restore-last-session";
            string proxy = Store.CleanProxy(p.Proxy);
            if (!string.IsNullOrEmpty(proxy)) a += " --proxy-server=\"" + proxy + "\"";
            return a;
        }

        public void Start(RECT area)
        {
            Directory.CreateDirectory(Store.DirOf(Profile));
            Proc = FindRunning(Profile);
            if (Proc != null) return;
            HiddenBrowser.BringTabsBack(Profile);

            string a = BaseArgs(Profile) + string.Format(" --window-position={0},{1} --window-size={2},{3}", area.Left, area.Top, area.Width, area.Height);

            string url = Store.CleanUrl(Profile.StartUrl);
            if (Profile.Fresh && !string.IsNullOrEmpty(url)) a += " \"" + url + "\"";
            foreach (string id in Profile.PendingExtensions) a += " \"" + StoreUrl(id) + "\"";
            Proc = Process.Start(new ProcessStartInfo(Store.BrowserPath(Profile), a) { UseShellExecute = false });
        }

        // Asking the same profile to open a URL hands it to the browser that is already running.
        public void OpenUrl(string url)
        {
            string a = "--user-data-dir=\"" + Store.DirOf(Profile) + "\" \"" + url + "\"";
            using (Process.Start(new ProcessStartInfo(Store.BrowserPath(Profile), a) { UseShellExecute = false })) { }
        }

        // Reads the browser's "Continue where you left off" setting.
        public bool KeepsLogins()
        {
            foreach (string name in new[] { "Secure Preferences", "Preferences" })
            {
                try
                {
                    string f = Path.Combine(Store.DirOf(Profile), "Default", name);
                    if (File.Exists(f) && System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), "\"restore_on_startup\":1\\b")) return true;
                }
                catch (IOException) { }
            }
            return false;
        }

        public static string StoreUrl(string id) { return "https://chromewebstore.google.com/detail/" + id; }

        // Picks up browsers left running, for example after a crash of this app.
        public static Process FindRunning(ProfileItem p)
        {
            string marker = "--user-data-dir=\"" + Store.DirOf(p) + "\"";
            string exe = Path.GetFileName(Store.BrowserPath(p));
            using (var q = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='" + exe + "'"))
            using (var res = q.Get())
                foreach (ManagementBaseObject o in res)
                {
                    string cmd = o["CommandLine"] as string;
                    if (cmd == null || cmd.Contains("--type=") || cmd.IndexOf(marker, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try { return Process.GetProcessById((int)(uint)o["ProcessId"]); }
                    catch (ArgumentException) { }
                }
            return null;
        }

        public void RequestClose()
        {
            if (Exited) return;
            foreach (IntPtr h in Native.BrowserWindows((uint)Proc.Id)) Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        public async Task<bool> CloseAsync(int timeoutMs)
        {
            RequestClose();
            var sw = Stopwatch.StartNew();
            while (!Exited && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(150);
            return Exited;
        }
    }
}
