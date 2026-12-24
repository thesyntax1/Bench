using Bench.Core.Repair;
using static Bench.Platform.Automation;

namespace Bench.Platform;

/// <summary>
/// Gives Windows Update a fresh start: puts switched off services back and removes the folder with downloads and
/// records, which Windows then creates again. Runs only inside <see cref="RepairHelper"/>.
/// </summary>
internal static class WindowsUpdateReset
{
    private static readonly string[] Users = ["UsoSvc", "wuauserv", "BITS"];
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(30);
    private const int Attempts = 5;
    private const string Retired = "SoftwareDistribution.bench-";

    public static StageResult Run(Action<int> report)
    {
        // Pulling the files away from a running installation would cause the very damage this is meant to end.
        if (WithObject<object>("Microsoft.Update.Installer", i => Get(i, "IsBusy")) is true) return new StageResult(RepairStage.Updates, StageOutcome.Unrepairable);

        foreach (var (name, start) in WindowsUpdateProbe.Services.Where(s => WindowsUpdateProbe.IsDisabled(s.Key))) WindowsServices.SetStart(name, start);
        report(20);

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var folder = Path.Combine(windows, "SoftwareDistribution");
        var retired = Path.Combine(windows, Retired + Guid.NewGuid().ToString("N"));
        var moved = !Directory.Exists(folder);
        for (var i = 0; i < Attempts && !moved; i++)
        {
            // Windows starts these again by itself at any time, so stopping and moving may need several tries.
            foreach (var name in Users) WindowsServices.Stop(name, StopLimit);
            try
            {
                Directory.Move(folder, retired);
                moved = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(2000);
            }

            report(30 + 10 * i);
        }

        foreach (var name in Users) WindowsServices.Start(name);
        report(80);
        // Also what an earlier run could not delete. Whatever is still in use now is left for the next time.
        foreach (var old in Directory.EnumerateDirectories(windows, Retired + "*").ToList())
        {
            try
            {
                Directory.Delete(old, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing reads this folder any more.
            }
        }

        return new StageResult(RepairStage.Updates, moved ? StageOutcome.Repaired : StageOutcome.Unrepairable);
    }
}
