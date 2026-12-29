using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace OneDeck
{
    public class ProfileBackup
    {
        public ProfileItem Profile { get; set; }
        public string Bookmarks { get; set; }
        public List<string> Extensions { get; set; }
        public List<Dictionary<string, object>> Cookies { get; set; }
    }

    public class BackupFile
    {
        public int Version { get; set; }
        public string Created { get; set; }
        public List<ProfileBackup> Profiles { get; set; }
    }

    // Talks to a hidden instance of the user's own browser over private inherited pipes (no network port).
    // The browser encrypts cookies for this PC only, so it has to be the one that reads and writes them.
    class HiddenBrowser : IDisposable
    {
        readonly AnonymousPipeServerStream toChild = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        readonly AnonymousPipeServerStream fromChild = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        readonly Process proc;
        readonly ProfileItem profile;
        readonly MemoryStream pending = new MemoryStream();
        readonly HashSet<string> restored = new HashSet<string>(); // folders holding the user's own tabs
        int nextId;

        public HiddenBrowser(ProfileItem p)
        {
            profile = p;
            SetTabsAside(p);
            string a = "--headless=new --user-data-dir=\"" + Store.DirOf(p) + "\" --no-first-run --no-default-browser-check --disable-extensions"
                + " --remote-debugging-pipe --remote-debugging-io-pipes=" + toChild.GetClientHandleAsString() + "," + fromChild.GetClientHandleAsString()
                + " about:blank";
            proc = Process.Start(new ProcessStartInfo(Store.BrowserPath(p), a) { UseShellExecute = false, CreateNoWindow = true });
            toChild.DisposeLocalCopyOfClientHandle();
            fromChild.DisposeLocalCopyOfClientHandle();
        }

        // The hidden run would overwrite the list of open tabs, so it is moved away and put back afterwards.
        static string[] TabFolders(ProfileItem p)
        {
            string def = Path.Combine(Store.DirOf(p), "Default");
            return new[] { Path.Combine(def, "Sessions"), Path.Combine(def, "Sessions_Encrypted") };
        }

        static void SetTabsAside(ProfileItem p)
        {
            BringTabsBack(p);
            foreach (string tabs in TabFolders(p))
                if (Directory.Exists(tabs)) Directory.Move(tabs, tabs + ".keep");
        }

        // Also called when a profile is opened, in case a backup was interrupted.
        public static void BringTabsBack(ProfileItem p)
        {
            foreach (string tabs in TabFolders(p))
            {
                if (!Directory.Exists(tabs + ".keep")) continue;
                if (Directory.Exists(tabs)) Directory.Delete(tabs, true);
                Directory.Move(tabs + ".keep", tabs);
            }
        }
        public Dictionary<string, object> Call(string method, object args)
        {
            int id = ++nextId;
            byte[] msg = Encoding.UTF8.GetBytes(Store.Json().Serialize(new Dictionary<string, object> { { "id", id }, { "method", method }, { "params", args ?? new Dictionary<string, object>() } }) + "\0");
            toChild.Write(msg, 0, msg.Length); toChild.Flush();
            while (true)
            {
                var task = Task.Run(() => ReadMessage());
                if (!task.Wait(30000)) throw new TimeoutException("ব্রাউজার সাড়া দিচ্ছে না।");
                var m = Store.Json().Deserialize<Dictionary<string, object>>(task.Result);
                if (!m.ContainsKey("id") || Convert.ToInt32(m["id"]) != id) continue;
                if (m.ContainsKey("error")) throw new InvalidOperationException(method + ": " + ((Dictionary<string, object>)m["error"])["message"]);
                return (Dictionary<string, object>)m["result"];
            }
        }

        readonly byte[] buf = new byte[65536];
        int bufPos, bufLen;
        string ReadMessage()
        {
            pending.SetLength(0);
            while (true)
            {
                if (bufPos == bufLen)
                {
                    bufLen = fromChild.Read(buf, 0, buf.Length); bufPos = 0;
                    if (bufLen == 0) throw new EndOfStreamException("ব্রাউজার চালু করা যায়নি।");
                }
                int end = Array.IndexOf(buf, (byte)0, bufPos, bufLen - bufPos);
                int stop = end < 0 ? bufLen : end;
                pending.Write(buf, bufPos, stop - bufPos);
                bufPos = end < 0 ? bufLen : end + 1;
                if (end >= 0) return Encoding.UTF8.GetString(pending.ToArray());
            }
        }

        public void Dispose()
        {
            // Browser.close flushes cookies to disk before exiting.
            try { Call("Browser.close", null); } catch (Exception) { }
            if (!proc.WaitForExit(15000)) { try { proc.Kill(); } catch (InvalidOperationException) { } }
            proc.Dispose(); toChild.Dispose(); fromChild.Dispose(); pending.Dispose();
            for (int i = 0; ; i++)
            {
                try
                {
                    // A profile that had no tabs before (a restore) must not gain the hidden run's blank one.
                    foreach (string tabs in TabFolders(profile))
                        if (Directory.Exists(tabs) && !Directory.Exists(tabs + ".keep") && !restored.Contains(tabs)) Directory.Delete(tabs, true);
                        else restored.Add(tabs);
                    BringTabsBack(profile);
                    return;
                }
                catch (IOException) { if (i == 10) return; } // opening the profile tries again
                catch (UnauthorizedAccessException) { if (i == 10) return; }
                System.Threading.Thread.Sleep(200);
            }
        }
    }
    public static class Backup
    {
        // Built into the browser, so there is nothing to reinstall.
        static readonly HashSet<string> BuiltIn = new HashSet<string> { "nmmhkkegccagdldgiimedpiccmgmieda", "ghbmnnjooekpmoecnnnilnnbdlolhkhi", "jmjflgjpcpepeafmmgdpfkogkghcpiha" };
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("ONEDECK1");
        static readonly byte[] KeyMagic = Encoding.ASCII.GetBytes("ONEDECK2");
        const int Iterations = 600000;

        // Every profile's browser must be closed before calling this.
        public static int Create(IList<ProfileItem> profiles, string file, string password, Action<string> progress)
        {
            var b = new BackupFile { Version = 1, Created = DateTime.UtcNow.ToString("o"), Profiles = new List<ProfileBackup>() };
            int cookies = 0;
            foreach (var p in profiles)
            {
                progress(p.Name);
                var pb = Capture(p);
                cookies += pb.Cookies.Count;
                b.Profiles.Add(pb);
            }
            byte[] data = Encrypt(Encoding.UTF8.GetBytes(Store.Json().Serialize(b)), password);
            string tmp = file + ".tmp";
            File.WriteAllBytes(tmp, data);
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
            return cookies;
        }

        // Everything needed to bring one profile back elsewhere. Its browser must be closed.
        public static ProfileBackup Capture(ProfileItem p)
        {
                var pb = new ProfileBackup { Profile = p, Extensions = new List<string>(), Cookies = new List<Dictionary<string, object>>() };
                string def = Path.Combine(Store.DirOf(p), "Default");
                if (Directory.Exists(def))
                {
                    string bm = Path.Combine(def, "Bookmarks"), ext = Path.Combine(def, "Extensions");
                    if (File.Exists(bm)) pb.Bookmarks = File.ReadAllText(bm, Encoding.UTF8);
                    if (Directory.Exists(ext))
                        pb.Extensions = Directory.GetDirectories(ext).Select(Path.GetFileName).Where(n => ValidExtension(n) && !BuiltIn.Contains(n)).ToList();
                    using (var h = new HiddenBrowser(p))
                    {
                        var list = (System.Collections.IEnumerable)h.Call("Storage.getCookies", null)["cookies"];
                        pb.Cookies = list.Cast<Dictionary<string, object>>().ToList();
                    }
                }
                return pb;
        }

        public static BackupFile Open(string file, string password)
        {
            return Store.Json().Deserialize<BackupFile>(Encoding.UTF8.GetString(Decrypt(File.ReadAllBytes(file), password)));
        }

        // Adds profiles that are not here yet; existing ones are left untouched. Returns the restored ones.
        public static List<ProfileItem> Restore(BackupFile b, AppData data, Action<string> progress)
        {
            var done = new List<ProfileItem>();
            foreach (var pb in b.Profiles)
            {
                if (pb.Profile == null || data.Profiles.Any(x => x.Id == pb.Profile.Id)) continue;
                progress(pb.Profile.Name);
                var p = Prepare(pb);
                if (p == null) continue;
                data.Profiles.Add(p);
                Store.Save(data);
                done.Add(p);
            }
            return done;
        }

        // Writes one profile's data to disk. The caller adds the returned profile to the list.
        public static ProfileItem Prepare(ProfileBackup pb)
        {
                var p = pb.Profile;
                if (p == null || !Store.ValidId(p.Id)) return null;
                p.Proxy = Store.CleanProxy(p.Proxy) ?? "";
                p.StartUrl = Store.CleanUrl(p.StartUrl) ?? "";
                var browsers = Store.Browsers();
                if (!browsers.Any(x => x.Key == p.Browser)) p.Browser = browsers[0].Key;
                p.Fresh = true;
                p.PendingExtensions = (pb.Extensions ?? new List<string>()).Where(ValidExtension).ToList();

                string def = Path.Combine(Store.DirOf(p), "Default");
                Directory.CreateDirectory(def);
                if (pb.Bookmarks != null) File.WriteAllText(Path.Combine(def, "Bookmarks"), pb.Bookmarks, new UTF8Encoding(false));
                if (pb.Cookies != null && pb.Cookies.Count > 0)
                    using (var h = new HiddenBrowser(p)) SetCookies(h, pb.Cookies.Select(ToParam).ToList());
                return p;
        }

        // Brings newer logins from another PC into a profile that is already here. Its browser must be closed.
        // Logins are only added or refreshed, never removed.
        public static void Merge(ProfileBackup pb, ProfileItem p)
        {
            string def = Path.Combine(Store.DirOf(p), "Default");
            Directory.CreateDirectory(def);
            if (pb.Bookmarks != null) File.WriteAllText(Path.Combine(def, "Bookmarks"), pb.Bookmarks, new UTF8Encoding(false));
            if (pb.Cookies != null && pb.Cookies.Count > 0)
                using (var h = new HiddenBrowser(p)) SetCookies(h, pb.Cookies.Select(ToParam).ToList());
        }

        static bool ValidExtension(string id) { return id != null && id.Length == 32 && id.All(c => c >= 'a' && c <= 'p'); }

        static void SetCookies(HiddenBrowser h, List<Dictionary<string, object>> list)
        {
            // One bad cookie rejects its whole batch, so narrow down to skip only that one.
            if (list.Count == 0) return;
            try { h.Call("Storage.setCookies", new Dictionary<string, object> { { "cookies", list } }); }
            catch (InvalidOperationException)
            {
                if (list.Count == 1) return;
                int half = list.Count / 2;
                SetCookies(h, list.Take(half).ToList());
                SetCookies(h, list.Skip(half).ToList());
            }
        }

        static Dictionary<string, object> ToParam(Dictionary<string, object> c)
        {
            var o = new Dictionary<string, object>();
            foreach (string k in new[] { "name", "value", "path", "httpOnly", "secure", "sameSite", "priority", "sourceScheme", "sourcePort", "partitionKey" })
                if (c.ContainsKey(k)) o[k] = c[k];
            string domain = (string)c["domain"];
            // A leading dot means the cookie covers subdomains; otherwise it must stay tied to the exact host.
            if (domain.StartsWith(".")) o["domain"] = domain;
            else o["url"] = (Convert.ToBoolean(c["secure"]) ? "https://" : "http://") + domain + c["path"];
            if (c.ContainsKey("expires") && Convert.ToDouble(c["expires"]) > 0) o["expires"] = c["expires"];
            // Without an end date the browser would drop the login before the profile is ever opened.
            else o["expires"] = (DateTime.UtcNow.AddDays(30) - new DateTime(1970, 1, 1)).TotalSeconds;
            return o;
        }

        // Layout: magic | salt(16) | iv(16) | AES-256-CBC(gzip data) | HMAC-SHA256 of everything before it
        public static byte[] Encrypt(byte[] plain, string password)
        {
            byte[] salt = RandomBytes(16), ek, mk;
            Keys(password, salt, out ek, out mk);
            return Seal(Magic, salt, plain, ek, mk);
        }

        // With a random key there is nothing to guess, so the slow password step is not needed.
        public static byte[] Encrypt(byte[] plain, byte[] key)
        {
            return Seal(KeyMagic, RandomBytes(16), plain, key.Take(32).ToArray(), key.Skip(32).ToArray());
        }

        public static byte[] RandomBytes(int n)
        {
            var b = new byte[n];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return b;
        }

        public static bool UsesPassword(byte[] file) { return file.Length >= 8 && file.Take(8).SequenceEqual(Magic); }

        static byte[] Seal(byte[] magic, byte[] salt, byte[] plain, byte[] ek, byte[] mk)
        {
            byte[] iv = RandomBytes(16);
            using (var zip = new MemoryStream())
            {
                using (var gz = new GZipStream(zip, CompressionMode.Compress, true)) gz.Write(plain, 0, plain.Length);
                byte[] body;
                using (var aes = Aes.Create())
                using (var enc = aes.CreateEncryptor(ek, iv)) body = enc.TransformFinalBlock(zip.ToArray(), 0, (int)zip.Length);
                byte[] all = magic.Concat(salt).Concat(iv).Concat(body).ToArray();
                using (var mac = new HMACSHA256(mk)) return all.Concat(mac.ComputeHash(all)).ToArray();
            }
        }

        public static byte[] Decrypt(byte[] file, string password)
        {
            if (file.Length < 88 || !UsesPassword(file)) throw new InvalidDataException("এটা OneDeck-এর ব্যাকআপ ফাইল নয়।");
            byte[] ek, mk; Keys(password, file.Skip(8).Take(16).ToArray(), out ek, out mk);
            return Unseal(file, ek, mk);
        }

        public static byte[] Decrypt(byte[] file, byte[] key)
        {
            if (file.Length < 88 || !file.Take(8).SequenceEqual(KeyMagic)) throw new InvalidDataException("Drive-এর ফাইলটা পড়া যাচ্ছে না। OneDeck আপডেট করে আবার চেষ্টা করুন।");
            return Unseal(file, key.Take(32).ToArray(), key.Skip(32).ToArray());
        }

        static byte[] Unseal(byte[] file, byte[] ek, byte[] mk)
        {
            byte[] iv = file.Skip(24).Take(16).ToArray();
            int n = file.Length - 32;
            using (var mac = new HMACSHA256(mk))
            {
                byte[] sum = mac.ComputeHash(file, 0, n);
                int diff = 0;
                for (int i = 0; i < 32; i++) diff |= sum[i] ^ file[n + i];
                if (diff != 0) throw new CryptographicException("পাসওয়ার্ড ভুল, অথবা ফাইলটা নষ্ট।");
            }
            using (var aes = Aes.Create())
            using (var dec = aes.CreateDecryptor(ek, iv))
            using (var gz = new GZipStream(new MemoryStream(dec.TransformFinalBlock(file, 40, n - 40)), CompressionMode.Decompress))
            using (var o = new MemoryStream()) { gz.CopyTo(o); return o.ToArray(); }
        }

        static void Keys(string password, byte[] salt, out byte[] enc, out byte[] mac)
        {
            using (var k = new Rfc2898DeriveBytes(password, salt, Iterations, HashAlgorithmName.SHA256)) { enc = k.GetBytes(32); mac = k.GetBytes(32); }
        }
    }
}
