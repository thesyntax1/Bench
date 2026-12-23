using Bench.Core.Events;

namespace Bench.Core.Freezes;

/// <summary>Looks for what kept the PC from reacting. The rules are listed in docs/diagnostics.md.</summary>
public static class FreezeAnalyzer
{
    public const double MinSeconds = 4;
    public const double DiskBusyPercent = 90;
    public const double DiskSlowMs = 200;
    public const double DiskSlowBytesPerSecond = 20L << 20;
    public const double MemoryPercent = 90;
    public const double CommitPercent = 95;
    public const double HardFaultsPerSecond = 300;
    public const double DriverPercent = 40;
    public const double CpuPercent = 90;
    private const double AppBusyCores = 0.7;
    private const double AppMinBytesPerSecond = 1L << 20;
    private static readonly TimeSpan EventMargin = TimeSpan.FromSeconds(30);

    /// <summary>How far back a freeze is looked for when the user reports it.</summary>
    public static readonly TimeSpan UserWindow = TimeSpan.FromMinutes(2);

    /// <summary>What led to a freeze often starts shortly before it.</summary>
    public static readonly TimeSpan LeadIn = TimeSpan.FromSeconds(15);

    /// <param name="moments">The readings of the period, oldest first.</param>
    /// <param name="incidents">Entries of the Windows log; only those around the period are used.</param>
    /// <param name="cores">Logical cores, to translate CPU shares.</param>
    public static FreezeRecord Analyze(FreezeTrigger trigger, double seconds, DateTimeOffset now, IReadOnlyList<Moment> moments, IReadOnlyList<Incident> incidents, int cores)
    {
        var clues = new List<FreezeClue>();
        if (moments.Count > 0)
        {
            var from = moments[0].Time.AddSeconds(-moments[0].Seconds) - EventMargin;
            foreach (var group in incidents.Where(i => i.Time >= from && i.Time <= moments[^1].Time + EventMargin).GroupBy(i => i.Kind))
            {
                FreezeCause? cause = group.Key switch
                {
                    IncidentKind.DisplayReset => FreezeCause.DisplayReset,
                    IncidentKind.DiskError => FreezeCause.DiskError,
                    IncidentKind.HardwareError => FreezeCause.HardwareError,
                    _ => null,
                };
                if (cause is { } c) clues.Add(new FreezeClue(c, c == FreezeCause.HardwareError ? "" : group.First().Subject, group.Count(), 0));
            }

            Disk(moments, clues);
            Memory(moments, clues);
            Add(FreezeCause.Drivers, moments.Where(m => m.DriverPercent >= DriverPercent).ToList(), m => m.DriverPercent, null, clues);
            Add(FreezeCause.Cpu, moments.Where(m => m.CpuPercent >= CpuPercent).ToList(), m => m.CpuPercent, a => a.CpuPercent, clues);
            Apps(moments, cores, clues);
            if (moments.MaxBy(m => m.Late) is { Late: >= FreezeDetector.StallSeconds } stalled)
                clues.Add(new FreezeClue(FreezeCause.Stalled, "", 0, stalled.Seconds));
        }

        return new FreezeRecord(Guid.NewGuid().ToString("N"), now, trigger, seconds,
            clues.OrderBy(c => c.Cause).ToList(), Loads(moments).Take(6).ToList(),
            moments.Select(m => new FreezePoint(m.Time, Math.Round(m.CpuPercent, 1), Math.Round(m.DiskBusyPercent, 1), Math.Round(m.MemoryPercent, 1))).ToList(),
            moments.Any(m => m.Disks is not null));
    }

