using Bench.Core.Changes;
using Bench.Core.Crashes;
using Bench.Core.Events;
using Bench.Core.Freezes;
using Bench.Core.Localization;
using Bench.Core.Machine;
using Bench.Core.Performance;
using Bench.Core.Processes;
using Bench.Core.Repair;
using Bench.Core.Security;
using Bench.Core.Startup;
using Bench.Core.Stress;
using Bench.Core.Updates;

namespace Bench.Core.Diagnostics;

/// <summary>Everything the engine may look at. Null means "not measured" and never produces a finding.</summary>
public sealed record DiagnosticInput
{
    public required DateTimeOffset Now { get; init; }
    public SystemInfo? System { get; init; }
    public IReadOnlyList<SystemSample> RecentSamples { get; init; } = [];
    public IReadOnlyList<VolumeInfo> Volumes { get; init; } = [];
    public HardwareSnapshot Hardware { get; init; } = HardwareSnapshot.Unavailable;
    public IReadOnlyList<StartupItem>? Startup { get; init; }
    public IReadOnlyList<BootRecord> Boots { get; init; } = [];
    public IReadOnlyList<Incident>? Incidents { get; init; }

    /// <summary>Start of the period <see cref="Incidents"/> covers.</summary>
    public DateTimeOffset? IncidentsSince { get; init; }
    public IReadOnlyList<SystemChange> Changes { get; init; } = [];

    /// <summary>Latest results of the repair page, by drive; the empty key is Windows itself.</summary>
    public IReadOnlyDictionary<string, RepairRecord> Repairs { get; init; } = new Dictionary<string, RepairRecord>();
    /// <summary>What the crash dumps say, as far as the user has let Bench read them.</summary>
    public IReadOnlyList<CrashDump> Dumps { get; init; } = [];
    public IReadOnlyList<SecurityCheck> Security { get; init; } = [];
    public IReadOnlyList<UpdateIssue> UpdateIssues { get; init; } = [];
    public IReadOnlyList<FreezeRecord> Freezes { get; init; } = [];
    public IReadOnlyList<PerformanceResult> Performances { get; init; } = [];
    public IReadOnlyList<StressResult> Stresses { get; init; } = [];
    public IReadOnlyList<(ProcessGroup Group, IReadOnlyList<ProcessInsight> Insights)> Processes { get; init; } = [];
}

/// <summary>
/// Fixed, documented rules (docs/diagnostics.md). There is deliberately no overall score: a single number
/// would hide which measurement it came from.
/// </summary>
public static class DiagnosticEngine
{
    private const long Gigabyte = 1L << 30;

    public static IReadOnlyList<Finding> Evaluate(DiagnosticInput input)
    {
        var findings = new List<Finding>();
        DiskSpace(input, findings);
        DiskHealthState(input, findings);
        Memory(input, findings);
        Temperature(input, findings);
        BatteryWear(input, findings);
        Crashes(input, findings);
        Damage(input, findings);
        SecurityGaps(input, findings);
        StuckUpdates(input, findings);
        RepeatedFreezes(input, findings);
        LostSpeed(input, findings);
        FailedUnderLoad(input, findings);
        StartupLoad(input, findings);
        BootTrend(input, findings);
        BusyProcesses(input, findings);
        Uptime(input, findings);
        return findings.OrderByDescending(f => f.Severity).ToList();
    }

    private static void DiskSpace(DiagnosticInput input, List<Finding> findings)
    {
        foreach (var v in input.Volumes)
        {
            // Both conditions must hold: 8% free of a 4 TB drive is plenty, 8% of 128 GB is not.
            var critical = v.FreePercent < 5 && v.FreeBytes < 10 * Gigabyte;
            var low = v.FreePercent < 12 && v.FreeBytes < 40 * Gigabyte;
            if (!low) continue;
            // Small non-system volumes (recovery media, USB sticks) are often full on purpose.
            if (!v.IsSystem && v.TotalBytes < 32 * Gigabyte) continue;
            findings.Add(new Finding("disk.space." + v.Root, critical ? FindingSeverity.Critical : FindingSeverity.Attention,
                Loc.T("finding.space.title", v.Root.TrimEnd('\\', '/')),
                Loc.T(v.IsSystem ? "finding.space.why.system" : "finding.space.why.data"), Loc.T("finding.space.do"),
                Evidence(("evidence.free", $"{Format.Bytes(v.FreeBytes)} ({Format.Percent(v.FreePercent, 1)})"), ("evidence.capacity", Format.Bytes(v.TotalBytes))),
                FindingTarget.Storage));
        }
    }

