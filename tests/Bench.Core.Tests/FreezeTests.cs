using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Events;
using Bench.Core.Freezes;
using Bench.Core.Machine;
using Bench.Core.Processes;

namespace Bench.Core.Tests;

public class FreezeTests
{
    private static readonly DateTimeOffset Start = new(2026, 5, 4, 12, 0, 0, TimeSpan.Zero);

    public FreezeTests() => Language.English();

    [Fact]
    public void Counters_become_load_figures_between_two_readings()
    {
        var recorder = new MomentRecorder();
        var group = Group("copy", pid: 7, io: 5e6);
        Assert.Null(recorder.Add(Sample(0), Reading(0, disk: new(0, 0, 0, 0, 0, 0, 0), core: new(0, 0, 0)), [group], TimeSpan.FromSeconds(2)));
        // Two seconds later: idle for 0.2 s, 100 operations that took 5 s in total, 40 MB, half of one core in drivers.
        var moment = recorder.Add(Sample(2), Reading(2, disk: new(0, 30_000_000, 20_000_000, 2_000_000, 20_000_000, 40_000_000, 100), core: new(15_000_000, 5_000_000, 10_000_000), hung: 7), [group], TimeSpan.FromSeconds(2));
        var disk = Assert.Single(moment!.Disks!);
        Assert.Equal(90, disk.BusyPercent, 3);
        Assert.Equal(50, disk.LatencyMs, 3);
        Assert.Equal(20e6, disk.BytesPerSecond, 0);
        Assert.Equal(50, moment.DriverPercent, 3);
        Assert.Equal(0, moment.Late, 3);
        Assert.Equal(["copy"], moment.NotResponding);
    }

    [Fact]
    public void Sleep_is_no_freeze_because_only_time_awake_counts()
    {
        var recorder = new MomentRecorder();
        recorder.Add(Sample(0), Reading(0), [], TimeSpan.FromSeconds(2));
        // The wall clock moved eight hours, the PC was awake for two seconds.
        var moment = recorder.Add(Sample(8 * 3600), Reading(2), [], TimeSpan.FromSeconds(2));
        Assert.Equal(0, moment!.Late, 3);
        Assert.Null(new FreezeDetector().Add(moment));
    }

    [Fact]
    public void Old_moments_are_forgotten()
    {
        var recorder = new MomentRecorder();
        for (var i = 0; i < 2000; i += 2) recorder.Add(Sample(i), Reading(i), [], TimeSpan.FromSeconds(2));
        Assert.InRange(recorder.Since(DateTimeOffset.MinValue).Count, 290, 302);
    }

    [Fact]
    public void A_window_that_reacts_again_ends_the_freeze()
    {
        var detector = new FreezeDetector();
        Assert.Null(detector.Add(Moment(0)));
        Assert.Null(detector.Add(Moment(2, hung: "word")));
        Assert.Null(detector.Add(Moment(4, hung: "word")));
        var freeze = detector.Add(Moment(6));
        Assert.Equal(FreezeTrigger.AppNotResponding, freeze!.Trigger);
        // Windows calls a window unresponsive five seconds after it stopped.
        Assert.Equal(9, freeze.Seconds, 3);
        Assert.Null(detector.Add(Moment(8)));
    }

    [Fact]
    public void A_program_that_never_recovers_is_reported_once()
    {
        var detector = new FreezeDetector();
        var found = Enumerable.Range(0, 200).Select(i => detector.Add(Moment(i * 2, hung: "word"))).OfType<DetectedFreeze>().ToList();
        Assert.Single(found);
        Assert.InRange(found[0].Seconds, 60, 63);
    }

    [Fact]
    public void Several_programs_that_stop_together_make_one_record()
    {
        var detector = new FreezeDetector();
        detector.Add(Moment(0, hung: "word"));
        Assert.NotNull(detector.Add(Moment(2, hung: "excel")));
        Assert.Null(detector.Add(Moment(4)));
    }

    [Fact]
    public void A_late_reading_means_the_whole_PC_stood_still()
    {
        var freeze = new FreezeDetector().Add(Moment(10) with { Seconds = 9, Expected = 2 });
        Assert.Equal(FreezeTrigger.SystemStalled, freeze!.Trigger);
        Assert.Equal(9, freeze.Seconds, 3);
        Assert.Null(new FreezeDetector().Add(Moment(10) with { Seconds = 5, Expected = 2 }));
    }

    [Fact]
    public void A_disk_that_waits_long_for_little_data_is_slow_not_busy()
    {
        var slow = Analyze(Load(10, m => m with { Disks = [new DiskLoad(0, 99, 800, 2e6)], Apps = [App("indexer", io: 2e6)] }));
        Assert.Equal(FreezeCause.DiskSlow, slow.Clues[0].Cause);
        Assert.Equal("indexer", slow.Clues[0].App);
        Assert.Contains("800 ms", slow.Clues[0].Why);

        var busy = Analyze(Load(10, m => m with { Disks = [new DiskLoad(0, 99, 8, 400e6)], Apps = [App("backup", io: 400e6)] }));
        Assert.Equal(FreezeCause.DiskBusy, busy.Clues[0].Cause);
    }

    [Fact]
    public void Full_memory_is_a_cause_only_while_data_comes_back_from_the_disk()
    {
        Assert.Empty(Analyze(Load(10, m => m with { MemoryPercent = 97 })).Clues);
        var record = Analyze(Load(10, m => m with { MemoryPercent = 97, HardFaultsPerSecond = 900, Apps = [App("browser", memory: 9L << 30)] }));
        Assert.Equal((FreezeCause.Memory, "browser"), (record.Clues[0].Cause, record.Clues[0].App));
    }

