using Bench.Core.Changes;
using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Events;
using Bench.Core.Localization;

namespace Bench.Core.Tests;

public sealed class ChangeTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 3, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Yesterday = Now.AddDays(-1);

    private readonly TempFolder _folder = new();
    private readonly FakeInventory _inventory = new();
    private readonly ChangeTracker _tracker;

    public ChangeTests()
    {
        Language.English();
        _tracker = new ChangeTracker(new BenchDatabase(Path.Combine(_folder.Path, "bench.db")), _inventory);
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void First_check_reports_only_what_Windows_dated_recently()
    {
        _inventory.Programs = [Program("old", "1", Now.AddDays(-200)), Program("undated", "1"), Program("new", "1", Now.AddDays(-3))];
        _tracker.Check(Now);
        var change = Assert.Single(_tracker.Read(Now.AddDays(-30)));
        Assert.Equal(("new", ChangeType.AddedOrUpdated), (change.Name, change.Type));
    }

    [Fact]
    public void Installed_updated_and_removed_programs_are_told_apart()
    {
        _inventory.Programs = [Program("a", "1.0"), Program("b", "1.0"), Program("c", "1.0")];
        _tracker.Check(Yesterday);
        _inventory.Programs = [Program("a", "1.0"), Program("b", "2.0"), Program("d", "1.0")];
        _tracker.Check(Now);
        _tracker.Check(Now.AddMinutes(1)); // nothing new

        var changes = _tracker.Read(Now.AddDays(-30));
        Assert.Equal(["c was removed", "b was updated: 1.0 → 2.0", "d 1.0 was installed"], changes.OrderBy(c => c.Name[0] == 'c' ? 0 : c.Name[0]).Select(c => c.Describe()));
        Assert.All(changes, c => Assert.Equal(new TimeWindow(Yesterday, Now), c.When));
    }

    [Fact]
    public void New_product_id_for_a_new_version_is_an_update()
    {
        InventoryItem Python(string id, string version) => new(InventoryKind.Program, id, $"Python {version} (64-bit)", version);
        var change = Assert.Single(InventoryComparer.Compare([Python("{1}", "3.12.1")], [Python("{2}", "3.13.0")], Yesterday, Now));
        Assert.Equal((ChangeType.Updated, "3.12.1", "3.13.0"), (change.Type, change.OldVersion, change.NewVersion));
    }

    [Fact]
    public void Two_editions_side_by_side_are_not_confused()
    {
        InventoryItem Runtime(string id, string arch, string version) => new(InventoryKind.Program, id, $"Runtime ({arch})", version);
        var changes = InventoryComparer.Compare(
            [Runtime("1", "x64", "1.0"), Runtime("2", "x86", "1.0")], [Runtime("3", "x64", "1.1"), Runtime("2", "x86", "1.0")], Yesterday, Now);
        Assert.Equal("Runtime (x64)", Assert.Single(changes).Name);
    }

    [Fact]
    public void Unreadable_list_does_not_look_like_everything_was_removed()
    {
        _inventory.Programs = [Program("a", "1.0")];
        _tracker.Check(Yesterday);
        _inventory.Programs = null;
        _tracker.Check(Yesterday.AddHours(1));
        _inventory.Programs = [Program("a", "1.0")];
        _tracker.Check(Now);
        Assert.Empty(_tracker.Read(DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void Install_date_narrows_the_moment_only_when_it_fits()
    {
        var hour = Now.AddHours(-5);
        InventoryItem Driver(string version, DateTimeOffset installed) => new(InventoryKind.Driver, "gpu", "GPU", version, TimeWindow.Exact(installed));
        Assert.Equal(TimeWindow.Exact(hour), Assert.Single(InventoryComparer.Compare([Driver("1", hour)], [Driver("2", hour)], Yesterday, Now)).When);
        Assert.Equal(new TimeWindow(Yesterday, Now), Assert.Single(InventoryComparer.Compare([Driver("1", hour)], [Driver("2", Now.AddDays(-40))], Yesterday, Now)).When);
    }

    [Fact]
    public void Old_changes_are_forgotten()
    {
        _inventory.Programs = [];
        _tracker.Check(Now.AddDays(-100));
        _inventory.Programs = [Program("a", "1.0")];
        _tracker.Check(Now.AddDays(-99));
        Assert.Single(_tracker.Read(DateTimeOffset.UnixEpoch));
        _tracker.Check(Now);
        Assert.Empty(_tracker.Read(DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void Database_of_the_previous_version_is_upgraded()
    {
        var path = Path.Combine(_folder.Path, "old.db");
        var old = new BenchDatabase(path);
        old.Execute("INSERT INTO settings (key, value) VALUES ('theme', 'dark');");
        old.Execute("DROP TABLE inventory; DROP TABLE inventory_checks; DROP TABLE records; DROP TABLE changes; PRAGMA user_version = 1;");

        var upgraded = new BenchDatabase(path);
        _inventory.Programs = [Program("new", "1", Now)];
        var tracker = new ChangeTracker(upgraded, _inventory);
        tracker.Check(Now);
        Assert.Single(tracker.Read(Now.AddDays(-1)));
        Assert.Equal("dark", Assert.Single(upgraded.Query("SELECT value FROM settings;", r => r.GetString(0))));
    }

    [Fact]
    public void Update_right_before_the_first_crash_is_named()
    {
        var finding = Assert.Single(Diagnose([Crash(3), Crash(2), Crash(1)], [Update(4)]));
        Assert.Contains(finding.Evidence, e => e.Value.Contains("Editor was updated: 1.0 → 2.0"));
        Assert.Equal(Loc.T("finding.change.do.Program"), finding.Suggestion);
    }

    [Fact]
    public void Update_is_not_blamed_without_grounds()
    {
        IReadOnlyList<Incident> crashes = [Crash(3), Crash(2), Crash(1)];
        AssertNotBlamed(Diagnose([.. crashes, Crash(12)], [Update(4)]));                                     // it crashed before the update too
        AssertNotBlamed(Diagnose(crashes, [Update(9)]));                                                     // too long ago
        AssertNotBlamed(Diagnose(crashes, [Update(2)]));                                                     // came after the first crash
        AssertNotBlamed(Diagnose(crashes, [Update(4)], logStart: Now.AddDays(-6)));                          // the log does not reach back far enough
        AssertNotBlamed(Diagnose(crashes, [Update(4)], logStart: null));
        AssertNotBlamed(Diagnose(crashes, [Update(4) with { Location = @"C:\Program Files\Other" }]));       // another program
        AssertNotBlamed(Diagnose(crashes, [Update(4) with { Location = @"C:\Program Files" }]));             // claims every program
        AssertNotBlamed(Diagnose(crashes, [Update(4) with { When = new(Now.AddDays(-15), Now.AddDays(-3)) }])); // moment too vague

        static void AssertNotBlamed(IReadOnlyList<Finding> findings) => Assert.Equal(Loc.T("finding.crash.why"), Assert.Single(findings).Why);
    }

    [Fact]
    public void Blue_screens_point_to_a_new_driver_but_not_to_a_program()
    {
        Incident Stop(int daysAgo) => new(Now.AddDays(-daysAgo), IncidentKind.BlueScreen, IncidentSeverity.Critical, "VIDEO_TDR_FAILURE", "", "Graphics driver.", []);
        var driver = new SystemChange(InventoryKind.Driver, ChangeType.Updated, "GPU", "31.0", "32.0", TimeWindow.Exact(Now.AddDays(-5)));
        var finding = Assert.Single(Diagnose([Stop(4), Stop(1)], [driver, Update(5)]));
        Assert.StartsWith("Graphics driver.", finding.Why);
        Assert.Contains("GPU", Assert.Single(finding.Evidence, e => e.Key == Loc.T("evidence.change")).Value);
        Assert.Equal(Loc.T("finding.change.do.Driver"), finding.Suggestion);

        // A stop code that reports failing hardware is not blamed on a driver.
        IReadOnlyList<Incident> hardware = [Stop(4) with { Subject = "WHEA_UNCORRECTABLE_ERROR" }, Stop(1) with { Subject = "WHEA_UNCORRECTABLE_ERROR" }];
        Assert.Equal("Graphics driver.", Assert.Single(Diagnose(hardware, [driver])).Why);

        // A single blue screen can be a coincidence.
        Assert.Equal("Graphics driver.", Assert.Single(Diagnose([Stop(4)], [driver])).Why);
    }

    [Fact]
    public void Slow_start_lists_the_startup_entries_that_arrived_in_between()
    {
        double[] seconds = [44, 41, 46, 25, 24, 26, 25];
        SystemChange Entry(string name, double daysAgo) =>
            new(InventoryKind.Startup, ChangeType.Added, name, "", "", TimeWindow.Exact(Now.AddDays(-daysAgo)));
        var finding = Assert.Single(DiagnosticEngine.Evaluate(new DiagnosticInput
        {
            Now = Now,
            Boots = seconds.Select((s, i) => new BootRecord(Now.AddDays(-i), s * 1000, 0, 0)).ToList(),
            Changes = [Entry("Sync", 2.5), Entry("Older", 5.5)],
        }));
        Assert.Equal("Sync", Assert.Single(finding.Evidence, e => e.Key == Loc.T("evidence.boot.added")).Value);
    }

    [Fact]
    public void Every_possible_change_has_a_text()
    {
        foreach (var kind in Enum.GetValues<InventoryKind>())
        {
            Assert.True(Loc.Has($"change.kind.{kind}"));
            foreach (var type in Enum.GetValues<ChangeType>())
            {
                // Windows itself is never added or removed; startup entries have no version and no date.
                if (kind == InventoryKind.Windows && type is ChangeType.Added or ChangeType.Removed) continue;
                if (kind == InventoryKind.Startup && type is ChangeType.Updated or ChangeType.AddedOrUpdated) continue;
                Assert.True(Loc.Has($"change.{kind}.{type}"), $"{kind}.{type}");
            }
        }

        foreach (var kind in new[] { InventoryKind.Program, InventoryKind.Driver, InventoryKind.Windows }) Assert.True(Loc.Has($"finding.change.do.{kind}"));
    }

    private static InventoryItem Program(string name, string version, DateTimeOffset? installed = null) =>
        new(InventoryKind.Program, name, name, version, installed is { } time ? TimeWindow.Day(DateOnly.FromDateTime(time.LocalDateTime)) : null);

    private static Incident Crash(int daysAgo) =>
        new(Now.AddDays(-daysAgo), IncidentKind.AppCrash, IncidentSeverity.Minor, "editor.exe", "", "reason", []) { Path = @"C:\Program Files\Editor\bin\editor.exe" };

    private static SystemChange Update(int daysAgo) =>
        new(InventoryKind.Program, ChangeType.Updated, "Editor", "1.0", "2.0", new(Now.AddDays(-daysAgo), Now.AddDays(-daysAgo).AddHours(8)), @"C:\Program Files\Editor\");

    private static IReadOnlyList<Finding> Diagnose(IReadOnlyList<Incident> incidents, IReadOnlyList<SystemChange> changes) =>
        Diagnose(incidents, changes, Now.AddDays(-30));

    private static IReadOnlyList<Finding> Diagnose(IReadOnlyList<Incident> incidents, IReadOnlyList<SystemChange> changes, DateTimeOffset? logStart) =>
        DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, Incidents = incidents, IncidentsSince = logStart, Changes = changes });

    private sealed class FakeInventory : IInventoryProbe
    {
        public IReadOnlyList<InventoryItem>? Programs { get; set; } = [];

        public IReadOnlyList<InventoryItem>? Read(InventoryKind kind) => kind == InventoryKind.Program ? Programs : null;
    }
}
