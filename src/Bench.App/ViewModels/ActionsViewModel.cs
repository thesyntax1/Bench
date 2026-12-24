using System.Windows.Input;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Actions;
using Bench.Core.Localization;

namespace Bench.App.ViewModels;

public sealed class CleanupRow(CleanupPreview preview, bool selected, Action changed) : ObservableObject
{
    public CleanupPreview Preview { get; } = preview;
    public string Name => Loc.T("cleanup." + Preview.Target.Id);
    public string Why => Loc.T("cleanup." + Preview.Target.Id + ".why");
    public string Size => Preview.Files.Count == 0 ? Loc.T("cleanup.empty") : Format.Bytes(Preview.TotalSize);
    public string Detail => Loc.T("cleanup.detail", Format.Count(Preview.Files.Count), (int)Preview.Target.MinimumAge.TotalDays);
    public string Folder => Preview.Target.Folder;
    public bool HasFiles => Preview.Files.Count > 0;

    public bool IsSelected
    {
        get;
        set { if (Set(ref field, value)) changed(); }
    } = selected;
}

public sealed class JournalRow(ActionRecord record)
{
    public ActionRecord Record { get; } = record;
    public string Title => Record.Describe();
    public string State => Loc.T("action.state." + Record.State);
    public bool CanUndo => Record.CanUndo(DateTimeOffset.Now);
    public bool CanPurge => Record is { Kind: ActionKind.Cleanup, State: ActionState.Completed };
    public string Detail => Format.DateTime(Record.Created)
        + (Record.Bytes > 0 ? " · " + Format.Bytes(Record.Bytes) : "")
        + (CanUndo && Record.UndoUntil is { } until ? " · " + Loc.T("actions.until", Format.DateTime(until)) : "");
}

