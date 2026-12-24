using Bench.Core.Localization;
using Bench.Core.Performance;

namespace Bench.Core.Comparison;

/// <summary>Puts two states side by side. Differences that also occur without any work are called unchanged.</summary>
public static class Comparer
{
    private const long MinSpace = 100L << 20;

    /// <summary>Windows itself takes and returns some hundred megabytes; less than this is no deterioration.</summary>
    private const long MinLoss = 1L << 30;
    private const double MinLoadPoints = 10;
    private const double MinMemoryPoints = 5;
    private const double MinBootPercent = 15;

    public static ComparisonResult Compare(MachineSnapshot before, MachineSnapshot after)
    {
        var lines = new List<ComparisonLine>();
        foreach (var drive in after.Drives)
        {
            if (before.Drives.FirstOrDefault(d => d.Drive.Equals(drive.Drive, StringComparison.OrdinalIgnoreCase)) is not { } old) continue;
            var gained = drive.FreeBytes - old.FreeBytes;
            lines.Add(new ComparisonLine(Loc.T("compare.free", drive.Drive), Format.Bytes(old.FreeBytes), Format.Bytes(drive.FreeBytes),
                Math.Abs(gained) < MinSpace ? Same : Sign(gained) + Format.Bytes(Math.Abs(gained)), gained is <= -MinSpace and > -MinLoss ? ComparisonVerdict.Neutral : Verdict(gained, MinSpace)));
        }

        if (before.StartupPrograms is { } startupBefore && after.StartupPrograms is { } startupAfter)
            lines.Add(Count("compare.startup", startupBefore, startupAfter, moreIsWorse: true));
        // The number of running programs depends on what is open at the moment, so it is shown without a judgement.
        lines.Add(Count("compare.programs", before.Programs, after.Programs, moreIsWorse: null));
        lines.Add(Points("compare.memory", before.MemoryPercent, after.MemoryPercent, MinMemoryPoints));
        lines.Add(Points("compare.cpu", before.CpuPercent, after.CpuPercent, MinLoadPoints));

        if (before.BootMs is { } bootBefore && after.BootMs is { } bootAfter && after.BootTime > before.Time)
        {
            var change = 100 * (bootAfter / bootBefore - 1);
            lines.Add(new ComparisonLine(Loc.T("compare.boot"), Format.Milliseconds(bootBefore), Format.Milliseconds(bootAfter),
                Math.Abs(change) < MinBootPercent ? Same : Sign(change) + Format.Percent(Math.Abs(change)), Verdict(-change, MinBootPercent)));
        }

        if (before.Performance is { } old2 && after.Performance is { } now && old2.Version == now.Version)
        {
            foreach (var m in now.Measurements)
            {
                if (old2[m.Metric] is not (> 0 and var value) || m.Value <= 0) continue;
                if (PerformanceAnalyzer.IsDisk(m.Metric) && !old2.Drive.Equals(now.Drive, StringComparison.OrdinalIgnoreCase)) continue;
                var c = PerformanceAnalyzer.Judge(m, value);
                // On battery or beside other work the figures are shown, but nothing is concluded from them.
                var verdict = !old2.IsReliable || !now.IsReliable ? ComparisonVerdict.Neutral : c.Verdict switch
                {
                    PerformanceVerdict.Faster => ComparisonVerdict.Better,
                    PerformanceVerdict.Slower => ComparisonVerdict.Worse,
                    _ => ComparisonVerdict.Same,
                };
                lines.Add(new ComparisonLine(c.Name, c.BaselineText, c.Text,
                    verdict == ComparisonVerdict.Same ? Same : Loc.T(c.ChangePercent >= 0 ? "perf.faster" : "perf.slower", Format.Percent(Math.Abs(c.ChangePercent!.Value))), verdict));
            }
        }

        var gone = before.Findings.Where(f => after.Findings.All(a => a.Id != f.Id)).ToList();
        var added = after.Findings.Where(f => before.Findings.All(b => b.Id != f.Id)).ToList();
        return new ComparisonResult(lines, gone, after.Findings.Except(added).ToList(), added);
    }

    private static string Same => Loc.T("compare.same");

    private static string Sign(double value) => value > 0 ? "+" : "−";

    private static ComparisonVerdict Verdict(double gain, double limit) =>
        gain >= limit ? ComparisonVerdict.Better : gain <= -limit ? ComparisonVerdict.Worse : ComparisonVerdict.Same;

    private static ComparisonLine Count(string label, int before, int after, bool? moreIsWorse)
    {
        var change = after - before;
        return new ComparisonLine(Loc.T(label), Format.Count(before), Format.Count(after), change == 0 ? Same : Sign(change) + Format.Count(Math.Abs(change)),
            change == 0 ? ComparisonVerdict.Same : moreIsWorse is null ? ComparisonVerdict.Neutral : change > 0 == moreIsWorse ? ComparisonVerdict.Worse : ComparisonVerdict.Better);
    }

    private static ComparisonLine Points(string label, double before, double after, double limit)
    {
        var change = after - before;
        return new ComparisonLine(Loc.T(label), Format.Percent(before), Format.Percent(after),
            Math.Abs(change) < limit ? Same : Loc.T("compare.points", Sign(change) + Math.Abs(change).ToString("0", Loc.Culture)), Verdict(-change, limit));
    }
}
