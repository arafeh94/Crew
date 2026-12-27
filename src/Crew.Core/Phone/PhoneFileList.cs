using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Crew.Core.Git;
using Crew.Core.Widgets;

namespace Crew.Core.Phone;

/// <summary>How a text writes a file: exactly what stands there, the path in it and the line it points at.</summary>
public sealed record PhoneMention(string Said, string Path, int? Line);

/// <summary>A file of one of Claude's answers, for the phone's list; its content goes only when the phone asks for it.</summary>
/// <param name="Repo">The repository's folder on this PC: never sent.</param>
/// <param name="Path">From the repository's top, with "/".</param>
/// <param name="How">made, changed or named.</param>
public sealed record PhoneTurnFile(string Ref, string Repo, string Path, string Folder, string How, long? Size, int? Added, int? Removed, string? Diff, IReadOnlyList<PhoneMention> Says)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
    public string Kind => PhoneFileList.KindOf(Path);
    /// <summary>What a document is, whose kind says design (<see cref="PhoneFileList.FormatOf"/>).</summary>
    public string? Format => PhoneFileList.FormatOf(Path);
}

/// <summary>The files a project has, to find the one that an answer names.</summary>
public sealed class PhoneFileIndex
{
    private readonly Dictionary<string, List<(string Repo, string Path)>> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _linked;
    private readonly Func<string, string, bool> _exists;

    /// <param name="exists">Whether a repository has a file that git doesn't list (a build's picture); asked only for a path from the top.</param>
    /// <param name="repos">Each repository's folder, its name and its files from the top with "/". Several: a linked project.</param>
    public PhoneFileIndex(IReadOnlyList<(string Repo, string Name, IEnumerable<string> Files)> repos, Func<string, string, bool>? exists = null)
    {
        (_linked, _exists) = (repos.Count > 1, exists ?? ((_, _) => false));
        foreach (var (repo, name, files) in repos)
        {
            _names[repo] = name;
            foreach (var f in files)
            {
                var key = f[(f.LastIndexOf('/') + 1)..];
                if (!_byName.TryGetValue(key, out var list)) _byName[key] = list = [];
                list.Add((repo, f));
            }
        }
    }

    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The one file a path means: the end of its path, whole folders only. Null when none fits, or more than one does.</summary>
    public (string Repo, string Path)? Find(string path)
    {
        bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        path = path.Replace('\\', '/');
        if (path is [_, ':', '/', ..])
        {
            foreach (var repo in _names.Keys)
                if (path.StartsWith(repo.Replace('\\', '/').TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase) && path[(repo.TrimEnd('\\', '/').Length + 1)..] is var rel)
                    return _byName.GetValueOrDefault(rel[(rel.LastIndexOf('/') + 1)..])?.Where(f => f.Repo == repo && Is(f.Path, rel)).Take(1).ToList() is [var known] ? known : _exists(repo, rel) ? (repo, rel) : null;
            return null;
        }
        path = path.TrimStart('/');
        if (path.Length == 0) return null;
        if (!_byName.TryGetValue(path[(path.LastIndexOf('/') + 1)..], out var all)) all = [];
        // A folder that says it from the top settles it; a bare name doesn't.
        if (path.Contains('/') && all.Where(f => Is(f.Path, path) || _linked && Is(_names[f.Repo] + "/" + f.Path, path)).Take(2).ToList() is [var whole]) return whole;
        return all.Where(f => Is(f.Path, path) || (_names[f.Repo] + "/" + f.Path).EndsWith("/" + path, StringComparison.OrdinalIgnoreCase)).Take(2).ToList() switch { [var one] => one, [] => OnDisk(path), _ => null };
    }

    /// <summary>A file that git doesn't list, named by its path from the top.</summary>
    private (string Repo, string Path)? OnDisk(string path)
    {
        if (!_linked) return _names.Keys.FirstOrDefault() is { } only && _exists(only, path) ? (only, path) : null;
        foreach (var (repo, name) in _names)
            if (path.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase) && path[(name.Length + 1)..] is { Length: > 0 } rel && _exists(repo, rel)) return (repo, rel);
        return null;
    }
}

