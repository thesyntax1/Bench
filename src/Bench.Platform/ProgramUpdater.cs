using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Bench.Core.Updates;

namespace Bench.Platform;

/// <summary>Runs winget with the rights of the user. Only its own catalogue is used, never the Store or a source someone added.</summary>
public sealed class ProgramUpdater : IProgramUpdater
{
    private const int NoneInstalled = unchecked((int)0x8A150014), NoneApplicable = unchecked((int)0x8A15002B);
    private static readonly string[] Common = ["--source", "winget", "--accept-source-agreements", "--disable-interactivity"];

    /// <summary>The fixed place where Windows puts the start link; a "winget.exe" elsewhere in the search path is ignored.</summary>
    private static string Tool => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");

    public bool IsAvailable => File.Exists(Tool);

    public async Task<IReadOnlyList<ProgramUpdate>> FindAsync(CancellationToken cancel)
    {
        var (code, output) = await RunAsync(["upgrade", .. Common], cancel).ConfigureAwait(false);
        var updates = WingetOutput.ReadUpdates(output);
        if (updates.Count == 0 && code is not (0 or NoneInstalled or NoneApplicable)) throw new InvalidOperationException(WingetOutput.ReadResult(code).Text);
        if (updates.Any(WingetOutput.IsCut)) updates = WingetOutput.Complete(updates, await ReadInstalledAsync(cancel).ConfigureAwait(false));
        return updates.Where(u => IsId(u.Id)).ToList();
    }

    public async Task<UpdateResult> InstallAsync(ProgramUpdate update, CancellationToken cancel)
    {
        if (!IsId(update.Id)) throw new ArgumentException("Not a package id.", nameof(update));
        cancel.ThrowIfCancellationRequested();
        // Once a setup runs it is left to finish, because a program that is half replaced does not start any more.
        var (code, _) = await RunAsync(["upgrade", "--id", update.Id, "--exact", "--silent", "--accept-package-agreements", .. Common], CancellationToken.None).ConfigureAwait(false);
        return WingetOutput.ReadResult(code);
    }

    /// <summary>Also keeps an id from being read as an option.</summary>
    private static bool IsId(string id) => Regex.IsMatch(id, @"^\w[\w.+-]*\z");

    private static async Task<IReadOnlyCollection<string>> ReadInstalledAsync(CancellationToken cancel)
    {
        var file = Path.Combine(Path.GetTempPath(), $"bench-{Guid.NewGuid():N}.json");
        try
        {
            await RunAsync(["export", "--output", file, .. Common], cancel).ConfigureAwait(false);
            return File.Exists(file) ? WingetOutput.ReadExport(await File.ReadAllTextAsync(file, cancel).ConfigureAwait(false)) : [];
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static async Task<(int Code, string Output)> RunAsync(string[] arguments, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(Tool, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
        using var tool = Process.Start(start) ?? throw new InvalidOperationException("winget did not start.");
        try
        {
            var output = await tool.StandardOutput.ReadToEndAsync(cancel).ConfigureAwait(false);
            await tool.WaitForExitAsync(cancel).ConfigureAwait(false);
            return (tool.ExitCode, output);
        }
        catch (OperationCanceledException)
        {
            tool.Kill(entireProcessTree: true);
            throw;
        }
    }
}
