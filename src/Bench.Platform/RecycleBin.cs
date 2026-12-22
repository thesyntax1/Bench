using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Bench.Platform;

public interface IRecycleBin
{
    (long Items, long Bytes) Query();
    void Empty();
}

public sealed class RecycleBin : IRecycleBin
{
    public (long Items, long Bytes) Query()
    {
        var info = new Native.RecycleBinInfo { Size = Marshal.SizeOf<Native.RecycleBinInfo>() };
        return Native.SHQueryRecycleBin(null, ref info) == 0 ? (info.Items, info.Bytes) : (0, 0);
    }

    public void Empty()
    {
        // Our own confirmation has already explained the consequences, so the shell dialogs are suppressed.
        const uint noConfirmation = 1, noProgress = 2, noSound = 4;
        var result = Native.SHEmptyRecycleBin(0, null, noConfirmation | noProgress | noSound);
        if (result != 0) throw new Win32Exception(result);
    }
}
