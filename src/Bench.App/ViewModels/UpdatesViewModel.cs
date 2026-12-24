using System.Windows.Input;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Actions;
using Bench.Core.Diagnostics;
using Bench.Core.Localization;
using Bench.Core.Repair;
using Bench.Core.Updates;

namespace Bench.App.ViewModels;

public sealed class ProgramRow(ProgramUpdate update, UpdateResult? result, bool selected, Action<ProgramUpdate, bool> changed) : ObservableObject
{
    public ProgramUpdate Update { get; } = update;
    public string Name => Update.Name;
    public string SelectLabel => Loc.T("prog.select", Update.Name);
    public string Version => Loc.T("prog.version", Update.Installed, Update.Available);
    public string Note => result?.Text ?? (Update.IsMajor ? Loc.T("prog.major") : "");
    public ResultLevel Level => result is null ? ResultLevel.Unknown : result.IsDone ? ResultLevel.Good : ResultLevel.Warning;
    public bool CanUpdate => result is not { IsDone: true };

    public bool IsSelected
    {
        get;
        set { if (Set(ref field, value)) changed(Update, value); }
    } = selected;
}

public sealed record DriverVersionRow(InstalledDriver Driver, DriverVersion Version, string Text) : Row;

public sealed record DriverRow(string Name, string Current, string Crashes, IReadOnlyList<DriverVersionRow> Versions) : Row;

public sealed record IssueRow(string Title, string Detail, string Why, string Suggestion, ResultLevel Level, UpdateRemedy Remedy, string Button) : Row;

/// <summary>Three parts: newer versions of programs, other versions of drivers, and what keeps Windows from updating.</summary>
public sealed class UpdatesViewModel : PageViewModel
{
    private const int NamedPrograms = 8;

    /// <summary>What the user ticked or cleared; the lists are built anew after every change.</summary>
    private readonly Dictionary<ProgramUpdate, bool> _choices = [];

