using Bench.Core.Localization;

namespace Bench.Core.Security;

public sealed record SecurityProduct(string Name, bool Active, bool UpToDate);

public enum DriveEncryption { Unknown, On, Off, Changing, Suspended }

public sealed record LocalAccount(string Name, bool IsAdministrator, uint Rid, DateTimeOffset? LastLogon);

/// <summary>
/// Security settings exactly as Windows reports them. Null means "not readable here", which is never treated as unsafe.
/// </summary>
public sealed record SecurityState
{
    public static readonly SecurityState Unknown = new();

    public int Build { get; init; }

    /// <summary>Internal edition name, for example "Core" or "Professional". Empty for Windows Server.</summary>
    public string Edition { get; init; } = "";
    public DateTimeOffset? LastUpdate { get; init; }
    public IReadOnlyList<SecurityProduct>? Antivirus { get; init; }
    public IReadOnlyList<SecurityProduct>? Firewalls { get; init; }

    /// <summary>State of the Windows firewall in the domain, private and public profile.</summary>
    public IReadOnlyList<bool>? FirewallProfiles { get; init; }
    public DriveEncryption Encryption { get; init; }

    /// <summary>Null when the PC starts without UEFI and therefore has no Secure Boot at all.</summary>
    public bool? SecureBoot { get; init; }
    public bool? RemoteDesktop { get; init; }

    /// <summary>Remote Desktop asks for the password before it opens a session.</summary>
    public bool NetworkLogon { get; init; }

    /// <summary>Accounts of this PC that can sign in.</summary>
    public IReadOnlyList<LocalAccount>? Accounts { get; init; }
    public bool? AsksBeforeChanges { get; init; }
    public bool AutomaticLogon { get; init; }
    public bool PasswordInRegistry { get; init; }
    public bool OldFileSharing { get; init; }
}

public enum SecurityTopic { Antivirus, Firewall, Support, Updates, Accounts, Consent, SignIn, RemoteDesktop, FileSharing, Encryption, SecureBoot }

public enum SecurityLevel { Unknown, Good, Info, Attention, Critical }

/// <param name="State">Selects the texts, for example "off".</param>
/// <param name="Detail">What was measured. Never contains account names.</param>
/// <param name="Accounts">Account names, shown on the page only and left out of shared reports.</param>
public sealed record SecurityCheck(SecurityTopic Topic, SecurityLevel Level, string State, string Detail = "", string Accounts = "")
{
    public string Name => Loc.T("security.topic." + Topic);

    public string Status => Loc.T($"security.{Topic}.{State}");

    /// <summary>Why it matters. Empty when there is nothing to do.</summary>
    public string Why => Level is SecurityLevel.Good or SecurityLevel.Unknown ? "" : Loc.T($"security.why.{Topic}");

    public string Suggestion => Level is SecurityLevel.Good or SecurityLevel.Unknown ? "" : Loc.T($"security.do.{Topic}");
}

public interface ISecurityProbe
{
    SecurityState Read();
}