    private static void DiskHealthState(DiagnosticInput input, List<Finding> findings)
    {
        foreach (var d in input.Hardware.Disks ?? [])
        {
            if (d.Health is DiskHealth.Warning or DiskHealth.Unhealthy)
                findings.Add(new Finding("disk.health." + d.Name, FindingSeverity.Critical, Loc.T("finding.diskhealth.title", d.Name),
                    Loc.T("finding.diskhealth.why"), Loc.T("finding.diskhealth.do"),
                    Evidence(("evidence.diskstate", Loc.T("disk.health." + d.Health))), FindingTarget.Health));
            else if (d.WearPercent >= 90)
                findings.Add(new Finding("disk.wear." + d.Name, FindingSeverity.Attention, Loc.T("finding.wear.title", d.Name),
                    Loc.T("finding.wear.why"), Loc.T("finding.diskhealth.do"),
                    Evidence(("evidence.wear", Format.Percent(d.WearPercent.Value))), FindingTarget.Health));
        }
    }

    private static void Memory(DiagnosticInput input, List<Finding> findings)
    {
        if (!Sustained(input.RecentSamples, TimeSpan.FromMinutes(1), out var samples)) return;
        var physical = samples.Average(s => s.MemoryPercent);
        var commit = samples.Average(s => s.CommitPercent);
        if (physical < 90 && commit < 90) return;
        var top = input.Processes.OrderByDescending(p => p.Group.MemoryBytes).FirstOrDefault().Group;
        findings.Add(new Finding("memory.pressure", commit >= 95 ? FindingSeverity.Critical : FindingSeverity.Attention,
            Loc.T("finding.memory.title"), Loc.T("finding.memory.why"), Loc.T("finding.memory.do"),
            Evidence(("evidence.memory", Format.Percent(physical)), ("evidence.commit", Format.Percent(commit)),
                ("evidence.topmemory", top is null ? "" : $"{top.Name} · {Format.Bytes(top.MemoryBytes)}")),
            FindingTarget.Processes));
    }

    private static void Temperature(DiagnosticInput input, List<Finding> findings)
    {
        var hottest = input.Hardware.ThermalZones?.MaxBy(z => z.Celsius);
        if (hottest is not { Celsius: >= 95 }) return;
        findings.Add(new Finding("thermal", FindingSeverity.Attention, Loc.T("finding.thermal.title"),
            Loc.T("finding.thermal.why"), Loc.T("finding.thermal.do"),
            Evidence(("evidence.temperature", $"{hottest.Celsius.ToString("0", Loc.Culture)} °C ({hottest.Name})")), FindingTarget.Health));
    }

    private static void BatteryWear(DiagnosticInput input, List<Finding> findings)
    {
        if (input.Hardware.Battery?.CapacityPercentOfDesign is not (> 0 and < 60 and var capacity)) return;
        findings.Add(new Finding("battery", FindingSeverity.Info, Loc.T("finding.battery.title"), Loc.T("finding.battery.why"),
            Loc.T("finding.battery.do"), Evidence(("evidence.battery", Format.Percent(capacity))), FindingTarget.Health));
    }

