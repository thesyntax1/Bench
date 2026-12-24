using System.Windows.Input;
using System.Windows.Threading;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Actions;
using Bench.Core.Diagnostics;
using Bench.Core.Localization;

namespace Bench.App.ViewModels;

public sealed record NavItem(string Id, string Label, string Icon, PageViewModel Page);

public sealed class DialogViewModel(ActionPlan plan, Action<bool> close)
{
    public ActionPlan Plan { get; } = plan;
    public ICommand Confirm { get; } = new RelayCommand(() => close(true));
    public ICommand Cancel { get; } = new RelayCommand(() => close(false));
}

public sealed class MainViewModel : ObservableObject, IShell
{
    private readonly AppServices _services;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _noticeTimer;
    private readonly Action _reload;
    private int _tickQueued;

    public MainViewModel(AppServices services, Action reload)
    {
        _services = services;
        _reload = reload;
        var overview = new OverviewViewModel(services, this);
        Items =
        [
            new("overview", Loc.T("nav.overview"), "Icon.Overview", overview),
            new("health", Loc.T("nav.health"), "Icon.Health", new HealthViewModel(services, this)),
            new("performance", Loc.T("nav.performance"), "Icon.Performance", new PerformanceViewModel(services, this)),
            new("storage", Loc.T("nav.storage"), "Icon.Storage", new StorageViewModel(services, this)),
            new("startup", Loc.T("nav.startup"), "Icon.Startup", new StartupViewModel(services, this)),
            new("processes", Loc.T("nav.processes"), "Icon.Processes", new ProcessesViewModel(services, this)),
            new("events", Loc.T("nav.events"), "Icon.Events", new EventsViewModel(services, this)),
            new("freezes", Loc.T("nav.freezes"), "Icon.Freezes", new FreezesViewModel(services, this)),
            new("security", Loc.T("nav.security"), "Icon.Security", new SecurityViewModel(services, this)),
            new("network", Loc.T("nav.network"), "Icon.Network", new NetworkViewModel(services, this)),
            new("repair", Loc.T("nav.repair"), "Icon.Repair", new RepairViewModel(services, this)),
            new("updates", Loc.T("nav.updates"), "Icon.Updates", new UpdatesViewModel(services, this)),
            new("compare", Loc.T("nav.compare"), "Icon.Compare", new CompareViewModel(services, this)),
            new("actions", Loc.T("nav.actions"), "Icon.Actions", new ActionsViewModel(services, this)),
            new("report", Loc.T("nav.report"), "Icon.Report", new ReportViewModel(services, this)),
            new("settings", Loc.T("nav.settings"), "Icon.Settings", new SettingsViewModel(services, this)),
        ];
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _noticeTimer.Tick += (_, _) => DismissNoticeNow();
        DismissNotice = new RelayCommand(DismissNoticeNow);
        services.Monitor.Updated += OnMonitorUpdated;
        services.Diagnostics.Refreshed += OnRefreshed;
        Selected = Items[0];
    }

    public IReadOnlyList<NavItem> Items { get; }
    public ICommand DismissNotice { get; }

    public NavItem Selected
    {
        get;
        set
        {
            // The list box clears its selection while its items are rebuilt; there is always one page open.
            if (value is null || !Set(ref field!, value)) return;
            value.Page.OnShown();
        }
    }

    public DialogViewModel? Dialog { get; private set => Set(ref field, value); }
    public string Notice { get; private set => Set(ref field, value); } = "";
    public bool NoticeIsError { get; private set => Set(ref field, value); }

    public Task<bool> ConfirmAsync(ActionPlan plan)
    {
        var answer = new TaskCompletionSource<bool>();
        Dialog = new DialogViewModel(plan, confirmed =>
        {
            Dialog = null;
            answer.TrySetResult(confirmed);
        });
        return answer.Task;
    }

    public void Notify(string message, NoticeKind kind = NoticeKind.Success)
    {
        NoticeIsError = kind == NoticeKind.Error;
        Notice = message;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    public void NavigateTo(FindingTarget target)
    {
        if (target == FindingTarget.Crashes)
        {
            // Blue screens are one view of the error history, not a page of their own.
            Selected = Items.First(i => i.Id == "events");
            ((EventsViewModel)Selected.Page).Filter = "crashes";
            return;
        }

        if (target is FindingTarget.Performance or FindingTarget.Stress)
        {
            Selected = Items.First(i => i.Id == "performance");
            ((PerformanceViewModel)Selected.Page).Tab = target == FindingTarget.Stress ? "stress" : "speed";
            return;
        }

        if (target == FindingTarget.Drivers)
        {
            Selected = Items.First(i => i.Id == "updates");
            ((UpdatesViewModel)Selected.Page).Tab = "drivers";
            return;
        }

        if (target == FindingTarget.Updates) ((UpdatesViewModel)Items.First(i => i.Id == "updates").Page).Tab = "windows";
        if (Items.FirstOrDefault(i => i.Id.Equals(target.ToString(), StringComparison.OrdinalIgnoreCase)) is { } item) Selected = item;
    }

    public void Reload() => _reload();

    public void SetVisible(bool visible) => _services.Monitor.IsActive = visible;

    /// <summary>Stops listening, so a window replaced after a language change can be collected.</summary>
    public void Detach()
    {
        _services.Monitor.Updated -= OnMonitorUpdated;
        _services.Diagnostics.Refreshed -= OnRefreshed;
        foreach (var item in Items) item.Page.Detach();
        _noticeTimer.Stop();
    }

    private void OnMonitorUpdated()
    {
        // Skip a reading rather than queue it when the UI is busy.
        if (Interlocked.Exchange(ref _tickQueued, 1) == 1) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _tickQueued, 0);
            if (_services.Monitor.IsActive) Selected.Page.OnTick();
        });
    }

    private void OnRefreshed()
    {
        foreach (var item in Items) item.Page.OnFactsChanged();
    }

    private void DismissNoticeNow()
    {
        _noticeTimer.Stop();
        Notice = "";
    }
}
