using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Localization;
using Bench.Core.Security;

namespace Bench.App.ViewModels;

public sealed record SecurityRow(SecurityTopic Topic, string Name, string Status, string Detail, string Why, string Suggestion, ResultLevel Level, bool CanOpen) : Row;

public sealed class SecurityViewModel : PageViewModel
{
    /// <summary>The Windows screen for each setting. Secure Boot is set outside Windows and has none.</summary>
    private static readonly Dictionary<SecurityTopic, string> Settings = new()
    {
        [SecurityTopic.Antivirus] = "windowsdefender://threat",
        [SecurityTopic.Firewall] = "windowsdefender://network",
        [SecurityTopic.Support] = "ms-settings:windowsupdate",
        [SecurityTopic.Updates] = "ms-settings:windowsupdate",
        [SecurityTopic.Accounts] = "ms-settings:otherusers",
        [SecurityTopic.Consent] = "UserAccountControlSettings.exe",
        [SecurityTopic.SignIn] = "netplwiz.exe",
        [SecurityTopic.RemoteDesktop] = "ms-settings:remotedesktop",
        [SecurityTopic.FileSharing] = "optionalfeatures.exe",
        [SecurityTopic.Encryption] = "ms-settings:deviceencryption",
    };

    public SecurityViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Refresh = Command(services.Diagnostics.RefreshAsync);
        Open = Command<SecurityRow>(r =>
        {
            AppServices.Open(Settings[r.Topic]);
            return Task.CompletedTask;
        });
    }

    public AsyncCommand Refresh { get; }
    public AsyncCommand Open { get; }
    public string Headline { get; private set => Set(ref field, value); } = Loc.T("security.checking");
    public string Unread { get; private set => Set(ref field, value); } = "";
    public IReadOnlyList<SecurityRow> Rows { get; private set => Set(ref field, value); } = [];

    public override void OnShown() => Show();

    public override void OnFactsChanged() => Show();

    private void Show()
    {
        if (Services.Diagnostics.Facts is not { } facts) return;
        Rows = facts.Security.Select(c => new SecurityRow(c.Topic, c.Name, c.Status,
            string.Join(" · ", new[] { c.Detail, c.Accounts }.Where(t => t.Length > 0)), c.Why, c.Suggestion, c.Level switch
            {
                SecurityLevel.Good => ResultLevel.Good,
                SecurityLevel.Attention => ResultLevel.Warning,
                SecurityLevel.Critical => ResultLevel.Bad,
                _ => ResultLevel.Unknown,
            }, c.Suggestion.Length > 0 && Settings.ContainsKey(c.Topic))).ToList();
        var open = facts.Security.Count(c => c.Level is SecurityLevel.Attention or SecurityLevel.Critical);
        Headline = open switch
        {
            0 => Loc.T("security.clear"),
            1 => Loc.T("security.one"),
            _ => Loc.T("security.many", open),
        };
        var unread = facts.Security.Count(c => c.Level == SecurityLevel.Unknown);
        Unread = unread > 0 ? Loc.T("security.unread", unread) : "";
    }
}
