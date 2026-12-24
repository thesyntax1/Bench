using Bench.Core.Data;
using Bench.Core.Events;
using Bench.Core.Freezes;
using Bench.Core.Machine;
using Bench.Core.Processes;

namespace Bench.App.Services;

/// <summary>Watches every reading for freezes and explains them from the minutes before.</summary>
public sealed class FreezeService(IActivityProbe activity, IEventSource events, RecordStore<FreezeRecord> store, AppSettings settings)
{
    private readonly Lock _gate = new();
    private MomentRecorder _recorder = new();
    private FreezeDetector _detector = new();
    private volatile bool _enabled = settings.WatchFreezes;
    private volatile bool _paused;
    private DateTimeOffset _pauseEnd;

    /// <summary>Raised on a background thread.</summary>
    public event Action? Changed;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            settings.WatchFreezes = value;
            _enabled = value;
            Forget();
        }
    }

    /// <summary>Set while Bench itself loads the PC on purpose.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            if (!value) _pauseEnd = DateTimeOffset.Now;
            Forget();
        }
    }

    /// <summary>Readings up to here come from the load that Bench itself had made.</summary>
    public DateTimeOffset LoadedUntil => _paused ? DateTimeOffset.MaxValue : _pauseEnd;

    public IReadOnlyList<FreezeRecord> Read() => store.Read();

    public void Delete(string id) => store.Delete(id);

    /// <summary>Called by the monitor after each reading.</summary>
    public void Add(SystemSample sample, IReadOnlyList<ProcessGroup> groups, TimeSpan expected)
    {
        if (!_enabled || _paused) return;
        var reading = activity.Read();
        lock (_gate)
        {
            if (_recorder.Add(sample, reading, groups, expected) is not { } moment || _detector.Add(moment) is not { } freeze) return;
            var moments = _recorder.Since(freeze.Start - FreezeAnalyzer.LeadIn);
            // Reading the Windows log must not delay the next measurement.
            _ = Task.Run(() => Save(freeze.Trigger, freeze.Seconds, moments));
        }
    }

    /// <summary>Explains the last two minutes because the user noticed a freeze. Null when nothing has been recorded yet.</summary>
    public async Task<FreezeRecord?> ReportAsync()
    {
        IReadOnlyList<Moment> moments;
        var now = DateTimeOffset.Now;
        lock (_gate) moments = _recorder.Since(now - FreezeAnalyzer.UserWindow);
        if (moments.Count == 0) return null;
        return await Task.Run(() =>
        {
            // The same freeze may have been noticed already. The user's report covers it and replaces it.
            foreach (var known in store.Read(5).Where(r => r.Trigger != FreezeTrigger.User && now - r.Time < FreezeAnalyzer.UserWindow)) store.Delete(known.Id);
            return Save(FreezeTrigger.User, 0, moments);
        });
    }

    private FreezeRecord? Save(FreezeTrigger trigger, double seconds, IReadOnlyList<Moment> moments)
    {
        try
        {
            var record = FreezeAnalyzer.Analyze(trigger, seconds, DateTimeOffset.Now, moments, Incidents(moments), Environment.ProcessorCount);
            store.Save(record);
            store.Prune(record.Time - FreezeRecord.Retention);
            Changed?.Invoke();
            return record;
        }
        catch (Exception ex) when (trigger != FreezeTrigger.User)
        {
            Log.Error("A freeze could not be recorded", ex);
            return null;
        }
    }

    private IReadOnlyList<Incident> Incidents(IReadOnlyList<Moment> moments)
    {
        try
        {
            return IncidentClassifier.Classify(events.ReadIncidentEvents(moments[0].Time.AddMinutes(-2)));
        }
        catch (Exception ex)
        {
            // The recorded load still explains most freezes.
            Log.Error("The Windows log could not be read", ex);
            return [];
        }
    }

    private void Forget()
    {
        lock (_gate) (_recorder, _detector) = (new MomentRecorder(), new FreezeDetector());
    }
}
