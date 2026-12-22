using Bench.Core.Diagnostics;
using Bench.Core.Events;
using Bench.Core.Machine;
using Bench.Core.Processes;
using Bench.Core.Startup;

namespace Bench.Core.Tests;

public class DiagnosticEngineTests
{
    private const long Gb = 1L << 30;
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    public DiagnosticEngineTests() => Language.English();

    [Fact]
    public void Nothing_measured_means_nothing_claimed() => Assert.Empty(DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now }));

    [Theory]
    [InlineData(128, 9, true)]    // 7% of a small system drive
    [InlineData(4000, 300, false)] // 7.5% of a large drive is still plenty
    [InlineData(128, 60, false)]
    public void Low_space_needs_both_a_small_share_and_a_small_amount(int total, int free, bool expected) => Assert.Equal(expected,
        DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, Volumes = [new(@"C:\", "", "NTFS", total * Gb, free * Gb, true)] }).Count == 1);

    [Fact]
    public void Full_recovery_partition_is_not_a_finding() => Assert.Empty(
        DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, Volumes = [new(@"E:\", "Recovery", "NTFS", 1 * Gb, Gb / 100, false)] }));

    [Fact]
    public void Memory_peak_is_not_reported_but_sustained_pressure_is()
    {
        SystemSample Sample(int second, double share) => new(Now.AddSeconds(second), 5, 16 * (ulong)Gb, (ulong)(16 * Gb * share), 24 * (ulong)Gb, 10 * (ulong)Gb);
        var peak = Enumerable.Range(0, 60).Select(i => Sample(i * 2, i == 59 ? 0.97 : 0.4)).ToList();
        var pressure = Enumerable.Range(0, 60).Select(i => Sample(i * 2, 0.95)).ToList();
        var tooShort = pressure.Take(10).ToList();
        Assert.Empty(DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, RecentSamples = peak }));
        Assert.Empty(DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, RecentSamples = tooShort }));
        Assert.Equal("memory.pressure", Assert.Single(DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, RecentSamples = pressure })).Id);
    }

    [Fact]
    public void Startup_finding_counts_only_working_enabled_entries_and_shows_the_measurements()
    {
        StartupItem Item(string name, bool enabled, bool exists, ImpactLevel level) =>
            new(new StartupEntry(StartupSource.UserRegistry, name, name, name, null, null, enabled, exists), new StartupImpact(level, "measured"));
        var finding = Assert.Single(DiagnosticEngine.Evaluate(new DiagnosticInput
        {
            Now = Now,
            Startup =
            [
                Item("a", true, true, ImpactLevel.High), Item("b", true, true, ImpactLevel.High), Item("c", true, true, ImpactLevel.Low),
                Item("d", true, true, ImpactLevel.Unknown), Item("off", false, true, ImpactLevel.High), Item("gone", true, false, ImpactLevel.Unknown),
            ],
        }));
        Assert.Contains("4, 2", finding.Title);
        Assert.Equal(["a", "b"], finding.Evidence.Select(e => e.Key));
        Assert.Equal(FindingTarget.Startup, finding.Target);
    }

    [Fact]
    public void One_slow_boot_is_not_a_trend()
    {
        BootRecord Boot(int daysAgo, double seconds) => new(Now.AddDays(-daysAgo), seconds * 1000, 0, 0);
        double[] single = [90, 25, 26, 25, 24, 26, 25], trend = [44, 41, 46, 25, 24, 26, 25];
        Assert.Empty(DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, Boots = single.Select((s, i) => Boot(i, s)).ToList() }));
        Assert.Equal("boot.trend", Assert.Single(DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, Boots = trend.Select((s, i) => Boot(i, s)).ToList() })).Id);
    }

    [Fact]
    public void Repeated_crashes_are_reported_once_per_app()
    {
        Incident Crash(string app, int daysAgo) => new(Now.AddDays(-daysAgo), IncidentKind.AppCrash, IncidentSeverity.Minor, app, "", "why", []);
        var findings = DiagnosticEngine.Evaluate(new DiagnosticInput
        {
            Now = Now,
            Incidents = [Crash("a.exe", 1), Crash("A.EXE", 2), Crash("a.exe", 3), Crash("b.exe", 1), Crash("c.exe", 1), Crash("c.exe", 9), Crash("c.exe", 10)],
        });
        Assert.Equal("crash.a.exe", Assert.Single(findings).Id);
    }

    [Fact]
    public void Most_serious_finding_comes_first_and_every_finding_has_a_reason_and_evidence()
    {
        var findings = DiagnosticEngine.Evaluate(new DiagnosticInput
        {
            Now = Now,
            System = new("PC", "Windows", "1", "CPU", 8, 1, Now.AddDays(-40), false),
            Volumes = [new(@"C:\", "", "NTFS", 128 * Gb, 10 * Gb, true)],
            Hardware = new([new("Disk", DiskMedia.Ssd, 1, DiskHealth.Unhealthy, null, null)], [new("TZ", 99)], new(50, false, 40)),
        });
        Assert.Equal(FindingSeverity.Critical, findings[0].Severity);
        Assert.Equal(5, findings.Count);
        Assert.All(findings, f =>
        {
            Assert.NotEmpty(f.Evidence);
            Assert.False(string.IsNullOrWhiteSpace(f.Why) || string.IsNullOrWhiteSpace(f.Suggestion));
            Assert.DoesNotContain("[", f.Title + f.Why + f.Suggestion); // "[key]" marks a missing text
        });
    }
}
