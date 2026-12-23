using Bench.App.Controls;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Localization;
using Bench.Core.Machine;

namespace Bench.App.ViewModels;

public sealed record VolumeRow(string Name, string Detail, double UsedPercent, bool IsLow) : Row;

public sealed record DiskRow(string Name, string Detail, string State, DiskHealth Health) : Row;

public sealed class HealthViewModel(AppServices services, IShell shell) : PageViewModel(services, shell)
{
    private DateTimeOffset _historyRead;

    /// <summary>"live", "day" or "week".</summary>
    public string Range
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            _historyRead = default;
            UpdateCharts();
        }
    } = "live";

    public IReadOnlyList<ChartPoint> Cpu { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<ChartPoint> Memory { get; private set => Set(ref field, value); } = [];
    public TimeSpan ChartSpan { get; private set => Set(ref field, value); } = TimeSpan.FromMinutes(5);
    public string ChartNote { get; private set => Set(ref field, value); } = "";
    public string CpuNow { get; private set => Set(ref field, value); } = "–";
    public string MemoryNow { get; private set => Set(ref field, value); } = "–";
    public IReadOnlyList<Fact> SystemFacts { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<VolumeRow> Volumes { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<DiskRow> Disks { get; private set => Set(ref field, value); } = [];
    public string DisksNote { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<Fact> Temperatures { get; private set => Set(ref field, value); } = [];
    public string TemperatureNote { get; private set => Set(ref field, value); } = "";

    public override void OnShown()
    {
        ShowFacts();
        OnTick();
    }

    public override void OnTick()
    {
        if (Services.Monitor.Samples().LastOrDefault() is not { } last) return;
        CpuNow = Format.Percent(last.CpuPercent);
        MemoryNow = Loc.T("overview.memory.detail", Format.Bytes(last.MemoryUsed), Format.Bytes(last.MemoryTotal));
        UpdateCharts();
    }

    public override void OnFactsChanged() => ShowFacts();

    private void UpdateCharts()
    {
        if (Range == "live")
        {
            var samples = Services.Monitor.Samples();
            ChartSpan = TimeSpan.FromMinutes(5);
            Cpu = samples.Select(s => new ChartPoint(s.Time, s.CpuPercent)).ToList();
            Memory = samples.Select(s => new ChartPoint(s.Time, s.MemoryPercent)).ToList();
            ChartNote = "";
            return;
        }

        // Stored history gains one point per minute.
        if (DateTimeOffset.Now - _historyRead < TimeSpan.FromMinutes(1)) return;
        _historyRead = DateTimeOffset.Now;
        ChartSpan = Range == "day" ? TimeSpan.FromDays(1) : TimeSpan.FromDays(7);
        var points = Services.Metrics.Read(DateTimeOffset.Now - ChartSpan);
        // Averages are plotted per bucket: a week has 10 080 minutes and the chart about 900 pixels.
        var bucket = Range == "day" ? 2 : 15;
        var averaged = points.GroupBy(p => p.Time.ToUnixTimeSeconds() / 60 / bucket)
            .Select(g => (g.First().Time, Cpu: g.Average(p => p.CpuPercent), Memory: g.Average(p => p.MemoryPercent))).ToList();
        Cpu = averaged.Select(p => new ChartPoint(p.Time, p.Cpu)).ToList();
        Memory = averaged.Select(p => new ChartPoint(p.Time, p.Memory)).ToList();
        ChartNote = Loc.T(points.Count < 5 ? "health.history.empty" : "health.history.note");
    }

    private void ShowFacts()
    {
        if (Services.Diagnostics.Facts is not { } facts) return;
        SystemFacts =
        [
            new("Windows", $"{facts.System.OsName} ({facts.System.OsBuild})"),
            new(Loc.T("health.cpu"), $"{facts.System.CpuName} · {Loc.T("health.cores", facts.System.LogicalCores)}"),
            new(Loc.T("health.memory"), Format.Bytes(facts.System.MemoryTotal)),
            new(Loc.T("health.boot"), Format.DateTime(facts.System.BootTime)),
            .. facts.Hardware.Battery is { } battery
                ? new[] { new Fact(Loc.T("health.battery"), Loc.T(battery.OnAcPower ? "health.battery.ac" : "health.battery.dc", Format.Percent(battery.ChargePercent))
                    + (battery.CapacityPercentOfDesign is { } capacity ? " · " + Loc.T("health.battery.capacity", Format.Percent(capacity)) : "")) }
                : [],
        ];
        Volumes = facts.Volumes.Select(v => new VolumeRow($"{v.Root.TrimEnd('\\')} {v.Label}".Trim(),
            Loc.T("health.volume.detail", Format.Bytes(v.FreeBytes), Format.Bytes(v.TotalBytes)), v.UsedPercent, v.FreePercent < 12)).ToList();

        Disks = (facts.Hardware.Disks ?? []).Select(d => new DiskRow(d.Name, string.Join(" · ", new[]
        {
            Loc.T("disk.media." + d.Media),
            Format.Bytes(d.SizeBytes),
            d.TemperatureCelsius is { } t ? $"{t.ToString("0", Loc.Culture)} °C" : null,
            d.WearPercent is { } w ? Loc.T("health.disk.wear", Format.Percent(w)) : null,
        }.OfType<string>()), Loc.T("disk.health." + d.Health), d.Health)).ToList();
        DisksNote = Disks.Count == 0 ? Loc.T("health.disks.unavailable") : "";

        Temperatures = (facts.Hardware.ThermalZones ?? []).Select(z => new Fact(z.Name, $"{z.Celsius.ToString("0", Loc.Culture)} °C")).ToList();
        TemperatureNote = Loc.T(Temperatures.Count == 0 ? "health.thermal.unavailable" : "health.thermal.note");
    }
}
