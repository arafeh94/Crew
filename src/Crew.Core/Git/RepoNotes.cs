using System.Text.Json;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// Repo notes (spec 8): what the developer taught Claude in a repo that isn't written down there yet ("use IssueHub",
/// "tests in xUnit"), sent with every thread in it. Kept per repo in LocalState, never in the repo.
/// </summary>
public sealed partial class RepoNotes(string path)
{
    /// <summary>The longest a note is: a rule, not a document.</summary>
    public const int MaxLength = 300;

    private Dictionary<string, List<string>>? _repos;
    private readonly object _gate = new();

    private static string Key(string repo) => repo.TrimEnd('\\', '/').ToLowerInvariant();

    private Dictionary<string, List<string>> Load()
    {
        if (_repos is not null) return _repos;
        try { _repos = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(path)) ?? [] : []; }
        catch (JsonException) { _repos = []; } // a broken file starts over
        return _repos;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_repos));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The repo's notes, oldest first.</summary>
    public IReadOnlyList<string> All(string repo)
    {
        lock (_gate) return Load().TryGetValue(Key(repo), out var notes) ? [.. notes] : [];
    }

    /// <summary>A note added (one line, cut at <see cref="MaxLength"/>); false when it's empty or there already.</summary>
    public bool Add(string repo, string note)
    {
        note = Regex.Replace(note, @"\s+", " ").Trim();
        if (note.Length == 0) return false;
        if (note.Length > MaxLength) note = note[..MaxLength].TrimEnd() + "\u2026";
        lock (_gate)
        {
            var all = Load();
            var notes = all.TryGetValue(Key(repo), out var had) ? had : all[Key(repo)] = [];
            if (notes.Contains(note, StringComparer.OrdinalIgnoreCase)) return false;
            notes.Add(note);
            Save();
            return true;
        }
    }

    /// <summary>A note taken away.</summary>
    public void Remove(string repo, string note)
    {
        lock (_gate)
        {
            if (!Load().TryGetValue(Key(repo), out var notes) || notes.RemoveAll(n => n == note) == 0) return;
            Save();
        }
    }

    [GeneratedRegex(@"^(.+?[.!?])(\s|$)", RegexOptions.Singleline)]
    private static partial Regex FirstSentence();

    /// <summary>What Remember on an answer offers to keep: its first sentence, without Markdown marks, to edit before.</summary>
    public static string Suggest(string answer)
    {
        var line = answer.Split('\n').Select(l => l.Trim().TrimStart('#', '-', '*', '>', ' ').Replace("**", "").Replace("`", "")).FirstOrDefault(l => l.Length > 0) ?? "";
        var first = FirstSentence().Match(line) is { Success: true } m ? m.Groups[1].Value : line;
        return first.Length > MaxLength ? first[..MaxLength].TrimEnd() : first;
    }
}
