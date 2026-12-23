using System.Text.Json;
using Bench.Core.Data;

namespace Bench.Core.Diagnostics;

/// <summary>
/// Decides which findings deserve a notification. Each one is announced once: again only when it got worse
/// or came back after a week without it. Whatever was visible in the window counts as announced.
/// </summary>
public sealed class AlertPolicy(SettingsStore store)
{
    public static readonly TimeSpan Forget = TimeSpan.FromDays(7);
    private const string Key = "alerts";

    /// <summary>Records what is there now and returns the part that is new.</summary>
    public IReadOnlyList<Finding> Update(IReadOnlyList<Finding> findings, DateTimeOffset now)
    {
        var known = Read().Where(k => now.ToUnixTimeSeconds() - k.Value.Seen < Forget.TotalSeconds).ToDictionary();
        var important = findings.Where(f => f.Severity >= FindingSeverity.Attention).ToList();
        var news = important.Where(f => !known.TryGetValue(f.Id, out var k) || f.Severity > k.Severity).ToList();
        foreach (var f in important) known[f.Id] = new Known(f.Severity, now.ToUnixTimeSeconds());
        store.Set(Key, JsonSerializer.Serialize(known));
        return news;
    }

    private Dictionary<string, Known> Read()
    {
        try
        {
            return store.Get(Key) is { } text ? JsonSerializer.Deserialize<Dictionary<string, Known>>(text) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private sealed record Known(FindingSeverity Severity, long Seen);
}
