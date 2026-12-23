using System.Text.Json;
using System.Text.Json.Serialization;
using Bench.Core.Events;

namespace Bench.Core.Data;

public sealed record MetricPoint(DateTimeOffset Time, double CpuPercent, double MemoryPercent);

/// <summary>One averaged CPU and memory reading per minute, kept for a limited time.</summary>
public sealed class MetricStore(BenchDatabase database)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    public void Add(MetricPoint point) => database.Execute(
        "INSERT INTO metrics (minute, cpu, memory) VALUES ($m, $c, $r) ON CONFLICT(minute) DO UPDATE SET cpu = $c, memory = $r;",
        ("$m", point.Time.ToUnixTimeSeconds() / 60), ("$c", point.CpuPercent), ("$r", point.MemoryPercent));

    public IReadOnlyList<MetricPoint> Read(DateTimeOffset since) => database.Query(
        "SELECT minute, cpu, memory FROM metrics WHERE minute >= $m ORDER BY minute;",
        r => new MetricPoint(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0) * 60), r.GetDouble(1), r.GetDouble(2)),
        ("$m", since.ToUnixTimeSeconds() / 60));

    public void Prune(DateTimeOffset now) => database.Execute(
        "DELETE FROM metrics WHERE minute < $m;", ("$m", (now - Retention).ToUnixTimeSeconds() / 60));
}

/// <summary>
/// Remembers boot durations. Windows only shows them to administrators, so keeping a copy lets later
/// non-elevated sessions still see the trend.
/// </summary>
public sealed class BootStore(BenchDatabase database)
{
    public void Merge(IEnumerable<BootRecord> boots)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var b in boots)
            BenchDatabase.Execute(connection, "INSERT OR IGNORE INTO boots (time, total_ms, main_ms, post_ms) VALUES ($t, $a, $b, $c);",
                ("$t", b.Time.ToUnixTimeSeconds()), ("$a", b.TotalMs), ("$b", b.MainPathMs), ("$c", b.PostBootMs));
        transaction.Commit();
    }

    public IReadOnlyList<BootRecord> Read(int count = 30) => database.Query(
        "SELECT time, total_ms, main_ms, post_ms FROM boots ORDER BY time DESC LIMIT $n;",
        r => new BootRecord(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)), r.GetDouble(1), r.GetDouble(2), r.GetDouble(3)),
        ("$n", count));
}

public sealed class SettingsStore(BenchDatabase database)
{
    public string? Get(string key) =>
        database.Query("SELECT value FROM settings WHERE key = $k;", r => r.GetString(0), ("$k", key)).FirstOrDefault();

    public void Set(string key, string value) => database.Execute(
        "INSERT INTO settings (key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v;", ("$k", key), ("$v", value));
}

/// <summary>Something measured once and looked up as a whole later.</summary>
public interface IRecord
{
    string Id { get; }
    DateTimeOffset Time { get; }
}

/// <summary>Keeps records of one kind as JSON. Records that a later version can no longer read are skipped.</summary>
public sealed class RecordStore<T>(BenchDatabase database, string kind) where T : class, IRecord
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public void Save(T record) => database.Execute(
        "INSERT INTO records (id, kind, time, payload) VALUES ($i, $k, $t, $p) ON CONFLICT(id) DO UPDATE SET payload = $p;",
        ("$i", record.Id), ("$k", kind), ("$t", record.Time.ToUnixTimeMilliseconds()), ("$p", JsonSerializer.Serialize(record, Options)));

    /// <summary>Newest first.</summary>
    public IReadOnlyList<T> Read(int count = 200) => database.Query(
        "SELECT payload FROM records WHERE kind = $k ORDER BY time DESC LIMIT $n;", r => Parse(r.GetString(0)), ("$k", kind), ("$n", count))
        .OfType<T>().ToList();

    public void Delete(string id) => database.Execute("DELETE FROM records WHERE id = $i AND kind = $k;", ("$i", id), ("$k", kind));

    public void Prune(DateTimeOffset before) => database.Execute(
        "DELETE FROM records WHERE kind = $k AND time < $t;", ("$k", kind), ("$t", before.ToUnixTimeMilliseconds()));

    private static T? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
