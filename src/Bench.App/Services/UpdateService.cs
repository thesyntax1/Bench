using System.Text.Json;
using Bench.App.Infrastructure;
using Bench.Core.Actions;
using Bench.Core.Localization;
using Bench.Core.Updates;

namespace Bench.App.Services;

/// <summary>
/// Updates programs and switches driver versions, one job at a time. Like <see cref="RepairSession"/> it belongs to
/// the program and not to a page, so a job survives a new window.
/// </summary>
public sealed class UpdateService(IProgramUpdater programs, IDriverStore drivers, ActionJournal journal, DiagnosticsService diagnostics) : ObservableObject
{
    private readonly Dictionary<string, UpdateResult> _results = new(StringComparer.OrdinalIgnoreCase);
    private string _current = "";

    public bool CanUpdatePrograms => programs.IsAvailable;

    public bool IsRunning { get; private set => Set(ref field, value); }

    /// <summary>Only between two programs: a setup that runs is left to finish.</summary>
    public bool CanStop { get; private set => Set(ref field, value); }
    public string Activity { get; private set => Set(ref field, value); } = "";

    /// <summary>Null before the first search.</summary>
    public IReadOnlyList<ProgramUpdate>? Found { get; private set; }

    /// <summary>Null before they were read.</summary>
    public IReadOnlyList<InstalledDriver>? Drivers { get; private set; }

    /// <summary>There is something new to show.</summary>
    public event Action? Changed;

    /// <summary>What to tell the user and whether it is good news.</summary>
    public event Action<string?, bool>? Finished;

    public UpdateResult? Result(ProgramUpdate update) => _results.GetValueOrDefault(update.Id);

    public async Task FindAsync()
    {
        Found = await Task.Run(() => programs.FindAsync(CancellationToken.None));
        _results.Clear();
        Changed?.Invoke();
    }

    public async Task ReadDriversAsync()
    {
        Drivers = await Task.Run(drivers.Read);
        Changed?.Invoke();
    }

    public void Stop()
    {
        if (!CanStop) return;
        CanStop = false;
        Activity = Loc.T("prog.stopping", _current);
    }

    public async Task InstallAsync(IReadOnlyList<ProgramUpdate> updates)
    {
        Begin();
        var tried = new List<UpdateResult>();
        try
        {
            for (var i = 0; i < updates.Count; i++)
            {
                var update = updates[i];
                // Stop() takes this back, which ends the loop before the next program.
                if (i > 0 && !CanStop) break;
                _current = update.Name;
                CanStop = i + 1 < updates.Count;
                Activity = Loc.T("prog.running", update.Name, i + 1, updates.Count);
                var action = journal.Begin(ActionKind.ProgramUpdated, $"{update.Name} {update.Available}", "", DateTimeOffset.Now);
                UpdateResult result;
                try
                {
                    result = await Task.Run(() => programs.InstallAsync(update, CancellationToken.None));
                }
                catch (Exception ex)
                {
                    Log.Error("Program update failed", ex);
                    result = new UpdateResult(UpdateOutcome.Failed, ex.HResult);
                }

                journal.SetState(action.Id, result.IsDone ? ActionState.Completed : ActionState.Failed);
                _results[update.Id] = result;
                tried.Add(result);
                Changed?.Invoke();
            }
        }
        finally
        {
            var done = tried.Count(r => r.IsDone);
            await EndAsync(tried.Count == 1 ? tried[0].Text
                : done == tried.Count ? Loc.T("notice.programs", done) : Loc.T("notice.programs.partial", done, tried.Count - done), done == tried.Count);
        }
    }

    public async Task SwitchDriverAsync(InstalledDriver driver, DriverVersion version)
    {
        var payload = JsonSerializer.Serialize(new DriverChange(driver.Devices, driver.Current.Inf, version.Inf));
        await SwitchAsync(journal.Begin(ActionKind.DriverChanged, $"{driver.Name} {version.Version}", payload, DateTimeOffset.Now), driver.Devices, version.Inf,
            ActionState.Completed, ActionState.Failed, Loc.T("notice.driver", driver.Name, version.Version), Loc.T("notice.driver.restart", driver.Name));
    }

    public async Task UndoDriverAsync(ActionRecord record)
    {
        var change = JsonSerializer.Deserialize<DriverChange>(record.Payload)!;
        // After a failed attempt the newer version is still in use, so the entry stays as it was.
        await SwitchAsync(record, change.Devices, change.From, ActionState.Undone, ActionState.Completed, Loc.T("notice.driver.undone"), Loc.T("notice.driver.restart", record.Subject));
    }

    private async Task SwitchAsync(ActionRecord record, IReadOnlyList<string> devices, string inf, ActionState success, ActionState failure, string message, string restartMessage)
    {
        Begin();
        Activity = Loc.T("drv.switching", record.Subject);
        string? result = null;
        try
        {
            result = await drivers.SwitchAsync(devices, inf) ? restartMessage : message;
            journal.SetState(record.Id, success);
        }
        catch
        {
            journal.SetState(record.Id, failure);
            throw;
        }
        finally
        {
            Drivers = null;
            await EndAsync(result, true);
        }
    }

    private void Begin()
    {
        if (IsRunning) throw new InvalidOperationException(Loc.T("updates.busy"));
        (IsRunning, CanStop) = (true, false);
    }

    private async Task EndAsync(string? message, bool good)
    {
        (IsRunning, CanStop, Activity) = (false, false, "");
        Changed?.Invoke();
        await diagnostics.RefreshAsync();
        Finished?.Invoke(message, good);
    }
}
