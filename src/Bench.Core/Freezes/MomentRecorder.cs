using Bench.Core.Machine;
using Bench.Core.Processes;

namespace Bench.Core.Freezes;

/// <summary>Keeps the last minutes in detail, so a freeze can be explained after it is over.</summary>
public sealed class MomentRecorder
{
    public static readonly TimeSpan Kept = TimeSpan.FromMinutes(10);
    private const int AppsPerFigure = 3;

    private readonly Queue<Moment> _moments = new();
    private ActivityReading? _previous;

    public IReadOnlyList<Moment> Since(DateTimeOffset time) => _moments.Where(m => m.Time >= time).ToList();

    /// <returns>Null for the first reading, which has nothing to be compared with.</returns>
    public Moment? Add(SystemSample sample, ActivityReading reading, IReadOnlyList<ProcessGroup> groups, TimeSpan expected)
    {
        var before = _previous;
        _previous = reading;
        var seconds = before is null ? 0 : (reading.Awake - before.Awake).TotalSeconds;
        if (seconds < 0.2) return null;

        var frozen = groups.Where(g => g.Processes.Any(p => reading.NotResponding.Contains(p.Pid))).ToList();
        var apps = Top(g => g.CpuPercent).Concat(Top(g => g.IoBytesPerSecond)).Concat(Top(g => g.MemoryBytes)).Concat(Top(g => g.HardFaultsPerSecond))
            .Concat(frozen).Distinct()
            .Select(g => new AppLoad(g.Name, g.CpuPercent, g.IoBytesPerSecond, g.MemoryBytes, g.HardFaultsPerSecond)).ToList();
        var moment = new Moment(sample.Time, seconds, expected.TotalSeconds, sample.CpuPercent, sample.MemoryPercent, sample.CommitPercent,
            Drivers(before!.Cores, reading.Cores), groups.Sum(g => g.HardFaultsPerSecond), Disks(before.Disks, reading.Disks), apps,
            frozen.Select(g => g.Name).ToList());

        _moments.Enqueue(moment);
        while (sample.Time - _moments.Peek().Time > Kept) _moments.Dequeue();
        return moment;

        IEnumerable<ProcessGroup> Top(Func<ProcessGroup, double> figure) => groups.Where(g => figure(g) > 0).OrderByDescending(figure).Take(AppsPerFigure);
    }

    private static double Drivers(IReadOnlyList<CoreCounters> before, IReadOnlyList<CoreCounters> now)
    {
        var busiest = 0.0;
        for (var i = 0; i < Math.Min(before.Count, now.Count); i++)
        {
            var total = now[i].Kernel + now[i].User - before[i].Kernel - before[i].User;
            if (total > 0) busiest = Math.Max(busiest, 100.0 * (now[i].Drivers - before[i].Drivers) / total);
        }

        return Math.Clamp(busiest, 0, 100);
    }

    private static List<DiskLoad>? Disks(IReadOnlyList<DiskCounters>? before, IReadOnlyList<DiskCounters>? now)
    {
        if (before is null || now is null) return null;
        var loads = new List<DiskLoad>();
        foreach (var disk in now)
        {
            if (before.FirstOrDefault(d => d.Number == disk.Number) is not { } old) continue;
            var span = disk.QueryTime - old.QueryTime;
            if (span <= 0) continue;
            var operations = disk.Operations - old.Operations;
            var waited = disk.ReadTime + disk.WriteTime - old.ReadTime - old.WriteTime;
            loads.Add(new DiskLoad(disk.Number,
                Math.Clamp(100.0 * (span - (disk.IdleTime - old.IdleTime)) / span, 0, 100),
                operations > 0 ? Math.Max(0, waited) / 10_000.0 / operations : 0,
                Math.Max(0, disk.Bytes - old.Bytes) / (span / 10_000_000.0)));
        }

        return loads;
    }
}
