using Bench.Core.Freezes;

namespace Bench.Platform;

/// <summary>Disk, core and window state. Everything here works without administrator rights and changes nothing.</summary>
public sealed class ActivityProbe : IActivityProbe
{
    private const int MaxDisks = 32;
    private static readonly TimeSpan DiskSearch = TimeSpan.FromMinutes(1);
    private int[] _disks = [];
    private long _searched = long.MinValue;

    public ActivityReading Read()
    {
        if (!Native.QueryUnbiasedInterruptTime(out var awake)) awake = (ulong)Environment.TickCount64 * TimeSpan.TicksPerMillisecond;
        return new ActivityReading(TimeSpan.FromTicks((long)awake), ReadDisks(), ReadCores(), ReadHungWindows());
    }

    private List<DiskCounters>? ReadDisks()
    {
        // Disks come and go; looking for all possible numbers every time would be wasted work.
        if (_searched == long.MinValue || Environment.TickCount64 - _searched > DiskSearch.TotalMilliseconds)
        {
            _searched = Environment.TickCount64;
            _disks = Enumerable.Range(0, MaxDisks).Where(n => ReadDisk(n) is not null).ToArray();
        }

        var counters = _disks.Select(ReadDisk).OfType<DiskCounters>().ToList();
        return counters.Count > 0 ? counters : null;
    }

    private static unsafe DiskCounters? ReadDisk(int number)
    {
        const uint shareReadWrite = 3, openExisting = 3, diskPerformance = 0x70020;
        // Without any access right the handle can neither read nor write the disk, and needs no elevation.
        using var handle = Native.CreateFile($@"\\.\PhysicalDrive{number}", 0, shareReadWrite, 0, openExisting, 0, 0);
        if (handle.IsInvalid) return null;
        Native.DiskPerformance p;
        return Native.DeviceIoControl(handle, diskPerformance, null, 0, &p, (uint)sizeof(Native.DiskPerformance), out _, 0)
            ? new DiskCounters(number, p.ReadTime, p.WriteTime, p.IdleTime, p.QueryTime, p.BytesRead + p.BytesWritten, (long)p.ReadCount + p.WriteCount)
            : null;
    }

    private static unsafe CoreCounters[] ReadCores()
    {
        const int processorPerformance = 8;
        var cores = new Native.ProcessorPerformance[Environment.ProcessorCount];
        fixed (Native.ProcessorPerformance* buffer = cores)
        {
            if (Native.NtQuerySystemInformation(processorPerformance, buffer, (uint)(cores.Length * sizeof(Native.ProcessorPerformance)), out var size) != 0) return [];
            return cores.Take((int)size / sizeof(Native.ProcessorPerformance)).Select(c => new CoreCounters(c.KernelTime, c.UserTime, c.DpcTime + c.InterruptTime)).ToArray();
        }
    }

    private static List<int> ReadHungWindows()
    {
        const int cloaked = 14;
        var hung = new List<int>();
        Native.EnumWindows((window, _) =>
        {
            // Windows suspends store apps in the background and hides their windows. Those are no freezes.
            if (!Native.IsWindowVisible(window) || !Native.IsHungAppWindow(window)) return true;
            if (Native.DwmGetWindowAttribute(window, cloaked, out var hidden, sizeof(int)) == 0 && hidden != 0) return true;
            // Windows covers a frozen window with a copy of its own. Its owner, dwm.exe, has not frozen.
            if (IsGhost(window)) return true;
            if (Native.GetWindowThreadProcessId(window, out var process) != 0 && !hung.Contains((int)process)) hung.Add((int)process);
            return true;
        }, 0);
        return hung;
    }

    private static unsafe bool IsGhost(nint window)
    {
        const int size = 16;
        var name = stackalloc char[size];
        var length = Native.GetClassName(window, name, size);
        return new ReadOnlySpan<char>(name, Math.Max(0, length)).SequenceEqual("Ghost");
    }
}
