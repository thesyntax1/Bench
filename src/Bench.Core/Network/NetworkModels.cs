namespace Bench.Core.Network;

public enum PortalResult { NotTested, Ok, Intercepted, Failed }

public sealed record LatencyStats(int Sent, int Received, double AverageMs, double JitterMs, double MaxMs)
{
    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
    public bool AnyReply => Received > 0;

    public static LatencyStats From(IReadOnlyList<double?> replies)
    {
        var ok = replies.Where(r => r.HasValue).Select(r => r!.Value).ToList();
        if (ok.Count == 0) return new(replies.Count, 0, 0, 0, 0);
        // Jitter = mean difference between consecutive replies, the figure that matters for calls and games.
        var jitter = ok.Count < 2 ? 0 : ok.Zip(ok.Skip(1), (a, b) => Math.Abs(a - b)).Average();
        return new(replies.Count, ok.Count, ok.Average(), jitter, ok.Max());
    }
}

public sealed record NetworkFacts
{
    public string? AdapterName { get; init; }
    public bool IsWireless { get; init; }
    public long LinkSpeedBps { get; init; }
    public string? Address { get; init; }
    public bool IsSelfAssignedAddress { get; init; }
    public string? Gateway { get; init; }
    public LatencyStats? GatewayPing { get; init; }
    public IReadOnlyList<string> DnsServers { get; init; } = [];
    public double? DnsMs { get; init; }
    public string? DnsError { get; init; }
    public bool? PublicDnsReachable { get; init; }
    public double? TcpMs { get; init; }
    public PortalResult Portal { get; init; }
    public LatencyStats? InternetPing { get; init; }
}

public enum StepStatus { Passed, Warning, Failed, Skipped }

public sealed record NetworkStep(string Title, string Detail, StepStatus Status);

public sealed record NetworkDiagnosis(StepStatus Overall, string Headline, string Explanation, IReadOnlyList<NetworkStep> Steps, bool SuggestDnsFlush);

public interface INetworkProbe
{
    Task<NetworkFacts> RunAsync(IProgress<string>? progress, CancellationToken cancellationToken);
    void FlushDnsCache();
}
