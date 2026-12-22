using Bench.Core.Events;

namespace Bench.Core.Tests;

public class IncidentClassifierTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    public IncidentClassifierTests() => Language.English();

    [Fact]
    public void One_blue_screen_logged_three_times_is_one_incident()
    {
        var incidents = IncidentClassifier.Classify(
        [
            new(Now, "Microsoft-Windows-Kernel-Power", 41, ["278"]),
            new(Now.AddSeconds(4), "EventLog", 6008, []),
            new(Now.AddSeconds(20), "Microsoft-Windows-WER-SystemErrorReporting", 1001, ["0x00000116 (0x1, 0x2, 0x3, 0x4)", @"C:\Windows\MEMORY.DMP"]),
        ]);

        var incident = Assert.Single(incidents);
        Assert.Equal(IncidentKind.BlueScreen, incident.Kind);
        Assert.Equal("VIDEO_TDR_FAILURE", incident.Subject);
    }

    [Fact]
    public void Kernel_power_without_a_stop_code_is_a_shutdown_not_a_blue_screen()
    {
        var incident = Assert.Single(IncidentClassifier.Classify([new(Now, "Microsoft-Windows-Kernel-Power", 41, ["0"])]));
        Assert.Equal(IncidentKind.UnexpectedShutdown, incident.Kind);
    }

    [Fact]
    public void Shutdowns_on_different_days_stay_separate() => Assert.Equal(2, IncidentClassifier.Classify(
        [new(Now, "EventLog", 6008, []), new(Now.AddDays(1), "EventLog", 6008, [])]).Count);

    [Fact]
    public void Crash_names_the_failing_module_only_when_it_is_not_the_app_itself()
    {
        string[] Fields(string module) => ["app.exe", "1.0", "0", module, "1", "0", "c0000005", "0", "0", "0", @"C:\app.exe"];
        var foreign = IncidentClassifier.Classify([new(Now, "Application Error", 1000, Fields("driver.dll"))])[0];
        var own = IncidentClassifier.Classify([new(Now, "Application Error", 1000, Fields("APP.EXE"))])[0];
        Assert.Contains("driver.dll", foreign.Explanation);
        Assert.DoesNotContain("APP.EXE", own.Explanation);
    }

    [Fact]
    public void Truncated_events_do_not_throw()
    {
        var incident = Assert.Single(IncidentClassifier.Classify([new(Now, "Application Error", 1000, [])]));
        Assert.Equal("Unknown", incident.Subject);
    }

    [Fact]
    public void Unrelated_events_are_ignored() => Assert.Empty(IncidentClassifier.Classify([new(Now, "disk", 9999, []), new(Now, "Other", 1000, [])]));
}
