using System.Runtime.InteropServices;
using Crew.App.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Crew.App.Views;

/// <summary>
/// A WebView2 that can hide the pointer. WinUI's own draws an arrow when the page asks for no pointer (it has no case for
/// "none"), and that arrow wins over ShowCursor and the page's CSS. So the element is given an empty pointer, again each
/// time WinUI puts the arrow back.
/// </summary>
internal sealed partial class GameWebView : WebView2
{
    private static InputCursor? _none;
    private bool _hidden;

    public GameWebView() => AddHandler(PointerMovedEvent, new PointerEventHandler((_, _) => Keep()), handledEventsToo: true);

    /// <summary>True while the pointer over the page is the empty one.</summary>
    public bool PointerHidden => _hidden && Equals(ProtectedCursor, _none);

    public void HidePointer(bool on)
    {
        _hidden = on;
        try
        {
            if (on) Keep();
            else ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow); // the page sets its own on the next move
        }
        catch (Exception ex) { _hidden = false; Log.Write($"pointer: {ex.Message}"); }
    }

    private void Keep()
    {
        if (!_hidden) return;
        _none ??= Empty();
        if (!Equals(ProtectedCursor, _none)) ProtectedCursor = _none;
    }

    private static unsafe InputCursor Empty()
    {
        var and = new byte[128]; // 32 x 32, one bit each: keep the screen as it is
        Array.Fill(and, (byte)0xFF);
        var cursor = CreateCursor(0, 0, 0, 32, 32, and, new byte[128]);
        if (cursor == 0) throw new System.ComponentModel.Win32Exception();
        using var factory = WinRT.ActivationFactory.Get("Microsoft.UI.Input.InputCursor", new Guid("ac6f5065-90c4-46ce-beb7-05e138e54117")); // IInputCursorStaticsInterop
        nint made = 0, self = factory.ThisPtr;
        // CreateFromHCursor comes after IInspectable's six methods.
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)(*(void***)self)[6])(self, cursor, &made));
        try { return InputCursor.FromAbi(made); }
        finally { Marshal.Release(made); }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint CreateCursor(nint instance, int x, int y, int width, int height, byte[] and, byte[] xor);
}
