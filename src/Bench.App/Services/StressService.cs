using System.Diagnostics;
using System.IO;
using Bench.App.Infrastructure;
using Bench.Core.Data;
using Bench.Core.Events;
using Bench.Core.Localization;
using Bench.Core.Machine;
using Bench.Core.Stress;

namespace Bench.App.Services;

/// <summary>
/// The one endurance test that can run at a time. It belongs to the program and not to a page, because it takes long
/// and must survive a new window. Its record is saved every few seconds: after a crash that is all that is left of it.
/// </summary>
public sealed class StressService(
    IStressProbe probe, RecordStore<StressResult> store, SemaphoreSlim testGate, FreezeService freezes, ISystemProbe system, IEventSource events, DiagnosticsService diagnostics) : ObservableObject
{
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HeatInterval = TimeSpan.FromSeconds(10);

    /// <summary>Drivers report their errors a moment after they happened.</summary>
    private static readonly TimeSpan EventDelay = TimeSpan.FromSeconds(3);
    private CancellationTokenSource? _stop;
    private int _end;
    private double _heat;

    public bool IsRunning { get; private set => Set(ref field, value); }

    /// <summary>State of the running test, renewed every second.</summary>
    public StressResult? Live { get; private set => Set(ref field, value); }

    /// <summary>What to tell the user, null when the user stopped it, and whether it is good news.</summary>
    public event Action<string?, bool>? Finished;

    public IReadOnlyList<StressResult> Read() => store.Read().Where(r => r.End != StressEnd.Running).ToList();

    public void Delete(string id) => store.Delete(id);

    public void Stop()
    {
        if (IsRunning) End(StressEnd.Stopped);
    }

    /// <returns>The id of the stored result.</returns>
    public async Task<string> RunAsync(int minutes, IReadOnlyList<StressPart> parts, string folder)
    {
        if (IsRunning || !testGate.Wait(0)) throw new InvalidOperationException(Loc.T("perf.testbusy"));
        using var stop = _stop = new CancellationTokenSource();
        using var done = new CancellationTokenSource();
        (_end, _heat) = ((int)StressEnd.Completed, double.NaN);
        var now = DateTimeOffset.Now;
        var result = new StressResult { Id = Guid.NewGuid().ToString("N"), Time = now, LastAlive = now, PlannedMinutes = minutes };
        (Live, IsRunning) = (result, true);
        freezes.Paused = true;
        var watch = Task.CompletedTask;
        string? message = null;
        var good = false;
        try
        {
            Directory.CreateDirectory(folder);
            store.Save(result);
            watch = Task.Run(() => WatchAsync(done.Token));
            var progress = new Progress<StressResult>(r => { if (IsRunning) Live = r; });
            result = await Task.Factory.StartNew(() => Load(result, new StressPlan(TimeSpan.FromMinutes(minutes), parts, folder), progress, stop.Token),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await Task.Delay(EventDelay);
            result = result with { End = (StressEnd)_end, Events = await Task.Run(() => ReadEvents(result.Time)) };
            store.Save(result);
            good = StressAnalyzer.Judge(result) == StressVerdict.Passed;
            // Whoever stopped it knows, unless there is something to say all the same.
            if (result.End != StressEnd.Stopped || StressAnalyzer.Issues(result).Count > 0) message = StressAnalyzer.Headline(result);
            return result.Id;
        }
        catch (Exception)
        {
            store.Delete(result.Id);
            throw;
        }
        finally
        {
            done.Cancel();
            await watch;
            _stop = null;
            freezes.Paused = false;
            testGate.Release();
            (IsRunning, Live) = (false, null);
            await diagnostics.RefreshAsync();
            Finished?.Invoke(message, good);
        }
    }

    private StressResult Load(StressResult result, StressPlan plan, IProgress<StressResult> progress, CancellationToken stop)
    {
        var saved = Stopwatch.StartNew();
        return Take(probe.Run(plan, p =>
        {
            result = Take(p);
            progress.Report(result);
            if (saved.Elapsed < SaveInterval) return;
            store.Save(result);
            saved.Restart();
        }, stop));

        StressResult Take(StressProgress p)
        {
            var heat = Volatile.Read(ref _heat);
            return result with { LastAlive = DateTimeOffset.Now, Parts = p.Parts, SustainedPercent = p.SustainedPercent, MaxTemperature = double.IsNaN(heat) ? null : heat };
        }
    }

    /// <summary>Ends the test when the PC gets too hot or runs on its battery.</summary>
    private async Task WatchAsync(CancellationToken done)
    {
        try
        {
            while (!done.IsCancellationRequested)
            {
                var hardware = system.GetHardware();
                var (celsius, tooHot) = StressAnalyzer.Heat(hardware);
                if (celsius is { } c && !(c <= Volatile.Read(ref _heat))) Volatile.Write(ref _heat, c);
                if (tooHot) End(StressEnd.TooHot);
                else if (hardware.Battery is { OnAcPower: false }) End(StressEnd.PowerLost);
                await Task.Delay(HeatInterval, done);
            }
        }
        catch (OperationCanceledException)
        {
            // The test is over.
        }
        catch (Exception ex)
        {
            Log.Error("The temperature could not be watched", ex);
        }
    }

    /// <summary>The first reason counts.</summary>
    private void End(StressEnd reason)
    {
        Interlocked.CompareExchange(ref _end, (int)reason, (int)StressEnd.Completed);
        _stop?.Cancel();
    }

    private IReadOnlyList<StressEvent> ReadEvents(DateTimeOffset start)
    {
        try
        {
            return IncidentClassifier.Classify(events.ReadIncidentEvents(start))
                .Where(i => i.Time >= start && i.Kind is IncidentKind.DisplayReset or IncidentKind.HardwareError or IncidentKind.DiskError)
                .Select(i => new StressEvent(i.Time, i.Kind, i.Title)).ToList();
        }
        catch (Exception ex)
        {
            Log.Error("The events of the test could not be read", ex);
            return [];
        }
    }
}
