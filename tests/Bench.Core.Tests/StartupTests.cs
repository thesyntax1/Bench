using Bench.Core.Processes;
using Bench.Core.Startup;

namespace Bench.Core.Tests;

public class StartupTests
{
    private const long Mb = 1L << 20;
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    public StartupTests() => Language.English();

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --min", @"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Program Files\App\app.exe --min", @"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Missing Folder\tool.exe -x", @"C:\Missing Folder\tool.exe")]
    [InlineData("helper.exe /background", "helper.exe")]
    [InlineData("   ", null)]
    [InlineData("\"unterminated", null)]
    public void Executable_is_found_in_real_command_lines(string command, string? expected) =>
        Assert.Equal(expected, CommandLine.ExtractExecutable(command, p => p == @"C:\Program Files\App\app.exe"));

    [Theory]
    [InlineData("UserRegistry|App", true)]
    [InlineData("0|App", false)]
    [InlineData("userregistry|App", false)]
    [InlineData("UserRegistry|", false)]
    [InlineData("Other|App", false)]
    [InlineData("App", false)]
    public void Elevated_helper_accepts_only_exact_entry_ids(string id, bool valid) => Assert.Equal(valid, StartupId.TryParse(id, out _, out _));

    [Fact]
    public void Approval_value_matches_the_format_Task_Manager_writes()
    {
        var disabled = StartupApproval.Create(false, Now);
        Assert.Equal(12, disabled.Length);
        Assert.Equal(3, disabled[0]);
        Assert.Equal(Now.ToFileTime(), BitConverter.ToInt64(disabled, 4));
        Assert.False(StartupApproval.IsEnabled(disabled));
        Assert.True(StartupApproval.IsEnabled(StartupApproval.Create(true, Now)));
        Assert.True(StartupApproval.IsEnabled(null)); // no value: never switched off
        Assert.True(StartupApproval.IsEnabled([6, 0, 0, 0]));
    }

    [Fact]
    public void Impact_comes_from_a_measurement_or_is_unknown()
    {
        StartupEntry Entry(string exe, bool enabled = true, bool exists = true) =>
            new(StartupSource.UserRegistry, exe, exe, @"C:\Apps\" + exe, null, null, enabled, exists);
        ProcessGroup Running(string exe, long memory) => new(exe, [], 0, memory, 0, 0, TimeSpan.FromHours(3));
        var items = StartupImpactAnalyzer.Analyze(
            [Entry("logged.exe"), Entry("big.exe"), Entry("small.exe"), Entry("idle.exe"), Entry("off.exe", enabled: false), Entry("gone.exe", exists: false)],
            [Running("big.exe", 400 * Mb), Running("small.exe", 20 * Mb), Running("off.exe", 900 * Mb)],
            [new(Now, @"C:\Apps\LOGGED.exe", 5000, 4000)]).ToDictionary(i => i.Entry.ValueName, i => i.Impact.Level);

        Assert.Equal(ImpactLevel.High, items["logged.exe"]);
        Assert.Equal(ImpactLevel.High, items["big.exe"]);
        Assert.Equal(ImpactLevel.Low, items["small.exe"]); // three hours of CPU time do not make it heavy
        Assert.Equal(ImpactLevel.Unknown, items["idle.exe"]);
        Assert.Equal(ImpactLevel.Unknown, items["off.exe"]);
        Assert.Equal(ImpactLevel.Unknown, items["gone.exe"]);
    }
}
