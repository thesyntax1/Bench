using System.Windows.Input;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Changes;
using Bench.Core.Crashes;
using Bench.Core.Diagnostics;
using Bench.Core.Events;
using Bench.Core.Localization;

namespace Bench.App.ViewModels;

public sealed record IncidentRow(string Time, string Title, string Explanation, string KindLabel, IncidentSeverity? Severity, IReadOnlyList<KeyValuePair<string, string>> Details) : Row;

public sealed record IncidentDay(string Day, IReadOnlyList<IncidentRow> Rows) : Row;

public sealed record DayBar(string Tooltip, double Height, bool HasMajor) : Row;

public sealed record DumpRow(string Time, string Code, string Suspect, string Why, string Suggestion, bool HasDriver) : Row;

public sealed class EventsViewModel : PageViewModel
{
    private const int MaxRows = 300;

    public EventsViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        ReadDumps = Command(ReadDumpsAsync);
        ShowDriver = new RelayCommand(() => shell.NavigateTo(FindingTarget.Drivers));
    }

    public AsyncCommand ReadDumps { get; }
    public ICommand ShowDriver { get; }

    /// <summary>"all", "apps", "system", "crashes" or "changes".</summary>
    public string Filter
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            Raise(nameof(ShowsCrashes));
            Show();
        }
    } = "all";

    public IReadOnlyList<IncidentDay> Days { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<DayBar> Bars { get; private set => Set(ref field, value); } = [];
    public string Summary { get; private set => Set(ref field, value); } = "";
    public string Note { get; private set => Set(ref field, value); } = "";
    public bool ShowsCrashes => Filter == "crashes";
    public IReadOnlyList<DumpRow> Dumps { get; private set => Set(ref field, value); } = [];
    public string DumpSummary { get; private set => Set(ref field, value); } = "";
    public string RangeStart { get; private set => Set(ref field, value); } = "";

    public override void OnShown() => Show();

    public override void OnFactsChanged() => Show();

    private void Show()
    {
        if (Services.Diagnostics.Facts is not { } facts) return;
        ShowDumps();
        var incidents = (facts.Incidents ?? []).Where(i => Filter switch
        {
            "apps" => i.Kind is IncidentKind.AppCrash or IncidentKind.AppHang,
            "system" => i.Kind is not (IncidentKind.AppCrash or IncidentKind.AppHang),
            "crashes" => i.Kind == IncidentKind.BlueScreen,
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

    private void ShowDumps()
    {
        var dumps = Services.Diagnostics.Facts?.Dumps ?? [];
        Dumps = dumps.Select(d => new DumpRow(Format.DateTime(d.Time), d.CodeName, string.Join(Environment.NewLine, d.Suspects.Select(s => s.Describe())), d.Why, d.Suggestion, d.Suspects.Any(s => !s.Missing))).ToList();
        DumpSummary = dumps.Count == 0 ? Loc.T(Services.Dumps.Records ? "dump.never" : "dump.disabled")
            : CrashAnalyzer.Common(dumps) is { } common ? dumps.Count == 1 ? Loc.T("dump.summary.one", common.Suspect.Driver) : Loc.T("dump.summary.driver", common.Suspect.Driver, common.Dumps, common.Total)
            : Loc.T(CrashAnalyzer.SuggestsMemory(dumps) ? "dump.summary.memory" : "dump.summary.none", dumps.Count);
    }

    private async Task ReadDumpsAsync()
    {
        DumpSummary = Loc.T("dump.reading");
        try
        {
            var count = await Services.Dumps.RefreshAsync();
            await Services.Diagnostics.RefreshAsync();
            Shell.Notify(count > 0 ? Loc.T("notice.dumps", count) : Loc.T("notice.dumps.none"));
        }
        finally
        {
            ShowDumps();
        }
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
