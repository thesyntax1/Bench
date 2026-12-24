using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;

namespace Bench.Platform;

/// <summary>Turns a saved report into a PDF with Microsoft Edge, which is part of Windows 10 and 11. Nothing is sent anywhere.</summary>
public static class PdfPrinter
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>Edge always takes Letter if nothing is said. Only these countries use it, all others A4.</summary>
    public static string Paper(RegionInfo region) =>
        region.TwoLetterISORegionName is "US" or "CA" or "MX" or "PH" or "CL" or "CO" or "VE" or "CR" or "GT" or "PA" ? "letter" : "A4";

    public static bool IsAvailable => Browser() is not null;

    /// <returns>False when Edge is missing or did not deliver a PDF in time.</returns>
    public static async Task<bool> PrintAsync(string html, string pdf)
    {
        if (Browser() is not { } browser) return false;
        // A profile of its own: with the one of the user, a running Edge would take over the call and end at once.
        var folder = Directory.CreateTempSubdirectory("bench-pdf-").FullName;
        try
        {
            var page = Path.Combine(folder, "report.html");
            var result = Path.Combine(folder, "report.pdf");
            await File.WriteAllTextAsync(page, html.Replace("</head>", $"<style>@page{{size:{Paper(RegionInfo.CurrentRegion)};margin:10mm 12mm}}</style></head>")).ConfigureAwait(false);
            var start = new ProcessStartInfo(browser) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[]
            {
                "--headless", "--disable-gpu", "--no-first-run", "--disable-extensions", "--disable-background-networking", "--no-pdf-header-footer",
                $"--user-data-dir={Path.Combine(folder, "profile")}", $"--print-to-pdf={result}", new Uri(page).AbsoluteUri,
            }) start.ArgumentList.Add(argument);

            using var process = Process.Start(start)!;
            using var limit = new CancellationTokenSource(Limit);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
            }

            if (!IsPdf(result)) return false;
            File.Copy(result, pdf, overwrite: true);
            return true;
        }
        finally
        {
            Clean(folder);
        }
    }

    private static bool IsPdf(string path)
    {
        if (!File.Exists(path)) return false;
        using var file = File.OpenRead(path);
        Span<byte> start = stackalloc byte[5];
        return file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.SequenceEqual("%PDF-"u8);
    }

    private static void Clean(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Edge may still hold its profile for a moment. The folder is in the temporary files, which Bench cleans too.
        }
    }

    private static string? Browser()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe");
        return new[]
        {
            key?.GetValue(null) as string,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
        }.FirstOrDefault(File.Exists);
    }
}
