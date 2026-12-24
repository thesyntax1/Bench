using Bench.Core.Crashes;

namespace Bench.Core.Updates;

/// <param name="Inf">Name under which Windows keeps this version, for example "oem12.inf".</param>
public sealed record DriverVersion(string Inf, string Version, DateOnly? Date);

/// <summary>A driver from outside Microsoft and every other version of it that Windows still keeps.</summary>
/// <param name="Devices">The devices that use it; they always change version together.</param>
/// <param name="File">Name of the program file, "nvlddmkm.sys"; empty when the device has none of its own.</param>
public sealed record InstalledDriver(string Name, string Provider, IReadOnlyList<string> Devices, string File, DriverVersion Current, IReadOnlyList<DriverVersion> Others)
{
    /// <summary>In how many of the dumps this driver is a suspect.</summary>
    public int Crashes(IReadOnlyList<CrashDump> dumps) =>
        File.Length == 0 ? 0 : dumps.Count(d => d.Suspects.Any(s => s.Driver.Equals(File, StringComparison.OrdinalIgnoreCase)));

    public bool IsNewer(DriverVersion other) => Compare(other.Version, Current.Version) is var order && (order != 0 ? order > 0 : other.Date > Current.Date);

    private static int Compare(string a, string b) =>
        Version.TryParse(a, out var x) && Version.TryParse(b, out var y) ? x.CompareTo(y) : 0;
}

/// <summary>Stored with a driver change, so that it can be taken back.</summary>
public sealed record DriverChange(IReadOnlyList<string> Devices, string From, string To);

public interface IDriverStore
{
    /// <summary>Reads only. Takes a few seconds, because Windows looks through all its drivers for every device.</summary>
    IReadOnlyList<InstalledDriver> Read();

    /// <summary>
    /// Switches the devices to another version that is already on this PC. Asks for administrator rights and throws
    /// <see cref="OperationCanceledException"/> when they are declined.
    /// </summary>
    /// <returns>True when Windows has to restart to finish.</returns>
    Task<bool> SwitchAsync(IReadOnlyList<string> devices, string inf);
}
