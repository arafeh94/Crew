using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Crew.Core.Git;
using Microsoft.Win32.SafeHandles;

namespace Crew.Core.Phone;

/// <summary>Opens a project's file for the phone: only one that is really inside the project's folder, after links are followed, and that holds no secrets.</summary>
public static partial class PhoneFileAccess
{
    public const string Gone = "It isn't on your PC any more.", Secret = "This file may hold secrets, so it stays on your PC.";

    /// <summary>The file, open to read, or the sentence that says why not. What was checked is what is read: the check is on the open file.</summary>
    public static (FileStream? File, string? Error) Open(string repo, string rel)
    {
        if (PhoneMap.IsSecretFile(rel)) return (null, Secret);
        if (!IsPlain(rel)) return (null, Gone);
        FileStream? file = null;
        try
        {
            file = new FileStream(RepoFileOps.Full(repo, rel), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan);
            using var top = CreateFileW(Path.GetFullPath(repo), 0, 7, 0, 3, 0x02000000, 0); // a folder needs FILE_FLAG_BACKUP_SEMANTICS
            var (real, root) = (Final(file.SafeFileHandle), Final(top).TrimEnd('\\') + "\\");
            var inside = real.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? real[root.Length..].Replace('\\', '/') : null;
            var error = inside is null || !IsPlain(inside) ? Gone : PhoneMap.IsSecretFile(inside) ? Secret : null;
            if (error is null) return (file, null);
            file.Dispose();
            return (null, error);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { file?.Dispose(); return (null, Gone); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or NotSupportedException) { file?.Dispose(); return (null, "This file can't be read now."); }
    }

    /// <summary>A path inside the project that a list may have: no "..", nothing of git's own folder, no device or stream.</summary>
    public static bool IsPlain(string rel) =>
        rel.Length > 0 && !Path.IsPathRooted(rel) && RepoFileOps.PathProblem(rel) is null && !rel.Split('/', '\\').Any(p => p is "" or "." or ".." || p.TrimEnd('.', ' ').Equals(".git", StringComparison.OrdinalIgnoreCase));

    private static string Final(SafeFileHandle handle)
    {
        var name = new StringBuilder(1024);
        var n = handle.IsInvalid ? 0 : GetFinalPathNameByHandleW(handle, name, name.Capacity, 0);
        if (n > name.Capacity)
        {
            name.EnsureCapacity(n);
            n = GetFinalPathNameByHandleW(handle, name, name.Capacity, 0);
        }
        return n > 0 ? name.ToString() : throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint how, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern int GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder name, int size, uint flags);

    /// <summary>A text file's words; null when it isn't text.</summary>
    public static string? TextOf(byte[] data)
    {
        Encoding? marked = data is [0xFF, 0xFE, ..] ? Encoding.Unicode : data is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode : null;
        if (marked is not null) return marked.GetString(data, 2, data.Length - 2);
        if (data.AsSpan().Contains((byte)0)) return null;
        var from = data is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data, from, data.Length - from); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(data); }
    }
}
