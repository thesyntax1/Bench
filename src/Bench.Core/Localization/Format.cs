namespace Bench.Core.Localization;

/// <summary>Human-readable formatting shared by the UI and the exported report.</summary>
public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static string Bytes(double bytes)
    {
        if (double.IsNaN(bytes) || bytes < 0) return "–";
        var unit = 0;
        while (bytes >= 1024 && unit < Units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        // Rounding can push a value to 1024 of the current unit; promote it so "1024 MB" never shows.
        if (unit < Units.Length - 1 && Math.Round(bytes) >= 1024)
        {
            bytes /= 1024;
            unit++;
        }

        var pattern = unit <= 1 || bytes >= 100 ? "0" : bytes >= 10 ? "0.#" : "0.##";
        return bytes.ToString(pattern, Loc.Culture) + " " + Units[unit];
    }

    public static string Rate(double bytesPerSecond) => Loc.T("unit.perSecond", Bytes(bytesPerSecond));

    public static string Percent(double value, int decimals = 0)
    {
        if (double.IsNaN(value)) return "–";
        var number = value.ToString("F" + decimals, Loc.Culture);
        return Loc.Language == "tr" ? "%" + number : number + "%";
    }

    public static string Count(long value) => value.ToString("N0", Loc.Culture);

    public static string Milliseconds(double ms) => ms >= 1000
        ? Loc.T("unit.seconds", (ms / 1000).ToString("0.#", Loc.Culture))
        : Loc.T("unit.milliseconds", ms.ToString(ms < 10 ? "0.#" : "0", Loc.Culture));

    public static string Duration(TimeSpan span)
    {
        if (span.TotalDays >= 1) return Loc.T("unit.daysHours", (int)span.TotalDays, span.Hours);
        if (span.TotalHours >= 1) return Loc.T("unit.hoursMinutes", (int)span.TotalHours, span.Minutes);
        if (span.TotalMinutes >= 1) return Loc.T("unit.minutes", (int)span.TotalMinutes);
        return Loc.T("unit.seconds", Math.Max(0, (int)span.TotalSeconds));
    }

    public static string DateTime(DateTimeOffset time) => time.ToLocalTime().ToString("d MMM yyyy HH:mm", Loc.Culture);

    public static string Date(DateTimeOffset time) => time.ToLocalTime().ToString("d MMM yyyy", Loc.Culture);

    public static string Day(DateTimeOffset time) => time.ToLocalTime().ToString("d MMMM, dddd", Loc.Culture);

    public static string Time(DateTimeOffset time) => time.ToLocalTime().ToString("HH:mm", Loc.Culture);
}
