using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Issues;

/// <summary>
/// Saves an edited description. The text is Crew's Markup (what the issue page shows), with images as
/// "[image: name]" tokens. Saved as Jira wiki markup (REST v2) so images show as thumbnails where they are.
/// </summary>
public class DescriptionService(IJiraClient jira)
{
    public const int MaxLength = 30000;

    /// <param name="attachments">The issue's attachment names: tokens naming one of these (or a new image) stay images.</param>
    /// <param name="newImages">Pasted images, already named as their tokens say; only those still in the text are uploaded.</param>
    public async Task SaveAsync(string issueKey, string text, IReadOnlyList<TeamMember> team, IReadOnlyCollection<string> attachments,
        IReadOnlyList<UploadFile> newImages, CancellationToken ct)
    {
        text = Ai.Highlights.ForJira(text).Trim();
        if (text.Length > MaxLength) throw new JiraException(400, $"The description is longer than {MaxLength} characters.");
        // Pasted pictures ([image: name]) and files ([file: name], e.g. a long paste made a file) still in the text.
        var used = Adf.ImageTokens.Matches(text).Concat(Adf.FileTokens.Matches(text))
            .Select(m => m.Groups["name"].Value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var upload = newImages.Where(f => used.Contains(f.FileName)).ToList();
        if (upload.FirstOrDefault(i => i.Data.LongLength > CommentService.MaxImageBytes) is { } big)
            throw new JiraException(400, $"{big.FileName} is larger than {CommentService.MaxImageBytes / 1024 / 1024} MB.");
        if (upload.Count > 0) await jira.AddAttachmentsAsync(issueKey, upload, ct);
        var images = attachments.Concat(upload.Select(f => f.FileName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        await jira.SetWikiDescriptionAsync(issueKey, ToWiki(text, team, images), ct);
    }

    /// <summary>Markup → wiki: formatting and @mentions as in comments, known image tokens as !name|thumbnail!.</summary>
    public static string ToWiki(string text, IReadOnlyList<TeamMember> team, IReadOnlySet<string> images)
    {
        var names = new List<string>();
        // Swap images for placeholders the wiki escaping leaves alone, then put the wiki image back.
        var marked = Adf.ImageTokens.Replace(Handles.Tag(text, team), m =>
        {
            var name = m.Groups["name"].Value.Trim();
            if (name.Length == 0 || !images.Contains(name)) return m.Value;
            names.Add(name);
            return "\u0001" + (names.Count - 1) + "\u0001";
        });
        // Attached files (pdf, zip ...) the same way, back as [^name] links.
        var files = new List<string>();
        marked = Adf.FileTokens.Replace(marked, m =>
        {
            var name = m.Groups["name"].Value.Trim();
            if (name.Length == 0 || !images.Contains(name)) return m.Value;
            files.Add(name);
            return "\u0002" + (files.Count - 1) + "\u0002";
        });
        var wiki = Markup.ToWiki(marked, word => Handles.Resolve(word, team).Member is { } x ? new Adf.Mention(x.AccountId, x.DisplayName) : null);
        for (var i = 0; i < names.Count; i++) wiki = wiki.Replace("\u0001" + i + "\u0001", "!" + names[i] + "|thumbnail!");
        for (var i = 0; i < files.Count; i++) wiki = wiki.Replace("\u0002" + i + "\u0002", "[^" + files[i] + "]");
        return wiki;
    }
}