    private static void Disk(IReadOnlyList<Moment> moments, List<FreezeClue> clues)
    {
        foreach (var number in moments.SelectMany(m => m.Disks ?? []).Select(d => d.Number).Distinct())
        {
            var busy = moments.Select(m => (Moment: m, Disk: m.Disks?.FirstOrDefault(d => d.Number == number))).Where(p => p.Disk?.BusyPercent >= DiskBusyPercent).ToList();
            var seconds = busy.Sum(p => p.Moment.Seconds);
            if (seconds < MinSeconds) continue;
            var latency = busy.Sum(p => p.Disk!.LatencyMs * p.Moment.Seconds) / seconds;
            var speed = busy.Sum(p => p.Disk!.BytesPerSecond * p.Moment.Seconds) / seconds;
            var app = Busiest(busy.Select(p => p.Moment).ToList(), a => a.IoBytesPerSecond, AppMinBytesPerSecond);
            // Busy with little data and long waits: the disk itself is the bottleneck, not the amount of work.
            var slow = latency >= DiskSlowMs && speed < DiskSlowBytesPerSecond;
            clues.Add(slow
                ? new FreezeClue(FreezeCause.DiskSlow, app, latency, seconds)
                : new FreezeClue(FreezeCause.DiskBusy, app, busy.Sum(p => p.Disk!.BusyPercent * p.Moment.Seconds) / seconds, seconds));
        }
    }

    private static void Memory(IReadOnlyList<Moment> moments, List<FreezeClue> clues) =>
        // A full memory alone slows nothing down. It does once programs keep waiting for their data to come back from the disk.
        Add(FreezeCause.Memory, moments.Where(m => (m.MemoryPercent >= MemoryPercent || m.CommitPercent >= CommitPercent) && m.HardFaultsPerSecond >= HardFaultsPerSecond).ToList(),
            m => Math.Max(m.MemoryPercent, m.CommitPercent), a => a.MemoryBytes, clues);

    private static void Apps(IReadOnlyList<Moment> moments, int cores, List<FreezeClue> clues)
    {
        foreach (var app in moments.SelectMany(m => m.NotResponding).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var frozen = moments.Where(m => m.NotResponding.Contains(app, StringComparer.OrdinalIgnoreCase)).ToList();
            var seconds = frozen.Sum(m => m.Seconds);
            var used = frozen.Sum(m => (m.Apps.FirstOrDefault(a => a.Name.Equals(app, StringComparison.OrdinalIgnoreCase))?.CpuPercent ?? 0) * m.Seconds) / seconds / 100 * cores;
            clues.Add(new FreezeClue(used >= AppBusyCores ? FreezeCause.AppBusy : FreezeCause.AppWaiting, app, used, seconds + 5));
        }
    }

    private static void Add(FreezeCause cause, List<Moment> moments, Func<Moment, double> figure, Func<AppLoad, double>? app, List<FreezeClue> clues)
    {
        var seconds = moments.Sum(m => m.Seconds);
        if (seconds < MinSeconds) return;
        clues.Add(new FreezeClue(cause, app is null ? "" : Busiest(moments, app, 0), moments.Sum(m => figure(m) * m.Seconds) / seconds, seconds));
    }

    private static string Busiest(List<Moment> moments, Func<AppLoad, double> figure, double minimum)
    {
        var top = Loads(moments).MaxBy(figure);
        return top is not null && figure(top) > minimum ? top.Name : "";
    }

    /// <summary>Average load of every program over the period, the busiest first. Memory is its highest value.</summary>
    private static List<AppLoad> Loads(IReadOnlyList<Moment> moments)
    {
        var total = Math.Max(0.1, moments.Sum(m => m.Seconds));
        return moments.SelectMany(m => m.Apps.Select(a => (App: a, m.Seconds))).GroupBy(p => p.App.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AppLoad(g.Key, g.Sum(p => p.App.CpuPercent * p.Seconds) / total, g.Sum(p => p.App.IoBytesPerSecond * p.Seconds) / total,
                g.Max(p => p.App.MemoryBytes), g.Sum(p => p.App.HardFaultsPerSecond * p.Seconds) / total))
            .OrderByDescending(a => a.CpuPercent + a.IoBytesPerSecond / (1 << 20)).ToList();
    }
}
