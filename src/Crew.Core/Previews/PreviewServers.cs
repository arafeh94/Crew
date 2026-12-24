using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Crew.Core.Previews;

/// <summary>
/// The component viewer's servers (HandlerGallery\component\server.mjs): one per project, started when a component of it
/// is first previewed. Each runs the project's own Vite on a free port of this PC only. One stops by itself when no
/// page has been open for five minutes, and when its input closes: Crew closing, or crashing, leaves none behind.
/// </summary>
public sealed class PreviewServers(Action<string>? log = null) : IDisposable
{
    /// <summary>How long a server may take to be ready (a cold Vite with a large config).</summary>
    public static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(60);

    private sealed record Server(Process Process, string Url);

    private readonly Dictionary<string, Task<Server>> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private bool _disposed;

    /// <summary>The address of the project's server, started (or started again) when it isn't running.</summary>
    /// <exception cref="InvalidOperationException">It didn't start: the message says why.</exception>
    public async Task<string> UrlAsync(string node, string script, string root, string examples, string cache)
    {
        Task<Server> task;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_servers.TryGetValue(root, out task!) || task.IsFaulted || task.IsCanceled || (task.IsCompletedSuccessfully && task.Result.Process.HasExited))
                _servers[root] = task = Task.Run(() => StartAsync(node, script, root, examples, cache));
        }
        return (await task).Url;
    }

    private async Task<Server> StartAsync(string node, string script, string root, string examples, string cache)
    {
        Directory.CreateDirectory(examples);
        Directory.CreateDirectory(cache);
        var watch = Stopwatch.StartNew();
        var start = new ProcessStartInfo(node)
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { script, root, examples, cache }) start.ArgumentList.Add(a);
        start.Environment["NO_COLOR"] = "1";
        var p = Process.Start(start) ?? throw new InvalidOperationException("Node.js didn't start.");
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? lastError = null;
        // Both are read for as long as it runs: a full pipe would stop it.
        p.OutputDataReceived += (_, e) => { if (e.Data is { } line) Said(line, answer); };
        p.ErrorDataReceived += (_, e) => { if (e.Data?.Trim() is { Length: > 0 } line) lastError ??= line; };
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => answer.TrySetException(new InvalidOperationException(lastError ?? "The project's Vite stopped as it started."));
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            var url = await answer.Task.WaitAsync(StartLimit);
            lock (_gate) if (_disposed) throw new ObjectDisposedException(nameof(PreviewServers));
            log?.Invoke($"timing: component server {Path.GetFileName(root)}: {watch.ElapsedMilliseconds} ms");
            return new Server(p, url);
        }
        catch (Exception ex)
        {
            Stop(p);
            throw ex is TimeoutException ? new InvalidOperationException("The project's Vite took over a minute to start.") : ex;
        }
    }

    /// <summary>A line of the server's output: ready or its error. Anything else is the project's config printing.</summary>
    private static void Said(string line, TaskCompletionSource<string> answer)
    {
        if (!line.StartsWith('{')) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("ready", out var url) && url.GetString() is { } u && u.StartsWith("http://127.0.0.1:", StringComparison.Ordinal)) answer.TrySetResult(u);
            else if (doc.RootElement.TryGetProperty("error", out var why)) answer.TrySetException(new InvalidOperationException(why.GetString()));
        }
        catch (JsonException) { }
    }

    private static void Stop(Process p)
    {
        try { p.Kill(entireProcessTree: true); }
        catch (Exception x) when (x is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var t in _servers.Values) if (t.IsCompletedSuccessfully) Stop(t.Result.Process);
            _servers.Clear();
        }
    }
}
