using System.Net;
using System.Text;
using System.Text.Json;
using Crew.Core.Ai;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>Crew's own Jeff client against a fake server (no real calls: Jeff calls cost money).</summary>
public class JeffClientTests
{
    private const string Functions = """
        {"functions":[{"id":"jeff.engineering.issue-route.owner","aliases":["issue-route.owner"],"interface":"route","type":"choice",
          "labels":{"source":"caller","fixed_first":{},"caller_keys":null,"max":12},
          "context":[{"key":"project","description":"The project.","required":true,"code_name":"project"},
                     {"key":"open issues","description":"Open issues.","required":false,"code_name":"open_issues"}],
          "input":{"key":"new_item","description":"The new issue.","form":"fields","code_name":"new_item"}}]}
        """;

    private const string Decision = """
        {"decisions":[{"value":"said","confidence":0.61,"abstained":false,"calibrated":true,"interface":"route",
          "function":"jeff.engineering.issue-route.owner","version":"1.4.0","probabilities":{"aya":0.09,"said":0.61,"marwa":0.3},
          "score":null,"route":[],"decided_by":"x","escalations":[],"timing":{},"evidence_refs":[]}]}
        """;

    private sealed class Fake(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Seen.Add((request, body));
            return answer(request, body);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static (JeffClient, Fake) Client(string? key = "k-123")
    {
        var fake = new Fake((r, _) => r.RequestUri!.AbsolutePath == "/v1/functions" ? Json(Functions) : Json(Decision));
        return (new JeffClient(new HttpClient(fake), key, "https://jeff.test/"), fake);
    }

    [Fact]
    public void Without_a_key_jeff_is_not_configured()
    {
        Assert.False(Client(null).Item1.Configured);
        Assert.False(Client("  ").Item1.Configured);
        Assert.True(Client().Item1.Configured);
    }

    [Fact]
    public async Task Decide_posts_one_call_by_the_full_id_with_bearer_auth_and_reads_every_probability()
    {
        var (jeff, fake) = Client();
        var prompt = """{"input":{"title":"Push broken"},"context":{"project":"App"},"labels":{"said":"iOS","aya":"web"}}""";
        var answer = await jeff.DecideAsync("issue-route.owner", prompt, CancellationToken.None);

        var post = fake.Seen.Single(s => s.Request.Method == HttpMethod.Post);
        Assert.Equal("https://jeff.test/v1/decide", post.Request.RequestUri!.ToString());
        Assert.Equal("Bearer k-123", post.Request.Headers.Authorization!.ToString());
        using var body = JsonDocument.Parse(post.Body);
        var call = body.RootElement.GetProperty("calls")[0];
        Assert.Equal("jeff.engineering.issue-route.owner", call.GetProperty("function").GetString());
        Assert.Equal("Push broken", call.GetProperty("input").GetProperty("title").GetString());
        Assert.Equal(["said", "aya"], call.GetProperty("labels").EnumerateObject().Select(p => p.Name)); // order kept
        Assert.Equal("return", body.RootElement.GetProperty("on_low_confidence").GetString());

        Assert.Equal("said", answer.Value);
        Assert.Equal(0.61, answer.Confidence);
        Assert.False(answer.Abstained);
        Assert.Equal(["said", "marwa", "aya"], answer.Scores!.Select(s => s.Key));
    }

    [Fact]
    public async Task Plain_text_is_the_input()
    {
        var (jeff, fake) = Client();
        await jeff.DecideAsync("jeff.engineering.issue-route.owner", "just text", CancellationToken.None);
        using var body = JsonDocument.Parse(fake.Seen.Last().Body);
        Assert.Equal("just text", body.RootElement.GetProperty("calls")[0].GetProperty("input").GetString());
    }

    [Fact]
    public async Task Describe_gives_crews_shape_by_code_name()
    {
        var (jeff, _) = Client();
        var d = await jeff.DescribeAsync("issue-route.owner", CancellationToken.None);
        var f = DecisionSetup.Parse(d!.Value)!;
        Assert.Equal("jeff.engineering.issue-route.owner", f.Id);
        Assert.Equal("new_item", f.InputName);
        Assert.Equal(["project", "open_issues"], f.Context.Select(c => c.Name));
        Assert.Equal([true, false], f.Context.Select(c => c.Required));
        Assert.Equal("caller", f.LabelsFrom);
        Assert.Equal(12, f.MaxLabels);
        Assert.Null(await jeff.DescribeAsync("nope", CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Jeff refused the API key")]
    [InlineData(HttpStatusCode.PaymentRequired, "usage limit")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate limiting")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "Missing context: project")]
    public async Task Errors_read_plainly(HttpStatusCode status, string says)
    {
        var fake = new Fake((r, _) => r.RequestUri!.AbsolutePath == "/v1/functions" ? Json(Functions)
            : Json("""{"error":{"type":"MissingContext","message":"Missing context: project","details":{}}}""", status));
        var jeff = new JeffClient(new HttpClient(fake), "k");
        var ex = await Assert.ThrowsAsync<JeffException>(() => jeff.DecideAsync("issue-route.owner", "x", CancellationToken.None));
        Assert.Contains(says, ex.Message);
        Assert.Equal((int)status, ex.Status);
    }

    [Fact]
    public async Task No_key_never_calls_jeff()
    {
        var (jeff, fake) = Client(null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => jeff.DecideAsync("issue-route.owner", "x", CancellationToken.None));
        Assert.Empty(fake.Seen);
    }

    [Fact]
    public void Parse_answer_reads_a_scores_line()
    {
        var a = DecisionEngine.ParseAnswer("marwa (confidence 0.33) [abstained: low confidence]\nscores: {\"marwa\": 0.33, \"said\": 0.2}")!;
        Assert.Equal("marwa", a.Value);
        Assert.True(a.Abstained);
        Assert.Equal(["marwa", "said"], a.Scores!.Select(s => s.Key));
    }
}
