using System.Windows.Threading;
using Bench.App.Controls;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Freezes;
using Bench.Core.Localization;

namespace Bench.App.ViewModels;

public sealed record FreezeRow(FreezeRecord Record, string Time, string Title, string Source) : Row;

public sealed record ClueRow(string Title, string Why, string Suggestion, bool IsMain) : Row;

public sealed record LoadRow(string Name, string Cpu, string Disk, string Memory) : Row;

public sealed class FreezesViewModel : PageViewModel
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    public FreezesViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Report = Command(ReportAsync, () => Watch);
        Delete = Command(DeleteAsync, () => Selected is not null);
        services.Freezes.Changed += OnChanged;
    }

    public AsyncCommand Report { get; }
    public AsyncCommand Delete { get; }
    public IReadOnlyList<FreezeRow> Rows { get; private set => Set(ref field, value); } = [];

    public FreezeRow? Selected
    {
        get;
        set { if (Set(ref field, value)) ShowDetails(); }
    }

    public string Heading { get; private set => Set(ref field, value); } = "";
    public string Covered { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<ClueRow> Clues { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<LoadRow> Loads { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<ChartPoint> Cpu { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<ChartPoint> Disk { get; private set => Set(ref field, value); } = [];
    public TimeSpan ChartSpan { get; private set => Set(ref field, value); } = TimeSpan.FromMinutes(2);
    public string DiskNote { get; private set => Set(ref field, value); } = "";
    public string EmptyText => Loc.T(Watch ? "freeze.empty" : "freeze.off");

    public bool Watch
    {
        get => Services.Freezes.Enabled;
        set
        {
            Services.Freezes.Enabled = value;
            Raise();
            Raise(nameof(EmptyText));
        }
    }

    public override void OnShown() => Load(Selected?.Record.Id);

    public override void Detach() => Services.Freezes.Changed -= OnChanged;

    private void OnChanged() => _dispatcher.BeginInvoke(() => Load(Selected?.Record.Id));

    private async Task ReportAsync()
    {
        if (await Services.Freezes.ReportAsync() is not { } record)
        {
            Shell.Notify(Loc.T("freeze.toosoon"), NoticeKind.Error);
            return;
        }

        Load(record.Id);
    }

    private Task DeleteAsync()
    {
        Services.Freezes.Delete(Selected!.Record.Id);
        Load(null);
        return Task.CompletedTask;
    }

    private void Load(string? select)
    {
        Rows = Services.Freezes.Read().Select(r => new FreezeRow(r, Format.DateTime(r.Time), r.Title, r.Trigger == FreezeTrigger.User
            ? Loc.T("freeze.trigger.User") : Loc.T("freeze.trigger." + r.Trigger, Format.Duration(TimeSpan.FromSeconds(r.Seconds))))).ToList();
        Selected = Rows.FirstOrDefault(r => r.Record.Id == select) ?? Rows.FirstOrDefault();
    }

    private void ShowDetails()
    {
        if (Selected?.Record is not { } r) return;
        Heading = r.Title;
        ChartSpan = r.Timeline.Count > 1 ? r.Timeline[^1].Time - r.Timeline[0].Time : TimeSpan.FromMinutes(1);
        Covered = Loc.T("freeze.covered", Format.DateTime(r.Time), Format.Duration(ChartSpan * r.Timeline.Count / Math.Max(1, r.Timeline.Count - 1)));
        Clues = r.Clues.Count > 0
            ? r.Clues.Select((c, i) => new ClueRow(c.Title, c.Why, c.Suggestion, i == 0)).ToList()
            : [new ClueRow(r.Title, Loc.T("freeze.none.why"), Loc.T("freeze.none.do"), false)];
        Loads = r.Apps.Select(a => new LoadRow(a.Name, Format.Percent(a.CpuPercent, 1), Format.Rate(a.IoBytesPerSecond), Format.Bytes(a.MemoryBytes))).ToList();
        Cpu = r.Timeline.Select(p => new ChartPoint(p.Time, p.Cpu)).ToList();
        Disk = r.DisksMeasured ? r.Timeline.Select(p => new ChartPoint(p.Time, p.Disk)).ToList() : [];
        DiskNote = r.DisksMeasured ? "" : Loc.T("freeze.nodisk");
    }
}
