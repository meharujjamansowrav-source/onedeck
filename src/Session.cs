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
            string a = "--user-data-dir=\"" + Store.DirOf(p) + "\" --no-first-run --no-default-browser-check --restore-last-session --disable-background-mode"; // no process left behind once it is switched off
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
            AskWhereToSave();

            string a = BaseArgs(Profile) + string.Format(" --window-position={0},{1} --window-size={2},{3}", area.Left, area.Top, area.Width, area.Height);

            string url = Store.CleanUrl(Profile.StartUrl);
            if (Profile.Fresh && !string.IsNullOrEmpty(url)) a += " \"" + url + "\"";
            foreach (string id in Profile.PendingExtensions) a += " \"" + StoreUrl(id) + "\"";
            Proc = Process.Start(new ProcessStartInfo(Store.BrowserPath(Profile), a) { UseShellExecute = false });
        }

        // New profiles ask for a place and a name for every download. Once the browser holds a value of its own, the user's choice stands.
        void AskWhereToSave()
        {
            string dir = Path.Combine(Store.DirOf(Profile), "Default"), file = Path.Combine(dir, "Preferences");
            try
            {
                Directory.CreateDirectory(dir);
                string before = File.Exists(file) ? File.ReadAllText(file) : "{}", after = WithDownloadPrompt(before);
                if (after == before) return;
                File.WriteAllText(file + ".new", after);
                if (File.Exists(file)) File.Replace(file + ".new", file, null); else File.Move(file + ".new", file);
            }
            catch (IOException) { } // the browser still opens, just with its own default
            catch (UnauthorizedAccessException) { }
        }

        // Adds the setting as text, because reading and rewriting the whole file could change its other numbers.
        public static string WithDownloadPrompt(string json)
        {
            const string setting = "\"prompt_for_download\":true";
            int depth = 0, first = -1, inside = -1;
            string key = null, section = null;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '"')
                {
                    int from = i + 1;
                    for (i++; i < json.Length && json[i] != '"'; i++) if (json[i] == '\\') i++;
                    if (i >= json.Length) return json;
                    int next = i + 1;
                    while (next < json.Length && char.IsWhiteSpace(json[next])) next++;
                    if (next >= json.Length || json[next] != ':') continue;
                    key = json.Substring(from, i - from);
                    if (depth == 1) section = key;
                    if (depth == 2 && section == "download" && key == "prompt_for_download") return json;
                }
                else if (c == '{' || c == '[')
                {
                    depth++;
                    if (depth == 1) { if (c != '{') return json; first = i + 1; }
                    if (depth == 2 && section == "download" && c == '{') inside = i + 1;
                }
                else if (c == '}' || c == ']') depth--;
            }
            if (first < 0 || depth != 0) return json; // not a file this understands
            int at = inside >= 0 ? inside : first, look = at;
            while (char.IsWhiteSpace(json[look])) look++;
            return json.Insert(at, (inside >= 0 ? setting : "\"download\":{" + setting + "}") + (json[look] == '}' ? "" : ","));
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
