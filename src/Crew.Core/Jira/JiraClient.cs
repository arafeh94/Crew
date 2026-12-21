using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Crew.Core.Jira;

public partial class JiraClient : IJiraClient
{
    private const string BaseFields = "summary,status,assignee,reporter,priority,updated,statuscategorychangedate,subtasks,description,issuetype,parent,duedate";

    /// <summary>What an issue card shows (a chat's issue cards): <see cref="SearchCardsAsync"/> reads only these.</summary>
    public const string CardFields = "summary,status,issuetype,assignee,updated";
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _peopleFields = new(StringComparer.OrdinalIgnoreCase);
    private string SearchFields => _peopleFields.IsEmpty ? BaseFields : BaseFields + "," + string.Join(",", _peopleFields.Keys.Order(StringComparer.Ordinal));

    public IReadOnlyCollection<string> PeopleFields => [.. _peopleFields.Keys];

    /// <summary>Field ids only (customfield_10042): anything else would change the search's query string.</summary>
    public void KnowPeopleFields(IEnumerable<string> fieldIds)
    {
        foreach (var id in fieldIds)
            if (id != AssignmentFields.Assignee && Regex.IsMatch(id, "^[A-Za-z0-9_]+$")) _peopleFields.TryAdd(id, 0);
    }
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly AuthenticationHeaderValue _auth;

