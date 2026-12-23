using Bench.Core.Data;
using Microsoft.Data.Sqlite;

namespace Bench.Core.Changes;

/// <summary>
/// Compares what is installed now with what was installed at the previous check and keeps the differences.
/// Only this PC's own database is used.
/// </summary>
public sealed class ChangeTracker(BenchDatabase database, IInventoryProbe probe)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    private readonly Lock _gate = new();

    public void Check(DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (var kind in Enum.GetValues<InventoryKind>())
                if (probe.Read(kind) is { } items)
                    Store(kind, items.DistinctBy(i => i.Id, StringComparer.OrdinalIgnoreCase).ToList(), now);
            database.Execute("DELETE FROM changes WHERE until < $t;", ("$t", (now - Retention).ToUnixTimeSeconds()));
        }
    }

    public IReadOnlyList<SystemChange> Read(DateTimeOffset since) => database.Query(
        "SELECT kind, type, name, old_version, new_version, since, until, location FROM changes WHERE until >= $t ORDER BY until DESC, id;",
        r => new SystemChange(
            Enum.Parse<InventoryKind>(r.GetString(0)), Enum.Parse<ChangeType>(r.GetString(1)), r.GetString(2), r.GetString(3), r.GetString(4),
            new TimeWindow(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(5)), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(6))),
            r.IsDBNull(7) ? null : r.GetString(7)),
        ("$t", since.ToUnixTimeSeconds()));

    private void Store(InventoryKind kind, List<InventoryItem> items, DateTimeOffset now)
    {
        var name = kind.ToString();
        var last = database.Query("SELECT time FROM inventory_checks WHERE kind = $k;", r => DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)), ("$k", name));
        var changes = last.Count == 0
            ? InventoryComparer.FirstRun(items, now)
            : InventoryComparer.Compare(Previous(kind), items, last[0], now);

        // The new list and the differences are written together: neither may exist without the other.
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        if (last.Count == 0 || changes.Count > 0 || Previous(kind).Count != items.Count) Replace(connection, name, items);
        foreach (var c in changes)
            BenchDatabase.Execute(connection,
                "INSERT INTO changes (kind, type, name, old_version, new_version, since, until, location) VALUES ($k, $t, $n, $o, $v, $s, $u, $l);",
                ("$k", name), ("$t", c.Type.ToString()), ("$n", c.Name), ("$o", c.OldVersion), ("$v", c.NewVersion),
                ("$s", c.When.From.ToUnixTimeSeconds()), ("$u", c.When.To.ToUnixTimeSeconds()), ("$l", c.Location));
        BenchDatabase.Execute(connection, "INSERT INTO inventory_checks (kind, time) VALUES ($k, $t) ON CONFLICT(kind) DO UPDATE SET time = $t;",
            ("$k", name), ("$t", now.ToUnixTimeSeconds()));
        transaction.Commit();
    }

    private static void Replace(SqliteConnection connection, string kind, List<InventoryItem> items)
    {
        BenchDatabase.Execute(connection, "DELETE FROM inventory WHERE kind = $k;", ("$k", kind));
        foreach (var i in items)
            BenchDatabase.Execute(connection, "INSERT INTO inventory (kind, id, name, version, location) VALUES ($k, $i, $n, $v, $l);",
                ("$k", kind), ("$i", i.Id), ("$n", i.Name), ("$v", i.Version), ("$l", i.Location));
    }

    private List<InventoryItem> Previous(InventoryKind kind) => database.Query("SELECT id, name, version, location FROM inventory WHERE kind = $k;",
        r => new InventoryItem(kind, r.GetString(0), r.GetString(1), r.GetString(2), null, r.IsDBNull(3) ? null : r.GetString(3)), ("$k", kind.ToString()));
}
