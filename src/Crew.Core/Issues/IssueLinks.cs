using System.Text.RegularExpressions;

namespace Crew.Core.Issues;

/// <summary>
/// Links Crew opens itself: crew://open/KEY and this Jira site's issue pages (/browse/KEY, /jira/browse/KEY, and
/// board or search pages with ?selectedIssue=KEY).
/// </summary>
public static partial class IssueLinks
{
    public const string Scheme = "crew";

    /// <summary>Added to a Jira link Crew sends to the browser, so the browser extension lets it through.</summary>
    public const string StayInBrowser = "crew=no";

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*-\d+$")]
    private static partial Regex KeyPattern();

    public static string Crew(string key) => $"{Scheme}://open/{key}";

    /// <summary>The issue key a link points to, or null when it isn't a Crew link or a page on this Jira site.</summary>
    public static string? Key(string? link, string jiraBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(link) || !Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri)) return null;
        string? key = null;
        if (uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase))
            // crew://open/KEY or crew://KEY
            key = (uri.AbsolutePath.Trim('/') is { Length: > 0 } p ? p : uri.Host).Split('/')[^1];
        else if (uri.Scheme is "http" or "https"
                 && Uri.TryCreate(jiraBaseUrl, UriKind.Absolute, out var site)
                 && uri.Host.Equals(site.Host, StringComparison.OrdinalIgnoreCase))
        {
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var browse = Array.FindIndex(parts, s => s.Equals("browse", StringComparison.OrdinalIgnoreCase));
            if (browse >= 0 && browse + 1 < parts.Length) key = parts[browse + 1];
            // A board or search page with an issue open in its side panel.
            key ??= uri.Query.TrimStart('?').Split('&')
                .Select(p => p.Split('=', 2))
                .FirstOrDefault(p => p.Length == 2 && p[0].Equals("selectedIssue", StringComparison.OrdinalIgnoreCase))?[1];
        }
        key = key is null ? null : Uri.UnescapeDataString(key);
        return key is not null && KeyPattern().IsMatch(key) ? key.ToUpperInvariant() : null;
    }

    /// <summary>The Jira page for the browser, marked so the extension doesn't send it back to Crew.</summary>
    public static string ForBrowser(string url) => url + (url.Contains('?') ? "&" : "?") + StayInBrowser;
}
