namespace Templing.Services;

/// <summary>
/// Times, durations and dates as the app shows them (see DESIGN.md, Formats): "1 hr 5 min", "2:05", "Sat 14 Nov",
/// "3 days ago". Text only: the maths is in <see cref="Stats"/>.
/// </summary>
public static class Format
{
    // Nothing here reads the clock: whatever depends on the date takes today (AppTime.Today), so tests can set it.

    /// <summary>Axis labels for <see cref="Stats.WeeklySeconds"/>; the last (current) week reads "This week".</summary>
    public static List<string> WeekLabels(List<(DateTime week, int sec)> weeks, DateTime today) =>
        weeks.Select((w, i) => i == weeks.Count - 1 && w.week == Stats.WeekStart(today) ? Strings.Stats_ThisWeek : w.week.ToString(Strings.Date_DayMonth)).ToList();

    /// <summary>Tooltip labels for <see cref="Stats.WeeklySeconds"/>: "Week of 9 Nov", "This week so far".</summary>
    public static List<string> WeekTips(List<(DateTime week, int sec)> weeks, DateTime today) =>
        weeks.Select((w, i) => i == weeks.Count - 1 && w.week == Stats.WeekStart(today) ? Strings.Stats_ThisWeekSoFar : string.Format(Strings.Stats_WeekOf, Date(w.week, today))).ToList();

    /// <summary>Durations in text: "45 sec", "10 min", "1 hr", "1 hr 5 min" (see DESIGN.md).</summary>
    public static string Duration(int sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        if (ts.TotalHours >= 1) return ts.Minutes == 0 ? Hr((int)ts.TotalHours) : Join(Hr((int)ts.TotalHours), Min(ts.Minutes));
        if (ts.TotalMinutes >= 1) return Min((int)ts.TotalMinutes);
        return sec <= 0 ? Min(0) : Sec(sec);
    }

    /// <summary>
    /// A set length in seconds (plan steps, goals), to the second: "2 min 30 sec", "1 hr 5 min". Unlike
    /// <see cref="Duration"/>, which rounds practised time down to the minute, a step set to 2:30 must not read "2 min".
    /// </summary>
    public static string SetLength(int sec)
    {
        if (sec <= 0) return Min(0);
        var ts = TimeSpan.FromSeconds(sec);
        var parts = new List<string>(3);
        if (ts.TotalHours >= 1) parts.Add(Hr((int)ts.TotalHours));
        if (ts.Minutes > 0) parts.Add(Min(ts.Minutes));
        if (ts.Seconds > 0) parts.Add(Sec(ts.Seconds));
        return Join([.. parts]);
    }

    // the units of a duration ("1 hr 5 min"), and how they're put together
    public static string Hr(int n) => string.Format(Strings.Time_Hr, n);
    public static string Min(int n) => string.Format(Strings.Time_Min, n);
    public static string Sec(int n) => string.Format(Strings.Time_Sec, n);
    static string Join(params string[] parts) => string.Join(Strings.Time_Join, parts);

    public static string Clock(double sec)
    {
        var ts = TimeSpan.FromSeconds(Stats.WholeSeconds(sec));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
    }

    /// <summary>Day label: "Sat 14 Nov", with the year only outside the current year (see DESIGN.md).</summary>
    public static string Day(DateTime d, DateTime today) => d.ToString(d.Year == today.Year ? Strings.Date_Day : Strings.Date_DayYear);

    /// <summary>A date without the weekday: "14 Nov", with the year only outside the current year.</summary>
    public static string Date(DateTime d, DateTime today) => d.ToString(d.Year == today.Year ? Strings.Date_DayMonth : Strings.Date_DayMonthYear);

    public static string Ago(DateTime? d, DateTime today)
    {
        if (d is null) return Strings.Ago_Never;
        var days = (today.Date - d.Value.Date).Days;
        return days switch { 0 => Strings.Ago_Today, 1 => Strings.Ago_Yesterday, < 7 => Strings.Ago_Days.Plural(days), < 30 => Strings.Ago_Weeks.Plural(days / 7), _ => d.Value.ToString(Strings.Date_DayMonthYear) };
    }
}
