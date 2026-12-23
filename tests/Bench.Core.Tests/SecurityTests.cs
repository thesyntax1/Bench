using Bench.Core.Diagnostics;
using Bench.Core.Localization;
using Bench.Core.Machine;
using Bench.Core.Reports;
using Bench.Core.Security;

namespace Bench.Core.Tests;

public class SecurityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static readonly SecurityState Safe = new()
    {
        Build = 26200, Edition = "Professional", LastUpdate = Now.AddDays(-10), Antivirus = [new("Microsoft Defender", true, true)], FirewallProfiles = [true, true, true],
        Encryption = DriveEncryption.On, SecureBoot = true, RemoteDesktop = false, NetworkLogon = true, Accounts = [new("Ayşe", true, 1001, Now)], AsksBeforeChanges = true,
    };

    public SecurityTests() => Language.English();

    [Fact]
    public void Safe_PC_has_nothing_to_fix() => Assert.All(SecurityAudit.Evaluate(Safe, true, Now), c => Assert.Equal(SecurityLevel.Good, c.Level));

    [Fact]
    public void What_cannot_be_read_is_never_called_unsafe()
    {
        var checks = SecurityAudit.Evaluate(SecurityState.Unknown, true, Now);
        Assert.All(checks, c => Assert.True(c.Level is SecurityLevel.Unknown or SecurityLevel.Good, c.Topic.ToString()));
        Assert.Equal(Enum.GetValues<SecurityTopic>().Length, checks.Count);
    }

    public static TheoryData<string, SecurityTopic, SecurityLevel> Cases => new()
    {
        { "none", SecurityTopic.Antivirus, SecurityLevel.Critical }, { "old", SecurityTopic.Antivirus, SecurityLevel.Attention },
        { "partly", SecurityTopic.Firewall, SecurityLevel.Attention }, { "off", SecurityTopic.Firewall, SecurityLevel.Critical }, { "other", SecurityTopic.Firewall, SecurityLevel.Good },
        { "stale", SecurityTopic.Updates, SecurityLevel.Attention }, { "guest", SecurityTopic.Accounts, SecurityLevel.Attention }, { "builtin", SecurityTopic.Accounts, SecurityLevel.Attention },
        { "two", SecurityTopic.Accounts, SecurityLevel.Info }, { "silent", SecurityTopic.Consent, SecurityLevel.Attention }, { "auto", SecurityTopic.SignIn, SecurityLevel.Info },
        { "stored", SecurityTopic.SignIn, SecurityLevel.Attention }, { "rdp", SecurityTopic.RemoteDesktop, SecurityLevel.Info }, { "rdpopen", SecurityTopic.RemoteDesktop, SecurityLevel.Attention },
        { "smb1", SecurityTopic.FileSharing, SecurityLevel.Attention }, { "plain", SecurityTopic.Encryption, SecurityLevel.Attention }, { "suspended", SecurityTopic.Encryption, SecurityLevel.Attention },
        { "changing", SecurityTopic.Encryption, SecurityLevel.Info }, { "noboot", SecurityTopic.SecureBoot, SecurityLevel.Info }, { "ended", SecurityTopic.Support, SecurityLevel.Critical },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_gap_is_found(string name, SecurityTopic topic, SecurityLevel level)
    {
        var state = name switch
        {
            "none" => Safe with { Antivirus = [new("Avast", false, true)] },
            "old" => Safe with { Antivirus = [new("Avast", true, false)] },
            "partly" => Safe with { FirewallProfiles = [true, true, false] },
            "off" => Safe with { FirewallProfiles = [false, false, false] },
            "other" => Safe with { FirewallProfiles = [false, false, false], Firewalls = [new("ESET", true, true)] },
            "stale" => Safe with { LastUpdate = Now.AddDays(-61) },
            "guest" => Safe with { Accounts = [.. Safe.Accounts!, new("Guest", false, 501, null)] },
            "builtin" => Safe with { Accounts = [.. Safe.Accounts!, new("Administrator", true, 500, null)] },
            "two" => Safe with { Accounts = [.. Safe.Accounts!, new("Ali", true, 1002, null)] },
            "silent" => Safe with { AsksBeforeChanges = false },
            "auto" => Safe with { AutomaticLogon = true },
            "stored" => Safe with { AutomaticLogon = true, PasswordInRegistry = true },
            "rdp" => Safe with { RemoteDesktop = true },
            "rdpopen" => Safe with { RemoteDesktop = true, NetworkLogon = false },
            "smb1" => Safe with { OldFileSharing = true },
            "plain" => Safe with { Encryption = DriveEncryption.Off },
            "suspended" => Safe with { Encryption = DriveEncryption.Suspended },
            "changing" => Safe with { Encryption = DriveEncryption.Changing },
            "noboot" => Safe with { SecureBoot = false },
            _ => Safe with { Build = 26100 },
        };
        var checks = SecurityAudit.Evaluate(state, true, Now);
        var check = checks.Single(c => c.Topic == topic);
        Assert.Equal(level, check.Level);
        Assert.All(checks.Where(c => c.Topic != topic), c => Assert.Equal(SecurityLevel.Good, c.Level));
        // A missing text would show as its key.
        Assert.DoesNotContain("[", check.Status + check.Why + check.Suggestion);
        var findings = DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, Security = checks });
        Assert.Equal(level is SecurityLevel.Attention or SecurityLevel.Critical ? 1 : 0, findings.Count);
    }

    [Fact]
    public void Desktop_without_encryption_is_only_information() =>
        Assert.Equal(SecurityLevel.Info, SecurityAudit.Evaluate(Safe with { Encryption = DriveEncryption.Off }, false, Now).Single(c => c.Topic == SecurityTopic.Encryption).Level);

    [Theory]
    [InlineData(26100, "Core", "ended")]
    [InlineData(26100, "Enterprise", "on")]
    [InlineData(26100, "EnterpriseS", "unknown")]
    [InlineData(26300, "ProfessionalN", "on")]
    [InlineData(19045, "Core", "ended")]
    [InlineData(99999, "Core", "unknown")]
    [InlineData(26100, "", "unknown")]
    public void Support_follows_version_and_edition(int build, string edition, string expected) =>
        Assert.Equal(expected, SecurityAudit.Evaluate(Safe with { Build = build, Edition = edition, LastUpdate = null }, true, Now).Single(c => c.Topic == SecurityTopic.Support).State);

    [Fact]
    public void Windows_10_that_still_gets_updates_is_in_the_extended_programme()
    {
        SecurityCheck Support(DateTimeOffset now, DateTimeOffset last) =>
            SecurityAudit.Evaluate(Safe with { Build = 19045, LastUpdate = last }, true, now).Single(c => c.Topic == SecurityTopic.Support);
        Assert.Equal("extended", Support(Now, Now.AddDays(-12)).State);
        Assert.Equal("ended", Support(Now, Now.AddDays(-200)).State);
        Assert.Equal("ended", Support(Now.AddYears(1), Now.AddYears(1).AddDays(-3)).State);
        Assert.Equal("ending", SecurityAudit.Evaluate(Safe, true, new(2027, 9, 1, 0, 0, 0, TimeSpan.Zero)).Single(c => c.Topic == SecurityTopic.Support).State);
    }

    [Fact]
    public void Shared_report_leaves_out_account_names()
    {
        var checks = SecurityAudit.Evaluate(Safe with { Accounts = [.. Safe.Accounts!, new("Mehmet", true, 1002, null)] }, true, Now);
        var data = new ReportData { Created = Now, AppVersion = "1", System = new SystemInfo("DESK", "Windows 11", "1", "CPU", 4, 1, Now, false), Security = checks };
        Assert.DoesNotContain("Mehmet", ReportBuilder.ToHtml(data, true));
        Assert.DoesNotContain("Mehmet", ReportBuilder.ToJson(data, true));
        Assert.Contains("Mehmet", ReportBuilder.ToHtml(data, false));
        Assert.Contains("Mehmet", ReportBuilder.ToJson(data, false));
    }

    [Fact]
    public void Every_topic_has_its_texts() => Assert.All(Enum.GetNames<SecurityTopic>(), t =>
        Assert.True(Loc.Has("security.topic." + t) && Loc.Has("security.why." + t) && Loc.Has("security.do." + t), t));
}
