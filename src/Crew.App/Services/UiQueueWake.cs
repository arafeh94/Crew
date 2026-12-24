using System.Runtime.InteropServices;

namespace Crew.App.Services;

/// <summary>
/// Wakes WinUI's dispatcher queue when it has stopped for good. The queue (CoreMessaging) is woken by a message to a
/// hidden window of its thread, and keeps a flag "a wake is on its way" so it sends only one. When that message is lost
/// the flag stays set, nothing sends another, and the window is frozen while its thread sits idle: a bug in the Windows
/// App SDK (github.com/microsoft/WindowsAppSDK/issues/7028, open in 1.8 and 2.7). Crew's own freeze had the flag of the
/// highest priority set (0x20 in a full dump), the issue's the one below it. Sending the message again clears the flag
/// and the queue runs everything it held; to a queue that works it is one more turn with nothing to do.
/// </summary>
internal static class UiQueueWake
{
    private const string WindowClass = "DcppUserAdapterWindowClass";
    private const uint WmDispatch = 0x60;

    /// <summary>Sends the thread's queue its wakes again, the highest priority first. False when it has no such window.</summary>
    public static bool Send(uint thread)
    {
        var sent = false;
        var window = IntPtr.Zero;
        while ((window = FindWindowExW(new IntPtr(-3) /* HWND_MESSAGE */, window, WindowClass, null)) != IntPtr.Zero)
        {
            if (GetWindowThreadProcessId(window, IntPtr.Zero) != thread) continue;
            sent |= PostMessageW(window, WmDispatch, 5, 5); // a lower one returns early while a higher flag is set
            sent |= PostMessageW(window, WmDispatch, 5, 4);
        }
        return sent;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string windowClass, string? title);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, nint wParam, nint lParam);
}
