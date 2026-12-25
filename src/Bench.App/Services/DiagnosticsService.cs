using Bench.Core.Changes;
using Bench.Core.Crashes;
using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Events;
using Bench.Core.Freezes;
using Bench.Core.Machine;
using Bench.Core.Performance;
using Bench.Core.Processes;
using Bench.Core.Repair;
using Bench.Core.Security;
using Bench.Core.Startup;
using Bench.Core.Stress;
using Bench.Core.Updates;

namespace Bench.App.Services;

/// <summary>Slow facts gathered once per refresh. Live figures come from <see cref="MonitorService"/>.</summary>
public sealed record MachineFacts(
    SystemInfo System,
    IReadOnlyList<VolumeInfo> Volumes,
    HardwareSnapshot Hardware,
    IReadOnlyList<StartupEntry> Startup,
    BootPerformance Performance,
    IReadOnlyList<BootRecord> Boots,
    IReadOnlyList<Incident>? Incidents,
    DateTimeOffset? IncidentsSince,
    IReadOnlyList<SystemChange> Changes,
    IReadOnlyDictionary<string, RepairRecord> Repairs,
    IReadOnlyList<FreezeRecord> Freezes,
    IReadOnlyList<PerformanceResult> Performances,
    IReadOnlyList<StressResult> Stresses,
    IReadOnlyList<CrashDump> Dumps,
    IReadOnlyList<SecurityCheck> Security,
    WindowsUpdateState WindowsUpdate,
    IReadOnlyList<UpdateIssue> UpdateIssues,
    DateTimeOffset Taken);