    private static void Crashes(DiagnosticInput input, List<Finding> findings)
    {
        if (input.Incidents is not { } incidents) return;
        var week = incidents.Where(i => input.Now - i.Time <= TimeSpan.FromDays(7)).ToList();
        var month = incidents.Where(i => input.Now - i.Time <= TimeSpan.FromDays(30)).ToList();

        foreach (var app in week.Where(i => i.Kind is IncidentKind.AppCrash or IncidentKind.AppHang).GroupBy(i => i.Subject, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() >= 3))
            findings.Add(WithChanges(input, incidents.Where(i => i.Kind is IncidentKind.AppCrash or IncidentKind.AppHang && i.Subject.Equals(app.Key, StringComparison.OrdinalIgnoreCase)).ToList(),
                "crash." + app.Key.ToLowerInvariant(), FindingSeverity.Attention, Loc.T("finding.crash.title", app.Key, app.Count()),
                Loc.T("finding.crash.why"), Loc.T("finding.crash.do"),
                Evidence(("evidence.last", Format.DateTime(app.Max(i => i.Time))), ("evidence.reason", app.MaxBy(i => i.Time)!.Explanation))));

        var bsod = month.Where(i => i.Kind == IncidentKind.BlueScreen).ToList();
        if (bsod.Count > 0)
        {
            var last = bsod.MaxBy(i => i.Time)!;
            var (why, suggestion, suspect) = ReadDumps(input, last);
            findings.Add(WithChanges(input, incidents.Where(i => i.Kind == IncidentKind.BlueScreen).ToList(),
                "bsod", bsod.Count > 1 ? FindingSeverity.Critical : FindingSeverity.Attention, Loc.T("finding.bsod.title", bsod.Count), why, suggestion,
                Evidence(("evidence.last", Format.DateTime(last.Time)), ("evidence.stopcode", last.Subject), ("evidence.suspect", suspect)), keepWhy: true) with { Target = FindingTarget.Crashes });
        }

        var shutdowns = month.Where(i => i.Kind == IncidentKind.UnexpectedShutdown).ToList();
        if (shutdowns.Count >= 2)
            findings.Add(new Finding("shutdown", FindingSeverity.Attention, Loc.T("finding.shutdown.title", shutdowns.Count),
                Loc.T("finding.shutdown.why"), Loc.T("finding.shutdown.do"),
                Evidence(("evidence.last", Format.DateTime(shutdowns.Max(i => i.Time)))), FindingTarget.Events));

        AddHardware(month, IncidentKind.HardwareError, "hardware", findings);
        AddHardware(month, IncidentKind.DiskError, "diskerror", findings, FindingTarget.Repair);
    }

    /// <summary>What the dumps add to the general explanation of the stop code, once they have been read.</summary>
    private static (string Why, string Suggestion, string Suspect) ReadDumps(DiagnosticInput input, Incident last)
    {
        var dumps = input.Dumps.Where(d => input.Now - d.Time <= TimeSpan.FromDays(30)).ToList();
        if (CrashAnalyzer.Common(dumps) is { } common)
            return (Loc.T("finding.bsod.why.driver", common.Suspect.Driver), common.Suspect.Suggestion,
                Loc.T("evidence.suspect.count", common.Suspect.Describe(), common.Dumps, common.Total));
        if (CrashAnalyzer.SuggestsMemory(dumps)) return (Loc.T("finding.bsod.why.memory"), Loc.T("finding.bsod.do.memory"), "");
        // Windows logs the crash at the next start, so the dump is always a little older than the event.
        var read = dumps.Any(d => last.Time - d.Time < TimeSpan.FromDays(1));
        return (last.Explanation, read ? Loc.T("finding.bsod.do") : Loc.T("finding.bsod.do") + " " + Loc.T("finding.bsod.do.read"), "");
    }

    private static void SecurityGaps(DiagnosticInput input, List<Finding> findings) =>
        findings.AddRange(input.Security.Where(c => c.Level is SecurityLevel.Attention or SecurityLevel.Critical).Select(c =>
            new Finding("security." + c.Topic, c.Level == SecurityLevel.Critical ? FindingSeverity.Critical : FindingSeverity.Attention,
                c.Status, c.Why, c.Suggestion, Evidence(("evidence.measured", c.Detail)), FindingTarget.Security)));

    /// <summary>Adds the changes that directly preceded the failures, if the log shows that they were absent before.</summary>
    private static Finding WithChanges(DiagnosticInput input, IReadOnlyList<Incident> all, string id, FindingSeverity severity,
        string title, string why, string suggestion, List<KeyValuePair<string, string>> evidence, bool keepWhy = false)
    {
        var suspects = ChangeCorrelator.Suspects(all, input.Changes, input.IncidentsSince);
        if (suspects.Count == 0) return new Finding(id, severity, title, why, suggestion, evidence, FindingTarget.Events);

        var first = all.Min(i => i.Time);
        var quiet = (int)(first - input.IncidentsSince!.Value).TotalDays;
        evidence.Add(new(Loc.T("evidence.first"), Format.DateTime(first)));
        evidence.AddRange(suspects.Select(c => new KeyValuePair<string, string>(Loc.T("evidence.change"), $"{c.Describe()} · {c.DescribeTime()}")));
        return new Finding(id, severity, title, (keepWhy ? why + " " : "") + Loc.T("finding.change.why", quiet), Loc.T("finding.change.do." + suspects[0].Kind), evidence, FindingTarget.Events);
    }

