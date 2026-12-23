namespace Bench.Core.Events;

/// <summary>Names of blue screen codes and what they usually point to.</summary>
public static class StopCodes
{
    private static readonly Dictionary<uint, (string Name, string Hint)> Known = new()
    {
        [0x0A] = ("IRQL_NOT_LESS_OR_EQUAL", "driver"), [0x18] = ("REFERENCE_BY_POINTER", "driver"), [0x19] = ("BAD_POOL_HEADER", "driver"),
        [0x1A] = ("MEMORY_MANAGEMENT", "memory"), [0x1E] = ("KMODE_EXCEPTION_NOT_HANDLED", "driver"), [0x24] = ("NTFS_FILE_SYSTEM", "disk"),
        [0x3B] = ("SYSTEM_SERVICE_EXCEPTION", "driver"), [0x4E] = ("PFN_LIST_CORRUPT", "memory"), [0x50] = ("PAGE_FAULT_IN_NONPAGED_AREA", "memory"),
        [0x7A] = ("KERNEL_DATA_INPAGE_ERROR", "disk"), [0x7B] = ("INACCESSIBLE_BOOT_DEVICE", "disk"),
        [0x7E] = ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "driver"), [0x8E] = ("KERNEL_MODE_EXCEPTION_NOT_HANDLED", "driver"),
        [0x9C] = ("MACHINE_CHECK_EXCEPTION", "hardware"), [0x9F] = ("DRIVER_POWER_STATE_FAILURE", "driver"),
        [0xA0] = ("INTERNAL_POWER_ERROR", "driver"), [0xBE] = ("ATTEMPTED_WRITE_TO_READONLY_MEMORY", "driver"), [0xC2] = ("BAD_POOL_CALLER", "driver"),
        [0xC4] = ("DRIVER_VERIFIER_DETECTED_VIOLATION", "driver"), [0xC5] = ("DRIVER_CORRUPTED_EXPOOL", "driver"),
        [0xCE] = ("DRIVER_UNLOADED_WITHOUT_CANCELLING_PENDING_OPERATIONS", "driver"), [0xD1] = ("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "driver"),
        [0xD5] = ("DRIVER_PAGE_FAULT_IN_FREED_SPECIAL_POOL", "driver"), [0xD6] = ("DRIVER_PAGE_FAULT_BEYOND_END_OF_ALLOCATION", "driver"),
        [0xEF] = ("CRITICAL_PROCESS_DIED", "system"), [0xF7] = ("DRIVER_OVERRAN_STACK_BUFFER", "driver"),
        [0xFC] = ("ATTEMPTED_EXECUTE_OF_NOEXECUTE_MEMORY", "driver"), [0x101] = ("CLOCK_WATCHDOG_TIMEOUT", "hardware"),
        [0x109] = ("CRITICAL_STRUCTURE_CORRUPTION", "memory"), [0x10D] = ("WDF_VIOLATION", "driver"), [0x10E] = ("VIDEO_MEMORY_MANAGEMENT_INTERNAL", "gpu"),
        [0x116] = ("VIDEO_TDR_FAILURE", "gpu"), [0x117] = ("VIDEO_TDR_TIMEOUT_DETECTED", "gpu"), [0x119] = ("VIDEO_SCHEDULER_INTERNAL_ERROR", "gpu"),
        [0x124] = ("WHEA_UNCORRECTABLE_ERROR", "hardware"), [0x12B] = ("FAULTY_HARDWARE_CORRUPTED_PAGE", "hardware"),
        [0x133] = ("DPC_WATCHDOG_VIOLATION", "driver"), [0x139] = ("KERNEL_SECURITY_CHECK_FAILURE", "driver"),
        [0x13A] = ("KERNEL_MODE_HEAP_CORRUPTION", "driver"), [0x154] = ("UNEXPECTED_STORE_EXCEPTION", "disk"),
        [0x1A9] = ("KERNEL_AUTO_BOOST_INVALID_LOCK_RELEASE", "driver"),
    };

    /// <summary>Windows marks some codes with a leading 1 when it writes a small dump, for example 0x1000007E.</summary>
    public static uint Normalize(uint code) => code >> 28 == 1 ? code & 0x0FFFFFFF : code;

    /// <summary>The documented name, or the number when it is not a common code.</summary>
    public static string Name(uint code) => Known.TryGetValue(Normalize(code), out var info) ? info.Name : $"0x{code:X8}";

    /// <summary>"driver", "memory", "disk", "hardware", "gpu" or "system"; "unknown" for uncommon codes.</summary>
    public static string Hint(uint code) => Known.TryGetValue(Normalize(code), out var info) ? info.Hint : "unknown";

    /// <summary>True for stop codes that point to failing hardware rather than to software.</summary>
    public static bool IsHardware(string name) => Known.Values.Any(c => c.Name == name && c.Hint is "hardware" or "disk");
}
