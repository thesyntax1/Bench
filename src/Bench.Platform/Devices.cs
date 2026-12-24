namespace Bench.Platform;

/// <summary>Reads devices and their properties.</summary>
internal static unsafe class Devices
{
    private const uint AllDevices = 0, IncludingUnplugged = 1;
    private const uint StringProperty = 0x12, FileTimeProperty = 0x10;

    private static readonly Guid DriverProperties = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6");
    public static readonly Native.DevicePropertyKey DriverDate = new(DriverProperties, 2);
    public static readonly Native.DevicePropertyKey DriverVersion = new(DriverProperties, 3);
    public static readonly Native.DevicePropertyKey DriverDescription = new(DriverProperties, 4);
    public static readonly Native.DevicePropertyKey DriverInf = new(DriverProperties, 5);
    public static readonly Native.DevicePropertyKey DriverProvider = new(DriverProperties, 9);
    public static readonly Native.DevicePropertyKey InstallDate = new(new Guid("83da6326-97a6-4088-9453-a1923f573b29"), 100);
    public static readonly Native.DevicePropertyKey Service = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 6);

    /// <summary>Ids of all devices Windows remembers. Null when it does not tell.</summary>
    public static string[]? Ids()
    {
        if (Native.CM_Get_Device_ID_List_Size(out var length, null, AllDevices) != 0 || length < 2) return null;
        var buffer = new char[length];
        fixed (char* start = buffer)
            if (Native.CM_Get_Device_ID_List(null, start, length, AllDevices) != 0) return null;
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <param name="plugged">Only devices that are connected now.</param>
    public static uint? Find(string id, bool plugged = false) =>
        Native.CM_Locate_DevNode(out var device, id, plugged ? 0 : IncludingUnplugged) == 0 ? device : null;

    public static string? Text(uint device, Native.DevicePropertyKey property)
    {
        var buffer = stackalloc char[512];
        uint size = 1024;
        if (Native.CM_Get_DevNode_Property(device, property, out var type, (byte*)buffer, ref size, 0) != 0 || type != StringProperty || size < 4) return null;
        var text = new string(buffer, 0, (int)size / sizeof(char)).TrimEnd('\0').Trim();
        return text.Length > 0 ? text : null;
    }

    public static DateTimeOffset? Time(uint device, Native.DevicePropertyKey property)
    {
        long time = 0;
        uint size = sizeof(long);
        return Native.CM_Get_DevNode_Property(device, property, out var type, (byte*)&time, ref size, 0) == 0 && type == FileTimeProperty && time > 0
            ? DateTimeOffset.FromFileTime(time)
            : null;
    }
}
