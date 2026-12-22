using System.ComponentModel;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Bench.Core.Machine;
using Microsoft.Win32;

namespace Bench.Platform;

public sealed class SystemProbe : ISystemProbe
{
    private static readonly TimeSpan WmiTimeout = TimeSpan.FromSeconds(8);
    private (long Idle, long Total) _lastCpu;
    private readonly Lock _gate = new();

    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public SystemInfo GetSystemInfo()
    {
        using var version = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        var build = Environment.OSVersion.Version.Build;
        var product = version?.GetValue("ProductName") as string ?? "Windows";
        // Windows 11 still reports "Windows 10" in ProductName; the build number is authoritative.
        if (build >= 22000) product = product.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
        var release = version?.GetValue("DisplayVersion") as string;
        var revision = version?.GetValue("UBR") as int?;

        return new SystemInfo(
            Environment.MachineName,
            release is null ? product : $"{product} {release}",
            revision is null ? build.ToString(CultureInfo.InvariantCulture) : $"{build}.{revision}",
            (cpu?.GetValue("ProcessorNameString") as string)?.Trim() ?? RuntimeInformation.ProcessArchitecture.ToString(),
            Environment.ProcessorCount,
            ReadMemory().TotalPhys,
            DateTimeOffset.Now - TimeSpan.FromMilliseconds(Environment.TickCount64),
            IsElevated);
    }

    public SystemSample Sample()
    {
        lock (_gate)
        {
            if (!Native.GetSystemTimes(out var idle, out var kernel, out var user)) throw new Win32Exception();
            var total = kernel + user; // kernel time already includes idle time
            var (lastIdle, lastTotal) = _lastCpu;
            _lastCpu = (idle, total);
            var span = total - lastTotal;
            var cpu = lastTotal == 0 || span <= 0 ? 0 : Math.Clamp(100.0 * (span - (idle - lastIdle)) / span, 0, 100);

            var memory = ReadMemory();
            return new SystemSample(DateTimeOffset.Now, cpu, memory.TotalPhys, memory.TotalPhys - memory.AvailPhys,
                memory.TotalPageFile, memory.TotalPageFile - memory.AvailPageFile);
        }
    }

    public IReadOnlyList<VolumeInfo> GetVolumes()
    {
        var system = Path.GetPathRoot(Environment.SystemDirectory);
        var volumes = new List<VolumeInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
            try
            {
                if (!drive.IsReady) continue;
                volumes.Add(new VolumeInfo(drive.Name, drive.VolumeLabel, drive.DriveFormat, drive.TotalSize, drive.TotalFreeSpace,
                    string.Equals(drive.Name, system, StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ejected or locked (BitLocker) between the check and the read.
            }
        }

        return volumes;
    }

    public HardwareSnapshot GetHardware() => new(ReadDisks(), ReadThermalZones(), ReadBattery());

    private static List<PhysicalDisk>? ReadDisks()
    {
        var wear = new Dictionary<string, (double? Temperature, double? Wear)>(StringComparer.Ordinal);
        // The reliability counters need administrator rights; the disk list itself does not.
        foreach (var row in Query(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, Temperature, Wear FROM MSFT_StorageReliabilityCounter") ?? [])
        {
            // Drives that do not implement the counter report 0, which is not a real temperature.
            var temperature = Number(row, "Temperature");
            wear[Text(row, "DeviceId")] = (temperature > 0 ? temperature : null, Number(row, "Wear"));
        }

        var rows = Query(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, FriendlyName, MediaType, Size, HealthStatus FROM MSFT_PhysicalDisk");
        return rows?.Select(row =>
        {
            wear.TryGetValue(Text(row, "DeviceId"), out var counters);
            return new PhysicalDisk(
                Text(row, "FriendlyName"),
                Number(row, "MediaType") switch { 3 => DiskMedia.Hdd, 4 => DiskMedia.Ssd, _ => DiskMedia.Unknown },
                (long)(Number(row, "Size") ?? 0),
                Number(row, "HealthStatus") switch { 0 => DiskHealth.Healthy, 1 => DiskHealth.Warning, 2 => DiskHealth.Unhealthy, _ => DiskHealth.Unknown },
                counters.Temperature,
                counters.Wear);
        }).ToList();
    }

    private static List<ThermalZone>? ReadThermalZones()
    {
        // Performance counter version of the ACPI zones: unlike MSAcpi_ThermalZoneTemperature it needs no elevation.
        var rows = Query(@"root\cimv2", "SELECT Name, HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
        return rows?
            .Select(r => new ThermalZone(Text(r, "Name").Replace(@"\_TZ.", "", StringComparison.OrdinalIgnoreCase), (Number(r, "HighPrecisionTemperature") ?? 0) / 10 - 273.15))
            // Firmware without a real sensor returns absolute zero or a fixed value around 27 °C or below.
            .Where(z => z.Celsius is > 5 and < 130)
            .ToList();
    }

    private static BatteryStatus? ReadBattery()
    {
        const byte noBattery = 128, unknown = 255;
        if (!Native.GetSystemPowerStatus(out var power) || (power.BatteryFlag & noBattery) != 0 || power.BatteryPercent == unknown) return null;
        var designed = Query(@"root\wmi", "SELECT DesignedCapacity FROM BatteryStaticData")?.Sum(r => Number(r, "DesignedCapacity") ?? 0);
        var full = Query(@"root\wmi", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity")?.Sum(r => Number(r, "FullChargedCapacity") ?? 0);
        double? health = designed > 0 && full > 0 ? Math.Min(100, 100 * full.Value / designed.Value) : null;
        return new BatteryStatus(power.BatteryPercent, power.AcLine == 1, health);
    }

    /// <summary>Null when WMI is damaged, the class is missing or access is denied. All of these occur on healthy-looking machines.</summary>
    private static List<Dictionary<string, object?>>? Query(string scope, string query)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(query),
                new System.Management.EnumerationOptions { Timeout = WmiTimeout, ReturnImmediately = true, Rewindable = false });
            using var results = searcher.Get();
            var rows = new List<Dictionary<string, object?>>();
            foreach (var item in results)
            {
                using (item)
                    rows.Add(item.Properties.Cast<PropertyData>().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.OrdinalIgnoreCase));
            }

            return rows;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or PlatformNotSupportedException or TypeInitializationException)
        {
            return null;
        }
    }

    private static string Text(Dictionary<string, object?> row, string name) =>
        row.TryGetValue(name, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "" : "";

    private static double? Number(Dictionary<string, object?> row, string name) =>
        row.TryGetValue(name, out var value) && value is not null
            && double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number : null;

    private static Native.MemoryStatus ReadMemory()
    {
        var status = new Native.MemoryStatus { Length = (uint)Marshal.SizeOf<Native.MemoryStatus>() };
        return Native.GlobalMemoryStatusEx(ref status) ? status : throw new Win32Exception();
    }
}
