using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Actions;
using Bench.Core.Localization;
using Bench.Core.Network;

namespace Bench.App.ViewModels;

public sealed class NetworkViewModel : PageViewModel
{
    public NetworkViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Run = Command(RunAsync);
        FlushDns = Command(FlushAsync);
    }

    public AsyncCommand Run { get; }
    public AsyncCommand FlushDns { get; }
    public string Progress { get; private set => Set(ref field, value); } = "";
    public NetworkDiagnosis? Result { get; private set => Set(ref field, value); }
    public string TestedAt { get; private set => Set(ref field, value); } = "";

    private async Task RunAsync()
    {
        var progress = new Progress<string>(p => Progress = p);
        var facts = await Task.Run(() => Services.Network.RunAsync(progress, CancellationToken.None));
        Result = NetworkAnalyzer.Diagnose(facts);
        TestedAt = Loc.T("net.testedat", Format.Time(DateTimeOffset.Now));
    }

    private async Task FlushAsync()
    {
        var plan = new ActionPlan(Loc.T("plan.dns.title"), Loc.T("plan.dns.why"), [Loc.T("plan.dns.step")],
            [Loc.T("plan.dns.keep")], Loc.T("plan.dns.undo"), false, false, Loc.T("plan.dns.confirm"));
        if (!await Shell.ConfirmAsync(plan)) return;
        await Task.Run(() => Services.Journal.Run(ActionKind.DnsFlushed, plan.Title, "", Services.Network.FlushDnsCache));
        Shell.Notify(Loc.T("notice.dns"));
        await RunAsync();
    }
}
