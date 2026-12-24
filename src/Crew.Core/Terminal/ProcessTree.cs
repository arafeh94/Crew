using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Crew.Core.Terminal;

/// <summary>
/// A program and everything it started (a dev server under cmd, npm and node), so a restart can wait until all of it is
/// gone: a server still ending keeps its port, and the new one couldn't take it.
/// </summary>
public static class ProcessTree
{
    /// <summary>
    /// Ends the tree of <paramref name="root"/>: <paramref name="end"/> asks it to (closing its console), then what's
    /// still running after <paramref name="patience"/> is ended. Returns once they're gone. Not for the UI thread.
    /// </summary>
    public static void End(int root, Action end, TimeSpan patience)
    {
        var all = Open(root);
        try
        {
            end();
            var until = Stopwatch.StartNew();
            foreach (var p in all)
            {
                var left = patience - until.Elapsed;
                if (p.WaitForExit(left > TimeSpan.Zero ? left : TimeSpan.Zero)) continue;
                try { p.Kill(); p.WaitForExit(TimeSpan.FromSeconds(2)); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { } // it just ended, or isn't ours to end
            }
        }
        finally { foreach (var p in all) p.Dispose(); }
    }

    /// <summary>The program and its children's children, held open so an id used again can't be mistaken for them.</summary>
    private static List<Process> Open(int root)
    {
        var children = Parents().ToLookup(x => x.Parent, x => x.Id);
        var found = new List<Process>();
        void Add(int id, DateTime after)
        {
            Process? p = null;
            try
            {
                p = Process.GetProcessById(id);
                _ = p.SafeHandle;
                var started = p.StartTime;
                if (started < after) { p.Dispose(); return; } // an older program whose parent's id was used again
                found.Add(p);
                foreach (var child in children[id]) if (child != id) Add(child, started);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { if (p is not null && !found.Contains(p)) p.Dispose(); }
        }
        Add(root, DateTime.MinValue);
        return found;
    }

    private static List<(int Id, int Parent)> Parents()
    {
        var list = new List<(int, int)>();
        var snap = CreateToolhelp32Snapshot(2 /* processes */, 0);
        if (snap == new IntPtr(-1)) return list;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (var more = Process32FirstW(snap, ref e); more; more = Process32NextW(snap, ref e)) list.Add(((int)e.th32ProcessID, (int)e.th32ParentProcessID));
        }
        finally { CloseHandle(snap); }
        return list;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
