using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// A local operation that conflicted (spec 6), to resolve with Claude: a merge, a pull, a cherry-pick or a revert,
/// started again in a worktree of its own.
/// </summary>
/// <param name="Branch">The branch it lands on (the one checked out).</param>
/// <param name="Ref">What comes in: a branch or a commit (a pull's: its upstream, read when it starts).</param>
/// <param name="Label">"Merging dev into ship", as the conflict toast said it.</param>
/// <param name="OfMerge">A cherry-pick or revert of a merge commit: against its first parent (-m 1), as the Git tab does it.</param>
public sealed record ResolveOp(string Kind, string Branch, string Ref, string Label, bool OfMerge = false)
{
    public const string Merge = "merge", Pull = "pull", CherryPick = "cherry-pick", Revert = "revert";

    /// <summary>What comes in, for the diff's right side: "dev", "upstream" (a pull), "a1b2c3d".</summary>
    public string Incoming => Kind == Pull ? "upstream" : Kind is CherryPick or Revert && Ref.Length > 7 ? Ref[..7] : Ref;

    /// <summary>git's arguments, in the worktree.</summary>
    public IReadOnlyList<string> Args => Kind switch
    {
        CherryPick => ["cherry-pick", .. Mainline, Ref],
        Revert => ["revert", "--no-edit", .. Mainline, Ref],
        _ => ["merge", "--no-edit", "--no-ff", Ref],
    };

    private string[] Mainline => OfMerge ? ["-m", "1"] : [];
}

/// <summary>A resolve's worktree before Claude works in it: its commit and what its index holds, path by path.</summary>
public sealed record ResolveSnapshot(string Head, IReadOnlyDictionary<string, string> Index);

/// <summary>One conflict of a file: its lines on our side, the common ancestor's (diff3), and theirs.</summary>
public sealed record ConflictPart(IReadOnlyList<string> Ours, IReadOnlyList<string>? Base, IReadOnlyList<string> Theirs);

/// <summary>A file with conflict markers: the unchanged lines between conflicts (one more than the conflicts) and the conflicts.</summary>
public sealed record MarkedFile(IReadOnlyList<IReadOnlyList<string>> Context, IReadOnlyList<ConflictPart> Parts, bool Crlf);

