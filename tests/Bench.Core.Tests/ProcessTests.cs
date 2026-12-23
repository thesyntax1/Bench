using Bench.Core.Processes;

namespace Bench.Core.Tests;

public class ProcessTests
{
    private const long Mb = 1L << 20;
    private static readonly DateTimeOffset Start = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    public ProcessTests() => Language.English();

    private static ProcessSample Sample(int pid, string name, double cpuSeconds, long memory = Mb, long read = 0, DateTimeOffset? started = null) =>
        new(pid, 1, name, started ?? Start.AddHours(-1), TimeSpan.FromSeconds(cpuSeconds), memory, read, 0, 10, 1);

    [Fact]
    public void Cpu_is_a_share_of_all_cores_and_summed_per_app()
    {
        var tracker = new ProcessTracker(4);
        tracker.Update(Start, [Sample(1, "a.exe", 10), Sample(2, "A.exe", 5)]);
        var group = Assert.Single(tracker.Update(Start.AddSeconds(2), [Sample(1, "a.exe", 12, read: 4096), Sample(2, "A.exe", 7)]));
        Assert.Equal(50, group.CpuPercent, 3); // 4 CPU seconds in 2 s on 4 cores
        Assert.Equal(2048, group.IoBytesPerSecond, 3);
        Assert.Equal(2 * Mb, group.MemoryBytes);
    }

    [Fact]
    public void Reused_process_id_does_not_inherit_the_old_counters()
    {
        var tracker = new ProcessTracker(1);
        tracker.Update(Start, [Sample(1, "a.exe", 1)]);
        var group = Assert.Single(tracker.Update(Start.AddSeconds(2), [Sample(1, "a.exe", 500, started: Start.AddSeconds(1))]));
        Assert.Equal(0, group.CpuPercent);
    }

    [Fact]
    public void Steady_growth_is_reported_and_a_spike_is_not()
    {
        List<GroupPoint> Points(Func<int, long> memory) => Enumerable.Range(0, 60).Select(i => new GroupPoint(Start.AddSeconds(i * 10), 1, memory(i), 0)).ToList();
        Assert.NotNull(ProcessInsights.MemoryTrend(Points(i => (300 + i * 5) * Mb)));
        Assert.Null(ProcessInsights.MemoryTrend(Points(i => (i is > 20 and < 30 ? 900 : 300) * Mb)));
        Assert.Null(ProcessInsights.MemoryTrend(Points(_ => 300 * Mb)));
        Assert.Null(ProcessInsights.MemoryTrend(Points(i => (300 + i * 5) * Mb).Take(10).ToList()));
    }

    [Theory]
    [InlineData("csrss.exe", true)]
    [InlineData("LSASS.EXE", true)]
    [InlineData("svchost.exe", true)]
    [InlineData("notepad.exe", false)]
    public void Processes_Windows_depends_on_cannot_be_ended(string name, bool expected) => Assert.Equal(expected, ProcessInsights.IsProtected(name));

    [Fact]
    public void Too_little_history_is_said_openly()
    {
        var group = new ProcessGroup("a.exe", [Sample(1, "a.exe", 1)], 90, 10 * Mb, 0, 10, TimeSpan.Zero);
        Assert.Equal(InsightKind.Collecting, Assert.Single(ProcessInsights.Explain(group, [], 16UL << 30)).Kind);
    }

    [Fact]
    public void Load_of_a_speed_test_is_not_kept_as_history()
    {
        var tracker = new ProcessTracker(1);
        for (var i = 0; i <= 30; i++) tracker.Update(Start.AddSeconds(i * 2), [Sample(1, "bench.exe", i * 2)], record: false);
        Assert.Equal(100, Assert.Single(tracker.Groups).CpuPercent, 1);
        Assert.Empty(tracker.History("bench.exe"));
        for (var i = 31; i <= 40; i++) tracker.Update(Start.AddSeconds(i * 2), [Sample(1, "bench.exe", 60)]);
        Assert.All(tracker.History("bench.exe"), p => Assert.Equal(0, p.CpuPercent, 1));
        Assert.NotEmpty(tracker.History("bench.exe"));
    }
}
