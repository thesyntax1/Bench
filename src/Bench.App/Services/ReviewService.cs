using Bench.Core.Data;
using Bench.Core.Reviews;

namespace Bench.App.Services;

/// <summary>Takes stock of the PC once a week, whether the window is open or not.</summary>
public sealed class ReviewService(RecordStore<WeeklyReview> store, DiagnosticsService diagnostics, AppSettings settings)
{
    private const int Shown = 27;

    /// <summary>Raised on the calling thread's context.</summary>
    public event Action? Added;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<WeeklyReview> Read() => settings.WeeklyReview ? store.Read(Shown) : [];

    /// <returns>The new summary. Null when none was due or when it is the first, which has nothing to tell.</returns>
    public async Task<ReviewSummary?> CheckAsync()
    {
        if (!settings.WeeklyReview) return null;
        var last = store.Read(1).FirstOrDefault();
        if (!ReviewBuilder.IsDue(last, DateTimeOffset.Now)) return null;
        await diagnostics.RefreshAsync();
        var facts = diagnostics.Facts!;
        var now = DateTimeOffset.Now;
        var review = ReviewBuilder.Build(last, diagnostics.Evaluate(), facts.Volumes, facts.Incidents, facts.IncidentsSince, facts.Freezes, facts.Changes, now);
        store.Save(review);
        store.Prune(now - WeeklyReview.Retention);
        Added?.Invoke();
        return last is null || review.IsFirst ? null : ReviewBuilder.Describe(review, last);
    }
}