/// <summary>
/// Resolving a local conflict with Claude: the conflicts of each file, Claude's resolution of each (found in the file it
/// wrote, between the lines that didn't change), its reason, and the file put back together from each decision.
/// </summary>
public static partial class LocalResolve
{
    /// <summary>A file's conflicts, from git's markers (<see cref="GitDiffService.SplitConflictsAt"/>, the diff view's own reading).</summary>
    public static MarkedFile Parse(string text)
    {
        var s = GitDiffService.SplitConflictsAt(text.Replace("\r\n", "\n"));
        var ours = s.Ours.Split('\n');
        var theirs = s.Theirs.Split('\n');
        var context = new List<IReadOnlyList<string>>();
        var parts = new List<ConflictPart>();
        var at = 0;
        foreach (var spot in s.Spots)
        {
            var (o, t) = (spot.OursLine - 1, spot.TheirsLine - 1);
            context.Add(ours[at..o]);
            parts.Add(new ConflictPart(ours[o..(o + spot.OursCount)], spot.Before, theirs[t..(t + spot.TheirsCount)]));
            at = o + spot.OursCount;
        }
        context.Add(ours[at..]);
        return new MarkedFile(context, parts, text.Contains("\r\n"));
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n');

    /// <summary>A text as lines to put in a file: none for an empty one.</summary>
    private static IReadOnlyList<string> TextLines(string text) => text.Length == 0 ? [] : Lines(text.EndsWith('\n') ? text[..^1].TrimEnd('\r') : text);

    /// <summary>A conflict's side as text, for the view and for a decision (Take ours / Take theirs).</summary>
    public static string Side(IReadOnlyList<string> lines) => string.Join("\n", lines);

    /// <summary>
    /// Claude's resolution of each conflict, read from the file it wrote: what's between the unchanged lines around each
    /// conflict. Null for a conflict whose place can't be found (Claude changed the lines around it, or two conflicts
    /// touch): that one is decided from the sides.
    /// </summary>
    public static IReadOnlyList<string?> ClaudeParts(MarkedFile f, string resolved)
    {
        var none = f.Parts.Select(_ => (string?)null).ToList();
        var r = Lines(resolved);
        if (!StartsAt(r, 0, f.Context[0])) return none;
        var pos = f.Context[0].Count;
        var found = new List<string?>();
        for (var k = 0; k < f.Parts.Count; k++)
        {
            var next = f.Context[k + 1];
            var last = k == f.Parts.Count - 1;
            int at;
            if (last) at = r.Length - next.Count;
            else if (next.Count == 0) return none; // two conflicts touching: no line tells where one ends
            else
            {
                at = -1;
                for (var j = pos; j + next.Count <= r.Length; j++)
                    if (StartsAt(r, j, next)) { at = j; break; }
            }
            if (at < pos || !StartsAt(r, at, next)) return none;
            found.Add(Side(r[pos..at]));
            pos = at + next.Count;
        }
        return found;
    }

    private static bool StartsAt(string[] lines, int at, IReadOnlyList<string> want)
    {
        if (at < 0 || at + want.Count > lines.Length) return false;
        for (var i = 0; i < want.Count; i++) if (lines[at + i] != want[i]) return false;
        return true;
    }

    /// <summary>The file put back together: the unchanged lines with each conflict's chosen text, in the file's own line ends.</summary>
    public static string Compose(MarkedFile f, IReadOnlyList<string> chosen)
    {
        if (chosen.Count != f.Parts.Count) throw new ArgumentException($"{f.Parts.Count} conflicts, {chosen.Count} decisions");
        var lines = new List<string>(f.Context[0]);
        for (var k = 0; k < f.Parts.Count; k++)
        {
            lines.AddRange(TextLines(chosen[k]));
            lines.AddRange(f.Context[k + 1]);
        }
        var text = string.Join("\n", lines);
        return f.Crlf ? text.Replace("\n", "\r\n") : text;
    }

    // "src/Cart.cs #2: kept both checks", with or without a list mark or backticks.
    [GeneratedRegex(@"^\s*(?:[-*]\s+)?`?(?<path>[^\s`#]+)`?\s+#(?<n>\d+)\s*[:\u2014-]\s*(?<why>.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex WhyLine();

    /// <summary>Claude's reason for each conflict, from its report's "path #n: why" lines (n from 1 in each file).</summary>
    public static IReadOnlyDictionary<(string Path, int N), string> Whys(string report)
    {
        var whys = new Dictionary<(string, int), string>();
        foreach (Match m in WhyLine().Matches(report))
            whys[(m.Groups["path"].Value.Replace('\\', '/'), int.Parse(m.Groups["n"].Value))] = m.Groups["why"].Value;
        return whys;
    }

    /// <summary>The agent's request: resolve these files' conflicts, nothing else, and say why for each.</summary>
    public static string Prompt(ResolveOp op, IReadOnlyList<string> files) =>
        $"{op.Label} conflicts in {files.Count} file{(files.Count == 1 ? "" : "s")}: {string.Join(", ", files)}.\n" +
        $"Resolve every conflict in them: keep what both sides meant (ours is {op.Branch}'s, theirs is what comes in), and take the markers out. " +
        "Read the code around each conflict, and the history if it helps. Change nothing outside the conflicts and don't commit, stage or switch " +
        "branches: Crew shows the developer each resolution to check.\n" +
        "At the end, write one line per conflict, in each file's order, exactly like this (n counts from 1 in each file):\n" +
        "<path> #<n>: <why, in a few words>";
}
