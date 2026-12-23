using System.Buffers.Binary;
using System.Text;
using Bench.Core.Crashes;
using Bench.Core.Data;
using Bench.Core.Diagnostics;
using Bench.Core.Events;

namespace Bench.Core.Tests;

public class CrashTests
{
    private const ulong Kernel = 0xFFFFF800_00000000, Graphics = 0xFFFFF801_00000000, Network = 0xFFFFF802_00000000, Storage = 0xFFFFF803_00000000;
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    public CrashTests() => Language.English();

    [Fact]
    public void Dump_is_read_as_Windows_writes_it()
    {
        var dump = MinidumpReader.Read(File(0x1000007E, [1, Graphics + 0x20, 3, 4], [7, Network + 0x10]))!;
        Assert.Equal(0x1000007Eu, dump.Code);
        Assert.Equal([1, Graphics + 0x20, 3, 4], dump.Parameters);
        Assert.Equal(Now.AddDays(-1), dump.Time);
        Assert.Equal(["ntoskrnl.exe", "nvlddmkm.sys", "rt640x64.sys", "dump_storahci.sys"], dump.Modules.Select(m => m.Name));
        Assert.Equal((Graphics, 0x100000u, 0x11u), (dump.Modules[1].Start, dump.Modules[1].Size, dump.Modules[1].Stamp));
        Assert.Equal([7, Network + 0x10], dump.Stack);
    }

    [Fact]
    public void Damaged_dumps_never_throw()
    {
        var file = File(0xD1, [1, 2, 3, Graphics], [Network]);
        Assert.Null(MinidumpReader.Read([]));
        Assert.Null(MinidumpReader.Read(new byte[0x3000]));
        for (var length = 0; length < file.Length; length += 61) _ = MinidumpReader.Read(file.AsSpan(0, length));
        var random = new Random(1);
        for (var i = 0; i < 3000; i++)
        {
            var broken = (byte[])file.Clone();
            for (var n = 0; n < 8; n++) broken[random.Next(0x2000, broken.Length)] = (byte)random.Next(256);
            if (MinidumpReader.Read(broken) is { } dump) _ = CrashAnalyzer.Analyze(dump, "x", Now, _ => null);
        }
    }

    [Fact]
    public void Driver_at_the_failing_address_is_named()
    {
        var suspect = Assert.Single(Analyze(0xD1, [1, 2, 3, Graphics + 0x40], [Network]).Suspects);
        Assert.Equal(("nvlddmkm.sys", SuspectStrength.AtFault, "NVIDIA", false), (suspect.Driver, suspect.Strength, suspect.Company, suspect.Replaced));
    }

    [Fact]
    public void Without_a_driver_at_fault_the_stack_gives_leads_in_order()
    {
        var dump = Analyze(0x139, [0, 0, 0, 0], [5, Kernel + 8, Storage + 8, Network + 8, Graphics + 8, Network + 16]);
        Assert.Equal(["rt640x64.sys", "nvlddmkm.sys"], dump.Suspects.Select(s => s.Driver));
        Assert.All(dump.Suspects, s => Assert.Equal(SuspectStrength.OnStack, s.Strength));
    }

    [Theory]
    [InlineData(0x124u)]
    [InlineData(0x1Au)]
    [InlineData(0x7Au)]
    public void Hardware_codes_blame_nobody(uint code)
    {
        var dump = Analyze(code, [0, 0, 0, 0], [Network + 8, Graphics + 8]);
        Assert.Empty(dump.Suspects);
        Assert.Contains("hardware", dump.Why);
    }

    [Fact]
    public void Changed_and_removed_drivers_are_told_apart()
    {
        var minidump = MinidumpReader.Read(File(0xD1, [0, 0, 0, Graphics], []))!;
        var updated = CrashAnalyzer.Analyze(minidump, "a", Now, _ => new DriverFile("NVIDIA", "", "2", 0x99)).Suspects[0];
        Assert.True(updated is { Replaced: true, Missing: false });
        Assert.Contains("has been updated", updated.Suggestion);
        var removed = CrashAnalyzer.Analyze(minidump, "a", Now, _ => null).Suspects[0];
        Assert.True(removed is { Replaced: false, Missing: true });
    }

    [Fact]
    public void One_mention_on_a_stack_is_not_enough_for_an_accusation()
    {
        var single = Analyze(0x139, [0, 0, 0, 0], [Network + 8]);
        Assert.Null(CrashAnalyzer.Common([single]));
        Assert.Equal(2, CrashAnalyzer.Common([single, single with { Id = "b" }])!.Dumps);
        var fault = Analyze(0xD1, [0, 0, 0, Graphics], []);
        Assert.Equal("nvlddmkm.sys", CrashAnalyzer.Common([single, single with { Id = "b" }, fault])!.Suspect.Driver);
    }

