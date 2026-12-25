using Bench.Core.Actions;
using Bench.Core.Data;
using Bench.Core.Localization;

namespace Bench.Core.Tests;

public sealed class CleanupTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly DateTime Old = Now.UtcDateTime.AddDays(-30);

    private readonly TempFolder _folder = new();
    private readonly ActionJournal _journal;
    private readonly CleanupService _cleanup;

    public CleanupTests()
    {
        var database = new BenchDatabase(Path.Combine(_folder.Path, "data", "bench.db"));
        _journal = new ActionJournal(database);
        _cleanup = new CleanupService(database, _journal, Path.Combine(_folder.Path, "data", "Quarantine"),
            [new CleanupTarget("temp", Path.Combine(_folder.Path, "temp"), TimeSpan.FromDays(7), true)]);
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void A_repair_cut_off_by_a_crash_is_marked_failed_but_a_cleanup_is_left_to_the_cleanup()
    {
        var repair = _journal.Begin(ActionKind.WindowsRepaired, "Windows", "", Now);
        var cleanup = _journal.Begin(ActionKind.Cleanup, "temp", "", Now);
        Assert.Equal(1, _journal.MarkInterrupted());
        Assert.Equal(ActionState.Failed, _journal.Find(repair.Id)!.State);
        Assert.Equal(ActionState.Pending, _journal.Find(cleanup.Id)!.State);
    }

    [Fact]
    public void Preview_changes_nothing_and_skips_recent_files()
    {
        var old = _folder.File("temp/old.tmp", 50, Old);
        var recent = _folder.File("temp/recent.tmp");
        var preview = Assert.Single(_cleanup.Preview(Now));
        Assert.Equal(50, preview.TotalSize);
        Assert.Equal(old, Assert.Single(preview.Files).Path);
        Assert.True(File.Exists(old) && File.Exists(recent));
        Assert.Empty(_journal.Read());
    }

    [Fact]
    public void Cleaned_files_can_be_put_back_exactly()
    {
        var path = _folder.File("temp/sub/old.tmp", 0, Old);
        File.WriteAllText(path, "content");
        File.SetLastWriteTimeUtc(path, Old);

        var result = _cleanup.Execute(_cleanup.Preview(Now), Now);
        Assert.Equal((1, 0), (result.Moved, result.Skipped));
        Assert.False(File.Exists(path));
        Assert.Equal(7, _cleanup.QuarantinedBytes());
        Assert.True(_journal.Find(result.ActionId)!.CanUndo(Now));

        Assert.Equal(new RestoreResult(1, 0), _cleanup.Restore(result.ActionId));
        Assert.Equal("content", File.ReadAllText(path));
        Assert.Equal(ActionState.Undone, _journal.Find(result.ActionId)!.State);
        Assert.Equal(0, _cleanup.QuarantinedBytes());
    }

    [Fact]
    public void Restore_never_overwrites_a_newer_file_and_stays_undoable()
    {
        var path = _folder.File("temp/old.tmp", 5, Old);
        var action = _cleanup.Execute(_cleanup.Preview(Now), Now).ActionId;
        File.WriteAllText(path, "newer");

        Assert.Equal(new RestoreResult(0, 1), _cleanup.Restore(action));
        Assert.Equal("newer", File.ReadAllText(path));
        Assert.True(_journal.Find(action)!.CanUndo(Now));

        File.Delete(path);
        Assert.Equal(new RestoreResult(1, 0), _cleanup.Restore(action));
        Assert.Equal(5, new FileInfo(path).Length);
    }

    [Fact]
    public void File_changed_after_the_preview_is_left_alone()
    {
        var path = _folder.File("temp/old.tmp", 5, Old);
        var preview = _cleanup.Preview(Now);
        File.WriteAllText(path, "in use again");
        Assert.Equal(1, _cleanup.Execute(preview, Now).Skipped);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Paths_outside_the_target_are_refused()
    {
        var outside = _folder.File("documents/thesis.docx", 5, Old);
        var forged = new CleanupPreview(_cleanup.Targets[0], [new CleanupFile(outside, 5), new CleanupFile(Path.Combine(_folder.Path, "temp", "..", "documents", "thesis.docx"), 5)]);
        Assert.Equal(2, _cleanup.Execute([forged], Now).Skipped);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Quarantine_is_emptied_only_after_the_promised_time()
    {
        _folder.File("temp/old.tmp", 5, Old);
        var action = _cleanup.Execute(_cleanup.Preview(Now), Now).ActionId;
        _cleanup.PurgeExpired(Now + CleanupService.Retention - TimeSpan.FromHours(1));
        Assert.Equal(5, _cleanup.QuarantinedBytes());
        _cleanup.PurgeExpired(Now + CleanupService.Retention + TimeSpan.FromHours(1));
        Assert.Equal(0, _cleanup.QuarantinedBytes());
        Assert.Equal(ActionState.Expired, _journal.Find(action)!.State);
        Assert.False(_journal.Find(action)!.CanUndo(Now));
    }

    [Fact]
    public void Failed_change_is_recorded_as_failed()
    {
        Assert.Throws<InvalidOperationException>(() => _journal.Run(ActionKind.DnsFlushed, "test", "", () => throw new InvalidOperationException()));
        Assert.Equal(ActionState.Failed, Assert.Single(_journal.Read()).State);
    }

    [Fact]
    public void History_follows_the_current_language()
    {
        _journal.Run(ActionKind.ProcessEnded, "Editor", "editor", () => { });
        var cleanup = _journal.Begin(ActionKind.Cleanup, "", "[\"temp\",\"crashdumps\"]", Now);
        var ended = _journal.Read().Single(r => r.Kind == ActionKind.ProcessEnded);

        Loc.Use("tr");
        Assert.Equal("Editor sonlandırıldı", ended.Describe());
        Assert.Equal("Temizlendi: Geçici dosyalar, Çökme dökümleri", cleanup.Describe());
        Loc.Use("en");
        Assert.Equal("Editor ended", ended.Describe());
    }
}
