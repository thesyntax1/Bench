using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Bench.Platform;

internal enum ServiceStart : uint { Automatic = 2, Manual = 3 }

/// <summary>Stops, starts and enables services. Needs administrator rights.</summary>
internal static class WindowsServices
{
    private const uint Connect = 1, ChangeConfig = 2, QueryStatus = 4, StartAccess = 0x10, StopAccess = 0x20;
    private const uint NoChange = 0xFFFFFFFF, StopControl = 1, Stopped = 1;
    private const int NotActive = 1062, AlreadyRunning = 1056, Missing = 1060;

    /// <returns>False when the service did not stop in time or refuses to.</returns>
    public static bool Stop(string name, TimeSpan limit) => With(name, QueryStatus | StopAccess, service =>
    {
        if (!Native.ControlService(service, StopControl, out _) && Marshal.GetLastPInvokeError() is var error && error != NotActive && !IsStopping(service)) return false;
        var clock = Stopwatch.StartNew();
        while (Native.QueryServiceStatus(service, out var status) && status.State != Stopped)
        {
            if (clock.Elapsed > limit) return false;
            Thread.Sleep(200);
        }

        return true;
    });

    public static void Start(string name) => With(name, StartAccess, service =>
        Native.StartService(service, 0, 0) || Marshal.GetLastPInvokeError() == AlreadyRunning ? true : throw new Win32Exception(Marshal.GetLastPInvokeError()));

    public static void SetStart(string name, ServiceStart start) => With(name, ChangeConfig, service =>
        Native.ChangeServiceConfig(service, NoChange, (uint)start, NoChange, null, null, 0, null, null, null, null) ? true : throw new Win32Exception(Marshal.GetLastPInvokeError()));

    private static bool IsStopping(nint service) => Native.QueryServiceStatus(service, out var status) && status.State == 3;

    private static bool With(string name, uint access, Func<nint, bool> action)
    {
        var manager = Native.OpenSCManager(null, null, Connect);
        if (manager == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var service = Native.OpenService(manager, name, access);
            // Not every edition of Windows has every service; one that is missing is in nobody's way.
            if (service == 0) return Marshal.GetLastPInvokeError() is var error && error == Missing ? true : throw new Win32Exception(error);
            try
            {
                return action(service);
            }
            finally
            {
                Native.CloseServiceHandle(service);
            }
        }
        finally
        {
            Native.CloseServiceHandle(manager);
        }
    }
}