    [Fact]
    public void A_short_peak_is_no_cause()
    {
        var record = Analyze(Load(1, m => m with { CpuPercent = 100 }));
        Assert.Empty(record.Clues);
        Assert.Equal("No clear cause found", record.Title);
        Assert.Equal("", record.Key);
    }

    [Theory]
    [InlineData(25, FreezeCause.AppBusy)]
    [InlineData(1, FreezeCause.AppWaiting)]
    public void A_frozen_program_is_either_busy_itself_or_waiting(double cpu, FreezeCause expected)
    {
        var record = Analyze(Load(3, m => m with { NotResponding = ["word"], Apps = [App("word", cpu: cpu)] }), cores: 4);
        Assert.Equal(expected, record.Clues[0].Cause);
        Assert.StartsWith("word ", record.Title);
    }

    [Fact]
    public void An_error_in_the_Windows_log_comes_before_its_symptoms()
    {
        var moments = Load(10, m => m with { Disks = [new DiskLoad(0, 100, 900, 0)], NotResponding = ["word"] });
        var record = Analyze(moments, incidents:
        [
            new Incident(Start.AddSeconds(8), IncidentKind.DiskError, IncidentSeverity.Major, "Harddisk0", "", "", []),
            new Incident(Start.AddHours(-1), IncidentKind.DisplayReset, IncidentSeverity.Major, "nvlddmkm", "", "", []),
        ]);
        Assert.Equal([FreezeCause.DiskError, FreezeCause.DiskSlow, FreezeCause.AppWaiting], record.Clues.Select(c => c.Cause));
    }

    [Fact]
    public void Records_survive_saving_and_repeated_causes_become_a_finding()
    {
        using var folder = new TempFolder();
        var store = new RecordStore<FreezeRecord>(new BenchDatabase(Path.Combine(folder.Path, "bench.db")), FreezeRecord.Kind);
        for (var i = 0; i < 3; i++)
            store.Save(Analyze(Load(10, m => m with { CpuPercent = 99, Apps = [App("miner", cpu: 95)] })) with { Time = Start.AddDays(-i) });
        var read = store.Read();
        Assert.Equal(Start, read[0].Time);
        Assert.Equal("Cpu.miner", read[0].Key);
        Assert.Equal(10, read[0].Timeline.Count);

        Assert.Contains(Evaluate(Start), f => f.Id == "freeze.cpu.miner" && f.Target == FindingTarget.Freezes);
        Assert.Empty(Evaluate(Start.AddDays(6)));
        store.Delete(read[0].Id);
        store.Prune(Start.AddDays(-1.5));
        Assert.Single(store.Read());

        IReadOnlyList<Finding> Evaluate(DateTimeOffset now) => DiagnosticEngine.Evaluate(new DiagnosticInput { Now = now, Freezes = read });
    }

    [Fact]
    public void A_record_of_an_unknown_format_is_skipped()
    {
        using var folder = new TempFolder();
        var database = new BenchDatabase(Path.Combine(folder.Path, "bench.db"));
        database.Execute("INSERT INTO records (id, kind, time, payload) VALUES ('a', 'freeze', 1, '{\"Clues\":[{\"Cause\":\"Gremlins\"}]}');");
        Assert.Empty(new RecordStore<FreezeRecord>(database, FreezeRecord.Kind).Read());
    }

    [Fact]
    public void Hard_faults_become_a_rate()
    {
        var tracker = new ProcessTracker(4);
        tracker.Update(Start, [Process(5, 100)]);
        Assert.Equal(0, tracker.Groups[0].HardFaultsPerSecond);
        tracker.Update(Start.AddSeconds(2), [Process(5, 700)]);
        Assert.Equal(300, tracker.Groups[0].HardFaultsPerSecond, 3);
    }

    private static FreezeRecord Analyze(IReadOnlyList<Moment> moments, IReadOnlyList<Incident>? incidents = null, int cores = 8) =>
        FreezeAnalyzer.Analyze(FreezeTrigger.User, 0, Start, moments, incidents ?? [], cores);

    private static List<Moment> Load(int count, Func<Moment, Moment> change) => Enumerable.Range(1, count).Select(i => change(Moment(i * 2))).ToList();

    private static Moment Moment(double second, string hung = "") =>
        new(Start.AddSeconds(second), 2, 2, 5, 40, 40, 0, 0, [new DiskLoad(0, 2, 1, 1e5)], [], hung.Length > 0 ? [hung] : []);

    private static AppLoad App(string name, double cpu = 0, double io = 0, long memory = 0) => new(name, cpu, io, memory, 0);

    private static SystemSample Sample(double second) => new(Start.AddSeconds(second), 10, 100, 40, 100, 40);

    private static ActivityReading Reading(double awake, DiskCounters? disk = null, CoreCounters core = default, params int[] hung) =>
        new(TimeSpan.FromSeconds(1000 + awake), disk is null ? null : [disk], [core], hung);

    private static ProcessSample Process(int pid, long faults) =>
        new(pid, 0, "app", Start.AddHours(-1), TimeSpan.Zero, 1, 0, 0, 1, 1) { HardFaults = faults };

    private static ProcessGroup Group(string name, int pid, double io = 0) => new(name, [Process(pid, 0)], 0, 0, io, 0, TimeSpan.Zero);
}
