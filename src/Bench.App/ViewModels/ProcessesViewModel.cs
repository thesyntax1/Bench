using System.Collections.ObjectModel;
using System.Windows.Input;
using Bench.App.Controls;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Actions;
using Bench.Core.Localization;
using Bench.Core.Processes;

namespace Bench.App.ViewModels;

public sealed class ProcessRow(ProcessGroup group) : ObservableObject
{
    public ProcessGroup Group { get; private set; } = group;
    public string Name => Group.Name;
    public string Instances => Group.Processes.Count > 1 ? $"× {Group.Processes.Count}" : "";
    public string Cpu => Format.Percent(Group.CpuPercent, 1);
    public string Memory => Format.Bytes(Group.MemoryBytes);
    public string Io => Group.IoBytesPerSecond < 1024 ? "–" : Format.Rate(Group.IoBytesPerSecond);

    public void Update(ProcessGroup group)
    {
        Group = group;
        Raise(null); // every displayed value may have changed
    }
}

public sealed record InsightRow(string Text, bool NeedsAttention) : Row;

public sealed class ProcessesViewModel : PageViewModel
{
    private string? _identified;

    public ProcessesViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        End = Command(EndAsync, () => Selected is { } s && !ProcessInsights.IsProtected(s.Name));
        Reveal = new RelayCommand(() => AppServices.ShowInExplorer(Identity!.Path!), () => Identity?.Path is not null);
    }

    public ObservableCollection<ProcessRow> Rows { get; } = [];
    public AsyncCommand End { get; }
    public ICommand Reveal { get; }

    public string Search
    {
        get;
        set { if (Set(ref field, value)) OnTick(); }
    } = "";

    /// <summary>"cpu", "memory", "io" or "name".</summary>
    public string Sort
    {
        get;
        set { if (Set(ref field, value)) OnTick(); }
    } = "memory";

    public ProcessRow? Selected
    {
        get;
        set { if (Set(ref field, value)) ShowDetail(); }
    }

    public ProcessIdentity? Identity { get; private set => Set(ref field, value); }
    public string DetailTitle { get; private set => Set(ref field, value); } = "";
    public string DetailSubtitle { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<InsightRow> Insights { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<ChartPoint> MemoryHistory { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<Fact> Facts { get; private set => Set(ref field, value); } = [];
    public string ProtectedNote { get; private set => Set(ref field, value); } = "";

    public override void OnShown() => OnTick();

    public override void OnTick()
    {
        var groups = Services.Monitor.Groups().Where(g => Search.Length == 0 || g.Name.Contains(Search, StringComparison.OrdinalIgnoreCase));
        var ordered = (Sort switch
        {
            "cpu" => groups.OrderByDescending(g => g.CpuPercent).ThenByDescending(g => g.MemoryBytes),
            "io" => groups.OrderByDescending(g => g.IoBytesPerSecond).ThenByDescending(g => g.MemoryBytes),
            "name" => groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => groups.OrderByDescending(g => g.MemoryBytes),
        }).ToList();
        Reconcile(ordered);
        Selected ??= Rows.FirstOrDefault();
        ShowDetail();
    }

    /// <summary>Updates rows in place so that selection, focus and scroll position survive each reading.</summary>
    private void Reconcile(List<ProcessGroup> ordered)
    {
        var names = ordered.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = Rows.Count - 1; i >= 0; i--)
            if (!names.Contains(Rows[i].Name)) Rows.RemoveAt(i);

        var existing = Rows.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ordered.Count; i++)
        {
            if (!existing.TryGetValue(ordered[i].Name, out var row))
            {
                Rows.Insert(i, new ProcessRow(ordered[i]));
                continue;
            }

            row.Update(ordered[i]);
            var at = Rows.IndexOf(row);
            if (at != i) Rows.Move(at, i);
        }
    }

    private void ShowDetail()
    {
        if (Selected is not { } row)
        {
            (DetailTitle, DetailSubtitle, Insights, Facts, MemoryHistory, Identity, _identified) = ("", "", [], [], [], null, null);
            return;
        }

        var group = row.Group;
        if (_identified != group.Name)
        {
            _identified = group.Name;
            Identity = Services.Processes.Identify(group.Main.Pid);
        }

        DetailTitle = Identity?.Description ?? group.Name;
        DetailSubtitle = Identity?.Publisher is { } publisher ? $"{group.Name} · {publisher}" : group.Name;
        var insights = Services.Diagnostics.Explain(group);
        if (!insights.Select(i => i.Text).SequenceEqual(Insights.Select(i => i.Text))) Insights = insights.Select(i => new InsightRow(i.Text, i.NeedsAttention)).ToList();
        MemoryHistory = Services.Monitor.History(group.Name).Select(p => new ChartPoint(p.Time, p.MemoryBytes / (1024.0 * 1024))).ToList();
        ProtectedNote = ProcessInsights.IsProtected(group.Name) ? Loc.T("proc.protected") : "";
        Facts =
        [
            new(Loc.T("proc.fact.cputime"), Format.Duration(group.TotalCpuTime)),
            new(Loc.T("proc.fact.started"), group.Main.StartTime == DateTimeOffset.MinValue ? "–" : Format.DateTime(group.Main.StartTime)),
            new(Loc.T("proc.fact.count"), Format.Count(group.Processes.Count)),
            new(Loc.T("proc.fact.path"), Identity?.Path ?? Loc.T("proc.fact.nopath")),
        ];
    }

    private async Task EndAsync()
    {
        if (Selected is not { } row) return;
        var group = row.Group;
        var name = DetailTitle; // the selection may move on while the question is open
        var plan = new ActionPlan(Loc.T("plan.end.title", name), Loc.T("plan.end.why"),
            [Loc.T("plan.end.step", group.Processes.Count)], [Loc.T("plan.end.keep")], Loc.T("plan.end.undo"), false, false, Loc.T("plan.end.confirm"));
        if (!await Shell.ConfirmAsync(plan)) return;
        await Task.Run(() => Services.Journal.Run(ActionKind.ProcessEnded, name, group.Name, () =>
        {
            Exception? failure = null;
            foreach (var process in group.Processes)
            {
                try
                {
                    Services.Processes.Terminate(process.Pid, process.StartTime);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    // Already gone: ending the first process usually takes its children with it.
                }
                catch (Exception ex)
                {
                    failure ??= ex;
                }
            }

            if (failure is not null) throw failure;
        }));
        Shell.Notify(Loc.T("notice.ended", group.Name));
    }
}
