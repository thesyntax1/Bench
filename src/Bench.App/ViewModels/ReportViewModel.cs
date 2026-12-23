using System.IO;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Localization;
using Bench.Core.Reports;
using Microsoft.Win32;

namespace Bench.App.ViewModels;

public sealed class ReportViewModel : PageViewModel
{
    public ReportViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        SaveHtml = Command(() => SaveAsync("html"));
        SaveJson = Command(() => SaveAsync("json"));
    }

    public AsyncCommand SaveHtml { get; }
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
        var text = await Task.Run(() => Build(format));
        await File.WriteAllTextAsync(dialog.FileName, text);
        LastFile = dialog.FileName;
        Shell.Notify(Loc.T("notice.report", Path.GetFileName(dialog.FileName)));
        if (format == "html") AppServices.Open(dialog.FileName);
    }

    /// <summary>Same content for both formats, from the same measurements the screens show.</summary>
    public string Build(string format)
    {
        var facts = Services.Diagnostics.Facts ?? throw new InvalidOperationException("No measurements yet.");
        var data = new ReportData
        {
            Created = DateTimeOffset.Now,
            AppVersion = AppServices.Version,
            System = facts.System,
            Sample = Services.Monitor.Samples().LastOrDefault(),
            Volumes = facts.Volumes,
            Hardware = facts.Hardware,
            Findings = Services.Diagnostics.Evaluate(),
            TopProcesses = Services.Monitor.Groups().OrderByDescending(g => g.MemoryBytes).Take(15).ToList(),
            Startup = Services.Diagnostics.StartupItems(),
            Incidents = facts.Incidents,
            Changes = facts.Changes,
            Actions = Services.Journal.Read(50),
        };
        return format == "html" ? ReportBuilder.ToHtml(data, HideIdentity) : ReportBuilder.ToJson(data, HideIdentity);
    }
}
