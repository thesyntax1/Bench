using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Bench.Core.Stress;

namespace Bench.Platform;

/// <summary>
/// Lets a graphics card calculate with Direct3D 11 and compares the results in its memory. The work is cut into
/// pieces of a few milliseconds: Windows restarts the driver when a card does not answer for two seconds, and the
/// desktop has to stay usable.
/// </summary>
internal sealed unsafe class GraphicsLoad : StressLoad
{
    private const int Rounds = 256;
    private const int GroupSize = 256;
    private const int MaxGroups = 65535;
    private const uint SoftwareAdapter = 2;

    /// <summary>"Microsoft Basic Render Driver". Without a real card it is listed as if it were one.</summary>
    private const uint Microsoft = 0x1414, BasicRender = 0x8C;
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(12);
    private static readonly TimeSpan Long = TimeSpan.FromMilliseconds(35);

    /// <summary>State: 0 seed, 4 first number, 8 errors, 12 the first value, which the processor checks.</summary>
    private static readonly string Shader = $$"""
        RWByteAddressBuffer state : register(u0);
        RWByteAddressBuffer memory : register(u1);
        uint Value(uint n)
        {
            uint x = (n ^ state.Load(0)) * 2654435761u + 1u;
            [loop] for (uint i = 0; i < {{Rounds}}; i++) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; x = x * 1664525u + 1013904223u; }
            return x;
        }
        [numthreads({{GroupSize}}, 1, 1)] void Fill(uint3 id : SV_DispatchThreadID)
        {
            uint n = state.Load(4) + id.x;
            memory.Store(n * 4, Value(n));
        }
        [numthreads({{GroupSize}}, 1, 1)] void Check(uint3 id : SV_DispatchThreadID)
        {
            uint n = state.Load(4) + id.x;
            uint x = Value(n);
            if (memory.Load(n * 4) != x) state.InterlockedAdd(8, 1);
            if (id.x == 0) state.Store(12, x);
        }
        """;

    private readonly nint _adapter;
    private readonly long _size;
    private readonly bool _software;

    private GraphicsLoad(nint adapter, string name, long memory, bool software = false) : base(StressPart.Graphics)
    {
        _adapter = adapter;
        _software = software;
        Name = name;
        _size = Math.Clamp(memory / 4, 64L << 20, 512L << 20) >> 20 << 20;
    }

    public override ThreadPriority Priority => ThreadPriority.Normal;
    protected override string Name { get; }
    protected override long Bytes => _size;

    /// <summary>One load for each real card. Without one there is a single entry that says so.</summary>
    public static IReadOnlyList<GraphicsLoad> ForAllCards()
    {
        var loads = new List<GraphicsLoad>();
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (Native.CreateDXGIFactory1(id, out var factory) >= 0)
        {
            var known = new HashSet<long>();
            for (uint i = 0; ((delegate* unmanaged[Stdcall]<nint, uint, out nint, int>)Method(factory, 12))(factory, i, out var adapter) >= 0; i++)
            {
                AdapterInfo info = default;
                ((delegate* unmanaged[Stdcall]<nint, AdapterInfo*, int>)Method(adapter, 10))(adapter, &info);
                if ((info.Flags & SoftwareAdapter) == 0 && (info.Vendor, info.Device) != (Microsoft, BasicRender) && known.Add(info.Id)) loads.Add(new GraphicsLoad(adapter, new string(info.Name), (long)info.OwnMemory));
                else Release(adapter);
            }

            Release(factory);
        }

        return loads.Count > 0 ? loads : [new GraphicsLoad(0, "", 0)];
    }

    /// <summary>The graphics card that Windows calculates itself. It shows on a PC without a card that the calculations are right.</summary>
    public static GraphicsLoad Software() => new(0, "", 0, software: true);

    public override void Dispose()
    {
        if (_adapter != 0) Release(_adapter);
    }

