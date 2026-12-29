using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OneDeck
{
    static class Dialogs
    {
        static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0xAD, 0xA3, 0xC0));
        static readonly Brush Field = new SolidColorBrush(Color.FromRgb(0x17, 0x13, 0x1F));
        static readonly Brush Line = new SolidColorBrush(Color.FromRgb(0x55, 0x48, 0x70));

        class Shell
        {
            public Window Win; public StackPanel Body; public TextBlock Err; public Button Ok;
        }

        static Shell Make(Window owner, ResourceDictionary res, string head, string ok, string cancel)
        {
            var s = new Shell();
            s.Win = new Window
            {
                Owner = owner, Title = "OneDeck", Width = 430, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = new SolidColorBrush(Color.FromRgb(0x21, 0x1B, 0x2E)),
                Foreground = new SolidColorBrush(Color.FromRgb(0xF1, 0xED, 0xF7)), FontFamily = new FontFamily("Segoe UI, Nirmala UI"), FontSize = 14
            };
            s.Body = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };
            s.Body.Children.Add(new TextBlock { Text = head, FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            s.Err = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8F, 0x8F)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            s.Ok = new Button { Content = ok, Style = (Style)res["Primary"], IsDefault = true };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            if (cancel != null) row.Children.Add(new Button { Content = cancel, Style = (Style)res["Flat"], IsCancel = true, Padding = new Thickness(16, 10, 16, 10), Margin = new Thickness(0, 0, 8, 0) });
            else s.Ok.IsCancel = true;
            row.Children.Add(s.Ok);
            var outer = new StackPanel(); outer.Children.Add(s.Body);
            s.Win.Content = outer;
            s.Win.Tag = row;
            return s;
        }

        static bool Show(Shell s)
        {
            s.Body.Children.Add(s.Err); s.Body.Children.Add((UIElement)s.Win.Tag);
            s.Win.SourceInitialized += delegate { Native.DarkTitle(new System.Windows.Interop.WindowInteropHelper(s.Win).Handle); };
            return s.Win.ShowDialog() == true;
        }

        static void Fail(Shell s, string text) { s.Err.Text = text; s.Err.Visibility = Visibility.Visible; }

        static void Label(Shell s, string text, string hint)
        {
            s.Body.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 12, 0, 5) });
            if (hint != null) s.Body.Children.Add(new TextBlock { Text = hint, Foreground = Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        }

        static T Input<T>(Shell s, T c, string name) where T : Control
        {
            c.Background = Field; c.Foreground = s.Win.Foreground; c.BorderBrush = Line; c.Padding = new Thickness(8, 7, 8, 7);
            AutomationProperties.SetName(c, name); s.Body.Children.Add(c); return c;
        }

        public static bool Message(Window owner, ResourceDictionary res, string head, string text, string ok, string cancel)
        {
            var s = Make(owner, res, head, ok, cancel);
            s.Body.Children.Add(new TextBlock { Text = text, Foreground = Muted, TextWrapping = TextWrapping.Wrap, LineHeight = 22 });
            s.Ok.Click += delegate { s.Win.DialogResult = true; };
            return Show(s);
        }

        public static bool EditProfile(Window owner, ResourceDictionary res, ProfileItem p, bool isNew)
        {
            var s = Make(owner, res, isNew ? "নতুন প্রোফাইল" : "প্রোফাইল সেটিংস", isNew ? "বানান" : "সেভ করুন", "বাতিল");
            Label(s, "নাম", null);
            var name = Input(s, new TextBox { Text = p.Name, CaretBrush = Brushes.White, MaxLength = 60 }, "নাম");

            Label(s, "রং", null);
            string color = p.Color;
            var colors = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (string c in Store.Colors)
            {
                string hex = c;
                var r = new RadioButton { GroupName = "color", IsChecked = hex == color, Margin = new Thickness(0, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center,
                    Content = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)) } };
                AutomationProperties.SetName(r, "রং " + hex);
                r.Checked += delegate { color = hex; };
                colors.Children.Add(r);
            }
            s.Body.Children.Add(colors);

            Label(s, "শুরুর ওয়েবসাইট (না দিলেও চলবে)", null);
            var url = Input(s, new TextBox { Text = p.StartUrl, CaretBrush = Brushes.White }, "শুরুর ওয়েবসাইট");

            Label(s, "প্রক্সি (না দিলেও চলবে)", "যেমন socks5://1.2.3.4:1080। VPN এক্সটেনশন ব্যবহার করলে খালি রাখুন।");
            var proxy = Input(s, new TextBox { Text = p.Proxy, CaretBrush = Brushes.White }, "প্রক্সি");

            ComboBox browser = null;
            if (isNew)
            {
                Label(s, "ব্রাউজার ইঞ্জিন", null);
                browser = new ComboBox { ItemsSource = Store.Browsers(), DisplayMemberPath = "Name", SelectedIndex = 0, Padding = new Thickness(8, 6, 8, 6) };
                AutomationProperties.SetName(browser, "ব্রাউজার ইঞ্জিন"); s.Body.Children.Add(browser);
            }
            s.Ok.Click += delegate
            {
                string n = name.Text.Trim(), u = Store.CleanUrl(url.Text), x = Store.CleanProxy(proxy.Text);
                if (n == "") { Fail(s, "একটা নাম দিন।"); name.Focus(); return; }
                if (u == null) { Fail(s, "ওয়েবসাইটের ঠিকানাটা ঠিক নেই। যেমন: google.com"); url.Focus(); return; }
                if (x == null) { Fail(s, "প্রক্সি এভাবে লিখুন: socks5://ঠিকানা:পোর্ট। ইউজারনেম-পাসওয়ার্ড লাগলে ব্রাউজার নিজেই চাইবে।"); proxy.Focus(); return; }
                p.Name = n; p.Color = color; p.StartUrl = u; p.Proxy = x;
                if (browser != null) p.Browser = ((BrowserInfo)browser.SelectedItem).Key;
                s.Win.DialogResult = true;
            };
            s.Win.Loaded += delegate { name.Focus(); name.SelectAll(); };
            return Show(s);
        }

        public static string Password(Window owner, ResourceDictionary res, bool create)
        {
            return AskPassword(owner, res, create, create ? "ব্যাকআপের পাসওয়ার্ড দিন" : "ব্যাকআপের পাসওয়ার্ড", create ? "এগিয়ে যান" : "ফেরত আনুন",
                create ? "ফাইলে আপনার লগইন থাকবে, তাই পাসওয়ার্ড দিয়ে তালা দেওয়া হবে। খোলা প্রোফাইলগুলো কিছুক্ষণের জন্য বন্ধ হবে।" : null);
        }

        public static string OldSyncPassword(Window owner, ResourceDictionary res)
        {
            return AskPassword(owner, res, false, "আগের সিঙ্ক পাসওয়ার্ড দিন", "এগিয়ে যান", "আপনার Drive-এর কপিটা OneDeck-এর আগের ভার্সনে পাসওয়ার্ড দিয়ে তালা দেওয়া হয়েছিল। এটা শেষবার লাগছে, এরপর শুধু Gmail দিয়েই হবে।");
        }

        static string AskPassword(Window owner, ResourceDictionary res, bool create, string head, string ok, string text)
        {
            var s = Make(owner, res, head, ok, "বাতিল");
            if (text != null) s.Body.Children.Add(new TextBlock { Foreground = Muted, TextWrapping = TextWrapping.Wrap, LineHeight = 22,
                Text = text });
            Label(s, "পাসওয়ার্ড", null);
            var a = Input(s, new PasswordBox { CaretBrush = Brushes.White }, "পাসওয়ার্ড");
            PasswordBox b = null;
            if (create) { Label(s, "আবার লিখুন", null); b = Input(s, new PasswordBox { CaretBrush = Brushes.White }, "আবার লিখুন"); }
            s.Ok.Click += delegate
            {
                if (create && a.Password.Length < 10) { Fail(s, "কমপক্ষে ১০ অক্ষর দিন।"); return; }
                if (create && a.Password != b.Password) { Fail(s, "দুটো পাসওয়ার্ড মেলেনি।"); return; }
                if (a.Password == "") { Fail(s, "পাসওয়ার্ড দিন।"); return; }
                s.Win.DialogResult = true;
            };
            s.Win.Loaded += delegate { a.Focus(); };
            return Show(s) ? a.Password : null;
        }
    }
}
