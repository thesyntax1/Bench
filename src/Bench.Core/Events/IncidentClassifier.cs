using System.Globalization;
using Bench.Core.Localization;

namespace Bench.Core.Events;

/// <summary>Interprets raw Windows events and merges the several records one failure leaves behind.</summary>
public static class IncidentClassifier
{
    private static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(5);

    private static readonly Dictionary<string, string> ExceptionCodes = new()
    {
        ["c0000005"] = "accessviolation", ["c0000409"] = "failfast", ["c0000374"] = "heap", ["e0434352"] = "dotnet",
        ["c00000fd"] = "stackoverflow", ["c000001d"] = "illegal", ["c0000006"] = "inpage", ["80000003"] = "breakpoint",
        ["c0000135"] = "missingdll", ["c06d007e"] = "missingdll", ["c0000142"] = "dllinit", ["e06d7363"] = "cpp",
    };

    private static readonly Dictionary<uint, (string Name, string Hint)> StopCodes = new()
    {
        [0x0A] = ("IRQL_NOT_LESS_OR_EQUAL", "driver"), [0x1A] = ("MEMORY_MANAGEMENT", "memory"),
        [0x1E] = ("KMODE_EXCEPTION_NOT_HANDLED", "driver"), [0x24] = ("NTFS_FILE_SYSTEM", "disk"),
        [0x3B] = ("SYSTEM_SERVICE_EXCEPTION", "driver"), [0x50] = ("PAGE_FAULT_IN_NONPAGED_AREA", "memory"),
        [0x7A] = ("KERNEL_DATA_INPAGE_ERROR", "disk"), [0x7B] = ("INACCESSIBLE_BOOT_DEVICE", "disk"),
        [0x7E] = ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "driver"), [0x9F] = ("DRIVER_POWER_STATE_FAILURE", "driver"),
        [0xA0] = ("INTERNAL_POWER_ERROR", "driver"), [0xC2] = ("BAD_POOL_CALLER", "driver"),
        [0xD1] = ("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "driver"), [0xEF] = ("CRITICAL_PROCESS_DIED", "system"),
        [0xF7] = ("DRIVER_OVERRAN_STACK_BUFFER", "driver"), [0x101] = ("CLOCK_WATCHDOG_TIMEOUT", "hardware"),
        [0x116] = ("VIDEO_TDR_FAILURE", "gpu"), [0x119] = ("VIDEO_SCHEDULER_INTERNAL_ERROR", "gpu"),
        [0x124] = ("WHEA_UNCORRECTABLE_ERROR", "hardware"), [0x133] = ("DPC_WATCHDOG_VIOLATION", "driver"),
        [0x139] = ("KERNEL_SECURITY_CHECK_FAILURE", "driver"), [0x154] = ("UNEXPECTED_STORE_EXCEPTION", "disk"),
        [0x1A9] = ("KERNEL_AUTO_BOOST_INVALID_LOCK_RELEASE", "driver"),
    };

    /// <summary>True for stop codes that point to failing hardware rather than to software.</summary>
    public static bool IsHardwareStop(string name) => StopCodes.Values.Any(c => c.Name == name && c.Hint is "hardware" or "disk");

    public static IReadOnlyList<Incident> Classify(IEnumerable<RawEvent> events)
    {
        var incidents = new List<Incident>();
        var shutdowns = new List<RawEvent>();
        var bugchecks = new List<RawEvent>();

        foreach (var e in events)
        {
            switch (e.Provider, e.EventId)
            {
                case ("Application Error", 1000): incidents.Add(AppCrash(e)); break;
                case ("Application Hang", 1002): incidents.Add(AppHang(e)); break;
                case ("Microsoft-Windows-WER-SystemErrorReporting", 1001) or ("BugCheck", 1001): bugchecks.Add(e); break;
                case ("Microsoft-Windows-Kernel-Power", 41) or ("EventLog", 6008): shutdowns.Add(e); break;
                case ("Microsoft-Windows-WHEA-Logger", _): incidents.Add(Hardware(e)); break;
                case ("disk", 7 or 11 or 51 or 153) or ("Ntfs", 55) or ("Microsoft-Windows-Ntfs", 55): incidents.Add(Disk(e)); break;
                case ("Service Control Manager", 7031 or 7034): incidents.Add(Service(e)); break;
                case ("Display", 4101): incidents.Add(Display(e)); break;
            }
        }

        incidents.AddRange(MergeShutdowns(shutdowns, bugchecks));
        return incidents.OrderByDescending(i => i.Time).ToList();
    }

    /// <summary>
    /// A blue screen is logged up to three times on the next boot (Kernel-Power 41, EventLog 6008, BugCheck 1001).
    /// Counting them separately would triple the real number of failures.
    /// </summary>
    private static IEnumerable<Incident> MergeShutdowns(List<RawEvent> shutdowns, List<RawEvent> bugchecks)
    {
        var pending = shutdowns.Concat(bugchecks).OrderBy(e => e.Time).ToList();
        while (pending.Count > 0)
        {
            var anchor = pending[0].Time;
            var cluster = pending.TakeWhile(e => e.Time - anchor <= CrashWindow).ToList();
            pending.RemoveRange(0, cluster.Count);

            var bugcheck = cluster.FirstOrDefault(e => e.EventId == 1001);
            var power = cluster.FirstOrDefault(e => e.EventId == 41);
            var stopCode = bugcheck is not null ? ParseHex(bugcheck.Field(0))
                : power is not null && uint.TryParse(power.Field(0), CultureInfo.InvariantCulture, out var code) ? code : 0;

            yield return stopCode != 0 || bugcheck is not null
                ? BlueScreen(cluster[0].Time, stopCode, bugcheck?.Field(1))
                : new Incident(cluster[0].Time, IncidentKind.UnexpectedShutdown, IncidentSeverity.Major, "Windows",
                    Loc.T("incident.shutdown.title"), Loc.T("incident.shutdown.why"), []);
        }
    }

