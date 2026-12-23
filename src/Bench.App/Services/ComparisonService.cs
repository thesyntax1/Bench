using Bench.Core.Actions;
using Bench.Core.Comparison;
using Bench.Core.Data;
using Bench.Core.Performance;

namespace Bench.App.Services;

/// <summary>Takes the state of the PC before and after a piece of work.</summary>
public sealed class ComparisonService(
    RecordStore<ComparisonCase> store, DiagnosticsService diagnostics, MonitorService monitor, PerformanceService performance, ActionJournal journal)
{
    private static readonly TimeSpan Observation = TimeSpan.FromSeconds(12);

    public IReadOnlyList<ComparisonCase> Read() => store.Read();

    public void Save(ComparisonCase item) => store.Save(item);

    public void Delete(string id) => store.Delete(id);

    public async Task<ComparisonCase> StartAsync(string title, string? testFolder, IProgress<PerformanceStage> progress, CancellationToken cancel)
    {
        var before = await SnapshotAsync(testFolder, progress, cancel);
        var item = new ComparisonCase(Guid.NewGuid().ToString("N"), before.Time, title, before, null, [], "");
        store.Save(item);
        return item;
    }

    /// <summary>Measures the same things again and adds what happened in between.</summary>
    public async Task<ComparisonCase> FinishAsync(ComparisonCase item, string? testFolder, IProgress<PerformanceStage> progress, CancellationToken cancel)
    {
        var after = await SnapshotAsync(testFolder, progress, cancel);
        var work = journal.Read().Where(a => a.State is ActionState.Completed && a.Created >= item.Before.Time && a.Created <= after.Time)
            .Select(a => new WorkItem(a.Created, a.Describe(), ByBench: true))
            .Concat((diagnostics.Facts?.Changes ?? []).Where(c => c.When.From >= item.Before.Time && c.When.To <= after.Time)
                .Select(c => new WorkItem(c.When.To, c.Describe(), ByBench: false)))
            .OrderBy(w => w.Time).ToList();
        var done = item with { After = after, Work = work };
        store.Save(done);
        return done;
    }

    private async Task<MachineSnapshot> SnapshotAsync(string? testFolder, IProgress<PerformanceStage> progress, CancellationToken cancel)
    {
        await diagnostics.RefreshAsync();
        // Gathering the facts is work itself, so the load is observed afterwards.
        var start = DateTimeOffset.Now;
        await Task.Delay(Observation, cancel);
        var samples = monitor.Samples().Where(s => s.Time > start).ToList();
        if (samples.Count == 0) samples = monitor.Samples().TakeLast(1).ToList();
        var facts = diagnostics.Facts!;
        var boot = facts.Boots.MaxBy(b => b.Time);
        var snapshot = new MachineSnapshot
        {
            Time = DateTimeOffset.Now,
            Drives = facts.Volumes.Select(v => new DriveState(v.Root.TrimEnd('\\'), v.FreeBytes, v.TotalBytes)).ToList(),
            CpuPercent = samples.Select(s => s.CpuPercent).DefaultIfEmpty(0).Average(),
            MemoryPercent = samples.Select(s => s.MemoryPercent).DefaultIfEmpty(0).Average(),
            Programs = monitor.Groups().Count,
            StartupPrograms = facts.Startup.Count(s => s.IsEnabled && s.TargetExists),
            BootTime = boot?.Time,
            BootMs = boot?.TotalMs,
            Findings = diagnostics.Evaluate().Select(f => new KnownFinding(f.Id, f.Severity, f.Title)).ToList(),
        };
        return testFolder is null ? snapshot : snapshot with { Performance = await performance.RunAsync(testFolder, progress, cancel) };
    }
}
