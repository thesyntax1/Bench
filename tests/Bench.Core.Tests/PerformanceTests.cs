using Bench.Core.Comparison;
using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Machine;
using Bench.Core.Performance;

namespace Bench.Core.Tests;

public class PerformanceTests
{
    private static readonly DateTimeOffset Start = new(2026, 5, 4, 12, 0, 0, TimeSpan.Zero);

    public PerformanceTests() => Language.English();

    [Fact]
    public void The_first_result_has_nothing_to_be_compared_with()
    {
        var first = Result(0, 1000, 500);
        Assert.All(PerformanceAnalyzer.Compare(first, [first, Result(1, 1, 1)]), c => Assert.Equal(PerformanceVerdict.NoBaseline, c.Verdict));
    }

    [Fact]
    public void A_slow_decline_is_measured_from_the_first_results()
    {
        // Every step is within the usual variation, the sum is not.
        var history = new[] { 1000, 990, 1010, 930, 860, 790, 720 }.Select((v, i) => Result(i, v, 500)).ToList();
        var cpu = PerformanceAnalyzer.Compare(history[^1], history).Single(c => c.Metric == PerformanceMetric.CpuSingle);
        Assert.Equal(1000, cpu.Baseline);
        Assert.Equal(-28, cpu.ChangePercent!.Value, 3);
        Assert.Equal(PerformanceVerdict.Slower, cpu.Verdict);
    }

    [Fact]
    public void Usual_variation_counts_as_unchanged()
    {
        var history = new[] { Result(0, 1000, 500), Result(1, 900, 380) };
        Assert.All(PerformanceAnalyzer.Compare(history[1], history), c => Assert.Equal(PerformanceVerdict.Same, c.Verdict));
    }

    [Fact]
    public void An_unsteady_measurement_needs_a_larger_difference()
    {
        var steady = PerformanceAnalyzer.Judge(new Measurement(PerformanceMetric.DiskRead, 60, 5), 100);
        var unsteady = PerformanceAnalyzer.Judge(new Measurement(PerformanceMetric.DiskRead, 60, 55), 100);
        Assert.Equal((PerformanceVerdict.Slower, PerformanceVerdict.Same), (steady.Verdict, unsteady.Verdict));
    }

    [Fact]
    public void A_longer_delay_is_worse()
    {
        var c = PerformanceAnalyzer.Judge(new Measurement(PerformanceMetric.MemoryLatency, 160, 0), 80);
        Assert.Equal((PerformanceVerdict.Slower, -50.0), (c.Verdict, c.ChangePercent));
    }

    [Fact]
    public void Results_on_battery_or_of_another_drive_are_no_starting_point()
    {
        var history = new[] { Result(0, 400, 100) with { OnBattery = true }, Result(1, 500, 100) with { BusyPercent = 60 }, Result(2, 1000, 100) with { Drive = "D:" }, Result(3, 1000, 500) };
        var compared = PerformanceAnalyzer.Compare(history[3], history);
        Assert.Equal(1000, compared.Single(c => c.Metric == PerformanceMetric.CpuSingle).Baseline);
        Assert.Null(compared.Single(c => c.Metric == PerformanceMetric.DiskRead).Baseline);
    }

