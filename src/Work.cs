using System;
using System.Globalization;
using System.Linq;

namespace OneDeck
{
    // The record of when a profile was last worked in, and how many days are left until it is due again.
    static class Work
    {
        const string Stored = "yyyy-MM-dd";

        public static DateTime? Last(ProfileItem p)
        {
            DateTime d;
            return DateTime.TryParseExact(p.LastWork ?? "", Stored, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null;
        }

        public static void Set(ProfileItem p, DateTime? day) { p.LastWork = day == null ? null : day.Value.ToString(Stored, CultureInfo.InvariantCulture); }

        // Another PC may know of a later day.
        public static void Merge(ProfileItem from, ProfileItem to)
        {
            if (Last(from) != null && (Last(to) == null || Last(from) > Last(to))) to.LastWork = from.LastWork;
            if (!string.IsNullOrEmpty(from.LastWork) ||from.EveryDays > 0) to.EveryDays = from.EveryDays; // a PC with an older OneDeck sends neither
        }

        public static string Bangla(string s) { return new string(s.Select(c => c >= '0' && c <= '9' ? (char)(c - '0' + '০') : c).ToArray()); }
        public static string Latin(string s) { return new string(s.Select(c => c >= '০' && c <= '৯' ? (char)(c - '০' + '0') : c).ToArray()); }
        public static string Show(DateTime d) { return Bangla(d.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)); }

        public static string Ago(int days) { return days <= 0 ? "আজ কাজ হয়েছে" : days == 1 ? "গতকাল কাজ হয়েছে" : Bangla(days.ToString()) + " দিন আগে কাজ"; }

        // The small tag above the name. The color is the name of a theme brush.
        public static string Tag(ProfileItem p, DateTime today, out string color)
        {
            color = "Muted";
            var last = Last(p);
            if (last == null) return "কাজের হিসাব নেই";
            int days = Math.Max(0, (today - last.Value).Days);
            if (p.EveryDays <= 0) return Ago(days);
            int left = p.EveryDays - days;
            color = left < 0 ? "Err" : left <= 1 ? "Warn" : "Ok";
            return left < 0 ? Bangla((-left).ToString()) + " দিন পার হয়েছে" : left == 0 ? "আজ কাজের দিন" : Bangla(left.ToString()) + " দিন বাকি";
        }

        public static string Details(ProfileItem p, DateTime today)
        {
            var last = Last(p);
            if (last == null) return "শেষ কাজ: হিসাব নেই";
            return "শেষ কাজ: " + Show(last.Value) + " (" + Ago(Math.Max(0, (today - last.Value).Days)) + ")"
                + (p.EveryDays > 0 ? "\nপরের কাজ: " + Show(last.Value.AddDays(p.EveryDays)) : "");
        }
    }
}