    [Fact]
    public void Ever_changing_codes_suggest_memory()
    {
        CrashDump Dump(string id, uint code) => new(id, Now, code, []);
        Assert.True(CrashAnalyzer.SuggestsMemory([Dump("a", 0x1A), Dump("b", 0x50), Dump("c", 0x139)]));
        Assert.False(CrashAnalyzer.SuggestsMemory([Dump("a", 0x1A), Dump("b", 0x1A), Dump("c", 0x139)]));
        Assert.False(CrashAnalyzer.SuggestsMemory([Dump("a", 0x1A), Dump("b", 0x50)]));
    }

    [Fact]
    public void Finding_names_the_driver_only_after_the_dumps_were_read()
    {
        var incident = new Incident(Now.AddDays(-1).AddMinutes(2), IncidentKind.BlueScreen, IncidentSeverity.Critical, "DRIVER_IRQL_NOT_LESS_OR_EQUAL", "", "General.", []);
        var before = Assert.Single(DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, Incidents = [incident] }));
        Assert.Contains("Read the dumps", before.Suggestion);
        var after = Assert.Single(DiagnosticEngine.Evaluate(new DiagnosticInput { Now = Now, Incidents = [incident], Dumps = [Analyze(0xD1, [0, 0, 0, Graphics], [])] }));
        Assert.Contains("nvlddmkm.sys", after.Why);
        Assert.Contains(after.Evidence, e => e.Value.Contains("NVIDIA") && e.Value.Contains("1 of 1"));
        Assert.Equal(FindingTarget.Crashes, after.Target);
    }

    [Fact]
    public void Results_survive_storage()
    {
        using var folder = new TempFolder();
        var store = new RecordStore<CrashDump>(new BenchDatabase(System.IO.Path.Combine(folder.Path, "b.db")), CrashDump.Kind);
        var dump = Analyze(0xD1, [0, 0, 0, Graphics], []);
        store.Save(dump);
        store.Save(dump);
        var read = Assert.Single(store.Read());
        Assert.Equal(dump.Suspects, read.Suspects);
        Assert.Equal(dump.Time, read.Time);
    }

    private static CrashDump Analyze(uint code, ulong[] parameters, ulong[] stack) =>
        CrashAnalyzer.Analyze(MinidumpReader.Read(File(code, parameters, stack))!, "a.dmp", Now, name => name switch
        {
            "nvlddmkm.sys" => new DriverFile("NVIDIA", "Graphics driver", "32.0", 0x11),
            "rt640x64.sys" => new DriverFile("Realtek", "", "10.1", 0x11),
            _ => new DriverFile("Microsoft Corporation", "", "", 0x11),
        });

    /// <summary>Builds a file with the layout of DUMP_HEADER64 and TRIAGE_DUMP64.</summary>
    private static byte[] File(uint code, ulong[] parameters, ulong[] stack)
    {
        (string Name, ulong Start)[] modules = [("ntoskrnl.exe", Kernel), ("nvlddmkm.sys", Graphics), ("rt640x64.sys", Network), ("dump_storahci.sys", Storage)];
        const int stackAt = 0x2100, modulesAt = 0x2400, namesAt = 0x2800;
        var file = new byte[0x2A00];
        "PAGEDU64"u8.CopyTo(file);
        U32(0x38, code);
        for (var i = 0; i < 4; i++) U64(0x40 + 8 * i, parameters[i]);
        U32(0xF98, 4);
        U64(0xFA8, (ulong)Now.AddDays(-1).ToFileTime());
        U32(0x2028, stackAt);
        U32(0x202C, (uint)stack.Length * 8);
        U32(0x2030, modulesAt);
        U32(0x2034, (uint)modules.Length);
        for (var i = 0; i < stack.Length; i++) U64(stackAt + 8 * i, stack[i]);
        var name = namesAt;
        for (var i = 0; i < modules.Length; i++)
        {
            var entry = modulesAt + 0x90 * i;
            U32(entry, (uint)name);
            U64(entry + 0x38, modules[i].Start);
            U32(entry + 0x48, 0x100000);
            U32(entry + 0x88, 0x11);
            U32(name, (uint)modules[i].Name.Length);
            Encoding.Unicode.GetBytes(modules[i].Name).CopyTo(file, name + 4);
            name += 4 + modules[i].Name.Length * 2 + 2;
        }

        return file;

        void U32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), value);
        void U64(int at, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(at), value);
    }
}
