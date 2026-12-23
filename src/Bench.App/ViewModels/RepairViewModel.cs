using System.Windows.Input;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Actions;
using Bench.Core.Localization;
using Bench.Core.Repair;

namespace Bench.App.ViewModels;

public enum ResultLevel { Good, Warning, Bad, Unknown }

public sealed record ResultRow(string Title, string Text, string Files, ResultLevel Level) : Row;

public sealed record DriveRow(string Volume, string Name, string Text, ResultLevel Level) : Row;

public sealed class RepairViewModel : PageViewModel
{
    public RepairViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        CheckWindows = Command(() => Session.RunAsync(RepairJob.CheckWindows), Idle);
        RepairWindows = Command(RepairAsync, Idle);
        CheckDrive = new AsyncCommand(p => CheckDriveAsync((DriveRow)p!), Fail, _ => Idle());
        Stop = new RelayCommand(Session.Stop, () => Session.CanStop);
        Show();
    }

    public RepairSession Session => Services.Repairs;
    public AsyncCommand CheckWindows { get; }
    public AsyncCommand RepairWindows { get; }
    public AsyncCommand CheckDrive { get; }
    public ICommand Stop { get; }

    public IReadOnlyList<ResultRow> Results { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<DriveRow> Drives { get; private set => Set(ref field, value); } = [];
    public string CheckedAt { get; private set => Set(ref field, value); } = "";
    public string Advice { get; private set => Set(ref field, value); } = "";
    public bool CanRepair { get; private set => Set(ref field, value); }

    public override void OnShown() => Show();

    public override void OnFactsChanged() => Show();

    private bool Idle() => !Session.IsRunning;

    private void Show()
    {
        var windows = Session.Last("");
        Results = windows?.Results.Select(Row).ToList() ?? [];
        CheckedAt = windows is null ? Loc.T("repair.never") : Loc.T("repair.checked", Format.DateTime(windows.Time));
        CanRepair = windows is { HasDamage: true };
        Advice = windows?.Results.Any(r => r.Outcome == StageOutcome.Unrepairable) == true ? Loc.T("repair.advice")
            : CanRepair ? Loc.T("repair.offer") : "";
        // chkdsk checks NTFS online; other file systems would have to be taken out of use first.
        Drives = (Services.Diagnostics.Facts?.Volumes ?? []).Where(v => v.FileSystem == "NTFS").Select(v =>
        {
            var volume = v.Root.TrimEnd('\\');
            var last = Session.Last(volume);
            var row = last?.Results.Select(Row).FirstOrDefault();
            return new DriveRow(volume, v.Label.Length > 0 ? $"{volume} {v.Label}" : volume,
                row is null ? Loc.T("repair.never") : $"{row.Text} {Loc.T("repair.checked", Format.DateTime(last!.Time))}", row?.Level ?? ResultLevel.Unknown);
        }).ToList();
        CommandManager.InvalidateRequerySuggested();
    }

    private static ResultRow Row(StageResult r)
    {
        var text = Loc.T($"repair.result.{r.Stage}.{r.Outcome}") + (r.Code != 0 ? " " + Loc.T("repair.code", r.Code is > 0 and < 256 ? r.Code.ToString(Loc.Culture) : $"0x{r.Code:X8}") : "");
        var files = string.Join(Environment.NewLine, r.Files.Take(8)) + (r.Files.Count > 8 ? Environment.NewLine + Loc.T("repair.more", r.Files.Count - 8) : "");
        return new ResultRow(Loc.T("repair.stage." + r.Stage), text, files, r.Outcome switch
        {
            StageOutcome.Healthy or StageOutcome.Repaired => ResultLevel.Good,
            StageOutcome.Damaged => ResultLevel.Warning,
            StageOutcome.Unrepairable => ResultLevel.Bad,
            _ => ResultLevel.Unknown,
        });
    }

    private async Task RepairAsync()
    {
        var plan = new ActionPlan(Loc.T("plan.repair.title"), Loc.T("plan.repair.why"), [Loc.T("plan.repair.step.image"), Loc.T("plan.repair.step.files")],
            [Loc.T("plan.repair.keep")], Loc.T("plan.repair.undo"), false, true, Loc.T("plan.repair.confirm"));
        if (await Shell.ConfirmAsync(plan)) await Session.RunAsync(RepairJob.RepairWindows);
    }

    private async Task CheckDriveAsync(DriveRow drive)
    {
        var plan = new ActionPlan(Loc.T("plan.disk.title", drive.Volume), Loc.T("plan.disk.why"), [Loc.T("plan.disk.step.scan"), Loc.T("plan.disk.step.fix")],
            [Loc.T("plan.disk.keep")], Loc.T("plan.disk.undo"), false, true, Loc.T("plan.disk.confirm"));
        if (await Shell.ConfirmAsync(plan)) await Session.RunAsync(RepairJob.CheckDisk, drive.Volume);
    }
}
