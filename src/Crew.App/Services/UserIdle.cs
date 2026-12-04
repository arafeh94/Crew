using System.Runtime.InteropServices;

namespace Crew.App.Services;

/// <summary>How long since the last key press or mouse move on this PC (all apps): background work skips the night.</summary>
public static partial class UserIdle
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetLastInputInfo")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>Time since the last input; zero when Windows can't tell (so work goes ahead).</summary>
    public static TimeSpan For
    {
        get
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
            var idleMs = unchecked((uint)Environment.TickCount - info.Time); // both wrap at 49.7 days; the difference doesn't
            return TimeSpan.FromMilliseconds(idleMs);
        }
    }

    /// <summary>Nobody has touched the PC for <paramref name="minutes"/> minutes.</summary>
    public static bool Away(int minutes = 15) => For > TimeSpan.FromMinutes(minutes);
}
