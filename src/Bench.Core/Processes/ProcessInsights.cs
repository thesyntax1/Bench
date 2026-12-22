using Bench.Core.Localization;

namespace Bench.Core.Processes;

public enum InsightKind { Role, Cpu, Memory, MemoryGrowth, DiskActivity, Handles, MultiProcess, Normal, Collecting }

public sealed record ProcessInsight(InsightKind Kind, string Text, bool NeedsAttention);

/// <summary>Explains why an application uses what it uses. Every sentence is backed by a measured number.</summary>
public static class ProcessInsights
{
    public const double SustainedCpuPercent = 15;
    public const long HighMemoryBytes = 1L << 30;
    public const double HighIoBytesPerSecond = 20L << 20;
    public const int HighHandleCount = 20_000;
    private const int MinPointsForTrend = 30;
    private const int MinPointsForAverage = 3;

    private static readonly Dictionary<string, string> KnownRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["System"] = "system", ["Registry"] = "registry", ["Memory Compression"] = "memcompression",
        ["svchost.exe"] = "svchost", ["MsMpEng.exe"] = "defender", ["dwm.exe"] = "dwm", ["explorer.exe"] = "explorer",
        ["SearchIndexer.exe"] = "searchindexer", ["SearchHost.exe"] = "searchhost", ["WmiPrvSE.exe"] = "wmi",
        ["TiWorker.exe"] = "tiworker", ["TrustedInstaller.exe"] = "tiworker", ["audiodg.exe"] = "audiodg",
        ["csrss.exe"] = "core", ["wininit.exe"] = "core", ["winlogon.exe"] = "core", ["services.exe"] = "core",
        ["lsass.exe"] = "lsass", ["smss.exe"] = "core", ["fontdrvhost.exe"] = "core", ["conhost.exe"] = "conhost",
        ["RuntimeBroker.exe"] = "runtimebroker", ["spoolsv.exe"] = "spooler", ["OneDrive.exe"] = "onedrive",
        ["msedgewebview2.exe"] = "webview", ["chrome.exe"] = "browser", ["msedge.exe"] = "browser",
        ["firefox.exe"] = "browser", ["brave.exe"] = "browser", ["opera.exe"] = "browser",
    };

    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "Memory Compression", "Secure System", "smss.exe", "csrss.exe", "wininit.exe",
        "winlogon.exe", "services.exe", "lsass.exe", "svchost.exe", "dwm.exe", "fontdrvhost.exe", "MsMpEng.exe",
        "LsaIso.exe", "Idle",
    };

    /// <summary>Ending one of these takes Windows down or signs the user out, so the product never offers it.</summary>
    public static bool IsProtected(string name) => Protected.Contains(name);

    public static IReadOnlyList<ProcessInsight> Explain(ProcessGroup group, IReadOnlyList<GroupPoint> history, ulong memoryTotal)
    {
        var insights = new List<ProcessInsight>();
        if (KnownRoles.TryGetValue(group.Name, out var role))
            insights.Add(new(InsightKind.Role, Loc.T("proc.role." + role), false));

        var hasHistory = history.Count >= MinPointsForAverage;
        var window = hasHistory ? history[^1].Time - history[0].Time : TimeSpan.Zero;

        if (hasHistory)
        {
            // Judge CPU on the last minute; older points would hide a load that has just started.
            var recent = history.Skip(Math.Max(0, history.Count - 6)).ToList();
            var cpu = recent.Average(p => p.CpuPercent);
            if (cpu >= SustainedCpuPercent)
                insights.Add(new(InsightKind.Cpu, Loc.T("proc.why.cpu", Format.Percent(cpu, 1), Format.Duration(recent[^1].Time - recent[0].Time)), true));

            var io = recent.Average(p => p.IoBytesPerSecond);
            if (io >= HighIoBytesPerSecond)
                insights.Add(new(InsightKind.DiskActivity, Loc.T("proc.why.io", Format.Rate(io)), true));

            if (MemoryTrend(history) is { } growth)
                insights.Add(new(InsightKind.MemoryGrowth, Loc.T("proc.why.growth", Format.Bytes(growth), Format.Duration(window)), true));
        }

        if (group.MemoryBytes >= HighMemoryBytes)
        {
            var share = memoryTotal == 0 ? 0 : 100.0 * group.MemoryBytes / memoryTotal;
            insights.Add(new(InsightKind.Memory, Loc.T("proc.why.memory", Format.Bytes(group.MemoryBytes), Format.Percent(share)), share >= 25));
        }

        if (group.Processes.Count >= 5 && role is not "svchost")
            insights.Add(new(InsightKind.MultiProcess, Loc.T("proc.why.multi", group.Processes.Count), false));

        if (group.HandleCount >= HighHandleCount && group.Name is not "System" && role is not "svchost")
            insights.Add(new(InsightKind.Handles, Loc.T("proc.why.handles", Format.Count(group.HandleCount)), false));

        if (!hasHistory)
            insights.Add(new(InsightKind.Collecting, Loc.T("proc.why.collecting"), false));
        else if (!insights.Any(i => i.Kind is InsightKind.Cpu or InsightKind.DiskActivity or InsightKind.MemoryGrowth or InsightKind.Memory))
            insights.Add(new(InsightKind.Normal, Loc.T("proc.why.normal", Format.Duration(window)), false));

        return insights;
    }

    /// <summary>
    /// Bytes gained over the window when memory climbs steadily, otherwise null. Requires a long window,
    /// meaningful growth and a good linear fit, so ordinary load spikes are not reported as leaks.
    /// </summary>
    public static double? MemoryTrend(IReadOnlyList<GroupPoint> points)
    {
        if (points.Count < MinPointsForTrend) return null;
        var t0 = points[0].Time;
        double n = points.Count, sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
        foreach (var p in points)
        {
            double x = (p.Time - t0).TotalSeconds, y = p.MemoryBytes;
            sx += x; sy += y; sxx += x * x; sxy += x * y; syy += y * y;
        }

        var dx = n * sxx - sx * sx;
        var dy = n * syy - sy * sy;
        if (dx <= 0 || dy <= 0) return null;
        var cov = n * sxy - sx * sy;
        var slope = cov / dx;
        var r2 = cov * cov / (dx * dy);
        var gained = slope * (points[^1].Time - t0).TotalSeconds;
        var baseline = Math.Max(1, points[0].MemoryBytes);
        return r2 >= 0.85 && gained >= 100L << 20 && gained / baseline >= 0.2 ? gained : null;
    }
}
