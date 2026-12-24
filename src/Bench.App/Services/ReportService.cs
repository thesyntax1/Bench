using System.IO;
using Bench.Core.Localization;
using Bench.Core.Reports;
using Bench.Platform;

namespace Bench.App.Services;

/// <summary>Builds a report from the same measurements the screens show, with or without a window.</summary>
public static class ReportService
{
    /// <summary>Time for the readings that rules and tables compare with each other.</summary>
    private static readonly TimeSpan Observation = TimeSpan.FromSeconds(10);

    public static string Build(AppServices services, bool json, bool hideIdentity)
    {
        var facts = services.Diagnostics.Facts ?? throw new InvalidOperationException("No measurements yet.");
        var data = new ReportData
        {
            Created = DateTimeOffset.Now,
            AppVersion = AppServices.Version,
            System = facts.System,
            Sample = services.Monitor.Samples().LastOrDefault(),
            Volumes = facts.Volumes,
            Hardware = facts.Hardware,
            Findings = services.Diagnostics.Evaluate(),
            TopProcesses = services.Monitor.Groups().OrderByDescending(g => g.MemoryBytes).Take(15).ToList(),
            Startup = services.Diagnostics.StartupItems(),
            Incidents = facts.Incidents,
            Changes = facts.Changes,
            Freezes = facts.Freezes,
            Dumps = facts.Dumps,
            Security = facts.Security,
            Performances = facts.Performances,
            Stresses = facts.Stresses,
            Actions = services.Journal.Read(50),
        };
        return json ? ReportBuilder.ToJson(data, hideIdentity) : ReportBuilder.ToHtml(data, hideIdentity);
    }

    /// <summary>Measures and saves a report without showing a window.</summary>
    public static async Task SaveAsync(AppServices services, string path, bool hideIdentity)
    {
        services.Monitor.Start();
        await services.Diagnostics.RefreshAsync().ConfigureAwait(false);
        await Task.Delay(Observation).ConfigureAwait(false);
        var json = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase);
        await WriteAsync(path, Build(services, json, hideIdentity)).ConfigureAwait(false);
    }

    /// <summary>Saves the text as it is, or printed on paper when the name asks for a PDF.</summary>
    public static async Task WriteAsync(string path, string text)
    {
        if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) await File.WriteAllTextAsync(path, text).ConfigureAwait(false);
        else if (!PdfPrinter.IsAvailable) throw new InvalidOperationException(Loc.T("pdf.noedge"));
        else if (!await PdfPrinter.PrintAsync(text, path).ConfigureAwait(false)) throw new InvalidOperationException(Loc.T("pdf.failed"));
    }
}