    public UpdatesViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Find = Command(FindAsync, () => Session.CanUpdatePrograms && !Session.IsRunning);
        UpdateSelected = Command(() => UpdateAsync(Selected()), () => Idle() && !Find.IsRunning && Selected().Count > 0);
        Update = Command<ProgramRow>(r => UpdateAsync([r.Update]), Idle);
        ReadDrivers = Command(ReadDriversAsync, Idle);
        SwitchDriver = Command<DriverVersionRow>(SwitchDriverAsync, Idle);
        Remedy = Command<IssueRow>(RemedyAsync);
        Reset = Command(ResetAsync, () => !Repairs.IsRunning);
        OpenSettings = Command(() => Open("ms-settings:windowsupdate"));
        Stop = new RelayCommand(Session.Stop, () => Session.CanStop);
        Session.Changed += Show;
    }

    public UpdateService Session => Services.Updates;
    public RepairSession Repairs => Services.Repairs;
    public AsyncCommand Find { get; }
    public AsyncCommand Update { get; }
    public AsyncCommand UpdateSelected { get; }
    public AsyncCommand ReadDrivers { get; }
    public AsyncCommand SwitchDriver { get; }
    public AsyncCommand Remedy { get; }
    public AsyncCommand Reset { get; }
    public AsyncCommand OpenSettings { get; }
    public ICommand Stop { get; }

    /// <summary>"programs", "drivers" or "windows".</summary>
    public string Tab
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            Raise(nameof(ShowsPrograms));
            Raise(nameof(ShowsDrivers));
            Raise(nameof(ShowsWindows));
            Show();
        }
    } = "programs";

    public bool ShowsPrograms => Tab == "programs";
    public bool ShowsDrivers => Tab == "drivers";
    public bool ShowsWindows => Tab == "windows";

    public string ProgramSummary { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<ProgramRow> Programs { get; private set => Set(ref field, value); } = [];
    public bool HasSeveral { get; private set => Set(ref field, value); }

    public string DriverSummary { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<DriverRow> Drivers { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<DriverRow> OtherDrivers { get; private set => Set(ref field, value); } = [];

    public string WindowsSummary { get; private set => Set(ref field, value); } = Loc.T("wu.reading");
    public string WindowsFacts { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<IssueRow> Issues { get; private set => Set(ref field, value); } = [];

    public override void OnShown() => Show();

    public override void OnFactsChanged() => Show();

    public override void Detach() => Session.Changed -= Show;

    private bool Idle() => !Session.IsRunning;

    private void Show()
    {
        ShowPrograms();
        ShowDrivers();
        ShowWindows();
        CommandManager.InvalidateRequerySuggested();
    }

    private IReadOnlyList<ProgramUpdate> Waiting() => (Session.Found ?? []).Where(u => Session.Result(u) is not { IsDone: true }).ToList();

    private IReadOnlyList<ProgramUpdate> Selected() => Waiting().Where(IsSelected).ToList();

    private bool IsSelected(ProgramUpdate update) => _choices.GetValueOrDefault(update, !update.IsMajor);

    private void ShowPrograms()
    {
        Programs = (Session.Found ?? []).Select(u => new ProgramRow(u, Session.Result(u), IsSelected(u), (update, selected) => _choices[update] = selected)).ToList();
        var waiting = Waiting().Count;
        HasSeveral = waiting > 1;
        ProgramSummary = !Session.CanUpdatePrograms ? Loc.T("prog.missing")
            : Find.IsRunning && Session.Found is null ? Loc.T("prog.finding")
            : Session.Found is null ? Loc.T("prog.never")
            : waiting switch
            {
                0 => Loc.T("prog.none"),
                1 => Loc.T("prog.one"),
                _ => Loc.T("prog.many", waiting),
            };
    }

    private async Task FindAsync()
    {
        ProgramSummary = Loc.T("prog.finding");
        try
        {
            await Session.FindAsync();
        }
        catch
        {
            ProgramSummary = Loc.T("prog.never");
            throw;
        }
    }

    private async Task UpdateAsync(IReadOnlyList<ProgramUpdate> updates)
    {
        if (updates.Count == 0) return;
        var steps = updates.Take(NamedPrograms).Select(u => Loc.T("plan.program.step", u.Name, u.Installed, u.Available)).ToList();
        if (updates.Count > NamedPrograms) steps.Add(Loc.T("plan.program.more", updates.Count - NamedPrograms));
        steps.Add(Loc.T("plan.program.step.source"));
        var plan = new ActionPlan(updates.Count == 1 ? Loc.T("plan.program.title", updates[0].Name) : Loc.T("plan.programs.title", updates.Count),
            Loc.T("plan.program.why"), steps, [Loc.T("plan.program.keep")], Loc.T("plan.program.undo"), false, false, Loc.T("plan.program.confirm"));
        if (await Shell.ConfirmAsync(plan)) await Session.InstallAsync(updates);
    }

    private void ShowDrivers()
    {
        if (Session.Drivers is not { } drivers)
        {
            DriverSummary = Loc.T("drv.reading");
            // Takes a few seconds, so it happens only when somebody looks.
            if (ShowsDrivers) ReadDrivers.Execute(null);
            return;
        }

        var dumps = Services.Diagnostics.Facts?.Dumps ?? [];
        var rows = drivers.Select(d => (Driver: d, Crashes: d.Crashes(dumps))).OrderByDescending(d => d.Crashes).Select(d => new DriverRow(d.Driver.Name,
            Loc.T("drv.current", Text(d.Driver.Current)), d.Crashes > 0 ? Loc.T("drv.crashes", d.Crashes) : "",
            d.Driver.Others.Select(v => new DriverVersionRow(d.Driver, v, Loc.T(d.Driver.IsNewer(v) ? "drv.newer" : "drv.older", Text(v)))).ToList())).ToList();
        Drivers = rows.Where(r => r.Versions.Count > 0).ToList();
        OtherDrivers = rows.Where(r => r.Versions.Count == 0).ToList();
        DriverSummary = rows.Count == 0 ? Loc.T("drv.none") : Drivers.Count == 0 ? Loc.T("drv.count.none") : Loc.T("drv.count", Drivers.Count);

        static string Text(DriverVersion v) => v.Date is { } date ? $"{v.Version} ({date.ToString("d", Loc.Culture)})" : v.Version;
    }

    private async Task ReadDriversAsync()
    {
        DriverSummary = Loc.T("drv.reading");
        await Session.ReadDriversAsync();
    }

    private async Task SwitchDriverAsync(DriverVersionRow row)
    {
        var (driver, version) = (row.Driver, row.Version);
        var crashes = driver.Crashes(Services.Diagnostics.Facts?.Dumps ?? []);
        var plan = new ActionPlan(Loc.T("plan.driver.title", driver.Name, version.Version),
            crashes > 0 ? Loc.T("plan.driver.why.crash", crashes, driver.Current.Version) : Loc.T("plan.driver.why", driver.Current.Version),
            [Loc.T("plan.driver.step", version.Version), Loc.T("plan.driver.step.flicker")], [Loc.T("plan.driver.keep")],
            Loc.T("plan.driver.undo"), true, true, Loc.T("plan.driver.confirm"));
        if (await Shell.ConfirmAsync(plan)) await Session.SwitchDriverAsync(driver, version);
    }

    private void ShowWindows()
    {
        if (Services.Diagnostics.Facts is not { } facts) return;
        Issues = facts.UpdateIssues.Select(i => new IssueRow(i.Title, i.Detail, i.Why, i.Suggestion, i.IsProblem ? ResultLevel.Warning : ResultLevel.Unknown,
            i.Remedy, i.Remedy == UpdateRemedy.None ? "" : Loc.T("wu.remedy." + i.Remedy))).ToList();
        WindowsSummary = facts.UpdateIssues.Count(i => i.IsProblem) switch
        {
            0 => Loc.T("wu.clear"),
            1 => Loc.T("wu.one"),
            var n => Loc.T("wu.many", n),
        };
        var state = facts.WindowsUpdate;
        WindowsFacts = string.Join(" · ", new[]
        {
            state.LastSearch is { } search ? Loc.T("wu.search", Format.DateTime(search)) : null,
            state.LastInstall is { } install ? Loc.T("wu.install", Format.DateTime(install)) : null,
            state.History is null ? Loc.T("wu.unread") : null,
            Repairs.Last(RepairHistory.Updates) is { } reset ? Loc.T("wu.last", Format.DateTime(reset.Time)) : null,
        }.OfType<string>());
    }

    private Task RemedyAsync(IssueRow row)
    {
        switch (row.Remedy)
        {
            case UpdateRemedy.Reset: return ResetAsync();
            case UpdateRemedy.Settings: return Open("ms-settings:windowsupdate");
            case UpdateRemedy.Clock: return Open("ms-settings:dateandtime");
            case UpdateRemedy.RepairWindows: Shell.NavigateTo(FindingTarget.Repair); break;
            case UpdateRemedy.Storage: Shell.NavigateTo(FindingTarget.Storage); break;
            case UpdateRemedy.Network: Shell.NavigateTo(FindingTarget.Network); break;
        }

        return Task.CompletedTask;
    }

    private async Task ResetAsync()
    {
        var plan = new ActionPlan(Loc.T("plan.reset.title"), Loc.T("plan.reset.why"),
            [Loc.T("plan.reset.step.stop"), Loc.T("plan.reset.step.clear"), Loc.T("plan.reset.step.start")],
            [Loc.T("plan.reset.keep")], Loc.T("plan.reset.undo"), false, true, Loc.T("plan.reset.confirm"));
        if (await Shell.ConfirmAsync(plan)) await Repairs.RunAsync(RepairJob.ResetUpdates);
    }

    private static Task Open(string address)
    {
        AppServices.Open(address);
        return Task.CompletedTask;
    }
}
