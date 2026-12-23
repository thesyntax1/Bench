namespace Bench.Core.Security;

/// <summary>
/// When Microsoft stops security updates for a Windows version. Dates from
/// learn.microsoft.com/windows/release-health/windows11-release-information, December 2026.
/// </summary>
public static class WindowsSupport
{
    /// <summary>Last day of the paid or free extended updates private users can get for Windows 10.</summary>
    public static readonly DateOnly ExtendedEnd = new(2027, 10, 12);

    public const int Windows10 = 19045;

    private static readonly Dictionary<int, (DateOnly Home, DateOnly Enterprise)> Ends = new()
    {
        [Windows10] = (new(2025, 10, 14), new(2025, 10, 14)),
        [22000] = (new(2023, 10, 10), new(2024, 10, 8)),
        [22621] = (new(2024, 10, 8), new(2025, 10, 14)),
        [22631] = (new(2025, 11, 11), new(2026, 11, 10)),
        [26100] = (new(2026, 10, 13), new(2027, 10, 12)),
        [26200] = (new(2027, 10, 12), new(2028, 10, 10)),
        [26300] = (new(2028, 10, 10), new(2029, 10, 9)),
        [28000] = (new(2028, 3, 14), new(2029, 3, 13)),
    };

    /// <summary>Null for editions with their own rules (Server, LTSC) and versions newer than this table.</summary>
    public static DateOnly? End(int build, string edition)
    {
        edition = edition.EndsWith('N') ? edition[..^1] : edition;
        var enterprise = edition is "Enterprise" or "Education" or "IoTEnterprise" or "ServerRdsh";
        if (!enterprise && !edition.StartsWith("Core", StringComparison.Ordinal) && !edition.StartsWith("Professional", StringComparison.Ordinal)) return null;
        return Ends.TryGetValue(build, out var end) ? enterprise ? end.Enterprise : end.Home : null;
    }
}
