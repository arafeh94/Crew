using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Cloud;

/// <summary>A file or folder in the cloud storage. Name is its path from the storage's root ("exports/a.csv").</summary>
public sealed record CloudItem(string Name, long Size, DateTimeOffset Modified, string? Type, string? ETag, bool Folder);

/// <summary>OneDrive's refusal, in plain words. Status: Graph's HTTP status (412: changed elsewhere; 507: full).</summary>
public sealed class CloudException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// Crew's cloud storage: the user's own Crew folder in their OneDrive (Graph's special "approot", Apps/&lt;app name&gt;),
/// private to them and the same on every PC they sign in on. Any kind of file. <see cref="In"/> narrows it to a
/// subfolder (a widget's own); names can't leave it. Up to 4 MB goes in one request, more in 10 MB pieces (an upload
/// session). The token needs Files.ReadWrite.AppFolder.
/// https://learn.microsoft.com/onedrive/developer/rest-api/concepts/special-folders-appfolder
/// </summary>
public sealed class CloudStorage
{
    private const string Graph = "https://graph.microsoft.com/v1.0/me/drive/special/approot";
    /// <summary>The most one request uploads; larger files go through an upload session.</summary>
    public const int SimpleLimit = 4 * 1024 * 1024;
    /// <summary>An upload session's piece: 10 MB, a multiple of the 320 KB Graph asks for.</summary>
    public const int Piece = 32 * 320 * 1024;

    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string>> _token;
    private readonly string _root;

    /// <param name="token">A Graph token with Files.ReadWrite.AppFolder.</param>
    /// <param name="root">The subfolder this storage is limited to ("" for the whole Crew folder).</param>
    public CloudStorage(HttpClient http, Func<CancellationToken, Task<string>> token, string root = "")
    {
        _http = http;
        _token = token;
        _root = root.Length == 0 ? "" : Clean(root);
    }

    /// <summary>This storage limited to one of its folders (e.g. "widgets/quick-notes").</summary>
    public CloudStorage In(string folder) => new(_http, _token, Join(_root, Clean(folder)));

    /// <summary>The folder this storage is limited to, from the Crew folder ("" for all of it).</summary>
    public string Root => _root;

    /// <summary>
    /// A name as OneDrive takes it: "/" between folders, no empty parts, no "." or "..", none of " * : &lt; &gt; ? \ |,
    /// no part ending in a dot or space. Throws ArgumentException otherwise.
    /// </summary>
    public static string Clean(string name)
    {
        var parts = (name ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
        if (parts.Count == 0 || parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(Bad) >= 0 || p.EndsWith('.') || p.Length > 255))
            throw new ArgumentException($"not a file name: \"{name}\" (use letters, digits and / between folders)");
        return string.Join('/', parts);
    }
    private static readonly char[] Bad = ['"', '*', ':', '<', '>', '?', '\\', '|', '#', '%', .. Enumerable.Range(0, 32).Select(c => (char)c)];

