using System.Diagnostics;
using System.IO;
using System.Reflection;
using Bench.Core.Actions;
using Bench.Core.Changes;
using Bench.Core.Comparison;
using Bench.Core.Crashes;
using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Events;
using Bench.Core.Freezes;
using Bench.Core.Machine;
using Bench.Core.Network;
using Bench.Core.Performance;
using Bench.Core.Processes;
using Bench.Core.Repair;
using Bench.Core.Reviews;
using Bench.Core.Security;
using Bench.Core.Startup;
using Bench.Core.Stress;
using Bench.Core.Updates;
using Bench.Platform;

namespace Bench.App.Services;

/// <summary>Composition root. The object graph is small and fixed, so it is wired by hand.</summary>
public sealed class AppServices : IDisposable
{
    public AppServices(
        string dataFolder, ISystemProbe system, IProcessProbe processes, IStartupStore startup, IEventSource events,
        IInventoryProbe inventory, INetworkProbe network, IActivityProbe activity, IPerformanceProbe performance, IStressProbe stress, IDumpSource dumps, ISecurityProbe security, IRepairService repair,
        IWindowsUpdateProbe windowsUpdate, IProgramUpdater programs, IDriverStore drivers, IRecycleBin recycleBin, IReadOnlyList<CleanupTarget> cleanupTargets)
    {
        DataFolder = dataFolder;
        var database = new BenchDatabase(Path.Combine(dataFolder, "bench.db"));
        System = system;
        Processes = processes;
        Startup = startup;
        Network = network;
        RecycleBin = recycleBin;
        Metrics = new MetricStore(database);
        var settings = new SettingsStore(database);
        Settings = new AppSettings(settings);
        Journal = new ActionJournal(database);
        Cleanup = new CleanupService(database, Journal, Path.Combine(dataFolder, "Quarantine"), cleanupTargets);
        Freezes = new FreezeService(activity, events, new RecordStore<FreezeRecord>(database, FreezeRecord.Kind), Settings);
        var testGate = new SemaphoreSlim(1, 1);
        Performance = new PerformanceService(performance, new RecordStore<PerformanceResult>(database, PerformanceResult.Kind), testGate, Freezes);
        var stresses = new RecordStore<StressResult>(database, StressResult.Kind);
        Monitor = new MonitorService(system, processes, Metrics, Freezes);
        var repairs = new RepairHistory(settings);
        Dumps = new DumpService(dumps, new RecordStore<CrashDump>(database, CrashDump.Kind));
        Diagnostics = new DiagnosticsService(system, startup, events, new BootStore(database), new ChangeTracker(database, inventory), repairs, Freezes, Performance, stresses, Dumps, security, windowsUpdate, Monitor);
        Stress = new StressService(stress, stresses, testGate, Freezes, system, events, Diagnostics);
        Reviews = new ReviewService(new RecordStore<WeeklyReview>(database, WeeklyReview.Kind), Diagnostics, Settings);
        Comparisons = new ComparisonService(new RecordStore<ComparisonCase>(database, ComparisonCase.Kind), Diagnostics, Monitor, Performance, Journal);
        Repairs = new RepairSession(repair, repairs, Journal, Diagnostics);
        Updates = new UpdateService(programs, drivers, Journal, Diagnostics);
        Alerts = new AlertPolicy(settings);
    }

    public static string DefaultDataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bench");

    public static string Version { get; } =
        typeof(AppServices).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public string DataFolder { get; }
    public ISystemProbe System { get; }
    public IProcessProbe Processes { get; }
    public IStartupStore Startup { get; }
    public INetworkProbe Network { get; }
    public IRecycleBin RecycleBin { get; }
    public MetricStore Metrics { get; }
    public AppSettings Settings { get; }
    public ActionJournal Journal { get; }
    public CleanupService Cleanup { get; }
    public FreezeService Freezes { get; }
    public PerformanceService Performance { get; }
    public StressService Stress { get; }
    public ReviewService Reviews { get; }
    public DumpService Dumps { get; }
    public ComparisonService Comparisons { get; }
    public MonitorService Monitor { get; }
    public DiagnosticsService Diagnostics { get; }
    public RepairSession Repairs { get; }
    public UpdateService Updates { get; }

    /// <summary>Something that has to end before the program may.</summary>
    public bool IsBusy => Repairs.IsRunning || Updates.IsRunning || Stress.IsRunning;
    public AlertPolicy Alerts { get; }

    public static AppServices CreateDefault() => new(DefaultDataFolder, new SystemProbe(), new ProcessProbe(), new StartupStore(),
        new EventSource(), new InventoryProbe(new StartupStore()), new NetworkProbe(), new ActivityProbe(), new PerformanceProbe(), new StressProbe(), new DumpSource(), new SecurityProbe(), new RepairService(),
        new WindowsUpdateProbe(), new ProgramUpdater(), new DriverStore(), new RecycleBin(), CleanupService.DefaultTargets());

    public void Dispose() => Monitor.Dispose();

    public static void ShowInExplorer(string path)
    {
        // Explorer parses /select itself and needs the quotes around the path only.
        var arguments = File.Exists(path) || Directory.Exists(path) ? $"/select,\"{path}\"" : $"\"{Path.GetDirectoryName(path)}\"";
        Process.Start(new ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true })?.Dispose();
    }

    public static void Open(string fileOrFolder) =>
        Process.Start(new ProcessStartInfo(fileOrFolder) { UseShellExecute = true })?.Dispose();
}
