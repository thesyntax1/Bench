using System.IO;
using System.Windows.Input;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Actions;
using Bench.Core.Comparison;
using Bench.Core.Localization;
using Bench.Core.Performance;
using Bench.Core.Stress;
using Bench.Platform;
using Microsoft.Win32;

namespace Bench.App.ViewModels;

public sealed record CaseRow(ComparisonCase Case, string Title, string Period) : Row;

public sealed record LineRow(string Label, string Before, string After, string Change, ComparisonVerdict Verdict) : Row;

public sealed record CompareFindingRow(string Kind, string Title, ComparisonVerdict Verdict) : Row;

public sealed record WorkRow(string Text, string Time) : Row;

public sealed class CompareViewModel : PageViewModel
{
    private CancellationTokenSource? _cancel;

    public CompareViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Start = Command(StartAsync);
        Finish = Command(FinishAsync, () => Open is not null);
        Discard = Command(() => DeleteAsync(Open));
        Delete = Command(() => DeleteAsync(Selected?.Case), () => Selected is not null);
        SaveReport = Command(SaveReportAsync, () => Selected is not null);
        Stop = new RelayCommand(() => _cancel?.Cancel());
    }

    public AsyncCommand Start { get; }
    public AsyncCommand Finish { get; }
    public AsyncCommand Discard { get; }
    public AsyncCommand Delete { get; }
    public AsyncCommand SaveReport { get; }
    public ICommand Stop { get; }

    public string Title { get; set => Set(ref field, value); } = "";
    public bool WithTest { get; set => Set(ref field, value); } = true;
    public bool ShowName { get; set => Set(ref field, value); }
    public bool IsMeasuring { get; private set => Set(ref field, value); }
    public string Stage { get; private set => Set(ref field, value); } = "";

    /// <summary>Work that has only its first measurement.</summary>
    public ComparisonCase? Open { get; private set => Set(ref field, value); }
    public string OpenText { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<CaseRow> Cases { get; private set => Set(ref field, value); } = [];
    public string Summary { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<LineRow> Lines { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<CompareFindingRow> Results { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<WorkRow> Work { get; private set => Set(ref field, value); } = [];

    public CaseRow? Selected
    {
        get;
        set { if (Set(ref field, value)) ShowResult(); }
    }

    public string Note
    {
        get;
        set => Set(ref field, value);
    } = "";

    public string Customer { get; set => Set(ref field, value); } = "";
    public string Reference { get; set => Set(ref field, value); } = "";

    /// <summary>Points to the settings until the workshop has given its name.</summary>
    public bool HasBusiness => Services.Settings.Business.Length > 0;

    public string PreparedBy
    {
        get => Services.Settings.PreparedBy;
        set => Services.Settings.PreparedBy = value ?? "";
    }

    public override void OnShown()
    {
        Raise(nameof(HasBusiness));
        Load(Selected?.Case.Id);
    }

    private Task StartAsync() => MeasureAsync(async (folder, progress, cancel) =>
    {
        await Services.Comparisons.StartAsync(Title.Trim(), folder, progress, cancel);
        Title = "";
        Shell.Notify(Loc.T("compare.started"));
        return null;
    });

    private Task FinishAsync() => MeasureAsync(async (folder, progress, cancel) =>
        // Without a first test there is nothing the second one could be compared with.
        (await Services.Comparisons.FinishAsync(Open!, Open!.Before.Performance is null ? null : folder, progress, cancel)).Id);

    private async Task MeasureAsync(Func<string?, IProgress<PerformanceStage>, CancellationToken, Task<string?>> measure)
    {
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        IsMeasuring = true;
        Stage = Loc.T("compare.measuring");
        try
        {
            var progress = new Progress<PerformanceStage>(s => Stage = Loc.T("perf.stage." + s));
            Load(await measure(WithTest || Open is not null ? Services.DataFolder : null, progress, cancel.Token));
        }
        finally
        {
            IsMeasuring = false;
            _cancel = null;
        }
    }

    private async Task DeleteAsync(ComparisonCase? item)
    {
        if (item is null) return;
        var plan = new ActionPlan(Loc.T("compare.delete.title"), Name(item), [Loc.T("compare.delete.step")], [Loc.T("compare.delete.keep")],
            Loc.T("compare.delete.undo"), false, false, Loc.T("compare.delete"));
        if (!await Shell.ConfirmAsync(plan)) return;
        Services.Comparisons.Delete(item.Id);
        Load(Selected?.Case.Id);
    }

    private async Task SaveReportAsync()
    {
        var item = Selected!.Case with { Note = Note.Trim(), Customer = Customer.Trim(), Reference = Reference.Trim() };
        const string pdf = "PDF (*.pdf)|*.pdf", html = "HTML (*.html)|*.html";
        var dialog = new SaveFileDialog
        {
            FileName = $"Bench-{item.After!.Time.ToLocalTime():yyyy-MM-dd}",
            AddExtension = true,
            DefaultExt = PdfPrinter.IsAvailable ? "pdf" : "html",
            Filter = PdfPrinter.IsAvailable ? $"{pdf}|{html}" : html,
        };
        if (dialog.ShowDialog() != true) return;
        if (Services.Diagnostics.Facts is null) await Services.Diagnostics.RefreshAsync();
        Services.Comparisons.Save(item);
        // A test made on the day after still belongs to the work.
        var stress = StressAnalyzer.Current(Services.Stress.Read().Where(r => r.Time >= item.Before.Time && r.Time <= item.After.Time.AddDays(1)).ToList());
        await ReportService.WriteAsync(dialog.FileName, ComparisonReport.ToHtml(item, Services.Diagnostics.Facts!.System, Services.Settings.Profile, stress, AppServices.Version, hideIdentity: !ShowName));
        Load(item.Id);
        Shell.Notify(Loc.T("notice.report", Path.GetFileName(dialog.FileName)));
        AppServices.Open(dialog.FileName);
    }

    private void Load(string? select)
    {
        var all = Services.Comparisons.Read();
        Open = all.FirstOrDefault(c => c.After is null);
        OpenText = Open is { } open ? Loc.T("compare.open", Name(open), Format.DateTime(open.Before.Time)) : "";
        Cases = all.Where(c => c.After is not null).Select(c => new CaseRow(c, Name(c), Loc.T("compare.period", Format.DateTime(c.Before.Time), Format.DateTime(c.After!.Time)))).ToList();
        Selected = Cases.FirstOrDefault(c => c.Case.Id == select) ?? Cases.FirstOrDefault();
    }

    private static string Name(ComparisonCase item) => item.Title.Length > 0 ? item.Title : Loc.T("compare.unnamed");

    private void ShowResult()
    {
        if (Selected?.Case is not { After: { } after } item) return;
        var result = Comparer.Compare(item.Before, after);
        Lines = result.Lines.Select(l => new LineRow(l.Label, l.Before, l.After, l.Change, l.Verdict)).ToList();
        Results =
        [
            .. result.Gone.Select(f => new CompareFindingRow(Loc.T("compare.tag.gone"), f.Title, ComparisonVerdict.Better)),
            .. result.New.Select(f => new CompareFindingRow(Loc.T("compare.tag.new"), f.Title, ComparisonVerdict.Worse)),
            .. result.Remaining.Select(f => new CompareFindingRow(Loc.T("compare.tag.remaining"), f.Title, ComparisonVerdict.Neutral)),
        ];
        Work = item.Work.Select(w => new WorkRow(w.Text, Format.DateTime(w.Time) + (w.ByBench ? "" : " · " + Loc.T("compare.noticed")))).ToList();
        (Note, Customer, Reference) = (item.Note, item.Customer, item.Reference);
        Summary = result.Better + result.Worse + result.Gone.Count + result.New.Count == 0
            ? Loc.T("compare.summary.same")
            : Loc.T("compare.summary", result.Better + result.Gone.Count, result.Worse + result.New.Count);
    }
}