    private static string Join(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : a + "/" + b;

    /// <summary>
    /// Graph's address for a path in the Crew folder, with what follows it ("/content", "/children"):
    /// approot:/a/b.txt:/content, or approot/children for the folder itself.
    /// </summary>
    internal static string Url(string path, string then = "") =>
        path.Length == 0 ? Graph + then
            : Graph + ":/" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString)) + (then.Length == 0 ? "" : ":" + then);

    /// <summary>The file or folder, or null when there is none.</summary>
    public async Task<CloudItem?> GetAsync(string name, CancellationToken ct)
    {
        var path = Join(_root, Clean(name));
        var (status, json) = await SendAsync(HttpMethod.Get, Url(path), null, ct);
        return status == 404 ? null : Item(json!, Clean(name));
    }

    /// <summary>What a folder holds (files and folders, one level), or the storage's top when <paramref name="folder"/> is empty.
    /// Empty when the folder doesn't exist yet.</summary>
    public async Task<IReadOnlyList<CloudItem>> ListAsync(string? folder, CancellationToken ct)
    {
        var inside = string.IsNullOrWhiteSpace(folder) ? "" : Clean(folder);
        string? url = Url(Join(_root, inside), "/children") + "?$top=200";
        var list = new List<CloudItem>();
        while (url is not null)
        {
            var (status, json) = await SendAsync(HttpMethod.Get, url, null, ct);
            if (status == 404) return list;
            foreach (var child in json!["value"]?.AsArray() ?? [])
                if (child is not null) list.Add(Item(child, Join(inside, child["name"]?.GetValue<string>() ?? "")));
            url = json["@odata.nextLink"]?.GetValue<string>();
        }
        return list;
    }

    /// <summary>A file's bytes and what it is, or null when there is none.</summary>
    public async Task<(CloudItem Item, byte[] Data)?> ReadAsync(string name, CancellationToken ct)
    {
        var path = Join(_root, Clean(name));
        var (status, json) = await SendAsync(HttpMethod.Get, Url(path), null, ct);
        if (status == 404) return null;
        var item = Item(json!, Clean(name));
        if (item.Folder) throw new CloudException(400, $"{name} is a folder");
        // The item names a short-lived download address that needs no token.
        var download = json!["@microsoft.graph.downloadUrl"]?.GetValue<string>()
            ?? throw new CloudException(0, "OneDrive gave no download address for " + name);
        using var response = await _http.GetAsync(download, ct);
        if (!response.IsSuccessStatusCode) throw new CloudException((int)response.StatusCode, $"Couldn't download {name} ({(int)response.StatusCode}).");
        return (item, await response.Content.ReadAsByteArrayAsync(ct));
    }

    /// <summary>
    /// Writes a file, replacing one of that name; folders on the way are made. With <paramref name="ifMatch"/> (an
    /// ETag from an earlier read), only when nobody changed it since: else a CloudException with status 412.
    /// </summary>
    public async Task<CloudItem> WriteAsync(string name, byte[] data, string? type, CancellationToken ct, string? ifMatch = null)
    {
        var clean = Clean(name);
        var path = Join(_root, clean);
        if (data.Length <= SimpleLimit)
        {
            var content = new ByteArrayContent(data);
            content.Headers.ContentType = MediaTypeHeaderValue.TryParse(type, out var t) ? t : new MediaTypeHeaderValue("application/octet-stream");
            var (_, json) = await SendAsync(HttpMethod.Put, Url(path, "/content"), content, ct, ifMatch);
            return Item(json!, clean);
        }
        var start = new StringContent("""{"item":{"@microsoft.graph.conflictBehavior":"replace"}}""", Encoding.UTF8, "application/json");
        var (_, session) = await SendAsync(HttpMethod.Post, Url(path, "/createUploadSession"), start, ct, ifMatch);
        var upload = session!["uploadUrl"]?.GetValue<string>() ?? throw new CloudException(0, "OneDrive gave no upload address.");
        try
        {
            for (var at = 0; at < data.Length; at += Piece)
            {
                var size = Math.Min(Piece, data.Length - at);
                // The upload address carries its own authorisation: no token on these requests.
                using var piece = new HttpRequestMessage(HttpMethod.Put, upload) { Content = new ByteArrayContent(data, at, size) };
                piece.Content.Headers.ContentRange = new ContentRangeHeaderValue(at, at + size - 1, data.Length);
                using var response = await _http.SendAsync(piece, ct);
                var text = await response.Content.ReadAsStringAsync(ct);
                if (!response.IsSuccessStatusCode) throw Error((int)response.StatusCode, text);
                if (at + size >= data.Length) return Item(JsonNode.Parse(text)!, clean);
            }
        }
        catch
        {
            try { await _http.DeleteAsync(upload, CancellationToken.None); } catch (HttpRequestException) { }
            throw;
        }
        throw new CloudException(0, "The upload ended without OneDrive's answer.");
    }

    /// <summary>Deletes a file or a folder with everything in it (to the user's OneDrive recycle bin). False: nothing there.</summary>
    public async Task<bool> DeleteAsync(string name, CancellationToken ct)
    {
        var (status, _) = await SendAsync(HttpMethod.Delete, Url(Join(_root, Clean(name))), null, ct);
        return status != 404;
    }

    /// <summary>One Graph request: the status and parsed body; 404 comes back as a status, any other failure throws.</summary>
    private async Task<(int Status, JsonNode? Json)> SendAsync(HttpMethod method, string url, HttpContent? content, CancellationToken ct, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _token(ct));
        if (!string.IsNullOrEmpty(ifMatch)) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        using var response = await _http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        var status = (int)response.StatusCode;
        if (response.StatusCode == HttpStatusCode.NotFound) return (404, null);
        if (!response.IsSuccessStatusCode) throw Error(status, text);
        return (status, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    /// <summary>Graph's error in plain words.</summary>
    internal static CloudException Error(int status, string body)
    {
        string? message = null;
        try { message = JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>(); } catch (JsonException) { }
        return new CloudException(status, status switch
        {
            401 => "Microsoft sign-in expired: connect your account again in Crew's Settings → Microsoft.",
            403 => "OneDrive refused Crew's folder. Allow OneDrive storage in Crew's Settings → Microsoft.",
            409 or 412 => "It changed in OneDrive since it was read (on another PC?). Read it again, then save.",
            413 => "Too big for OneDrive.",
            429 or 503 => "OneDrive is busy. Try again in a minute.",
            507 => "Your OneDrive is full.",
            _ => $"OneDrive answered {status}" + (string.IsNullOrWhiteSpace(message) ? "." : ": " + message),
        });
    }

    private static CloudItem Item(JsonNode json, string name) => new(
        name,
        json["size"]?.GetValue<long>() ?? 0,
        DateTimeOffset.TryParse(json["lastModifiedDateTime"]?.GetValue<string>(), out var m) ? m : default,
        json["file"]?["mimeType"]?.GetValue<string>(),
        json["eTag"]?.GetValue<string>(),
        json["folder"] is not null);
}
