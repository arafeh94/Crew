using System.Text.Json;
using Crew.Core.Api;
using Crew.Core.Jira;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

/// <summary>
/// The answers behind the agent tools that go beyond one plain Jira call: history, workflow, field types, a small
/// search, properties and many issues at once. What an agent gets back is checked as JSON, as it travels.
/// </summary>
public sealed class JiraToolsTests
{
    private readonly FakeJira _jira = new();
    private readonly CancellationToken _ct = CancellationToken.None;
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

    private static JsonElement Json(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement;

    [Fact]
    public async Task Files_are_attached_and_a_wrong_one_stops_them_all()
    {
        var dir = Directory.CreateTempSubdirectory("crew-attach-").FullName;
        try
        {
            string Make(string name) { var p = Path.Combine(dir, name); File.WriteAllText(p, name); return p; }
            var shot = Make("shot.png");
            var done = Json(await JiraTools.AttachAsync(_jira, [], "P-1", [shot, shot], null, _ct));
            Assert.Equal("shot.png", Assert.Single(done.GetProperty("attached").EnumerateArray()).GetString());
            var (key, file) = Assert.Single(_jira.Uploaded);
            Assert.Equal(("P-1", "image/png", "shot.png"), (key, file.ContentType, System.Text.Encoding.UTF8.GetString(file.Data)));

            foreach (var bad in new[] { Path.Combine(dir, "gone.png"), "shot.png", Make(".env.local") })
                await Assert.ThrowsAsync<ArgumentException>(() => JiraTools.AttachAsync(_jira, [], "P-1", [shot, bad], null, _ct));
            Assert.Single(_jira.Uploaded);

            await JiraTools.AttachAsync(_jira, [], "P-1", [shot], "Here", _ct); // in a comment
            Assert.Equal(2, _jira.Uploaded.Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task The_changelog_says_who_changed_what_oldest_first_and_can_keep_some_fields()
    {
        var me = new JiraUser("a1", "Sara");
        _jira.Histories["P-1"] =
        [
            new("2", new JiraUser("bot", "Automation for Jira"), T0.AddMinutes(1), [new ChangeItem("assignee", "a1", "Sara", "a2", "Fred")]),
            new("1", me, T0, [new ChangeItem("status", "3", "In Progress", "10006", "In Review"), new ChangeItem("priority", null, "Medium", null, "High")]),
        ];
        var all = Json(await JiraTools.ChangelogAsync(_jira, "P-1", null, _ct));
        Assert.Equal("Sara", all[0].GetProperty("by").GetString());
        Assert.Equal("In Review", all[0].GetProperty("changes")[0].GetProperty("to").GetString());
        Assert.Equal("a2", all[1].GetProperty("changes")[0].GetProperty("to_id").GetString()); // the account id beside the name

        var assignee = Json(await JiraTools.ChangelogAsync(_jira, "P-1", ["Assignee"], _ct));
        Assert.Equal(1, assignee.GetArrayLength());
        Assert.Equal("Automation for Jira", assignee[0].GetProperty("by").GetString());
    }

    [Fact]
    public async Task The_workflow_lists_every_move_and_the_types_sharing_it()
    {
        _jira.IssueTypes.AddRange([new IssueTypeInfo("10", "Task", false), new IssueTypeInfo("11", "Bug", false)]);
        const string workflow = """
            {"statuses":[{"statusReference":"s1","name":"In Progress","statusCategory":"IN_PROGRESS","id":"3"},
                         {"statusReference":"s2","name":"Ready for Release","statusCategory":"IN_PROGRESS","id":"4"},
                         {"statusReference":"s3","name":"Done","statusCategory":"DONE","id":"5"}],
             "workflows":[{"id":"w1","scope":{"project":{"id":"100"}},
               "statuses":[{"statusReference":"s1"},{"statusReference":"s2"},{"statusReference":"s3"}],
               "transitions":[{"id":"1","name":"Create","type":"INITIAL","toStatusReference":"s1","links":[]},
                              {"id":"2","name":"Release","type":"DIRECTED","toStatusReference":"s3","links":[{"fromStatusReference":"s2"}]},
                              {"id":"3","name":"Cancel","type":"GLOBAL","toStatusReference":"s3","links":[]}]}]}
            """;
        _jira.RawRoute = (method, path) => method == "GET" && path.StartsWith("/rest/api/3/project/") ? (200, """{"id":"100"}""")
            : path == "/rest/api/3/workflows" ? (200, workflow) : null;

        var w = Json(await JiraTools.WorkflowAsync(_jira, "p", null, _ct));
        Assert.Equal(1, w.GetArrayLength()); // Task and Bug share it: one workflow, both types
        Assert.Equal(["Task", "Bug"], w[0].GetProperty("issue_types").EnumerateArray().Select(x => x.GetString()));
        var moves = w[0].GetProperty("moves");
        Assert.Contains(moves.EnumerateArray(), m => m.GetProperty("from")[0].GetString() == "Ready for Release" && m.GetProperty("to").GetString() == "Done");
        Assert.Contains(moves.EnumerateArray(), m => m.GetProperty("from")[0].GetString() == "any status" && m.GetProperty("name").GetString() == "Cancel");
        Assert.Equal("In Progress", w[0].GetProperty("created_in").GetString());

        _jira.RawRoute = (method, path) => path.StartsWith("/rest/api/3/project/") ? (200, """{"id":"100"}""")
            : (403, """{"errorMessages":["You are not an administrator"]}""");
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => JiraTools.WorkflowAsync(_jira, "P", "Task", _ct));
        Assert.Contains("You are not an administrator", refused.Message); // Jira's words reach the agent
    }

    [Fact]
    public async Task Editable_fields_say_each_fields_type_and_the_shape_to_set()
    {
        _jira.RawAnswer = (200, """
            {"fields":{"customfield_10050":{"name":"QA","schema":{"type":"array","items":"user","custom":"com.atlassian.jira.plugin.system.customfieldtypes:multiuserpicker"}},
                       "priority":{"name":"Priority","schema":{"type":"priority"},"allowedValues":[{"name":"High"},{"name":"Medium"}]},
                       "summary":{"name":"Summary","schema":{"type":"string"}}}}
            """);
        var f = Json(await JiraTools.EditableFieldsAsync(_jira, "P-1", _ct));
        var qa = f.GetProperty("customfield_10050");
        Assert.Equal("array of user", qa.GetProperty("type").GetString());
        Assert.Equal("multiuserpicker", qa.GetProperty("custom").GetString());
        Assert.True(qa.GetProperty("set_as")[0].TryGetProperty("accountId", out _)); // a list of people: [{"accountId": …}]
        Assert.Equal("High", f.GetProperty("priority").GetProperty("set_as").GetProperty("name").GetString());
        Assert.Equal(["High", "Medium"], f.GetProperty("priority").GetProperty("allowed").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task A_search_returns_only_the_fields_asked_made_short_and_pages_with_a_token()
    {
        _jira.RawAnswer = (200, """
            {"issues":[{"key":"P-1","fields":{"status":{"name":"In Review","statusCategory":{"key":"indeterminate"}},
                        "assignee":{"accountId":"a1","displayName":"Sara","avatarUrls":{"48x48":"x"}},
                        "description":{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Hello"}]}]}}}],
             "nextPageToken":"t2","isLast":false}
            """);
        var page = Json(await JiraTools.SearchAsync(_jira, "project = P", ["status", "assignee", "description"], 500, null, false, _ct));
        var i = page.GetProperty("issues")[0];
        Assert.Equal("In Review", i.GetProperty("status").GetString());
        Assert.Equal("a1", i.GetProperty("assignee").GetProperty("accountId").GetString());
        Assert.False(i.GetProperty("assignee").TryGetProperty("avatarUrls", out _));
        Assert.Equal("Hello", i.GetProperty("description").GetString()?.Trim());
        Assert.Equal("t2", page.GetProperty("next_page_token").GetString());
        var path = _jira.RawCalls.Single().Path;
        Assert.Contains("fields=status%2Cassignee%2Cdescription", path);
        Assert.Contains("maxResults=100", path); // capped

        _jira.RawCalls.Clear();
        await JiraTools.SearchAsync(_jira, "project = P", null, 10, "t2", false, _ct);
        Assert.Contains("nextPageToken=t2", _jira.RawCalls.Single().Path);
        Assert.Contains("fields=summary%2Cstatus%2Cassignee%2Cissuetype", _jira.RawCalls.Single().Path);
    }

    [Fact]
    public async Task Count_only_asks_jira_for_the_count()
    {
        _jira.RawRoute = (method, path) => path == "/rest/api/3/search/approximate-count" ? (200, """{"count":1234}""") : null;
        Assert.Equal(1234, Json(await JiraTools.SearchAsync(_jira, "project = P", null, 50, null, true, _ct)).GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task Properties_are_read_by_name_or_all_and_a_missing_one_is_null()
    {
        _jira.RawRoute = (_, path) => path switch
        {
            "/rest/api/3/issue/P-1/properties" => (200, """{"keys":[{"key":"statusBeforePause"}]}"""),
            "/rest/api/3/issue/P-1/properties/statusBeforePause" => (200, """{"key":"statusBeforePause","value":"In Review"}"""),
            _ => (404, """{"errorMessages":["not found"]}"""),
        };
        var all = Json(await JiraTools.PropertiesAsync(_jira, "P-1", ["*"], _ct));
        Assert.Equal("In Review", all.GetProperty("statusBeforePause").GetString());
        var missing = Json(await JiraTools.PropertiesAsync(_jira, "P-1", ["nope"], _ct));
        Assert.Equal(JsonValueKind.Null, missing.GetProperty("nope").ValueKind);
    }

    [Fact]
    public async Task Many_issues_get_a_result_each_and_one_refusal_does_not_stop_the_rest()
    {
        var done = new List<string>();
        var r = Json(await JiraTools.EachAsync(null, ["p-1", "P-2", "p-1", "P-3"], k =>
        {
            if (k == "P-2") throw new JiraException(400, "Jira refused the request: QA: expected a list");
            done.Add(k);
            return Task.FromResult<object>("ok " + k);
        }));
        Assert.Equal(["P-1", "P-3"], done); // upper-cased, each once
        Assert.Equal(1, r.GetProperty("failed").GetInt32());
        Assert.Contains("expected a list", r.GetProperty("results")[1].GetProperty("error").GetString());

        Assert.Equal("ok P-9", await JiraTools.EachAsync("p-9", null, k => Task.FromResult<object>("ok " + k))); // one issue: its own answer
        await Assert.ThrowsAsync<ArgumentException>(() => JiraTools.EachAsync(null, null, k => Task.FromResult<object>(k)));
    }
}
