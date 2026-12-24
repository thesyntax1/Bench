using Bench.Core.Data;
using Bench.Core.Events;

namespace Bench.Core.Stress;

public enum StressPart { Cpu, Memory, Disk, Graphics }

/// <summary>Why a part was not tested. Something that was not tested is never called healthy.</summary>
public enum StressSkip { None, NoSpace, NoMemory, NoDevice, Failed }

/// <summary><see cref="Running"/> in a stored record means that the test never came to its end.</summary>
public enum StressEnd { Running, Completed, Stopped, TooHot, PowerLost, PcStopped, BenchClosed }

public enum StressIssueKind { PcStopped, BlueScreen, Calculation, Memory, DiskData, DiskAccess, Graphics, GraphicsReset, HardwareEvent, DiskEvent, TooHot, Throttled }

/// <param name="Name">Device that was tested, where there can be several.</param>
/// <param name="Checks">Results that were compared with the expected ones.</param>
/// <param name="Bytes">Memory or file size covered by the test.</param>
/// <param name="Code">Windows error code of the access that failed, 0 without one.</param>
public sealed record StressPartResult(StressPart Part, string Name, long Checks, long Errors, long Bytes, StressSkip Skip = StressSkip.None, int Code = 0)
{
    public bool WasTested => Skip == StressSkip.None && (Checks > 0 || Errors > 0 || Code != 0);
}

/// <summary>Something Windows recorded during the test.</summary>
public sealed record StressEvent(DateTimeOffset Time, IncidentKind Kind, string Title);

/// <summary>One endurance test. It is stored while it runs, so that a PC that fails during the test leaves a trace.</summary>
public sealed record StressResult : IRecord
{
    public const string Kind = "stress";

    public required string Id { get; init; }

    /// <summary>Start of the test.</summary>
    public required DateTimeOffset Time { get; init; }

    /// <summary>Last moment at which the test is known to have run.</summary>
    public required DateTimeOffset LastAlive { get; init; }
    public required int PlannedMinutes { get; init; }
    public StressEnd End { get; init; } = StressEnd.Running;
    public IReadOnlyList<StressPartResult> Parts { get; init; } = [];

    /// <summary>Highest temperature that Windows showed. Null when this PC does not show any.</summary>
    public double? MaxTemperature { get; init; }

    /// <summary>Speed of the processor at the end, relative to the beginning. Null after a short test.</summary>
    public double? SustainedPercent { get; init; }
    public IReadOnlyList<StressEvent> Events { get; init; } = [];

    public TimeSpan Duration => LastAlive - Time;
}

/// <param name="Folder">Existing folder for the test file; it decides which drive is tested.</param>
public sealed record StressPlan(TimeSpan Duration, IReadOnlyList<StressPart> Parts, string Folder);

public sealed record StressProgress(IReadOnlyList<StressPartResult> Parts, double? SustainedPercent);

public interface IStressProbe
{
    /// <summary>Loads the chosen parts at the same time and returns when the time is over or the token is cancelled.</summary>
    /// <param name="report">Called about once a second.</param>
    StressProgress Run(StressPlan plan, Action<StressProgress> report, CancellationToken cancel);
}

public sealed record StressIssue(StressIssueKind Kind, string Title, string Why, string Suggestion);

public enum StressVerdict { Passed, Weak, Failed, Unfinished }
