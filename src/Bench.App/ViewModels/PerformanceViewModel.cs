using System.IO;
using System.Windows.Input;
using Bench.App.Controls;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Localization;
using Bench.Core.Performance;

namespace Bench.App.ViewModels;

public sealed record MetricRow(string Name, string Hint, string Value, string Baseline, string Change, PerformanceVerdict Verdict, IReadOnlyList<ChartPoint> History, TimeSpan Span) : Row;

public sealed record RunRow(PerformanceResult Result, string Time, string Detail) : Row;

public sealed class PerformanceViewModel : PageViewModel
{
    private CancellationTokenSource? _cancel;

    public PerformanceViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Stress = new StressViewModel(services, shell);
        Run = Command(RunAsync);
        Stop = new RelayCommand(() => _cancel?.Cancel());
        Delete = Command<RunRow>(DeleteAsync);
    }

    public StressViewModel Stress { get; }

    /// <summary>"speed" or "stress".</summary>
    public string Tab
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            Raise(nameof(ShowsSpeed));
            Raise(nameof(ShowsStress));
        }
    } = "speed";

    public bool ShowsSpeed => Tab == "speed";
    public bool ShowsStress => Tab == "stress";
    public AsyncCommand Run { get; }
    public ICommand Stop { get; }
    public ICommand Delete { get; }
    public IReadOnlyList<Choice> Drives { get; private set => Set(ref field, value); } = [];
    public string Drive { get; set => Set(ref field, value); } = "";
    public string Stage { get; private set => Set(ref field, value); } = "";
    public string Headline { get; private set => Set(ref field, value); } = "";
    public string Note { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<MetricRow> Metrics { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<RunRow> Runs { get; private set => Set(ref field, value); } = [];

    public RunRow? Selected
    {
        get;
        set { if (Set(ref field, value)) ShowResult(); }
    }

    public override void OnShown()
    {
        OnFactsChanged();
        Load(Selected?.Result.Id);
        Stress.OnShown();
    }

    public override void Detach() => Stress.Detach();

    public override void OnFactsChanged()
    {
        Stress.OnFactsChanged();
        if (Services.Diagnostics.Facts is not { } facts) return;
        var chosen = Drive;
        var own = Path.GetPathRoot(Services.DataFolder)!.TrimEnd('\\');
        Drives = facts.Volumes.Select(v => new Choice(v.Root.TrimEnd('\\'), $"{v.Root.TrimEnd('\\')} {v.Label}".Trim())).ToList();
        Drive = Drives.Any(d => d.Id == chosen) ? chosen : own;
    }

    /// <summary>The own data folder is always writable; on other drives only the root is known to exist.</summary>
    public static string Folder(AppServices services, string drive) =>
        Path.GetPathRoot(services.DataFolder)!.TrimEnd('\\').Equals(drive, StringComparison.OrdinalIgnoreCase) ? services.DataFolder : drive + "\\";

    private async Task RunAsync()
    {
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        Stage = Loc.T("perf.stage.Preparing");
        try
        {
            var result = await Services.Performance.RunAsync(Folder(Services, Drive.Length > 0 ? Drive : Path.GetPathRoot(Services.DataFolder)!.TrimEnd('\\')),
                new Progress<PerformanceStage>(s => Stage = Loc.T("perf.stage." + s)), cancel.Token);
            Load(result.Id);
        }
        finally
        {
            _cancel = null;
        }
    }

    private Task DeleteAsync(RunRow row)
    {
        Services.Performance.Delete(row.Result.Id);
        Load(Selected == row ? null : Selected?.Result.Id);
        return Task.CompletedTask;
    }

    private void Load(string? select)
    {
        Runs = Services.Performance.Read().Select(r => new RunRow(r, Format.DateTime(r.Time), string.Join(" · ", new[]
        {
            r.Drive,
            r.OnBattery ? Loc.T("perf.battery") : null,
            r.BusyPercent >= PerformanceResult.QuietPercent ? Loc.T("perf.busy", Format.Percent(r.BusyPercent)) : null,
        }.OfType<string>()))).ToList();
        Selected = Runs.FirstOrDefault(r => r.Result.Id == select) ?? Runs.FirstOrDefault();
        if (Selected is null) (Metrics, Headline, Note) = ([], "", "");
        else ShowResult();
    }

    private void ShowResult()
    {
        if (Selected?.Result is not { } result) return;
        var history = Runs.Select(r => r.Result).ToList();
        var compared = PerformanceAnalyzer.Compare(result, history);
        Metrics = compared.Select(m => Row(m, result, history)).ToList();

        var slower = compared.Where(m => m.Verdict == PerformanceVerdict.Slower).ToList();
        Headline = compared.All(m => m.Verdict == PerformanceVerdict.NoBaseline) ? Loc.T("perf.first")
            : !result.IsReliable ? Loc.T("perf.unreliable")
            : slower.Count > 0 ? Loc.T("perf.slowerthan", slower.Count)
            : Loc.T("perf.asusual");
        Note = !result.IsReliable ? Loc.T("perf.unreliable.why")
            : result[PerformanceMetric.CpuSustained] is < 70 ? Loc.T("perf.throttled") : "";
    }

    private static MetricRow Row(MetricComparison m, PerformanceResult result, List<PerformanceResult> history)
    {
        var points = history.Where(r => r.IsReliable && r.Version == result.Version && (!PerformanceAnalyzer.IsDisk(m.Metric) || r.Drive == result.Drive))
            .OrderBy(r => r.Time).Select(r => (r.Time, Value: r[m.Metric])).Where(p => p.Value is > 0).ToList();
        // Every run gets the same distance: the order matters here, not the days between.
        var start = DateTimeOffset.UnixEpoch;
        var change = m.Verdict is PerformanceVerdict.NoBaseline ? "" : m.Verdict == PerformanceVerdict.Same ? Loc.T("compare.same")
            : Loc.T(m.Verdict == PerformanceVerdict.Faster ? "perf.faster" : "perf.slower", Format.Percent(Math.Abs(m.ChangePercent!.Value)));
        return new MetricRow(m.Name, Loc.T("perf.hint." + m.Metric), m.Text, m.BaselineText, change, m.Verdict,
            points.Select((p, i) => new ChartPoint(start.AddSeconds(i), p.Value!.Value)).ToList(), TimeSpan.FromSeconds(Math.Max(1, points.Count - 1)));
    }
}
