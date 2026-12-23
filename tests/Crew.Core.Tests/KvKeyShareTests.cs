using System.Net;
using Crew.Core.Kv;
using Crew.Core.Tests.Fakes;
using Xunit;

namespace Crew.Core.Tests;

public class KvKeyShareTests
{
    private static readonly string Key = KvKeyShare.NewKey();
    private const string Site = "https://team.atlassian.net";

    /// <summary>Answers requests that carry no login: <paramref name="open"/> paths with 200, the rest 404 (as Jira hides a private project).</summary>
    private sealed class Anonymous(params string[] open) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request);
            Assert.Null(request.Headers.Authorization);
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(new HttpResponseMessage(open.Contains(path) ? HttpStatusCode.OK : HttpStatusCode.NotFound));
        }
    }

    private static string Held(string key, string? url = null) =>
        $"{{\"key\":\"crew.kv\",\"value\":{{\"key\":\"{key}\"" + (url is null ? "" : $",\"url\":\"{url}\"") + "}}";

    [Fact]
    public async Task Shares_on_a_private_project_and_reads_it_back()
    {
        var jira = new FakeJira { RawAnswer = (200, "") };
        var anon = new Anonymous();
        var shared = await KvKeyShare.ShareAsync(jira, new HttpClient(anon), Site + "/", "PROJ", " " + Key + " ", "https://kv.team.example/", CancellationToken.None);

        Assert.Equal(KvShareOutcome.Ok, shared.Outcome);
        var put = Assert.Single(jira.RawCalls);
        Assert.Equal(("PUT", "/rest/api/3/project/PROJ/properties/crew.kv"), (put.Method, put.Path));
        Assert.Equal($"{{\"key\":\"{Key}\",\"url\":\"https://kv.team.example\"}}", put.Body);
        Assert.Equal(["/rest/api/3/project/PROJ", "/rest/api/3/project/PROJ/properties/crew.kv"], anon.Asked.Select(r => r.RequestUri!.AbsolutePath));

        var reader = new FakeJira { RawRoute = (_, path) => path.Contains("/OTHER/") ? (404, "") : (200, Held(Key, "https://kv.team.example")) };
        var read = await KvKeyShare.ReadAsync(reader, ["OTHER", "PROJ"], CancellationToken.None);
        Assert.Equal(new KvShareResult(KvShareOutcome.Ok, "PROJ", Key, Url: "https://kv.team.example"), read);

        // An address that isn't https is never used.
        reader = new FakeJira { RawAnswer = (200, Held(Key, "http://kv.team.example")) };
        Assert.Null((await KvKeyShare.ReadAsync(reader, ["PROJ"], CancellationToken.None)).Url);
    }

    [Fact]
    public async Task A_public_project_never_gets_the_key()
    {
        var jira = new FakeJira();
        var result = await KvKeyShare.ShareAsync(jira, new HttpClient(new Anonymous("/rest/api/3/project/PROJ")), Site, "PROJ", Key, null, CancellationToken.None);
        Assert.Equal(KvShareOutcome.Public, result.Outcome);
        Assert.Empty(jira.RawCalls);

        // The property readable without a login after all: taken off again.
        jira = new FakeJira { RawAnswer = (200, "") };
        result = await KvKeyShare.ShareAsync(jira, new HttpClient(new Anonymous("/rest/api/3/project/PROJ/properties/crew.kv")), Site, "PROJ", Key, null, CancellationToken.None);
        Assert.Equal(KvShareOutcome.Public, result.Outcome);
        Assert.Equal(["PUT", "DELETE"], jira.RawCalls.Select(c => c.Method));
    }

    [Fact]
    public async Task Refuses_what_isnt_a_key_and_says_when_admin_is_needed()
    {
        var jira = new FakeJira { RawAnswer = (403, "{}") };
        Assert.Equal(KvShareOutcome.BadKey, (await KvKeyShare.ShareAsync(jira, new HttpClient(new Anonymous()), Site, "PROJ", "hello", null, CancellationToken.None)).Outcome);
        Assert.Equal(KvShareOutcome.Failed, (await KvKeyShare.ShareAsync(jira, new HttpClient(new Anonymous()), Site, "PROJ", Key, "http://plain", CancellationToken.None)).Outcome);
        Assert.Empty(jira.RawCalls);
        Assert.Equal(KvShareOutcome.NotAdmin, (await KvKeyShare.ShareAsync(jira, new HttpClient(new Anonymous()), Site, "PROJ", Key, null, CancellationToken.None)).Outcome);
    }

    [Fact]
    public void A_typed_key_or_address_wins_over_the_shared_one()
    {
        var other = KvKeyShare.NewKey();
        var shared = KvKeyShare.Remember(Key, "https://kv.shared.example");
        Assert.Equal((Key, "https://kv.shared.example"), KvKeyShare.InUse(null, "", shared, "https://built.in"));
        Assert.Equal((other, "https://mine.example"), KvKeyShare.InUse(other, "https://mine.example/", shared, "https://built.in"));
        Assert.Equal((Key, "https://built.in"), KvKeyShare.InUse(null, null, KvKeyShare.Remember(Key, null), "https://built.in"));
        Assert.Equal((null, "https://built.in"), KvKeyShare.InUse(" ", null, null, "https://built.in"));
        Assert.Null(KvKeyShare.Remembered("not json"));
    }

    [Fact]
    public void New_keys_are_in_the_servers_format_and_never_repeat()
    {
        var keys = Enumerable.Range(0, 200).Select(_ => KvKeyShare.NewKey()).ToList();
        Assert.All(keys, k => Assert.True(KvKeyShare.LooksLikeKey(k), k));
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.All(keys, k => Assert.Equal(32, Convert.FromBase64String(k[4..].Replace('-', '+').Replace('_', '/') + "=").Length));
        Assert.False(KvKeyShare.LooksLikeKey("okv_" + new string('A', 42) + "B")); // 43 characters, but not 32 bytes
        Assert.False(KvKeyShare.LooksLikeKey("okv_" + new string('A', 42)));
    }

    [Fact]
    public async Task None_only_when_jira_answered_every_project()
    {
        var gone = await KvKeyShare.ReadAsync(new FakeJira { RawAnswer = (404, "") }, ["PROJ", "OTHER"], CancellationToken.None);
        Assert.Equal(KvShareOutcome.None, gone.Outcome); // no key, or no access any more: the PC drops it

        var down = await KvKeyShare.ReadAsync(new FakeJira { RawAnswer = (503, "") }, ["PROJ"], CancellationToken.None);
        Assert.Equal(KvShareOutcome.Failed, down.Outcome); // Jira unwell: the PC keeps it

        var junk = await KvKeyShare.ReadAsync(new FakeJira { RawAnswer = (200, Held("not-a-key")) }, ["PROJ"], CancellationToken.None);
        Assert.Equal(KvShareOutcome.Failed, junk.Outcome);
    }
}
