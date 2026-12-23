using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Localization;
using Bench.Core.Repair;

namespace Bench.Core.Tests;

public sealed class RepairTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 12, 23, 14, 56, 0);
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);

    // Taken from CBS.log of a Windows Server 2025 whose files were damaged on purpose.
    private const string Fixable = @"2026-12-23 14:56:01, Info                  CSI    000003a1 [SR] Repairing file \??\C:\Windows\System32\\find.exe from store";
    private const string LostMember = @"2026-12-23 14:58:20, Info                  CSI    000008e8 [SR] Cannot repair member file [l:12]'msinfo32.exe' of Microsoft-Windows-MSInfo32-Exe-Srv, version 10.0.26100.33822, arch amd64, nonSxS, pkt {l:8 b:31bf3856ad364e35} in the store, hash mismatch";
    private const string Lost = @"2026-12-23 14:58:20, Info                  CSI    000008ee [SR] Could not reproject corrupted file \??\C:\Windows\System32\\msinfo32.exe; source file in store is also corrupted";
    private const string Complete = "2026-12-23 14:58:58, Info                  CSI    00000a7e [SR] Verify complete";
    private const string Misleading = "2026-12-23 14:58:58, Info                  CSI    00000a87 [SR] Verify and Repair Transaction completed. All files and registry keys listed in this transaction  have been successfully repaired";

    private readonly TempFolder _folder = new();
    private readonly SettingsStore _settings;

    public RepairTests()
    {
        Language.English();
        _settings = new SettingsStore(new BenchDatabase(Path.Combine(_folder.Path, "bench.db")));
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Damage_is_read_from_the_log_and_not_from_the_exit_code()
    {
        var check = ToolOutput.ReadFileCheck([Fixable, Fixable, Complete], Start, repaired: false);
        Assert.Equal(StageOutcome.Damaged, check.Outcome);
        Assert.Equal([@"C:\Windows\System32\find.exe"], check.Files);
        Assert.Equal(StageOutcome.Repaired, ToolOutput.ReadFileCheck([Fixable, Complete], Start, repaired: true).Outcome);
        Assert.Equal(StageOutcome.Healthy, ToolOutput.ReadFileCheck([Complete], Start, repaired: false).Outcome);
    }

    [Fact]
    public void Success_line_after_a_failed_repair_is_not_believed()
    {
        var result = ToolOutput.ReadFileCheck([LostMember, Lost, Complete, Misleading], Start, repaired: true);
        Assert.Equal(StageOutcome.Unrepairable, result.Outcome);
        Assert.Equal([@"C:\Windows\System32\msinfo32.exe"], result.Files);
        Assert.Equal(["msinfo32.exe"], ToolOutput.ReadFileCheck([LostMember, Complete], Start, repaired: true).Files);
    }

    [Fact]
    public void Earlier_runs_and_checks_that_never_finished_do_not_count()
    {
        Assert.Equal(StageOutcome.Healthy, ToolOutput.ReadFileCheck([Fixable, Complete], Start.AddMinutes(2), repaired: false).Outcome);
        Assert.Equal(StageOutcome.Failed, ToolOutput.ReadFileCheck([Fixable], Start, repaired: false).Outcome);
        Assert.Equal(StageOutcome.Failed, ToolOutput.ReadFileCheck([Complete], Start.AddHours(1), repaired: false).Outcome);
    }

    [Theory]
    [InlineData("Verification 23% complete.", 23)]
    [InlineData("Doğrulama %23 tamamlandı.", 23)]
    [InlineData("Progress: 18730 of 1410048 done; Stage:  1%; Total:  7%; ETA:   1:07:29 .", 7)]
    [InlineData("[=====   96.6%====  ]", 96)]
    [InlineData("nothing", null)]
    public void Progress_is_read_in_any_language(string text, int? expected) => Assert.Equal(expected, ToolOutput.LastPercent(text));

    [Theory]
    [InlineData(0, 0, true, StageOutcome.Healthy)]
    [InlineData(5, 0, true, StageOutcome.Repaired)]
    [InlineData(0, 2, true, StageOutcome.Damaged)]
    [InlineData(3, 0, true, StageOutcome.Damaged)]
    [InlineData(3, null, false, StageOutcome.Failed)]
    public void Disk_check_codes(int code, int? health, bool finished, StageOutcome expected) =>
        Assert.Equal(expected, ToolOutput.ReadDiskCheck(code, health, finished).Outcome);

    [Fact]
    public void Messages_survive_the_pipe()
    {
        var sent = new RepairMessage(RepairStage.Files, 100, new StageResult(RepairStage.Files, StageOutcome.Damaged, [@"C:\ü.dll"], 5));
        var line = sent.ToLine();
        Assert.DoesNotContain('\n', line);
        var received = RepairMessage.Parse(line)!;
        Assert.Equal((sent.Stage, sent.Percent, @"C:\ü.dll", 5), (received.Stage, received.Percent, received.Result!.Files[0], received.Result.Code));
        Assert.Null(RepairMessage.Parse("{ broken"));
    }

    [Fact]
    public void Damage_stays_a_finding_until_a_later_run_clears_it()
    {
        var history = new RepairHistory(_settings);
        history.Save("", new RepairRecord(Now, [new(RepairStage.Image, StageOutcome.Healthy), new(RepairStage.Files, StageOutcome.Damaged, [@"C:\Windows\System32\find.exe"])]));
        var finding = Assert.Single(Evaluate());
        Assert.Equal(FindingTarget.Repair, finding.Target);
        Assert.Contains(finding.Evidence, e => e.Value == "find.exe");

        history.Save("", new RepairRecord(Now, [new(RepairStage.Files, StageOutcome.Repaired)]));
        Assert.Empty(Evaluate());

        IReadOnlyList<Finding> Evaluate() => DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, Repairs = new Dictionary<string, RepairRecord> { [""] = history.Read("")! } });
    }

    [Fact]
    public void Each_problem_is_announced_once()
    {
        var alerts = new AlertPolicy(_settings);
        Assert.Equal(["a"], Announce(Now, ("a", FindingSeverity.Attention), ("hint", FindingSeverity.Info)));
        Assert.Empty(Announce(Now.AddHours(1), ("a", FindingSeverity.Attention)));
        Assert.Equal(["b"], Announce(Now.AddHours(2), ("a", FindingSeverity.Attention), ("b", FindingSeverity.Attention)));
        Assert.Equal(["a"], Announce(Now.AddHours(3), ("a", FindingSeverity.Critical)));
        Assert.Empty(Announce(Now.AddDays(6), ("b", FindingSeverity.Attention)));      // gone for a few days only
        Assert.Equal(["a"], Announce(Now.AddDays(11), ("a", FindingSeverity.Critical))); // back after a week

        // A lasting problem is seen every hour and therefore never announced again.
        for (var day = 11; day < 40; day += 3) Assert.Empty(Announce(Now.AddDays(day), ("a", FindingSeverity.Critical)));

        string[] Announce(DateTimeOffset now, params (string Id, FindingSeverity Severity)[] findings) =>
            alerts.Update(findings.Select(f => new Finding(f.Id, f.Severity, f.Id, "", "", [], FindingTarget.None)).ToList(), now).Select(f => f.Id).ToArray();
    }
}
