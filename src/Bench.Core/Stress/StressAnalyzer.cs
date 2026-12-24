using Bench.Core.Events;
using Bench.Core.Localization;
using Bench.Core.Machine;

namespace Bench.Core.Stress;

/// <summary>Judges an endurance test. Computers do not miscalculate, so one single wrong result is a fault.</summary>
public static class StressAnalyzer
{
    public const double ZoneLimit = 95;
    public const double DiskLimit = 75;
    private const double ThrottledPercent = 75;

    /// <summary>The records of a crash are written while Windows starts again.</summary>
    private static readonly TimeSpan LogDelay = TimeSpan.FromMinutes(10);

    /// <summary>Hottest reading and whether it is past the limit of its kind.</summary>
    public static (double? Celsius, bool TooHot) Heat(HardwareSnapshot hardware)
    {
        var zones = (hardware.ThermalZones ?? []).Select(z => z.Celsius).ToList();
        var disks = (hardware.Disks ?? []).Select(d => d.TemperatureCelsius).OfType<double>().ToList();
        var all = zones.Concat(disks).ToList();
        return (all.Count == 0 ? null : all.Max(), zones.Any(z => z >= ZoneLimit) || disks.Any(d => d >= DiskLimit));
    }

    /// <summary>
    /// Finds out what became of a test that never came to its end. Null as long as this cannot be told: the test may
    /// still run in another process, and right after a start Windows has not yet written down why it had stopped.
    /// </summary>
    public static StressResult? Settle(StressResult open, DateTimeOffset bootTime, IReadOnlyList<Incident>? incidents, DateTimeOffset now)
    {
        if (now - open.LastAlive < TimeSpan.FromMinutes(2)) return null;
        if (bootTime <= open.LastAlive) return open with { End = StressEnd.BenchClosed };
        var stops = (incidents ?? []).Where(i => i.Kind is IncidentKind.UnexpectedShutdown or IncidentKind.BlueScreen
            && i.Time >= open.LastAlive.AddMinutes(-1) && i.Time <= bootTime + LogDelay).Select(i => new StressEvent(i.Time, i.Kind, i.Title)).ToList();
        if (stops.Count > 0) return open with { End = StressEnd.PcStopped, Events = stops };
        // Without a record of a crash the PC was simply restarted.
        return now - bootTime < LogDelay ? null : open with { End = StressEnd.BenchClosed };
    }

    /// <summary>Most serious first.</summary>
    public static IReadOnlyList<StressIssue> Issues(StressResult r)
    {
        var kinds = new List<StressIssueKind>();
        if (r.End == StressEnd.PcStopped) kinds.Add(r.Events.Any(e => e.Kind == IncidentKind.BlueScreen) ? StressIssueKind.BlueScreen : StressIssueKind.PcStopped);
        foreach (var part in r.Parts.Where(p => p.WasTested))
        {
            if (part.Code != 0 && part.Part is (StressPart.Graphics or StressPart.Disk)) kinds.Add(part.Part == StressPart.Graphics ? StressIssueKind.GraphicsReset : StressIssueKind.DiskAccess);
            else if (part.Errors > 0) kinds.Add(part.Part switch
            {
                StressPart.Cpu => StressIssueKind.Calculation,
                StressPart.Memory => StressIssueKind.Memory,
                StressPart.Disk => StressIssueKind.DiskData,
                _ => StressIssueKind.Graphics,
            });
        }

        if (r.Events.Any(e => e.Kind == IncidentKind.DisplayReset)) kinds.Add(StressIssueKind.GraphicsReset);
        if (r.Events.Any(e => e.Kind == IncidentKind.HardwareError)) kinds.Add(StressIssueKind.HardwareEvent);
        if (r.Events.Any(e => e.Kind == IncidentKind.DiskError)) kinds.Add(StressIssueKind.DiskEvent);
        if (r.End == StressEnd.TooHot) kinds.Add(StressIssueKind.TooHot);
        if (r.SustainedPercent < ThrottledPercent) kinds.Add(StressIssueKind.Throttled);
        return kinds.Distinct().Order().Select(k => new StressIssue(k, Loc.T("stress.issue." + k), Why(k, r), Loc.T("stress.do." + k))).ToList();
    }

    public static StressVerdict Judge(StressResult r)
    {
        var issues = Issues(r);
        return issues.Any(i => IsFault(i.Kind)) ? StressVerdict.Failed
            : r.End == StressEnd.TooHot ? StressVerdict.Weak
            : r.End != StressEnd.Completed ? StressVerdict.Unfinished
            : issues.Count > 0 ? StressVerdict.Weak : StressVerdict.Passed;
    }

    /// <summary>Heat and lost speed can be cleaned away; the others mean that something does not work as it should.</summary>
    public static bool IsFault(StressIssueKind kind) => kind is not (StressIssueKind.TooHot or StressIssueKind.Throttled);

    /// <summary>
    /// The test that says how the PC is now. A test that was broken off says nothing against an earlier fault, and
    /// neither does one that ran shorter or left out the part concerned.
    /// </summary>
    public static StressResult? Current(IReadOnlyList<StressResult> history)
    {
        StressResult? current = null;
        foreach (var r in history.Where(r => r.End != StressEnd.Running).OrderBy(r => r.Time))
        {
            var verdict = Judge(r);
            if (verdict == StressVerdict.Unfinished) continue;
            if (verdict == StressVerdict.Passed && current is not null && Judge(current) != StressVerdict.Passed
                && (r.Duration < current.Duration - TimeSpan.FromSeconds(10) || current.Parts.Any(p => p.WasTested && !r.Parts.Any(n => n.Part == p.Part && n.WasTested)))) continue;
            current = r;
        }

        return current;
    }

    public static string Headline(StressResult r) => Loc.T("stress.verdict." + Judge(r), Format.Duration(r.Duration));

    /// <summary>What was tested and what came out, for one part.</summary>
    public static string Describe(StressPartResult p)
    {
        if (p.Skip != StressSkip.None) return Loc.T("stress.skip." + p.Skip);
        if (!p.WasTested) return Loc.T("stress.preparing");
        var result = p.Code != 0 ? Loc.T("stress.failed", $"0x{p.Code:X8}") : p.Errors > 0 ? Loc.T("stress.errors", Format.Count(p.Errors)) : Loc.T("stress.noerrors");
        return Loc.T("stress.checked." + p.Part, Format.Count(p.Checks), Format.Bytes(p.Bytes)) + " " + result;
    }

    public static string Name(StressPartResult p) => p.Name.Length > 0 ? $"{Loc.T("stress.part." + p.Part)} · {p.Name}" : Loc.T("stress.part." + p.Part);

    private static string Why(StressIssueKind kind, StressResult r) => kind switch
    {
        StressIssueKind.PcStopped or StressIssueKind.BlueScreen => Loc.T("stress.why." + kind, Format.Duration(r.Duration)),
        StressIssueKind.TooHot => Loc.T("stress.why.TooHot", r.MaxTemperature is { } t ? t.ToString("0", Loc.Culture) + " °C" : "–"),
        StressIssueKind.Throttled => Loc.T("stress.why.Throttled", Format.Percent(r.SustainedPercent ?? 0)),
        _ => Loc.T("stress.why." + kind),
    };
}
