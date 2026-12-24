using Bench.Core.Comparison;
using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Events;
using Bench.Core.Machine;
using Bench.Core.Stress;

namespace Bench.Core.Tests;

public class StressTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    public StressTests() => Language.English();

    [Fact]
    public void One_wrong_result_is_a_fault()
    {
        Assert.Equal(StressVerdict.Passed, StressAnalyzer.Judge(Test()));
        var bad = Test() with { Parts = [new(StressPart.Cpu, "", 5_000_000, 0, 0), new(StressPart.Memory, "", 4000, 1, 1L << 32)] };
        Assert.Equal(StressVerdict.Failed, StressAnalyzer.Judge(bad));
        Assert.Equal(StressIssueKind.Memory, Assert.Single(StressAnalyzer.Issues(bad)).Kind);
        Assert.Contains("Errors: 1", StressAnalyzer.Describe(bad.Parts[1]));
    }

    [Fact]
    public void Untested_part_is_never_called_sound()
    {
        var part = new StressPartResult(StressPart.Graphics, "", 0, 0, 0, StressSkip.NoDevice);
        Assert.False(part.WasTested);
        Assert.DoesNotContain("No errors", StressAnalyzer.Describe(part));
        Assert.DoesNotContain("No errors", StressAnalyzer.Describe(part with { Skip = StressSkip.None }));
    }

    [Fact]
    public void Heat_and_lost_speed_are_no_faults()
    {
        var slow = Test() with { SustainedPercent = 60 };
        Assert.Equal(StressVerdict.Weak, StressAnalyzer.Judge(slow));
        Assert.Equal(StressVerdict.Passed, StressAnalyzer.Judge(Test() with { SustainedPercent = 90 }));
        var hot = Test() with { End = StressEnd.TooHot, MaxTemperature = 97 };
        Assert.Equal(StressVerdict.Weak, StressAnalyzer.Judge(hot));
        Assert.Contains("97 °C", StressAnalyzer.Issues(hot)[0].Why);
        Assert.Equal(StressVerdict.Failed, StressAnalyzer.Judge(hot with { Parts = [new(StressPart.Cpu, "", 10, 1, 0)] }));
    }

    [Fact]
    public void Driver_restart_and_disk_access_are_told_from_wrong_data()
    {
        var kinds = StressAnalyzer.Issues(Test() with
        {
            Parts = [new(StressPart.Graphics, "GPU", 10, 0, 1, Code: unchecked((int)0x887A0005)), new(StressPart.Disk, "", 10, 0, 1, Code: 1117)],
            Events = [new(Start, IncidentKind.DisplayReset, ""), new(Start, IncidentKind.HardwareError, "")],
        }).Select(i => i.Kind);
        Assert.Equal([StressIssueKind.DiskAccess, StressIssueKind.GraphicsReset, StressIssueKind.HardwareEvent], kinds);
    }

    [Fact]
    public void Limits_depend_on_the_kind_of_sensor()
    {
        var disk = new PhysicalDisk("SSD", DiskMedia.Ssd, 1, DiskHealth.Healthy, 76, null);
        Assert.Equal((76.0, true), StressAnalyzer.Heat(new HardwareSnapshot([disk], [new("CPU", 60)], null)));
        Assert.Equal((90.0, false), StressAnalyzer.Heat(new HardwareSnapshot([], [new("CPU", 90)], null)));
        Assert.True(StressAnalyzer.Heat(new HardwareSnapshot(null, [new("CPU", 95)], null)).TooHot);
        Assert.Equal((null, false), StressAnalyzer.Heat(HardwareSnapshot.Unavailable));
    }

    [Fact]
    public void Crash_during_the_test_is_recognised_after_the_restart()
    {
        var open = Test() with { End = StressEnd.Running, LastAlive = Start.AddMinutes(4) };
        var boot = Start.AddMinutes(6);
        Assert.Null(StressAnalyzer.Settle(open, Start.AddDays(-1), [], Start.AddMinutes(5)));
        Assert.Null(StressAnalyzer.Settle(open, boot, [], boot.AddMinutes(1)));

        var off = StressAnalyzer.Settle(open, boot, [Stop(IncidentKind.UnexpectedShutdown, 4)], boot.AddMinutes(2))!;
        Assert.Equal(StressEnd.PcStopped, off.End);
        var issue = Assert.Single(StressAnalyzer.Issues(off));
        Assert.Equal(StressIssueKind.PcStopped, issue.Kind);
        Assert.StartsWith("4 min", issue.Why);

        var blue = StressAnalyzer.Settle(open, boot, [Stop(IncidentKind.UnexpectedShutdown, 4), Stop(IncidentKind.BlueScreen, 7)], boot.AddMinutes(2))!;
        Assert.Equal(StressIssueKind.BlueScreen, Assert.Single(StressAnalyzer.Issues(blue)).Kind);
    }

    [Fact]
    public void Restart_or_closed_program_is_no_crash()
    {
        var open = Test() with { End = StressEnd.Running, LastAlive = Start.AddMinutes(4) };
        Assert.Equal(StressEnd.BenchClosed, StressAnalyzer.Settle(open, Start.AddDays(-1), [], Start.AddHours(1))!.End);
        // A crash of the week before has nothing to do with it.
        var settled = StressAnalyzer.Settle(open, Start.AddMinutes(6), [Stop(IncidentKind.UnexpectedShutdown, -9000)], Start.AddHours(1))!;
        Assert.Equal(StressEnd.BenchClosed, settled.End);
        Assert.Equal(StressVerdict.Unfinished, StressAnalyzer.Judge(settled));
    }

    [Fact]
    public void Only_a_test_of_the_same_kind_clears_a_fault()
    {
        var bad = Test() with { Parts = [new(StressPart.Memory, "", 4000, 3, 1L << 32)] };
        Assert.Equal(bad, StressAnalyzer.Current([bad, Test(1) with { LastAlive = Start.AddDays(1).AddMinutes(5) }]));
        Assert.Equal(bad, StressAnalyzer.Current([bad, Test(1) with { Parts = [new(StressPart.Cpu, "", 10, 0, 0)] }]));
        Assert.Equal(bad, StressAnalyzer.Current([bad, Test(1) with { End = StressEnd.Stopped }]));
        Assert.Equal(StressVerdict.Passed, StressAnalyzer.Judge(StressAnalyzer.Current([Test(1), bad])!));
    }

    [Fact]
    public void Fault_becomes_a_finding_until_it_is_old()
    {
        var bad = Test() with { Parts = [new(StressPart.Memory, "", 4000, 3, 1L << 32)] };
        var finding = Assert.Single(Evaluate(bad, 1));
        Assert.Equal((FindingSeverity.Critical, FindingTarget.Stress), (finding.Severity, finding.Target));
        Assert.Equal(FindingSeverity.Attention, Assert.Single(Evaluate(Test() with { End = StressEnd.TooHot }, 1)).Severity);
        Assert.Empty(Evaluate(bad, 91));
        Assert.Empty(Evaluate(Test() with { SustainedPercent = 50 }, 1));
        Assert.Empty(Evaluate(Test(), 1));

        static IEnumerable<Finding> Evaluate(StressResult r, int days) => DiagnosticEngine.Evaluate(new DiagnosticInput
        {
            Now = Start.AddDays(days),
            System = new SystemInfo("PC", "Windows 11", "26100", "CPU", 8, 16UL << 30, Start, false),
            Stresses = [r],
        }).Where(f => f.Id == "stress");
    }

    [Fact]
    public void Stored_test_keeps_everything()
    {
        using var folder = new TempFolder();
        var store = new RecordStore<StressResult>(new BenchDatabase(Path.Combine(folder.Path, "b.db")), StressResult.Kind);
        var running = Test() with { End = StressEnd.Running };
        store.Save(running);
        store.Save(running with { End = StressEnd.Completed, SustainedPercent = 88.5, MaxTemperature = 71, Events = [new(Start, IncidentKind.DiskError, "Disk")] });
        var read = Assert.Single(store.Read());
        Assert.Equal((StressEnd.Completed, 88.5, 71.0), (read.End, read.SustainedPercent, read.MaxTemperature));
        Assert.Equal(running.Parts, read.Parts);
        Assert.Equal("Disk", Assert.Single(read.Events).Title);
    }

    [Fact]
    public void Service_report_shows_the_workshop_the_customer_and_the_test()
    {
        var state = new MachineSnapshot { Time = Start, Drives = [], Findings = [] };
        var item = new ComparisonCase("1", Start, "Fan", state, state with { Time = Start.AddHours(2) }, [], "", "Ayşe <Y>", "2026-17");
        // The name of the PC is also part of the encoded picture and must not be masked there.
        byte[] logo = [.. "PCPCPC"u8, 1, 2, 3];
        var system = new SystemInfo(Convert.ToBase64String(logo)[..4], "Windows 11", "26100", "CPU", 8, 16UL << 30, Start, false);
        var html = ComparisonReport.ToHtml(item, system, new ServiceProfile("Usta & Co", "Aksaray\n0382", "Ali", logo), Test(), "1.0", hideIdentity: true);
        Assert.Contains("Usta &amp; Co", html);
        Assert.Contains("Ayşe &lt;Y&gt;", html);
        Assert.Contains("2026-17", html);
        Assert.Contains("data:image/png;base64," + Convert.ToBase64String(logo), html);
        Assert.Contains("No problem found", html);
        Assert.Contains("Received by", html);
        Assert.DoesNotContain("<script", html);

        var own = ComparisonReport.ToHtml(item, system, ServiceProfile.Empty, null, "1.0", hideIdentity: true);
        Assert.DoesNotContain("Received by", own);
        Assert.DoesNotContain("<img", own);
        Assert.DoesNotContain("Endurance", own);
    }

    private static StressResult Test(int day = 0) => new()
    {
        Id = "s" + day,
        Time = Start.AddDays(day),
        LastAlive = Start.AddDays(day).AddMinutes(15),
        PlannedMinutes = 15,
        End = StressEnd.Completed,
        Parts = [new(StressPart.Cpu, "", 1_000_000, 0, 0), new(StressPart.Memory, "", 4000, 0, 1L << 32)],
    };

    private static Incident Stop(IncidentKind kind, int minute) => new(Start.AddMinutes(minute), kind, IncidentSeverity.Critical, "Windows", kind.ToString(), "", []);
}
