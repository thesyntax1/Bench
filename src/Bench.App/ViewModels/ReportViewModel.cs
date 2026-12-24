using System.IO;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Localization;
using Microsoft.Win32;

namespace Bench.App.ViewModels;

public sealed class ReportViewModel : PageViewModel
{
    public ReportViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        SaveHtml = Command(() => SaveAsync("html"));
        SavePdf = Command(() => SaveAsync("pdf"));
        SaveJson = Command(() => SaveAsync("json"));
    }

    public AsyncCommand SaveHtml { get; }
    public AsyncCommand SavePdf { get; }
    public AsyncCommand SaveJson { get; }

    /// <summary>On by default: reports are usually made to be sent to somebody else.</summary>
    public bool HideIdentity { get; set => Set(ref field, value); } = true;

    public string LastFile { get; private set => Set(ref field, value); } = "";

    private async Task SaveAsync(string format)
    {
        var dialog = new SaveFileDialog
        {
            FileName = $"Bench-{DateTime.Now:yyyy-MM-dd}.{format}",
            DefaultExt = format,
            Filter = $"{format.ToUpperInvariant()} (*.{format})|*.{format}",
        };
        if (dialog.ShowDialog() != true) return;
        if (Services.Diagnostics.Facts is null) await Services.Diagnostics.RefreshAsync();
        var text = await Task.Run(() => ReportService.Build(Services, format == "json", HideIdentity));
        await ReportService.WriteAsync(dialog.FileName, text);
        LastFile = dialog.FileName;
        Shell.Notify(Loc.T("notice.report", Path.GetFileName(dialog.FileName)));
        if (format != "json") AppServices.Open(dialog.FileName);
    }
}
