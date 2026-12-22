using System.IO.Enumeration;
using System.Text.Json;
using Bench.Core.Data;

namespace Bench.Core.Actions;

/// <param name="Id">Also the localization suffix for its name and explanation.</param>
/// <param name="MinimumAge">Files changed more recently than this are never touched.</param>
public sealed record CleanupTarget(string Id, string Folder, TimeSpan MinimumAge, bool SelectedByDefault);

public sealed record CleanupFile(string Path, long Size);

public sealed record CleanupPreview(CleanupTarget Target, IReadOnlyList<CleanupFile> Files)
{
    public long TotalSize { get; } = Files.Sum(f => f.Size);
}

public sealed record CleanupResult(string ActionId, int Moved, long Bytes, int Skipped);

public sealed record RestoreResult(int Restored, int Skipped);

/// <summary>
/// Moves files into a quarantine folder instead of deleting them. They stay restorable until the
/// retention period ends or the user empties the quarantine.
/// </summary>
public sealed class CleanupService
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        // Following a link could lead outside the target folder; system files are never ours to move.
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
    };

    private readonly BenchDatabase _database;
    private readonly ActionJournal _journal;
    private readonly string _quarantine;

    public CleanupService(BenchDatabase database, ActionJournal journal, string quarantineFolder, IReadOnlyList<CleanupTarget> targets)
    {
        _database = database;
        _journal = journal;
        _quarantine = Path.GetFullPath(quarantineFolder);
        Targets = targets;
    }

    public IReadOnlyList<CleanupTarget> Targets { get; }

    public static IReadOnlyList<CleanupTarget> DefaultTargets()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return
        [
            new("temp", Path.GetTempPath(), TimeSpan.FromDays(7), true),
            new("crashdumps", Path.Combine(local, "CrashDumps"), TimeSpan.FromDays(7), true),
            new("errorreports", Path.Combine(local, "Microsoft", "Windows", "WER"), TimeSpan.FromDays(7), true),
            new("shadercache", Path.Combine(local, "D3DSCache"), TimeSpan.FromDays(30), false),
        ];
    }

    /// <summary>Lists what would be moved. Changes nothing.</summary>
    public IReadOnlyList<CleanupPreview> Preview(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var previews = new List<CleanupPreview>();
        foreach (var target in Targets)
        {
            var files = new List<CleanupFile>();
            if (Directory.Exists(target.Folder))
            {
                var limit = (now - target.MinimumAge).ToUniversalTime();
                var found = new FileSystemEnumerable<CleanupFile>(target.Folder,
                    (ref FileSystemEntry e) => new CleanupFile(e.ToFullPath(), e.Length), Options)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && e.LastWriteTimeUtc < limit && e.CreationTimeUtc < limit,
                    ShouldRecursePredicate = (ref FileSystemEntry e) => !IsInside(_quarantine, e.ToFullPath()),
                };
                foreach (var file in found)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    files.Add(file);
                }
            }

            previews.Add(new CleanupPreview(target, files.OrderByDescending(f => f.Size).ToList()));
        }

        return previews;
    }

    public CleanupResult Execute(IReadOnlyList<CleanupPreview> previews, string title, DateTimeOffset now)
    {
        var payload = JsonSerializer.Serialize(previews.Select(p => p.Target.Id));
        var record = _journal.Begin(ActionKind.Cleanup, title, payload, now, now + Retention);
        var folder = Path.Combine(_quarantine, record.Id);
        Directory.CreateDirectory(folder);

        // The preview may be minutes old, so every condition is checked again on the real files.
        var planned = previews.SelectMany(p => p.Files
                .Where(f => IsInside(p.Target.Folder, f.Path) && IsStillEligible(f.Path, (now - p.Target.MinimumAge).UtcDateTime)))
            .Select((file, i) => (Stored: i.ToString("x8"), File: file)).ToList();
        var skipped = previews.Sum(p => p.Files.Count) - planned.Count;

        // All rows are committed before the first move: if the process dies halfway,
        // every file is either untouched or listed as restorable.
        AddItems(record.Id, planned);
        var failed = new List<string>();
        var moved = 0;
        long bytes = 0;
        foreach (var (stored, file) in planned)
        {
            try
            {
                File.Move(file.Path, Path.Combine(folder, stored));
                moved++;
                bytes += file.Size;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use or protected. Leaving it alone is the correct outcome.
                failed.Add(stored);
            }
        }

        RemoveItems(record.Id, failed);
        skipped += failed.Count;
        _journal.SetState(record.Id, ActionState.Completed, bytes);
        return new CleanupResult(record.Id, moved, bytes, skipped);
    }

    /// <summary>Puts files back where they were. A file that has since been recreated is never overwritten.</summary>
    public RestoreResult Restore(string actionId)
    {
        int skipped = 0, restored = 0;
        var done = new List<string>();
        foreach (var (stored, original) in Items(actionId))
        {
            var source = Path.Combine(_quarantine, actionId, stored);
            try
            {
                var alreadyInPlace = !File.Exists(source) && File.Exists(original);
                if (!alreadyInPlace)
                {
                    if (!File.Exists(source) || File.Exists(original))
                    {
                        skipped++;
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    File.Move(source, original);
                    restored++;
                }

                done.Add(stored);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }

        RemoveItems(actionId, done);
        // Anything that could not go back stays in quarantine and the action stays undoable.
        if (skipped == 0)
        {
            DeleteFolder(actionId);
            _journal.SetState(actionId, ActionState.Undone);
        }

        return new RestoreResult(restored, skipped);
    }

    /// <summary>Bytes currently held in quarantine, i.e. moved but not yet freed.</summary>
    public long QuarantinedBytes() => _database.Query("SELECT COALESCE(SUM(size), 0) FROM quarantine;", r => r.GetInt64(0))[0];

    /// <summary>Permanently deletes one quarantined cleanup and frees its space.</summary>
    public void Purge(string actionId)
    {
        DeleteFolder(actionId);
        _database.Execute("DELETE FROM quarantine WHERE action_id = $a;", ("$a", actionId));
        _journal.SetState(actionId, ActionState.Expired);
    }

    public void PurgeExpired(DateTimeOffset now)
    {
        foreach (var record in _journal.Read(int.MaxValue))
        {
            if (record.Kind != ActionKind.Cleanup) continue;
            // An interrupted cleanup is left Pending. Its files are accounted for, so make it undoable.
            if (record.State == ActionState.Pending)
                _journal.SetState(record.Id, ActionState.Completed, _database.Query("SELECT COALESCE(SUM(size), 0) FROM quarantine WHERE action_id = $a;", r => r.GetInt64(0), ("$a", record.Id))[0]);
            else if (record.State == ActionState.Completed && record.UndoUntil <= now)
                TryPurge(record.Id);
        }
    }

    internal static bool IsInside(string folder, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return (Path.GetFullPath(path) + Path.DirectorySeparatorChar).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsStillEligible(string path, DateTime limitUtc)
    {
        var info = new FileInfo(path);
        return info.Exists
            && (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) == 0
            && info.LastWriteTimeUtc < limitUtc
            && info.CreationTimeUtc < limitUtc;
    }

    private List<(string Stored, string Original)> Items(string actionId) => _database.Query(
        "SELECT stored_name, original_path FROM quarantine WHERE action_id = $a;", r => (r.GetString(0), r.GetString(1)), ("$a", actionId));

    private void AddItems(string actionId, List<(string Stored, CleanupFile File)> items)
    {
        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var (stored, file) in items)
            BenchDatabase.Execute(connection, "INSERT INTO quarantine (action_id, stored_name, original_path, size) VALUES ($a, $s, $p, $z);",
                ("$a", actionId), ("$s", stored), ("$p", file.Path), ("$z", file.Size));
        transaction.Commit();
    }

    private void RemoveItems(string actionId, List<string> storedNames)
    {
        if (storedNames.Count == 0) return;
        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var stored in storedNames)
            BenchDatabase.Execute(connection, "DELETE FROM quarantine WHERE action_id = $a AND stored_name = $s;", ("$a", actionId), ("$s", stored));
        transaction.Commit();
    }

    private void TryPurge(string actionId)
    {
        try
        {
            Purge(actionId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Retried on the next start; the record keeps its state until the space is really freed.
        }
    }

    private void DeleteFolder(string actionId)
    {
        var folder = Path.Combine(_quarantine, actionId);
        if (!Directory.Exists(folder) || !IsInside(_quarantine, folder)) return;
        // Quarantined files keep their attributes, and Windows refuses to delete read-only files.
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
            if (file.IsReadOnly) file.IsReadOnly = false;
        Directory.Delete(folder, recursive: true);
    }
}