    private static void AddHardware(List<Incident> month, IncidentKind kind, string key, List<Finding> findings, FindingTarget target = FindingTarget.Events)
    {
        var items = month.Where(i => i.Kind == kind).ToList();
        if (items.Count == 0) return;
        findings.Add(new Finding(key, items.Any(i => i.Severity == IncidentSeverity.Critical) ? FindingSeverity.Critical : FindingSeverity.Attention,
            Loc.T($"finding.{key}.title"), Loc.T($"finding.{key}.why"), Loc.T($"finding.{key}.do"),
            Evidence(("evidence.count30", Format.Count(items.Count)), ("evidence.last", Format.DateTime(items.Max(i => i.Time)))), target));
    }

    private static void Damage(DiagnosticInput input, List<Finding> findings)
    {
        foreach (var (volume, record) in input.Repairs.Where(r => r.Value.HasDamage))
        {
            var key = volume.Length > 0 ? "volume" : "windows";
            var files = record.Results.SelectMany(r => r.Files).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            findings.Add(new Finding("damage." + (volume.Length > 0 ? volume : key), volume.Length > 0 ? FindingSeverity.Critical : FindingSeverity.Attention,
                Loc.T($"finding.damage.{key}.title", volume), Loc.T($"finding.damage.{key}.why"), Loc.T($"finding.damage.{key}.do"),
                Evidence(("evidence.checked", Format.DateTime(record.Time)), ("evidence.files", string.Join(", ", files.Take(4).Select(Path.GetFileName)))), FindingTarget.Repair));
        }
    }

    private static void RepeatedFreezes(DiagnosticInput input, List<Finding> findings)
    {
        foreach (var group in input.Freezes.Where(f => f.Key.Length > 0 && input.Now - f.Time <= TimeSpan.FromDays(7)).GroupBy(f => f.Key).Where(g => g.Count() >= 3))
        {
            var last = group.MaxBy(f => f.Time)!;
            findings.Add(new Finding("freeze." + group.Key.ToLowerInvariant(), FindingSeverity.Attention, Loc.T("finding.freeze.title", group.Count()),
                last.Clues[0].Why, last.Clues[0].Suggestion,
                Evidence(("evidence.cause", last.Title), ("evidence.last", Format.DateTime(last.Time))), FindingTarget.Freezes));
        }
    }

    private static void LostSpeed(DiagnosticInput input, List<Finding> findings)
    {
        var slower = PerformanceAnalyzer.Declined(input.Performances);
        if (slower.Count == 0) return;
        var disk = slower.Any(m => PerformanceAnalyzer.IsDisk(m.Metric));
        findings.Add(new Finding("performance", FindingSeverity.Attention, Loc.T("finding.slower.title"), Loc.T("finding.slower.why"),
            Loc.T(disk ? "finding.slower.do.disk" : "finding.slower.do.cpu"),
            slower.Select(m => new KeyValuePair<string, string>(m.Name, Loc.T("finding.slower.change", m.BaselineText, m.Text, Format.Percent(-m.ChangePercent!.Value)))).ToList(), FindingTarget.Performance));
    }

    private static void FailedUnderLoad(DiagnosticInput input, List<Finding> findings)
    {
        // Parts age and get replaced, so an old result says little about the PC of today.
        if (StressAnalyzer.Current(input.Stresses) is not { } test || input.Now - test.Time > TimeSpan.FromDays(90)) return;
        // Lost speed alone is usual for thin laptops; the page of the test explains it.
        if (StressAnalyzer.Issues(test).FirstOrDefault(i => i.Kind != StressIssueKind.Throttled) is not { } issue) return;
        findings.Add(new Finding("stress", StressAnalyzer.IsFault(issue.Kind) ? FindingSeverity.Critical : FindingSeverity.Attention, Loc.T("finding.stress.title", issue.Title),
            issue.Why, issue.Suggestion, Evidence(("evidence.last", Format.DateTime(test.Time)), ("evidence.duration", Format.Duration(test.Duration))), FindingTarget.Stress));
    }

    private static void StartupLoad(DiagnosticInput input, List<Finding> findings)
    {
        if (input.Startup is not { } startup) return;
        var enabled = startup.Where(s => s.Entry.IsEnabled && s.Entry.TargetExists).ToList();
        var heavy = enabled.Where(s => s.Impact.Level == ImpactLevel.High).ToList();
        if (heavy.Count == 0) return;
        findings.Add(new Finding("startup", heavy.Count >= 3 ? FindingSeverity.Attention : FindingSeverity.Info,
            Loc.T("finding.startup.title", enabled.Count, heavy.Count), Loc.T("finding.startup.why"), Loc.T("finding.startup.do"),
            heavy.Take(4).Select(s => new KeyValuePair<string, string>(s.Entry.DisplayName, s.Impact.Evidence)).ToList(), FindingTarget.Startup));
    }