    public JiraClient(HttpClient http, string baseUrl, string email, string token)
    {
        _http = http;
        _baseUrl = baseUrl.Trim().TrimEnd('/');
        // A token pasted with a space or a line break after it was sent as is, and Jira answered 401.
        _auth = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email.Trim()}:{token.Trim()}")));
    }

    /// <summary>
    /// How long the client stops asking Jira after it rejected the login. Every failed login counts towards Atlassian's
    /// CAPTCHA, which then locks the account out of the API (and of Crew) until its owner signs in in the browser:
    /// the poll and an open issue's 5-second check kept failing, a dozen times a minute. New settings make a new client.
    /// </summary>
    public static TimeSpan RejectedPause { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The clock for <see cref="RejectedPause"/> (tests move it).</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    private (DateTimeOffset Until, JiraException Error)? _rejected;

    /// <summary>The login was rejected a moment ago: the same answer again, without asking Jira.</summary>
    private void ThrowIfRejected()
    {
        if (_rejected is { } r && Now() < r.Until) throw r.Error;
    }

    private JiraException Rejected(JiraException ex)
    {
        _rejected = (Now() + RejectedPause, ex);
        return ex;
    }

    public async Task<(int Status, string Body)> RawAsync(string method, string path, string? jsonBody, CancellationToken ct)
    {
        if (!path.StartsWith("/rest/", StringComparison.Ordinal)) throw new ArgumentException("A Jira REST path starts with /rest/", nameof(path));
        ThrowIfRejected();
        using var req = new HttpRequestMessage(new HttpMethod(method.ToUpperInvariant()), _baseUrl + path);
        if (jsonBody is not null) req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        req.Headers.Authorization = _auth;
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized) Rejected(new JiraException(401, LoginRejected(body, LoginReason(resp))));
        return ((int)resp.StatusCode, body);
    }

    private static string LoginReason(HttpResponseMessage resp) =>
        resp.Headers.TryGetValues("X-Seraph-LoginReason", out var lr) ? string.Join(",", lr) : "";

    /// <summary>
    /// The 401 message: what to check, then Jira's own words (its error text, its login reason), so a member's log
    /// tells an expired token from a scoped one or an account without Jira.
    /// </summary>
    public static string LoginRejected(string body, string loginReason)
    {
        var said = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("errorMessages", out var list) && list.ValueKind == JsonValueKind.Array)
                    said = string.Join(" ", list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()));
                if (said.Length == 0 && root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) said = m.GetString() ?? "";
            }
        }
        catch (JsonException) { said = body.Trim(); } // an HTML page or plain text
        if (said.Length > 160) said = said[..160] + "…";
        var jira = string.Join(", ", new[] { said, loginReason }.Where(x => !string.IsNullOrWhiteSpace(x)));
        // Most often the token ran out (Atlassian tokens expire; some were made for a few days): that comes first.
        return "Jira rejected the API token (401): it has probably expired. Make a new one (id.atlassian.com → Security → "
            + "API tokens → Create API token, not \"with scopes\", expiring in a year) and paste it in Settings → Jira. "
            + "Also check the email is your Atlassian account's"
            + (jira.Length > 0 ? $". Jira said: {jira}" : "");
    }

    public async Task<JiraUser> MyselfAsync(CancellationToken ct)
    {
        using var doc = await GetAsync("/rest/api/3/myself", ct);
        return ParseUser(doc.RootElement)!;
    }

    public Task<IReadOnlyList<JiraIssue>> SearchAsync(string jql, CancellationToken ct, int max = int.MaxValue) =>
        SearchAsync(jql, SearchFields, _peopleFields.Keys, ct, max);

    public Task<IReadOnlyList<JiraIssue>> SearchCardsAsync(string jql, CancellationToken ct) =>
        SearchAsync(jql, CardFields, null, ct, int.MaxValue);

    private async Task<IReadOnlyList<JiraIssue>> SearchAsync(string jql, string fields, IEnumerable<string>? peopleFields, CancellationToken ct, int max)
    {
        var result = new List<JiraIssue>();
        string? token = null;
        while (true)
        {
            var url = $"/rest/api/3/search/jql?jql={Uri.EscapeDataString(jql)}&fields={fields}&maxResults=100";
            if (token != null) url += "&nextPageToken=" + Uri.EscapeDataString(token);
            using var doc = await GetAsync(url, ct);
            var root = doc.RootElement;
            if (root.TryGetProperty("issues", out var issues))
                foreach (var i in issues.EnumerateArray()) result.Add(ParseIssue(i, peopleFields));
            if (result.Count >= max) return result.Take(max).ToList();
            token = Str(root, "nextPageToken");
            var isLast = root.TryGetProperty("isLast", out var il) && il.ValueKind == JsonValueKind.True;
            if (isLast || string.IsNullOrEmpty(token)) return result;
        }
    }

    /// <summary>About how many issues a search finds (Jira's approximate count), without reading them.</summary>
    public async Task<int> CountAsync(string jql, CancellationToken ct)
    {
        var order = jql.IndexOf(" ORDER BY ", StringComparison.OrdinalIgnoreCase);
        var body = JsonSerializer.Serialize(new { jql = order < 0 ? jql : jql[..order] });
        using var doc = await SendAsync(HttpMethod.Post, "/rest/api/3/search/approximate-count", body, ct);
        return doc.RootElement.TryGetProperty("count", out var n) && n.TryGetInt32(out var count) ? count : 0;
    }

    public async Task<IReadOnlyList<DetailedIssue>> SearchDetailedAsync(string jql, CancellationToken ct, int descriptionChars = 600, int max = 1000)
    {
        var result = new List<DetailedIssue>();
        string? token = null;
        while (true)
        {
            var url = $"/rest/api/3/search/jql?jql={Uri.EscapeDataString(jql)}&fields={SearchFields}&maxResults=100";
            if (token != null) url += "&nextPageToken=" + Uri.EscapeDataString(token);
            using var doc = await GetAsync(url, ct);
            var root = doc.RootElement;
            if (root.TryGetProperty("issues", out var issues))
                foreach (var i in issues.EnumerateArray())
                {
                    var f = i.GetProperty("fields");
                    var text = f.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.Object ? Adf.ToPlainText(d).Trim() : "";
                    if (text.Length > descriptionChars) text = text[..descriptionChars] + "…";
                    var parent = f.TryGetProperty("parent", out var p) && p.ValueKind == JsonValueKind.Object ? Str(p, "key") : null;
                    result.Add(new DetailedIssue(ParseIssue(i, _peopleFields.Keys), text, parent));
                }
            if (result.Count >= max) return result.Take(max).ToList();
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

    /// <summary>
    /// The project's assignable people's emails by account id, for matching them to Microsoft Teams. Only those whose
    /// email Jira shows (each person's profile visibility decides; site admins see more).
    /// </summary>
    public async Task<Dictionary<string, string>> AssignableEmailsAsync(string projectKey, CancellationToken ct)
    {
        using var doc = await GetAsync($"/rest/api/3/user/assignable/search?project={Uri.EscapeDataString(projectKey)}&maxResults=1000", ct);
        var result = new Dictionary<string, string>();
        foreach (var u in doc.RootElement.EnumerateArray())
            if (Str(u, "accountId") is { } id && Str(u, "emailAddress") is { Length: > 0 } mail) result[id] = mail;
        return result;
    }

    public async Task<IReadOnlyList<IssueTypeInfo>> IssueTypesAsync(string projectKey, CancellationToken ct)
    {
        using var doc = await GetAsync($"/rest/api/3/issue/createmeta/{Uri.EscapeDataString(projectKey)}/issuetypes?maxResults=200", ct);
        var root = doc.RootElement;
        var list = root.TryGetProperty("issueTypes", out var t) ? t : root.TryGetProperty("values", out var v) ? v : default;
        if (list.ValueKind != JsonValueKind.Array) return [];
        return list.EnumerateArray()
            .Select(x => new IssueTypeInfo(Str(x, "id") ?? "", Str(x, "name") ?? "", x.TryGetProperty("subtask", out var s) && s.ValueKind == JsonValueKind.True))
            .Where(x => !Retired(x.Name))
            .ToList();
    }

    /// <summary>
    /// An issue type a team keeps only to park old issues under a workflow it no longer uses ("Disable", "Disabled"):
    /// Crew leaves it out of the types and statuses it offers. Jira has no flag for this; the name is the sign.
    /// </summary>
    public static bool Retired(string? issueType) =>
        issueType?.Trim().ToLowerInvariant() is "disable" or "disabled";

    public async Task<IReadOnlyList<JiraStatus>> StatusesAsync(string projectKey, CancellationToken ct)
    {
        // One entry per issue type, each with its workflow's statuses.
        using var doc = await GetAsync($"/rest/api/3/project/{Uri.EscapeDataString(projectKey)}/statuses", ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        return doc.RootElement.EnumerateArray()
            .Where(t => !Retired(Str(t, "name"))) // a retired type's old workflow (Ready For QA, Blocked…) isn't offered
            .SelectMany(t => t.TryGetProperty("statuses", out var st) && st.ValueKind == JsonValueKind.Array ? st.EnumerateArray() : Enumerable.Empty<JsonElement>())
            .Select(x => new JiraStatus(Str(x, "name") ?? "", x.TryGetProperty("statusCategory", out var c) ? Str(c, "key") : null, Str(x, "id")))
            .Where(x => x.Name.Length > 0)
            .DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<CreatedIssue> CreateIssueAsync(NewIssue issue, CancellationToken ct)
    {
        var fields = new Dictionary<string, object>
        {
            ["project"] = new { key = issue.ProjectKey },
            ["issuetype"] = new { id = issue.IssueTypeId },
            ["summary"] = issue.Summary,
            // The same formatting as with images (wiki markup) and as comments: a ``` block stays a code block.
            ["description"] = Markup.ToAdf(issue.Description, issue.Mentions ?? (_ => null)),
        };
        if (issue.AssigneeAccountId is { } a) fields["assignee"] = new { accountId = a };
        if (issue.Labels is { Count: > 0 } labels) fields["labels"] = labels;
        if (issue.ParentKey is { Length: > 0 } parent) fields["parent"] = new { key = parent };
        foreach (var (id, value) in issue.Fields ?? new Dictionary<string, object?>())
            if (value is not null) fields[id] = value;
        var body = JsonSerializer.Serialize(new { fields });
        using var doc = await SendAsync(HttpMethod.Post, "/rest/api/3/issue", body, ct);
        var key = Str(doc.RootElement, "key") ?? throw new JiraException(500, "Jira created the issue but returned no key");
        return new CreatedIssue(key, $"{_baseUrl}/browse/{key}");
    }

    public async Task<PostedComment> AddCommentAsync(string issueKey, object adfBody, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { body = adfBody });
        using var doc = await SendAsync(HttpMethod.Post, $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/comment", body, ct);
        var id = Str(doc.RootElement, "id") ?? "";
        return new PostedComment(issueKey, id, $"{_baseUrl}/browse/{issueKey}?focusedCommentId={id}");
    }

    public async Task<PostedComment> AddWikiCommentAsync(string issueKey, string wikiBody, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { body = wikiBody });
        using var doc = await SendAsync(HttpMethod.Post, $"/rest/api/2/issue/{Uri.EscapeDataString(issueKey)}/comment", body, ct);
        var id = Str(doc.RootElement, "id") ?? "";
        return new PostedComment(issueKey, id, $"{_baseUrl}/browse/{issueKey}?focusedCommentId={id}");
    }

    public async Task SetWikiDescriptionAsync(string issueKey, string wikiBody, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { fields = new { description = wikiBody } });
        using var _ = await SendAsync(HttpMethod.Put, $"/rest/api/2/issue/{Uri.EscapeDataString(issueKey)}", body, ct);
    }

    public async Task<IReadOnlyList<JiraAttachment>> AddAttachmentsAsync(string issueKey, IReadOnlyList<UploadFile> files, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        foreach (var f in files)
        {
            var part = new ByteArrayContent(f.Data);
            part.Headers.ContentType = new MediaTypeHeaderValue(f.ContentType);
            form.Add(part, "file", f.FileName);
        }
        using var doc = await SendAsync(HttpMethod.Post, $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/attachments", form, ct,
            r => r.Headers.Add("X-Atlassian-Token", "no-check")); // Jira's CSRF check for uploads
        return doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray().Select(ParseAttachment).OfType<JiraAttachment>().ToList()
            : [];
    }

    public async Task<byte[]> DownloadAttachmentAsync(string attachmentId, CancellationToken ct)
    {
        ThrowIfRejected();
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/rest/api/3/attachment/content/{Uri.EscapeDataString(attachmentId)}");
        req.Headers.Authorization = _auth;
        using var resp = await _http.SendAsync(req, ct); // follows Jira's redirect to the media store
        if (!resp.IsSuccessStatusCode) throw new JiraException((int)resp.StatusCode, $"Couldn't download the attachment ({(int)resp.StatusCode})");
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task DownloadAttachmentToAsync(string attachmentId, Stream dest, IProgress<(long Received, long? Total)>? progress, CancellationToken ct)
    {
        ThrowIfRejected();
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/rest/api/3/attachment/content/{Uri.EscapeDataString(attachmentId)}");
        req.Headers.Authorization = _auth;
        // Headers only: the body is read as it arrives (and isn't bound by the client's timeout, so big files finish).
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode) throw new JiraException((int)resp.StatusCode, $"Couldn't download the attachment ({(int)resp.StatusCode})");
        var total = resp.Content.Headers.ContentLength;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[81920];
        long received = 0;
        int n;
        progress?.Report((0, total));
        while ((n = await src.ReadAsync(buffer, ct)) > 0)
        {
            await dest.WriteAsync(buffer.AsMemory(0, n), ct);
            received += n;
            progress?.Report((received, total));
        }
    }

    private static JiraAttachment? ParseAttachment(JsonElement a) =>
        Str(a, "id") is { } id
            ? new JiraAttachment(id, Str(a, "filename") ?? id, Str(a, "mimeType"),
                a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0)
            : null;

    public async Task AssignAsync(string issueKey, string? accountId, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { accountId }); // null → {"accountId":null} = unassign
        using var _ = await SendAsync(HttpMethod.Put, $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/assignee", body, ct);
    }

    public async Task<IReadOnlyList<JiraComment>> CommentsAsync(string issueKey, CancellationToken ct)
    {
        using var doc = await GetAsync($"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/comment?orderBy=-created&maxResults=50", ct);
        var list = new List<JiraComment>();
        if (doc.RootElement.TryGetProperty("comments", out var cs) && cs.ValueKind == JsonValueKind.Array)
            foreach (var c in cs.EnumerateArray())
            {
                var body = c.TryGetProperty("body", out var b) ? b : default;
                list.Add(new JiraComment(
                    Str(c, "id") ?? "",
                    c.TryGetProperty("author", out var a) ? ParseUser(a) : null,
                    ParseDate(Str(c, "created")!),
                    body.ValueKind == JsonValueKind.Undefined ? "" : Adf.ToPlainText(body),
                    body.ValueKind == JsonValueKind.Undefined ? [] : Adf.MentionIds(body)));
            }
        list.Sort((x, y) => x.Created.CompareTo(y.Created));
        return list;
    }

    public async Task<IReadOnlyDictionary<string, string>> EditableFieldsAsync(string issueKey, CancellationToken ct)
    {
        using var doc = await GetAsync($"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/editmeta", ct);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (doc.RootElement.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Object)
            foreach (var p in f.EnumerateObject()) result[p.Name] = Str(p.Value, "name") ?? p.Name;
        return result;
    }

    /// <summary>The site's priorities, in Jira's order (highest first).</summary>
    public async Task<IReadOnlyList<string>> PrioritiesAsync(CancellationToken ct)
    {
        using var doc = await GetAsync("/rest/api/3/priority", ct);
        var list = new List<string>();
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
            foreach (var p in doc.RootElement.EnumerateArray())
                if (Str(p, "name") is { } name) list.Add(name);
        return list;
    }

    public async Task UpdateFieldsAsync(string issueKey, IReadOnlyDictionary<string, object?> fields, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { fields });
        using var _ = await SendAsync(HttpMethod.Put, $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}", body, ct);
    }

    /// <summary>An issue's comment field: the comments it holds and how many the issue has in all.</summary>
    private static (List<IssueComment> Comments, int Total) ParseComments(JsonElement fields)
    {
        var comments = new List<IssueComment>();
        var total = 0;
        if (fields.TryGetProperty("comment", out var cm) && cm.ValueKind == JsonValueKind.Object)
        {
            total = cm.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 0;
            if (cm.TryGetProperty("comments", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var c in list.EnumerateArray())
                    comments.Add(new IssueComment(
                        c.TryGetProperty("author", out var a) ? ParseUser(a) : null,
                        ParseDate(Str(c, "created")!),
                        c.TryGetProperty("body", out var b) ? Adf.ToMarkup(b) : "", // formatting kept for display
                        Str(c, "id")));
        }
        return (comments, Math.Max(total, comments.Count));
    }

    public async Task<IReadOnlyDictionary<string, (IReadOnlyList<IssueComment> Comments, int Total)>> CommentsOfAsync(IReadOnlyList<string> issueKeys, CancellationToken ct)
    {
        var result = new Dictionary<string, (IReadOnlyList<IssueComment>, int)>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in issueKeys.Distinct(StringComparer.OrdinalIgnoreCase).Chunk(50))
        {
            var jql = $"key in ({string.Join(",", chunk)})";
            string? token = null;
            while (true)
            {
                var url = $"/rest/api/3/search/jql?jql={Uri.EscapeDataString(jql)}&fields=comment&maxResults=100";
                if (token != null) url += "&nextPageToken=" + Uri.EscapeDataString(token);
                using var doc = await GetAsync(url, ct);
                var root = doc.RootElement;
                if (root.TryGetProperty("issues", out var issues))
                    foreach (var i in issues.EnumerateArray())
                        if (Str(i, "key") is { } key && i.TryGetProperty("fields", out var f))
                            result[key] = ParseComments(f);
                token = Str(root, "nextPageToken");
                if (root.TryGetProperty("isLast", out var il) && il.ValueKind == JsonValueKind.True || string.IsNullOrEmpty(token)) break;
            }
        }
        return result;
    }

    public async Task<IssueDetail> GetIssueAsync(string issueKey, CancellationToken ct)
    {
        // With the Development field once it's known (FindDevFieldAsync): what Jira's GitHub link knows comes with the issue.
        var dev = _devField;
        using var doc = await GetAsync($"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}?fields=summary,status,issuetype,assignee,reporter,priority,created,updated,statuscategorychangedate,description,comment,attachment,parent,issuelinks,duedate{(dev is null ? "" : "," + dev)}", ct);
        var i = doc.RootElement;
        var f = i.GetProperty("fields");
        var (comments, total) = ParseComments(f);
        var status = f.TryGetProperty("status", out var st) ? st : default;
        var scd = Str(f, "statuscategorychangedate");
        return new IssueDetail(
            Str(i, "key")!,
            Str(f, "summary") ?? "",
            status.ValueKind == JsonValueKind.Object ? Str(status, "name") ?? "" : "",
            status.ValueKind == JsonValueKind.Object && status.TryGetProperty("statusCategory", out var sc) ? Str(sc, "key") : null,
            f.TryGetProperty("issuetype", out var it) && it.ValueKind == JsonValueKind.Object ? Str(it, "name") : null,
            f.TryGetProperty("assignee", out var asg) ? ParseUser(asg) : null,
            f.TryGetProperty("reporter", out var rep) ? ParseUser(rep) : null,
            f.TryGetProperty("priority", out var p) && p.ValueKind == JsonValueKind.Object ? Str(p, "name") : null,
            ParseDate(Str(f, "created")!),
            ParseDate(Str(f, "updated")!),
            scd is null ? null : ParseDate(scd),
            f.TryGetProperty("description", out var d) ? Adf.ToMarkup(d) : "",
            comments,
            Math.Max(total, comments.Count),
            f.TryGetProperty("attachment", out var att) && att.ValueKind == JsonValueKind.Array
                ? att.EnumerateArray().Select(ParseAttachment).OfType<JiraAttachment>().ToList()
                : [],
            f.TryGetProperty("parent", out var par) && par.ValueKind == JsonValueKind.Object && Str(par, "key") is { } parentKey
                ? new IssueParent(parentKey,
                    par.TryGetProperty("fields", out var pf) ? Str(pf, "summary") ?? "" : "",
                    par.TryGetProperty("fields", out var pf2) && pf2.TryGetProperty("issuetype", out var pt) && pt.ValueKind == JsonValueKind.Object ? Str(pt, "name") : null)
                : null,
            f.TryGetProperty("issuelinks", out var links) ? WorkLinks.Parse(links) : [],
            ParseDue(f),
            Str(i, "id"),
            dev is null ? null : DevStatus.FromField(f.TryGetProperty(dev, out var dv) ? dv : default));
    }

    private volatile string? _devField;

    /// <summary>The Development field's id once <see cref="FindDevFieldAsync"/> found it (null before, or when the site has none).</summary>
    public string? DevField => _devField;

    /// <summary>
    /// Finds the site's Development field (Jira's GitHub/Bitbucket/GitLab summary, customfield_10000 on most sites) once,
    /// so each issue read carries it from then on. One read of /rest/api/3/field; the app calls it at start.
    /// </summary>
    public async Task FindDevFieldAsync(CancellationToken ct)
    {
        if (_devField is not null) return;
        using var doc = await GetAsync("/rest/api/3/field", ct);
        _devField = DevStatus.FieldId(doc.RootElement);
    }

    /// <summary>
    /// The issue's pull requests, branches and commits as Jira's Development panel shows them (its GitHub, Bitbucket or
    /// GitLab link): no git needed. <paramref name="known"/>: what the issue's Development field said (null: ask Jira's
    /// summary first). The three details are read at once. Null when Jira knows of nothing.
    /// </summary>
    public async Task<DevInfo?> DevInfoAsync(string issueId, DevSummary? known, CancellationToken ct)
    {
        var id = Uri.EscapeDataString(issueId);
        var summary = known;
        if (summary is null)
        {
            using var doc = await GetAsync($"/rest/dev-status/latest/issue/summary?issueId={id}", ct);
            summary = DevStatus.Summary(doc.RootElement);
        }
        if (!summary.Any) return null;
        // The detail read wants the link's type ("GitHub"); the summary names it, by name and by id: the first that answers.
        foreach (var type in summary.ApplicationTypes.DefaultIfEmpty("GitHub"))
        {
            var parts = await Task.WhenAll(new[] { "pullrequest", "branch", "repository" }.Select(data => DevDetailAsync(id, type, data, ct)));
            var info = DevStatus.Join(parts);
            if (info.Any) return info;
        }
        return null;
    }

    private async Task<DevInfo> DevDetailAsync(string id, string type, string data, CancellationToken ct)
    {
        try
        {
            using var doc = await GetAsync($"/rest/dev-status/latest/issue/detail?issueId={id}&applicationType={Uri.EscapeDataString(type)}&dataType={data}", ct);
            return DevStatus.Detail(doc.RootElement);
        }
        catch (JiraException ex) when (ex.Status is 400 or 404) { return DevInfo.None; } // not that link's name: the next one
    }

    /// <summary>Jira's duedate ("2026-12-11"), or null when the issue has none.</summary>
    internal static DateOnly? ParseDue(JsonElement fields) =>
        DateOnly.TryParseExact(Str(fields, "duedate"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var due) ? due : null;

    public async Task<IReadOnlyList<Transition>> TransitionsAsync(string issueKey, CancellationToken ct)
    {
        using var doc = await GetAsync($"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/transitions", ct);
        if (!doc.RootElement.TryGetProperty("transitions", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        return list.EnumerateArray().Select(t =>
        {
            var to = t.TryGetProperty("to", out var x) ? x : default;
            return new Transition(
                Str(t, "id") ?? "",
                Str(t, "name") ?? "",
                to.ValueKind == JsonValueKind.Object ? Str(to, "name") ?? "" : "",
                to.ValueKind == JsonValueKind.Object && to.TryGetProperty("statusCategory", out var sc) ? Str(sc, "key") : null,
                t.TryGetProperty("isGlobal", out var g) && g.ValueKind == JsonValueKind.True);
        }).ToList();
    }

    public async Task TransitionAsync(string issueKey, string transitionId, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { transition = new { id = transitionId } });
        using var _ = await SendAsync(HttpMethod.Post, $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/transitions", body, ct);
    }

    private Task<JsonDocument> GetAsync(string pathAndQuery, CancellationToken ct) => SendAsync(HttpMethod.Get, pathAndQuery, null, ct);

    private Task<JsonDocument> SendAsync(HttpMethod method, string pathAndQuery, string? jsonBody, CancellationToken ct) =>
        SendAsync(method, pathAndQuery, jsonBody is null ? null : new StringContent(jsonBody, Encoding.UTF8, "application/json"), ct);

    private async Task<JsonDocument> SendAsync(HttpMethod method, string pathAndQuery, HttpContent? content, CancellationToken ct, Action<HttpRequestMessage>? prepare = null)
    {
        ThrowIfRejected();
        using var req = new HttpRequestMessage(method, _baseUrl + pathAndQuery);
        if (content != null) req.Content = content;
        req.Headers.Authorization = _auth;
        prepare?.Invoke(req);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var resp = await _http.SendAsync(req, ct);
        var status = (int)resp.StatusCode;
        var loginReason = LoginReason(resp);

        // Jira Cloud answers some endpoints anonymously (200, empty results) when the login fails,
        // flagging it only in this header. Treat that as the auth failure it is.
        if (loginReason.Contains("AUTHENTICATION_DENIED", StringComparison.OrdinalIgnoreCase))
            throw Rejected(new JiraException(403, "Jira wants a CAPTCHA after failed logins: sign in to Jira once in the browser, then retry (403)"));
        if (loginReason.Contains("AUTHENTICATED_FAILED", StringComparison.OrdinalIgnoreCase) || status == 401)
            throw Rejected(new JiraException(401, LoginRejected(await resp.Content.ReadAsStringAsync(ct), loginReason)));

        if (!resp.IsSuccessStatusCode)
        {
            if (status == 400 && await JiraErrorsAsync(resp, ct) is { } details)
                throw new JiraException(400, "Jira refused the request: " + details);
            var message = status switch
            {
                403 => "Jira refused access (403): this account can't use this site or project",
                404 => $"Not found on this Jira site (404): check the site URL and project keys",
                429 => "Jira rate limit (429), retrying next poll",
                >= 500 => $"Jira is having problems ({status}), retrying next poll",
                _ => $"Jira returned {status}",
            };
            throw new JiraException(status, message);
        }
        var text = await resp.Content.ReadAsStringAsync(ct);
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text); // 204 No Content (assign) has no body
    }

    /// <summary>Jira 400 bodies: {"errorMessages":[...],"errors":{"field":"message"}}.</summary>
    private static async Task<string?> JiraErrorsAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var parts = new List<string>();
            if (doc.RootElement.TryGetProperty("errorMessages", out var em) && em.ValueKind == JsonValueKind.Array)
                parts.AddRange(em.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x != ""));
            if (doc.RootElement.TryGetProperty("errors", out var er) && er.ValueKind == JsonValueKind.Object)
                parts.AddRange(er.EnumerateObject().Select(p => $"{p.Name}: {p.Value.GetString()}"));
            return parts.Count > 0 ? string.Join("; ", parts) : null;
        }
        catch (JsonException) { return null; }
    }

    internal static JiraIssue ParseIssue(JsonElement i, IEnumerable<string>? peopleFields = null)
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
        var epic = ParseEpic(f);
        return new JiraIssue(
            Str(i, "key")!,
            Str(f, "summary") ?? "",
            f.TryGetProperty("status", out var status) ? Str(status, "name") ?? "" : "",
            f.TryGetProperty("assignee", out var a) ? ParseUser(a) : null,
            f.TryGetProperty("priority", out var p) && p.ValueKind == JsonValueKind.Object ? Str(p, "name") : null,
            ParseDate(Str(f, "updated")!),
            scd is null ? null : ParseDate(scd),
            total, done,
            f.TryGetProperty("description", out var d) ? Adf.TextLength(d) : -1,
            status.ValueKind == JsonValueKind.Object && status.TryGetProperty("statusCategory", out var cat) ? Str(cat, "key") : null,
            f.TryGetProperty("issuetype", out var it) && it.ValueKind == JsonValueKind.Object ? Str(it, "name") : null,
            epic?.Key, epic?.Summary,
            f.TryGetProperty("reporter", out var reporter) ? ParseUser(reporter) : null,
            Roles(f, peopleFields),
            ParseDue(f));

        // Who is in each people field the search asked for (an empty list: nobody); null when none was asked.
        static IReadOnlyDictionary<string, IReadOnlyList<string>>? Roles(JsonElement f, IEnumerable<string>? ids)
        {
            if (ids is null) return null;
            var roles = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in ids)
                if (f.TryGetProperty(id, out var v)) roles[id] = AssignmentFields.People(v).Select(u => u.AccountId).ToList();
            return roles.Count == 0 ? null : roles;
        }
    }

    /// <summary>The issue's epic: its parent when that is an epic (type "Epic", or Jira's epic level 1). A subtask's parent is a task: no epic.</summary>
    public static (string Key, string Summary)? ParseEpic(JsonElement fields)
    {
        if (!fields.TryGetProperty("parent", out var par) || par.ValueKind != JsonValueKind.Object || Str(par, "key") is not { } key) return null;
        if (!par.TryGetProperty("fields", out var pf) || pf.ValueKind != JsonValueKind.Object) return null;
        if (!pf.TryGetProperty("issuetype", out var type) || type.ValueKind != JsonValueKind.Object) return null;
        var isEpic = string.Equals(Str(type, "name"), "Epic", StringComparison.OrdinalIgnoreCase)
            || type.TryGetProperty("hierarchyLevel", out var level) && level.ValueKind == JsonValueKind.Number && level.GetInt32() == 1;
        return isEpic ? (key, Str(pf, "summary") ?? "") : null;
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
