using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace OneDeck
{
    // The downloaded file is the whole app. Opened from anywhere else, it offers to install or update itself for this user.
    public static class Setup
    {
        static string AppDir { get { return Path.Combine(Store.Root, "App"); } }

        // True when this copy has done its job and should exit.
        public static bool Offer(bool nothingRunning)
        {
            string me = Assembly.GetExecutingAssembly().Location, exe = Path.Combine(AppDir, "OneDeck.exe");
            if (Environment.GetEnvironmentVariable("ONEDECK_DATA") != null || string.Equals(Path.GetDirectoryName(me), AppDir, StringComparison.OrdinalIgnoreCase)) return false;
            if (FromStore(me)) return false;
            bool update = File.Exists(exe);
            if (MessageBox.Show(update ? "OneDeck আপডেট করবেন? আপনার প্রোফাইল ও লগইন একই থাকবে।" : "এই পিসিতে OneDeck ইনস্টল করবেন? ডেস্কটপে আইকন আসবে।", "OneDeck", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return true;
            if (!nothingRunning) { MessageBox.Show("OneDeck এখন চালু আছে। বন্ধ করে কয়েক সেকেন্ড পর ফাইলটা আবার খুলুন।", "OneDeck"); return true; }
            try { Install(me, AppDir, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.Programs)); }
            catch (Exception e) { MessageBox.Show("ইনস্টল হয়নি: " + (e.InnerException ?? e).Message, "OneDeck"); return true; }
            Restart = exe;
            return true;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetCurrentPackagePath(ref int length, StringBuilder path);

        // The Store installs and updates its own copy. The path is compared because a process started by another packaged app can carry that app's identity.
        static bool FromStore(string me)
        {
            int n = 1024;
            var path = new StringBuilder(n);
            return GetCurrentPackagePath(ref n, path) == 0 && me.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase);
        }

        public static string Restart; // started after this copy has let go of its lock

        public static void Install(string from, string dir, params string[] shortcutFolders)
        {
            Directory.CreateDirectory(dir);
            foreach (string old in Directory.GetFiles(dir, "OneDeck-old-*.exe")) try { File.Delete(old); } catch (UnauthorizedAccessException) { } catch (IOException) { }
            string exe = Path.Combine(dir, "OneDeck.exe"), fresh = exe + ".new";
            File.WriteAllBytes(fresh, File.ReadAllBytes(from));
            if (File.Exists(exe)) File.Move(exe, Path.Combine(dir, "OneDeck-old-" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".exe"));
            File.Move(fresh, exe);
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            foreach (string folder in shortcutFolders)
            {
                object link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { Path.Combine(folder, "OneDeck.lnk") });
                Action<string, string> set = (k, v) => link.GetType().InvokeMember(k, BindingFlags.SetProperty, null, link, new object[] { v });
                set("TargetPath", exe); set("WorkingDirectory", dir); set("Description", "OneDeck");
                link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
        }
    }
}