public sealed class ActionsViewModel : PageViewModel
{
    public ActionsViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Analyze = Command(AnalyzeAsync);
        Clean = Command(CleanAsync, () => Rows.Any(r => r.IsSelected && r.HasFiles));
        EmptyBin = Command(EmptyBinAsync, () => BinBytes > 0);
        Undo = Command<JournalRow>(UndoAsync);
        Purge = Command<JournalRow>(PurgeAsync);
        Reveal = Relay<CleanupRow>(r => AppServices.Open(r.Folder));
    }

    public AsyncCommand Analyze { get; }
    public AsyncCommand Clean { get; }
    public AsyncCommand EmptyBin { get; }
    public AsyncCommand Undo { get; }
    public AsyncCommand Purge { get; }
    public ICommand Reveal { get; }

    public IReadOnlyList<CleanupRow> Rows { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<JournalRow> Journal { get; private set => Set(ref field, value); } = [];
    public string SelectionText { get; private set => Set(ref field, value); } = "";
    public string QuarantineText { get; private set => Set(ref field, value); } = "";
    public string BinText { get; private set => Set(ref field, value); } = "";
    public long BinBytes { get; private set => Set(ref field, value); }

    public override void OnShown()
    {
        ShowJournal();
        Analyze.Execute(null);
    }

    private async Task AnalyzeAsync()
    {
        var previews = await Task.Run(() => Services.Cleanup.Preview(DateTimeOffset.Now));
        var bin = await Task.Run(Services.RecycleBin.Query);
        Rows = previews.Select(p => new CleanupRow(p, p.Target.SelectedByDefault && p.Files.Count > 0, UpdateSelection)).ToList();
        BinBytes = bin.Bytes;
        BinText = bin.Items == 0 ? Loc.T("actions.bin.empty") : Loc.T("actions.bin.detail", Format.Count(bin.Items), Format.Bytes(bin.Bytes));
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var selected = Rows.Where(r => r.IsSelected && r.HasFiles).ToList();
        SelectionText = selected.Count == 0 ? Loc.T("actions.none") : Loc.T("actions.selected", Format.Bytes(selected.Sum(r => r.Preview.TotalSize)));
    }

    private void ShowJournal()
    {
        Journal = Services.Journal.Read().Select(r => new JournalRow(r)).ToList();
        var held = Services.Cleanup.QuarantinedBytes();
        QuarantineText = held > 0 ? Loc.T("actions.quarantine", Format.Bytes(held)) : "";
    }

    private async Task CleanAsync()
    {
        var selected = Rows.Where(r => r.IsSelected && r.HasFiles).ToList();
        var size = Format.Bytes(selected.Sum(r => r.Preview.TotalSize));
        var plan = new ActionPlan(Loc.T("plan.clean.title", size), Loc.T("plan.clean.why"),
            [.. selected.Select(r => Loc.T("plan.clean.item", r.Name, Format.Count(r.Preview.Files.Count), r.Size)), Loc.T("plan.clean.step")],
            [Loc.T("plan.clean.keep.recent"), Loc.T("plan.clean.keep.personal")],
            Loc.T("plan.clean.undo", (int)CleanupService.Retention.TotalDays), true, false, Loc.T("plan.clean.confirm"));
        if (!await Shell.ConfirmAsync(plan)) return;
        var previews = selected.Select(r => r.Preview).ToList();
        var result = await Task.Run(() => Services.Cleanup.Execute(previews, DateTimeOffset.Now));
        Shell.Notify(Loc.T("notice.cleaned", Format.Count(result.Moved), Format.Bytes(result.Bytes), Format.Count(result.Skipped)));
        ShowJournal();
        await AnalyzeAsync();
    }

    private async Task EmptyBinAsync()
    {
        var plan = new ActionPlan(Loc.T("plan.bin.title"), Loc.T("plan.bin.why", Format.Bytes(BinBytes)), [Loc.T("plan.bin.step")],
            [Loc.T("plan.bin.keep")], Loc.T("plan.bin.undo"), false, false, Loc.T("plan.bin.confirm"));
        if (!await Shell.ConfirmAsync(plan)) return;
        var bytes = BinBytes;
        await Task.Run(() =>
        {
            var record = Services.Journal.Run(ActionKind.RecycleBinEmptied, "", "", Services.RecycleBin.Empty);
            Services.Journal.SetState(record.Id, ActionState.Completed, bytes);
        });
        Shell.Notify(Loc.T("notice.bin", Format.Bytes(bytes)));
        ShowJournal();
        await AnalyzeAsync();
    }

    private async Task UndoAsync(JournalRow row)
    {
        var record = row.Record;
        if (record.Kind == ActionKind.Cleanup)
        {
            var result = await Task.Run(() => Services.Cleanup.Restore(record.Id));
            Shell.Notify(Loc.T(result.Skipped == 0 ? "notice.restored" : "notice.restored.partial", Format.Count(result.Restored), Format.Count(result.Skipped)),
                result.Skipped == 0 ? NoticeKind.Success : NoticeKind.Error);
        }
        else if (record.Kind == ActionKind.DriverChanged)
        {
            await Services.Updates.UndoDriverAsync(record);
        }
        else
        {
            var enable = record.Kind == ActionKind.StartupDisabled;
            await Task.Run(() =>
            {
                Services.Startup.SetEnabled(record.Payload, enable);
                Services.Journal.SetState(record.Id, ActionState.Undone);
            });
            Shell.Notify(Loc.T("notice.undone"));
            await Services.Diagnostics.RefreshAsync();
        }

        ShowJournal();
        await AnalyzeAsync();
    }

    private async Task PurgeAsync(JournalRow row)
    {
        var plan = new ActionPlan(Loc.T("plan.purge.title"), Loc.T("plan.purge.why", Format.Bytes(row.Record.Bytes)), [Loc.T("plan.purge.step")],
            [Loc.T("plan.purge.keep")], Loc.T("plan.purge.undo"), false, false, Loc.T("plan.purge.confirm"));
        if (!await Shell.ConfirmAsync(plan)) return;
        await Task.Run(() => Services.Cleanup.Purge(row.Record.Id));
        Shell.Notify(Loc.T("notice.purged", Format.Bytes(row.Record.Bytes)));
        ShowJournal();
    }
}