    public override void Work(int index, CancellationToken stop)
    {
        if (_adapter == 0 && !_software)
        {
            Skip(StressSkip.NoDevice);
            return;
        }

        const int unknown = 0, warp = 5;
        const uint level11 = 0xB000, sdk = 7;
        var level = level11;
        if (Native.D3D11CreateDevice(_adapter, _software ? warp : unknown, 0, 0, &level, 1, sdk, out var device, out _, out var context) < 0)
        {
            Skip(StressSkip.NoDevice);
            return;
        }

        nint state = 0, answer = 0, memory = 0, stateView = 0, memoryView = 0, fill = 0, check = 0;
        try
        {
            const uint unorderedAccess = 0x80, raw = 0x20, staging = 3, read = 0x20000;
            state = CreateBuffer(new BufferInfo { Bytes = 16, Bind = unorderedAccess, Misc = raw });
            answer = CreateBuffer(new BufferInfo { Bytes = 16, Usage = staging, Access = read });
            memory = CreateBuffer(new BufferInfo { Bytes = (uint)_size, Bind = unorderedAccess, Misc = raw });
            stateView = CreateView(state, 4);
            memoryView = CreateView(memory, (uint)(_size / 4));
            fill = CreateShader("Fill");
            check = CreateShader("Check");

            var views = stackalloc nint[] { stateView, memoryView };
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, uint*, void>)Method(context, 68))(context, 0, 2, views, null);
            var numbers = (uint)(_size / 4);
            var groups = 64u;
            for (var seed = 1u; !stop.IsCancellationRequested; seed = seed * 747796405 + 2891336453)
            {
                // The whole memory is written before it is read back.
                for (var pass = 0; pass < 2; pass++)
                {
                    var verify = pass == 1;
                    ((delegate* unmanaged[Stdcall]<nint, nint, nint*, uint, void>)Method(context, 69))(context, verify ? check : fill, null, 0);
                    for (var first = 0u; first < numbers && !stop.IsCancellationRequested;)
                    {
                        var count = Math.Min(groups, (numbers - first) / GroupSize);
                        var clock = Stopwatch.StartNew();
                        var result = Dispatch(seed, first, count);
                        if (verify) Checked(result.Errors + (result.Value == Value(seed, first) ? 0 : 1));
                        if (clock.Elapsed < Short) groups = Math.Min(groups * 2, MaxGroups);
                        else if (clock.Elapsed > Long) groups = Math.Max(groups / 2, 1);
                        first += count * GroupSize;
                    }
                }
            }
        }
        finally
        {
            foreach (var item in new[] { check, fill, memoryView, stateView, memory, answer, state, context, device })
                if (item != 0) Release(item);
        }

        (uint Errors, uint Value) Dispatch(uint seed, uint first, uint count)
        {
            var values = stackalloc uint[] { seed, first, 0, 0 };
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, void*, void*, uint, uint, void>)Method(context, 48))(context, state, 0, null, values, 0, 0);
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)Method(context, 41))(context, count, 1, 1);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Method(context, 47))(context, answer, state);
            // Waits until the card has finished. After a restart of the driver this is where it shows.
            MappedInfo mapped;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int, uint, MappedInfo*, int>)Method(context, 14))(context, answer, 0, 1, 0, &mapped));
            var result = (((uint*)mapped.Data)[2], ((uint*)mapped.Data)[3]);
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Method(context, 15))(context, answer, 0);
            return result;
        }

        nint CreateBuffer(BufferInfo info)
        {
            nint buffer;
            Check(((delegate* unmanaged[Stdcall]<nint, BufferInfo*, void*, nint*, int>)Method(device, 3))(device, &info, null, &buffer));
            return buffer;
        }

        nint CreateView(nint buffer, uint elements)
        {
            const uint typeless32 = 39, dimensionBuffer = 1, rawView = 1;
            var info = new ViewInfo { Format = typeless32, Dimension = dimensionBuffer, Elements = elements, Flags = rawView };
            nint view;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, ViewInfo*, nint*, int>)Method(device, 8))(device, buffer, &info, &view));
            return view;
        }

        nint CreateShader(string entry)
        {
            var source = Encoding.ASCII.GetBytes(Shader);
            nint code, shader;
            fixed (byte* text = source) Check(Native.D3DCompile(text, (nuint)source.Length, null, 0, 0, entry, "cs_5_0", 0, 0, out code, out var messages), messages);
            try
            {
                var data = ((delegate* unmanaged[Stdcall]<nint, void*>)Method(code, 3))(code);
                var length = ((delegate* unmanaged[Stdcall]<nint, nuint>)Method(code, 4))(code);
                Check(((delegate* unmanaged[Stdcall]<nint, void*, nuint, nint, nint*, int>)Method(device, 18))(device, data, length, 0, &shader));
                return shader;
            }
            finally
            {
                Release(code);
            }
        }
    }

    /// <summary>The same calculation as in the shader.</summary>
    private static uint Value(uint seed, uint n)
    {
        var x = (n ^ seed) * 2654435761 + 1;
        for (var i = 0; i < Rounds; i++)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            x = x * 1664525 + 1013904223;
        }

        return x;
    }

    private static void Check(int result, nint messages = 0)
    {
        if (messages != 0) Release(messages);
        if (result < 0) Marshal.ThrowExceptionForHR(result, -1);
    }

    private static void* Method(nint item, int index) => (*(void***)item)[index];

    private static void Release(nint item) => Marshal.Release(item);

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterInfo
    {
        public fixed char Name[128];
        public uint Vendor, Device, System, Revision;
        public nuint OwnMemory, OwnSystemMemory, SharedMemory;
        public uint IdLow, IdHigh;
        public uint Flags;
        public readonly long Id => ((long)IdHigh << 32) | IdLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferInfo
    {
        public uint Bytes, Usage, Bind, Access, Misc, Stride;
    }

    /// <summary>The last three belong to a union whose largest member has just as many.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ViewInfo
    {
        public uint Format, Dimension, First, Elements, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedInfo
    {
        public void* Data;
        public uint RowPitch, DepthPitch;
    }
}
