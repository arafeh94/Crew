using Crew.Core.Git;

namespace Crew.App.Views;

/// <summary>
/// The diff view's conflicts, one view for a pull request's (Diff tab) and a local merge's (the Git tab's Resolve):
/// above each conflict on both sides, the lines when the branches parted and what each side did to them; for a local
/// one, under each conflict, Claude's resolution with its reason and the decision (Accept · Ours · Theirs · Edit).
/// </summary>
internal static class ConflictViews
{
    /// <summary>One conflict's decision bar: Claude's text (null: it left this one), its reason, both sides, and what's decided.</summary>
    public sealed record Decide(string? Claude, string? Why, string Ours, string Theirs, string? Choice, string? Text);

    /// <summary>
    /// The view's data for <paramref name="c"/>; null when there's nothing to draw over the two sides (no ancestor's
    /// lines and no decisions). <paramref name="decide"/>, by conflict, for a local resolve.
    /// </summary>
    public static object? Of(ConflictFile c, string baseName, string leftName, string rightName, IReadOnlyList<Decide>? decide = null)
    {
        var changes = c.Changes().ToDictionary(x => x.Spot);
        if (changes.Count == 0 && decide is null) return null;
        var spots = c.At.Select((s, i) =>
        {
            var known = changes.TryGetValue(s, out var ch);
            return new
            {
                before = s.Before ?? [],
                left = new { line = s.OursLine, count = s.OursCount, added = known ? ch.Ours.Added : [], removed = known ? ch.Ours.Removed : [] },
                right = new { line = s.TheirsLine, count = s.TheirsCount, added = known ? ch.Theirs.Added : [], removed = known ? ch.Theirs.Removed : [] },
                hasBefore = s.Before is not null,
                decide = decide is not null && i < decide.Count
                    ? new { claude = decide[i].Claude, why = decide[i].Why, ours = decide[i].Ours, theirs = decide[i].Theirs, choice = decide[i].Choice, text = decide[i].Text }
                    : null,
            };
        }).ToList();
        return new { baseName, leftName, rightName, ancestor = c.Ancestor, spots };
    }
}
