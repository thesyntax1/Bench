using Bench.Core.Changes;
using Bench.Core.Comparison;
using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Events;
using Bench.Core.Freezes;
using Bench.Core.Localization;
using Bench.Core.Machine;

namespace Bench.Core.Reviews;

/// <summary>State of the PC once a week and what happened since the last time. Null means "not readable".</summary>
/// <param name="From">Start of the period. Equal to <paramref name="Time"/> for the first one, which has nothing to look back on.</param>
public sealed record WeeklyReview(
    string Id,
    DateTimeOffset Time,
    DateTimeOffset From,
    IReadOnlyList<KnownFinding> Findings,
    IReadOnlyList<DriveState> Drives,
    int? AppFailures,
    int? BlueScreens,
    int Freezes,
    int Changes) : IRecord
{
    public const string Kind = "review";
    public static readonly TimeSpan Retention = TimeSpan.FromDays(400);

    public bool IsFirst => From >= Time;
    public TimeSpan Period => Time - From;
}

public enum ReviewLevel { Good, Neutral, Bad }

public sealed record ReviewLine(string Text, ReviewLevel Level);

public sealed record ReviewSummary(string Headline, IReadOnlyList<ReviewLine> Lines)
{
    public bool HasNews => Lines.Any(l => l.Level == ReviewLevel.Bad);
}

public static class ReviewBuilder
{
    private const long Gigabyte = 1L << 30;
    private const int ForecastWeeks = 12;
    public static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    /// <summary>Checks run once an hour, so an exact week would let the time of day drift later and later.</summary>
    private static readonly TimeSpan Tolerance = TimeSpan.FromHours(1);

    public static bool IsDue(WeeklyReview? last, DateTimeOffset now) => last is null || now - last.Time >= Interval - Tolerance || last.Time > now.AddDays(1);

    /// <param name="incidentsSince">How far back the incidents reach.</param>
    public static WeeklyReview Build(WeeklyReview? last, IReadOnlyList<Finding> findings, IReadOnlyList<VolumeInfo> volumes, IReadOnlyList<Incident>? incidents,
        DateTimeOffset? incidentsSince, IReadOnlyList<FreezeRecord> freezes, IReadOnlyList<SystemChange> changes, DateTimeOffset now)
    {
        // After a long break the log no longer covers the whole time, and a count must not claim that it does.
        var from = last is null || last.Time > now ? now : last.Time < incidentsSince ? incidentsSince.Value : last.Time;
        var period = incidents?.Where(i => i.Time > from).ToList();
        return new WeeklyReview(Guid.NewGuid().ToString("N"), now, from,
            findings.Where(f => f.Severity >= FindingSeverity.Attention).Select(f => new KnownFinding(f.Id, f.Severity, f.Title)).ToList(),
            volumes.Select(v => new DriveState(v.Root.TrimEnd('\\'), v.FreeBytes, v.TotalBytes)).ToList(),
            period?.Count(i => i.Kind is IncidentKind.AppCrash or IncidentKind.AppHang), period?.Count(i => i.Kind is IncidentKind.BlueScreen or IncidentKind.UnexpectedShutdown),
            freezes.Count(f => f.Time > from), changes.Count(c => c.When.To > from));
    }

    /// <param name="last">The review before, which the findings and drives are compared with.</param>
    public static ReviewSummary Describe(WeeklyReview review, WeeklyReview? last)
    {
        if (review.IsFirst || last is null) return new ReviewSummary(Loc.T("review.first", Format.Date(review.Time + Interval)), []);
        var lines = new List<ReviewLine>();
        var added = review.Findings.Where(f => last.Findings.All(o => o.Id != f.Id)).ToList();
        var gone = last.Findings.Where(f => review.Findings.All(n => n.Id != f.Id)).ToList();
        lines.AddRange(added.Select(f => new ReviewLine(Loc.T("review.new", f.Title), ReviewLevel.Bad)));
        lines.AddRange(gone.Select(f => new ReviewLine(Loc.T("review.gone", f.Title), ReviewLevel.Good)));
        if (review.Findings.Count - added.Count is > 0 and var open) lines.Add(new ReviewLine(Loc.T("review.open", open), ReviewLevel.Neutral));

        // Numbers of periods of different length cannot be put side by side.
        var comparable = !last.IsFirst && Math.Abs((review.Period - last.Period).TotalDays) < 1.5;
        Count("review.stops", review.BlueScreens, comparable ? last.BlueScreens : null);
        Count("review.failures", review.AppFailures, comparable ? last.AppFailures : null);
        Count("review.freezes", review.Freezes, comparable ? last.Freezes : null);

        foreach (var drive in review.Drives)
        {
            if (last.Drives.FirstOrDefault(d => d.Drive.Equals(drive.Drive, StringComparison.OrdinalIgnoreCase)) is not { } old) continue;
            var lost = old.FreeBytes - drive.FreeBytes;
            if (Math.Abs(lost) < Gigabyte) continue;
            var text = Loc.T(lost > 0 ? "review.space.less" : "review.space.more", drive.Drive, Format.Bytes(Math.Abs(lost)), Format.Bytes(drive.FreeBytes));
            var weeks = lost > 0 ? drive.FreeBytes / (lost / ((review.Time - last.Time) / Interval)) : double.MaxValue;
            var fills = weeks <= ForecastWeeks && review.Time - last.Time >= Interval - Tolerance;
            if (fills) text += " " + Loc.T("review.space.fills", Math.Max(1, (int)Math.Round(weeks)));
            lines.Add(new ReviewLine(text, fills ? ReviewLevel.Bad : ReviewLevel.Neutral));
        }

        if (review.Changes > 0) lines.Add(new ReviewLine(Loc.T("review.changes", review.Changes), ReviewLevel.Neutral));
        var headline = added.Count > 0 ? Loc.T("review.headline.new", added.Count) : Loc.T(gone.Count > 0 ? "review.headline.better" : "review.headline.quiet");
        return new ReviewSummary(headline, lines);

        void Count(string key, int? now, int? before)
        {
            if (now is not > 0) return;
            lines.Add(new ReviewLine(Loc.T(key, now) + (before is { } b ? " " + Loc.T("review.before", b) : ""), before < now ? ReviewLevel.Bad : ReviewLevel.Neutral));
        }
    }
}
