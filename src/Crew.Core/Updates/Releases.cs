using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Crew.Core.Updates;

/// <summary>A Crew release on GitHub: version (from its tag, v1.0.338.1234), title, and where its MSIX and checksum are.</summary>
public sealed record Release(Version Version, string Tag, string Title, string MsixUrl, string ShaUrl);

/// <summary>
/// Crew installed from a GitHub release (no clone): looks at the repo's latest release, which GitHub Actions publishes
/// for every push to main (.github/workflows/release.yml). One anonymous API call per check.
/// </summary>
public sealed class ReleaseChecker(HttpClient http, string repo = ReleaseChecker.Repo)
{
    public const string Repo = "arafeh94/Crew";

    public async Task<Release?> LatestAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("Crew-update-check", "1"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no release yet
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"GitHub answered {(int)res.StatusCode} when asked for Crew's latest release.");
        return Parse(await res.Content.ReadAsStringAsync(ct));
    }

    /// <summary>The release in GitHub's answer, or null when it has no version tag or no x64 MSIX with its checksum.</summary>
    public static Release? Parse(string json)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (System.Text.Json.JsonException) { return null; }
        var tag = Str(root?["tag_name"]) ?? "";
        if (VersionOf(tag) is not { } version) return null;
        string? msix = null, sha = null;
        foreach (var a in root?["assets"]?.AsArray() ?? [])
        {
            var name = Str(a?["name"]) ?? "";
            var url = Str(a?["browser_download_url"]);
            if (url is null || !url.StartsWith("https://github.com/", StringComparison.Ordinal)) continue;
            if (name.EndsWith("-x64.msix", StringComparison.OrdinalIgnoreCase)) msix = url;
            else if (name.EndsWith("-x64.msix.sha256", StringComparison.OrdinalIgnoreCase)) sha = url;
        }
        if (msix is null || sha is null) return null;
        var title = (Str(root?["name"]) is { Length: > 0 } n ? n : tag).Trim();
        return new Release(version, tag, title, msix, sha);
    }

    /// <summary>The version in a tag like v1.0.338.1234 (four parts, as MSIX versions are), or null.</summary>
    public static Version? VersionOf(string tag) =>
        Regex.Match(tag, @"^v(\d{1,5}\.\d{1,5}\.\d{1,5}\.\d{1,5})$") is { Success: true } m && Version.TryParse(m.Groups[1].Value, out var v) ? v : null;

    /// <summary>The status a check reports: one new version when the release is newer than what's installed.</summary>
    public static UpdateStatus StatusOf(Release? latest, Version installed) =>
        latest is not null && latest.Version > installed
            ? new UpdateStatus(1, latest.Tag, latest.Title, null, latest.Version.ToString())
            : new UpdateStatus(0, latest?.Tag ?? "", latest?.Title ?? "", null, latest?.Version.ToString());

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
