using Bench.Core.Changes;
using Bench.Core.Comparison;
using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Events;
using Bench.Core.Machine;
using Bench.Core.Reviews;

namespace Bench.Core.Tests;

public class ReviewTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    public ReviewTests() => Language.English();

    [Fact]
    public void Review_is_due_once_a_week()
    {
        Assert.True(ReviewBuilder.IsDue(null, Start));
        var last = Review(0, 0);
        Assert.False(ReviewBuilder.IsDue(last, Start.AddDays(6)));
        Assert.True(ReviewBuilder.IsDue(last, Start.AddDays(7).AddMinutes(-30)));
        // A clock that ran years ahead must not switch the reviews off for as long.
        Assert.True(ReviewBuilder.IsDue(last, Start.AddYears(-1)));
    }

    [Fact]
    public void First_review_only_announces_the_next()
    {
        var first = ReviewBuilder.Build(null, [Finding("disk")], [Drive(50)], [Crash(-1)], Start.AddDays(-30), [], [], Start);
        Assert.True(first.IsFirst);
        Assert.Equal(0, first.AppFailures);
        var summary = ReviewBuilder.Describe(first, null);
        Assert.Contains("8 Dec 2026", summary.Headline);
        Assert.Empty(summary.Lines);
    }

    [Fact]
    public void Week_is_counted_from_the_last_review()
    {
        var first = ReviewBuilder.Build(null, [Finding("disk"), Finding("memory")], [Drive(50)], [], null, [], [], Start);
        var change = new SystemChange(InventoryKind.Driver, ChangeType.Updated, "GPU", "1", "2", new TimeWindow(Start.AddDays(1), Start.AddDays(2)));
        var second = ReviewBuilder.Build(first, [Finding("disk"), Finding("startup"), Finding("note", FindingSeverity.Info)], [Drive(40)],
            [Crash(-2), Crash(3), Crash(4)], Start.AddDays(-23), [], [change, change with { When = new(Start.AddDays(-3), Start.AddDays(-2)) }], Start.AddDays(7));
        Assert.Equal((2, 0, 1), (second.AppFailures, second.BlueScreens, second.Changes));

        var summary = ReviewBuilder.Describe(second, first);
        Assert.True(summary.HasNews);
        Assert.Equal("New problems: 1", summary.Headline);
        Assert.Equal(["New: Title of startup", "Gone: Title of memory", "Topics still open: 1", "App crashes and hangs: 2"], summary.Lines.Take(4).Select(l => l.Text));
        Assert.Contains("in about this many weeks: 4", Assert.Single(summary.Lines, l => l.Text.Contains("drive C:")).Text);
    }

    [Fact]
    public void Quiet_week_says_so()
    {
        var summary = ReviewBuilder.Describe(Review(7, 7), Review(0, 7));
        Assert.Equal("No new problem", summary.Headline);
        Assert.Empty(summary.Lines);
        Assert.False(summary.HasNews);
    }

    [Fact]
    public void Numbers_are_compared_with_a_period_of_the_same_length_only()
    {
        var week = Review(14, 7) with { AppFailures = 5 };
        Assert.EndsWith("(2 the week before)", Assert.Single(ReviewBuilder.Describe(week, Review(7, 7) with { AppFailures = 2 }).Lines).Text);
        Assert.Equal(ReviewLevel.Bad, ReviewBuilder.Describe(week, Review(7, 7) with { AppFailures = 2 }).Lines[0].Level);
        Assert.Equal(ReviewLevel.Neutral, ReviewBuilder.Describe(week, Review(7, 7) with { AppFailures = 9 }).Lines[0].Level);
        Assert.DoesNotContain("before", ReviewBuilder.Describe(week, Review(7, 30) with { AppFailures = 2 }).Lines[0].Text);
        Assert.DoesNotContain("before", ReviewBuilder.Describe(week, Review(7, 0) with { AppFailures = 2 }).Lines[0].Text);
    }

    [Fact]
    public void Unreadable_log_and_long_break_claim_nothing()
    {
        var last = Review(0, 7);
        var blind = ReviewBuilder.Build(last, [], [], null, null, [], [], Start.AddDays(7));
        Assert.Null(blind.AppFailures);
        Assert.Empty(ReviewBuilder.Describe(blind, last).Lines);
        Assert.Equal(Start.AddDays(70), ReviewBuilder.Build(last, [], [], [], Start.AddDays(70), [], [], Start.AddDays(100)).From);
    }

    [Fact]
    public void Small_differences_and_growing_space_raise_no_alarm()
    {
        var last = Review(0, 7) with { Drives = [new DriveState("C:", 50L << 30, 100L << 30)] };
        Assert.Empty(ReviewBuilder.Describe(Review(7, 7) with { Drives = [new DriveState("C:", (50L << 30) - 1000, 100L << 30)] }, last).Lines);
        var more = Assert.Single(ReviewBuilder.Describe(Review(7, 7) with { Drives = [new DriveState("C:", 60L << 30, 100L << 30)] }, last).Lines);
        Assert.Equal(ReviewLevel.Neutral, more.Level);
        Assert.Contains("grew by 10 GB", more.Text);
        // At this pace it takes a year.
        Assert.Equal(ReviewLevel.Neutral, Assert.Single(ReviewBuilder.Describe(Review(7, 7) with { Drives = [new DriveState("C:", 49L << 30, 100L << 30)] }, last).Lines).Level);
    }

    [Fact]
    public void Stored_review_keeps_everything()
    {
        using var folder = new TempFolder();
        var store = new RecordStore<WeeklyReview>(new BenchDatabase(Path.Combine(folder.Path, "b.db")), WeeklyReview.Kind);
        var review = ReviewBuilder.Build(null, [Finding("disk")], [Drive(50)], null, null, [], [], Start);
        store.Save(review);
        var read = Assert.Single(store.Read());
        Assert.Equal((review.Time, review.From, (int?)null), (read.Time, read.From, read.AppFailures));
        Assert.Equal(review.Findings, read.Findings);
        Assert.Equal(review.Drives, read.Drives);
    }

    private static WeeklyReview Review(int day, int length) => new("r" + day, Start.AddDays(day), Start.AddDays(day - length), [], [], 0, 0, 0, 0);

    private static Finding Finding(string id, FindingSeverity severity = FindingSeverity.Attention) => new(id, severity, "Title of " + id, "", "", [], FindingTarget.None);

    private static VolumeInfo Drive(int free) => new("C:\\", "", "NTFS", 100L << 30, (long)free << 30, true);

    private static Incident Crash(int day) => new(Start.AddDays(day), IncidentKind.AppCrash, IncidentSeverity.Minor, "app", "", "", []);
}
