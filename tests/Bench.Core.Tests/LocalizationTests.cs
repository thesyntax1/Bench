using System.Globalization;
using System.Text.RegularExpressions;
using Bench.Core.Events;
using Bench.Core.Localization;
using Bench.Core.Machine;
using Bench.Core.Startup;

namespace Bench.Core.Tests;

public class LocalizationTests
{
    [Fact]
    public void Both_languages_define_the_same_texts_with_the_same_placeholders()
    {
        var turkish = Loc.Load("tr");
        var english = Loc.Load("en");
        Assert.Equal(english.Keys.Order(), turkish.Keys.Order());
        foreach (var (key, text) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(turkish[key]), key);
            Assert.True(Placeholders(text).SetEquals(Placeholders(turkish[key])), key);
        }
    }

    [Fact]
    public void Every_enum_value_shown_to_the_user_has_a_text()
    {
        Check<IncidentKind>("incident.kind.");
        Check<ImpactLevel>("impact.");
        Check<StartupSource>("startup.source.");
        Check<DiskHealth>("disk.health.");
        Check<DiskMedia>("disk.media.");
        Check<Diagnostics.FindingSeverity>("severity.");
        Check<Diagnostics.FindingTarget>("finding.goto.");
        Check<Bench.Core.Actions.ActionState>("action.state.");
        Check<Bench.Core.Actions.ActionKind>("action.kind.");
        Check<Storage.FileCategory>("storage.category.");
        Check<Bench.Core.Repair.RepairStage>("repair.stage.");
        Check<Bench.Core.Repair.RepairStage>("repair.checking.");
        Check<Bench.Core.Repair.StageOutcome>("repair.result.Image.");
        Check<Bench.Core.Repair.StageOutcome>("repair.result.Files.");
        Check<Bench.Core.Repair.StageOutcome>("repair.result.Updates.");
        Check<Updates.UpdateOutcome>("prog.outcome.");
        Check<Updates.UpdateIssueKind>("wu.title.");
        Assert.All(Enum.GetValues<Updates.UpdateIssueKind>().Where(k => k != Updates.UpdateIssueKind.Failing), k => Assert.True(Loc.Has("wu.why." + k) && Loc.Has("wu.do." + k), k.ToString()));
        Assert.All(Enum.GetValues<Updates.UpdateCause>().Where(c => c != Updates.UpdateCause.None), c => Assert.True(Loc.Has("wu.cause." + c) && Loc.Has("wu.do.cause." + c), c.ToString()));
        Assert.All(Enum.GetValues<Updates.UpdateRemedy>().Where(r => r != Updates.UpdateRemedy.None), r => Assert.True(Loc.Has("wu.remedy." + r), r.ToString()));

        Check<Freezes.FreezeCause>("freeze.cause.");
        Check<Freezes.FreezeCause>("freeze.why.");
        Check<Freezes.FreezeCause>("freeze.do.");
        Check<Freezes.FreezeTrigger>("freeze.trigger.");
        Check<Performance.PerformanceMetric>("perf.metric.");
        Check<Performance.PerformanceMetric>("perf.hint.");
        Check<Performance.PerformanceStage>("perf.stage.");
        Check<Stress.StressPart>("stress.part.");
        Check<Stress.StressPart>("stress.checked.");
        Check<Stress.StressVerdict>("stress.verdict.");
        Check<Stress.StressIssueKind>("stress.issue.");
        Check<Stress.StressIssueKind>("stress.why.");
        Check<Stress.StressIssueKind>("stress.do.");
        Assert.All(Enum.GetValues<Stress.StressSkip>().Where(s => s != Stress.StressSkip.None), s => Assert.True(Loc.Has("stress.skip." + s), s.ToString()));

        static void Check<T>(string prefix) where T : struct, Enum => Assert.All(Enum.GetNames<T>(), n => Assert.True(Loc.Has(prefix + n), prefix + n));
    }

    [Theory]
    [InlineData("tr", "en-US", "tr")]
    [InlineData("system", "tr-TR", "tr")]
    [InlineData(null, "de-DE", "en")]
    [InlineData("xx", "tr-TR", "tr")]
    public void Unknown_choices_fall_back_to_Windows_then_English(string? choice, string windows, string expected) =>
        Assert.Equal(expected, Loc.Resolve(choice, CultureInfo.GetCultureInfo(windows)));

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1536, "2 KB")]
    [InlineData(1048575, "1 MB")]
    [InlineData(1610612736, "1.5 GB")]
    [InlineData(-1, "–")]
    public void Bytes_are_readable(double value, string expected)
    {
        Loc.Use("en");
        Assert.Equal(expected, Format.Bytes(value));
    }

    [Fact]
    public void Percent_sign_follows_the_language()
    {
        Loc.Use("tr");
        Assert.Equal("%12,5", Format.Percent(12.5, 1));
        Loc.Use("en");
        Assert.Equal("12.5%", Format.Percent(12.5, 1));
    }

    private static HashSet<string> Placeholders(string text) => Regex.Matches(text, @"\{\d\}").Select(m => m.Value).ToHashSet();
}
