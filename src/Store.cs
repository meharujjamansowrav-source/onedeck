using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace OneDeck
{
    public class ProfileItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Color { get; set; }
        public string StartUrl { get; set; }
        public string Proxy { get; set; }
        public string Browser { get; set; }
        // Extensions to offer again the first time a restored profile is opened.
        public List<string> PendingExtensions { get; set; }
        // True until the first open, which is when the start page is shown.
        public bool Fresh { get; set; }
        public string LastWork { get; set; }  // yyyy-MM-dd, see Work.cs
        public int EveryDays { get; set; }    // due again after this many days; 0 = no reminder
        public ProfileItem() { PendingExtensions = new List<string>(); }
    }

    public class AppData
    {
        public List<ProfileItem> Profiles { get; set; }
        public string LastId { get; set; }
        public bool Compact { get; set; }
        public List<string> Unsynced { get; set; }   // changed since they were last sent to Drive
        public List<string> Deleted { get; set; }    // to be removed from Drive
        public Dictionary<string, string> Seen { get; set; } // profile id -> checksum of the Drive copy this PC last sent or fetched
        public string SyncError { get; set; }
        public string Theme { get; set; }           // "white" or "dark"; null (dark) until chosen
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public List<string> Off { get; set; }       // switched off on this PC: not opened at startup
        public AppData() { Off = new List<string>(); Profiles = new List<ProfileItem>(); Unsynced = new List<string>(); Deleted = new List<string>(); Seen = new Dictionary<string, string>(); }
    }

    public class BrowserInfo
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public override string ToString() { return Name; } // what the engine box shows
    }

    public static class Store
    {
        public static readonly string Root = Environment.GetEnvironmentVariable("ONEDECK_DATA")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDeck");
        public static readonly string[] Colors = { "#7C6CF0", "#E8694A", "#1FA58A", "#CC5FC0", "#C98A12", "#DB4F74", "#2E93C4", "#5E8F3A" };
        static string FilePath { get { return Path.Combine(Root, "onedeck.json"); } }

        public static AppData Load()
        {
            Directory.CreateDirectory(Root);
            if (!File.Exists(FilePath)) return new AppData();
            try { return Json().Deserialize<AppData>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new AppData(); }
            catch (Exception)
            {
                // Keep the unreadable file so nothing is lost, and fall back to the previous save.
                File.Copy(FilePath, FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                string bak = FilePath + ".bak";
                if (File.Exists(bak)) return Json().Deserialize<AppData>(File.ReadAllText(bak, Encoding.UTF8)) ?? new AppData();
                return new AppData();
            }
        }

        public static void Save(AppData d)
        {
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, Json().Serialize(d), new UTF8Encoding(false));
            // Another program, such as a virus scanner, may be reading the file for a moment.
            for (int tries = 1; ; tries++)
                try { if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".bak"); else File.Move(tmp, FilePath); return; }
                catch (IOException) { if (tries == 5) throw; System.Threading.Thread.Sleep(40); }
        }

        public static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };
        }

        public static string DirOf(ProfileItem p)
        {
            // Ids can come from a backup file, so never let one point outside the data folder.
            if (!ValidId(p.Id)) throw new InvalidDataException("Invalid profile id");
            return Path.Combine(Root, "profiles", p.Id);
        }

        public static bool ValidId(string id) { return id != null && Regex.IsMatch(id, "^[a-f0-9]{32}$"); }

        public static List<BrowserInfo> Browsers()
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var found = new List<BrowserInfo>();
            var defs = new[] {
                new[] { "chrome", "Google Chrome", @"Google\Chrome\Application\chrome.exe" },
                new[] { "edge", "Microsoft Edge", @"Microsoft\Edge\Application\msedge.exe" },
                new[] { "brave", "Brave", @"BraveSoftware\Brave-Browser\Application\brave.exe" } };
            foreach (var d in defs)
            {
                string path = new[] { pf, pf86, local }.Select(b => Path.Combine(b, d[2])).FirstOrDefault(File.Exists);
                if (path != null) found.Add(new BrowserInfo { Key = d[0], Name = d[1], Path = path });
            }
            return found;
        }

        public static string BrowserPath(ProfileItem p)
        {
            var b = Browsers().FirstOrDefault(x => x.Key == p.Browser);
            if (b == null) throw new FileNotFoundException("এই প্রোফাইলের ব্রাউজার (" + p.Browser + ") পিসিতে পাওয়া যায়নি।");
            return b.Path;
        }

        // Returns null when the text is not a usable proxy address. Empty means "no proxy".
        public static string CleanProxy(string s)
        {
            s = (s ?? "").Trim();
            if (s == "") return "";
            if (!s.Contains("://")) s = "http://" + s;
            return Regex.IsMatch(s, @"^(http|https|socks4|socks5)://[A-Za-z0-9.\-]+:\d{1,5}$") ? s : null;
        }

        public static string CleanUrl(string s)
        {
            s = (s ?? "").Trim();
            if (s == "") return "";
            if (!s.Contains("://")) s = "https://" + s;
            Uri u;
            if (!Uri.TryCreate(s, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) return null;
            return u.AbsoluteUri;
        }
    }
}
