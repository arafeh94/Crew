using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Crew.Core.Terminal;

/// <summary>
/// A program running in a Windows pseudo-console (ConPTY, as in Windows Terminal): what it prints comes out as UTF-8
/// text with VT escape codes (for xterm.js to draw), what is typed goes in the same way, and Ctrl+C typed as \x03
/// reaches the program as a real Ctrl+C. <see cref="Output"/> and <see cref="Exited"/> are raised on background threads,
/// from <see cref="Listen"/> on; Exited comes after the last output.
/// </summary>
public sealed class PseudoConsole : IDisposable
{
    private readonly object _gate = new();
    private IntPtr _console;
    private readonly SafeFileHandle _input;
    private readonly SafeFileHandle _output;
    private readonly FileStream _writer;
    private readonly IntPtr _process;
    private readonly IntPtr _thread;
    private RegisteredWaitHandle? _wait;
    private readonly ManualResetEvent _exitHandle;
    private int _exited;
    private bool _disposed;

    /// <summary>Text the program printed (UTF-8 decoded, escape codes kept).</summary>
    public event Action<string>? Output;

    /// <summary>The program ended, with its exit code; all its output has been raised before.</summary>
    public event Action<int>? Exited;

    public int ProcessId { get; }
    public int? ExitCode { get; private set; }
    public bool HasExited => Volatile.Read(ref _exited) == 1;

