using System.IO;
using Bench.Core.Data;
using Bench.Core.Performance;

namespace Bench.App.Services;

/// <summary>Runs the speed test, one at a time, and keeps its results.</summary>
public sealed class PerformanceService(IPerformanceProbe probe, RecordStore<PerformanceResult> store, FreezeService freezes)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IReadOnlyList<PerformanceResult> Read() => store.Read();

    public void Delete(string id) => store.Delete(id);

    public async Task<PerformanceResult> RunAsync(string folder, IProgress<PerformanceStage> progress, CancellationToken cancel)
    {
        await _gate.WaitAsync(cancel);
        freezes.Paused = true;
        try
        {
            Directory.CreateDirectory(folder);
            return await Task.Factory.StartNew(() =>
            {
                var result = probe.Run(folder, progress, cancel);
                store.Save(result);
                return result;
            }, cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        finally
        {
            freezes.Paused = false;
            _gate.Release();
        }
    }
}
