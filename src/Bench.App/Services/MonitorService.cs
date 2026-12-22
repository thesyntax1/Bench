using System.IO;
using Bench.Core.Data;
using Bench.Core.Machine;
using Bench.Core.Processes;
using Microsoft.Data.Sqlite;

namespace Bench.App.Services;

/// <summary>
/// The only recurring work in the product. Samples often while the window is visible and rarely while it is
/// hidden, and stores one averaged reading per minute.
/// </summary>
public sealed class MonitorService(ISystemProbe system, IProcessProbe processes, MetricStore metrics) : IDisposable
{
    public static readonly TimeSpan ActiveInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(15);
    private const int Capacity = 150;

    private readonly Lock _gate = new();
    private readonly Queue<SystemSample> _samples = new(Capacity);
    private readonly ProcessTracker _tracker = new(Environment.ProcessorCount);
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly TaskCompletionSource _firstReading = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _active = true;
    private long _minute;
    private double _cpuSum, _memorySum;
    private int _minuteCount;
    private DateTimeOffset _nextPrune;

    /// <summary>Raised on a background thread after every reading.</summary>
    public event Action? Updated;

    /// <summary>Completes once there is a reading to judge.</summary>
    public Task FirstReading => _firstReading.Task;

    public bool IsActive
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            // Leave the long idle wait immediately, so the window never opens with stale numbers.
            if (value && _wake.CurrentCount == 0) _wake.Release();
        }
    }

    public void Start() => _ = Task.Run(RunAsync);

    public IReadOnlyList<SystemSample> Samples()
    {
        lock (_gate) return _samples.ToArray();
    }

    public IReadOnlyList<ProcessGroup> Groups()
    {
        lock (_gate) return _tracker.Groups;
    }

    public IReadOnlyList<GroupPoint> History(string processName)
    {
        lock (_gate) return _tracker.History(processName);
    }

    /// <summary>Takes one reading. Public so that tests can drive the service without waiting.</summary>
    public void Tick()
    {
        var sample = system.Sample();
        var list = processes.Sample();
        lock (_gate)
        {
            _samples.Enqueue(sample);
            while (_samples.Count > Capacity) _samples.Dequeue();
            _tracker.Update(sample.Time, list);
        }

        Store(sample);
        _firstReading.TrySetResult();
        Updated?.Invoke();
    }

    public void Dispose() => _stop.Cancel();

    private async Task RunAsync()
    {
        system.Sample(); // the first CPU reading has no baseline
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(_active ? ActiveInterval : IdleInterval, _stop.Token).ConfigureAwait(false);
                Tick();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // One failed reading must not end monitoring for the rest of the session.
                Log.Error("Monitor reading failed", ex);
            }
        }
    }

    private void Store(SystemSample sample)
    {
        var minute = sample.Time.ToUnixTimeSeconds() / 60;
        if (_minuteCount > 0 && minute != _minute)
        {
            try
            {
                var time = DateTimeOffset.FromUnixTimeSeconds(_minute * 60);
                metrics.Add(new MetricPoint(time, _cpuSum / _minuteCount, _memorySum / _minuteCount));
                // Due with the first stored minute of a session, so short sessions keep the promised limit too.
                if (time >= _nextPrune)
                {
                    metrics.Prune(time);
                    _nextPrune = time.AddDays(1);
                }
            }
            catch (Exception ex) when (ex is SqliteException or IOException)
            {
                Log.Error("Metric write failed", ex);
            }

            (_cpuSum, _memorySum, _minuteCount) = (0, 0, 0);
        }

        _minute = minute;
        _cpuSum += sample.CpuPercent;
        _memorySum += sample.MemoryPercent;
        _minuteCount++;
    }
}