    private PseudoConsole(IntPtr console, SafeFileHandle input, SafeFileHandle output, PROCESS_INFORMATION pi)
    {
        _console = console;
        _input = input;
        _output = output;
        _writer = new FileStream(input, FileAccess.Write, 1);
        _process = pi.hProcess;
        _thread = pi.hThread;
        ProcessId = pi.dwProcessId;
        _exitHandle = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(pi.hProcess, ownsHandle: false) };
    }

    /// <summary>
    /// Starts raising <see cref="Output"/> and <see cref="Exited"/>: call it once, after adding the handlers. Until then
    /// the console keeps what the program prints, so nothing a quick program says (or its end) is missed.
    /// </summary>
    public void Listen()
    {
        lock (_gate)
        {
            if (_disposed || _wait is not null) return;
            new Thread(() => ReadLoop(_output)) { IsBackground = true, Name = "pty read " + ProcessId }.Start();
            _wait = ThreadPool.RegisterWaitForSingleObject(_exitHandle, (_, _) => _ = OnProcessExitAsync(), null, Timeout.Infinite, executeOnlyOnce: true);
        }
    }

    private readonly TaskCompletionSource _readDone = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Starts <paramref name="commandLine"/> (program and arguments, quoted as Windows expects, see
    /// <see cref="CommandLine"/>) in <paramref name="folder"/>; <see cref="Listen"/> then raises what it prints. Throws
    /// Win32Exception when it can't. <paramref name="environment"/>: the program's whole environment (null: Crew's own).
    /// </summary>
    public static PseudoConsole Start(string commandLine, string folder, int cols, int rows, IEnumerable<KeyValuePair<string, string?>>? environment = null)
    {
        var block = environment is null ? IntPtr.Zero : Marshal.StringToHGlobalUni(EnvironmentBlock(environment));
        try { return Start(commandLine, folder, cols, rows, block); }
        finally { if (block != IntPtr.Zero) Marshal.FreeHGlobal(block); }
    }

    /// <summary>An environment as CreateProcess takes it: NAME=value, each ended by a NUL, sorted by name, one more NUL at the end.</summary>
    public static string EnvironmentBlock(IEnumerable<KeyValuePair<string, string?>> environment)
    {
        var text = new StringBuilder();
        foreach (var (name, value) in environment.Where(e => e.Key.Length > 0 && !e.Key.Contains('=') && e.Value is not null)
                     .OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
            text.Append(name).Append('=').Append(value).Append('\0');
        if (text.Length == 0) text.Append('\0');
        return text.Append('\0').ToString();
    }

    private static PseudoConsole Start(string commandLine, string folder, int cols, int rows, IntPtr environment)
    {
        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        if (!CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        var hr = CreatePseudoConsole(Size(cols, rows), inRead, outWrite, 0, out var console);
        if (hr != 0) throw new Win32Exception(hr);
        var list = IntPtr.Zero;
        try
        {
            var size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            list = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref size)) throw new Win32Exception();
            if (!UpdateProcThreadAttribute(list, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, console, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();
            var si = new STARTUPINFOEX { lpAttributeList = list };
            si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            // No standard handles of Crew's own (a test runner's redirected output) may reach the program: only the console.
            si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
            var line = new StringBuilder(commandLine);
            if (!CreateProcessW(null, line, IntPtr.Zero, IntPtr.Zero, false, EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                    environment, folder, ref si, out var pi))
                throw new Win32Exception();
            inRead.Dispose(); // the console holds its own copies now
            outWrite.Dispose();
            return new PseudoConsole(console, inWrite, outRead, pi);
        }
        catch
        {
            ClosePseudoConsole(console);
            inRead.Dispose(); inWrite.Dispose(); outRead.Dispose(); outWrite.Dispose();
            throw;
        }
        finally
        {
            if (list != IntPtr.Zero) { DeleteProcThreadAttributeList(list); Marshal.FreeHGlobal(list); }
        }
    }

    /// <summary>Types <paramref name="text"/> (keys as xterm.js sends them). Ignored once the program has ended.</summary>
    public void Write(string text)
    {
        if (HasExited || text.Length == 0) return;
        var bytes = Encoding.UTF8.GetBytes(text);
        lock (_gate)
        {
            if (_disposed) return;
            try { _writer.Write(bytes); _writer.Flush(); }
            catch (IOException) { } // the program just ended
        }
    }

    public void Resize(int cols, int rows)
    {
        lock (_gate) if (_console != IntPtr.Zero) ResizePseudoConsole(_console, Size(cols, rows));
    }

    /// <summary>Ends the program (Exited follows).</summary>
    public void Kill()
    {
        if (!HasExited) TerminateProcess(_process, 1);
    }

    private void ReadLoop(SafeFileHandle output)
    {
        var decoder = Encoding.UTF8.GetDecoder(); // keeps a character split across two reads
        var bytes = new byte[16 * 1024];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        using var stream = new FileStream(output, FileAccess.Read, 1);
        try
        {
            while (true)
            {
                var n = stream.Read(bytes, 0, bytes.Length);
                if (n <= 0) break;
                var c = decoder.GetChars(bytes, 0, n, chars, 0);
                if (c > 0) Output?.Invoke(new string(chars, 0, c));
            }
        }
        catch (IOException) { } // the console closed
        catch (ObjectDisposedException) { }
        finally { _readDone.TrySetResult(); }
    }

    private async Task OnProcessExitAsync()
    {
        GetExitCodeProcess(_process, out var code);
        ExitCode = (int)code;
        Volatile.Write(ref _exited, 1);
        // The console keeps its output pipe open until it's closed: give the last output a moment, then close it so
        // the read loop ends, and raise Exited after the last output.
        await Task.WhenAny(_readDone.Task, Task.Delay(300));
        CloseConsole();
        await Task.WhenAny(_readDone.Task, Task.Delay(2000));
        Exited?.Invoke((int)code);
    }

    private void CloseConsole()
    {
        IntPtr console;
        lock (_gate) { console = _console; _console = IntPtr.Zero; }
        if (console != IntPtr.Zero) ClosePseudoConsole(console);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Kill();
        if (_wait is null) _output.Dispose(); // nobody reads it: closing the console would wait for a reader
        CloseConsole();
        _wait?.Unregister(null);
        try { _writer.Dispose(); } catch (IOException) { }
        _input.Dispose();
        _exitHandle.Dispose();
        CloseHandle(_thread);
        CloseHandle(_process);
    }

    private static COORD Size(int cols, int rows) => new() { X = (short)Math.Clamp(cols, 2, 1000), Y = (short)Math.Clamp(rows, 2, 1000) };

    private const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const int STARTF_USESTDHANDLES = 0x00000100;

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD { public short X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);

    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(COORD size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);

    [DllImport("kernel32.dll")]
    private static extern int ResizePseudoConsole(IntPtr console, COORD size);

    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(IntPtr console);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? folder, ref STARTUPINFOEX startup, out PROCESS_INFORMATION info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}

/// <summary>Windows command lines: one string, each argument quoted the way programs' C runtimes split it back.</summary>
public static class CommandLine
{
    public static string Join(string program, IEnumerable<string> args) =>
        string.Join(" ", new[] { Quote(program) }.Concat(args.Select(Quote)));

    public static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0) return arg;
        var sb = new StringBuilder("\"");
        for (var i = 0; i < arg.Length; i++)
        {
            var slashes = 0;
            while (i < arg.Length && arg[i] == '\\') { slashes++; i++; }
            if (i == arg.Length) { sb.Append('\\', slashes * 2); break; }
            if (arg[i] == '"') sb.Append('\\', slashes * 2 + 1).Append('"');
            else sb.Append('\\', slashes).Append(arg[i]);
        }
        return sb.Append('"').ToString();
    }
}
