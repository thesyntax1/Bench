namespace Bench.Core.Processes;

/// <summary>
/// Turns raw cumulative counters into rates and keeps a short, bounded history per application,
/// so explanations can refer to what was actually observed instead of a single instant.
/// </summary>
public sealed class ProcessTracker(int logicalCores)
{
    private const int MaxPoints = 120;
    private static readonly TimeSpan PointInterval = TimeSpan.FromSeconds(10);

    private readonly int _cores = Math.Max(1, logicalCores);
    private readonly Dictionary<string, Series> _history = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<(int Pid, DateTimeOffset Start), ProcessSample> _previous = [];
    private DateTimeOffset _previousTime;

    public IReadOnlyList<ProcessGroup> Groups { get; private set; } = [];

    /// <param name="record">False while a speed test loads the PC on purpose, so that load is never explained as a problem.</param>
    public IReadOnlyList<ProcessGroup> Update(DateTimeOffset now, IReadOnlyList<ProcessSample> samples, bool record = true)
    {
        var elapsed = (now - _previousTime).TotalSeconds;
        var hasBaseline = _previous.Count > 0 && elapsed > 0.2;
        var current = new Dictionary<(int, DateTimeOffset), ProcessSample>(samples.Count);
        var builders = new Dictionary<string, Builder>(StringComparer.OrdinalIgnoreCase);

        foreach (var sample in samples)
        {
            current[(sample.Pid, sample.StartTime)] = sample;
            if (!builders.TryGetValue(sample.Name, out var builder)) builders[sample.Name] = builder = new Builder();
            builder.Add(sample);

            // PIDs are reused, so the start time is part of the identity.
            if (hasBaseline && _previous.TryGetValue((sample.Pid, sample.StartTime), out var before))
            {
                builder.CpuSeconds += Math.Max(0, (sample.CpuTime - before.CpuTime).TotalSeconds);
                // The kernel counter is 32 bits wide and starts again at zero.
                builder.HardFaults += Math.Max(0, sample.HardFaults - before.HardFaults);
                builder.IoBytes += Math.Max(0, sample.ReadBytes - before.ReadBytes) + Math.Max(0, sample.WriteBytes - before.WriteBytes);
            }
        }

        var groups = new List<ProcessGroup>(builders.Count);
        foreach (var (name, b) in builders)
        {
            b.Processes.Sort(static (x, y) => x.StartTime.CompareTo(y.StartTime));
            var cpu = hasBaseline ? Math.Min(100, 100.0 * b.CpuSeconds / (elapsed * _cores)) : 0;
            var io = hasBaseline ? b.IoBytes / elapsed : 0;
            groups.Add(new ProcessGroup(name, b.Processes, cpu, b.Memory, io, b.Handles, b.CpuTime) { HardFaultsPerSecond = hasBaseline ? b.HardFaults / elapsed : 0 });
        }

        if (hasBaseline && record) Record(now, groups);
        _previous = current;
        _previousTime = now;
        return Groups = groups;
    }

    public IReadOnlyList<GroupPoint> History(string name) =>
        _history.TryGetValue(name, out var series) ? series.Points.ToArray() : [];

    private void Record(DateTimeOffset now, List<ProcessGroup> groups)
    {
        foreach (var group in groups)
        {
            if (!_history.TryGetValue(group.Name, out var series)) _history[group.Name] = series = new Series();
            series.Accumulate(now, group);
        }

        foreach (var stale in _history.Where(p => now - p.Value.LastSeen > TimeSpan.FromMinutes(5)).Select(p => p.Key).ToList())
            _history.Remove(stale);
    }

    private sealed class Builder
    {
        public readonly List<ProcessSample> Processes = [];
        public double CpuSeconds;
        public double IoBytes;
        public double HardFaults;
        public long Memory;
        public int Handles;
        public TimeSpan CpuTime;

        public void Add(ProcessSample s)
        {
            Processes.Add(s);
            Memory += s.PrivateWorkingSet;
            Handles += s.HandleCount;
            CpuTime += s.CpuTime;
        }
    }

    private sealed class Series
    {
        public readonly Queue<GroupPoint> Points = new();
        private DateTimeOffset _bucketStart;
        private double _cpu, _io;
        private long _memory;
        private int _count;

        public DateTimeOffset LastSeen { get; private set; }

        public void Accumulate(DateTimeOffset now, ProcessGroup group)
        {
            LastSeen = now;
            if (_count == 0) _bucketStart = now;
            _cpu += group.CpuPercent;
            _io += group.IoBytesPerSecond;
            _memory = group.MemoryBytes;
            _count++;
            if (now - _bucketStart < PointInterval) return;

            Points.Enqueue(new GroupPoint(now, _cpu / _count, _memory, _io / _count));
            if (Points.Count > MaxPoints) Points.Dequeue();
            (_cpu, _io, _count) = (0, 0, 0);
        }
    }
}
