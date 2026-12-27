using System.IO.Compression;
using System.Security.Cryptography;

namespace Crew.Core.Widgets;

/// <summary>
/// A widget's pictures, models and sounds, kept on the assets server instead of in Crew: meta.json's "assets". One zip
/// holding everything under the widget's assets/ folder.
/// </summary>
/// <param name="Url">Where it is (https). A published pack never changes; a new one has a new address.</param>
/// <param name="Sha256">The zip's SHA-256, lower-case hex.</param>
/// <param name="Size">The zip's size in bytes.</param>
public sealed record AssetPack(string Url, string Sha256, long Size);

/// <summary>A pack that can't be used. The message is the reason in a few plain words ("the server can't be reached").</summary>
public sealed class AssetPackException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Downloads asset packs into a folder, each kept as &lt;sha256&gt;.zip once its size and SHA-256 are right. One download
/// per pack however many ask for it. There's no limit on the whole time (a slow link gets there), only on a download
/// that stops moving.
/// </summary>
public sealed class AssetPacks(string root, HttpClient http, TimeSpan? stall = null)
{
    /// <summary>The largest pack, zipped and unpacked: the same limit as a packed widget's.</summary>
    public const long MaxBytes = 200L * 1024 * 1024;
    private const int MaxEntries = 5000;
    private const string Folder = "assets/";

    private readonly TimeSpan _stall = stall ?? TimeSpan.FromSeconds(45);
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _held = [];
    private readonly Dictionary<string, Fetch> _fetches = [];

    /// <summary>A pack in use: <see cref="Prune"/> leaves it alone until this is disposed.</summary>
    public sealed class Lease : IDisposable
    {
        private readonly AssetPacks _owner;
        private readonly string _sha;
        private bool _done;

        internal Lease(AssetPacks owner, string sha)
        {
            (_owner, _sha) = (owner, sha);
            lock (owner._gate) owner._held[sha] = owner._held.GetValueOrDefault(sha) + 1;
        }

        /// <summary>The checked zip.</summary>
        public string Path => _owner.FileOf(_sha);

        public void Dispose()
        {
            lock (_owner._gate)
            {
                if (_done) return;
                _done = true;
                if (--_owner._held[_sha] == 0) _owner._held.Remove(_sha);
            }
        }
    }

    /// <summary>One download, with everyone waiting for it.</summary>
    private sealed class Fetch
    {
        public readonly CancellationTokenSource Stop = new();
        public readonly List<IProgress<int>> Listeners = [];
        public Task Task = Task.CompletedTask;
        public int Waiting;
    }

    private string FileOf(string sha) => Path.Combine(root, sha + ".zip");

    /// <summary>The pack if it's already here and still right, without the network; else null.</summary>
    public Lease? Cached(AssetPack pack)
    {
        if (Problem(pack) is not null) return null;
        var lease = new Lease(this, pack.Sha256);
        if (Good(pack)) return lease;
        lease.Dispose();
        return null;
    }

