using System.Runtime.InteropServices;

namespace Crew.App.Services;

/// <summary>
/// Sends a file or folder to the Recycle Bin, as Explorer's Delete does, so it can be brought back from there: the Git
/// tab's Files deletes this way, and replaces a file this way when a move or paste lands on its name.
/// </summary>
internal static partial class RecycleBin
{
    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004, FofNoConfirmation = 0x0010, FofAllowUndo = 0x0040, FofNoErrorUi = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOp
    {
        public IntPtr Window;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool AnyAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOp op);

    /// <summary>To the Recycle Bin, without asking (Crew asked already); throws when Windows couldn't.</summary>
    public static void Send(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        if (!File.Exists(full) && !Directory.Exists(full)) return;
        var op = new ShFileOp
        {
            Func = FoDelete,
            From = full + "\0\0", // a list of paths, ended by an empty one
            Flags = (ushort)(FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi),
        };
        var result = SHFileOperation(ref op);
        if (result != 0 || op.AnyAborted) throw new IOException($"Windows couldn't delete {Path.GetFileName(full)} (code {result}). Is it open somewhere?");
    }
}
