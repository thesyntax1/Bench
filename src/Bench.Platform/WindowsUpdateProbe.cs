using System.Globalization;
using Bench.Core.Updates;
using Microsoft.Win32;
using static Bench.Platform.Automation;

namespace Bench.Platform;

/// <summary>Reads what Windows Update has recorded about itself. It never starts a search and needs no administrator rights.</summary>
public sealed class WindowsUpdateProbe : IWindowsUpdateProbe
{
    /// <summary>Without these no update arrives. The value is the start type Windows gives them itself.</summary>
    internal static readonly IReadOnlyDictionary<string, ServiceStart> Services = new Dictionary<string, ServiceStart>
    {
        ["wuauserv"] = ServiceStart.Manual, ["UsoSvc"] = ServiceStart.Automatic, ["BITS"] = ServiceStart.Manual,
        ["CryptSvc"] = ServiceStart.Automatic, ["TrustedInstaller"] = ServiceStart.Manual,
    };

    private const string Policies = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const int MaxHistory = 200, Installation = 1;

    public WindowsUpdateState Read()
    {
        var times = WithObject<Tuple<DateTimeOffset?, DateTimeOffset?>>("Microsoft.Update.AutoUpdate", updater => Get(updater, "Results") is { } results
            ? new(Time(Get(results, "LastSearchSuccessDate")), Time(Get(results, "LastInstallationSuccessDate")))
            : null);
        return new WindowsUpdateState
        {
            LastSearch = times?.Item1,
            LastInstall = times?.Item2,
            RestartPending = WithObject<object>("Microsoft.Update.SystemInfo", s => Get(s, "RebootRequired")) is true
                || Exists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"),
            PausedUntil = DateTimeOffset.TryParse(Value(@"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "PauseUpdatesExpiryTime") as string,
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var paused) ? paused : null,
            SwitchedOff = Value(Policies + @"\AU", "NoAutoUpdate") is 1 || Value(Policies, "DisableWindowsUpdateAccess") is 1,
            Server = Value(Policies + @"\AU", "UseWUServer") is 1 ? Value(Policies, "WUServer") as string ?? "" : "",
            DisabledServices = Services.Keys.Where(IsDisabled).ToList(),
            History = WithObject<List<UpdateRecord>>("Microsoft.Update.Session", ReadHistory),
            FreeBytes = FreeSpace(),
        };
    }

    internal static bool IsDisabled(string service) => Value(@"SYSTEM\CurrentControlSet\Services\" + service, "Start") is 4;

    private static List<UpdateRecord>? ReadHistory(object session)
    {
        if (Call(session, "CreateUpdateSearcher") is not { } searcher) return null;
        var count = Convert.ToInt32(Call(searcher, "GetTotalHistoryCount"), CultureInfo.InvariantCulture);
        var records = new List<UpdateRecord>();
        if (count == 0 || Call(searcher, "QueryHistory", 0, Math.Min(count, MaxHistory)) is not System.Collections.IEnumerable entries) return records;
        foreach (var entry in entries)
        {
            if (Get(entry, "Operation") is not Installation || Time(Get(entry, "Date")) is not { } time) continue;
            var result = Get(entry, "ResultCode") switch
            {
                2 or 3 => UpdateAttempt.Succeeded,
                4 => UpdateAttempt.Failed,
                _ => UpdateAttempt.Other,
            };
            records.Add(new UpdateRecord(time, Get(entry, "Title") as string ?? "", result, Code(Get(entry, "HResult"), Get(entry, "UnmappedResultCode"))));
        }

        return records;
    }

    /// <summary>The second code comes from the setup of the update itself and is often the more precise one.</summary>
    private static uint Code(object? general, object? inner)
    {
        var (a, b) = (general is int x ? unchecked((uint)x) : 0, inner is int y ? unchecked((uint)y) : 0);
        return b == 0 || WindowsUpdateAudit.Cause(a) != UpdateCause.Unknown ? a : b;
    }

    /// <summary>Windows hands these out in UTC without saying so, and a date long gone when there is none.</summary>
    private static DateTimeOffset? Time(object? value) =>
        value is DateTime { Year: > 2000 } time ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)) : null;

    private static long? FreeSpace()
    {
        try
        {
            return new DriveInfo(Environment.SystemDirectory[..1]).AvailableFreeSpace;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static object? Value(string path, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key?.GetValue(name);
    }

    private static bool Exists(string path)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key is not null;
    }
}
