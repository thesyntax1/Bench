using Bench.Core.Localization;

namespace Bench.Core.Performance;

/// <summary>Compares a PC only with its own earlier results, never with other PCs.</summary>
public static class PerformanceAnalyzer
{
    private const int BaselineResults = 3;

    /// <summary>Compares with the first reliable results of the same test, so a slow decline is not hidden by recent values.</summary>
    /// <param name="history">Results in any order. The given result and later ones are ignored.</param>
    public static IReadOnlyList<MetricComparison> Compare(PerformanceResult result, IReadOnlyList<PerformanceResult> history)
    {
        var earlier = history.Where(r => r.Id != result.Id && r.Time < result.Time && r.Version == result.Version && r.IsReliable).OrderBy(r => r.Time).ToList();
        return result.Measurements.Select(m =>
        {
            var values = earlier.Where(r => !IsDisk(m.Metric) || r.Drive.Equals(result.Drive, StringComparison.OrdinalIgnoreCase))
                .Select(r => r[m.Metric]).OfType<double>().Where(v => v > 0).Take(BaselineResults).Order().ToList();
            return values.Count == 0 || m.Value <= 0
                ? new MetricComparison(m.Metric, m.Value, null, null, PerformanceVerdict.NoBaseline)
                : Judge(m, values.Count % 2 == 1 ? values[values.Count / 2] : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2);
        }).ToList();
    }

    public static MetricComparison Judge(Measurement m, double baseline)
    {
        // Shorter waits are better, so for the latency the ratio is turned around.
        var change = 100 * ((m.Metric == PerformanceMetric.MemoryLatency ? baseline / m.Value : m.Value / baseline) - 1);
        // A result that already differs that much between its own rounds proves nothing smaller.
        var limit = Math.Max(Threshold(m.Metric), m.SpreadPercent);
        var verdict = change <= -limit ? PerformanceVerdict.Slower : change >= limit ? PerformanceVerdict.Faster : PerformanceVerdict.Same;
        return new MetricComparison(m.Metric, m.Value, baseline, change, verdict);
    }

    /// <summary>Metrics that were clearly slower in the last two reliable results. One slow result alone can be chance.</summary>
    public static IReadOnlyList<MetricComparison> Declined(IReadOnlyList<PerformanceResult> history)
    {
        if (history.Where(r => r.IsReliable).MaxBy(r => r.Time) is not { } last) return [];
        var recent = history.Where(r => r.IsReliable && r.Version == last.Version && r.Drive.Equals(last.Drive, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Time).Take(2).ToList();
        if (recent.Count < 2) return [];
        var before = Compare(recent[1], history).Where(c => c.Verdict == PerformanceVerdict.Slower).Select(c => c.Metric).ToHashSet();
        return Compare(recent[0], history).Where(c => c.Verdict == PerformanceVerdict.Slower && before.Contains(c.Metric)).ToList();
    }

    public static bool IsDisk(PerformanceMetric metric) => metric >= PerformanceMetric.DiskRead;

    /// <summary>Differences below this percentage are normal between two runs on the same PC.</summary>
    public static double Threshold(PerformanceMetric metric) => metric switch
    {
        PerformanceMetric.CpuSingle or PerformanceMetric.CpuMulti or PerformanceMetric.CpuSustained => 15,
        PerformanceMetric.MemoryCopy or PerformanceMetric.MemoryLatency => 20,
        _ => 30,
    };

    public static string Text(PerformanceMetric metric, double value) => metric switch
    {
        PerformanceMetric.CpuSingle or PerformanceMetric.CpuMulti => Loc.T("perf.unit.steps", value.ToString("N0", Loc.Culture)),
        PerformanceMetric.CpuSustained => Format.Percent(value),
        PerformanceMetric.MemoryLatency => Loc.T("perf.unit.ns", value.ToString("0", Loc.Culture)),
        PerformanceMetric.DiskRandomRead or PerformanceMetric.DiskRandomWrite => Loc.T("perf.unit.iops", value.ToString("N0", Loc.Culture)),
        _ => Format.Rate(value),
    };
}
