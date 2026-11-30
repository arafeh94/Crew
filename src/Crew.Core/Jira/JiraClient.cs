using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Crew.Core.Jira;

public partial class JiraClient : IJiraClient
{
    private const string SearchFields = "summary,status,assignee,priority,updated,statuscategorychangedate,subtasks";
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly AuthenticationHeaderValue _auth;

    public JiraClient(HttpClient http, string baseUrl, string email, string token)
    {
        _http = http;
        _baseUrl = baseUrl.TrimEnd('/');
        _auth = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{token}")));
    }

    public async Task<JiraUser> MyselfAsync(CancellationToken ct)
    {
        using var doc = await GetAsync("/rest/api/3/myself", ct);
        return ParseUser(doc.RootElement)!;
    }

    public async Task<IReadOnlyList<JiraIssue>> SearchAsync(string jql, CancellationToken ct)
    {
        var result = new List<JiraIssue>();
        string? token = null;
        while (true)
        {
            var url = $"/rest/api/3/search/jql?jql={Uri.EscapeDataString(jql)}&fields={SearchFields}&maxResults=100";
            if (token != null) url += "&nextPageToken=" + Uri.EscapeDataString(token);
            using var doc = await GetAsync(url, ct);
            var root = doc.RootElement;
            if (root.TryGetProperty("issues", out var issues))
                foreach (var i in issues.EnumerateArray()) result.Add(ParseIssue(i));
            token = Str(root, "nextPageToken");
            var isLast = root.TryGetProperty("isLast", out var il) && il.ValueKind == JsonValueKind.True;
            if (isLast || string.IsNullOrEmpty(token)) return result;
        }
    }

    public async Task<IReadOnlyList<ChangeHistory>> ChangelogAsync(string issueKey, CancellationToken ct)
    {
        var result = new List<ChangeHistory>();
        var startAt = 0;
        while (true)
        {
            using var doc = await GetAsync($"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/changelog?startAt={startAt}&maxResults=100", ct);
            var root = doc.RootElement;
            var page = 0;
            foreach (var h in root.GetProperty("values").EnumerateArray())
            {
                page++;
                var items = h.GetProperty("items").EnumerateArray()
                    .Select(it => new ChangeItem(Str(it, "field") ?? "", Str(it, "from"), Str(it, "fromString"), Str(it, "to"), Str(it, "toString")))
                    .ToList();
                result.Add(new ChangeHistory(Str(h, "id")!, h.TryGetProperty("author", out var a) ? ParseUser(a) : null, ParseDate(Str(h, "created")!), items));
            }
            startAt += page;
            var total = root.TryGetProperty("total", out var t) ? t.GetInt32() : startAt;
            var isLast = root.TryGetProperty("isLast", out var il) && il.ValueKind == JsonValueKind.True;
            if (isLast || page == 0 || startAt >= total) return result;
        }
    }

    public async Task<IReadOnlyList<JiraUser>> AssignableUsersAsync(string projectKey, CancellationToken ct)
    {
        using var doc = await GetAsync($"/rest/api/3/user/assignable/search?project={Uri.EscapeDataString(projectKey)}&maxResults=1000", ct);
        return doc.RootElement.EnumerateArray()
            .Where(u => Str(u, "accountType") is null or "atlassian")
            .Select(u => ParseUser(u)!)
            .ToList();
    }

    private async Task<JsonDocument> GetAsync(string pathAndQuery, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, _baseUrl + pathAndQuery);
        req.Headers.Authorization = _auth;
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var resp = await _http.SendAsync(req, ct);
        var status = (int)resp.StatusCode;
        var loginReason = resp.Headers.TryGetValues("X-Seraph-LoginReason", out var lr) ? string.Join(",", lr) : "";

        // Jira Cloud answers some endpoints anonymously (200, empty results) when the login fails,
        // flagging it only in this header. Treat that as the auth failure it is.
        if (loginReason.Contains("AUTHENTICATION_DENIED", StringComparison.OrdinalIgnoreCase))
            throw new JiraException(403, "Jira wants a CAPTCHA after failed logins: sign in to Jira once in the browser, then retry (403)");
        if (loginReason.Contains("AUTHENTICATED_FAILED", StringComparison.OrdinalIgnoreCase))
            throw new JiraException(401, $"Jira rejected the email or API token ({(status == 200 ? 401 : status)})");

        if (!resp.IsSuccessStatusCode)
        {
            var message = status switch
            {
                401 => "Jira rejected the email or API token (401). Use a token from \"Create API token\" (not \"with scopes\") and your Atlassian account email",
                403 => "Jira refused access (403): this account can't use this site or project",
                404 => $"Not found on this Jira site (404): check the site URL and project keys",
                429 => "Jira rate limit (429), retrying next poll",
                >= 500 => $"Jira is having problems ({status}), retrying next poll",
                _ => $"Jira returned {status}",
            };
            throw new JiraException(status, message);
        }
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static JiraIssue ParseIssue(JsonElement i)
    {
        var f = i.GetProperty("fields");
        int total = 0, done = 0;
        if (f.TryGetProperty("subtasks", out var subs) && subs.ValueKind == JsonValueKind.Array)
            foreach (var s in subs.EnumerateArray())
            {
                total++;
                if (s.TryGetProperty("fields", out var sf) && sf.TryGetProperty("status", out var st)
                    && st.TryGetProperty("statusCategory", out var sc) && Str(sc, "key") == "done")
                    done++;
            }
        var scd = Str(f, "statuscategorychangedate");
        return new JiraIssue(
            Str(i, "key")!,
            Str(f, "summary") ?? "",
            f.TryGetProperty("status", out var status) ? Str(status, "name") ?? "" : "",
            f.TryGetProperty("assignee", out var a) ? ParseUser(a) : null,
            f.TryGetProperty("priority", out var p) && p.ValueKind == JsonValueKind.Object ? Str(p, "name") : null,
            ParseDate(Str(f, "updated")!),
            scd is null ? null : ParseDate(scd),
            total, done);
    }

    private static JiraUser? ParseUser(JsonElement u) =>
        u.ValueKind == JsonValueKind.Object && Str(u, "accountId") is { } id ? new JiraUser(id, Str(u, "displayName") ?? id) : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;

    /// <summary>Jira sends offsets as +0200; .NET wants +02:00.</summary>
    public static DateTimeOffset ParseDate(string s) =>
        DateTimeOffset.Parse(OffsetNoColon().Replace(s, "$1:$2"), CultureInfo.InvariantCulture);

    [GeneratedRegex(@"([+-]\d{2})(\d{2})$")]
    private static partial Regex OffsetNoColon();
}
