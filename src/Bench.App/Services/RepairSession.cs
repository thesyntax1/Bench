using Bench.App.Infrastructure;
using Bench.Core.Actions;
using Bench.Core.Localization;
using Bench.Core.Repair;

namespace Bench.App.Services;

/// <summary>
/// The one check or repair that can run at a time. It belongs to the program and not to a page, because it
/// takes minutes and must survive a new window, for example after a language change.
/// </summary>
public sealed class RepairSession(IRepairService service, RepairHistory history, ActionJournal journal, DiagnosticsService diagnostics) : ObservableObject
{
    private CancellationTokenSource? _stop;

    public bool IsRunning { get; private set => Set(ref field, value); }
    /// <summary>False for the Windows Update reset, which is over within a minute.</summary>
    public bool TakesLong { get; private set => Set(ref field, value); }

    /// <summary>A repair is never interrupted half way.</summary>
    public bool CanStop { get; private set => Set(ref field, value); }

    /// <summary>"C:" while a drive is checked, otherwise empty.</summary>
    public string Volume { get; private set => Set(ref field, value); } = "";
    public string Activity { get; private set => Set(ref field, value); } = "";
    public int Percent { get; private set => Set(ref field, value); }

    /// <summary>What to tell the user, null when the user stopped or declined it, and whether it is good news.</summary>
    public event Action<string?, bool>? Finished;

    public RepairRecord? Last(string volume) => history.Read(volume);

    public void Stop()
    {
        if (!CanStop) return;
        CanStop = false;
        Activity = Loc.T("repair.stopping");
        _stop?.Cancel();
    }

    public async Task RunAsync(RepairJob job, string volume = "")
    {
        if (IsRunning) throw new InvalidOperationException("Another check is running.");
        using var stop = _stop = new CancellationTokenSource();
        (IsRunning, TakesLong, CanStop, Volume, Percent, Activity) = (true, job != RepairJob.ResetUpdates, false, volume, 0, Loc.T("repair.starting"));
        // A check of Windows only reads; the others may change something and are therefore recorded.
        var action = job switch
        {
            RepairJob.RepairWindows => journal.Begin(ActionKind.WindowsRepaired, "", "", DateTimeOffset.Now),
            RepairJob.ResetUpdates => journal.Begin(ActionKind.UpdatesReset, "", "", DateTimeOffset.Now),
            RepairJob.CheckDisk => journal.Begin(ActionKind.DiskChecked, volume, "", DateTimeOffset.Now),
            _ => null,
        };
        var changes = job is RepairJob.RepairWindows or RepairJob.ResetUpdates;
        string? message = null;
        var good = false;
        try
        {
            var progress = new Progress<RepairMessage>(m =>
            {
                if (!IsRunning || stop.IsCancellationRequested) return;
                CanStop = !changes;
                Percent = m.Percent ?? 0;
                Activity = Loc.T(changes ? $"repair.fixing.{m.Stage}" : $"repair.checking.{m.Stage}")
                    + (m.Percent is { } p and > 0 ? " · " + Format.Percent(p) : "");
            });
            var results = await service.RunAsync(job, volume, progress, stop.Token);
            var record = new RepairRecord(DateTimeOffset.Now, results);
            history.Save(job == RepairJob.ResetUpdates ? RepairHistory.Updates : volume, record);
            if (action is not null)
                journal.SetState(action.Id, results.Any(r => r.Outcome is StageOutcome.Failed or StageOutcome.Unrepairable) ? ActionState.Failed : ActionState.Completed);
            var failed = results.Any(r => r.Outcome == StageOutcome.Failed);
            good = !failed && !record.HasDamage;
            message = job == RepairJob.ResetUpdates ? Loc.T(good ? "notice.reset" : "notice.reset.failed") : Loc.T(failed ? "notice.repair.failed" : record.HasDamage ? "notice.repair.damage"
                : job == RepairJob.RepairWindows ? "notice.repair.fixed" : "notice.repair.clean");
        }
        catch (Exception ex)
        {
            if (action is not null) journal.SetState(action.Id, ActionState.Failed);
            if (ex is OperationCanceledException) throw;
            Log.Error("Repair failed", ex);
            message = Loc.T("error.action", ex.Message);
        }
        finally
        {
            (IsRunning, CanStop, Volume, Activity) = (false, false, "", "");
            _stop = null;
            // Also tells every page that there is a new result.
            await diagnostics.RefreshAsync();
            Finished?.Invoke(message, good);
        }
    }
}
