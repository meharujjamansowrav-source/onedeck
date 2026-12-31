using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace OneDeck
{
    public class MainWindow : Window
    {
        const double WideWidth = 220, CompactWidth = 60;
        readonly AppData data = Store.Load();
        readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();
        readonly Native.WinEventProc hookProc; // kept in a field so it is not collected while Windows still calls it
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        readonly ResourceDictionary res;
        readonly StackPanel list;
        readonly Border pill;      // the highlight behind the current profile
        readonly TranslateTransform pillAt = new TranslateTransform();
        readonly DockPanel side;
        readonly Button modeBtn, themeBtn;
        bool folding;
        readonly ColumnDefinition sideCol;
        readonly TextBlock title, emptyTitle, emptyText;
        readonly Button addBtn, backupBtn, emptyBtn, minBtn, keepBtn, cloudBtn;
        readonly TextBlock searchHint;
        Cloud cloud = Cloud.Load();
        readonly Image logo;

        IntPtr hwnd;
        string activeId;
        RECT? normalRect;          // set while maximized
        RECT? peekFrom;            // set while the list is shown over a fullscreen page
        readonly DispatcherTimer edge = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        readonly HashSet<IntPtr> unfitted = new HashSet<IntPtr>(); // second windows on their way back beside the list
        bool dialogOpen, busy, closing, browserMoving, hotkeys;
        bool leaving, comeBack;    // closed by the user, but still sending to Drive with no window showing
        bool syncing, signInAgain;
        string waitFor;            // clicked while its newer logins were being put in place
        readonly HashSet<string> updating = new HashSet<string>(), reopened = new HashSet<string>();
        readonly System.Threading.SemaphoreSlim oneUpload = new System.Threading.SemaphoreSlim(1);
        readonly TextBox search;
        DateTime ownMove;          // last time this window moved the browser, to ignore the echo

        public MainWindow()
        {
            Title = "OneDeck"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
            MinWidth = 760; MinHeight = 480;
            Theme.Find(data.Theme).Apply(); SetResourceReference(BackgroundProperty, "Base");
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0) });
            using (var s = typeof(MainWindow).Assembly.GetManifestResourceStream("Main.xaml"))
            {
                var root = (Grid)XamlReader.Load(s);
                Content = root; res = root.Resources;
                Func<string, object> f = root.FindName;
                list = (StackPanel)f("List"); sideCol = (ColumnDefinition)f("SideCol"); title = (TextBlock)f("Title");
                logo = (Image)f("Logo"); logo.Source = Picture("logo.png"); Icon = Picture("app.ico");
                search = (TextBox)f("Search"); searchHint = (TextBlock)f("SearchHint");
                keepBtn = (Button)f("KeepBtn"); cloudBtn = (Button)f("CloudBtn");
                emptyTitle = (TextBlock)f("EmptyTitle"); emptyText = (TextBlock)f("EmptyText"); emptyBtn = (Button)f("EmptyBtn");
                addBtn = (Button)f("AddBtn"); backupBtn = (Button)f("BackupBtn"); minBtn = (Button)f("MinBtn");
                pill = (Border)f("Pill"); pill.RenderTransform = pillAt; side = (DockPanel)f("Side");
                modeBtn = (Button)f("ModeBtn"); themeBtn = (Button)f("ThemeBtn");
                modeBtn.Click += delegate { SwitchMode(); }; themeBtn.Click += delegate { SwitchMode(); };
                ((Button)f("CompactBtn")).Click += delegate { Fold(); };
                ((FrameworkElement)f("DragBar")).MouseLeftButtonDown += OnDragBar;
                ((Button)f("MaxBtn")).Click += delegate { ToggleMaximize(); };
                ((Button)f("CloseBtn")).Click += delegate { Close(); };
            }
            minBtn.Click += delegate { WindowState = WindowState.Minimized; };
            addBtn.Click += delegate { AddProfile(); };
            cloudBtn.Click += delegate { if (busy) return; if (cloud == null || signInAgain) SignIn(); else OpenCloudMenu(); };
            search.TextChanged += delegate { searchHint.Visibility = search.Text == "" ? Visibility.Visible : Visibility.Collapsed; RenderList(); };
            search.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) search.Text = "";
                var hit = e.Key == Key.Enter ? data.Profiles.FirstOrDefault(Matches) : null;
                if (hit != null) { search.Text = ""; Activate(hit.Id); }
            };
            keepBtn.Click += delegate { KeepLogins(); };
            backupBtn.Click += delegate { OpenBackupMenu(); };
            emptyBtn.Click += delegate { if (signInStop != null) signInStop.Cancel(); else if (data.Profiles.Count == 0) AddProfile(); else Activate(activeId ?? data.LastId ?? data.Profiles[0].Id); };

            Width = data.Width > 0 ? data.Width : 1280; Height = data.Height > 0 ? data.Height : 820;
            if (data.Width > 0 && data.Left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 200 && data.Left >= SystemParameters.VirtualScreenLeft
                && data.Top >= SystemParameters.VirtualScreenTop && data.Top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 200)
            { WindowStartupLocation = WindowStartupLocation.Manual; Left = data.Left; Top = data.Top; }
            else WindowStartupLocation = WindowStartupLocation.CenterScreen;

            hookProc = OnBrowserEvent;
            SourceInitialized += delegate { hwnd = new WindowInteropHelper(this).Handle; HwndSource.FromHwnd(hwnd).AddHook(WndProc); };
            LocationChanged += delegate { if (!browserMoving) Dock(); };
            SizeChanged += delegate { if (!browserMoving) Dock(); };
            StateChanged += delegate { OnStateChanged(); };
            // Windows finishes stacking this window after the event, so raise the browser once more when that is done.
            Activated += delegate { RaiseBrowser(); Dispatcher.BeginInvoke(new Action(AfterActivated), DispatcherPriority.ApplicationIdle); };
            Deactivated += delegate { if (calendar != null) calendar.IsOpen = false; };
            Closing += OnClosing;
            timer.Tick += delegate { Tick(); };
            edge.Tick += delegate { EdgeTick(); };
            Loaded += delegate
            {
                timer.Start(); Render(); Begin();
            };
        }

        Session Active { get { Session s; return activeId != null && sessions.TryGetValue(activeId, out s) ? s : null; } }

        // ---------- profile list ----------

        void Render()
        {
            bool c = data.Compact;
            sideCol.Width = new GridLength(c ? CompactWidth : WideWidth);
            modeBtn.Visibility = title.Visibility = logo.Visibility = c ? Visibility.Collapsed : Visibility.Visible;
            cloudBtn.Content = IconText("\uE753", c ? null : cloud == null ? "Gmail দিয়ে লগইন" : syncing ? "সিঙ্ক হচ্ছে..." : signInAgain ? "আবার লগইন করুন" : data.SyncError != null ? "সিঙ্ক বাকি আছে" : cloud.Email);
            bool warn = cloud != null && !syncing && (signInAgain || data.SyncError != null);
            cloudBtn.SetResourceReference(ForegroundProperty, warn ? "Warn" : "Soft");
            // The narrow list has no room at the top, so the same button sits at the bottom there.
            string glyph = Theme.Current.Light ? "\uE708" : "\uE706";
            modeBtn.Content = glyph; themeBtn.Content = IconText(glyph, null);
            themeBtn.Visibility = c ? Visibility.Visible : Visibility.Collapsed;
            foreach (var b in new[] { modeBtn, themeBtn }) { b.ToolTip = Theme.Current.Light ? "ডার্ক মোড" : "হোয়াইট মোড"; AutomationProperties.SetName(b, (string)b.ToolTip); }
            cloudBtn.ToolTip = warn ? data.SyncError ?? Cloud.Expired : cloud != null ? cloud.Email : "Gmail দিয়ে লগইন ও সিঙ্ক";
            keepBtn.Content = IconText("\uE72E", c ? null : "লগইন ধরে রাখুন");
            keepBtn.Visibility = Active != null && !Active.KeepsLogins() ? Visibility.Visible : Visibility.Collapsed;
            addBtn.Content = IconText("\uE710", c ? null : "নতুন প্রোফাইল");
            backupBtn.Content = IconText("\uE8B7", c ? null : "ব্যাকআপ");
            ((FrameworkElement)search.Parent).Visibility = !c && data.Profiles.Count > 7 ? Visibility.Visible : Visibility.Collapsed;
            RenderList();

            var p = data.Profiles.FirstOrDefault(x => x.Id == activeId);
            if (data.Profiles.Count == 0)
            {
                emptyTitle.Text = "প্রথম প্রোফাইল বানান";
                emptyText.Text = "প্রতিটা প্রোফাইল একটা আলাদা ব্রাউজার: আলাদা লগইন, আলাদা এক্সটেনশন, আলাদা VPN। বাম পাশের তালিকা থেকে এক ক্লিকে বদলাবেন।";
                emptyBtn.Content = "নতুন প্রোফাইল";
            }
            else if (Active != null)
            {
                emptyTitle.Text = p.Name + (Active.Docked == IntPtr.Zero ? " খুলছে" : " চালু আছে");
                emptyText.Text = Active.Docked == IntPtr.Zero ? "কয়েক সেকেন্ড লাগতে পারে।" : "";
            }
            else
            {
                emptyTitle.Text = "একটা প্রোফাইল বেছে নিন";
                emptyText.Text = "বাম পাশ থেকে ক্লিক করুন, অথবা Alt+1, Alt+2 চাপুন। সেটিংসের জন্য প্রোফাইলের উপর রাইট-ক্লিক করুন।";
                var last = p ?? data.Profiles.FirstOrDefault(x => x.Id == data.LastId) ?? data.Profiles[0];
                emptyBtn.Content = last.Name + " খুলুন";
            }
            emptyBtn.Visibility = Active != null ? Visibility.Collapsed : Visibility.Visible;
        }

        bool Matches(ProfileItem p) { return p.Name.IndexOf(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0; }
        void RenderList()
        {
            bool filter = ((FrameworkElement)search.Parent).Visibility == Visibility.Visible;
            list.Children.Clear();
            int at = -1;
            for (int i = 0; i < data.Profiles.Count; i++) if (!filter || Matches(data.Profiles[i]))
            {
                if (data.Profiles[i].Id == (activeId ?? data.LastId)) at = list.Children.Count;
                list.Children.Add(Row(data.Profiles[i], i));
            }
            bool was = pill.Visibility == Visibility.Visible;
            pill.Visibility = at < 0 ? Visibility.Collapsed : Visibility.Visible;
            shownDay = DateTime.Today; pill.Height = RowHeight - 2;
            if (at < 0) return;
            if (was && Theme.Motion) pillAt.BeginAnimation(TranslateTransform.YProperty, Theme.Ease(at * RowHeight, 320));
            else { pillAt.BeginAnimation(TranslateTransform.YProperty, null); pillAt.Y = at * RowHeight; }
        }
        double RowHeight { get { return data.Compact ? 46 : 56; } } // the wide list has the work tag above the name

        // The browser is a separate window and moves in one step, so only the list itself glides.
        void Fold()
        {
            if (folding) return;
            Action done = delegate { data.Compact = !data.Compact; Store.Save(data); Render(); UpdateLayout(); Dock(); };
            if (!Theme.Motion) { done(); return; }
            bool closing = !data.Compact;
            if (!closing) done();
            folding = true; side.HorizontalAlignment = HorizontalAlignment.Left;
            var a = Theme.Ease(closing ? CompactWidth : WideWidth, 240); a.From = closing ? WideWidth : CompactWidth;
            a.Completed += delegate { side.BeginAnimation(WidthProperty, null); side.HorizontalAlignment = HorizontalAlignment.Stretch; folding = false; if (closing) done(); };
            side.BeginAnimation(WidthProperty, a);
        }

        // Fades from a picture of the old colors to the new ones.
        void SwitchMode()
        {
            var t = Theme.Current.Light ? Theme.Dark : Theme.White;
            var root = (Grid)Content; Image old = null;
            if (Theme.Motion && root.ActualWidth > 0)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                var shot = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                shot.Render(root); old = new Image { Source = shot, Stretch = Stretch.Fill, IsHitTestVisible = false }; Grid.SetColumnSpan(old, 2);
            }
            t.Apply(); data.Theme = t.Light ? "white" : "dark";
            Store.Save(data); Render();
            if (old == null) return;
            root.Children.Add(old);
            var a = Theme.Ease(0, 380); a.Completed += delegate { root.Children.Remove(old); };
            old.BeginAnimation(OpacityProperty, a);
        }


        static object IconText(string glyph, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 0, 0) });
            if (text != null) sp.Children.Add(new TextBlock { Text = text, Margin = new Thickness(12, 0, 0, 0), MaxWidth = 148, TextTrimming = TextTrimming.CharacterEllipsis });
            return sp;
        }

        static SolidColorBrush Brush(string hex)
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch (FormatException) { return new SolidColorBrush(Colors.SteelBlue); }
        }

        // "Account 2" becomes "A2", so numbered profiles stay distinguishable in the compact list.
        static string Badge(string name)
        {
            if (name.Length == 0) return "?";
            var m = System.Text.RegularExpressions.Regex.Match(name, @"\d{1,2}$");
            return System.Globalization.StringInfo.GetNextTextElement(name).ToUpper() + (m.Success && m.Index > 0 ? m.Value : "");
        }

        Button Row(ProfileItem p, int index)
        {
            bool open = sessions.ContainsKey(p.Id) && !turningOff.Contains(p.Id), active = p.Id == (activeId ?? data.LastId);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            string letter = Badge(p.Name);
            g.Children.Add(new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(8), Background = Brush(p.Color), Opacity = open || active ? 1 : 0.78,
                Child = new TextBlock { Text = letter, Foreground = Brushes.White, FontSize = letter.Length > 2 ? 10.5 : letter.Length > 1 ? 12 : 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            });
            if (!data.Compact)
            {
                var name = new TextBlock { Text = p.Name, TextTrimming = TextTrimming.CharacterEllipsis };
                if (active) { name.SetResourceReference(TextBlock.ForegroundProperty, "Ink"); name.FontWeight = FontWeights.SemiBold; }
                string color, text = Work.Tag(p, DateTime.Today, out color);
                var words = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
                words.SetResourceReference(TextBlock.ForegroundProperty, color);
                var tag = new Button { Style = (Style)res["Tag"], Content = words, Margin = new Thickness(-1, -4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = Work.Details(p, DateTime.Today) + "\nতারিখ বদলাতে চাপুন" };
                AutomationProperties.SetName(tag, p.Name + " কাজের হিসাব");
                tag.Click += (o, e) => { e.Handled = true; OpenCalendar(p, tag); };
                var both = new StackPanel { Margin = new Thickness(10, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
                both.Children.Add(tag); both.Children.Add(name);
                Grid.SetColumn(both, 1); g.Children.Add(both);
                var sw = new System.Windows.Controls.Primitives.ToggleButton { Style = (Style)res["Switch"], IsChecked = open, IsEnabled = !turningOff.Contains(p.Id), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, -5, 0),
                    ToolTip = open ? "চালু আছে। বন্ধ করলে আর RAM খাবে না, লগইন আর ট্যাব থাকবে।" : "বন্ধ আছে, RAM খাচ্ছে না। চালু করতে চাপুন।" };
                AutomationProperties.SetName(sw, p.Name + " চালু");
                RoutedEventHandler flip = delegate { if (open) TurnOff(p); else Activate(p.Id); Dispatcher.BeginInvoke(new Action(RenderList)); };
                sw.Checked += flip; sw.Unchecked += flip; sw.Click += (o, e) => e.Handled = true; // the row itself opens the profile
                Grid.SetColumn(sw, 2); g.Children.Add(sw);
            }
            var b = new Button
            {
                Style = (Style)res["Flat"], Content = g, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(data.Compact ? 5 : 8, 2, data.Compact ? 5 : 8, 2), Margin = new Thickness(0, 1, 0, 1), Height = RowHeight - 2,
                ToolTip = p.Name + (index < 9 ? "  (Alt+" + (index + 1) + ")" : "") + "\n" + Work.Details(p, DateTime.Today) + (string.IsNullOrEmpty(p.Proxy) ? "" : "\nপ্রক্সি: " + p.Proxy)
            };
            AutomationProperties.SetName(b, p.Name);
            b.Click += delegate { Activate(p.Id); };
            b.ContextMenuOpening += delegate { b.ContextMenu = Menu(p, b); };
            b.ContextMenu = Menu(p, b);
            return b;
        }

        ContextMenu Menu(ProfileItem p, FrameworkElement row)
        {
            var m = new ContextMenu { Style = (Style)res["Menu"] };
            bool open = sessions.ContainsKey(p.Id);
            Item(m, open ? "দেখুন" : "খুলুন", delegate { Activate(p.Id); });
            Item(m, "কাজের হিসাব ও দিন", delegate { Dispatcher.BeginInvoke(new Action(() => OpenCalendar(p, row)), DispatcherPriority.Background); }); // once this menu is gone
            Item(m, "আজ কাজ হয়েছে", delegate { Work.Set(p, DateTime.Today); Changed(p.Id); Store.Save(data); Render(); }).IsEnabled = Work.Last(p) != DateTime.Today;
            m.Items.Add(new Separator { Style = (Style)res["MenuLine"] });
            Item(m, "এক্সটেনশন যোগ করুন", delegate { OpenIn(p, "https://chromewebstore.google.com/category/extensions"); });
            Item(m, "VPN এক্সটেনশন খুঁজুন", delegate { OpenIn(p, "https://chromewebstore.google.com/search/VPN"); });
            Item(m, "প্রোফাইল সেটিংস ও প্রক্সি", delegate { EditProfile(p); });
            m.Items.Add(new Separator { Style = (Style)res["MenuLine"] });
            int i = data.Profiles.IndexOf(p);
            Item(m, "উপরে নিন", delegate { Move(p, -1); }).IsEnabled = i > 0;
            Item(m, "নিচে নিন", delegate { Move(p, 1); }).IsEnabled = i < data.Profiles.Count - 1;
            m.Items.Add(new Separator { Style = (Style)res["MenuLine"] });
            Item(m, "বন্ধ করুন", delegate { TurnOff(p); }).IsEnabled = open;
            Item(m, "বাকি সব বন্ধ করুন (পিসি হালকা হবে)", delegate { foreach (var s in sessions.Values.Where(x => x.Profile != p).ToList()) TurnOff(s.Profile); }).IsEnabled = sessions.Keys.Any(x => x != p.Id);
            Item(m, "মুছে ফেলুন", delegate { DeleteProfile(p); });
            return m;
        }

        MenuItem Item(ItemsControl m, string text, Action act)
        {
            var i = new MenuItem { Header = text, Style = (Style)res["MenuRow"] }; i.Click += delegate { act(); }; m.Items.Add(i); return i;
        }

        void Move(ProfileItem p, int by)
        {
            int i = data.Profiles.IndexOf(p), j = i + by;
            if (i < 0 || j < 0 || j >= data.Profiles.Count) return;
            data.Profiles.RemoveAt(i); data.Profiles.Insert(j, p); Store.Save(data); Render();
        }

        T Dialog<T>(Func<T> show)
        {
            dialogOpen = true;
            try { return show(); } finally { dialogOpen = false; }
        }

        void Error(string text) { Dialog(() => Dialogs.Message(this, res, "সমস্যা হয়েছে", text, "ঠিক আছে", null)); }

        void AddProfile()
        {
            if (busy) return;
            if (Store.Browsers().Count == 0) { Error("Chrome, Edge বা Brave পিসিতে পাওয়া যায়নি। যেকোনো একটা ইনস্টল করে আবার চেষ্টা করুন।"); return; }
            var p = new ProfileItem { Id = Guid.NewGuid().ToString("N"), Name = "", Fresh = true, StartUrl = "", Proxy = "", Browser = Store.Browsers()[0].Key, Color = Store.Colors[data.Profiles.Count % Store.Colors.Length] };
            if (!Dialog(() => Dialogs.EditProfile(this, res, p, true))) return;
            data.Profiles.Add(p); Changed(p.Id); Store.Save(data); Activate(p.Id);
        }

        void EditProfile(ProfileItem p)
        {
            if (busy) return;
            string before = p.Proxy;
            if (!Dialog(() => Dialogs.EditProfile(this, res, p, false))) return;
            Changed(p.Id); Store.Save(data); Render();
            if (before != p.Proxy && sessions.ContainsKey(p.Id))
                Dialog(() => Dialogs.Message(this, res, "প্রক্সি সেভ হয়েছে", "নতুন প্রক্সি চালু করতে এই প্রোফাইলটা বন্ধ করে আবার খুলুন।", "ঠিক আছে", null));
        }

        async void DeleteProfile(ProfileItem p)
        {
            if (busy) return;
            if (!Dialog(() => Dialogs.Message(this, res, p.Name + " মুছবেন?", "এই প্রোফাইলের লগইন, এক্সটেনশন ও বুকমার্ক রিসাইকেল বিনে যাবে।", "মুছে ফেলুন", "থাক"))) return;
            busy = true;
            try
            {
                Session s;
                if (sessions.TryGetValue(p.Id, out s) && !await s.CloseAsync(10000)) { Error("প্রোফাইলটা এখনো খোলা। আগে বন্ধ করে আবার চেষ্টা করুন।"); return; }
                EndSession(p.Id);
                await Task.Delay(500); // helper processes release their files just after the main one exits
                string dir = Store.DirOf(p);
                if (Directory.Exists(dir))
                    await Task.Run(() => Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(dir, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin));
                data.Profiles.Remove(p); data.Unsynced.Remove(p.Id); data.Deleted.Add(p.Id); Store.Save(data);
            }
            catch (Exception e) { Error("মুছতে পারিনি: " + e.Message); }
            finally { busy = false; Render(); }
        }

        void OpenCalendar(ProfileItem p, FrameworkElement at)
        {
            // The click that closes the calendar must not open it again right away.
            if (busy || (calendarOf == p.Id && (calendar != null || (DateTime.UtcNow - calendarClosed).TotalMilliseconds < 300))) { if (calendar != null) calendar.IsOpen = false; return; }
            if (calendar != null) calendar.IsOpen = false;
            if (!at.IsDescendantOf(this)) at = list; // the list was drawn anew meanwhile
            bool touched = false;
            var view = new WorkCalendar(this, at.TransformToAncestor(this).TransformBounds(new Rect(at.RenderSize)), data.Compact, res, p,
                delegate { touched = true; Changed(p.Id); RenderList(); },
                delegate { touched = true; foreach (var x in data.Profiles) if (x.EveryDays != p.EveryDays) { x.EveryDays = p.EveryDays; Changed(x.Id); } RenderList(); });
            var open = calendar = view.Popup; calendarOf = p.Id;
            open.Closed += delegate
            {
                if (calendar == open) { calendar = null; calendarClosed = DateTime.UtcNow; }
                if (touched) Store.Save(data);
                if (view.Finished) Dispatcher.BeginInvoke(new Action(BackToPage), DispatcherPriority.ApplicationIdle);
            };
            open.IsOpen = true;
        }
        // After a date is picked the user can go on typing in the page.
        void BackToPage()
        {
            var s = Active;
            if (s != null && s.Docked != IntPtr.Zero && calendar == null && !dialogOpen && !Minimized && IsActive) Native.SetForegroundWindow(s.Docked);
        }
        System.Windows.Controls.Primitives.Popup calendar; string calendarOf; DateTime calendarClosed;

        // A day counts as worked after a minute of real use, so a quick look does not move the date.
        void CountWork()
        {
            if (shownDay != DateTime.Today) RenderList(); // past midnight: the tags change
            var s = Active;
            if (s == null || Work.Last(s.Profile) == DateTime.Today) return;
            string key = s.Profile.Id + DateTime.Today.Ticks;
            if (workKey != key) { workKey = key; worked = 0; }
            if (Native.Idle() > 30 || !s.Windows.Contains(Native.GetForegroundWindow())) return;
            if ((worked += timer.Interval.TotalSeconds) < 60) return;
            Work.Set(s.Profile, DateTime.Today); Changed(s.Profile.Id); Store.Save(data); RenderList();
        }
        DateTime shownDay; string workKey; double worked;

        // Closes one profile's browser so that it uses no memory. Its logins and tabs are there when it is opened again.
        async void TurnOff(ProfileItem p)
        {
            Session s;
            if (busy || !sessions.TryGetValue(p.Id, out s) || !turningOff.Add(p.Id)) return;
            if (!data.Off.Contains(p.Id)) data.Off.Add(p.Id);
            Store.Save(data); Render();
            bool ok = await s.CloseAsync(5000);
            turningOff.Remove(p.Id);
            if (ok) { if (sessions.TryGetValue(p.Id, out s) && s.Exited) EndSession(p.Id); }
            else if (!busy && !leaving) Activate(p.Id); // a page or a download is asking something: show it
            Render();
        }
        readonly HashSet<string> turningOff = new HashSet<string>();

        // ---------- opening and switching ----------

        void Activate(string id)
        {
            var p = data.Profiles.FirstOrDefault(x => x.Id == id);
            if (p == null || busy || turningOff.Contains(id)) return;
            data.Off.Remove(id);
            if (updating.Contains(id)) { waitFor = id; Status(p.Name + " খুলছে", "অন্য পিসির নতুন লগইনগুলো আনছি..."); return; }
            waitFor = null;
            ClosePeek();
            var old = Active;
            Session s;
            if (!sessions.TryGetValue(id, out s))
            {
                s = new Session(p);
                try { s.Start(TargetRect()); }
                catch (Exception e) { Error("প্রোফাইল খুলতে পারিনি: " + e.Message); return; }
                p.PendingExtensions = new List<string>(); p.Fresh = false;
                sessions[id] = s; Hook(s); Changed(id);
            }
            if (old != null && old != s) foreach (var h in old.Windows) Native.ShowWindowAsync(h, Native.SW_HIDE);
            activeId = id; data.LastId = id; Store.Save(data);
            Render(); ShowActive(true);
        }

        void OpenIn(ProfileItem p, string url)
        {
            bool wasOpen = sessions.ContainsKey(p.Id);
            Activate(p.Id);
            Session s;
            if (!sessions.TryGetValue(p.Id, out s)) return;
            if (wasOpen && s.Docked != IntPtr.Zero) s.OpenUrl(url); else s.PendingUrl = url;
        }

        void Hook(Session s)
        {
            if (s.HookSystem != IntPtr.Zero || s.Exited) return;
            uint pid = (uint)s.Proc.Id;
            s.HookSystem = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_MINIMIZESTART, IntPtr.Zero, hookProc, pid, 0, 0);
            s.HookLocation = Native.SetWinEventHook(Native.EVENT_OBJECT_LOCATIONCHANGE, Native.EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, hookProc, pid, 0, 0);
        }

        void EndSession(string id)
        {
            Session s;
            if (!sessions.TryGetValue(id, out s)) return;
            Native.UnhookWinEvent(s.HookSystem); Native.UnhookWinEvent(s.HookLocation);
            sessions.Remove(id);
            if (id == activeId) { browserMoving = false; activeId = null; }
        }

        void ShowActive(bool focus)
        {
            var s = Active;
            if (s == null || s.Docked == IntPtr.Zero || Minimized) return;
            shownAt = DateTime.UtcNow;
            foreach (var h in s.Windows)
            {
                if (Native.IsIconic(h)) Native.ShowWindowAsync(h, Native.SW_RESTORE);
                else if (!Native.IsWindowVisible(h)) Native.ShowWindowAsync(h, Native.SW_SHOWNA);
                Native.HideFromTaskbar(h);
            }
            Dock(); RaiseBrowser();
            if (focus) Native.SetForegroundWindow(s.Docked);
        }

        void RaiseBrowser()
        {
            var s = Active;
            if (s == null || dialogOpen || peekFrom != null || s.Docked == IntPtr.Zero || Minimized) return;
            if (!Native.IsAbove(hwnd, s.Docked)) return;
            // Windows refuses to put another program's window above the active one directly. Making it
            // always-on-top and straight back again leaves it first among the normal windows.
            uint keep = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_ASYNC;
            foreach (var h in new[] { s.Docked }.Concat(s.Windows.Where(w => w != s.Docked)))
            {
                Native.SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, keep);
                Native.SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, keep);
            }
        }

        void AfterActivated()
        {
            RaiseBrowser();
            // Opened from the taskbar rather than by clicking the list: let the user type in the page right away.
            var s = Active;
            if (s != null && s.Docked != IntPtr.Zero && !dialogOpen && !Minimized && !IsMouseOver && Mouse.Captured == null && Native.GetForegroundWindow() == hwnd) Native.SetForegroundWindow(s.Docked);
        }

        // The browser must never stay hidden, minimized or behind this window while this window is showing.
        void Uncover(Session s)
        {
            if (s.Docked == IntPtr.Zero || dialogOpen || peekFrom != null || Minimized) return;
            if (!Native.IsWindowVisible(s.Docked) || Native.IsIconic(s.Docked)) ShowActive(false);
            else if (Native.IsAbove(hwnd, s.Docked)) RaiseBrowser();
        }

        // Sites that sign you out when the browser closes stay signed in only if the browser is set to continue
        // where it left off. The browser protects that setting, so the user has to switch it on.
        void KeepLogins()
        {
            var s = Active;
            if (s == null || busy) return;
            // Browsers do not let other programs open their settings pages, so the address is handed over by clipboard.
            string b = s.Profile.Browser;
            string address = b == "edge" ? "edge://settings/startHomeNTP" : b == "brave" ? "brave://settings/getStarted" : "chrome://settings/onStartup";
            string choice = b == "edge" ? "Open tabs from the previous session" : "Continue where you left off";
            if (!Dialog(() => Dialogs.Message(this, res, "লগইন ধরে রাখুন", "কিছু সাইট ব্রাউজার বন্ধ করলেই লগ আউট করে দেয়। এই সেটিংটা চালু করলে সেগুলোও লগইন থাকে।\n\n১. নিচের বাটন চাপলে নতুন ট্যাব খুলবে, আর সেটিংসের ঠিকানা কপি হয়ে যাবে।\n২. উপরের ঠিকানার ঘরে Ctrl+V দিয়ে Enter চাপুন।\n৩. \"" + choice + "\" বেছে নিন।\n\nপ্রতিটা প্রোফাইলে একবার করলেই হবে।", "ঠিকানা কপি করুন", "পরে"))) return;
            try { Clipboard.SetText(address); } catch (System.Runtime.InteropServices.COMException) { Error("কপি হয়নি। ঠিকানাটা নিজে লিখুন: " + address); }
            s.OpenUrl("about:blank");
        }

        static System.Windows.Media.Imaging.BitmapFrame Picture(string name)
        {
            using (var s = typeof(MainWindow).Assembly.GetManifestResourceStream(name))
                return System.Windows.Media.Imaging.BitmapFrame.Create(s, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        }

        // Every 400 ms: find new windows, notice closed ones, keep everything lined up.
        void Tick()
        {
            if (closing || busy) return;
            foreach (var s in sessions.Values.ToList())
            {
                if (s.Exited)
                {
                    // The launcher process can hand over to another one, so look once more before giving up.
                    var again = (DateTime.UtcNow - s.Started).TotalSeconds < 15 && s.Docked == IntPtr.Zero ? Session.FindRunning(s.Profile) : null;
                    if (again != null) { Native.UnhookWinEvent(s.HookSystem); Native.UnhookWinEvent(s.HookLocation); s.HookSystem = s.HookLocation = IntPtr.Zero; s.Proc = again; Hook(s); continue; }
                    EndSession(s.Profile.Id); Render(); continue;
                }
                bool isActive = s.Profile.Id == activeId;
                s.Windows.RemoveAll(h => !Native.IsWindow(h));
                foreach (var h in Native.BrowserWindows((uint)s.Proc.Id))
                    if (!s.Windows.Contains(h) && (Native.IsWindowVisible(h) || s.Docked == IntPtr.Zero))
                    {
                        s.Windows.Add(h);
                        if (!isActive) Native.ShowWindowAsync(h, Native.SW_HIDE); else Native.HideFromTaskbar(h);
                    }
                if (!s.Windows.Contains(s.Docked))
                {
                    s.Docked = s.Windows.FirstOrDefault();
                    if (s.Docked != IntPtr.Zero && isActive) { Render(); ShowActive(true); }
                }
                if (s.Docked != IntPtr.Zero && s.PendingUrl != null) { s.OpenUrl(s.PendingUrl); s.PendingUrl = null; }
                if (isActive && s.Docked != IntPtr.Zero && !browserMoving && !Native.IsIconic(s.Docked)) Follow(false);
                if (isActive) { FitExtras(s); Uncover(s); if (Fullscreen(s)) edge.Start(); }
            }
            UpdateHotkeys(); CountWork();
            // Notice when the user has switched the setting on.
            if (keepBtn.Visibility == Visibility.Visible && ++ticks % 8 == 0 && (Active == null || Active.KeepsLogins())) keepBtn.Visibility = Visibility.Collapsed;
        }
        int ticks;

        // ---------- keeping the two windows together ----------

        // Windows parks a minimized window far off screen before WPF reports the new state, so ask Windows directly.
        bool Minimized { get { return WindowState == WindowState.Minimized || Native.IsIconic(hwnd); } }
        DateTime shownAt; // just after showing, this window decides the position and the browser follows

        int SidebarPx { get { return (int)Math.Round(sideCol.Width.Value * VisualTreeHelper.GetDpi(this).DpiScaleX); } }

        RECT TargetRect()
        {
            RECT r; Native.GetWindowRect(hwnd, out r); r.Left += SidebarPx; return r;
        }

        void Dock()
        {
            var s = Active;
            if (s == null || s.Docked == IntPtr.Zero || Minimized || Native.IsIconic(s.Docked) || !Native.HasCaption(s.Docked)) return;
            var t = TargetRect();
            if (Native.VisibleRect(s.Docked).Near(t, 1)) return;
            ownMove = DateTime.UtcNow;
            Native.PlaceVisible(s.Docked, t);
        }

        // The browser's own title bar and window buttons move, maximize and minimize the whole app.
        void Follow(bool live)
        {
            var s = Active;
            if (s == null || Minimized || !Native.HasCaption(s.Docked) || !Native.IsWindowVisible(s.Docked)) return; // no caption = fullscreen video
            if (!live && (DateTime.UtcNow - ownMove).TotalMilliseconds < 500) return;
            if (Native.IsZoomed(s.Docked))
            {
                ownMove = DateTime.UtcNow; Native.ShowWindowAsync(s.Docked, Native.SW_SHOWNOACTIVATE);
                // A profile whose browser opens maximized must not shrink an app that is maximized already.
                if (normalRect == null || (DateTime.UtcNow - shownAt).TotalSeconds > 2) ToggleMaximize();
                return;
            }
            RECT v = Native.VisibleRect(s.Docked);
            if (v.Near(TargetRect(), 1)) return;
            if (v.Top < -20000 || (!live && (DateTime.UtcNow - shownAt).TotalSeconds < 2)) { Dock(); return; }
            if (!live && normalRect != null) { Dock(); return; }
            normalRect = null;
            var r = new RECT(v.Left - SidebarPx, v.Top, v.Right, v.Bottom);
            if (!live)
            {
                // Snapped to the left edge: slide in so the profile list stays on screen.
                var w = Native.WorkArea(s.Docked);
                if (r.Left < w.Left && v.Left >= w.Left - 2) r.Left = w.Left;
            }
            bool was = browserMoving; browserMoving = true;
            Native.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            browserMoving = was;
            if (!live) Dock();
        }

        // A second window of the same browser, maximized, would cover the list. It gets the space beside the list instead.
        void FitExtras(Session s)
        {
            foreach (var h in s.Windows)
            {
                if (h == s.Docked || !Native.IsWindowVisible(h) || Native.IsIconic(h) || !Native.HasCaption(h)) continue;
                if (Native.IsZoomed(h)) { unfitted.Add(h); Native.ShowWindowAsync(h, Native.SW_SHOWNOACTIVATE); }
                else if (unfitted.Remove(h)) Native.PlaceVisible(h, TargetRect());
            }
        }

        // ---------- the list over a fullscreen page (F11, video) ----------

        bool Fullscreen(Session s) { return s != null && s.Docked != IntPtr.Zero && !Minimized && Native.IsWindowVisible(s.Docked) && !Native.IsIconic(s.Docked) && !Native.HasCaption(s.Docked); }

        // Touching the left edge of the screen slides the list in; moving away hides it.
        void EdgeTick()
        {
            var s = Active; bool full = Fullscreen(s);
            if (!full && peekFrom == null) { edge.Stop(); return; }
            Native.POINT c; Native.GetCursorPos(out c);
            var m = Native.MonitorArea(full ? s.Docked : hwnd);
            bool here = c.Y >= m.Top && c.Y < m.Bottom && c.X >= m.Left;
            if (peekFrom != null) { if (!full || !(here && c.X < m.Left + SidebarPx + 30) && !dialogOpen && Mouse.Captured == null) ClosePeek(); }
            else if (here && c.X <= m.Left + 1 && !dialogOpen && !busy && s.Windows.Contains(Native.GetForegroundWindow()))
            {
                RECT r; Native.GetWindowRect(hwnd, out r); peekFrom = r;
                Native.ShowLeftPart(hwnd, SidebarPx);
                Native.SetWindowPos(hwnd, new IntPtr(-1), m.Left, m.Top, m.Width, m.Height, Native.SWP_NOACTIVATE);
            }
        }

        void ClosePeek()
        {
            if (peekFrom == null) return;
            var r = peekFrom.Value; var s = Active;
            Native.SetWindowPos(hwnd, new IntPtr(-2), r.Left, r.Top, r.Width, r.Height, Native.SWP_NOACTIVATE);
            if (Fullscreen(s)) Native.SetWindowPos(hwnd, s.Docked, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Native.ShowLeftPart(hwnd, 0);
            peekFrom = null;
            Dock(); RaiseBrowser();
        }

        void ToggleMaximize()
        {
            if (peekFrom != null) return;
            RECT t;
            if (normalRect == null) { RECT r; Native.GetWindowRect(hwnd, out r); normalRect = r; t = Native.WorkArea(hwnd); }
            else { t = normalRect.Value; normalRect = null; }
            Native.SetWindowPos(hwnd, IntPtr.Zero, t.Left, t.Top, t.Width, t.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            Dock();
        }

        void OnDragBar(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { ToggleMaximize(); return; }
            if (normalRect != null || peekFrom != null) return;
            DragMove();
        }

        void OnBrowserEvent(IntPtr hook, uint ev, IntPtr h, int idObject, int idChild, uint thread, uint time)
        {
            var s = Active;
            if (s == null || h == IntPtr.Zero || idObject != 0 || closing || busy) return;
            if (ev == Native.EVENT_SYSTEM_FOREGROUND)
            {
                if (s.Docked == IntPtr.Zero || dialogOpen || peekFrom != null || !s.Windows.Contains(h)) return;
                // Bring the sidebar up right behind the browser.
                if (h != s.Docked) Native.SetWindowPos(s.Docked, h, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_ASYNC);
                Native.SetWindowPos(hwnd, s.Docked, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                UpdateHotkeys();
                return;
            }
            if (h != s.Docked)
            {
                if (ev == Native.EVENT_OBJECT_LOCATIONCHANGE && s.Windows.Contains(h) && (unfitted.Contains(h) || Native.IsZoomed(h))) FitExtras(s);
                return;
            }
            if (ev == Native.EVENT_SYSTEM_MOVESIZESTART) browserMoving = true;
            else if (ev == Native.EVENT_SYSTEM_MOVESIZEEND) { browserMoving = false; ownMove = DateTime.MinValue; Follow(false); }
            else if (ev == Native.EVENT_SYSTEM_MINIMIZESTART) WindowState = WindowState.Minimized;
            else if (ev == Native.EVENT_OBJECT_LOCATIONCHANGE && !Native.IsIconic(h))
            {
                if (browserMoving && !Native.IsZoomed(h)) Follow(true);
                else if (!browserMoving && Native.IsZoomed(h)) Follow(false);
            }
        }

        void OnStateChanged()
        {
            var s = Active;
            if (WindowState == WindowState.Maximized) { WindowState = WindowState.Normal; if (normalRect == null) ToggleMaximize(); return; }
            if (s == null) return;
            if (WindowState == WindowState.Minimized) foreach (var h in s.Windows) Native.ShowWindowAsync(h, Native.SW_HIDE);
            else ShowActive(true);
        }

        // Alt+1..9 only while this app or its browser is in front, so other programs keep their shortcuts.
        void UpdateHotkeys()
        {
            var fg = Native.GetForegroundWindow(); var s = Active;
            bool want = !dialogOpen && (fg == hwnd || (s != null && s.Windows.Contains(fg)));
            if (want == hotkeys) return;
            hotkeys = want;
            for (int i = 1; i <= 9; i++)
                if (want) Native.RegisterHotKey(hwnd, i, 0x4001, (uint)(0x30 + i)); else Native.UnregisterHotKey(hwnd, i);
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY)
            {
                int i = w.ToInt32() - 1;
                if (i >= 0 && i < data.Profiles.Count) Activate(data.Profiles[i].Id);
                handled = true;
            }
            return IntPtr.Zero;
        }

        // ---------- backup ----------

        void OpenBackupMenu()
        {
            if (busy) return;
            var m = new ContextMenu { Style = (Style)res["Menu"], PlacementTarget = backupBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            Item(m, "এখন ব্যাকআপ নিন", delegate { DoBackup(); }).IsEnabled = data.Profiles.Count > 0;
            Item(m, "ব্যাকআপ থেকে ফেরত আনুন", delegate { DoRestore(); });
            m.IsOpen = true;
        }

        async Task<bool> CloseAll()
        {
            var results = await Task.WhenAll(sessions.Values.ToList().Select(s => s.CloseAsync(12000)));
            foreach (var s in sessions.Values.ToList()) if (s.Exited) EndSession(s.Profile.Id);
            await Task.Delay(300);
            return results.All(x => x);
        }

        async void DoBackup()
        {
            string pw = Dialog(() => Dialogs.Password(this, res, true));
            if (pw == null) return;
            var d = new Microsoft.Win32.SaveFileDialog { Filter = "OneDeck ব্যাকআপ|*.onedeck", FileName = "OneDeck-" + DateTime.Now.ToString("yyyy-MM-dd") + ".onedeck" };
            if (Dialog(() => d.ShowDialog(this)) != true) return;
            string reopen = activeId, done = null, fail = null;
            busy = true; IsEnabled = false;
            try
            {
                Status("ব্যাকআপ হচ্ছে", "খোলা প্রোফাইলগুলো বন্ধ করছি...");
                if (!await CloseAll()) fail = "একটা প্রোফাইল বন্ধ হয়নি। কোনো পেজ হয়তো কিছু জানতে চাইছে। বন্ধ করে আবার চেষ্টা করুন।";
                else
                {
                    var copy = data.Profiles.ToList();
                    int n = await Task.Run(() => Backup.Create(copy, d.FileName, pw, name => Dispatcher.Invoke(() => Status("ব্যাকআপ হচ্ছে", name))));
                    done = copy.Count + "টা প্রোফাইল সেভ হয়েছে (" + n + "টা কুকি)।\n\nফাইলটা Google Drive বা পেনড্রাইভে রাখুন, যাতে পিসি নষ্ট হলেও থাকে। পাসওয়ার্ড ভুলে গেলে ফাইলটা আর খোলা যাবে না।";
                }
            }
            catch (Exception e) { fail = "ব্যাকআপ হয়নি: " + Deep(e); }
            finally { busy = false; IsEnabled = true; Render(); }
            if (fail != null) Error(fail); else Dialog(() => Dialogs.Message(this, res, "ব্যাকআপ হয়েছে", done, "ঠিক আছে", null));
            if (reopen != null) Activate(reopen);
        }

        async void DoRestore()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "OneDeck ব্যাকআপ|*.onedeck" };
            if (Dialog(() => d.ShowDialog(this)) != true) return;
            string pw = Dialog(() => Dialogs.Password(this, res, false));
            if (pw == null) return;
            string done = null, fail = null;
            busy = true; IsEnabled = false;
            try
            {
                Status("ফেরত আনছি", "ফাইল খুলছি...");
                var b = await Task.Run(() => Backup.Open(d.FileName, pw));
                var r = await Task.Run(() => Backup.Restore(b, data, name => Dispatcher.Invoke(() => Status("ফেরত আনছি", name))));
                int skipped = b.Profiles.Count - r.Count;
                done = r.Count + "টা প্রোফাইল ফেরত এসেছে।" + (skipped > 0 ? " " + skipped + "টা আগে থেকেই ছিল, তাই বদলাইনি।" : "")
                    + "\n\nকিছু সাইটে আবার লগইন লাগতে পারে। এক্সটেনশন থাকলে প্রোফাইল খুললে সেগুলোর পেজ আসবে, সেখান থেকে আবার যোগ করুন।";
            }
            catch (Exception e) { fail = Deep(e); }
            finally { busy = false; IsEnabled = true; Render(); }
            if (fail != null) Error(fail); else Dialog(() => Dialogs.Message(this, res, "ফেরত আনা শেষ", done, "ঠিক আছে", null));
        }

        // ---------- Gmail sign-in and sync ----------

        void Changed(string id) { reopened.Add(id); if (!data.Unsynced.Contains(id)) data.Unsynced.Add(id); }

        void OpenCloudMenu()
        {
            var m = new ContextMenu { Style = (Style)res["Menu"], PlacementTarget = cloudBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            Item(m, "এখন সিঙ্ক করুন", delegate { SyncNow(); }).IsEnabled = !syncing;
            Item(m, "লগ আউট", delegate
            {
                if (!Dialog(() => Dialogs.Message(this, res, "লগ আউট করবেন?", "এই পিসির প্রোফাইলগুলো থাকবে, Drive-এর কপিও থাকবে। শুধু সিঙ্ক বন্ধ হবে।", "লগ আউট", "থাক"))) return;
                var old = cloud; cloud = null; data.SyncError = null; data.Seen.Clear(); Store.Save(data); Render(); Task.Run(() => old.SignOut());
            });
            m.IsOpen = true;
        }
        async void SignIn()
        {
            if (!Cloud.HasClient)
            {
                if (!Dialog(() => Dialogs.Message(this, res, "একবারের সেটআপ", "Gmail লগইন চালু করতে আপনার নিজের Google Cloud থেকে একটা client ফাইল (JSON) লাগবে। ফাইলটা নামানো থাকলে বেছে নিন।", "ফাইল বাছুন", "পরে"))) return;
                var d = new Microsoft.Win32.OpenFileDialog { Filter = "Google client ফাইল|*.json" };
                if (Dialog(() => d.ShowDialog(this)) != true) return;
                try { Cloud.SaveClient(d.FileName); } catch (Exception e) { Error(Deep(e)); return; }
            }
            string fail = null, reopen = activeId;
            Cloud c = null;
            busy = true;
            using (var stop = new System.Threading.CancellationTokenSource())
            {
                if (Active != null) foreach (var h in Active.Windows) Native.ShowWindowAsync(h, Native.SW_HIDE);
                Status("ব্রাউজারে লগইন করুন", "Google-এর পেজ আপনার সাধারণ ব্রাউজারে খুলেছে। লগইন শেষ হলে এখানে নিজেই এগোবে।");
                emptyBtn.Content = "বাতিল করুন"; emptyBtn.Visibility = Visibility.Visible;
                signInStop = stop;
                try { c = await Task.Run(() => Cloud.SignIn(stop.Token)); }
                catch (Exception e) { if (!stop.IsCancellationRequested) fail = Deep(e); }
                signInStop = null;
            }
            bool ask = false;
            if (c != null) try { ask = await Task.Run(() => c.NeedsPassword()); } catch (Exception e) { fail = Deep(e); }
            WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState; base.Activate();
            if (ask && cloud != null && cloud.Email == c.Email) c.Password = cloud.Password;
            while (ask && fail == null)
            {
                if (c.Password == "") c.Password = Dialog(() => Dialogs.OldSyncPassword(this, res)) ?? "";
                if (c.Password == "") { c = null; break; }
                try { await Task.Run(() => c.CheckPassword()); break; }
                catch (Exception e) { c.Password = ""; Error(Deep(e)); }
            }
            busy = false;
            if (fail != null) Error("লগইন হয়নি: " + fail);
            if (fail != null || c == null) { Render(); ShowActive(true); return; }
            if (cloud == null || cloud.Email != c.Email) data.Seen.Clear();
            cloud = c; cloud.Save(); signInAgain = false; data.SyncError = null; Store.Save(data);
            int had = data.Profiles.Count;
            if (had == 0) Status("প্রোফাইলগুলো আনছি", "প্রথমবার একটু সময় লাগতে পারে।"); else { Render(); ShowActive(true); }
            await Pull(null);
            if (had == 0) Render();
            if (activeId == null && data.Profiles.Count > 0) Activate(reopen ?? data.Profiles[0].Id);
            if (data.Unsynced.Count + data.Deleted.Count > 0 && data.SyncError == null && had > 0) SyncNow();
        }
        System.Threading.CancellationTokenSource signInStop;

        // Browsers have to be closed only while their logins are read. Sending happens after they are open again.
        async void SyncNow()
        {
            if (busy || syncing || cloud == null) return;
            string reopen = activeId, fail = null; List<ProfileBackup> taken = null;
            busy = true;
            try
            {
                Status("লগইনগুলো পড়ছি", "২-৩ সেকেন্ডে প্রোফাইলটা আবার খুলবে।");
                if (!await CloseAll()) fail = "একটা প্রোফাইল বন্ধ হয়নি। সেটা বন্ধ করে আবার চেষ্টা করুন।";
                else taken = await Capture();
            }
            catch (Exception e) { fail = Deep(e); }
            busy = false; Render();
            if (reopen != null) Activate(reopen);
            if (fail != null) { Error("সিঙ্ক হয়নি: " + fail); return; }
            await Send(taken);
            await Pull(null);
        }

        bool Pending { get { return cloud != null && data.Unsynced.Count + data.Deleted.Count > 0; } }

        // Reads what changed since the last sync. Those profiles' browsers must be closed.
        async Task<List<ProfileBackup>> Capture()
        {
            var changed = data.Profiles.Where(p => data.Unsynced.Contains(p.Id)).ToList();
            foreach (var p in changed) reopened.Remove(p.Id);
            var got = new ProfileBackup[changed.Count];
            await Task.Run(() => Parallel.For(0, changed.Count, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i => got[i] = Backup.Capture(changed[i])));
            return got.ToList();
        }

        // Anything that could not be sent stays marked and goes along next time.
        async Task Send(List<ProfileBackup> taken)
        {
            await oneUpload.WaitAsync();
            var c = cloud;
            if (c == null) { oneUpload.Release(); return; }
            syncing = true; Render();
            var order = data.Profiles.Select(x => x.Id).ToList(); var deleted = data.Deleted.ToList();
            try
            {
                await Task.Run(() => c.Push(taken, order, deleted, (id, sum) => Dispatcher.Invoke(() =>
                {
                    if (cloud != c) return;
                    if (sum == null) { data.Deleted.Remove(id); data.Seen.Remove(id); return; }
                    data.Seen[id] = sum;
                    if (!reopened.Contains(id)) data.Unsynced.Remove(id);
                })));
                if (cloud == c) data.SyncError = null;
            }
            catch (Exception e) { Failed(c, e); }
            finally { syncing = false; Store.Save(data); oneUpload.Release(); Render(); }
        }

        void Failed(Cloud c, Exception e)
        {
            if (cloud != c) return;
            while (e.InnerException != null) e = e.InnerException;
            signInAgain = e is UnauthorizedAccessException;
            data.SyncError = signInAgain ? Cloud.Expired : "সিঙ্ক হয়নি: " + e.Message + "\nপ্রোফাইলগুলো এই পিসিতে ঠিক আছে। পরের বার আবার চেষ্টা হবে।";
        }

        // At startup: check Drive while the window comes up, but never hold the last profile back for more than a moment.
        async void Begin()
        {
            Task<Cloud.News> look = cloud == null ? null : Look();
            if (look != null) await Task.WhenAny(look, Task.Delay(1500));
            string last = activeId == null && data.Profiles.Any(x => x.Id == data.LastId) && !data.Off.Contains(data.LastId) ? data.LastId : null;
            bool newer = last != null && look != null && look.Status == TaskStatus.RanToCompletion && look.Result.Newer.Contains(last) && !data.Unsynced.Contains(last);
            var pull = newer ? Pull(look) : null;
            if (last != null) Activate(last); // waits by itself if newer logins are on their way
            if (look != null) await (pull ?? Pull(look));
        }

        Task<Cloud.News> Look()
        {
            var c = cloud; var here = data.Profiles.Select(x => x.Id).ToList(); var deleted = data.Deleted.ToList(); var seen = new Dictionary<string, string>(data.Seen);
            return Task.Run(() => c.Look(here, deleted, seen));
        }

        // Brings in profiles and newer logins from other PCs while the user keeps working.
        async Task Pull(Task<Cloud.News> look)
        {
            var c = cloud;
            if (c == null) return;
            try
            {
                if (look == null) look = Look();
                // Known at once at startup, so mark them before anything gets a chance to open.
                if (!look.IsCompleted) await look;
                var n = look.Result;
                foreach (var s in n.Sums) if (!data.Seen.ContainsKey(s.Key) && data.Profiles.Any(p => p.Id == s.Key)) data.Seen[s.Key] = s.Value;
                // A profile used here since the last sync keeps its own logins.
                var newer = n.Newer.Where(id => !sessions.ContainsKey(id) && !data.Unsynced.Contains(id)).ToList();
                foreach (string id in newer) updating.Add(id);
                await Task.WhenAll(newer.Select(id => Update(c, id, n.Sums[id])));
                foreach (string id in n.Missing)
                {
                    var p = await Task.Run(() => Backup.Prepare(c.Fetch(id)));
                    if (p == null || cloud != c || data.Profiles.Any(x => x.Id == p.Id)) continue;
                    data.Profiles.Add(p); data.Seen[id] = n.Sums[id]; Store.Save(data); Render();
                }
                if (data.SyncError != null && !Pending) data.SyncError = null;
                signInAgain = false;
            }
            catch (Exception e) { Failed(c, e); }
            Store.Save(data); Render();
        }

        async Task Update(Cloud c, string id, string sum)
        {
            var p = data.Profiles.First(x => x.Id == id);
            try
            {
                var b = await Task.Run(() => { var x = c.Fetch(id); Backup.Merge(x, p); return x; });
                p.Name = b.Profile.Name; p.Color = b.Profile.Color; p.StartUrl = Store.CleanUrl(b.Profile.StartUrl) ?? ""; p.Proxy = Store.CleanProxy(b.Profile.Proxy) ?? "";
                Work.Merge(b.Profile, p);
                data.Seen[id] = sum;
            }
            finally
            {
                updating.Remove(id);
                if (waitFor == id) Activate(id);
            }
        }
        void Status(string head, string text) { emptyTitle.Text = head; emptyText.Text = text; emptyBtn.Visibility = Visibility.Collapsed; }
        static string Deep(Exception e) { while (e.InnerException != null) e = e.InnerException; return e.Message; }

        // ---------- shutdown ----------

        async void OnClosing(object sender, CancelEventArgs e)
        {
            if (closing) return;
            e.Cancel = true;
            if (busy || leaving) return;
            ClosePeek();
            RECT r; Native.GetWindowRect(hwnd, out r);
            if (normalRect != null) r = normalRect.Value;
            double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (WindowState == WindowState.Normal) { data.Left = (int)(r.Left / k); data.Top = (int)(r.Top / k); data.Width = (int)(r.Width / k); data.Height = (int)(r.Height / k); }
            Store.Save(data);
            leaving = busy = true; comeBack = false;
            await Dispatcher.Yield(); // a window cannot be hidden from inside its own closing event
            Hide();
            bool ok = await CloseAll();
            // A profile still being filled from Drive must finish first.
            while (updating.Count > 0) await Task.Delay(100);
            List<ProfileBackup> taken = null;
            if (ok && Pending) try { taken = await Capture(); } catch (Exception x) { Failed(cloud, x); Store.Save(data); }
            busy = false;
            if (!ok)
            {
                // A page is asking something ("Leave site?"): show it rather than leaving a hidden browser behind.
                leaving = false; Show(); Render();
                var stuck = sessions.Keys.FirstOrDefault();
                if (stuck != null) { Activate(stuck); if (taken == null) return; }
            }
            if (comeBack) Return();
            if (taken != null) await Send(taken);
            if (!leaving) return; // opened again meanwhile
            closing = true; timer.Stop(); Close();
        }

        void Return() { leaving = false; Render(); if (data.LastId != null) Activate(data.LastId); }

        // OneDeck was started a second time: bring this one back.
        public void Reappear()
        {
            if (closing) return;
            if (!leaving) { if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; base.Activate(); return; }
            Show(); base.Activate();
            if (busy) { comeBack = true; Status("খুলছে", ""); } else Return();
        }

        // Windows is shutting down: do not hold it up. What was not sent stays marked for next time.
        public void WindowsIsClosing() { closing = true; Store.Save(data); }
        // Last resort on a crash: never leave browser windows invisible.
        public void RevealAll()
        {
            foreach (var s in sessions.Values) foreach (var h in s.Windows) Native.ShowWindowAsync(h, Native.SW_SHOWNA);
        }
    }
}
