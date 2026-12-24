using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Performance;

namespace Bench.Core.Comparison;

public sealed record DriveState(string Drive, long FreeBytes, long TotalBytes);

public sealed record KnownFinding(string Id, FindingSeverity Severity, string Title);

/// <summary>State of the PC at one moment. Null means that Windows did not provide the figure.</summary>
public sealed record MachineSnapshot
{
    public required DateTimeOffset Time { get; init; }
    public IReadOnlyList<DriveState> Drives { get; init; } = [];
    public double CpuPercent { get; init; }
    public double MemoryPercent { get; init; }
    public int Programs { get; init; }
    public int? StartupPrograms { get; init; }

    /// <summary>Last recorded start of Windows. Only a start after the first snapshot shows an effect.</summary>
    public DateTimeOffset? BootTime { get; init; }
    public double? BootMs { get; init; }
    public IReadOnlyList<KnownFinding> Findings { get; init; } = [];
    public PerformanceResult? Performance { get; init; }
}

/// <param name="ByBench">False for changes Bench only noticed, such as a new driver.</param>
public sealed record WorkItem(DateTimeOffset Time, string Text, bool ByBench);

/// <summary>One piece of work on the PC with the state before and after it.</summary>
/// <param name="Customer">For whom the work was done.</param>
/// <param name="Reference">Job number of the workshop.</param>
public sealed record ComparisonCase(string Id, DateTimeOffset Time, string Title, MachineSnapshot Before, MachineSnapshot? After, IReadOnlyList<WorkItem> Work, string Note,
    string Customer = "", string Reference = "") : IRecord
{
    public const string Kind = "comparison";
}

/// <summary>Who hands over the report. Everything can be empty.</summary>
/// <param name="Contact">Address, phone and the like, one per line.</param>
/// <param name="Logo">PNG image.</param>
public sealed record ServiceProfile(string Business, string Contact, string PreparedBy, byte[]? Logo)
{
    public static readonly ServiceProfile Empty = new("", "", "", null);
}

public enum ComparisonVerdict { Same, Better, Worse, Neutral }

public sealed record ComparisonLine(string Label, string Before, string After, string Change, ComparisonVerdict Verdict);

public sealed record ComparisonResult(
    IReadOnlyList<ComparisonLine> Lines,
    IReadOnlyList<KnownFinding> Gone,
    IReadOnlyList<KnownFinding> Remaining,
    IReadOnlyList<KnownFinding> New)
{
    public int Better => Lines.Count(l => l.Verdict == ComparisonVerdict.Better);
    public int Worse => Lines.Count(l => l.Verdict == ComparisonVerdict.Worse);
}
