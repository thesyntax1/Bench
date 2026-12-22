using Bench.Core.Localization;

namespace Bench.Core.Network;

/// <summary>
/// Walks the connection from the PC outwards and names the first link that is broken.
/// Later failures are consequences, so only the first one becomes the headline.
/// </summary>
public static class NetworkAnalyzer
{
    public const double SlowDnsMs = 150;
    public const double HighLatencyMs = 120;
    public const double HighJitterMs = 30;
    public const double SlowGatewayMs = 25;

    public static NetworkDiagnosis Diagnose(NetworkFacts f)
    {
        var steps = new List<NetworkStep>
        {
            f.AdapterName is null
                ? new(Loc.T("net.step.adapter"), Loc.T("net.adapter.none"), StepStatus.Failed)
                : new(Loc.T("net.step.adapter"), DescribeAdapter(f), StepStatus.Passed),
        };

        if (f.AdapterName is not null)
        {
            steps.Add(AddressStep(f));
            steps.Add(GatewayStep(f));
            steps.Add(DnsStep(f));
            steps.Add(InternetStep(f));
            steps.Add(QualityStep(f));
        }

        var (key, status) = Conclude(f);
        return new NetworkDiagnosis(status, Loc.T($"net.result.{key}.title"), Loc.T($"net.result.{key}.why"), steps, key is "dns" or "dnsslow");
    }

    private static (string Key, StepStatus Status) Conclude(NetworkFacts f)
    {
        if (f.AdapterName is null) return ("adapter", StepStatus.Failed);
        if (f.Address is null || f.IsSelfAssignedAddress) return ("address", StepStatus.Failed);

        var online = f.TcpMs is not null || f.Portal == PortalResult.Ok;
        if (f.Portal == PortalResult.Intercepted) return ("portal", StepStatus.Warning);
        if (!online)
        {
            if (f.Gateway is null) return ("gateway", StepStatus.Failed);
            // Many routers ignore ping, so silence there is only meaningful when nothing beyond it answers either.
            if (f.GatewayPing is { AnyReply: false } && f.PublicDnsReachable != true) return ("gateway", StepStatus.Failed);
            if (f.DnsError is not null && f.PublicDnsReachable == true) return ("dns", StepStatus.Failed);
            return ("internet", StepStatus.Failed);
        }

        if (f.DnsError is not null) return ("dns", StepStatus.Failed);
        if (f.GatewayPing is { AnyReply: true } g && (g.LossPercent >= 10 || g.AverageMs >= SlowGatewayMs)) return (f.IsWireless ? "wifi" : "local", StepStatus.Warning);
        if (f.InternetPing is { AnyReply: true } p)
        {
            if (p.LossPercent >= 10) return ("loss", StepStatus.Warning);
            if (p.AverageMs >= HighLatencyMs || p.JitterMs >= HighJitterMs) return ("latency", StepStatus.Warning);
        }

        return f.DnsMs >= SlowDnsMs ? ("dnsslow", StepStatus.Warning) : ("ok", StepStatus.Passed);
    }

    private static string DescribeAdapter(NetworkFacts f)
    {
        var speed = f.LinkSpeedBps > 0 ? Loc.T("net.adapter.speed", (f.LinkSpeedBps / 1_000_000d).ToString("0", Loc.Culture)) : "";
        return $"{f.AdapterName} · {Loc.T(f.IsWireless ? "net.adapter.wireless" : "net.adapter.wired")}{(speed.Length > 0 ? " · " + speed : "")}";
    }

    private static NetworkStep AddressStep(NetworkFacts f)
    {
        var title = Loc.T("net.step.address");
        if (f.Address is null) return new(title, Loc.T("net.address.none"), StepStatus.Failed);
        return f.IsSelfAssignedAddress
            ? new(title, Loc.T("net.address.self", f.Address), StepStatus.Failed)
            : new(title, f.Address, StepStatus.Passed);
    }

    private static NetworkStep GatewayStep(NetworkFacts f)
    {
        var title = Loc.T("net.step.gateway");
        if (f.Gateway is null) return new(title, Loc.T("net.gateway.none"), StepStatus.Failed);
        if (f.GatewayPing is not { } ping) return new(title, f.Gateway, StepStatus.Skipped);
        if (!ping.AnyReply)
        {
            var online = f.TcpMs is not null;
            return new(title, Loc.T(online ? "net.gateway.silent" : "net.gateway.noreply", f.Gateway), online ? StepStatus.Skipped : StepStatus.Failed);
        }

        var slow = ping.AverageMs >= SlowGatewayMs || ping.LossPercent >= 10;
        return new(title, Loc.T("net.gateway.ok", f.Gateway, Format.Milliseconds(ping.AverageMs), Format.Percent(ping.LossPercent)), slow ? StepStatus.Warning : StepStatus.Passed);
    }

    private static NetworkStep DnsStep(NetworkFacts f)
    {
        var title = Loc.T("net.step.dns");
        var servers = f.DnsServers.Count > 0 ? string.Join(", ", f.DnsServers.Take(2)) : Loc.T("common.unknown");
        if (f.DnsMs is { } ms)
            return new(title, Loc.T("net.dns.ok", Format.Milliseconds(ms), servers), ms >= SlowDnsMs ? StepStatus.Warning : StepStatus.Passed);
        if (f.DnsError is null) return new(title, Loc.T("net.skipped"), StepStatus.Skipped);
        return new(title, Loc.T(f.PublicDnsReachable == true ? "net.dns.failedPublicOk" : "net.dns.failed", servers), StepStatus.Failed);
    }

    private static NetworkStep InternetStep(NetworkFacts f)
    {
        var title = Loc.T("net.step.internet");
        if (f.Portal == PortalResult.Intercepted) return new(title, Loc.T("net.internet.portal"), StepStatus.Warning);
        if (f.TcpMs is { } ms) return new(title, Loc.T("net.internet.ok", Format.Milliseconds(ms)), StepStatus.Passed);
        return new(title, Loc.T("net.internet.failed"), StepStatus.Failed);
    }

    private static NetworkStep QualityStep(NetworkFacts f)
    {
        var title = Loc.T("net.step.quality");
        if (f.InternetPing is not { AnyReply: true } p) return new(title, Loc.T("net.quality.none"), StepStatus.Skipped);
        var poor = p.LossPercent >= 10 || p.AverageMs >= HighLatencyMs || p.JitterMs >= HighJitterMs;
        return new(title, Loc.T("net.quality.ok", Format.Milliseconds(p.AverageMs), Format.Milliseconds(p.JitterMs), Format.Percent(p.LossPercent)), poor ? StepStatus.Warning : StepStatus.Passed);
    }
}
