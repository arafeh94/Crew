namespace Crew.Core.Jira;

public record JiraUser(string AccountId, string DisplayName);

public record JiraIssue(
    string Key,
    string Summary,
    string Status,
    JiraUser? Assignee,
    string? Priority,
    DateTimeOffset Updated,
    DateTimeOffset? StatusCategoryChanged,
    int SubtasksTotal,
    int SubtasksDone,
    int DescriptionChars = -1, // -1 = unknown (older snapshot); 0 = empty
    string? StatusCategory = null, // new | indeterminate | done
    string? Type = null, // issue type name (Bug, Task…); null in snapshots saved before it was read
    string? EpicKey = null, // the epic it belongs to (its parent, when that is an epic); null for none
    string? EpicSummary = null,
    JiraUser? Reporter = null, // null in snapshots saved before it was read
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Roles = null, // people fields besides Assignee (QA, Lead…): field id → account ids, for the fields searches read (IJiraClient.KnowPeopleFields)
    DateOnly? Due = null); // Jira's Due date (the deadline); null when unset, or in snapshots saved before it was read

public record IssueTypeInfo(string Id, string Name, bool Subtask);

/// <summary>An issue with its description as plain text (cut short) and its parent's key, for reports.</summary>
public record DetailedIssue(JiraIssue Issue, string Description, string? Parent);

/// <summary>A workflow status a project uses; Category is Jira's "new", "indeterminate" or "done".</summary>
/// <summary>A status as Jira shows it to this user (its name can be translated: "Cancelled" for "Canceled"), with its ID.</summary>
public record JiraStatus(string Name, string? Category, string? Id = null);

/// <summary>
/// A new Jira issue. Description is text in Crew's <see cref="Markup"/> (blank lines split paragraphs; ``` fences,
/// "- " lists, `code` and **bold** become Jira formatting). Labels can't hold spaces.
/// </summary>
/// <param name="ParentKey">The issue it belongs to (Jira's parent: an epic, or the task of a subtask); null for none.</param>
/// <param name="Mentions">Turns an @word of the description into a Jira mention (null: not a person); none without it.</param>
/// <param name="Fields">More fields by id, as Jira takes them (the people chosen for QA, Dev, Lead…).</param>
public record NewIssue(string ProjectKey, string IssueTypeId, string Summary, string Description, string? AssigneeAccountId,
    IReadOnlyList<string>? Labels = null, string? ParentKey = null, Func<string, Adf.Mention?>? Mentions = null,
    IReadOnlyDictionary<string, object?>? Fields = null);

public record CreatedIssue(string Key, string Url);

/// <summary>One changelog item. FromText/ToText are Jira's fromString/toString (renamed: a record cannot have a ToString property).</summary>
public record ChangeItem(string Field, string? From, string? FromText, string? To, string? ToText);

/// <summary>A comment with the account ids it @mentions.</summary>
public record JiraComment(string Id, JiraUser? Author, DateTimeOffset Created, string Text, IReadOnlyList<string> Mentions);

public record ChangeHistory(string Id, JiraUser? Author, DateTimeOffset Created, IReadOnlyList<ChangeItem> Items);

public interface IJiraClient
{
    Task<JiraUser> MyselfAsync(CancellationToken ct);

    /// <summary>Any REST call on the site as the user (widgets' crew.jira). Never throws on an error status; path starts with /rest/.</summary>
    Task<(int Status, string Body)> RawAsync(string method, string path, string? jsonBody, CancellationToken ct);