    /// <summary>
    /// The pack, downloaded unless it's already here. <paramref name="percent"/> hears 0 to 100 while it downloads
    /// (nothing when it was here), on any thread. Cancelling stops the download when nobody else waits for it. Throws
    /// <see cref="AssetPackException"/>.
    /// </summary>
    public async Task<Lease> GetAsync(AssetPack pack, IProgress<int>? percent = null, CancellationToken ct = default)
    {
        if (Problem(pack) is { } why) throw new AssetPackException(why);
        ct.ThrowIfCancellationRequested();
        var lease = new Lease(this, pack.Sha256);
        try
        {
            Fetch? fetch;
            lock (_gate)
            {
                if (!_fetches.TryGetValue(pack.Sha256, out fetch))
                {
                    var made = fetch = _fetches[pack.Sha256] = new Fetch();
                    made.Task = Task.Run(() => FetchAsync(pack, made), CancellationToken.None);
                }
                fetch.Waiting++;
                if (percent is not null) fetch.Listeners.Add(percent);
            }
            try { await fetch.Task.WaitAsync(ct).ConfigureAwait(false); }
            finally
            {
                lock (_gate)
                {
                    if (percent is not null) fetch.Listeners.Remove(percent);
                    if (--fetch.Waiting == 0)
                    {
                        // Out of the list with its last waiter: the next one to ask starts afresh.
                        if (!fetch.Task.IsCompleted) fetch.Stop.Cancel();
                        _fetches.Remove(pack.Sha256);
                    }
                }
            }
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>Why a pack's declaration can't be used, or null. Its SHA-256 names a file here, so it must be one.</summary>
    private static string? Problem(AssetPack pack) =>
        !Uri.TryCreate(pack.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ? "its address isn't a safe one"
        : pack.Sha256.Length != 64 || !pack.Sha256.All(char.IsAsciiHexDigitLower) || pack.Size <= 0 ? "its description is wrong"
        : pack.Size > MaxBytes ? "it's too big"
        : null;

    /// <summary>The kept zip has the declared size and SHA-256. A damaged one is deleted.</summary>
    private bool Good(AssetPack pack)
    {
        var path = FileOf(pack.Sha256);
        try
        {
            if (!File.Exists(path)) return false;
            using (var file = File.OpenRead(path))
                if (file.Length == pack.Size && Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant() == pack.Sha256) return true;
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private async Task FetchAsync(AssetPack pack, Fetch fetch)
    {
        if (Good(pack)) return;
        const string unsaved = "it couldn't be saved on this PC";
        var part = Path.Combine(root, $"{pack.Sha256}.{Guid.NewGuid():N}.part");
        using var moving = CancellationTokenSource.CreateLinkedTokenSource(fetch.Stop.Token);
        try
        {
            FileStream file;
            try
            {
                Directory.CreateDirectory(root);
                file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new AssetPackException(unsaved, ex); }
            await using (file)
            {
                Tell(fetch, 0);
                moving.CancelAfter(_stall);
                using var answer = await http.GetAsync(pack.Url, HttpCompletionOption.ResponseHeadersRead, moving.Token).ConfigureAwait(false);
                if (answer.RequestMessage?.RequestUri is { } from && from.Scheme != Uri.UriSchemeHttps) throw new AssetPackException("its address isn't a safe one");
                if (!answer.IsSuccessStatusCode) throw new AssetPackException($"the server answered {(int)answer.StatusCode}");
                if (answer.Content.Headers.ContentLength is { } length && length != pack.Size) throw new AssetPackException("the download has the wrong size");
                using var body = await answer.Content.ReadAsStreamAsync(moving.Token).ConfigureAwait(false);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 16];
                long got = 0;
                var said = 0;
                while (true)
                {
                    moving.CancelAfter(_stall);
                    var n = await body.ReadAsync(buffer, moving.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    got += n;
                    if (got > pack.Size) throw new AssetPackException("the download has the wrong size");
                    sha.AppendData(buffer, 0, n);
                    try { await file.WriteAsync(buffer.AsMemory(0, n), fetch.Stop.Token).ConfigureAwait(false); }
                    catch (IOException ex) { throw new AssetPackException(unsaved, ex); }
                    var now = (int)(got * 100 / pack.Size);
                    if (now != said) Tell(fetch, said = now);
                }
                if (got != pack.Size) throw new AssetPackException("the download stopped early");
                if (Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() != pack.Sha256) throw new AssetPackException("the download is damaged");
                try { await file.FlushAsync(fetch.Stop.Token).ConfigureAwait(false); }
                catch (IOException ex) { throw new AssetPackException(unsaved, ex); }
            }
            try { File.Move(part, FileOf(pack.Sha256), overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new AssetPackException(unsaved, ex); }
        }
        catch (OperationCanceledException ex) when (!fetch.Stop.IsCancellationRequested) { throw new AssetPackException("the download stopped", ex); }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { throw new AssetPackException("the server can't be reached", ex); }
        finally { TryDelete(part); }
    }

    private void Tell(Fetch fetch, int percent)
    {
        IProgress<int>[] listeners;
        lock (_gate) listeners = [.. fetch.Listeners];
        foreach (var l in listeners) l.Report(percent);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Deletes the kept packs not in <paramref name="needed"/> (SHA-256s), and what a download cut off by Crew closing
    /// left. One being downloaded or unpacked stays.
    /// </summary>
    public void Prune(IReadOnlySet<string> needed)
    {
        if (!Directory.Exists(root)) return;
        foreach (var file in Directory.GetFiles(root))
        {
            var name = Path.GetFileName(file);
            var sha = name.Split('.')[0];
            // Under the lock: a pack asked for from now on is either held already or looked for after this.
            lock (_gate)
                if (!_held.ContainsKey(sha) && (name.EndsWith(".part", StringComparison.Ordinal) || !needed.Contains(sha))) TryDelete(file);
        }
    }

    /// <summary>
    /// Unpacks a pack into <paramref name="to"/>. Every entry must be a file or folder under assets/ that stays there,
    /// and the files together at most <see cref="MaxBytes"/>, counted as they are written (a zip can lie about sizes).
    /// Throws <see cref="InvalidDataException"/>; what was already written is the caller's to delete.
    /// </summary>
    public static void Unpack(string zipPath, string to, long maxBytes = MaxBytes)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count is 0 or > MaxEntries) throw new InvalidDataException("the pack has no files, or too many");
        var assets = Path.GetFullPath(Path.Combine(to, "assets")) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(assets);
        var bad = Path.GetInvalidFileNameChars(); // ":" and "\" among them
        var buffer = new byte[1 << 16];
        long total = 0;
        foreach (var e in zip.Entries)
        {
            var parts = e.FullName.TrimEnd('/').Split('/');
            var path = parts.Any(p => p.Length == 0 || p.IndexOfAny(bad) >= 0) ? "" : Path.GetFullPath(Path.Combine(to, e.FullName));
            if (!e.FullName.StartsWith(Folder, StringComparison.Ordinal) || parts.Contains("..") || !path.StartsWith(assets, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"the pack writes outside its folder ({e.FullName})");
            if (e.FullName.EndsWith('/')) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var from = e.Open();
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
            int n;
            while ((n = from.Read(buffer)) > 0)
            {
                if ((total += n) > maxBytes) throw new InvalidDataException("the pack unpacks to too much");
                file.Write(buffer, 0, n);
            }
        }
    }
}
