using System.Net;
using System.Text;
using System.Text.Json;
using Crew.Core.Kv;
using Crew.Core.Widgets;
using Xunit;

namespace Crew.Core.Tests;

public class WidgetKvTests
{
    private sealed class Fake(Func<HttpRequestMessage, string> reply) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply(request), Encoding.UTF8, "application/json") });
        }
    }

    private static WidgetKv Kv(Fake fake, string widget = "farm") => new(new KvClient(new HttpClient(fake), new KvKey("okv_test"), "https://kv.example"), widget);

    [Fact]
    public async Task A_widget_reads_and_writes_only_under_its_own_name()
    {
        var fake = new Fake(_ => "{}");
        var kv = Kv(fake);
        await kv.SetAsync("farms/a1", "{}"u8.ToArray(), "application/json", TimeSpan.FromSeconds(30));
        await kv.GetAsync("../crew.secret");
        Assert.Equal("https://kv.example/v1/crew/widgets%2Ffarm%2Ffarms%2Fa1?ttl=30", fake.Asked[0].RequestUri!.AbsoluteUri);
        Assert.Equal("https://kv.example/v1/crew/widgets%2Ffarm%2F..%2Fcrew.secret", fake.Asked[1].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Listed_names_come_back_as_the_widget_wrote_them()
    {
        var fake = new Fake(_ => "{\"keys\":[{\"key\":\"widgets/farm/farms/a1\"},{\"key\":\"widgets/farm/farms/b2\"}],\"next\":null}");
        Assert.Equal(["farms/a1", "farms/b2"], await Kv(fake).ListAsync("farms/"));
        Assert.Contains("prefix=widgets%2Ffarm%2Ffarms%2F", fake.Asked[0].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void Bad_names_are_refused()
    {
        var kv = Kv(new Fake(_ => "{}"));
        Assert.Throws<ArgumentException>(() => kv.Full(""));
        Assert.Throws<ArgumentException>(() => kv.Full(new string('x', KvClient.MaxKeyBytes)));
        Assert.Throws<ArgumentException>(() => Kv(new Fake(_ => "{}"), "farm/other"));
    }

    [Fact]
    public void A_change_reaches_the_page_with_the_widgets_own_name()
    {
        var kv = Kv(new Fake(_ => "{}"));
        Assert.Equal("{\"watch\":\"w1\",\"kind\":\"put\",\"name\":\"farms/a1\"}", JsonSerializer.Serialize(kv.Change("w1", new KvEvent(KvEventKind.Put, "widgets/farm/farms/a1"))));
        Assert.Equal("{\"watch\":\"w1\",\"kind\":\"ready\",\"name\":\"\"}", JsonSerializer.Serialize(kv.Change("w1", new KvEvent(KvEventKind.Ready, ""))));
    }

    [Fact]
    public void Kv_is_a_bridge_api_and_documented()
    {
        foreach (var m in new[] { "kvStatus", "kvGet", "kvSet", "kvRemove", "kvList", "kvWatch", "kvUnwatch" }) Assert.Contains(m, Bridge.Methods);
        foreach (var s in new[] { "crew.kv.status(", "crew.kv.get(", "crew.kv.set(", "crew.kv.remove(", "crew.kv.list(", "crew.kv.watch(" })
            Assert.Contains(s, WidgetPrompt.Reference());
        Assert.Contains("kv: Object.freeze(", Bridge.Script);
    }
}
