using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Crew.Core.Teams;

/// <summary>A picture in a message, kept by Teams: its address at Microsoft Graph and its size as the message gives it (0: not said).</summary>
public record ChatPicture(string Url, int Width, int Height)
{
    /// <summary>A short name for it on this PC (its downloaded file), the same each time.</summary>
    public string Key => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Url)))[..24].ToLowerInvariant();
}

/// <summary>A picture to send inside a message.</summary>
public record OutgoingPicture(string Name, string ContentType, byte[] Data, int Width, int Height);

/// <summary>A file in the user's OneDrive a message can carry: the id Teams wants (the file's own), its address and name.</summary>
public record SharedFile(string Id, string Url, string Name);

/// <summary>What Teams takes in one message.</summary>
public static class ChatLimits
{
    /// <summary>Files in a message, and the size of each (Microsoft's Teams limits: 10 and 100 MB).</summary>
    public const int Files = 10;
    public const long FileBytes = 100L * 1024 * 1024;

    /// <summary>
    /// All of a message's pictures together. Graph's limit for one request is 4 MB and pictures travel as text, a third
    /// larger than they are: 2.8 MB leaves room for the words.
    /// </summary>
    public const int PictureBytes = 2_800_000;
}

/// <summary>
/// Sends files the way Teams does: into the user's OneDrive ("Microsoft Teams Chat Files"), then shared with the chat's
/// people, who can read it. Its own token (Files.ReadWrite): sharing a file needs it, and nothing else in Crew uses it.
/// </summary>
public sealed partial class ChatFilesClient(HttpClient http, Func<CancellationToken, Task<string>> token)
{
    private const string Graph = "https://graph.microsoft.com/v1.0";
    private const string Folder = "Microsoft Teams Chat Files";
    /// <summary>Up to here in one request; larger in pieces, so it can say how far it is.</summary>
    public const int OneRequest = 4 * 1024 * 1024;
    /// <summary>A piece: a multiple of 320 KiB, as Graph wants.</summary>
    public const int Chunk = 10 * 320 * 1024;

    /// <summary>
    /// Uploads a file and shares it with <paramref name="people"/> (user ids).
    /// https://learn.microsoft.com/graph/api/driveitem-createuploadsession, https://learn.microsoft.com/graph/api/driveitem-invite
    /// </summary>
    /// <param name="progress">The bytes sent so far.</param>
    public async Task<SharedFile> ShareAsync(string name, byte[] data, IReadOnlyList<string> people, Action<long>? progress, CancellationToken ct)
    {
        var item = await UploadAsync(CleanName(name), data, progress, ct);
        var id = (string?)item["id"] ?? throw new HttpRequestException("OneDrive took the file but sent nothing back.");
        var about = await CallAsync(HttpMethod.Get, $"{Graph}/me/drive/items/{Uri.EscapeDataString(id)}?$select=id,name,eTag,webDavUrl,webUrl", null, ct);
        var guid = Guid().Match((string?)about["eTag"] ?? "");
        var url = (string?)about["webDavUrl"] ?? (string?)about["webUrl"];
        if (!guid.Success || url is null) throw new HttpRequestException("OneDrive didn't say where the file is.");
        if (people.Count > 0) await CallAsync(HttpMethod.Post, $"{Graph}/me/drive/items/{Uri.EscapeDataString(id)}/invite", InviteBody(people), ct);
        return new SharedFile(guid.Value.ToLowerInvariant(), url, (string?)about["name"] ?? name);
    }

    /// <summary>Who may read the file: these people, signed in, with no email about it (the message tells them).</summary>
    public static JsonObject InviteBody(IReadOnlyList<string> people) => new()
    {
        ["recipients"] = new JsonArray([.. people.Select(p => (JsonNode)new JsonObject { ["objectId"] = p })]),
        ["requireSignIn"] = true,
        ["sendInvitation"] = false,
        ["roles"] = new JsonArray("read"),
    };

    /// <summary>A file name OneDrive takes.</summary>
    public static string CleanName(string name)
    {
        var clean = string.Concat(Path.GetFileName(name).Select(c => c < ' ' || "\"*:<>?/\\|#%".Contains(c) ? '_' : c)).Trim(' ', '.');
        return clean.Length == 0 ? "file" : clean;
    }

    private async Task<JsonNode> UploadAsync(string name, byte[] data, Action<long>? progress, CancellationToken ct)
    {
        var path = $"{Graph}/me/drive/root:/{Uri.EscapeDataString(Folder)}/{Uri.EscapeDataString(name)}:";
        if (data.Length <= OneRequest)
        {
            var body = new ByteArrayContent(data);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var made = await CallAsync(HttpMethod.Put, path + "/content?@microsoft.graph.conflictBehavior=rename", body, ct);
            progress?.Invoke(data.Length);
            return made;
        }
        var session = await CallAsync(HttpMethod.Post, path + "/createUploadSession",
            new JsonObject { ["item"] = new JsonObject { ["@microsoft.graph.conflictBehavior"] = "rename" } }, ct);
        var url = (string?)session["uploadUrl"] ?? throw new HttpRequestException("OneDrive gave no place to upload to.");
        for (var at = 0; ; at += Chunk)
        {
            var size = Math.Min(Chunk, data.Length - at);
            using var request = new HttpRequestMessage(HttpMethod.Put, url); // its address is its own permission: no token goes there
            request.Content = new ByteArrayContent(data, at, size);
            request.Content.Headers.ContentRange = new ContentRangeHeaderValue(at, at + size - 1, data.Length);
            var answer = await SendAsync(request, ct);
            progress?.Invoke(at + size);
            if (at + size >= data.Length) return answer;
        }
    }

    private async Task<JsonNode> CallAsync(HttpMethod method, string url, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token(ct));
        request.Content = body switch
        {
            HttpContent content => content,
            JsonNode json => new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"),
            _ => null,
        };
        return await SendAsync(request, ct);
    }

    private async Task<JsonNode> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var (detail, _) = ShiftsClient.Error(text);
            throw new HttpRequestException((int)response.StatusCode switch
            {
                403 => "OneDrive refused: your organisation may not let Crew share files. " + detail,
                507 => "Your OneDrive is full.",
                var status => string.IsNullOrWhiteSpace(detail) ? $"OneDrive answered {status}." : detail,
            }, null, response.StatusCode);
        }
        try { return (text.Length == 0 ? null : JsonNode.Parse(text)) ?? new JsonObject(); }
        catch (JsonException) { throw new HttpRequestException("OneDrive sent an answer Crew can't read."); }
    }

    [GeneratedRegex(@"[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}")]
    private static partial Regex Guid();
}
