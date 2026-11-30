using System.Runtime.InteropServices;
using Microsoft.Windows.Widgets.Providers;
using WinRT;

namespace Crew.App.Widget;

/// <summary>Registers the widget provider's class factory so the Widgets board can reach this process.</summary>
internal static class WidgetComServer
{
    private const uint CLSCTX_LOCAL_SERVER = 0x4;
    private const uint REGCLS_MULTIPLEUSE = 1;
    private static uint _cookie;

    public static void Register()
    {
        var hr = CoRegisterClassObject(typeof(CrewWidgetProvider).GUID, new Factory(), CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE, out _cookie);
        if (hr < 0) System.Diagnostics.Debug.WriteLine($"CoRegisterClassObject failed: 0x{hr:X8}");
    }

    public static void Unregister()
    {
        if (_cookie != 0) CoRevokeClassObject(_cookie);
        _cookie = 0;
    }

    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rclsid,
        [MarshalAs(UnmanagedType.IUnknown)] object pUnk,
        uint dwClsContext, uint flags, out uint lpdwRegister);

    [DllImport("ole32.dll")]
    private static extern int CoRevokeClassObject(uint dwRegister);

    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int LockServer(bool fLock);
    }

    [ComVisible(true)]
    private sealed class Factory : IClassFactory
    {
        private const int CLASS_E_NOAGGREGATION = unchecked((int)0x80040110);
        private const int E_NOINTERFACE = unchecked((int)0x80004002);
        private static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");

        public int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            if (pUnkOuter != IntPtr.Zero) return CLASS_E_NOAGGREGATION;
            if (riid != typeof(CrewWidgetProvider).GUID && riid != IUnknown && riid != typeof(IWidgetProvider).GUID)
                return E_NOINTERFACE;
            ppvObject = MarshalInspectable<IWidgetProvider>.FromManaged(CrewWidgetProvider.Instance);
            return 0;
        }

        public int LockServer(bool fLock) => 0;
    }
}
