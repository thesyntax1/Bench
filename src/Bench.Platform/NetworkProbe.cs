using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Bench.Core.Localization;
using Bench.Core.Network;

namespace Bench.Platform;

/// <summary>
/// Active connection test. Runs only when the user starts it. The hosts it contacts are listed in the UI:
/// Microsoft's connectivity check and Cloudflare's public resolver.
/// </summary>
public sealed class NetworkProbe : INetworkProbe
{
    public const string CheckHost = "www.msftconnecttest.com";
    private const string CheckUrl = "http://www.msftconnecttest.com/connecttest.txt";
    private const string CheckBody = "Microsoft Connect Test";
    private const string PublicResolver = "1.1.1.1";
    private const int PingCount = 10;

    public async Task<NetworkFacts> RunAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(Loc.T("net.progress.adapter"));
        var facts = ReadAdapter();
        if (facts.AdapterName is null || facts.Address is null || facts.IsSelfAssignedAddress) return facts;

        progress?.Report(Loc.T("net.progress.gateway"));
        if (facts.Gateway is { } gateway)
            facts = facts with { GatewayPing = await PingAsync(gateway, 4, cancellationToken).ConfigureAwait(false) };

        progress?.Report(Loc.T("net.progress.dns"));
        var (dnsMs, dnsError) = await ResolveAsync(cancellationToken).ConfigureAwait(false);
        facts = facts with
        {
            DnsMs = dnsMs,
            DnsError = dnsError,
            PublicDnsReachable = await AskPublicResolverAsync(cancellationToken).ConfigureAwait(false),
        };

        progress?.Report(Loc.T("net.progress.internet"));
        facts = facts with
        {
            TcpMs = await ConnectAsync(cancellationToken).ConfigureAwait(false),
            Portal = dnsError is null ? await CheckPortalAsync(cancellationToken).ConfigureAwait(false) : PortalResult.NotTested,
        };

        progress?.Report(Loc.T("net.progress.quality"));
        return facts with { InternetPing = await PingAsync(PublicResolver, PingCount, cancellationToken).ConfigureAwait(false) };
    }

    public void FlushDnsCache()
    {
        if (!Native.DnsFlushResolverCache()) throw new InvalidOperationException("Windows did not flush the DNS cache.");
    }

    private static NetworkFacts ReadAdapter()
    {
        // The adapter that owns a default gateway carries the internet traffic; virtual switches usually have none.
        var adapter = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => (Nic: n, Ip: n.GetIPProperties()))
            .OrderByDescending(n => Gateway(n.Ip) is not null)
            .ThenByDescending(n => IPv4(n.Ip) is not null)
            .FirstOrDefault();
        if (adapter.Nic is null) return new NetworkFacts();

        var address = IPv4(adapter.Ip);
        var bytes = address?.GetAddressBytes();
        return new NetworkFacts
        {
            AdapterName = adapter.Nic.Description,
            IsWireless = adapter.Nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
            LinkSpeedBps = adapter.Nic.Speed,
            Address = address?.ToString(),
            IsSelfAssignedAddress = bytes is [169, 254, ..],
            Gateway = Gateway(adapter.Ip)?.ToString(),
            DnsServers = adapter.Ip.DnsAddresses.Where(a => !a.IsIPv6SiteLocal).Select(a => a.ToString()).ToList(),
        };
    }

    private static IPAddress? IPv4(IPInterfaceProperties ip) =>
        ip.UnicastAddresses.Select(a => a.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

    private static IPAddress? Gateway(IPInterfaceProperties ip) =>
        ip.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));

    private static async Task<LatencyStats> PingAsync(string host, int count, CancellationToken ct)
    {
        using var ping = new Ping();
        var replies = new List<double?>(count);
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(host, 1000).ConfigureAwait(false);
                replies.Add(reply.Status == IPStatus.Success ? reply.RoundtripTime : null);
            }
            catch (PingException)
            {
                replies.Add(null);
            }

            // Three misses at the start mean ICMP is blocked; waiting for the rest would tell nothing new.
            if (replies.Count == 3 && replies.TrueForAll(r => r is null)) break;
            await Task.Delay(100, ct).ConfigureAwait(false);
        }

        return LatencyStats.From(replies);
    }

    private static async Task<(double? Ms, string? Error)> ResolveAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var watch = Stopwatch.StartNew();
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(CheckHost, timeout.Token).ConfigureAwait(false);
            return addresses.Length > 0 ? (watch.Elapsed.TotalMilliseconds, null) : (null, "empty");
        }
        catch (SocketException ex)
        {
            return (null, ex.SocketErrorCode.ToString());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, "timeout");
        }
    }

    private static async Task<bool> AskPublicResolverAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var id = (ushort)Random.Shared.Next(ushort.MaxValue);
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(PublicResolver, 53);
            await udp.SendAsync(DnsQuery.Build(CheckHost, id), timeout.Token).ConfigureAwait(false);
            var answer = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            return DnsQuery.IsSuccessfulAnswer(answer.Buffer, id);
        }
        catch (Exception ex) when (ex is SocketException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    /// <summary>TCP to an IP address, so the result does not depend on DNS.</summary>
    private static async Task<double?> ConnectAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var watch = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(IPAddress.Parse(PublicResolver), 443, timeout.Token).ConfigureAwait(false);
            return watch.Elapsed.TotalMilliseconds;
        }
        catch (Exception ex) when (ex is SocketException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>Same check Windows uses: hotel and café sign-in pages replace the known answer or redirect.</summary>
    private static async Task<PortalResult> CheckPortalAsync(CancellationToken ct)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 64 * 1024 };
        try
        {
            using var response = await http.GetAsync(CheckUrl, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return (int)response.StatusCode is >= 300 and < 400 ? PortalResult.Intercepted : PortalResult.Failed;
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return body.Trim() == CheckBody ? PortalResult.Ok : PortalResult.Intercepted;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return PortalResult.Failed;
        }
    }
}
