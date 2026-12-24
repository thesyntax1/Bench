using System.ComponentModel;
using System.Runtime.InteropServices;
using Bench.Core.Updates;

namespace Bench.Platform;

internal sealed record PackageVersion(string Provider, DriverVersion Version);

/// <summary>Asks Windows which of the drivers it keeps fit a device, and installs one of them.</summary>
internal static unsafe class DriverPackages
{
    private const nint Invalid = -1;
    private const uint Compatibles = 2, AllowExcluded = 0x800;

    /// <summary>Empty when the device is gone or Windows does not answer.</summary>
    public static IReadOnlyList<PackageVersion> Compatible(string deviceId)
    {
        var found = new List<PackageVersion>();
        Visit(deviceId, (_, ref _, ref driver, inf) =>
        {
            found.Add(new PackageVersion(Provider(ref driver), new DriverVersion(inf, VersionText(driver.Version), Date(driver.Date))));
            return false;
        });
        return found;
    }

    /// <summary>Only another version from the same publisher is accepted. Null when Windows does not have it.</summary>
    /// <returns>Whether a restart is needed.</returns>
    public static bool? Install(string deviceId, string inf, string provider)
    {
        bool? restart = null;
        Visit(deviceId, (set, ref device, ref driver, name) =>
        {
            if (!name.Equals(inf, StringComparison.OrdinalIgnoreCase) || !DriverStore.IsSame(Provider(ref driver), provider)) return false;
            if (!Native.DiInstallDevice(0, set, ref device, ref driver, 0, out var needed)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            restart = needed;
            return true;
        });
        return restart;
    }

    private delegate bool Visitor(nint set, ref Native.DeviceInfo device, ref Native.DriverInfo driver, string inf);

    /// <summary>Goes through the drivers until the visitor returns true.</summary>
    private static void Visit(string deviceId, Visitor visitor)
    {
        var set = Native.SetupDiCreateDeviceInfoList(0, 0);
        if (set == Invalid) return;
        const int detailSize = 32 << 10;
        var detail = (Native.DriverDetail*)NativeMemory.AllocZeroed(detailSize);
        try
        {
            var device = new Native.DeviceInfo { Size = sizeof(Native.DeviceInfo) };
            if (!Native.SetupDiOpenDeviceInfo(set, deviceId, 0, 0, ref device)) return;
            // Without this flag Windows hides drivers that ask not to be offered in its own list.
            var parameters = new Native.DeviceInstallParameters { Size = sizeof(Native.DeviceInstallParameters) };
            if (Native.SetupDiGetDeviceInstallParams(set, ref device, ref parameters))
            {
                parameters.FlagsEx |= AllowExcluded;
                Native.SetupDiSetDeviceInstallParams(set, ref device, ref parameters);
            }

            if (!Native.SetupDiBuildDriverInfoList(set, ref device, Compatibles)) return;
            var driver = new Native.DriverInfo { Size = sizeof(Native.DriverInfo) };
            for (uint i = 0; Native.SetupDiEnumDriverInfo(set, ref device, Compatibles, i, ref driver); i++)
            {
                detail->Size = sizeof(Native.DriverDetail);
                if (!Native.SetupDiGetDriverInfoDetail(set, ref device, ref driver, detail, detailSize, out _)) continue;
                if (visitor(set, ref device, ref driver, Path.GetFileName(new string(detail->Inf)))) return;
            }
        }
        finally
        {
            NativeMemory.Free(detail);
            Native.SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static string Provider(ref Native.DriverInfo driver)
    {
        fixed (char* text = driver.Provider) return new string(text).Trim();
    }

    private static string VersionText(ulong v) => $"{v >> 48}.{(v >> 32) & 0xFFFF}.{(v >> 16) & 0xFFFF}.{v & 0xFFFF}";

    private static DateOnly? Date(System.Runtime.InteropServices.ComTypes.FILETIME time)
    {
        var ticks = ((long)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime;
        return ticks > 0 ? DriverStore.Day(DateTimeOffset.FromFileTime(ticks)) : null;
    }
}
