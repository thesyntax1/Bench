using Bench.Core.Localization;

namespace Bench.Core.Security;

/// <summary>
/// Judges the security settings by fixed rules (docs/diagnostics.md). Only settings that leave the PC open now are
/// marked; settings that may well be intended are shown as information.
/// </summary>
public static class SecurityAudit
{
    private const uint AdministratorRid = 500, GuestRid = 501;
    private static readonly TimeSpan UpdatesDue = TimeSpan.FromDays(60);
    private static readonly TimeSpan SupportWarning = TimeSpan.FromDays(60);

    /// <summary>One result per topic, the ones that need attention first.</summary>
    public static IReadOnlyList<SecurityCheck> Evaluate(SecurityState s, bool isPortable, DateTimeOffset now) =>
        new[]
        {
            Antivirus(s), Firewall(s), Support(s, now), Updates(s, now), Accounts(s), Consent(s), SignIn(s), RemoteDesktop(s), FileSharing(s), Encryption(s, isPortable), SecureBoot(s),
        }.OrderByDescending(c => c.Level is SecurityLevel.Unknown ? -1 : (int)c.Level).ToList();

    private static SecurityCheck Antivirus(SecurityState s)
    {
        const SecurityTopic topic = SecurityTopic.Antivirus;
        if (s.Antivirus is not { } products) return new(topic, SecurityLevel.Unknown, "unknown");
        var active = products.Where(p => p.Active).ToList();
        if (active.Count == 0) return new(topic, SecurityLevel.Critical, "off", Names(products));
        return active.Any(p => p.UpToDate)
            ? new(topic, SecurityLevel.Good, "on", Names(active))
            : new(topic, SecurityLevel.Attention, "outdated", Names(active));
    }

    private static SecurityCheck Firewall(SecurityState s)
    {
        const SecurityTopic topic = SecurityTopic.Firewall;
        if (s.Firewalls?.Where(f => f.Active).ToList() is { Count: > 0 } others) return new(topic, SecurityLevel.Good, "on", Names(others));
        if (s.FirewallProfiles is not { Count: > 0 } profiles) return new(topic, SecurityLevel.Unknown, "unknown");
        if (profiles.All(on => on)) return new(topic, SecurityLevel.Good, "on");
        return profiles.Any(on => on) ? new(topic, SecurityLevel.Attention, "partly") : new(topic, SecurityLevel.Critical, "off");
    }

    private static SecurityCheck Support(SecurityState s, DateTimeOffset now)
    {
        const SecurityTopic topic = SecurityTopic.Support;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        if (WindowsSupport.End(s.Build, s.Edition) is not { } end) return new(topic, SecurityLevel.Unknown, "unknown");
        var date = Loc.T(today <= end ? "security.until" : "security.since", Date(end));
        if (today <= end) return end.DayNumber - today.DayNumber <= SupportWarning.TotalDays ? new(topic, SecurityLevel.Info, "ending", date) : new(topic, SecurityLevel.Good, "on", date);
        // An update that arrived a month or more after the end means that the PC is in the extended programme.
        var extended = s.Build == WindowsSupport.Windows10 && today <= WindowsSupport.ExtendedEnd
            && s.LastUpdate is { } last && DateOnly.FromDateTime(last.LocalDateTime) > end.AddDays(30) && now - last < UpdatesDue;
        return extended ? new(topic, SecurityLevel.Info, "extended", Loc.T("security.until", Date(WindowsSupport.ExtendedEnd))) : new(topic, SecurityLevel.Critical, "ended", date);
    }

    private static SecurityCheck Updates(SecurityState s, DateTimeOffset now)
    {
        const SecurityTopic topic = SecurityTopic.Updates;
        if (s.LastUpdate is not { } last) return new(topic, SecurityLevel.Unknown, "unknown");
        var date = Loc.T("security.last", Date(DateOnly.FromDateTime(last.LocalDateTime)));
        // Windows publishes security updates every month.
        return now - last < UpdatesDue ? new(topic, SecurityLevel.Good, "on", date) : new(topic, SecurityLevel.Attention, "due", date);
    }

