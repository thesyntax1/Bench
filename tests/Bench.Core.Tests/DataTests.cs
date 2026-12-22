using Bench.Core.Data;
using Bench.Core.Events;

namespace Bench.Core.Tests;

public sealed class DataTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private BenchDatabase Open() => new(Path.Combine(_folder.Path, "bench.db"));

    [Fact]
    public void Settings_survive_reopening()
    {
        new SettingsStore(Open()).Set("theme", "dark");
        new SettingsStore(Open()).Set("theme", "light");
        Assert.Equal("light", new SettingsStore(Open()).Get("theme"));
        Assert.Null(new SettingsStore(Open()).Get("missing"));
    }

    [Fact]
    public void Old_metrics_are_pruned()
    {
        var store = new MetricStore(Open());
        store.Add(new(Now.AddDays(-31), 1, 1));
        store.Add(new(Now, 2, 2));
        store.Prune(Now);
        Assert.Equal(2, Assert.Single(store.Read(DateTimeOffset.UnixEpoch)).CpuPercent);
    }

    [Fact]
    public void Boots_are_not_duplicated()
    {
        var store = new BootStore(Open());
        BootRecord[] boots = [new(Now, 20000, 1, 1), new(Now.AddDays(-1), 21000, 1, 1)];
        store.Merge(boots);
        store.Merge(boots);
        Assert.Equal([20000d, 21000d], store.Read().Select(b => b.TotalMs));
    }
}
