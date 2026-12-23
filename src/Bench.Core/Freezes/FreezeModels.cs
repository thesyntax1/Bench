using Bench.Core.Data;
using Bench.Core.Localization;

namespace Bench.Core.Freezes;

/// <summary>Counters of one physical disk since Windows started. Times are in units of 100 ns.</summary>
public sealed record DiskCounters(int Number, long ReadTime, long WriteTime, long IdleTime, long QueryTime, long Bytes, long Operations);

/// <summary>Counters of one logical core since Windows started, in units of 100 ns. Kernel time includes idle time.</summary>
public readonly record struct CoreCounters(long Kernel, long User, long Drivers);

/// <param name="Awake">Time since Windows started without the time the PC slept.</param>
/// <param name="Disks">Null when Windows did not let us read them.</param>
/// <param name="NotResponding">Processes with a window that has not reacted for at least 5 seconds.</param>
public sealed record ActivityReading(TimeSpan Awake, IReadOnlyList<DiskCounters>? Disks, IReadOnlyList<CoreCounters> Cores, IReadOnlyList<int> NotResponding);

/// <summary>What the usual sample does not cover, but a freeze can be explained with.</summary>
public interface IActivityProbe
{
    ActivityReading Read();
}

public sealed record DiskLoad(int Number, double BusyPercent, double LatencyMs, double BytesPerSecond);

public sealed record AppLoad(string Name, double CpuPercent, double IoBytesPerSecond, long MemoryBytes, double HardFaultsPerSecond);

/// <summary>What happened between two consecutive readings.</summary>
/// <param name="Seconds">Time between the readings while the PC was awake.</param>
/// <param name="Expected">Time that was planned between them.</param>
/// <param name="DriverPercent">Share of the busiest core that went into driver and interrupt work.</param>
public sealed record Moment(
    DateTimeOffset Time,
    double Seconds,
    double Expected,
    double CpuPercent,
    double MemoryPercent,
    double CommitPercent,
    double DriverPercent,
    double HardFaultsPerSecond,
    IReadOnlyList<DiskLoad>? Disks,
    IReadOnlyList<AppLoad> Apps,
    IReadOnlyList<string> NotResponding)
{
    /// <summary>How much later than planned the reading came. Then nothing on the PC got its turn.</summary>
    public double Late => Math.Max(0, Seconds - Expected);
    public double DiskBusyPercent => Disks is { Count: > 0 } ? Disks.Max(d => d.BusyPercent) : 0;
}

public enum FreezeTrigger { User, AppNotResponding, SystemStalled }

/// <summary>From root causes to mere symptoms; the first one found becomes the headline.</summary>
public enum FreezeCause { DisplayReset, DiskError, HardwareError, DiskSlow, DiskBusy, Memory, Drivers, Cpu, AppBusy, AppWaiting, Stalled }

/// <param name="App">The program concerned; empty when none stands out.</param>
/// <param name="Value">The measured figure; its unit depends on the cause.</param>
/// <param name="Seconds">How long the condition lasted.</param>
public sealed record FreezeClue(FreezeCause Cause, string App, double Value, double Seconds)
{
    public string Title => Loc.T("freeze.cause." + Cause, Name);
    public string Why => Loc.T("freeze.why." + Cause, Name, Measured, Format.Duration(TimeSpan.FromSeconds(Seconds)));
    public string Suggestion => Loc.T("freeze.do." + Cause, Name);

    private string Name => App.Length > 0 ? App : Loc.T("common.unknown");

    private string Measured => Cause switch
    {
        FreezeCause.DiskSlow => Loc.T("unit.milliseconds", Value.ToString("0", Loc.Culture)),
        FreezeCause.AppBusy or FreezeCause.AppWaiting => Value.ToString("0.0", Loc.Culture),
        _ => Format.Percent(Value),
    };
}

/// <summary>One second or more of the recorded timeline, reduced to what the chart shows.</summary>
public readonly record struct FreezePoint(DateTimeOffset Time, double Cpu, double Disk, double Memory);

public sealed record FreezeRecord(
    string Id,
    DateTimeOffset Time,
    FreezeTrigger Trigger,
    double Seconds,
    IReadOnlyList<FreezeClue> Clues,
    IReadOnlyList<AppLoad> Apps,
    IReadOnlyList<FreezePoint> Timeline,
    bool DisksMeasured) : IRecord
{
    public const string Kind = "freeze";
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    public string Title => Clues.Count > 0 ? Clues[0].Title : Loc.T("freeze.cause.none");

    /// <summary>Records with the same key have the same main cause.</summary>
    public string Key => Clues.Count > 0 ? $"{Clues[0].Cause}.{Clues[0].App}" : "";
}
