using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Bench.Core.Security;
using Microsoft.Win32;
using static Bench.Platform.Wmi;

namespace Bench.Platform;

/// <summary>Reads security settings. Everything here works without administrator rights and changes nothing.</summary>
public sealed class SecurityProbe : ISecurityProbe
{
    private const string Policies = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string Version = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string TerminalServer = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
    private const string TerminalPolicy = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";

    public SecurityState Read()
    {
        var automatic = Value(Version + @"\Winlogon", "AutoAdminLogon") as string == "1";
        return new SecurityState
        {
            Build = Environment.OSVersion.Version.Build,
            Edition = Value(Version, "InstallationType") as string is "Client" ? Value(Version, "EditionID") as string ?? "" : "",
            LastUpdate = ReadLastUpdate(),
            Antivirus = ReadProducts("AntiVirusProduct") ?? ReadDefender(),
            Firewalls = ReadProducts("FirewallProduct"),
            FirewallProfiles = ReadFirewall(),
            Encryption = ReadEncryption(),
            SecureBoot = Value(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") is int boot ? boot != 0 : null,
            RemoteDesktop = (Value(TerminalPolicy, "fDenyTSConnections") ?? Value(TerminalServer, "fDenyTSConnections")) is int denied ? denied == 0 : null,
            NetworkLogon = (Value(TerminalPolicy, "UserAuthentication") ?? Value(TerminalServer + @"\WinStations\RDP-Tcp", "UserAuthentication")) is not 0,
            Accounts = ReadAccounts(),
            AsksBeforeChanges = Value(Policies, "EnableLUA") is not 0 && Value(Policies, "ConsentPromptBehaviorAdmin") is not 0,
            AutomaticLogon = automatic,
            // Only whether there is one. The password itself is never kept.
            PasswordInRegistry = automatic && Value(Version + @"\Winlogon", "DefaultPassword") is string { Length: > 0 },
            // The driver exists only while the optional feature is installed; 4 means disabled.
            OldFileSharing = Value(@"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start") is int start && start != 4,
        };
    }

    private static object? Value(string path, string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key?.GetValue(name);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static DateTimeOffset? ReadLastUpdate()
    {
        var dates = (Query(@"root\cimv2", "SELECT InstalledOn FROM Win32_QuickFixEngineering") ?? []).Select(r => ParseDate(Text(r, "InstalledOn"))).OfType<DateTimeOffset>().ToList();
        return dates.Count > 0 ? dates.Max() : null;
    }

    /// <summary>Windows writes this date in the American form, or as a hexadecimal file time on some systems.</summary>
    internal static DateTimeOffset? ParseDate(string text)
    {
        if (DateTime.TryParseExact(text, "M/d/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date)) return date;
        return text.Length == 16 && long.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var time) && time > 0 ? DateTimeOffset.FromFileTime(time) : null;
    }

    /// <summary>Products registered with Windows Security. Null on Windows Server, which has no such list.</summary>
    private static List<SecurityProduct>? ReadProducts(string type)
    {
        const int stateMask = 0xF000, active = 0x1000, outdatedMask = 0xF0;
        var rows = Query(@"root\SecurityCenter2", $"SELECT displayName, productState FROM {type}");
        return rows is { Count: > 0 }
            ? rows.Select(r => (Name: Text(r, "displayName"), State: (int)(Number(r, "productState") ?? 0)))
                .Select(p => new SecurityProduct(p.Name, (p.State & stateMask) == active, (p.State & outdatedMask) == 0)).ToList()
            : null;
    }

    private static List<SecurityProduct>? ReadDefender()
    {
        const int maxAge = 7;
        var row = Query(@"root\Microsoft\Windows\Defender", "SELECT RealTimeProtectionEnabled, AntivirusSignatureAge FROM MSFT_MpComputerStatus")?.FirstOrDefault();
        return row is null ? null : [new SecurityProduct("Microsoft Defender", Text(row, "RealTimeProtectionEnabled") == "True", Number(row, "AntivirusSignatureAge") is not > maxAge)];
    }

    private static List<bool>? ReadFirewall() => WithObject<List<bool>>("HNetCfg.FwPolicy2", policy =>
        new[] { 1, 2, 4 }.Select(profile => Get(policy, "FirewallEnabled", profile) is true).ToList());

    /// <summary>What Explorer shows as the lock on the drive. The BitLocker interface itself needs administrator rights.</summary>
    private static DriveEncryption ReadEncryption()
    {
        var state = DriveEncryption.Unknown;
        var thread = new Thread(() => state = WithObject<object>("Shell.Application", shell =>
        {
            var folder = Call(shell, "NameSpace", Path.GetPathRoot(Environment.SystemDirectory)!);
            var drive = folder is null ? null : Get(folder, "Self");
            return drive is null ? null : Call(drive, "ExtendedProperty", "System.Volume.BitLockerProtection");
        }) is { } value ? Convert.ToInt32(value, CultureInfo.InvariantCulture) switch
        {
            1 => DriveEncryption.On,
            2 => DriveEncryption.Off,
            3 or 4 => DriveEncryption.Changing,
            5 => DriveEncryption.Suspended,
            _ => DriveEncryption.Unknown,
        } : DriveEncryption.Unknown) { IsBackground = true };
        // Shell objects expect a single-threaded apartment.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(TimeSpan.FromSeconds(8)) ? state : DriveEncryption.Unknown;
    }

    private static T? WithObject<T>(string id, Func<object, T?> read) where T : class
    {
        if (Type.GetTypeFromProgID(id) is not { } type) return null;
        object? instance = null;
        try
        {
            instance = Activator.CreateInstance(type);
            return instance is null ? null : read(instance);
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or MissingMemberException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (instance is not null) Marshal.FinalReleaseComObject(instance);
        }
    }

    private static object? Get(object target, string name, params object[] arguments) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, arguments, CultureInfo.InvariantCulture);

    private static object? Call(object target, string name, params object[] arguments) =>
        target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, arguments, CultureInfo.InvariantCulture);

    private static List<LocalAccount>? ReadAccounts()
    {
        const uint details = 3, normalAccounts = 2, allAtOnce = uint.MaxValue, disabled = 2, administrator = 2;
        if (Native.NetUserEnum(null, details, normalAccounts, out var buffer, allAtOnce, out var count, out _, 0) != 0) return null;
        try
        {
            var size = Marshal.SizeOf<Native.UserInfo>();
            return Enumerable.Range(0, (int)count).Select(i => Marshal.PtrToStructure<Native.UserInfo>(buffer + i * size))
                .Where(u => (u.Flags & disabled) == 0)
                .Select(u => new LocalAccount(Marshal.PtrToStringUni(u.Name) ?? "", u.Privilege == administrator, u.Rid, u.LastLogon > 0 ? DateTimeOffset.FromUnixTimeSeconds(u.LastLogon) : null))
                .ToList();
        }
        finally
        {
            _ = Native.NetApiBufferFree(buffer);
        }
    }
}
