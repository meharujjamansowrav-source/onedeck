using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OneDeck
{
    // The Lagoon look: a near-black one, and the brighter teal one that the app calls its white mode. Both have light text. Main.xaml and the dialogs refer to these brushes by name.
    public class Theme
    {
        public bool Light;
        string[] colors;

        static readonly string[] Keys = { "Base", "Veil", "Card", "Line", "Ink", "Soft", "Muted", "Popup", "PopupLine", "Field", "Hover", "Warn", "Ok", "Err" };
        string[] glow; // left top, left middle, left bottom

        public static readonly Theme White = new Theme { Light = true, glow = new[] { "#00A88F", "#1390D8", "#0A6F7A" },
            colors = "#04201F #9903201F #2BC8FFF2 #40C8FFF2 #F0FFFB #D2ECE7 #A3CAC3 #0A2E2D #2B5C58 #041918 #22FFFFFF #FFC65C #5FD0B5 #FF9B9B".Split(' ') };
        public static readonly Theme Dark = new Theme { glow = new[] { "#006B5B", "#0B5480", "#04444B" },
            colors = "#010A09 #B3010A09 #22C8FFF2 #36C8FFF2 #ECFBF7 #C6DDD8 #93B5AE #071615 #21433F #030D0C #22FFFFFF #FFC65C #5FD0B5 #FF9B9B".Split(' ') };

        public static Theme Current = Dark;

        // Dark unless light was chosen.
        public static Theme Find(string id) { return id == "white" ? White : Dark; }

        static Color C(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
        static Color Fade(Color c, double k) { c.A = (byte)(255 * k); return c; }

        // A soft round light. The gradual falloff gives the blurred look without a blur effect, which would cost graphics time.
        static Brush Light1(string hex, double strength)
        {
            var c = C(hex);
            var b = new RadialGradientBrush();
            foreach (double at in new[] { 0, 0.15, 0.3, 0.45, 0.6, 0.75, 0.9, 1 })
                b.GradientStops.Add(new GradientStop(Fade(c, strength * Math.Pow(Math.Cos(at * Math.PI / 2), 2)), at));
            b.Freeze(); return b;
        }

        public void Apply()
        {
            Current = this;
            var r = Application.Current.Resources;
            for (int i = 0; i < Keys.Length; i++) { var b = new SolidColorBrush(C(colors[i])); b.Freeze(); r[Keys[i]] = b; }
            for (int i = 0; i < 3; i++) { r["Glow" + (i + 1)] = Light1(glow[i], 1); r["Far" + (i + 1)] = Light1(glow[i], Light ? 0.6 : 0.42); }
        }

        // ---------- motion ----------

        public static bool Motion { get { return SystemParameters.ClientAreaAnimation; } } // off when Windows is set to show no animations

        public static DoubleAnimation Ease(double to, int ms)
        {
            return new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut } };
        }

        public static void FadeIn(UIElement e, int ms)
        {
            if (Motion) e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)));
        }
    }
}