    /// <summary>
    /// When the issue last changed (an edit, a comment, a move): one small read, so an open issue notices a change
    /// without reading the whole issue. Null when Jira doesn't say.
    /// </summary>
    async Task<DateTimeOffset?> UpdatedAsync(string issueKey, CancellationToken ct)
    {
        var (status, body) = await RawAsync("GET", $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}?fields=updated", null, ct);
        if (status != 200) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("fields", out var f) && f.TryGetProperty("updated", out var u)
                && u.ValueKind == System.Text.Json.JsonValueKind.String && u.GetString() is { Length: > 0 } s ? JiraClient.ParseDate(s) : null;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or FormatException) { return null; }
    }

    /// <summary>Watches the issue as the user, or stops watching it (the eye on Jira's issue page).</summary>
    /// <param name="me">The user's own account id.</param>
    async Task WatchAsync(string issueKey, string me, bool on, CancellationToken ct)
    {
        var path = $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/watchers";
        var (status, _) = on
            ? await RawAsync("POST", path, System.Text.Json.JsonSerializer.Serialize(me), ct)
            : await RawAsync("DELETE", path + "?accountId=" + Uri.EscapeDataString(me), null, ct);
        if (status is < 200 or >= 300)
            throw new JiraException(status, status switch
            {
                401 or 403 => $"Jira doesn't let you change who watches it ({status})",
                404 => "Jira doesn't find the issue, or watching is turned off on this site (404)",
                _ => $"Jira answered {status}",
            });
    }

    /// <summary>
    /// The issues a query finds with only their key and when they last changed: the small "what changed?" read, so
    /// only the issues that really changed are read whole. Pages of 100 (a long absence can have more).
    /// </summary>
    async Task<IReadOnlyList<(string Key, DateTimeOffset Updated)>> UpdatedKeysAsync(string jql, CancellationToken ct)
    {
        var result = new List<(string, DateTimeOffset)>();
        string? token = null;
        do
        {
            var path = $"/rest/api/3/search/jql?jql={Uri.EscapeDataString(jql)}&fields=updated&maxResults=100";
            if (token is not null) path += "&nextPageToken=" + Uri.EscapeDataString(token);
            var (status, body) = await RawAsync("GET", path, null, ct);
            if (status != 200) throw new JiraException(status, $"Jira answered {status} to the changes search.");
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("issues", out var issues) && issues.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var i in issues.EnumerateArray())
                    if (i.TryGetProperty("key", out var k) && k.GetString() is { Length: > 0 } key
                        && i.TryGetProperty("fields", out var f) && f.TryGetProperty("updated", out var u) && u.GetString() is { Length: > 0 } at)
                        result.Add((key, JiraClient.ParseDate(at)));
            token = root.TryGetProperty("nextPageToken", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String ? t.GetString() : null;
        } while (token is not null && result.Count < 1000);
        return result;
    }

    /// <summary>
    /// An issue property's text value (<c>GET /rest/api/3/issue/{key}/properties/{property}</c>, answered as
    /// <c>{"key":…,"value":"…"}</c>). Null when the issue has none (404), or it is empty or not text.
    /// </summary>
    async Task<string?> IssuePropertyAsync(string issueKey, string property, CancellationToken ct)
    {
        var (status, body) = await RawAsync("GET",
            $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/properties/{Uri.EscapeDataString(property)}", null, ct);
        if (status != 200) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("value", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
                && v.GetString()?.Trim() is { Length: > 0 } text ? text : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>
    /// People fields (QA, Lead, Dev…) every search also reads from now on, so the issues Crew keeps say who holds each
    /// role (<see cref="JiraIssue.Roles"/>). Learned from the roles dropdown and kept by the app between runs.
    /// </summary>
    void KnowPeopleFields(IEnumerable<string> fieldIds) { }

    /// <summary>The people fields searches read (<see cref="KnowPeopleFields"/>).</summary>
    IReadOnlyCollection<string> PeopleFields => [];

    /// <summary>Finds the site's Development field once, so issue reads carry Jira's pull request summary (<see cref="IssueDetail.Dev"/>).</summary>
    Task FindDevFieldAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>The issue's pull requests, branches and commits from Jira's Development panel; null when it knows of none.</summary>
    Task<DevInfo?> DevInfoAsync(string issueId, DevSummary? known, CancellationToken ct) => Task.FromResult<DevInfo?>(null);

    /// <summary>The assignment fields (<see cref="AssignmentFields"/>) Jira's create screen has for a project's issue type.</summary>
    async Task<IReadOnlyList<AssignmentField>> AssignmentFieldsAsync(string projectKey, string issueType, CancellationToken ct)
    {
        var type = (await IssueTypesAsync(projectKey, ct)).FirstOrDefault(t => t.Name.Equals(issueType, StringComparison.OrdinalIgnoreCase));
        if (type is null) return [];
        var (status, body) = await RawAsync("GET", $"/rest/api/3/issue/createmeta/{Uri.EscapeDataString(projectKey)}/issuetypes/{Uri.EscapeDataString(type.Id)}?maxResults=200", null, ct);
        if (status != 200) throw new JiraException(status, AssignmentFields.Errors(status, body));
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        return AssignmentFields.Read(doc.RootElement);
    }

    /// <summary>An issue's assignment fields (its edit screen) and who is in each now.</summary>
    async Task<IReadOnlyList<(AssignmentField Field, IReadOnlyList<JiraUser> People)>> AssignmentsAsync(string issueKey, CancellationToken ct)
    {
        var key = Uri.EscapeDataString(issueKey);
        var (status, body) = await RawAsync("GET", $"/rest/api/3/issue/{key}/editmeta", null, ct);
        if (status != 200) throw new JiraException(status, AssignmentFields.Errors(status, body));
        IReadOnlyList<AssignmentField> fields;
        using (var meta = System.Text.Json.JsonDocument.Parse(body)) fields = AssignmentFields.Read(meta.RootElement);
        if (fields.Count == 0) return [];
        (status, body) = await RawAsync("GET", $"/rest/api/3/issue/{key}?fields={string.Join(',', fields.Select(f => f.Id))}", null, ct);
        if (status != 200) throw new JiraException(status, AssignmentFields.Errors(status, body));
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        var values = doc.RootElement.TryGetProperty("fields", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Object ? v : default;
        return fields.Select(f => (f, values.ValueKind == System.Text.Json.JsonValueKind.Object && values.TryGetProperty(f.Id, out var x)
            ? AssignmentFields.People(x) : (IReadOnlyList<JiraUser>)[])).ToList();
    }

    /// <summary>Puts one person in an assignment field (null clears it). Assignee has its own call (AssignAsync).</summary>
    async Task SetAssignmentAsync(string issueKey, AssignmentField field, string? accountId, CancellationToken ct)
    {
        var body = System.Text.Json.JsonSerializer.Serialize(new { fields = new Dictionary<string, object?> { [field.Id] = AssignmentFields.Value(field, accountId) } });
        var (status, text) = await RawAsync("PUT", $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}", body, ct);
        if (status is < 200 or >= 300) throw new JiraException(status, AssignmentFields.Errors(status, text));
    }
    /// <summary>Replaces a posted comment's text (wiki markup, as comments with pictures are posted). Jira lets its author do it.</summary>
    async Task EditWikiCommentAsync(string issueKey, string commentId, string wikiBody, CancellationToken ct)
    {
        var body = System.Text.Json.JsonSerializer.Serialize(new { body = wikiBody });
        var (status, text) = await RawAsync("PUT", $"/rest/api/2/issue/{Uri.EscapeDataString(issueKey)}/comment/{Uri.EscapeDataString(commentId)}", body, ct);
        if (status is < 200 or >= 300) throw new JiraException(status, AssignmentFields.Errors(status, text));
    }

    /// <summary>The site's link types (Blocks, Relates, Duplicate, Cloners…) with their words both ways.</summary>
    async Task<IReadOnlyList<LinkType>> LinkTypesAsync(CancellationToken ct)
    {
        var (status, text) = await RawAsync("GET", "/rest/api/2/issueLinkType", null, ct);
        if (status is < 200 or >= 300) throw new JiraException(status, AssignmentFields.Errors(status, text));
        using var doc = System.Text.Json.JsonDocument.Parse(text);
        return WorkLinks.ParseTypes(doc.RootElement);
    }

    /// <summary>An issue's linked work items alone (its "issuelinks" field).</summary>
    async Task<IReadOnlyList<WorkLink>> WorkLinksAsync(string issueKey, CancellationToken ct)
    {
        var (status, text) = await RawAsync("GET", $"/rest/api/2/issue/{Uri.EscapeDataString(issueKey)}?fields=issuelinks", null, ct);
        if (status is < 200 or >= 300) throw new JiraException(status, AssignmentFields.Errors(status, text));
        using var doc = System.Text.Json.JsonDocument.Parse(text);
        return doc.RootElement.TryGetProperty("fields", out var f) && f.TryGetProperty("issuelinks", out var l) ? WorkLinks.Parse(l) : [];
    }

    /// <summary>Makes a link (the body from <see cref="WorkLinks.Body"/>).</summary>
    async Task PostLinkAsync(string body, CancellationToken ct)
    {
        var (status, text) = await RawAsync("POST", "/rest/api/2/issueLink", body, ct);
        if (status is < 200 or >= 300) throw new JiraException(status, AssignmentFields.Errors(status, text));
    }

    /// <summary>Removes a link, by Jira's link id.</summary>
    async Task UnlinkAsync(string linkId, CancellationToken ct)
    {
        var (status, text) = await RawAsync("DELETE", $"/rest/api/2/issueLink/{Uri.EscapeDataString(linkId)}", null, ct);
        if (status is < 200 or >= 300) throw new JiraException(status, AssignmentFields.Errors(status, text));
    }
    Task<IReadOnlyList<JiraIssue>> SearchAsync(string jql, CancellationToken ct, int max = int.MaxValue);

    /// <summary>
    /// Like SearchAsync, with only what an issue card shows (<see cref="JiraClient.CardFields"/>: type, summary, status,
    /// assignee, when it changed): the rest of each issue is left empty. Clients without a lighter read do a full search.
    /// </summary>
    Task<IReadOnlyList<JiraIssue>> SearchCardsAsync(string jql, CancellationToken ct) => SearchAsync(jql, ct);
    Task<int> CountAsync(string jql, CancellationToken ct);
    Task<IReadOnlyList<ChangeHistory>> ChangelogAsync(string issueKey, CancellationToken ct);
    Task<IReadOnlyList<JiraUser>> AssignableUsersAsync(string projectKey, CancellationToken ct);
    /// <summary>The assignable people's emails by account id, where Jira shows them (none by default).</summary>
    Task<Dictionary<string, string>> AssignableEmailsAsync(string projectKey, CancellationToken ct) => Task.FromResult(new Dictionary<string, string>());
    Task<IReadOnlyList<IssueTypeInfo>> IssueTypesAsync(string projectKey, CancellationToken ct);

    /// <summary>Every status the project's workflows use, once each.</summary>
    Task<IReadOnlyList<JiraStatus>> StatusesAsync(string projectKey, CancellationToken ct);

    /// <summary>Like SearchAsync, plus each issue's description (plain text, cut at <paramref name="descriptionChars"/>) and parent key.</summary>
    Task<IReadOnlyList<DetailedIssue>> SearchDetailedAsync(string jql, CancellationToken ct, int descriptionChars = 600, int max = 1000);
    Task<CreatedIssue> CreateIssueAsync(NewIssue issue, CancellationToken ct);

    /// <summary>Posts a comment whose body is an ADF document. Returns the comment's URL.</summary>
    Task<PostedComment> AddCommentAsync(string issueKey, object adfBody, CancellationToken ct);

    /// <summary>Posts a comment written in Jira wiki markup (REST v2), e.g. to show uploaded images with !name|thumbnail!.</summary>
    Task<PostedComment> AddWikiCommentAsync(string issueKey, string wikiBody, CancellationToken ct);

    /// <summary>Replaces the description with Jira wiki markup (REST v2), e.g. to show uploaded images with !name|thumbnail!.</summary>
    Task SetWikiDescriptionAsync(string issueKey, string wikiBody, CancellationToken ct);

    /// <summary>Uploads files to the issue; returns them as Jira stored them.</summary>
    Task<IReadOnlyList<JiraAttachment>> AddAttachmentsAsync(string issueKey, IReadOnlyList<UploadFile> files, CancellationToken ct);

    /// <summary>The bytes of an attachment.</summary>
    Task<byte[]> DownloadAttachmentAsync(string attachmentId, CancellationToken ct);

    /// <summary>Streams an attachment into <paramref name="dest"/>, reporting (bytes so far, total if known) as it goes.</summary>
    Task DownloadAttachmentToAsync(string attachmentId, Stream dest, IProgress<(long Received, long? Total)>? progress, CancellationToken ct);

    /// <summary>accountId null = unassign.</summary>
    Task AssignAsync(string issueKey, string? accountId, CancellationToken ct);

    Task<IssueDetail> GetIssueAsync(string issueKey, CancellationToken ct);

    /// <summary>
    /// Many issues' comments in one search per 50 keys (not a read per issue): the comments the search returns and how
    /// many each issue has (more than returned means some were left out).
    /// </summary>
    Task<IReadOnlyDictionary<string, (IReadOnlyList<IssueComment> Comments, int Total)>> CommentsOfAsync(IReadOnlyList<string> issueKeys, CancellationToken ct);
    Task<IReadOnlyList<Transition>> TransitionsAsync(string issueKey, CancellationToken ct);
    Task TransitionAsync(string issueKey, string transitionId, CancellationToken ct);

    /// <summary>The issue's latest comments (up to 50), oldest first.</summary>
    Task<IReadOnlyList<JiraComment>> CommentsAsync(string issueKey, CancellationToken ct);

    /// <summary>Fields this user can edit on the issue: id → name (from editmeta).</summary>
    Task<IReadOnlyDictionary<string, string>> EditableFieldsAsync(string issueKey, CancellationToken ct);

    /// <summary>The site's priorities, highest first.</summary>
    Task<IReadOnlyList<string>> PrioritiesAsync(CancellationToken ct);
    /// <summary>Sets issue fields (PUT /issue/{key}).</summary>
    Task UpdateFieldsAsync(string issueKey, IReadOnlyDictionary<string, object?> fields, CancellationToken ct);

}

/// <param name="Id">Jira's comment id (an Activity row's "comment:&lt;id&gt;" opens the issue at it); null when unknown.</param>
public record IssueComment(JiraUser? Author, DateTimeOffset Created, string Text, string? Id = null);

public record IssueDetail(
    string Key,
    string Summary,
    string Status,
    string? StatusCategory,
    string? Type,
    JiraUser? Assignee,
    JiraUser? Reporter,
    string? Priority,
    DateTimeOffset Created,
    DateTimeOffset Updated,
    DateTimeOffset? StatusCategoryChanged,
    string Description,
    IReadOnlyList<IssueComment> Comments,
    int CommentTotal,
    IReadOnlyList<JiraAttachment>? Attachments = null,
    IssueParent? Parent = null,
    IReadOnlyList<WorkLink>? Links = null,
    DateOnly? Due = null, // Jira's Due date (the deadline); null when unset
    string? Id = null, // Jira's number for the issue (11448): the dev-status API wants it, not the key
    DevSummary? Dev = null); // what Jira's Development field says (its GitHub link); null when not read

/// <summary>The issue another one belongs to (Jira's parent field).</summary>
public record IssueParent(string Key, string Summary, string? Type);

/// <summary>A file attached to an issue.</summary>
public record JiraAttachment(string Id, string FileName, string? MimeType, long Size);

/// <summary>A file to upload to an issue.</summary>
public record UploadFile(string FileName, byte[] Data, string ContentType);

/// <summary>A workflow move allowed from the issue's current status.</summary>
/// <summary>A move Jira allows now. <paramref name="IsGlobal"/>: a move from any status (Jira's "isGlobal").</summary>
public record Transition(string Id, string Name, string ToStatus, string? ToCategory, bool IsGlobal = false);

public record PostedComment(string IssueKey, string Id, string Url);

public class JiraException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
    public bool IsAuth => Status is 401 or 403;
    public bool IsRateLimit => Status == 429;
}

public static class Jql
{
    public static string Changes(IEnumerable<string> projects, int minutes) =>
        $"project in ({List(projects)}) AND updated >= -{minutes}m ORDER BY updated ASC";

    /// <summary>Unassigned, not-started work: candidates to hand to someone with nothing in progress.</summary>
    public static string Unassigned(IEnumerable<string> projects) =>
        $"project in ({List(projects)}) AND assignee is EMPTY AND statusCategory = \"To Do\" ORDER BY priority DESC, updated DESC";

    /// <summary>A team's open work plus anything changed in the last <paramref name="doneDays"/> days (for done counts).</summary>
    public static string TeamWork(IEnumerable<string> projects, IEnumerable<string> accountIds, int doneDays) =>
        $"project in ({List(projects)}) AND assignee in ({List(accountIds)}) AND (statusCategory != Done OR updated >= -{doneDays}d)";

    public static string Board(IEnumerable<string> projects, IEnumerable<string> accountIds, IEnumerable<string> statuses) =>
        $"project in ({List(projects)}) AND assignee in ({List(accountIds)}) AND status in ({List(statuses)})";

    private static string List(IEnumerable<string> values) => string.Join(",", values.Select(Quote));

    private static string Quote(string v) => "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
