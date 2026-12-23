using Bench.Core.Data;
using Bench.Core.Localization;

namespace Bench.Core.Performance;

public enum PerformanceMetric { CpuSingle, CpuMulti, CpuSustained, MemoryCopy, MemoryLatency, DiskRead, DiskWrite, DiskRandomRead, DiskRandomWrite }

public enum PerformanceStage { Preparing, Cpu, CpuAll, Memory, DiskWrite, DiskRead }

/// <param name="Value">Unit depends on the metric, see <see cref="PerformanceAnalyzer.Text"/>.</param>
/// <param name="SpreadPercent">Difference between the rounds of this measurement, relative to the value.</param>
public sealed record Measurement(PerformanceMetric Metric, double Value, double SpreadPercent);

/// <param name="Drive">Drive the disk figures belong to, such as "C:".</param>
/// <param name="Version">Results are only comparable when the test itself did not change.</param>
/// <param name="BusyPercent">Processor load just before the test, which takes part of the speed away.</param>
public sealed record PerformanceResult(
    string Id,
    DateTimeOffset Time,
    string Drive,
    int Version,
    bool OnBattery,
    double BusyPercent,
    IReadOnlyList<Measurement> Measurements) : IRecord
{
    public const string Kind = "performance";

    /// <summary>Raise whenever the work of a test changes.</summary>
    public const int CurrentVersion = 1;
    public const double QuietPercent = 20;

    /// <summary>False when circumstances slowed the PC down that say nothing about its hardware.</summary>
    public bool IsReliable => !OnBattery && BusyPercent < QuietPercent;

    public double? this[PerformanceMetric metric] => Measurements.FirstOrDefault(m => m.Metric == metric)?.Value;
}

public interface IPerformanceProbe
{
    /// <param name="folder">Existing folder for the temporary test file; it decides which drive is measured.</param>
    PerformanceResult Run(string folder, IProgress<PerformanceStage> progress, CancellationToken cancel);
}

public enum PerformanceVerdict { NoBaseline, Same, Slower, Faster }

/// <param name="ChangePercent">Positive means better than at the beginning, whatever the unit.</param>
public sealed record MetricComparison(PerformanceMetric Metric, double Value, double? Baseline, double? ChangePercent, PerformanceVerdict Verdict)
{
    public string Name => Loc.T("perf.metric." + Metric);
    public string Text => PerformanceAnalyzer.Text(Metric, Value);
    public string BaselineText => Baseline is { } b ? PerformanceAnalyzer.Text(Metric, b) : "";
}
