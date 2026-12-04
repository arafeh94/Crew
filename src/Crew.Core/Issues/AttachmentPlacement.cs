using System.Text.RegularExpressions;
using Crew.Core.Jira;

namespace Crew.Core.Issues;

/// <summary>
/// Where each of an issue's attachments shows on the issue page. Named "[image: x]" / "[file: x]" tokens show that
/// attachment. Pictures pasted in Jira's editor carry no name ("[image]"), so they are matched by order: the
/// description, then comments oldest first, take the issue's image attachments in upload order, skipping attachments
/// a named token already refers to ("[file]" the same, from the non-image attachments). What is left over was added
/// through Jira's attachment panel and sits in no text: <see cref="Loose"/>, shown with the description.
/// </summary>
/// <param name="UnnamedImages">Per text (key: the description string, or the comment): its unnamed pictures in order.</param>
/// <param name="UnnamedFiles">The same for unnamed attached files.</param>
/// <param name="Loose">Attachments no text shows, in upload order.</param>
public sealed record AttachmentPlacement(
    IReadOnlyDictionary<object, List<JiraAttachment>> UnnamedImages,
    IReadOnlyDictionary<object, List<JiraAttachment>> UnnamedFiles,
    IReadOnlyList<JiraAttachment> Loose)
{
    public static AttachmentPlacement Of(IssueDetail i)
    {
        var texts = new List<(object Key, string Text)> { (i.Description, i.Description) };
        texts.AddRange(i.Comments.OrderBy(c => c.Created).Select(c => ((object)c, c.Text)));
        var all = (i.Attachments ?? []).OrderBy(a => long.TryParse(a.Id, out var n) ? n : long.MaxValue).ToList();
        var named = texts.SelectMany(t => Adf.ImageTokens.Matches(t.Text).Concat(Adf.FileTokens.Matches(t.Text)))
            .Select(m => m.Groups["name"].Value.Trim())
            .Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var images = Unnamed(texts, all, named, Adf.ImageTokens, image: true);
        var files = Unnamed(texts, all, named, Adf.FileTokens, image: false);
        var placed = images.Values.Concat(files.Values).SelectMany(l => l).ToHashSet();
        var loose = all.Where(a => !named.Contains(a.FileName) && !placed.Contains(a)).ToList();
        return new AttachmentPlacement(images, files, loose);
    }

    private static Dictionary<object, List<JiraAttachment>> Unnamed(List<(object Key, string Text)> texts, List<JiraAttachment> all,
        HashSet<string> named, Regex tokens, bool image)
    {
        var result = new Dictionary<object, List<JiraAttachment>>();
        var pool = new Queue<JiraAttachment>(all.Where(a => CommentService.IsImage(a.FileName) == image && !named.Contains(a.FileName)));
        foreach (var (key, text) in texts)
        {
            var count = tokens.Matches(text).Count(m => m.Groups["name"].Value.Trim().Length == 0);
            var list = new List<JiraAttachment>();
            while (count-- > 0 && pool.Count > 0) list.Add(pool.Dequeue());
            result[key] = list;
        }
        return result;
    }
}