    [Fact]
    public void Only_two_slow_results_in_a_row_become_a_finding()
    {
        var history = new List<PerformanceResult> { Result(0, 1000, 500), Result(1, 1000, 500), Result(2, 1000, 200) };
        Assert.Empty(Find());
        history.Add(Result(3, 1000, 210));
        var finding = Assert.Single(Find());
        Assert.Equal(FindingTarget.Performance, finding.Target);
        Assert.Contains("58%", Assert.Single(finding.Evidence).Value);
        history.Add(Result(4, 1000, 480));
        Assert.Empty(Find());

        IReadOnlyList<Finding> Find() => DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Start, Performances = history });
    }

    [Fact]
    public void Comparison_names_only_real_differences()
    {
        var before = State(0, free: 20L << 30, startup: 14, memory: 62, boot: (Start.AddDays(-1), 52000), "disk.space.C:", "uptime") with { Performance = Result(0, 1000, 100) };
        var after = State(2, free: 45L << 30, startup: 9, memory: 60, boot: (Start.AddHours(1), 31000), "uptime", "bsod") with { Performance = Result(1, 1040, 400) };
        var result = Comparer.Compare(before, after);

        Assert.Equal(("+25 GB", ComparisonVerdict.Better), Line("Free space on C:"));
        Assert.Equal(("−5", ComparisonVerdict.Better), Line("Programs starting with Windows"));
        Assert.Equal(("Unchanged", ComparisonVerdict.Same), Line("Memory in use"));
        Assert.Equal(("−40%", ComparisonVerdict.Better), Line("Windows start time"));
        Assert.Equal(("Unchanged", ComparisonVerdict.Same), Line("Processor, one core"));
        Assert.Equal(("300% faster", ComparisonVerdict.Better), Line("Disk, reading large files"));
        Assert.Equal(["disk.space.C:"], result.Gone.Select(f => f.Id));
        Assert.Equal(["uptime"], result.Remaining.Select(f => f.Id));
        Assert.Equal(["bsod"], result.New.Select(f => f.Id));

        (string, ComparisonVerdict) Line(string label) => result.Lines.Where(l => l.Label == label).Select(l => (l.Change, l.Verdict)).Single();
    }

    [Fact]
    public void The_start_time_is_left_out_until_Windows_was_restarted()
    {
        var boot = (Start.AddDays(-1), 52000.0);
        Assert.DoesNotContain(Comparer.Compare(State(0, 1, 1, 1, boot), State(2, 1, 1, 1, boot)).Lines, l => l.Label == "Windows start time");
    }

    [Fact]
    public void Comparison_report_is_complete_and_escapes_what_was_typed()
    {
        using var folder = new TempFolder();
        var store = new RecordStore<ComparisonCase>(new BenchDatabase(Path.Combine(folder.Path, "bench.db")), ComparisonCase.Kind);
        store.Save(new ComparisonCase("x", Start, "SSD <new>", State(0, 1L << 30, 5, 50, null, "disk"), State(2, 9L << 30, 5, 50, null), [new WorkItem(Start.AddHours(1), "File cleanup", true)], "Bring it back\nin <a> year"));
        var item = Assert.Single(store.Read());
        var system = new SystemInfo("WORKPC", "Windows 11", "26100", "CPU", 8, 16UL << 30, Start, false);

        var html = ComparisonReport.ToHtml(item, system, new ServiceProfile("Service & Co", "Main street 1\n+90 555", "Ali", null), null, "1.0", hideIdentity: true);
        Assert.Contains("SSD &lt;new&gt;", html);
        Assert.Contains("in &lt;a&gt; year", html);
        Assert.Contains("Service &amp; Co", html);
        Assert.Contains("+8 GB", html);
        Assert.Contains("Title of disk", html);
        Assert.Contains("File cleanup", html);
        // The customer first wants to know what was done.
        Assert.True(html.IndexOf("File cleanup", StringComparison.Ordinal) < html.IndexOf("Title of disk", StringComparison.Ordinal));
        Assert.DoesNotContain("WORKPC", html);
        Assert.Contains("WORKPC", ComparisonReport.ToHtml(item, system, ServiceProfile.Empty, null, "1.0", hideIdentity: false));
        Assert.Throws<ArgumentException>(() => ComparisonReport.ToHtml(item with { After = null }, system, ServiceProfile.Empty, null, "1.0", true));
    }

    [Theory]
    [InlineData(-50, ComparisonVerdict.Same)]
    [InlineData(-300, ComparisonVerdict.Neutral)]
    [InlineData(-2000, ComparisonVerdict.Worse)]
    [InlineData(300, ComparisonVerdict.Better)]
    public void A_small_loss_of_space_is_not_called_worse(int megabytes, ComparisonVerdict expected)
    {
        var before = State(0, 20L << 30, 5, 40, null);
        var after = State(1, (20L << 30) + ((long)megabytes << 20), 5, 40, null);
        Assert.Equal(expected, Comparer.Compare(before, after).Lines[0].Verdict);
    }

    private static PerformanceResult Result(int day, double cpu, double read) => new("r" + day, Start.AddDays(day), "C:", PerformanceResult.CurrentVersion, false, 3,
        [new Measurement(PerformanceMetric.CpuSingle, cpu, 2), new Measurement(PerformanceMetric.DiskRead, read, 2)]);

    private static MachineSnapshot State(int hour, long free, int startup, double memory, (DateTimeOffset, double)? boot, params string[] findings) => new()
    {
        Time = Start.AddHours(hour),
        Drives = [new DriveState("C:", free, 100L << 30)],
        StartupPrograms = startup,
        MemoryPercent = memory,
        BootTime = boot?.Item1,
        BootMs = boot?.Item2,
        Findings = findings.Select(f => new KnownFinding(f, FindingSeverity.Attention, "Title of " + f)).ToList(),
    };
}
