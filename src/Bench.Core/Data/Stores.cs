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
