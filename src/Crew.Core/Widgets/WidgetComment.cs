using System.Text.Json;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Widgets;

/// <summary>What a widget sends with <c>crew.comment</c>: base64 files and people outside the team it @mentions.</summary>
public static class WidgetComment
{
    public static (IReadOnlyList<UploadFile> Files, IReadOnlyList<TeamMember> Mentions) Read(JsonElement options)
    {
        if (options.ValueKind != JsonValueKind.Object) return ([], []);
        var files = new List<UploadFile>();
        if (options.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Array)
            foreach (var f in fs.EnumerateArray())
            {
                var name = Str(f, "name");
                if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("every file needs a name");
                byte[] data;
                try { data = Convert.FromBase64String(Str(f, "data") ?? ""); }
                catch (FormatException) { throw new ArgumentException($"{name}: data isn't base64"); }
                files.Add(new UploadFile(name, data, Str(f, "type") is { Length: > 0 } t ? t : "application/octet-stream"));
            }
        var mentions = new List<TeamMember>();
        if (options.TryGetProperty("mentions", out var ms) && ms.ValueKind == JsonValueKind.Array)
            foreach (var m in ms.EnumerateArray())
                if (Str(m, "accountId") is { Length: > 0 } id && Str(m, "displayName") is { Length: > 0 } dn)
                    mentions.Add(new TeamMember(id, dn));
        return (files, mentions);
    }

    public static string DataUrl(byte[] data, string? mime) =>
        $"data:{(string.IsNullOrEmpty(mime) ? "application/octet-stream" : mime)};base64,{Convert.ToBase64String(data)}";

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