    private static Incident BlueScreen(DateTimeOffset time, uint code, string? dump)
    {
        var known = StopCodes.TryGetValue(code, out var info);
        var hex = $"0x{code:X8}";
        var details = new List<KeyValuePair<string, string>> { new(Loc.T("incident.field.stopcode"), known ? $"{info.Name} ({hex})" : hex) };
        if (!string.IsNullOrEmpty(dump)) details.Add(new(Loc.T("incident.field.dump"), dump));
        return new Incident(time, IncidentKind.BlueScreen, IncidentSeverity.Critical, known ? info.Name : hex,
            Loc.T("incident.bsod.title", known ? info.Name : hex),
            Loc.T("incident.bsod.why." + (known ? info.Hint : "unknown")), details);
    }

    private static Incident AppCrash(RawEvent e)
    {
        var app = Fallback(e.Field(0));
        var module = e.Field(3);
        var code = e.Field(6).ToLowerInvariant().Replace("0x", "");
        var reason = ExceptionCodes.TryGetValue(code, out var id) ? Loc.T("incident.code." + id) : Loc.T("incident.code.other", code);
        var foreign = module.Length > 0 && !module.Equals(app, StringComparison.OrdinalIgnoreCase) && !module.Equals("unknown", StringComparison.OrdinalIgnoreCase);
        return new Incident(e.Time, IncidentKind.AppCrash, IncidentSeverity.Minor, app,
            Loc.T("incident.crash.title", app),
            foreign ? Loc.T("incident.crash.module", reason, module) : reason,
            Details((Loc.T("incident.field.version"), e.Field(1)), (Loc.T("incident.field.module"), module),
                (Loc.T("incident.field.code"), code.Length > 0 ? "0x" + code : ""), (Loc.T("incident.field.path"), e.Field(10)))) { Path = NullIfEmpty(e.Field(10)) };
    }

    private static Incident AppHang(RawEvent e) => new(e.Time, IncidentKind.AppHang, IncidentSeverity.Minor, Fallback(e.Field(0)),
        Loc.T("incident.hang.title", Fallback(e.Field(0))), Loc.T("incident.hang.why"),
        Details((Loc.T("incident.field.version"), e.Field(1)), (Loc.T("incident.field.path"), e.Field(5)))) { Path = NullIfEmpty(e.Field(5)) };

    private static Incident Hardware(RawEvent e)
    {
        var fatal = e.EventId is 18 or 20 or 1;
        return new Incident(e.Time, IncidentKind.HardwareError, fatal ? IncidentSeverity.Critical : IncidentSeverity.Major, "WHEA",
            Loc.T(fatal ? "incident.whea.fatal" : "incident.whea.corrected"),
            Loc.T(fatal ? "incident.whea.fatal.why" : "incident.whea.corrected.why"),
            Details((Loc.T("incident.field.event"), $"WHEA-Logger {e.EventId}")));
    }

    private static Incident Disk(RawEvent e)
    {
        var key = e.EventId switch { 7 => "badblock", 11 => "controller", 153 => "retry", 55 => "filesystem", _ => "paging" };
        var severity = e.EventId is 7 or 55 ? IncidentSeverity.Critical : IncidentSeverity.Major;
        return new Incident(e.Time, IncidentKind.DiskError, severity, Fallback(e.Field(0)),
            Loc.T("incident.disk.title"), Loc.T("incident.disk." + key),
            Details((Loc.T("incident.field.device"), e.Field(0)), (Loc.T("incident.field.event"), $"{e.Provider} {e.EventId}")));
    }

    private static Incident Service(RawEvent e) => new(e.Time, IncidentKind.ServiceFailure, IncidentSeverity.Minor, Fallback(e.Field(0)),
        Loc.T("incident.service.title", Fallback(e.Field(0))), Loc.T("incident.service.why"),
        Details((Loc.T("incident.field.count"), e.Field(1))));

    private static Incident Display(RawEvent e) => new(e.Time, IncidentKind.DisplayReset, IncidentSeverity.Major, Fallback(e.Field(0)),
        Loc.T("incident.display.title"), Loc.T("incident.display.why"), Details((Loc.T("incident.field.driver"), e.Field(0))));

    private static string? NullIfEmpty(string value) => value.Length > 0 ? value : null;

    private static string Fallback(string value) => value.Length > 0 ? value : Loc.T("common.unknown");

    private static List<KeyValuePair<string, string>> Details(params (string Key, string Value)[] pairs) =>
        pairs.Where(p => p.Value.Length > 0).Select(p => new KeyValuePair<string, string>(p.Key, p.Value)).ToList();

    private static uint ParseHex(string text)
    {
        var token = text.Split(' ', '(')[0];
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) token = token[2..];
        return uint.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }
}
