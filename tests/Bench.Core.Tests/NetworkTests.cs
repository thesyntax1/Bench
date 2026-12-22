using Bench.Core.Localization;
using Bench.Core.Network;

namespace Bench.Core.Tests;

public class NetworkTests
{
    private static readonly NetworkFacts Healthy = new()
    {
        AdapterName = "Ethernet", LinkSpeedBps = 1_000_000_000, Address = "192.168.1.5", Gateway = "192.168.1.1", GatewayPing = new(10, 10, 1, 0.2, 2),
        DnsServers = ["192.168.1.1"], DnsMs = 12, TcpMs = 15, Portal = PortalResult.Ok, InternetPing = new(10, 10, 14, 2, 20),
    };

    private static readonly LatencyStats Silent = new(10, 0, 0, 0, 0);

    public NetworkTests() => Language.English();

    public static TheoryData<string, NetworkFacts> Cases => new()
    {
        { "ok", Healthy },
        { "ok", Healthy with { GatewayPing = Silent } }, // routers often ignore ping
        { "adapter", new NetworkFacts() },
        { "address", Healthy with { Address = "169.254.3.4", IsSelfAssignedAddress = true } },
        { "portal", Healthy with { Portal = PortalResult.Intercepted } },
        { "gateway", Healthy with { GatewayPing = Silent, TcpMs = null, Portal = PortalResult.Failed, DnsMs = null, DnsError = "timeout", PublicDnsReachable = false } },
        { "internet", Healthy with { TcpMs = null, Portal = PortalResult.Failed, DnsMs = null, DnsError = "timeout", PublicDnsReachable = false } },
        { "dns", Healthy with { TcpMs = null, Portal = PortalResult.Failed, DnsMs = null, DnsError = "timeout", PublicDnsReachable = true } },
        { "dns", Healthy with { DnsMs = null, DnsError = "timeout", PublicDnsReachable = true } },
        { "dnsslow", Healthy with { DnsMs = 400 } },
        { "wifi", Healthy with { IsWireless = true, GatewayPing = new(10, 7, 40, 20, 90) } },
        { "local", Healthy with { GatewayPing = new(10, 7, 40, 20, 90) } },
        { "loss", Healthy with { InternetPing = new(10, 8, 20, 2, 25) } },
        { "latency", Healthy with { InternetPing = new(10, 10, 200, 2, 250) } },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void First_broken_link_becomes_the_diagnosis(string expected, NetworkFacts facts)
    {
        var diagnosis = NetworkAnalyzer.Diagnose(facts);
        Assert.Equal(Loc.T($"net.result.{expected}.title"), diagnosis.Headline);
        Assert.Equal(expected is "dns" or "dnsslow", diagnosis.SuggestDnsFlush);
    }

    [Fact]
    public void Lost_replies_count_as_loss_but_not_as_latency()
    {
        var stats = LatencyStats.From([10, null, 20, 30]);
        Assert.Equal(25, stats.LossPercent);
        Assert.Equal(20, stats.AverageMs);
        Assert.Equal(10, stats.JitterMs);
        Assert.False(LatencyStats.From([null, null]).AnyReply);
    }

    [Fact]
    public void Dns_query_is_well_formed_and_foreign_answers_are_rejected()
    {
        var query = DnsQuery.Build("example.com", 0x1234);
        Assert.Equal(29, query.Length);
        Assert.Equal(7, query[12]);
        byte[] answer = [0x12, 0x34, 0x81, 0x80, 0, 1, 0, 1, 0, 0, 0, 0];
        Assert.True(DnsQuery.IsSuccessfulAnswer(answer, 0x1234));
        Assert.False(DnsQuery.IsSuccessfulAnswer(answer, 0x9999));
        Assert.False(DnsQuery.IsSuccessfulAnswer(answer.AsSpan(0, 6), 0x1234));
        Assert.Throws<ArgumentException>(() => DnsQuery.Build("a..b", 1));
    }
}