public sealed class DiagnosticsService(
    ISystemProbe system, IStartupStore startup, IEventSource events, BootStore boots, ChangeTracker changes, RepairHistory repairs,
    FreezeService freezes, PerformanceService performances, RecordStore<StressResult> stresses, DumpService dumps, ISecurityProbe security, IWindowsUpdateProbe windowsUpdate, MonitorService monitor)
{
    public static readonly TimeSpan IncidentWindow = TimeSpan.FromDays(30);
    private static readonly TimeSpan FirstReadingLimit = TimeSpan.FromSeconds(5);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MachineFacts? Facts { get; private set; }

    /// <summary>Raised on the calling thread's context after a refresh.</summary>
    public event Action? Refreshed;

    public async Task RefreshAsync()
    {
        await _gate.WaitAsync();
        try
        {
            Facts = await Task.Run(Gather);
            // Without a reading the rules would report apps as unmeasured that are plainly running.
            await Task.WhenAny(monitor.FirstReading, Task.Delay(FirstReadingLimit));
        }
        finally
        {
            _gate.Release();
        }

        Refreshed?.Invoke();
    }

    public IReadOnlyList<StartupItem> StartupItems() => Facts is { } facts
        ? StartupImpactAnalyzer.Analyze(facts.Startup, monitor.Groups(), facts.Performance.Delays)
        : [];

    public IReadOnlyList<ProcessInsight> Explain(ProcessGroup group) =>
        ProcessInsights.Explain(group, monitor.History(group.Name), monitor.Samples().LastOrDefault()?.MemoryTotal ?? 0);

    public IReadOnlyList<Finding> Evaluate()
    {
        if (Facts is not { } facts) return [];
        return DiagnosticEngine.Evaluate(new DiagnosticInput
        {
            Now = DateTimeOffset.Now,
            System = facts.System,
            RecentSamples = monitor.Samples().Where(s => s.Time > freezes.LoadedUntil).ToList(),
            Volumes = facts.Volumes,
            Hardware = facts.Hardware,
            Startup = StartupItems(),
            Boots = facts.Boots,
            Incidents = facts.Incidents,
            IncidentsSince = facts.IncidentsSince,
            Changes = facts.Changes,
            Repairs = facts.Repairs,
            Freezes = facts.Freezes,
            Performances = facts.Performances,
            Stresses = facts.Stresses,
            Dumps = facts.Dumps,
            Security = facts.Security,
            UpdateIssues = facts.UpdateIssues,
            Processes = monitor.Groups().Select(g => (g, Explain(g))).ToList(),
        });
    }

    private MachineFacts Gather()
    {
        // One unreadable source must not hide the others, so each is read on its own.
        var performance = Try(events.ReadBootPerformance, BootPerformance.Unavailable);
        var (incidents, since) = Try<(IReadOnlyList<Incident>?, DateTimeOffset?)>(ReadIncidents, (null, null));
        var volumes = Try(system.GetVolumes, []);
        var hardware = Try(system.GetHardware, HardwareSnapshot.Unavailable);
        var now = DateTimeOffset.Now;
        var updates = Try(windowsUpdate.Read, new WindowsUpdateState());
        var info = Try(system.GetSystemInfo, new SystemInfo("", "", "", "", 0, 0, DateTimeOffset.Now, false));
        return new MachineFacts(info, volumes, hardware,
            Try(startup.Read, []), performance, Try(() => ReadBoots(performance), []), incidents, since,
            Try(ReadChanges, []), Try(() => ReadRepairs(volumes), new Dictionary<string, RepairRecord>()),
            Try(freezes.Read, []), Try(performances.Read, []), Try(() => ReadStresses(info.BootTime, incidents, now), []), Try(dumps.Read, []),
            Try(() => SecurityAudit.Evaluate(security.Read(), hardware.Battery is not null, now), []), updates, WindowsUpdateAudit.Evaluate(updates, now), now);
    }

    private IReadOnlyList<BootRecord> ReadBoots(BootPerformance performance)
    {
        if (performance.Boots is { Count: > 0 } recorded) boots.Merge(recorded);
        return boots.Read();
    }

    private static T Try<T>(Func<T> read, T unavailable)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            Log.Error("A source could not be read", ex);
            return unavailable;
        }
    }

    /// <summary>Also runs on its own while the program sits in the tray, so a change is dated to the hour.</summary>
    public void CheckForChanges() => Try(() =>
    {
        changes.Check(DateTimeOffset.Now);
        return true;
    }, false);

    /// <summary>Results of drives that are not connected now are left out.</summary>
    private Dictionary<string, RepairRecord> ReadRepairs(IReadOnlyList<VolumeInfo> volumes) =>
        volumes.Select(v => v.Root.TrimEnd('\\')).Prepend("").Distinct()
            .Select(v => (Volume: v, Record: repairs.Read(v))).Where(r => r.Record is not null).ToDictionary(r => r.Volume, r => r.Record!);

    /// <summary>A test that never came to its end is judged by what Windows wrote down when it started again.</summary>
    private IReadOnlyList<StressResult> ReadStresses(DateTimeOffset bootTime, IReadOnlyList<Incident>? incidents, DateTimeOffset now)
    {
        // Without the log a crash could not be told from a restart.
        if (incidents is not null)
            foreach (var open in stresses.Read().Where(r => r.End == StressEnd.Running))
                if (StressAnalyzer.Settle(open, bootTime, incidents, now) is { } settled) stresses.Save(settled);
        return stresses.Read().Where(r => r.End != StressEnd.Running).ToList();
    }

    private IReadOnlyList<SystemChange> ReadChanges()
    {
        CheckForChanges();
        return changes.Read(DateTimeOffset.Now - IncidentWindow);
    }

    private (IReadOnlyList<Incident>?, DateTimeOffset?) ReadIncidents()
    {
        var window = DateTimeOffset.Now - IncidentWindow;
        var raw = events.ReadIncidentEvents(window);
        // With so many events the older ones were left out, so an early quiet period cannot be claimed.
        var start = raw.Count >= IEventSource.MaxEventsPerLog ? null : Try(events.ReadLogStart, null);
        return (IncidentClassifier.Classify(raw), start < window ? window : start);
    }
}
