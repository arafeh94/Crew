using System.Text.RegularExpressions;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Issues;

/// <summary>Posts a comment on a Jira issue, turning "@Sam" / "@sam.astor" into real mentions of team members.</summary>
public partial class CommentService(IJiraClient jira)
{
    public const int MaxLength = 5000;

    public const long MaxImageBytes = 25 * 1024 * 1024;

    /// <summary>
    /// Posts the comment. With images: uploads them to the issue, then posts the comment in wiki markup so
    /// the images show inside it (Jira's ADF can't reference an uploaded file reliably).
    /// </summary>
    public async Task<PostedComment> PostAsync(string issueKey, string text, IReadOnlyList<TeamMember> team, CancellationToken ct,
        IReadOnlyList<UploadFile>? images = null)
    {
        text = Ai.Highlights.ForJira(text).Trim(); // urgent marks are for Crew's UI; **bold** becomes Jira bold
        images ??= [];
        if (text.Length == 0 && images.Count == 0) throw new JiraException(400, "The comment is empty.");
        if (text.Length > MaxLength) throw new JiraException(400, $"The comment is longer than {MaxLength} characters.");
        if (!IssueKey().IsMatch(issueKey)) throw new JiraException(400, $"\"{issueKey}\" is not an issue key.");
        if (images.FirstOrDefault(i => i.Data.LongLength > MaxImageBytes) is { } big)
            throw new JiraException(400, $"{big.FileName} is larger than {MaxImageBytes / 1024 / 1024} MB.");
        var key = issueKey.ToUpperInvariant();
        if (images.Count == 0) return await jira.AddCommentAsync(key, Body(text, team), ct);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var named = images.Select((f, i) => f with { FileName = UploadName(f.FileName, stamp, i) }).ToList();
        var uploaded = await jira.AddAttachmentsAsync(key, named, ct);
        var names = uploaded.Count == named.Count ? uploaded.Select(a => a.FileName).ToList() : named.Select(f => f.FileName).ToList();
        return await jira.AddWikiCommentAsync(key, WikiBody(text, team, names), ct);
    }

    /// <summary>
    /// Saves a posted comment's new text (Crew markup, as the comment shows it): formatting and @names as when posting,
    /// and the pictures and files it shows ([image: name], [file: name], among <paramref name="attachments"/>) kept.
    /// </summary>
    public async Task EditAsync(string issueKey, string commentId, string text, IReadOnlyList<TeamMember> team,
        IReadOnlyCollection<string> attachments, CancellationToken ct)
    {
        text = Ai.Highlights.ForJira(text).Trim();
        if (text.Length == 0) throw new JiraException(400, "The comment is empty.");
        if (text.Length > MaxLength) throw new JiraException(400, $"The comment is longer than {MaxLength} characters.");
        if (!IssueKey().IsMatch(issueKey)) throw new JiraException(400, $"\"{issueKey}\" is not an issue key.");
        var wiki = DescriptionService.ToWiki(text, team, attachments.ToHashSet(StringComparer.OrdinalIgnoreCase));
        await jira.EditWikiCommentAsync(issueKey.ToUpperInvariant(), commentId, wiki, ct);
    }

    /// <summary>A unique, markup-safe name: "my shot.png" → "my-shot-20261201-091500.png" (so !name! finds this upload).</summary>
    public static string UploadName(string original, string stamp, int index)
    {
        var ext = System.IO.Path.GetExtension(original);
        var stem = SafeName().Replace(System.IO.Path.GetFileNameWithoutExtension(original), "-").Trim('-');
        if (stem.Length == 0) stem = "image";
        if (stem.Length > 60) stem = stem[..60];
        return $"{stem}-{stamp}{(index > 0 ? "-" + (index + 1) : "")}{(ext.Length > 0 ? ext.ToLowerInvariant() : ".png")}";
    }

    /// <summary>
    /// The comment in Jira wiki markup (see <see cref="Markup"/>): formatting becomes wiki formatting, team @names
    /// become [~accountid:…] mentions, other wiki characters are escaped, and each image is shown with !name|thumbnail!.
    /// </summary>
    public static string WikiBody(string text, IReadOnlyList<TeamMember> team, IReadOnlyList<string> imageNames)
    {
        var sb = new System.Text.StringBuilder(Markup.ToWiki(text, word => Resolve(word, team)));
        foreach (var name in imageNames)
        {
            if (sb.Length > 0) sb.Append("\n\n");
            // Images show inside the comment; other files (pdf, zip, logs ...) as a link to the attachment.
            if (IsImage(name)) sb.Append('!').Append(name).Append("|thumbnail!");
            else sb.Append("[^").Append(name).Append(']');
        }
        return sb.ToString();
    }

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    public static bool IsImage(string fileName) => ImageExtensions.Contains(System.IO.Path.GetExtension(fileName));

