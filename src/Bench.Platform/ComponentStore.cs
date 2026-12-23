using System.Runtime.InteropServices;
using Bench.Core.Repair;

namespace Bench.Platform;

/// <summary>
/// The store Windows repairs its own files from, through the documented DISM API. Unlike the text of dism.exe
/// its answer does not depend on the Windows language.
/// </summary>
internal static class ComponentStore
{
    private const string OnlineImage = "DISM_{53BFAE52-B167-4E2F-A258-0A37B57FF845}";
    private const int LogErrors = 0;
    private const int Healthy = 0, Repairable = 1;

    public static StageResult Run(bool repair, Action<int> report, CancellationToken stop)
    {
        Marshal.ThrowExceptionForHR(DismInitialize(LogErrors, null, null));
        try
        {
            Marshal.ThrowExceptionForHR(DismOpenSession(OnlineImage, null, null, out var session));
            try
            {
                using var cancel = new ManualResetEvent(false);
                using var registration = stop.Register(() => cancel.Set());
                ProgressCallback progress = (current, total, _) =>
                {
                    if (total > 0) report((int)Math.Min(100, 100UL * current / total));
                };
                var result = repair ? Repair(session, cancel, progress) : Check(session, scan: true, cancel, progress);
                GC.KeepAlive(progress);
                return result;
            }
            finally
            {
                _ = DismCloseSession(session);
            }
        }
        finally
        {
            _ = DismShutdown();
        }
    }

    private static StageResult Repair(uint session, WaitHandle cancel, ProgressCallback progress)
    {
        var before = Check(session, scan: false, cancel, progress);
        // Windows fetches intact files from Windows Update, as it does for its own updates.
        var code = DismRestoreImageHealth(session, null, 0, false, cancel.SafeWaitHandle, progress, 0);
        if (code < 0) return new StageResult(RepairStage.Image, StageOutcome.Unrepairable, code);
        var after = Check(session, scan: false, cancel, progress);
        return after.Outcome == StageOutcome.Healthy && before.Outcome != StageOutcome.Healthy ? new StageResult(RepairStage.Image, StageOutcome.Repaired) : after;
    }

    /// <param name="scan">False only reads what earlier scans recorded, which takes seconds.</param>
    private static StageResult Check(uint session, bool scan, WaitHandle cancel, ProgressCallback progress)
    {
        Marshal.ThrowExceptionForHR(DismCheckImageHealth(session, scan, cancel.SafeWaitHandle, progress, 0, out var health));
        return new StageResult(RepairStage.Image, health switch
        {
            Healthy => StageOutcome.Healthy,
            Repairable => StageOutcome.Damaged,
            _ => StageOutcome.Unrepairable,
        });
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ProgressCallback(uint current, uint total, nint context);

    [DllImport("dismapi.dll", CharSet = CharSet.Unicode)]
    private static extern int DismInitialize(int logLevel, string? logFile, string? scratch);

    [DllImport("dismapi.dll")]
    private static extern int DismShutdown();

    [DllImport("dismapi.dll", CharSet = CharSet.Unicode)]
    private static extern int DismOpenSession(string image, string? windows, string? drive, out uint session);

    [DllImport("dismapi.dll")]
    private static extern int DismCloseSession(uint session);

    [DllImport("dismapi.dll")]
    private static extern int DismCheckImageHealth(uint session, [MarshalAs(UnmanagedType.Bool)] bool scan, SafeHandle cancel, ProgressCallback progress, nint context, out int health);

    [DllImport("dismapi.dll", CharSet = CharSet.Unicode)]
    private static extern int DismRestoreImageHealth(uint session, string[]? sources, uint sourceCount, [MarshalAs(UnmanagedType.Bool)] bool limitAccess, SafeHandle cancel, ProgressCallback progress, nint context);
}
