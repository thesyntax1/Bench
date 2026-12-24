using System.Windows.Input;
using Bench.App.Controls;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Diagnostics;
using Bench.Core.Localization;
using Bench.Core.Reviews;

namespace Bench.App.ViewModels;

public sealed class FindingViewModel(Finding finding) : ObservableObject
{
    public Finding Finding { get; } = finding;
    public bool HasTarget => Finding.Target != FindingTarget.None;
    public string TargetLabel => Loc.T("finding.goto." + Finding.Target);
    public string SeverityLabel => Loc.T("severity." + Finding.Severity);
    public bool IsExpanded { get; set => Set(ref field, value); }
}

/// <param name="Previous">The week before, which it is compared with.</param>
public sealed record ReviewRow(WeeklyReview Review, WeeklyReview? Previous, string Label) : Row;

public sealed class OverviewViewModel : PageViewModel
{
    private DateTimeOffset _evaluated;

    public OverviewViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Refresh = Command(services.Diagnostics.RefreshAsync);
        Open = Relay<FindingViewModel>(f => shell.NavigateTo(f.Finding.Target));
        services.Reviews.Added += LoadReviews;
    }

    public AsyncCommand Refresh { get; }
    public ICommand Open { get; }

    public string Headline { get; private set => Set(ref field, value); } = Loc.T("overview.checking");
    public string Subline { get; private set => Set(ref field, value); } = Loc.T("overview.checking.detail");
    public IReadOnlyList<FindingViewModel> Findings { get; private set => Set(ref field, value); } = [];
    public string CpuText { get; private set => Set(ref field, value); } = "–";
    public string MemoryText { get; private set => Set(ref field, value); } = "–";
    public string MemoryDetail { get; private set => Set(ref field, value); } = "";
    public string DiskText { get; private set => Set(ref field, value); } = "–";
    public string DiskDetail { get; private set => Set(ref field, value); } = "";
    public string UptimeText { get; private set => Set(ref field, value); } = "–";
    public string CpuDetail { get; private set => Set(ref field, value); } = "";
    public string UptimeDetail { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<ChartPoint> CpuHistory { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<ChartPoint> MemoryHistory { get; private set => Set(ref field, value); } = [];

    /// <summary>Newest first.</summary>
    public IReadOnlyList<ReviewRow> Reviews { get; private set => Set(ref field, value); } = [];
    public bool HasWeeks => Reviews.Count > 1;
    public string ReviewHeadline { get; private set => Set(ref field, value); } = "";
    public string ReviewNote { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<ReviewLine> ReviewLines { get; private set => Set(ref field, value); } = [];

    public ReviewRow? Review
    {
        get;
        set
        {
            if (!Set(ref field, value) || value is null) return;
            var summary = ReviewBuilder.Describe(value.Review, value.Previous);
            (ReviewHeadline, ReviewLines) = (summary.Headline, summary.Lines);
            ReviewNote = value.Review.IsFirst || value.Previous is null ? Loc.T("review.first.why") : "";
        }
    }

    public override void Detach() => Services.Reviews.Added -= LoadReviews;

    public override void OnShown()
    {
        LoadReviews();
        // Facts older than this may no longer be true, e.g. after installing or removing something.
        if (Services.Diagnostics.Facts is not { } facts || DateTimeOffset.Now - facts.Taken > TimeSpan.FromMinutes(10)) Refresh.Execute(null);
        OnTick();
    }

    public override void OnTick()
    {
        var samples = Services.Monitor.Samples();
        if (samples.Count == 0) return;
        var last = samples[^1];
        CpuText = Format.Percent(last.CpuPercent);
        MemoryText = Format.Percent(last.MemoryPercent);
        MemoryDetail = Loc.T("overview.memory.detail", Format.Bytes(last.MemoryUsed), Format.Bytes(last.MemoryTotal));
        CpuHistory = samples.Select(s => new ChartPoint(s.Time, s.CpuPercent)).ToList();
        MemoryHistory = samples.Select(s => new ChartPoint(s.Time, s.MemoryPercent)).ToList();
        CpuDetail = Services.Monitor.Groups().MaxBy(g => g.CpuPercent) is { CpuPercent: >= 0.5 } top
            ? Loc.T("overview.cpu.detail", top.Name)
            : Loc.T("overview.cpu.idle");
        if (Services.Diagnostics.Facts is { } facts) UptimeText = Format.Duration(facts.System.Uptime);
        // Rules look at a full minute, so evaluating them on every reading would only repeat the same answer.
        if (Services.Diagnostics.Facts is not null && DateTimeOffset.Now - _evaluated > TimeSpan.FromSeconds(30)) Evaluate();
    }

    public override void OnFactsChanged() => Evaluate();

    private void LoadReviews()
    {
        var all = Services.Reviews.Read();
        // The oldest one has nothing before it, so it is only shown while there is no other.
        Reviews = all.Take(Math.Max(1, all.Count - 1)).Select((r, i) =>
            new ReviewRow(r, i + 1 < all.Count ? all[i + 1] : null, r.IsFirst ? Format.Date(r.Time) : Loc.T("review.period", Format.Date(r.From), Format.Date(r.Time)))).ToList();
        Raise(nameof(HasWeeks));
        Review = Reviews.FirstOrDefault();
    }

    private void Evaluate()
    {
        _evaluated = DateTimeOffset.Now;
        if (Services.Diagnostics.Facts is not { } facts) return;
        var findings = Services.Diagnostics.Evaluate();
        // Replace the list only when it changed, otherwise an expanded item would collapse while being read.
        if (!findings.Select(f => (f.Id, f.Title, f.Why, f.Severity)).SequenceEqual(Findings.Select(f => (f.Finding.Id, f.Finding.Title, f.Finding.Why, f.Finding.Severity))))
        {
            var first = Findings.Count == 0;
            var expanded = Findings.Where(f => f.IsExpanded).Select(f => f.Finding.Id).ToHashSet();
            Findings = findings.Select((f, i) => new FindingViewModel(f) { IsExpanded = expanded.Contains(f.Id) || (first && i == 0) }).ToList();
        }

        var open = findings.Count(f => f.Severity != FindingSeverity.Info);
        Headline = open switch
        {
            0 => Loc.T("overview.clear"),
            1 => Loc.T("overview.one"),
            _ => Loc.T("overview.many", open),
        };
        Subline = Loc.T("overview.checked", Format.Time(facts.Taken), facts.System.OsName);
        if (facts.Volumes.FirstOrDefault(v => v.IsSystem) is { } system)
        {
            DiskText = Format.Bytes(system.FreeBytes);
            DiskDetail = Loc.T("overview.disk.detail", system.Root.TrimEnd('\\'), Format.Bytes(system.TotalBytes));
        }

        UptimeText = Format.Duration(facts.System.Uptime);
        UptimeDetail = Loc.T("overview.uptime.detail", Format.DateTime(facts.System.BootTime));
    }
}