    private static SecurityCheck Accounts(SecurityState s)
    {
        const SecurityTopic topic = SecurityTopic.Accounts;
        if (s.Accounts is not { } accounts) return new(topic, SecurityLevel.Unknown, "unknown");
        if (accounts.Any(a => a.Rid == GuestRid)) return new(topic, SecurityLevel.Attention, "guest");
        var admins = accounts.Where(a => a.IsAdministrator).ToList();
        var names = string.Join(", ", admins.Select(a => a.LastLogon is { } time ? Loc.T("security.account", a.Name, Format.Date(time)) : a.Name));
        if (admins.Any(a => a.Rid == AdministratorRid)) return new(topic, SecurityLevel.Attention, "builtin", "", names);
        return admins.Count > 1 ? new(topic, SecurityLevel.Info, "several", "", names) : new(topic, SecurityLevel.Good, "one");
    }

    private static SecurityCheck Consent(SecurityState s) => s.AsksBeforeChanges switch
    {
        null => new(SecurityTopic.Consent, SecurityLevel.Unknown, "unknown"),
        true => new(SecurityTopic.Consent, SecurityLevel.Good, "on"),
        false => new(SecurityTopic.Consent, SecurityLevel.Attention, "off"),
    };

    private static SecurityCheck SignIn(SecurityState s) => s switch
    {
        { AutomaticLogon: true, PasswordInRegistry: true } => new(SecurityTopic.SignIn, SecurityLevel.Attention, "stored"),
        { AutomaticLogon: true } => new(SecurityTopic.SignIn, SecurityLevel.Info, "automatic"),
        _ => new(SecurityTopic.SignIn, SecurityLevel.Good, "asks"),
    };

    private static SecurityCheck RemoteDesktop(SecurityState s) => s.RemoteDesktop switch
    {
        null => new(SecurityTopic.RemoteDesktop, SecurityLevel.Unknown, "unknown"),
        false => new(SecurityTopic.RemoteDesktop, SecurityLevel.Good, "off"),
        true => s.NetworkLogon ? new(SecurityTopic.RemoteDesktop, SecurityLevel.Info, "on") : new(SecurityTopic.RemoteDesktop, SecurityLevel.Attention, "open"),
    };

    private static SecurityCheck FileSharing(SecurityState s) => s.OldFileSharing
        ? new(SecurityTopic.FileSharing, SecurityLevel.Attention, "on")
        : new(SecurityTopic.FileSharing, SecurityLevel.Good, "off");

    private static SecurityCheck Encryption(SecurityState s, bool isPortable) => s.Encryption switch
    {
        DriveEncryption.On => new(SecurityTopic.Encryption, SecurityLevel.Good, "on"),
        DriveEncryption.Changing => new(SecurityTopic.Encryption, SecurityLevel.Info, "changing"),
        DriveEncryption.Suspended => new(SecurityTopic.Encryption, SecurityLevel.Attention, "suspended"),
        // A laptop can be lost with all its files; a desktop rarely leaves the house.
        DriveEncryption.Off => new(SecurityTopic.Encryption, isPortable ? SecurityLevel.Attention : SecurityLevel.Info, "off"),
        _ => new(SecurityTopic.Encryption, SecurityLevel.Unknown, "unknown"),
    };

    private static SecurityCheck SecureBoot(SecurityState s) => s.SecureBoot switch
    {
        true => new(SecurityTopic.SecureBoot, SecurityLevel.Good, "on"),
        false => new(SecurityTopic.SecureBoot, SecurityLevel.Info, "off"),
        null => new(SecurityTopic.SecureBoot, SecurityLevel.Unknown, "unknown"),
    };

    private static string Names(IEnumerable<SecurityProduct> products) => string.Join(", ", products.Select(p => p.Name));

    private static string Date(DateOnly date) => Format.Date(new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue)));
}
