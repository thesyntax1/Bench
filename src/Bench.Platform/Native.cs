using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bench.Platform;

internal static class Native
{
    public const int SystemProcessInformation = 5;
    public const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [StructLayout(LayoutKind.Sequential)]
    public struct PowerStatus
    {
        public byte AcLine, BatteryFlag, BatteryPercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetSystemPowerStatus(out PowerStatus status);

    [DllImport("ntdll.dll")]
    public static extern unsafe int NtQuerySystemInformation(int infoClass, void* buffer, uint length, out uint returned);

    [DllImport("dnsapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DnsFlushResolverCache();

    [StructLayout(LayoutKind.Sequential)]
    public struct RecycleBinInfo
    {
        public int Size;
        public long Bytes;
        public long Items;
    }

    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)]
    public static extern int SHQueryRecycleBin(string? root, ref RecycleBinInfo info);

    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode)]
    public static extern int SHEmptyRecycleBin(nint window, string? root, uint flags);

    /// <summary>
    /// Leading part of SYSTEM_PROCESS_INFORMATION. The layout is identical on x64 and ARM64,
    /// the only architectures the product is built for.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation
    {
        public uint NextEntryOffset;
        public uint NumberOfThreads;
        public long WorkingSetPrivateSize;
        public uint HardFaultCount;
        public uint NumberOfThreadsHighWatermark;
        public ulong CycleTime;
        public long CreateTime;
        public long UserTime;
        public long KernelTime;
        public ushort ImageNameLength;
        public ushort ImageNameMaximumLength;
        public nint ImageNameBuffer;
        public int BasePriority;
        public nint UniqueProcessId;
        public nint InheritedFromUniqueProcessId;
        public uint HandleCount;
        public uint SessionId;
        public nuint UniqueProcessKey;
        public nuint PeakVirtualSize;
        public nuint VirtualSize;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivatePageCount;
        public long ReadOperationCount;
        public long WriteOperationCount;
        public long OtherOperationCount;
        public long ReadTransferCount;
        public long WriteTransferCount;
        public long OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public readonly struct DevicePropertyKey(Guid category, uint id)
    {
        private readonly Guid _category = category;
        private readonly uint _id = id;
    }

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int CM_Get_Device_ID_List_Size(out uint length, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern unsafe int CM_Get_Device_ID_List(string? filter, char* buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int CM_Locate_DevNode(out uint device, string id, uint flags);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW", ExactSpelling = true)]
    public static extern unsafe int CM_Get_DevNode_Property(uint device, in DevicePropertyKey key, out uint type, byte* buffer, ref uint size, uint flags);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryUnbiasedInterruptTime(out ulong time);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern unsafe bool DeviceIoControl(SafeFileHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint returned, nint overlapped);

    /// <summary>DISK_PERFORMANCE. Times are in units of 100 ns.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct DiskPerformance
    {
        public long BytesRead, BytesWritten, ReadTime, WriteTime, IdleTime;
        public uint ReadCount, WriteCount, QueueDepth, SplitCount;
        public long QueryTime;
        public uint StorageDeviceNumber;
        public fixed char StorageManagerName[8];
    }

    /// <summary>SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION. Kernel time includes idle, DPC and interrupt time.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessorPerformance
    {
        public long IdleTime, KernelTime, UserTime, DpcTime, InterruptTime;
        public uint InterruptCount;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    public delegate bool WindowCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(WindowCallback callback, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsHungAppWindow(nint window);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", ExactSpelling = true)]
    public static extern unsafe int GetClassName(nint window, char* name, int size);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    /// <summary>USER_INFO_3.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct UserInfo
    {
        public nint Name, Password;
        public uint PasswordAge, Privilege;
        public nint HomeFolder, Comment;
        public uint Flags;
        public nint ScriptPath;
        public uint OperatorFlags;
        public nint FullName, UserComment, Parameters, Workstations;
        public uint LastLogon, LastLogoff, Expires, MaxStorage, UnitsPerWeek;
        public nint LogonHours;
        public uint BadPasswords, Logons;
        public nint LogonServer;
        public uint Country, CodePage, Rid, PrimaryGroup;
        public nint Profile, HomeDrive;
        public uint PasswordExpired;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int NetUserEnum(string? server, uint level, uint filter, out nint buffer, uint maxLength, out uint read, out uint total, nint resume);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    public static extern int NetApiBufferFree(nint buffer);

    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileNameW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern unsafe nint FindFirstFileName(string path, uint flags, ref uint length, char* name);

    [DllImport("kernel32.dll", EntryPoint = "FindNextFileNameW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern unsafe bool FindNextFileName(nint find, ref uint length, char* name);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FindClose(nint find);

    /// <summary>SP_DEVINFO_DATA.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DeviceInfo
    {
        public int Size;
        public Guid Class;
        public uint Instance;
        public nint Reserved;
    }

    /// <summary>SP_DEVINSTALL_PARAMS. Passed by address like the two below: by reference .NET would convert the characters to one byte each.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct DeviceInstallParameters
    {
        public int Size;
        public uint Flags, FlagsEx;
        public nint Window, FileCallback, FileContext, FileQueue, ClassReserved;
        public uint Reserved;
        public fixed char DriverPath[260];
    }

    /// <summary>SP_DRVINFO_DATA_V2.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct DriverInfo
    {
        public int Size;
        public uint Type;
        public nint Reserved;
        public fixed char Description[256];
        public fixed char Manufacturer[256];
        public fixed char Provider[256];
        public System.Runtime.InteropServices.ComTypes.FILETIME Date;
        public ulong Version;
    }

    /// <summary>SP_DRVINFO_DETAIL_DATA without the list of hardware ids that follows it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct DriverDetail
    {
        public int Size;
        public System.Runtime.InteropServices.ComTypes.FILETIME Date;
        public uint CompatibleOffset, CompatibleLength;
        public nint Reserved;
        public fixed char Section[256];
        public fixed char Inf[260];
        public fixed char Description[256];
        public char FirstHardwareId;
    }

    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    public static extern nint SetupDiCreateDeviceInfoList(nint setupClass, nint window);

    [DllImport("setupapi.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiDestroyDeviceInfoList(nint set);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiOpenDeviceInfoW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiOpenDeviceInfo(nint set, string id, nint window, uint flags, ref DeviceInfo device);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInstallParamsW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern unsafe bool SetupDiGetDeviceInstallParams(nint set, ref DeviceInfo device, DeviceInstallParameters* parameters);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiSetDeviceInstallParamsW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern unsafe bool SetupDiSetDeviceInstallParams(nint set, ref DeviceInfo device, DeviceInstallParameters* parameters);

    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiBuildDriverInfoList(nint set, ref DeviceInfo device, uint type);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiEnumDriverInfoW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern unsafe bool SetupDiEnumDriverInfo(nint set, ref DeviceInfo device, uint type, uint index, DriverInfo* driver);

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDriverInfoDetailW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern unsafe bool SetupDiGetDriverInfoDetail(nint set, ref DeviceInfo device, DriverInfo* driver, DriverDetail* detail, int size, out int needed);

    [DllImport("newdev.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern unsafe bool DiInstallDevice(nint window, nint set, ref DeviceInfo device, DriverInfo* driver, uint flags, [MarshalAs(UnmanagedType.Bool)] out bool restart);

    /// <summary>SERVICE_STATUS.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ServiceStatus
    {
        public uint Type, State, Accepted, ExitCode, SpecificExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint OpenService(nint manager, string name, uint access);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseServiceHandle(nint handle);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ControlService(nint service, uint control, out ServiceStatus status);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryServiceStatus(nint service, out ServiceStatus status);

    [DllImport("advapi32.dll", EntryPoint = "StartServiceW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool StartService(nint service, int count, nint arguments);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ChangeServiceConfig(nint service, uint type, uint start, uint errorControl, string? path, string? group, nint tag, string? dependencies, string? account, string? password, string? displayName);

    public const uint KeepAwake = 0x80000001;
    public const uint AllowSleep = 0x80000000;

    /// <summary>Applies to the calling thread until it is changed or the thread ends.</summary>
    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint state);

    [DllImport("dxgi.dll")]
    public static extern int CreateDXGIFactory1(in Guid id, out nint factory);

    [DllImport("d3d11.dll")]
    public static extern unsafe int D3D11CreateDevice(nint adapter, int type, nint software, uint flags, uint* levels, uint levelCount, uint sdk, out nint device, out uint level, out nint context);

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi, BestFitMapping = false)]
    public static extern unsafe int D3DCompile(byte* source, nuint length, string? name, nint defines, nint include, string entry, string target, uint flags, uint effectFlags, out nint code, out nint messages);
}
