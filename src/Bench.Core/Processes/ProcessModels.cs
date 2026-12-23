namespace Bench.Core.Processes;

public sealed record ProcessSample(
    int Pid,
    int ParentPid,
    string Name,
    DateTimeOffset StartTime,
    TimeSpan CpuTime,
    long PrivateWorkingSet,
    long ReadBytes,
    long WriteBytes,
    int HandleCount,
    int ThreadCount)
{
    /// <summary>Times the program had to wait for the disk because its memory was not in RAM.</summary>
    public long HardFaults { get; init; }
}

public sealed record ProcessIdentity(string? Path, string? Description, string? Publisher);

public interface IProcessProbe
{
    IReadOnlyList<ProcessSample> Sample();
    ProcessIdentity Identify(int pid);

    /// <summary>Ends a process only if it is still the same instance that was sampled.</summary>
    void Terminate(int pid, DateTimeOffset expectedStart);
}

/// <summary>All processes that share an executable name, treated as one application.</summary>
public sealed record ProcessGroup(
    string Name,
    IReadOnlyList<ProcessSample> Processes,
    double CpuPercent,
    long MemoryBytes,
    double IoBytesPerSecond,
    int HandleCount,
    TimeSpan TotalCpuTime)
{
    public ProcessSample Main => Processes[0];
    public double HardFaultsPerSecond { get; init; }
}

/// <summary>A point in the retained history of a process group.</summary>
public readonly record struct GroupPoint(DateTimeOffset Time, double CpuPercent, long MemoryBytes, double IoBytesPerSecond);
