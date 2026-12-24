using System.Text.Json;
using Bench.Core.Actions;
using Bench.Core.Crashes;
using Bench.Core.Diagnostics;
using Bench.Core.Updates;

namespace Bench.Core.Tests;

public class UpdateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static readonly WindowsUpdateState Healthy = new() { LastSearch = Now.AddHours(-5), LastInstall = Now.AddDays(-9), History = [], FreeBytes = 80L << 30 };

    public UpdateTests() => Language.English();

    [Fact]
    public void Tables_of_winget_are_read_with_all_their_oddities()
    {
        // The spinner before the table, a version winget only guesses, both tables and the sentences around them.
        var output = "\r   - \r   \\ \r" + """
            Name                              Id                            Version   Available Source
            ------------------------------------------------------------------------------------------
            Signal 6.48.1                     OpenWhisperSystems.Signal     6.48.1    7.0.0     winget
            ONLYOFFICE Desktop Editors 8.0 …  ONLYOFFICE.DesktopEditors     < 8.0.1   8.0.1     winget
            2 upgrades available.

            The following packages have an upgrade available, but require explicit targeting for upgrade:
            Name    Id              Version  Available Source
            --------------------------------------------------
            Discord Discord.Discord 1.0.9017 1.0.9034  winget
            1 package(s) have version numbers that cannot be determined. Use --include-unknown to see all results.
            """.ReplaceLineEndings("\r\n");
        Assert.Equal(
        [
            new ProgramUpdate("OpenWhisperSystems.Signal", "Signal 6.48.1", "6.48.1", "7.0.0"),
            new ProgramUpdate("ONLYOFFICE.DesktopEditors", "ONLYOFFICE Desktop Editors 8.0 …", "< 8.0.1", "8.0.1"),
            new ProgramUpdate("Discord.Discord", "Discord", "1.0.9017", "1.0.9034"),
        ], WingetOutput.ReadUpdates(output));
    }

    [Theory]
    // Without --source there is one column more than with it.
    [InlineData("Ad     Id      Version Available\n---------------------------------\nGit    Git.Git 2.54.0  2.56.0", "Git.Git")]
    // Wide characters take two cells, in the header and in the rows.
    [InlineData("名前       ID      バージョン 利用可能\n--------------------------------------\n秀丸       Hide.Mr 9.10       9.35", "Hide.Mr")]
    [InlineData("이름   장치 ID 버전  사용 가능\n------------------------------\n한글   Han.Gul 1.0   1.1", "Han.Gul")]
    public void Table_is_read_in_other_languages(string output, string id) => Assert.Equal(id, Assert.Single(WingetOutput.ReadUpdates(output)).Id);

    [Fact]
    public void No_table_means_no_updates_but_an_unreadable_one_is_an_error()
    {
        Assert.Empty(WingetOutput.ReadUpdates("No installed package found matching input criteria.\r\n"));
        Assert.Throws<FormatException>(() => WingetOutput.ReadUpdates("Name  Id  Version  Available\n------------------------------\nsomething else"));
    }

    [Fact]
    public void Shortened_ids_are_completed_only_when_they_are_clear()
    {
        var installed = WingetOutput.ReadExport("""{"Sources":[{"Packages":[{"PackageIdentifier":"Microsoft.VCRedist.2015+.x64"},{"PackageIdentifier":"Contoso.Tool.One"},{"PackageIdentifier":"Contoso.Tool.Two"},{"PackageIdentifier":"Git.Git"}]}]}""");
        ProgramUpdate[] updates = [new("Microsoft.VCRedist.20…", "VC", "1", "2"), new("Contoso.Tool…", "Tool", "1", "2"), new("Fabrikam.App…", "App", "1", "2"), new("Git.Git", "Git", "1", "2")];
        Assert.Equal(["Microsoft.VCRedist.2015+.x64", "Git.Git"], WingetOutput.Complete(updates, installed).Select(u => u.Id));
    }

    [Theory]
    [InlineData("7.0.50", "9.0.9", true)]
    [InlineData("< 3.6.5", "4.1.1", true)]
    [InlineData("4.5.0", "4.6.0", false)]
    [InlineData("159.0.8154.59", "160.0.1", false)]
    [InlineData("Unknown", "2.0", false)]
    public void Big_version_steps_are_told_from_monthly_releases(string installed, string available, bool major) =>
        Assert.Equal(major, new ProgramUpdate("A.B", "A", installed, available).IsMajor);

    [Theory]
    [InlineData(0, UpdateOutcome.Done)]
    [InlineData(unchecked((int)0x8A150109), UpdateOutcome.Restart)]
    [InlineData(unchecked((int)0x8A150101), UpdateOutcome.InUse)]
    [InlineData(unchecked((int)0x8A150011), UpdateOutcome.Failed)]
    public void Exit_codes_are_explained(int code, UpdateOutcome outcome)
    {
        var result = WingetOutput.ReadResult(code);
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(outcome == UpdateOutcome.Failed, result.Text.Contains("0x8A150011"));
    }

    [Fact]
    public void PC_that_updates_has_no_issue_and_nothing_readable_is_no_issue_either()
    {
        Assert.Empty(WindowsUpdateAudit.Evaluate(Healthy, Now));
        Assert.Empty(WindowsUpdateAudit.Evaluate(new WindowsUpdateState(), Now));
    }

    public static TheoryData<string, UpdateIssueKind, bool> Issues => new()
    {
        { "service", UpdateIssueKind.Services, true }, { "policy", UpdateIssueKind.SwitchedOff, true }, { "failed", UpdateIssueKind.Failing, true }, { "stale", UpdateIssueKind.NoSearch, true },
        { "full", UpdateIssueKind.Space, true }, { "restart", UpdateIssueKind.Restart, false }, { "paused", UpdateIssueKind.Paused, false }, { "server", UpdateIssueKind.Managed, false },
    };

    [Theory]
    [MemberData(nameof(Issues))]
    public void Each_issue_is_found_alone_and_explained(string name, UpdateIssueKind kind, bool problem)
    {
        var issue = Assert.Single(WindowsUpdateAudit.Evaluate(name switch
        {
            // Without a service or permission there is no search; that is the same problem, not another one.
            "service" => Healthy with { DisabledServices = ["wuauserv"], LastSearch = Now.AddDays(-90) },
            "policy" => Healthy with { SwitchedOff = true, LastSearch = Now.AddDays(-90) },
            "failed" => Healthy with { History = [Attempt(1, UpdateAttempt.Failed, 0x800F0922)] },
            "stale" => Healthy with { LastSearch = Now.AddDays(-15) },
            "full" => Healthy with { FreeBytes = 9L << 30 },
            "restart" => Healthy with { RestartPending = true },
            "paused" => Healthy with { PausedUntil = Now.AddDays(3), LastSearch = Now.AddDays(-20) },
            _ => Healthy with { Server = "http://wsus" },
        }, Now));
        Assert.Equal(kind, issue.Kind);
        Assert.Equal(problem, issue.IsProblem);
        // A missing text would show as its key.
        Assert.DoesNotContain("[", issue.Title + issue.Why + issue.Suggestion);
    }

    [Fact]
    public void Update_that_worked_in_the_end_does_not_count_as_failing()
    {
        UpdateRecord[] history =
        [
            Attempt(3, UpdateAttempt.Failed, 0x80070643, "2026-11 Cumulative Update (KB5000001)"), Attempt(1, UpdateAttempt.Succeeded, 0, "2026-11 Cumulative Update for x64 (KB5000001)"),
            Attempt(2, UpdateAttempt.Failed, 0x80070643, "Driver X"), Attempt(4, UpdateAttempt.Succeeded, 0, "Driver X"),
            Attempt(40, UpdateAttempt.Failed, 0x80070643, "Old"), Attempt(1, UpdateAttempt.Failed, 0x8024000B, "Stopped by the user"),
        ];
        Assert.Equal("Driver X", Assert.Single(WindowsUpdateAudit.Failing(Healthy with { History = history }, Now)).Title);
    }

    [Theory]
    [InlineData(0x80070070, UpdateCause.Space)]
    [InlineData(0x80073712, UpdateCause.Damaged)]
    [InlineData(0x80248007, UpdateCause.Cache)]
    [InlineData(0x80072EE2, UpdateCause.Network)]
    [InlineData(0x80072F8F, UpdateCause.Clock)]
    [InlineData(0x80070643, UpdateCause.Installer)]
    [InlineData(0x81234567, UpdateCause.Unknown)]
    public void Error_code_names_the_likely_cause(uint code, UpdateCause cause) => Assert.Equal(cause, WindowsUpdateAudit.Cause(code));

    [Fact]
    public void Problem_becomes_one_finding_and_information_none()
    {
        var problems = WindowsUpdateAudit.Evaluate(Healthy with { DisabledServices = ["BITS"], History = [Attempt(1, UpdateAttempt.Failed, 0x80240034)], RestartPending = true }, Now);
        var finding = Assert.Single(Evaluate(problems), f => f.Id == "updates");
        Assert.Equal(FindingTarget.Updates, finding.Target);
        Assert.Contains(finding.Evidence, e => e.Value == "BITS");
        Assert.DoesNotContain(Evaluate(WindowsUpdateAudit.Evaluate(Healthy with { RestartPending = true, FreeBytes = 1 }, Now)), f => f.Id == "updates");
    }

    [Fact]
    public void Driver_knows_its_crashes_and_which_version_is_newer()
    {
        var driver = new InstalledDriver("Contoso Display", "Contoso", ["PCI\\1"], "contoso.sys", new("oem2.inf", "31.0.15.2", new(2026, 5, 1)), []);
        CrashDump[] dumps =
        [
            new("1", Now, 0x116, [new("CONTOSO.SYS", SuspectStrength.AtFault, "", "", "", false, false)]),
            new("2", Now, 0xD1, [new("other.sys", SuspectStrength.AtFault, "", "", "", false, false)]),
        ];
        Assert.Equal(1, driver.Crashes(dumps));
        Assert.Equal(0, (driver with { File = "" }).Crashes(dumps));
        // Compared as numbers, and by date when a maker keeps the number.
        Assert.False(driver.IsNewer(new("oem1.inf", "31.0.9.9", new(2026, 6, 1))));
        Assert.True(driver.IsNewer(new("oem3.inf", "31.0.101.1", null)));
        Assert.True(driver.IsNewer(new("oem3.inf", "31.0.15.2", new(2026, 6, 1))));
    }

    [Fact]
    public void Driver_change_can_be_taken_back_and_a_program_update_cannot()
    {
        var payload = JsonSerializer.Serialize(new DriverChange(["PCI\\1"], "oem2.inf", "oem1.inf"));
        var record = new ActionRecord("1", ActionKind.DriverChanged, Now, "Contoso Display 31.0.15.1", ActionState.Completed, payload, 0, null);
        Assert.True(record.CanUndo(Now));
        Assert.Contains("Contoso Display 31.0.15.1", record.Describe());
        Assert.Equal("oem2.inf", JsonSerializer.Deserialize<DriverChange>(record.Payload)!.From);
        Assert.False((record with { State = ActionState.Undone }).CanUndo(Now));
        Assert.False((record with { Kind = ActionKind.ProgramUpdated }).CanUndo(Now));
    }

    private static UpdateRecord Attempt(int daysAgo, UpdateAttempt result, uint code, string title = "Update") => new(Now.AddDays(-daysAgo), title, result, code);

    private static IReadOnlyList<Finding> Evaluate(IReadOnlyList<UpdateIssue> issues) => DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, UpdateIssues = issues });
}