/// <summary>What the list of an answer's files is made of.</summary>
/// <param name="Repo">The repository the thread is kept with.</param>
/// <param name="Repos">Those it may show files of, with their names: its own, or its linked project's.</param>
/// <param name="Commit">A commit's files (null: not known).</param>
/// <param name="Find">The file of a path that an answer writes.</param>
/// <param name="Ref">The opaque name of a repository's file in this thread.</param>
/// <param name="Size">A file's bytes on the disk now; null when it isn't there.</param>
public sealed record PhoneFileSource(string Repo, IReadOnlyDictionary<string, string> Repos, Func<string?, string> Safe, Func<string, IReadOnlyList<PhoneFile>?> Commit, Func<string, GitThread?> Child,
    Func<string, (string Repo, string Path)?> Find, Func<string, string, string> Ref, Func<string, string, long?> Size);

/// <summary>The list of files that goes with an answer (docs/phone-protocol.md, Files).</summary>
public static partial class PhoneFileList
{
    public const int MostInTurn = 100, MostSays = 20, MostInThread = 500;
    public const string Design = "design", Picture = "picture", Markdown = "markdown", Code = "code", Other = "other";
    public const string Made = "made", Changed = "changed", Named = "named";

    private static readonly HashSet<string> Pictures = new(["png", "jpg", "jpeg", "gif", "bmp", "webp", "ico", "tif", "tiff", "svg"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Binary = new(["7z", "a", "aab", "apk", "avi", "bin", "class", "db", "dll", "doc", "exe", "fig", "figma", "gz", "iso", "jar", "lib", "m4a", "mkv", "mov", "mp3", "mp4",
        "msi", "msix", "nupkg", "o", "obj", "ogg", "otf", "pak", "pdb", "ppt", "pptx", "psd", "pyc", "pyd", "rar", "so", "sqlite", "tar", "ttf", "wasm", "wav", "webm", "whl", "woff", "woff2", "xfig", "zip"], StringComparer.OrdinalIgnoreCase);

    public const string Pdf = "pdf", Word = "word", Sheet = "sheet";

    /// <summary>pdf, word or sheet: a document sent as pictures of its pages. Null for every other file.</summary>
    public static string? FormatOf(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch { ".pdf" => Pdf, ".docx" => Word, ".xlsx" or ".xlsm" or ".xls" or ".ods" => Sheet, _ => null };

    /// <summary>What a phone does with the file. A document is a design to it: that is what version 1.1 has pages for.</summary>
    public static string KindOf(string path)
    {
        if (FormatOf(path) is not null) return Design;
        var ext = Path.GetExtension(path).TrimStart('.');
        return ext.ToLowerInvariant() switch { "figcraft" or "vectorcraft" => Design, "md" or "markdown" or "mdx" => Markdown, _ => Pictures.Contains(ext) ? Picture : Binary.Contains(ext) ? Other : Code };
    }

    /// <summary>Everything in a text that is written like a file: `code`, a link's address and a bare path.</summary>
    public static IReadOnlyList<PhoneMention> Mentions(string text)
    {
        var found = new Dictionary<string, PhoneMention>(StringComparer.Ordinal);
        void Add(string said) { if (!found.ContainsKey(said) && Read(said) is { } m) found[said] = m; }
        foreach (Match m in Written().Matches(text))
            if (m.Groups["code"] is { Success: true } code) Add(code.Value);
            else if (m.Groups["link"] is { Success: true } link) Add(link.Value);
            else if (m.Groups["bare"] is { Success: true } bare) Add(bare.Value.TrimEnd('.', ',', ':'));
        return [.. found.Values];
    }

    private static PhoneMention? Read(string said)
    {
        if (said.Length is 0 or > 400 || Shape().Match(said) is not { Success: true } m) return null;
        var path = m.Groups["path"].Value.Replace('\\', '/');
        if (path.Contains("://", StringComparison.Ordinal)) return null;
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        if (path.StartsWith("../", StringComparison.Ordinal) || path.Contains("/../", StringComparison.Ordinal) || path.EndsWith('/')) return null;
        int? line = int.TryParse(m.Groups["line"].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
        return path.Length == 0 ? null : new(said, path, line);
    }

    /// <summary>
    /// Which file each of an answer's words means. Two files are never given the same words, secret files are left out, and
    /// what stands in <paramref name="text"/> otherwise than it was written (a path of this PC) is found by <paramref name="safe"/>.
    /// </summary>
    /// <param name="raw">The answer as Claude wrote it.</param>
    /// <param name="text">The answer as the phone has it.</param>
    /// <param name="find">The file of a path, or null.</param>
    public static IReadOnlyDictionary<(string Repo, string Path), IReadOnlyList<PhoneMention>> Said(string raw, string text, Func<string?, string> safe, Func<string, (string Repo, string Path)?> find)
    {
        var said = new Dictionary<string, (PhoneMention Mention, (string Repo, string Path) File)?>(StringComparer.Ordinal);
        foreach (var m in Mentions(raw))
        {
            if (find(m.Path) is not { } file || PhoneMap.IsSecretFile(file.Path)) continue;
            var there = safe(m.Said);
            if (there.Length == 0 || there.Contains(PhoneText.Hidden, StringComparison.Ordinal) || !text.Contains(there, StringComparison.Ordinal)) continue;
            said[there] = said.TryGetValue(there, out var had) && had?.File != file ? null : (m with { Said = there }, file);
        }
        return said.Values.Where(x => x is not null).Select(x => x!.Value).GroupBy(x => x.File).ToDictionary(g => g.Key, g => (IReadOnlyList<PhoneMention>)[.. g.Select(x => x.Mention).Take(MostSays)]);
    }

    /// <summary>The files that go with the answer at <paramref name="i"/>: those it made or changed, then those it only names.</summary>
    public static IReadOnlyList<PhoneTurnFile> OfTurn(GitThread t, int i, PhoneFileSource from)
    {
        var files = new List<PhoneTurnFile>();
        void Add(string repo, string path, string how, int? added, int? removed, string? diff)
        {
            if (!from.Repos.TryGetValue(repo, out var name) || !PhoneFileAccess.IsPlain(path) || PhoneMap.IsSecretFile(path)) return;
            var at = files.FindIndex(f => f.Repo.Equals(repo, StringComparison.OrdinalIgnoreCase) && f.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (at >= 0)
                files[at] = files[at] with { How = files[at].How == Made ? Made : how, Added = files[at].Added + added ?? files[at].Added ?? added, Removed = files[at].Removed + removed ?? files[at].Removed ?? removed, Diff = diff ?? files[at].Diff };
            else
                files.Add(new(from.Ref(repo, path), repo, path, string.Join('/', new[] { from.Repos.Count > 1 ? name : "", path.Contains('/') ? path[..path.LastIndexOf('/')] : "" }.Where(p => p.Length > 0)), how, from.Size(repo, path), added, removed, diff, []));
        }

        foreach (var c in PhoneMap.ChangesOf(t, i, from.Child).Where(c => !c.Undone))
            foreach (var f in from.Commit(c.Hash) ?? [])
                if (f.Status.StartsWith('D')) files.RemoveAll(x => x.Repo == from.Repo && x.Path == f.Path);
                else Add(from.Repo, f.Path, f.Status.StartsWith('A') ? Made : Changed, f.Added + f.Removed > 0 ? f.Added : null, f.Added + f.Removed > 0 ? f.Removed : null, f.Ref);
        foreach (var path in t.Turns[i].Touched ?? []) if (from.Size(from.Repo, path) is not null) Add(from.Repo, path.Replace('\\', '/'), Changed, null, null, null);
        // A linked project's answer: "folder|path|path…", one a repository.
        foreach (var bits in PhoneMap.After(t, i).Where(x => x.Role == TouchedRole).SelectMany(x => x.Plan ?? []).Select(l => l.Split('|')))
            foreach (var path in bits.Skip(1)) if (from.Size(bits[0], path) is not null) Add(bits[0], path.Replace('\\', '/'), Changed, null, null, null);
        if (t.Turns[i].IsUser) return files;
        var said = Said(t.Turns[i].Text, from.Safe(t.Turns[i].Text), from.Safe, from.Find);
        foreach (var (repo, path) in said.Keys) if (!files.Any(f => Same(f, repo, path))) Add(repo, path, Named, null, null, null);
        return [.. files.Take(MostInTurn).Select(f => said.FirstOrDefault(s => Same(f, s.Key.Repo, s.Key.Path)).Value is { } says ? f with { Says = says } : f)];

        static bool Same(PhoneTurnFile f, string repo, string path) => f.Repo.Equals(repo, StringComparison.OrdinalIgnoreCase) && f.Path.Equals(path, StringComparison.OrdinalIgnoreCase);
    }

    private const string TouchedRole = "touched";

    /// <summary>One file as the list says it.</summary>
    public static JsonObject Of(PhoneTurnFile f, bool says) => PhoneRecord.Object(("ref", f.Ref), ("name", f.Name), ("folder", f.Folder), ("kind", f.Kind), ("format", f.Format), ("size", f.Size), ("how", f.How),
        ("added", f.Added), ("removed", f.Removed), ("diff", f.Diff),
        ("says", says ? f.Says.Select(s => (JsonNode)PhoneRecord.Object(("text", s.Said), ("line", s.Line))) : null));

    /// <summary>All the files a thread's answers made or changed, each once, the newest first.</summary>
    /// <param name="turns">Each answer's files, the oldest answer first.</param>
    public static PhoneRecord Thread(string threadId, IReadOnlyList<IReadOnlyList<PhoneTurnFile>> turns, DateTimeOffset at)
    {
        var all = turns.Reverse().SelectMany(t => t).Where(f => f.How != Named).GroupBy(f => f.Ref).Select(g => g.First() with { How = g.Any(f => f.How == Made) ? Made : Changed }).ToList();
        return PhoneRecord.Of("files", threadId, ("files", all.Take(MostInThread).Select(f => (JsonNode)Of(f, says: false))), ("more", all.Count > MostInThread), ("at", at));
    }

    /// <summary>
    /// A text file for the phone: whole when it's no more than <paramref name="most"/> bytes, or else the whole lines around
    /// <paramref name="line"/>.
    /// </summary>
    /// <param name="From">The number of the piece's first line.</param>
    public sealed record Piece(string Text, int From, bool Cut);

    public static Piece PieceOf(string text, int? line, int most)
    {
        text = text.ReplaceLineEndings("\n");
        var utf8 = System.Text.Encoding.UTF8;
        if (utf8.GetByteCount(text) <= most) return new(text, 1, false);
        var lines = text.Split('\n');
        int first = Math.Clamp((line ?? 1) - 1, 0, lines.Length - 1), last = first, size = utf8.GetByteCount(lines[first]);
        if (size > most) // one line that is too long by itself
        {
            var keep = most / 4;
            if (keep > 0 && char.IsHighSurrogate(lines[first][keep - 1])) keep--;
            return new(lines[first][..keep], first + 1, true);
        }
        // A quarter of it before the line, so that it's read in its place.
        for (var before = 0; first > 0 && utf8.GetByteCount(lines[first - 1]) + 1 is var n && before + n <= most / 4 && size + n <= most; before += n, size += n) first--;
        while (last < lines.Length - 1 && size + utf8.GetByteCount(lines[last + 1]) + 1 is var n && n <= most) { size = n; last++; }
        while (first > 0 && size + utf8.GetByteCount(lines[first - 1]) + 1 is var n && n <= most) { size = n; first--; }
        return new(string.Join('\n', lines[first..(last + 1)]), first + 1, true);
    }

    [GeneratedRegex(@"(?<ticks>`+)(?<code>[^`\n]+)\k<ticks>|\]\(<?(?<link>[^()\s<>]+)>?(?:\s+""[^""\n]*"")?\)|(?<![\w`/\\:.@-])(?<bare>(?:[A-Za-z]:[\\/]|\.{0,2}[\\/])?[\w.@+-]+(?:[\\/][\w.@+-]+)*\.[A-Za-z][A-Za-z0-9]{0,11}(?:(?::\d+(?:[-:]\d+)?)|#L\d+(?:-L?\d+)?)?)(?![\w/\\])")]
    private static partial Regex Written();

    [GeneratedRegex(@"\A(?<path>(?:[A-Za-z]:[\\/])?[^:#*?""<>|\r\n\t]+?)(?::(?<line>\d{1,7})(?:[-:]\d{1,7})?|#L(?<line>\d{1,7})(?:-L?\d{1,7})?)?\z")]
    private static partial Regex Shape();
}
