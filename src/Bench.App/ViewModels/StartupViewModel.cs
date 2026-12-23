using System.Windows.Input;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Actions;
using Bench.Core.Localization;
using Bench.Core.Startup;

namespace Bench.App.ViewModels;

public sealed class StartupRow(StartupItem item) : ObservableObject
{
    public StartupItem Item { get; } = item;
    public StartupEntry Entry => Item.Entry;
    public string Name => Entry.DisplayName;
    public string Publisher => Entry.Publisher ?? Loc.T("startup.nopublisher");
    public string Source => Loc.T("startup.source." + Entry.Source);
    public string ImpactLabel => Loc.T("impact." + Item.Impact.Level);
    public ImpactLevel Level => Item.Impact.Level;
    public bool IsEnabled => Entry.IsEnabled;
    public string ToggleLabel => Loc.T(Entry.IsEnabled ? "startup.toggle.off" : "startup.toggle.on", Name);

    /// <summary>The switch follows Windows' real state, so a declined or failed change snaps it back.</summary>
    public void Resync() => Raise(nameof(IsEnabled));
}

public sealed record BootBar(string Label, string Value, double Height) : Row;

public sealed class StartupViewModel : PageViewModel
{
    public StartupViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Toggle = Command<StartupRow>(ToggleAsync);
        Reveal = Relay<StartupRow>(r => AppServices.ShowInExplorer(r.Entry.ExecutablePath ?? ""));
    }

    public AsyncCommand Toggle { get; }
    public ICommand Reveal { get; }
    public IReadOnlyList<StartupRow> Rows { get; private set => Set(ref field, value); } = [];
    public string Summary { get; private set => Set(ref field, value); } = Loc.T("overview.checking.detail");
    public IReadOnlyList<BootBar> Boots { get; private set => Set(ref field, value); } = [];
    public string BootNote { get; private set => Set(ref field, value); } = "";

    public override void OnShown() => Show();

    public override void OnFactsChanged() => Show();

    private void Show()
    {
        if (Services.Diagnostics.Facts is not { } facts) return;
        Rows = Services.Diagnostics.StartupItems().Select(i => new StartupRow(i)).ToList();
        Summary = Rows.Count == 0 ? Loc.T("startup.none") : Loc.T("startup.summary", Rows.Count(r => r.IsEnabled && r.Entry.TargetExists), Rows.Count(r => r.IsEnabled && r.Level == ImpactLevel.High));

        var boots = facts.Boots.OrderBy(b => b.Time).TakeLast(12).ToList();
        var longest = boots.Count == 0 ? 1 : boots.Max(b => b.TotalMs);
        Boots = boots.Select(b => new BootBar(b.Time.ToLocalTime().ToString("d MMM", Loc.Culture), Format.Milliseconds(b.TotalMs), Math.Max(4, 72 * b.TotalMs / longest))).ToList();
        BootNote = boots.Count > 0 ? Loc.T("startup.boots.note")
            : Loc.T(facts.Performance.Boots is null ? "startup.boots.admin" : "startup.boots.empty");
    }

    private async Task ToggleAsync(StartupRow row)
    {
        try
        {
            var enable = !row.Entry.IsEnabled;
            var plan = new ActionPlan(
                Loc.T(enable ? "plan.startup.on.title" : "plan.startup.off.title", row.Name),
                enable ? Loc.T("plan.startup.on.why") : Loc.T("plan.startup.off.why", row.Item.Impact.Evidence),
                [Loc.T(enable ? "plan.startup.on.step" : "plan.startup.off.step")],
                [Loc.T("plan.startup.keep.files"), Loc.T("plan.startup.keep.manual")],
                Loc.T("plan.startup.undo"), true, row.Entry.RequiresAdmin,
                Loc.T(enable ? "plan.startup.on.confirm" : "plan.startup.off.confirm"));
            if (!await Shell.ConfirmAsync(plan)) return;

            await Task.Run(() => Services.Journal.Run(enable ? ActionKind.StartupEnabled : ActionKind.StartupDisabled, row.Name, row.Entry.Id,
                () => Services.Startup.SetEnabled(row.Entry.Id, enable)));
            Shell.Notify(Loc.T(enable ? "notice.startup.on" : "notice.startup.off", row.Name));
            await Services.Diagnostics.RefreshAsync();
        }
        finally
        {
            row.Resync();
        }
    }
}
