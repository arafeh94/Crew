using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Crew.Core.Git;
using Crew.Core.Phone;

namespace Crew.App.Services;

/// <summary>
/// The files of Claude's answers: their list goes with the answer, and one file's content only when a phone asks for it. A
/// file is always looked up among those of its thread, so a phone's request can't name any other.
/// </summary>
internal sealed partial class PhoneWork
{
    private const int TextMost = 1024 * 1024, Side = 2000, PagesMost = 200;
    private const long ReadMost = 64 * 1024 * 1024;
    private const string TooBig = "This file is too big for the phone. Open it on your PC.", NoText = "This file has no text to show.", NotDrawn = "This file can't be drawn. Open it on your PC.";

    private readonly ConcurrentDictionary<string, (string Of, IReadOnlyList<PhoneTurnFile> Files)> _turnFiles = [];
    /// <summary>The piece of a long file that was sent last: which change of it, and its first and last line.</summary>
    private readonly ConcurrentDictionary<string, (long Changed, int From, int To)> _pieces = [];

    private static LinkedProject? LinkOf(string? id) => id is null ? null : LinkedProjects.Open(S.LinkedProjects, S.GitRepos()).FirstOrDefault(l => l.Id == id);

    private static string FilePrefix(PhonePublisher to, string threadId) => $"f-{to.Ids.Opaque(threadId)}-";

    private async Task<PhoneFileSource> FilesFromAsync(string repo, GitThread t, PhonePublisher to, Func<string?, string> safe, CancellationToken ct)
    {
        await ReadCommitsAsync(repo, t, to, ct);
        IReadOnlyList<string> repos = LinkOf(t.Link)?.Repos ?? [repo];
        PhoneFileIndex? index = null; // read only when an answer isn't known yet
        var prefix = FilePrefix(to, t.Id);
        return new(repo, repos.ToDictionary(r => r, Folder, StringComparer.OrdinalIgnoreCase), safe, h => _commits.GetValueOrDefault(repo + "|" + h), id => Host.GitThreads.Get(repo, id),
            path => (index ??= new PhoneFileIndex([.. repos.Select(r => (r, Folder(r), Listed(r)))], (r, f) => SizeOf(r, f) is not null)).Find(path),
            (r, f) => prefix + to.Ids.Opaque((r + "|" + f).ToLowerInvariant()), SizeOf);
    }

