using Bench.App.Services;
using Bench.Core.Events;
using Bench.Core.Localization;

namespace Bench.App.ViewModels;

public sealed record IncidentRow(string Time, string Title, string Explanation, string KindLabel, IncidentSeverity Severity, IReadOnlyList<KeyValuePair<string, string>> Details);

public sealed record IncidentDay(string Day, IReadOnlyList<IncidentRow> Rows);

public sealed record DayBar(string Tooltip, double Height, bool HasMajor);

public sealed class EventsViewModel(AppServices services, IShell shell) : PageViewModel(services, shell)
{
    private const int MaxRows = 300;

    /// <summary>"all", "apps" or "system".</summary>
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
        if (facts.Incidents is not { } all)
        {
            (Days, Bars, Summary, Note) = ([], [], "", Loc.T("events.unavailable"));
            return;
        }

        var incidents = all.Where(i => Filter switch
        {
            "apps" => i.Kind is IncidentKind.AppCrash or IncidentKind.AppHang,
            "system" => i.Kind is not (IncidentKind.AppCrash or IncidentKind.AppHang),
            _ => true,
        }).ToList();

        Days = incidents.Take(MaxRows).GroupBy(i => i.Time.ToLocalTime().Date)
            .Select(g => new IncidentDay(Format.Day(g.First().Time), g.Select(i =>
                new IncidentRow(Format.Time(i.Time), i.Title, i.Explanation, Loc.T("incident.kind." + i.Kind), i.Severity, i.Details)).ToList())).ToList();

        var today = facts.Taken.ToLocalTime().Date;
        var perDay = incidents.ToLookup(i => i.Time.ToLocalTime().Date);
        var busiest = Math.Max(1, perDay.Select(d => d.Count()).DefaultIfEmpty().Max());
        Bars = Enumerable.Range(0, 30).Select(i => today.AddDays(i - 29)).Select(day =>
        {
            var items = perDay[day].ToList();
            return new DayBar(Loc.T("events.bar", day.ToString("d MMMM", Loc.Culture), items.Count),
                items.Count == 0 ? 2 : 8 + 48.0 * items.Count / busiest, items.Any(i => i.Severity != IncidentSeverity.Minor));
        }).ToList();
        RangeStart = today.AddDays(-29).ToString("d MMMM", Loc.Culture);
        Summary = Loc.T("events.summary", incidents.Count);
        Note = incidents.Count == 0 ? Loc.T("events.none") : "";
    }
}
