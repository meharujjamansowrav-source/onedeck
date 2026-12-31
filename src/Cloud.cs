using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OneDeck
{
    public class CloudIndex { public List<string> Order { get; set; } }

    // Keeps one encrypted file per profile in the app's private folder in the user's own Google Drive.
    // The files are encrypted, and the key sits in that same folder: whoever can sign in to the Google account can open them.
    public class Cloud
    {
        public static string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
        public static string TokenUrl = "https://oauth2.googleapis.com/token";
        public static string RevokeUrl = "https://oauth2.googleapis.com/revoke";
        public static string ApiUrl = "https://www.googleapis.com";
        public static Action<string> OpenBrowser = url => { using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { } };
        const string Scope = "openid email https://www.googleapis.com/auth/drive.appdata";
        const string IndexName = "index.onedeck", KeyName = "key.onedeck";

        static string ClientPath { get { return Path.Combine(Store.Root, "google-client.json"); } }
        static string StatePath { get { return Path.Combine(Store.Root, "cloud.dat"); } }
        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        static Cloud() { ServicePointManager.DefaultConnectionLimit = 8; }

        public string Email = "", Password = "";
        byte[] key;
        string refresh = "", access = "";
        readonly object tokenLock = new object();
        DateTime accessUntil;

        // ---------- setup and saved state ----------

        // A build can carry its own client file, so that other PCs need no setup.
        static string ClientText()
        {
            if (File.Exists(ClientPath)) return File.ReadAllText(ClientPath);
            using (var s = typeof(Cloud).Assembly.GetManifestResourceStream("client.json"))
                return s == null ? null : new StreamReader(s).ReadToEnd();
        }
        public static bool HasClient { get { return ClientText() != null; } }

        public static void SaveClient(string file)
        {
            if (new FileInfo(file).Length > 100000) throw new InvalidDataException("এটা Google-এর client ফাইল নয়।");
            string text = File.ReadAllText(file);
            ReadClient(text);
            File.WriteAllText(ClientPath, text);
        }

        static Dictionary<string, object> ReadClient(string text)
        {
            Dictionary<string, object> d = null;
            try { d = Store.Json().Deserialize<Dictionary<string, object>>(text); } catch (ArgumentException) { }
            object o;
            if (d == null || !d.TryGetValue("installed", out o) || !(o is Dictionary<string, object>) || !((Dictionary<string, object>)o).ContainsKey("client_id"))
                throw new InvalidDataException("এটা \"Desktop app\" ধরনের client ফাইল নয়। Google থেকে নামানো JSON ফাইলটা দিন।");
            return (Dictionary<string, object>)o;
        }

        // Null when nobody is signed in. The saved state can be read only by this Windows user.
        public static Cloud Load()
        {
            if (!File.Exists(StatePath) || !HasClient) return null;
            try
            {
                var d = Store.Json().Deserialize<Dictionary<string, string>>(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(StatePath), null, DataProtectionScope.CurrentUser)));
                return new Cloud { Email = d["email"], Password = d["password"], refresh = d["refresh"], key = d.ContainsKey("key") ? Convert.FromBase64String(d["key"]) : null };
            }
            catch (CryptographicException) { return null; }
        }

        bool gone;
        public void Save()
        {
            if (gone) return;
            var d = new Dictionary<string, string> { { "email", Email }, { "password", Password }, { "refresh", refresh } };
            if (key != null) d["key"] = Convert.ToBase64String(key);
            string s = Store.Json().Serialize(d);
            File.WriteAllBytes(StatePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));
        }

        // Leaves the encrypted copies in Drive so they can be used again later.
        public void SignOut()
        {
            gone = true;
            if (File.Exists(StatePath)) File.Delete(StatePath);
            try { using (http.PostAsync(RevokeUrl, Form("token", refresh)).Result) { } } catch (AggregateException) { }
        }

        public const string Expired = "Google-এর অনুমতির মেয়াদ শেষ। আবার Gmail দিয়ে লগইন করুন।";

        // ---------- sign in ----------

        static string Url64(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
        static string RandomText() { var b = new byte[32]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return Url64(b); }

        static FormUrlEncodedContent Form(params string[] kv)
        {
            var l = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < kv.Length; i += 2) l.Add(new KeyValuePair<string, string>(kv[i], kv[i + 1]));
            return new FormUrlEncodedContent(l);
        }

        // Google does not allow sign-in inside other apps' windows, so this opens the normal browser and waits for the answer.
        public static Cloud SignIn(CancellationToken cancel)
        {
            var client = ReadClient(ClientText());
            string verifier = RandomText(), state = RandomText(), challenge;
            using (var sha = SHA256.Create()) challenge = Url64(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                string redirect = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
                OpenBrowser(AuthUrl + "?response_type=code&access_type=offline&prompt=consent&code_challenge_method=S256&code_challenge=" + challenge + "&state=" + state
                    + "&client_id=" + Uri.EscapeDataString((string)client["client_id"]) + "&redirect_uri=" + Uri.EscapeDataString(redirect) + "&scope=" + Uri.EscapeDataString(Scope));
                string code = WaitForCode(listener, state, cancel);
                var t = Token(client, "grant_type", "authorization_code", "code", code, "code_verifier", verifier, "redirect_uri", redirect);
                if (!t.ContainsKey("refresh_token")) throw new InvalidOperationException("Google থেকে পুরো অনুমতি আসেনি। আবার লগইন করুন।");
                if (!((string)t["scope"]).Contains("drive.appdata")) throw new InvalidOperationException("Google-এর পেজে Drive-এর অনুমতির ঘরে টিক দিতে হবে। আবার লগইন করুন।");
                var c = new Cloud { refresh = (string)t["refresh_token"] };
                c.Use(t);
                c.Email = EmailFrom((string)t["id_token"]);
                return c;
            }
            finally { listener.Stop(); }
        }

        static string WaitForCode(TcpListener listener, string state, CancellationToken cancel)
        {
            var until = DateTime.UtcNow.AddMinutes(5);
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (DateTime.UtcNow > until) throw new TimeoutException("লগইনের সময় শেষ। আবার চেষ্টা করুন।");
                if (!listener.Pending()) { Thread.Sleep(100); continue; }
                using (var c = listener.AcceptTcpClient())
                {
                    c.ReceiveTimeout = 3000;
                    string line;
                    try { line = new StreamReader(c.GetStream(), Encoding.ASCII).ReadLine() ?? ""; } catch (IOException) { continue; }
                    string[] parts = line.Split(' ');
                    int q = parts.Length > 1 ? parts[1].IndexOf('?') : -1;
                    var args = q < 0 ? new System.Collections.Specialized.NameValueCollection() : System.Web.HttpUtility.ParseQueryString(parts[1].Substring(q));
                    bool ours = args["state"] == state; // anything else is not the answer to this sign-in
                    string text = !ours ? "" : args["code"] != null ? "লগইন হয়েছে। এই ট্যাব বন্ধ করে OneDeck-এ ফিরে যান।" : "লগইন বাতিল হয়েছে।";
                    byte[] body = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>OneDeck</title><body style='font:20px Segoe UI,Nirmala UI;background:#0B1726;color:#EAF5FF;display:grid;place-items:center;height:90vh'>" + text);
                    byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + (ours ? "200 OK" : "404 Not Found") + "\r\nContent-Type: text/html; charset=utf-8\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n\r\n");
                    try { c.GetStream().Write(head, 0, head.Length); c.GetStream().Write(body, 0, body.Length); } catch (IOException) { }
                    if (!ours) continue;
                    if (args["code"] == null) throw new OperationCanceledException("লগইন বাতিল হয়েছে।");
                    return args["code"];
                }
            }
        }

        static Dictionary<string, object> Token(Dictionary<string, object> client, params string[] kv)
        {
            var all = kv.Concat(new[] { "client_id", (string)client["client_id"] });
            if (client.ContainsKey("client_secret")) all = all.Concat(new[] { "client_secret", (string)client["client_secret"] });
            using (var r = http.PostAsync(TokenUrl, Form(all.ToArray())).Result)
            {
                string s = r.Content.ReadAsStringAsync().Result;
                if (r.IsSuccessStatusCode) return Store.Json().Deserialize<Dictionary<string, object>>(s);
                if (s.Contains("invalid_grant")) throw new UnauthorizedAccessException(Expired);
                throw new InvalidOperationException("Google লগইন হয়নি (" + (int)r.StatusCode + ")।");
            }
        }

        void Use(Dictionary<string, object> t) { access = (string)t["access_token"]; accessUntil = DateTime.UtcNow.AddSeconds(Convert.ToInt32(t["expires_in"]) - 60); }

        // The token came straight from Google over HTTPS and is used only as a label.
        static string EmailFrom(string idToken)
        {
            string p = idToken.Split('.')[1].Replace('-', '+').Replace('_', '/');
            p = p.PadRight(p.Length + (4 - p.Length % 4) % 4, '=');
            return (string)Store.Json().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Convert.FromBase64String(p)))["email"];
        }

        // ---------- Drive files ----------

        byte[] Send(HttpMethod method, string path, HttpContent body)
        {
            lock (tokenLock) if (DateTime.UtcNow >= accessUntil) Use(Token(ReadClient(ClientText()), "grant_type", "refresh_token", "refresh_token", refresh));
            using (var q = new HttpRequestMessage(method, ApiUrl + path) { Content = body })
            {
                q.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                using (var r = http.SendAsync(q).Result)
                {
                    byte[] data = r.Content.ReadAsByteArrayAsync().Result;
                    if (r.IsSuccessStatusCode) return data;
                    if (method == HttpMethod.Delete && r.StatusCode == HttpStatusCode.NotFound) return data;
                    if (r.StatusCode == HttpStatusCode.Forbidden && Encoding.UTF8.GetString(data).Contains("SERVICE_DISABLED")) throw new InvalidOperationException("Google Cloud-এ \"Google Drive API\" চালু করা হয়নি। চালু করে কয়েক মিনিট পর আবার চেষ্টা করুন।");
                    throw new InvalidOperationException("Google Drive সমস্যা দিয়েছে (" + (int)r.StatusCode + ")।");
                }
            }
        }

        class DriveFile { public string Id, Sum; }

        static DriveFile FileOf(Dictionary<string, object> f) { return new DriveFile { Id = (string)f["id"], Sum = f.ContainsKey("md5Checksum") ? (string)f["md5Checksum"] : "" }; }

        Dictionary<string, DriveFile> Files()
        {
            var o = new Dictionary<string, DriveFile>();
            string page = "";
            do
            {
                var d = Store.Json().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(Send(HttpMethod.Get,
                    "/drive/v3/files?spaces=appDataFolder&pageSize=1000&orderBy=modifiedTime&fields=" + Uri.EscapeDataString("nextPageToken,files(id,name,md5Checksum)") + (page == "" ? "" : "&pageToken=" + Uri.EscapeDataString(page)), null)));
                foreach (Dictionary<string, object> f in (System.Collections.IEnumerable)d["files"]) o[(string)f["name"]] = FileOf(f);
                page = d.ContainsKey("nextPageToken") ? (string)d["nextPageToken"] : "";
            } while (page != "");
            return o;
        }

        byte[] Download(DriveFile f) { return Send(HttpMethod.Get, "/drive/v3/files/" + f.Id + "?alt=media", null); }

        byte[] Open(byte[] file)
        {
            if (!Backup.UsesPassword(file)) return Backup.Decrypt(file, key);
            if (Password == "") throw new CryptographicException("Drive-এর কপিটা আগের সিঙ্ক পাসওয়ার্ড দিয়ে তালা দেওয়া। লগ আউট করে আবার লগইন করুন।");
            return Backup.Decrypt(file, Password);
        }

        T Get<T>(DriveFile f) { return Store.Json().Deserialize<T>(Encoding.UTF8.GetString(Open(Download(f)))); }

        DriveFile Put(Dictionary<string, DriveFile> files, string name, byte[] data)
        {
            var body = new ByteArrayContent(data);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            const string fields = "&fields=id,md5Checksum";
            DriveFile old;
            byte[] answer;
            if (files.TryGetValue(name, out old)) answer = Send(new HttpMethod("PATCH"), "/upload/drive/v3/files/" + old.Id + "?uploadType=media" + fields, body);
            else
            {
                var m = new MultipartContent("related");
                m.Add(new StringContent(Store.Json().Serialize(new Dictionary<string, object> { { "name", name }, { "parents", new[] { "appDataFolder" } } }), Encoding.UTF8, "application/json"));
                m.Add(body);
                answer = Send(HttpMethod.Post, "/upload/drive/v3/files?uploadType=multipart" + fields, m);
            }
            return FileOf(Store.Json().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(answer)));
        }

        byte[] Seal(object value) { return Backup.Encrypt(Encoding.UTF8.GetBytes(Store.Json().Serialize(value)), key); }

        static string NameOf(string id) { return "p-" + id + ".onedeck"; }

        // The key lives next to the data in the app's private Drive folder, so signing in to Google is enough to open it.
        void EnsureKey()
        {
            if (key != null) return;
            var files = Files();
            if (!files.ContainsKey(KeyName))
            {
                Put(files, KeyName, Backup.RandomBytes(64));
                files = Files(); // use whichever key Drive settled on
            }
            var k = Download(files[KeyName]);
            if (k.Length != 64) throw new InvalidDataException("Drive-এর চাবির ফাইলটা নষ্ট।");
            key = k;
        }

        // Copies made by the first version are locked with a sync password. Returns true if it has to be asked for once.
        public bool NeedsPassword()
        {
            EnsureKey();
            var files = Files();
            return files.ContainsKey(IndexName) && Backup.UsesPassword(Download(files[IndexName]));
        }
        public void CheckPassword() { Get<CloudIndex>(Files()[IndexName]); }

        // What Drive has that this PC does not: whole profiles, and newer copies of ones already here.
        public class News { public List<string> Missing = new List<string>(), Newer = new List<string>(); public Dictionary<string, string> Sums = new Dictionary<string, string>(); }

        public News Look(ICollection<string> here, ICollection<string> deleted, IDictionary<string, string> seen)
        {
            EnsureKey();
            var files = Files(); var n = new News();
            if (!files.ContainsKey(IndexName)) return n;
            foreach (var f in files)
                if (f.Key.StartsWith("p-") && f.Key.Length == NameOf("").Length + 32) n.Sums[f.Key.Substring(2, 32)] = f.Value.Sum;
            foreach (string id in n.Sums.Keys)
            {
                string s;
                if (here.Contains(id)) { if (seen.TryGetValue(id, out s) && s != n.Sums[id]) n.Newer.Add(id); }
                else if (!deleted.Contains(id)) n.Missing.Add(id);
            }
            if (n.Missing.Count > 0)
            {
                var order = Get<CloudIndex>(files[IndexName]).Order;
                n.Missing = order.Where(n.Missing.Contains).ToList();
            }
            return n;
        }

        public ProfileBackup Fetch(string id) { return Get<ProfileBackup>(Files()[NameOf(id)]); }

        // Sends captured profiles. Browsers may be running again by now. Reports each finished id with its new checksum (null = deleted).
        public void Push(IList<ProfileBackup> taken, IList<string> order, ICollection<string> deleted, Action<string, string> finished)
        {
            EnsureKey();
            var files = Files();
            Parallel.ForEach(taken, new ParallelOptions { MaxDegreeOfParallelism = 4 }, b => finished(b.Profile.Id, Put(files, NameOf(b.Profile.Id), Seal(b)).Sum));

            byte[] raw = files.ContainsKey(IndexName) ? Download(files[IndexName]) : null;
            bool old = raw != null && Backup.UsesPassword(raw);
            var before = raw == null ? new List<string>() : Store.Json().Deserialize<CloudIndex>(Encoding.UTF8.GetString(Open(raw))).Order;
            if (old)
                foreach (var f in files.Where(x => x.Key.StartsWith("p-") && !taken.Any(b => NameOf(b.Profile.Id) == x.Key)).ToList())
                {
                    var data = Download(f.Value);
                    if (Backup.UsesPassword(data)) finished(f.Key.Substring(2, 32), Put(files, f.Key, Backup.Encrypt(Open(data), key)).Sum);
                }
            // Profiles from another PC that have not reached this one yet stay in the list.
            var all = order.Concat(before.Where(x => !order.Contains(x) && !deleted.Contains(x))).ToList();
            if (old || !all.SequenceEqual(before)) Put(files, IndexName, Seal(new CloudIndex { Order = all }));
            if (old) Password = "";
            Save();
            foreach (string id in deleted)
            {
                if (files.ContainsKey(NameOf(id))) Send(HttpMethod.Delete, "/drive/v3/files/" + files[NameOf(id)].Id, null);
                finished(id, null);
            }
        }
    }
}