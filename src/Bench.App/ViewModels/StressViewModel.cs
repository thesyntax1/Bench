using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Actions;
using Bench.Core.Localization;
using Bench.Core.Stress;

namespace Bench.App.ViewModels;

public sealed class StressPartChoice(StressPart part) : ObservableObject
{
    public StressPart Part { get; } = part;
    public string Name => Loc.T("stress.part." + Part);
    public bool IsChosen { get; set => Set(ref field, value); } = true;
}

public sealed record StressPartRow(string Name, string Text, ResultLevel Level) : Row;

public sealed record StressIssueRow(string Title, string Why, string Suggestion, ResultLevel Level) : Row;

public sealed record StressRunRow(StressResult Result, string Time, string Headline) : Row;

/// <summary>Second half of the performance page.</summary>
public sealed class StressViewModel : PageViewModel
{
    public StressViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Durations = [new("5", Loc.T("stress.minutes", 5)), new("15", Loc.T("stress.minutes", 15)), new("30", Loc.T("stress.minutes", 30)), new("60", Loc.T("stress.hour"))];
        Start = Command(StartAsync, () => !services.Stress.IsRunning);
        Stop = new RelayCommand(services.Stress.Stop);
        Delete = Command<StressRunRow>(DeleteAsync);
        services.Stress.PropertyChanged += OnStressChanged;
        ShowLive();
    }

    public AsyncCommand Start { get; }
    public ICommand Stop { get; }
    public ICommand Delete { get; }
    public IReadOnlyList<Choice> Durations { get; }
    public string Duration { get; set => Set(ref field, value); } = "15";
    public IReadOnlyList<StressPartChoice> Parts { get; } = Enum.GetValues<StressPart>().Select(p => new StressPartChoice(p)).ToList();
    public IReadOnlyList<Choice> Drives { get; private set => Set(ref field, value); } = [];
    public string Drive { get; set => Set(ref field, value); } = "";

    public bool IsRunning
    {
        get;
        private set { if (Set(ref field, value)) Raise(nameof(IsEmpty)); }
    }

    public double Percent { get; private set => Set(ref field, value); }
    public string Progress { get; private set => Set(ref field, value); } = "";
    public string LiveHeat { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<StressPartRow> LiveParts { get; private set => Set(ref field, value); } = [];

    public IReadOnlyList<StressRunRow> Runs
    {
        get;
        private set { if (Set(ref field, value)) Raise(nameof(IsEmpty)); }
    } = [];

    public bool IsEmpty => !IsRunning && Runs.Count == 0;
    public string Headline { get; private set => Set(ref field, value); } = "";
    public string Note { get; private set => Set(ref field, value); } = "";
    public string Detail { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<StressIssueRow> Issues { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<StressPartRow> Results { get; private set => Set(ref field, value); } = [];

    public StressRunRow? Selected
    {
        get;
        set { if (Set(ref field, value)) ShowResult(); }
    }

    public override void OnShown() => Load(Selected?.Result.Id);

    public override void OnFactsChanged()
    {
        if (Services.Diagnostics.Facts is not { } facts) return;
        var chosen = Drive;
        Drives = facts.Volumes.Select(v => new Choice(v.Root.TrimEnd('\\'), $"{v.Root.TrimEnd('\\')} {v.Label}".Trim())).ToList();
        Drive = Drives.Any(d => d.Id == chosen) ? chosen : OwnDrive;
        // A test that ended with a crash of the PC is found while the facts are gathered.
        Load(Selected?.Result.Id);
    }

    public override void Detach() => Services.Stress.PropertyChanged -= OnStressChanged;

    private string OwnDrive => Path.GetPathRoot(Services.DataFolder)!.TrimEnd('\\');

    private async Task StartAsync()
    {
        var parts = Parts.Where(p => p.IsChosen).ToList();
        if (parts.Count == 0)
        {
            Shell.Notify(Loc.T("stress.noparts"), NoticeKind.Error);
            return;
        }

        if (Services.System.GetHardware().Battery is { OnAcPower: false })
        {
            Shell.Notify(Loc.T("stress.battery"), NoticeKind.Error);
            return;
        }

        var minutes = int.Parse(Duration);
        var drive = Drive.Length > 0 ? Drive : OwnDrive;
        var steps = new List<string> { Loc.T("plan.stress.step.load", string.Join(", ", parts.Select(p => p.Name))) };
        if (parts.Any(p => p.Part == StressPart.Disk)) steps.Add(Loc.T("plan.stress.step.disk", drive));
        steps.Add(Loc.T("plan.stress.step.heat"));
        var plan = new ActionPlan(Loc.T("plan.stress.title", Durations.First(d => d.Id == Duration).Label), Loc.T("plan.stress.why"), steps, [Loc.T("plan.stress.keep")],
            Loc.T("plan.stress.undo"), false, false, Loc.T("plan.stress.confirm"));
        if (!await Shell.ConfirmAsync(plan)) return;
        Load(await Services.Stress.RunAsync(minutes, parts.Select(p => p.Part).ToList(), PerformanceViewModel.Folder(Services, drive)));
    }

    private Task DeleteAsync(StressRunRow row)
    {
        Services.Stress.Delete(row.Result.Id);
        Load(Selected == row ? null : Selected?.Result.Id);
        // The finding of a deleted test has to go too.
        return Services.Diagnostics.RefreshAsync();
    }

    private void OnStressChanged(object? sender, PropertyChangedEventArgs e) => ShowLive();

    private void ShowLive()
    {
        IsRunning = Services.Stress.IsRunning;
        if (Services.Stress.Live is not { } live) return;
        var planned = TimeSpan.FromMinutes(live.PlannedMinutes);
        var left = planned > live.Duration ? planned - live.Duration : TimeSpan.Zero;
        Percent = 100 * live.Duration / planned;
        Progress = Loc.T("stress.running", Format.Duration(live.Duration), Format.Duration(left));
        LiveHeat = Heat(live);
        LiveParts = live.Parts.Select(Part).ToList();
    }

    private void Load(string? select)
    {
        Runs = Services.Stress.Read().Select(r => new StressRunRow(r, Format.DateTime(r.Time), StressAnalyzer.Headline(r))).ToList();
        Selected = Runs.FirstOrDefault(r => r.Result.Id == select) ?? Runs.FirstOrDefault();
    }

    private void ShowResult()
    {
        if (Selected?.Result is not { } result) return;
        var verdict = StressAnalyzer.Judge(result);
        Headline = Selected.Headline;
        Note = verdict switch
        {
            StressVerdict.Passed => Loc.T("stress.passed.why"),
            StressVerdict.Unfinished => Loc.T("stress.unfinished.why." + result.End),
            _ => "",
        };
        Detail = string.Join(" · ", new[] { Selected.Time, Heat(result), result.SustainedPercent is { } s ? Loc.T("stress.speed", Format.Percent(s)) : null }.OfType<string>());
        Issues = StressAnalyzer.Issues(result).Select(i => new StressIssueRow(i.Title, i.Why, i.Suggestion, StressAnalyzer.IsFault(i.Kind) ? ResultLevel.Bad : ResultLevel.Warning)).ToList();
        Results = result.Parts.Select(Part).ToList();
    }

    private static string Heat(StressResult r) =>
        r.MaxTemperature is { } t ? Loc.T("stress.heat", t.ToString("0", Loc.Culture) + " °C") : Loc.T("stress.heat.none");

    private static StressPartRow Part(StressPartResult p) =>
        new(StressAnalyzer.Name(p), StressAnalyzer.Describe(p), p.Errors > 0 || p.Code != 0 ? ResultLevel.Bad : p.WasTested ? ResultLevel.Good : ResultLevel.Unknown);
}
