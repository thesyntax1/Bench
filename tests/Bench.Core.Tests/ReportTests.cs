using System.Text.Json;
using Bench.Core.Changes;
using Bench.Core.Events;
using Bench.Core.Reports;

namespace Bench.Core.Tests;

public class ReportTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    public ReportTests() => Language.English();

    private static ReportData Data(string machine, string title) => new()
    {
        Created = Now,
        AppVersion = "1.2.3",
        System = new(machine, "Windows 11", "26100", "CPU", 8, 16UL << 30, Now.AddHours(-3), false),
        Incidents = [new(Now, IncidentKind.AppCrash, IncidentSeverity.Minor, "x", title, @"C:\Users\ayse\AppData\x.exe", [new("Path", @"C:\Users\ayse\AppData\x.exe")])],
    };

    [Fact]
    public void Identity_is_masked_in_both_formats_without_breaking_words()
    {
        var data = Data("ART", "Party ART");
        foreach (var text in new[] { ReportBuilder.ToHtml(data, true), ReportBuilder.ToJson(data, true) })
        {
            Assert.DoesNotContain("ayse", text);
            Assert.Contains("Party PC", text);
        }

        Assert.Contains("ayse", ReportBuilder.ToJson(data, false));
    }

    [Fact]
    public void Html_is_escaped_and_loads_nothing()
    {
        var html = ReportBuilder.ToHtml(Data("PC1", "<script>alert(1)</script>"), true);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("http", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public void Json_stays_valid_after_masking()
    {
        using var json = JsonDocument.Parse(ReportBuilder.ToJson(Data("PC-1", "\"quoted\""), true));
        Assert.Equal("1.2.3", json.RootElement.GetProperty("AppVersion").GetString());
    }

    [Fact]
    public void Changes_are_listed_in_both_formats()
    {
        var data = Data("PC1", "crash") with { Changes = [new(InventoryKind.Driver, ChangeType.Updated, "GPU", "31.0", "32.0", TimeWindow.Exact(Now))] };
        Assert.Contains("Driver GPU changed: 31.0", ReportBuilder.ToHtml(data, true));
        using var json = JsonDocument.Parse(ReportBuilder.ToJson(data, true));
        Assert.Equal("32.0", json.RootElement.GetProperty("Changes")[0].GetProperty("NewVersion").GetString());
    }
}
