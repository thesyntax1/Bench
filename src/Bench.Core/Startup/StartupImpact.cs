using Bench.Core.Events;
using Bench.Core.Localization;
using Bench.Core.Processes;

namespace Bench.Core.Startup;

public enum ImpactLevel { Unknown, Low, Medium, High }

public sealed record StartupImpact(ImpactLevel Level, string Evidence);

public sealed record StartupItem(StartupEntry Entry, StartupImpact Impact);

/// <summary>
/// Rates a startup entry from measurements only. Windows' own boot record wins; otherwise the running
/// process is measured. When neither exists the answer is "unknown", never an estimate.
/// </summary>
public static class StartupImpactAnalyzer
{
    public static IReadOnlyList<StartupItem> Analyze(
        IEnumerable<StartupEntry> entries,
        IReadOnlyList<ProcessGroup> running,
        IReadOnlyList<StartupDelay> delays)
    {
        var groups = running.ToDictionary(g => g.Name, StringComparer.OrdinalIgnoreCase);
        return entries
            .Select(e => new StartupItem(e, Rate(e, groups, delays)))
            .OrderByDescending(i => i.Entry.IsEnabled)
            .ThenByDescending(i => i.Impact.Level)
            .ThenBy(i => i.Entry.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static StartupImpact Rate(StartupEntry entry, Dictionary<string, ProcessGroup> running, IReadOnlyList<StartupDelay> delays)
    {
        if (!entry.TargetExists) return new(ImpactLevel.Unknown, Loc.T("startup.impact.missing"));
        if (!entry.IsEnabled) return new(ImpactLevel.Unknown, Loc.T("startup.impact.disabled"));

        var exe = FileName(entry.ExecutablePath);
        if (exe is null) return new(ImpactLevel.Unknown, Loc.T("startup.impact.unmeasured"));

        var delay = delays.Where(d => string.Equals(FileName(d.FileName), exe, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d.Time).FirstOrDefault();
        if (delay is not null)
            return new(ImpactLevel.High, Loc.T("startup.impact.boot", Format.Milliseconds(delay.TotalMs), Format.DateTime(delay.Time)));

        if (!running.TryGetValue(exe, out var group)) return new(ImpactLevel.Unknown, Loc.T("startup.impact.unmeasured"));

        // CPU time is left out on purpose: it only grows, so after a day every program would look heavy.
        const long mb = 1L << 20;
        var level = group.MemoryBytes >= 300 * mb ? ImpactLevel.High
            : group.MemoryBytes >= 100 * mb ? ImpactLevel.Medium
            : ImpactLevel.Low;
        return new(level, Loc.T("startup.impact.running", Format.Bytes(group.MemoryBytes)));
    }

    // Paths come from Windows, but tests run elsewhere, so split on both separators explicitly.
    private static string? FileName(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
}