    /// <summary>What git lists in a repository, new files too.</summary>
    private static IEnumerable<string> Listed(string repo)
    {
        try { return new ProcessGitRunner().RunAsync(repo, ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], CancellationToken.None).GetAwaiter().GetResult().Split('\0', StringSplitOptions.RemoveEmptyEntries); }
        catch (Exception ex) when (ex is GitException or InvalidOperationException) { return []; }
    }

    private static long? SizeOf(string repo, string rel)
    {
        if (!PhoneFileAccess.IsPlain(rel)) return null;
        try { return new FileInfo(RepoFileOps.Full(repo, rel)) is { Exists: true } f ? f.Length : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>An answer's files, found once: they stay what they were when it was written, until its changes do otherwise.</summary>
    private IReadOnlyList<PhoneTurnFile> TurnFiles(GitThread t, int i, PhoneFileSource from)
    {
        var key = $"{t.Id}/{i}";
        var of = string.Join('\n', PhoneMap.ChangesOf(t, i, from.Child).Select(c => c.Hash + c.Undone).Concat(PhoneMap.After(t, i).Where(x => x.Role == "touched").SelectMany(x => x.Plan ?? [])).Concat(t.Turns[i].Touched ?? []).Prepend(t.Link + "|" + t.Turns[i].Text));
        if (_turnFiles.TryGetValue(key, out var had) && had.Of == of) return had.Files;
        var files = PhoneFileList.OfTurn(t, i, from);
        _turnFiles[key] = (of, files);
        return files;
    }

    private async Task<PhoneOutcome> OpenFilesAsync(string id, PhonePublisher to, CancellationToken ct)
    {
        if (FindThread(id) is not { } at) return PhoneOutcome.Failed("This thread isn't on your PC any more.");
        var all = await Task.Run(() => ThreadFilesAsync(at.Repo, at.Thread, to, ct), ct);
        // As big as they are now, not as they were when each answer came.
        to.Open(PhoneFileList.Thread(id, [.. all.Select(t => (IReadOnlyList<PhoneTurnFile>)[.. t.Select(f => f with { Size = SizeOf(f.Repo, f.Path) })])], DateTimeOffset.Now));
        return PhoneOutcome.Done();
    }

    private async Task<IReadOnlyList<IReadOnlyList<PhoneTurnFile>>> ThreadFilesAsync(string repo, GitThread t, PhonePublisher to, CancellationToken ct)
    {
        var from = await FilesFromAsync(repo, t, to, await SafeAsync(repo, t.Link), ct);
        return [.. Enumerable.Range(0, t.Turns.Count).Where(i => t.Turns[i].Role is Crew.Core.Widgets.ChatTurn.Claude or "report").Select(i => TurnFiles(t, i, from))];
    }

    /// <summary>The file a ref stands for: one that an answer of its own thread made, changed or named.</summary>
    private async Task<(GitThread Thread, PhoneTurnFile File)?> FindFileAsync(string reference, PhonePublisher to, CancellationToken ct)
    {
        foreach (var repo in S.GitRepos())
            foreach (var t in Host.GitThreads.All(repo).Where(t => reference.StartsWith(FilePrefix(to, t.Id), StringComparison.Ordinal)))
                return (await Task.Run(() => ThreadFilesAsync(repo, t, to, ct), ct)).Reverse().SelectMany(f => f).FirstOrDefault(f => f.Ref == reference) is { } file ? (t, file) : null;
        return null;
    }

    private async Task<PhoneOutcome> OpenFileAsync(PhoneCommand.Open c, PhonePublisher to, CancellationToken ct)
    {
        var cut = c.Key.IndexOf('/');
        var (reference, page) = cut < 0 ? (c.Key, 1) : (c.Key[..cut], int.Parse(c.Key[(cut + 1)..], System.Globalization.CultureInfo.InvariantCulture));
        if (await FindFileAsync(reference, to, ct) is not { File: var f }) return PhoneOutcome.Failed(PhoneFileAccess.Gone);
        if (f.Kind != PhoneFileList.Design && cut >= 0) return PhoneOutcome.Failed("This file has no pages.");
        if (f.Kind == PhoneFileList.Other) return PhoneOutcome.Failed(NoText);
        var (open, error) = await Task.Run(() => PhoneFileAccess.Open(f.Repo, f.Path), ct);
        if (open is null) return PhoneOutcome.Failed(error!);
        byte[] data;
        long changed;
        await using (open)
        {
            changed = new DateTimeOffset(File.GetLastWriteTimeUtc(open.SafeFileHandle)).ToUnixTimeMilliseconds();
            if (c.Have == changed && (c.Line is not { } at || _pieces.TryGetValue(c.Key, out var sent) && sent.Changed == changed && at >= sent.From && at <= sent.To) && to.Touch("file", c.Key)) return PhoneOutcome.Done();
            if (open.Length > ReadMost) return PhoneOutcome.Failed(TooBig);
            data = new byte[open.Length];
            try { await open.ReadExactlyAsync(data, ct); }
            catch (Exception ex) when (ex is IOException) { return PhoneOutcome.Failed("This file is being written now. Try again."); }
        }
        (string, object?)[] about = [("name", f.Name), ("folder", f.Folder), ("kind", f.Kind), ("format", f.Format), ("size", (long)data.Length), ("changed", changed)];
        if (f.Format is not null) return await ShowDocumentAsync(c.Key, f, data, changed, page, about, to, ct);
        return f.Kind is PhoneFileList.Design or PhoneFileList.Picture ? await ShowPictureAsync(c.Key, f, data, page, about, to, ct) : await ShowTextAsync(c, f, data, changed, about, to);
    }

    private async Task<PhoneOutcome> ShowTextAsync(PhoneCommand.Open c, PhoneTurnFile f, byte[] data, long changed, (string, object?)[] about, PhonePublisher to)
    {
        var secrets = await SecretsAsync(f.Repo);
        return await Task.Run(() =>
        {
            if (PhoneFileAccess.TextOf(data) is not { } text) return PhoneOutcome.Failed(NoText);
            if (text.Contains("PRIVATE KEY-----", StringComparison.Ordinal)) return PhoneOutcome.Failed(PhoneFileAccess.Secret);
            text = PhoneText.Code(text, secrets);
            // A record writes some letters with more bytes than the file does: a smaller piece when it doesn't fit.
            for (var most = Math.Min(TextMost, to.MaxItemBytes - 2000); most > 1000; most = most * 3 / 4)
            {
                var piece = PhoneFileList.PieceOf(text, c.Line, most);
                var record = PhoneRecord.Of("file", c.Key, [.. about, ("text", piece.Text), ("from", piece.From > 1 ? piece.From : null), ("cut", piece.Cut ? true : null)]);
                if (Encoding.UTF8.GetByteCount(record.ToText()) > to.MaxItemBytes) continue;
                _pieces[c.Key] = (changed, piece.From, piece.Cut ? piece.From + piece.Text.Count(x => x == '\n') : int.MaxValue);
                return to.Open(record) ? PhoneOutcome.Done() : PhoneOutcome.Failed(TooBig);
            }
            return PhoneOutcome.Failed(TooBig);
        });
    }

    private static async Task<PhoneOutcome> ShowPictureAsync(string key, PhoneTurnFile f, byte[] data, int page, (string, object?)[] about, PhonePublisher to, CancellationToken ct)
    {
        var pages = new List<JsonNode>();
        if (f.Kind == PhoneFileList.Design)
        {
            if (await PhoneService.OnUi(() => DesignShots.PageAsync(f.Name, data, page, Side, PagesMost, ct)) is not { } design) return PhoneOutcome.Failed(NotDrawn);
            if (design.Png is null) return PhoneOutcome.Failed("The design doesn't have this page any more.");
            data = design.Png;
            pages.AddRange(design.Pages.Select(p => PhoneRecord.Object(("name", p.Name), ("w", p.Width), ("h", p.Height))));
        }
        else if (f.Name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            if (await PhoneService.OnUi(() => DesignShots.SvgAsync(data, Side, ct)) is not { } drawn) return PhoneOutcome.Failed(NotDrawn);
            data = drawn;
        }
        // Base64 makes it a third larger, and the record around it needs a little too (the pages' names most of it).
        var most = (to.MaxItemBytes - 2000 - Encoding.UTF8.GetByteCount(new JsonArray([.. pages.Select(p => p.DeepClone())]).ToJsonString())) / 4 * 3;
        var (mime, made) = await ChatPictures.AsPngAsync(data, Side, most) is { } png ? ("image/png", png) : (PhonePicture.Mime, await ChatPictures.SmallAsync(data, Side, most));
        if (made is not { } picture) return PhoneOutcome.Failed(NotDrawn);
        return to.Open(PhoneRecord.Of("file", key, [.. about, ("mime", mime), ("w", picture.Width), ("h", picture.Height), ("data", Convert.ToBase64String(picture.Data)), ("page", pages.Count > 0 ? page : null), ("pages", pages)]))
            ? PhoneOutcome.Done() : PhoneOutcome.Failed(TooBig);
    }
}