    /// <summary>The mention an @word stands for among <paramref name="team"/>, for <see cref="Markup.ToAdf"/>.</summary>
    public static Func<string, Adf.Mention?> Mentions(IReadOnlyList<TeamMember> team) => word => Resolve(word, team);

    private static Adf.Mention? Resolve(string word, IReadOnlyList<TeamMember> team) =>
        Handles.Resolve(word, team).Member is { } m ? new Adf.Mention(m.AccountId, m.DisplayName) : null;

    [GeneratedRegex(@"[^A-Za-z0-9._-]+")]
    private static partial Regex SafeName();

    /// <summary>The ADF body; exposed for tests.</summary>
    public static object Body(string text, IReadOnlyList<TeamMember> team) =>
        Markup.ToAdf(text, word => Resolve(word, team));

    /// <summary>
    /// "@discord", "@lounge" (any <see cref="DiscordChannel"/> handle) become an invite to that channel, so the
    /// comment notifies whoever is tagged and Jira keeps a record that a meeting was asked for.
    /// </summary>
    public static string ExpandDiscord(string text, IReadOnlyList<DiscordChannel> channels) =>
        Word().Replace(text, m => channels.FirstOrDefault(c => c.Handle.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) is { Url.Length: > 0 } ch
            ? $"join the {ch.Name}: {ch.Url.Trim()}"
            : m.Value);

    /// <summary>The text without its channel @handles (for drafting an issue; the links are added separately).</summary>
    public static string WithoutInvites(string text, IReadOnlyList<DiscordChannel> channels) =>
        Regex.Replace(Word().Replace(text, m => channels.Any(c => c.Handle.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) ? "" : m.Value), @"[ \t]{2,}", " ").Trim();

    /// <summary>"Join the Discord meet: url", one line per channel.</summary>
    public static string InviteLines(IReadOnlyList<DiscordChannel> channels) =>
        string.Join("\n", channels.Select(c => $"Join the {c.Name}: {c.Url.Trim()}"));

    /// <summary>The channels a comment invites to, once each, in the order written.</summary>
    public static IReadOnlyList<DiscordChannel> Invited(string text, IReadOnlyList<DiscordChannel> channels) =>
        Word().Matches(text)
            .Select(m => channels.FirstOrDefault(c => c.Url.Length > 0 && c.Handle.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
            .OfType<DiscordChannel>()
            .Distinct()
            .ToList();

    [GeneratedRegex(@"(?<![\p{L}\p{N}@])@([\p{L}\p{N}]+)(?![\p{L}\p{N}_-])")]
    private static partial Regex Word();

    /// <summary>
    /// "@dev", "@uat" (any branch in <paramref name="branches"/>, Settings → Projects → Base branches) become the
    /// branch name as code ("merged into `dev`"), so Jira shows a branch, not a person.
    /// </summary>
    public static string ExpandBranches(string text, IReadOnlyList<string> branches) =>
        BranchWord().Replace(text, m => MatchBranch(m, branches) is { } b ? $"`{b}`" + m.Groups[1].Value[b.Length..] : m.Value);

    /// <summary>The branches a text tags, once each, in the order written.</summary>
    public static IReadOnlyList<string> TaggedBranches(string text, IReadOnlyList<string> branches) =>
        BranchWord().Matches(text).Select(m => MatchBranch(m, branches)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The branch an @word names (trailing punctuation such as "@dev." ignored), as the list spells it.</summary>
    private static string? MatchBranch(Match m, IReadOnlyList<string> branches)
    {
        var word = m.Groups[1].Value.TrimEnd('.', '-', '/');
        return branches.FirstOrDefault(b => b.Equals(word, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"(?<![\p{L}\p{N}@`])@([\p{L}\p{N}][\p{L}\p{N}._/-]*)")]
    private static partial Regex BranchWord();

    /// <summary>Team members a comment would mention (for the confirm box).</summary>
    public static IReadOnlyList<TeamMember> Mentioned(string text, IReadOnlyList<TeamMember> team) =>
        Mention().Matches(text)
            .Select(x => Handles.Resolve(x.Groups[1].Value.TrimEnd('.', '-', '_'), team).Member)
            .OfType<TeamMember>()
            .DistinctBy(m => m.AccountId)
            .ToList();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*-\d+$")]
    private static partial Regex IssueKey();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])@([\p{L}\p{N}._-]+)")]
    private static partial Regex Mention();
}
