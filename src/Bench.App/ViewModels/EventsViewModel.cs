using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Changes;
using Bench.Core.Events;
using Bench.Core.Localization;

namespace Bench.App.ViewModels;

public sealed record IncidentRow(string Time, string Title, string Explanation, string KindLabel, IncidentSeverity? Severity, IReadOnlyList<KeyValuePair<string, string>> Details) : Row;

public sealed record IncidentDay(string Day, IReadOnlyList<IncidentRow> Rows) : Row;

public sealed record DayBar(string Tooltip, double Height, bool HasMajor) : Row;

public sealed class EventsViewModel(AppServices services, IShell shell) : PageViewModel(services, shell)
{
    private const int MaxRows = 300;

    /// <summary>"all", "apps", "system" or "changes".</summary>
    public string Filter
    {
        get;
        set { if (Set(ref field, value)) Show(); }
    } = "all";

    public IReadOnlyList<IncidentDay> Days { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<DayBar> Bars { get; private set => Set(ref field, value); } = [];
    public string Summary { get; private set => Set(ref field, value); } = "";
    public string Note { get; private set => Set(ref field, value); } = "";
    public string RangeStart { get; private set => Set(ref field, value); } = "";

    public override void OnShown() => Show();

    public override void OnFactsChanged() => Show();

    private void Show()
    {
        if (Services.Diagnostics.Facts is not { } facts) return;
        var incidents = (facts.Incidents ?? []).Where(i => Filter switch
        {
            "apps" => i.Kind is IncidentKind.AppCrash or IncidentKind.AppHang,
            "system" => i.Kind is not (IncidentKind.AppCrash or IncidentKind.AppHang),
            "changes" => false,
            _ => true,
        }).ToList();
        var changes = Filter is "all" or "changes" ? facts.Changes : [];

        Days = incidents.Select(i => (i.Time, Row: Row(i))).Concat(changes.Select(c => (Time: c.When.To, Row: Row(c))))
            .OrderByDescending(e => e.Time).Take(MaxRows).GroupBy(e => e.Time.ToLocalTime().Date)
            .Select(g => new IncidentDay(Format.Day(g.First().Time), g.Select(e => e.Row).ToList())).ToList();

        Bars = facts.Incidents is null || Filter == "changes" ? [] : BuildBars(incidents, facts.Taken.ToLocalTime().Date);
        (Summary, Note) = Filter == "changes"
            ? (Loc.T("events.summary.changes", changes.Count), changes.Count == 0 ? Loc.T("events.none.changes") : "")
            : facts.Incidents is null ? ("", Loc.T("events.unavailable"))
            : (Loc.T("events.summary", incidents.Count), incidents.Count == 0 ? Loc.T("events.none") : "");
    }

    private static IncidentRow Row(Incident i) =>
        new(Format.Time(i.Time), i.Title, i.Explanation, Loc.T("incident.kind." + i.Kind), i.Severity, i.Details);

    // The time column stays empty unless the moment itself is known.
    private static IncidentRow Row(SystemChange c) => new(c.When.From == c.When.To ? Format.Time(c.When.To) : "", c.Describe(),
        c.When.From.ToLocalTime().Date == c.When.To.ToLocalTime().Date ? "" : c.DescribeTime(),
        Loc.T("change.kind." + c.Kind), null, []);

    private List<DayBar> BuildBars(List<Incident> incidents, DateTime today)
    {
        var perDay = incidents.ToLookup(i => i.Time.ToLocalTime().Date);
        var busiest = Math.Max(1, perDay.Select(d => d.Count()).DefaultIfEmpty().Max());
        RangeStart = today.AddDays(-29).ToString("d MMMM", Loc.Culture);
        return Enumerable.Range(0, 30).Select(i => today.AddDays(i - 29)).Select(day =>
        {
            var items = perDay[day].ToList();
            return new DayBar(Loc.T("events.bar", day.ToString("d MMMM", Loc.Culture), items.Count),
                items.Count == 0 ? 2 : 8 + 48.0 * items.Count / busiest, items.Any(i => i.Severity != IncidentSeverity.Minor));
        }).ToList();
    }
}
