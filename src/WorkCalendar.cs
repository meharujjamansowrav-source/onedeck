using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace OneDeck
{
    // The small calendar that opens at a profile's work tag. A click on a day sets the last day of work and closes it.
    class WorkCalendar
    {
        static readonly string[] Months = { "জানুয়ারি", "ফেব্রুয়ারি", "মার্চ", "এপ্রিল", "মে", "জুন", "জুলাই", "আগস্ট", "সেপ্টেম্বর", "অক্টোবর", "নভেম্বর", "ডিসেম্বর" };
        static readonly string[] Days = { "রবি", "সোম", "মঙ্গল", "বুধ", "বৃহঃ", "শুক্র", "শনি" };

        public readonly Popup Popup;
        public bool Finished; // a day was picked or Esc pressed, as opposed to a click somewhere else
        readonly ProfileItem p;
        readonly ResourceDictionary res;
        readonly Action changed;
        readonly Grid grid = new Grid();
        readonly TextBlock month = Words("", 14, "Ink"), every = Words("", 13, "Ink");
        readonly ButtonBase next, less, all;
        DateTime shown;

        // changed runs after every change; forAll gives every profile the same number of days.
        public WorkCalendar(Window owner, Rect at, bool beside, ResourceDictionary res, ProfileItem p, Action changed, Action forAll)
        {
            this.p = p; this.res = res; this.changed = changed;
            var last = Work.Last(p) ?? DateTime.Today;
            shown = new DateTime(last.Year, last.Month, 1);

            var body = new StackPanel { Width = 266 };
            var head = Words(p.Name + ": শেষ কোন দিন কাজ করেছেন?", 13, "Muted"); head.Margin = new Thickness(6, 2, 6, 6); head.TextTrimming = TextTrimming.CharacterEllipsis;
            body.Children.Add(head);

            var bar = new DockPanel();
            var before = Glyph("\uE76B", "আগের মাস", delegate { Go(-1); }); DockPanel.SetDock(before, Dock.Left);
            next = Glyph("\uE76C", "পরের মাস", delegate { Go(1); }); DockPanel.SetDock(next, Dock.Right);
            month.FontWeight = FontWeights.SemiBold; month.HorizontalAlignment = HorizontalAlignment.Center;
            bar.Children.Add(before); bar.Children.Add(next); bar.Children.Add(month); body.Children.Add(bar);

            for (int i = 0; i < 7; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 7; i++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(i == 0 ? 24 : 34) });
            body.Children.Add(grid);

            var line = new Border { Height = 1, Margin = new Thickness(4, 6, 4, 6) }; line.SetResourceReference(Border.BackgroundProperty, "PopupLine");
            body.Children.Add(line);
            var row = new DockPanel();
            var more = Step("\uE710", "দিন বাড়ান", 1); DockPanel.SetDock(more, Dock.Right);
            less = Step("\uE738", "দিন কমান", -1); DockPanel.SetDock(less, Dock.Right);
            every.Margin = new Thickness(6, 0, 0, 0);
            row.Children.Add(more); row.Children.Add(less); row.Children.Add(every); body.Children.Add(row);

            var foot = new DockPanel { LastChildFill = false };
            all = Small("সব প্রোফাইলে একই দিন", delegate { forAll(); all.Content = "সব প্রোফাইলে বসেছে"; all.IsEnabled = false; });
            foot.Children.Add(all);
            if (Work.Last(p) != null)
            {
                var clear = Small("তারিখ মুছুন", delegate { Pick(null); }); DockPanel.SetDock(clear, Dock.Right);
                foot.Children.Add(clear);
            }
            body.Children.Add(foot);

            var frame = new Border { Child = body, Padding = new Thickness(8), CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1), Focusable = true, FocusVisualStyle = null };
            frame.SetResourceReference(Border.BackgroundProperty, "Popup"); frame.SetResourceReference(Border.BorderBrushProperty, "PopupLine");
            TextElement.SetFontFamily(frame, new FontFamily("Segoe UI, Nirmala UI"));
            KeyboardNavigation.SetTabNavigation(frame, KeyboardNavigationMode.Cycle);
            // The list is drawn anew while this is open, so it is placed by the spot in the window, not by the tag itself.
            Popup = new Popup { Child = frame, PlacementTarget = owner, PlacementRectangle = at, Placement = beside ? PlacementMode.Right : PlacementMode.Bottom, VerticalOffset = beside ? 0 : 4, HorizontalOffset = beside ? 6 : 0, StaysOpen = false, AllowsTransparency = true, PopupAnimation = Theme.Motion ? PopupAnimation.Fade : PopupAnimation.None };
            frame.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; Finish(); } };
            Popup.Opened += delegate { Keyboard.Focus(frame); };
            Draw(); DrawEvery();
        }

        void Go(int by) { shown = shown.AddMonths(by); Draw(); }

        void Pick(DateTime? day) { Work.Set(p, day); changed(); Finish(); }
        void Finish() { Finished = true; Popup.IsOpen = false; }

        void Draw()
        {
            var today = DateTime.Today; var last = Work.Last(p);
            month.Text = Months[shown.Month - 1] + " " + Work.Bangla(shown.Year.ToString());
            next.IsEnabled = shown.AddMonths(1) <= today;
            grid.Children.Clear();
            for (int i = 0; i < 7; i++) { var w = Words(Days[i], 11, "Muted"); w.HorizontalAlignment = HorizontalAlignment.Center; Grid.SetColumn(w, i); grid.Children.Add(w); }
            for (var d = shown; d.Month == shown.Month; d = d.AddDays(1))
            {
                var day = d; int cell = (int)shown.DayOfWeek + d.Day - 1;
                var b = Cell(new Button(), Work.Bangla(d.Day.ToString()), Work.Show(d), delegate { Pick(day); });
                b.IsEnabled = d <= today; b.Margin = new Thickness(1);
                if (d == today) { b.SetResourceReference(Control.BorderBrushProperty, "Ok"); b.ToolTip = "আজ"; }
                if (d == last) { b.Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x7A, 0x68)); b.Foreground = Brushes.White; b.FontWeight = FontWeights.SemiBold; b.ToolTip = "শেষ কাজের দিন"; }
                Grid.SetColumn(b, cell % 7); Grid.SetRow(b, 1 + cell / 7); grid.Children.Add(b);
            }
        }

        void DrawEvery()
        {
            every.Text = p.EveryDays > 0 ? Work.Bangla(p.EveryDays.ToString()) + " দিন পরপর কাজ" : "কত দিন পরপর কাজ?";
            less.IsEnabled = p.EveryDays > 0;
            all.Content = "সব প্রোফাইলে একই দিন"; all.IsEnabled = true;
        }

        ButtonBase Step(string glyph, string name, int by)
        {
            var b = Cell(new RepeatButton { Delay = 400, Interval = 70 }, glyph, name, delegate { p.EveryDays = Math.Max(0, Math.Min(365, p.EveryDays + by)); DrawEvery(); changed(); });
            b.FontFamily = new FontFamily("Segoe MDL2 Assets"); b.FontSize = 11; b.Width = 34; b.Height = 32; return b;
        }

        ButtonBase Glyph(string glyph, string name, Action act)
        {
            var b = Cell(new Button(), glyph, name, act); b.FontFamily = new FontFamily("Segoe MDL2 Assets"); b.FontSize = 11; b.Width = 34; b.Height = 32; return b;
        }

        ButtonBase Small(string text, Action act)
        {
            var b = Cell(new Button(), text, text, act); b.FontSize = 12; b.Padding = new Thickness(6, 5, 6, 5); b.SetResourceReference(Control.ForegroundProperty, "Soft"); return b;
        }

        ButtonBase Cell(ButtonBase b, string text, string name, Action act)
        {
            b.Style = (Style)res["Cell"]; b.Content = text; b.Click += delegate { act(); };
            AutomationProperties.SetName(b, name); return b;
        }

        static TextBlock Words(string text, double size, string color)
        {
            var t = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, color); return t;
        }
    }
}