    private static void BootTrend(DiagnosticInput input, List<Finding> findings)
    {
        var boots = input.Boots.OrderByDescending(b => b.Time).ToList();
        if (boots.Count < 6) return;
        // Medians, because one Windows Update restart would dominate an average.
        var recent = Median(boots.Take(3).Select(b => b.TotalMs));
        var earlier = Median(boots.Skip(3).Take(10).Select(b => b.TotalMs));
        if (recent < earlier * 1.3 || recent - earlier < 5000) return;
        // Entries that appeared after the last fast start and before the newest slow one.
        var arrivals = input.Changes.Where(c => c is { Kind: InventoryKind.Startup, Type: ChangeType.Added }
            && c.When.From >= boots[3].Time && c.When.To <= boots[0].Time).Select(c => c.Name).Take(4);
        findings.Add(new Finding("boot.trend", FindingSeverity.Attention, Loc.T("finding.boot.title"), Loc.T("finding.boot.why"), Loc.T("finding.boot.do"),
            Evidence(("evidence.boot.recent", Format.Milliseconds(recent)), ("evidence.boot.earlier", Format.Milliseconds(earlier)), ("evidence.boot.added", string.Join(", ", arrivals))), FindingTarget.Startup));
    }

    /// <summary>One finding for all of them, because one cause usually shows in several ways. Low space has its own rule.</summary>
    private static void StuckUpdates(DiagnosticInput input, List<Finding> findings)
    {
        if (input.UpdateIssues.FirstOrDefault(i => i.IsProblem && i.Kind != UpdateIssueKind.Space) is not { } issue) return;
        findings.Add(new Finding("updates", FindingSeverity.Attention, issue.Title, issue.Why, issue.Suggestion, Evidence(("evidence.update", issue.Detail)), FindingTarget.Updates));
    }

    private static void BusyProcesses(DiagnosticInput input, List<Finding> findings)
    {
        foreach (var (group, insights) in input.Processes)
        {
            if (insights.FirstOrDefault(i => i.Kind == InsightKind.MemoryGrowth) is { } growth)
                findings.Add(new Finding("proc.growth." + group.Name, FindingSeverity.Attention, Loc.T("finding.growth.title", group.Name),
                    growth.Text, Loc.T("finding.growth.do"), Evidence(("evidence.memorynow", Format.Bytes(group.MemoryBytes))), FindingTarget.Processes));
            if (insights.FirstOrDefault(i => i.Kind == InsightKind.Cpu) is { } cpu)
                findings.Add(new Finding("proc.cpu." + group.Name, FindingSeverity.Info, Loc.T("finding.cpu.title", group.Name),
                    cpu.Text, Loc.T("finding.cpu.do"), Evidence(("evidence.cpunow", Format.Percent(group.CpuPercent, 1))), FindingTarget.Processes));
        }
    }

    private static void Uptime(DiagnosticInput input, List<Finding> findings)
    {
        if (input.System is not { } system) return;
        var uptime = input.Now - system.BootTime;
        if (uptime < TimeSpan.FromDays(14)) return;
        findings.Add(new Finding("uptime", FindingSeverity.Info, Loc.T("finding.uptime.title", (int)uptime.TotalDays),
            Loc.T("finding.uptime.why"), Loc.T("finding.uptime.do"),
            Evidence(("evidence.boottime", Format.DateTime(system.BootTime))), FindingTarget.None));
    }

    /// <summary>True only when the samples cover the whole period, so a momentary peak is never reported.</summary>
    private static bool Sustained(IReadOnlyList<SystemSample> samples, TimeSpan period, out List<SystemSample> window)
    {
        window = [];
        if (samples.Count < 5) return false;
        var end = samples[^1].Time;
        window = samples.Where(s => end - s.Time <= period).ToList();
        return end - samples[0].Time >= period - TimeSpan.FromSeconds(5);
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    private static List<KeyValuePair<string, string>> Evidence(params (string Key, string Value)[] items) =>
        items.Where(i => i.Value.Length > 0).Select(i => new KeyValuePair<string, string>(Loc.T(i.Key), i.Value)).ToList();
}
