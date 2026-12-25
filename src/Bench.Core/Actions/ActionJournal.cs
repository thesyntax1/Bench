using Bench.Core.Data;
using Microsoft.Data.Sqlite;

namespace Bench.Core.Actions;

/// <summary>
/// Durable record of every change the product makes. An entry is written before the change starts,
/// so an interrupted operation is still visible and recoverable afterwards.
/// </summary>
public sealed class ActionJournal(BenchDatabase database)
{
    private const string Columns = "id, kind, created, subject, state, payload, bytes, undo_until";

    public ActionRecord Begin(ActionKind kind, string subject, string payload, DateTimeOffset now, DateTimeOffset? undoUntil = null)
    {
        var record = new ActionRecord(Guid.NewGuid().ToString("N"), kind, now, subject, ActionState.Pending, payload, 0, undoUntil);
        database.Execute($"INSERT INTO actions ({Columns}) VALUES ($id, $kind, $created, $subject, $state, $payload, 0, $undo);",
            ("$id", record.Id), ("$kind", kind.ToString()), ("$created", now.ToUnixTimeMilliseconds()), ("$subject", subject),
            ("$state", record.State.ToString()), ("$payload", payload), ("$undo", undoUntil?.ToUnixTimeMilliseconds()));
        return record;
    }

    public void SetState(string id, ActionState state, long? bytes = null) => database.Execute(
        "UPDATE actions SET state = $s, bytes = COALESCE($b, bytes) WHERE id = $id;", ("$s", state.ToString()), ("$b", bytes), ("$id", id));

    /// <summary>
    /// Called once at start-up, when no change can still be running: an entry left Pending was cut off by a
    /// crash or a power cut. Cleanups are handled by the cleanup service because their files are still accounted for.
    /// </summary>
    public int MarkInterrupted()
    {
        var interrupted = Read(int.MaxValue).Where(r => r.State == ActionState.Pending && r.Kind != ActionKind.Cleanup).ToList();
        foreach (var record in interrupted) SetState(record.Id, ActionState.Failed);
        return interrupted.Count;
    }

    public IReadOnlyList<ActionRecord> Read(int limit = 200) =>
        database.Query($"SELECT {Columns} FROM actions ORDER BY created DESC LIMIT $n;", Map, ("$n", limit));

    public ActionRecord? Find(string id) =>
        database.Query($"SELECT {Columns} FROM actions WHERE id = $id;", Map, ("$id", id)).FirstOrDefault();

    public ActionRecord Run(ActionKind kind, string subject, string payload, Action change)
    {
        var record = Begin(kind, subject, payload, DateTimeOffset.Now);
        try
        {
            change();
        }
        catch
        {
            SetState(record.Id, ActionState.Failed);
            throw;
        }

        SetState(record.Id, ActionState.Completed);
        return record with { State = ActionState.Completed };
    }

    private static ActionRecord Map(SqliteDataReader r) => new(
        r.GetString(0),
        Enum.Parse<ActionKind>(r.GetString(1)),
        DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)),
        r.GetString(3),
        Enum.Parse<ActionState>(r.GetString(4)),
        r.GetString(5),
        r.GetInt64(6),
        r.IsDBNull(7) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(7)));
}
