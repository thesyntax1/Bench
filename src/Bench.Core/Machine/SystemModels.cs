namespace Bench.Core.Machine;

public sealed record SystemInfo(
    string MachineName,
    string OsName,
    string OsBuild,
    string CpuName,
    int LogicalCores,
    ulong MemoryTotal,
    DateTimeOffset BootTime,
    bool IsElevated)
{
    public TimeSpan Uptime => DateTimeOffset.Now - BootTime;
}

/// <summary>One reading of the machine. Rates are measured between two consecutive readings.</summary>
public sealed record SystemSample(
    DateTimeOffset Time,
    double CpuPercent,
    ulong MemoryTotal,
    ulong MemoryUsed,
    ulong CommitLimit,
    ulong CommitUsed)
{
    public double MemoryPercent => MemoryTotal == 0 ? 0 : 100.0 * MemoryUsed / MemoryTotal;
    public double CommitPercent => CommitLimit == 0 ? 0 : 100.0 * CommitUsed / CommitLimit;
}

public sealed record VolumeInfo(string Root, string Label, string FileSystem, long TotalBytes, long FreeBytes, bool IsSystem)
{
    public long UsedBytes => TotalBytes - FreeBytes;
    public double UsedPercent => TotalBytes == 0 ? 0 : 100.0 * UsedBytes / TotalBytes;
    public double FreePercent => TotalBytes == 0 ? 0 : 100.0 * FreeBytes / TotalBytes;
}

public enum DiskHealth { Unknown, Healthy, Warning, Unhealthy }

public enum DiskMedia { Unknown, Hdd, Ssd }

public sealed record PhysicalDisk(
    string Name,
    DiskMedia Media,
    long SizeBytes,
    DiskHealth Health,
    double? TemperatureCelsius,
    double? WearPercent);

public sealed record ThermalZone(string Name, double Celsius);

public sealed record BatteryStatus(double ChargePercent, bool OnAcPower, double? CapacityPercentOfDesign);

/// <summary>
/// Slow-changing hardware facts. Null lists mean "this PC did not let us read it",
/// which the UI must show differently from "read successfully, nothing there".
/// </summary>
public sealed record HardwareSnapshot(
    IReadOnlyList<PhysicalDisk>? Disks,
    IReadOnlyList<ThermalZone>? ThermalZones,
    BatteryStatus? Battery)
{
    public static readonly HardwareSnapshot Unavailable = new(null, null, null);
}

public interface ISystemProbe
{
    SystemInfo GetSystemInfo();
    SystemSample Sample();
    IReadOnlyList<VolumeInfo> GetVolumes();
    HardwareSnapshot GetHardware();
}
