using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Bench.Platform;

/// <summary>Calls the scripting objects of Windows by name.</summary>
internal static class Automation
{
    /// <summary>Null when Windows does not have the object or it refuses to answer.</summary>
    public static T? WithObject<T>(string id, Func<object, T?> read) where T : class
    {
        if (Type.GetTypeFromProgID(id) is not { } type) return null;
        object? instance = null;
        try
        {
            instance = Activator.CreateInstance(type);
            return instance is null ? null : read(instance);
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or MissingMemberException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (instance is not null) Marshal.FinalReleaseComObject(instance);
        }
    }

    public static object? Get(object target, string name, params object[] arguments) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, arguments, CultureInfo.InvariantCulture);

    public static object? Call(object target, string name, params object[] arguments) =>
        target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, arguments, CultureInfo.InvariantCulture);
}
