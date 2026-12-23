using Crew.Core.Browser;
using Xunit;

namespace Crew.Core.Tests;

public sealed class BrowserFileTests
{
    [Fact]
    public void A_browser_file_reads_its_link_headers_cookies_and_storage()
    {
        var (f, error) = BrowserFile.Parse("""
            {
              // a comment, and trailing commas
              "url": "http://localhost:5173/admin",
              "title": " Admin ",
              "headers": { "X-Tenant": "acme", "X-Count": 3, },
              "headerOrigins": ["localhost:8000", "https://api.example.com/v1"],
              "cookies": [ { "name": "session", "value": "abc", "httpOnly": true, "expires": 1900000000 }, { "name": "lang", "domain": ".example.com", "path": "/app" } ],
              "localStorage": { "token": "t1", "n": 2 },
            }
            """);
        Assert.Null(error);
        Assert.Equal("http://localhost:5173/admin", f!.Url);
        Assert.Equal("Admin", f.Title);
        Assert.Equal("http://localhost:5173", f.Origin);
        Assert.Equal("3", f.Headers["x-count"]);
        Assert.Equal(["http://localhost:5173", "http://localhost:8000", "https://api.example.com"], f.HeaderTargets);
        Assert.Equal(new BrowserFileCookie("session", "abc", null, "/", true, false, 1900000000), f.Cookies[0]);
        Assert.Equal(new BrowserFileCookie("lang", "", ".example.com", "/app", false, false, null), f.Cookies[1]);
        Assert.Equal("2", f.LocalStorage["n"]);
        Assert.Equal("2 headers, 2 cookies, 2 storage values", f.Summary());
    }

    [Fact]
    public void Headers_go_only_to_the_page_and_the_origins_it_names()
    {
        var f = BrowserFile.Parse("""{ "url": "localhost:5173", "headers": { "Authorization": "Bearer x" }, "headerOrigins": ["http://localhost:8000"] }""").File!;
        Assert.Equal("http://localhost:5173", f.Url);
        Assert.True(f.SendsHeadersTo("http://localhost:5173/assets/app.js"));
        Assert.True(f.SendsHeadersTo("http://LOCALHOST:8000/api/users?x=1"));
        Assert.False(f.SendsHeadersTo("https://cdn.example.com/lib.js"));
        Assert.False(f.SendsHeadersTo("http://localhost:5174/"));
        Assert.False(f.SendsHeadersTo("data:text/plain,x"));
        Assert.False(BrowserFile.Parse("""{ "url": "example.com" }""").File!.SendsHeadersTo("https://example.com/"));
        Assert.Equal("https://example.com", BrowserFile.Parse("""{ "url": "example.com" }""").File!.Url);
    }

    [Fact]
    public void The_short_cookie_form_is_name_and_value()
    {
        var f = BrowserFile.Parse("""{ "url": "https://a.test", "cookies": { "session": "abc", "n": 1 } }""").File!;
        Assert.Equal([new BrowserFileCookie("session", "abc", null, "/", false, false, null), new BrowserFileCookie("n", "1", null, "/", false, false, null)], f.Cookies);
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("{ \"url\": ", "valid JSON")]
    [InlineData("[1]", "JSON object")]
    [InlineData("{ \"title\": \"x\" }", "no \"url\"")]
    [InlineData("{ \"url\": \"file:///c:/x.html\" }", "isn't an http or https address")]
    [InlineData("{ \"url\": \"javascript:alert(1)\" }", "isn't an http or https address")]
    [InlineData("{ \"url\": \"https://a.test\", \"headers\": { \"Bad Name\": \"x\" } }", "isn't a header name")]
    [InlineData("{ \"url\": \"https://a.test\", \"headers\": { \"X\": \"a\\r\\nSet-Cookie: y\" } }", "line break")]
    [InlineData("{ \"url\": \"https://a.test\", \"headerOrigins\": [\"ftp://x\"] }", "headerOrigins")]
    [InlineData("{ \"url\": \"https://a.test\", \"cookies\": [ { \"value\": \"x\" } ] }", "needs a \"name\"")]
    public void A_file_that_cant_open_says_why(string text, string why)
    {
        var (f, error) = BrowserFile.Parse(text);
        Assert.Null(f);
        Assert.Contains(why, error);
    }

    [Fact]
    public void Storage_goes_in_on_the_page_origin_only_and_is_safe_script()
    {
        var f = BrowserFile.Parse("""{ "url": "http://localhost:5173/x", "localStorage": { "k": "</script><b>'\"" }, "sessionStorage": { "s": "1" } }""").File!;
        var script = f.StorageScript()!;
        Assert.Contains("location.origin !== \"http://localhost:5173\"", script);
        Assert.DoesNotContain("</script>", script); // the value is escaped
        Assert.Contains("sessionStorage", script);
        Assert.Null(BrowserFile.Parse("""{ "url": "https://a.test" }""").File!.StorageScript());
    }

    [Fact]
    public void The_summary_counts_and_never_shows_a_value()
    {
        var f = BrowserFile.Parse("""{ "url": "https://a.test", "headers": { "Authorization": "Bearer secret" }, "cookies": { "c": "secret" } }""").File!;
        Assert.Equal("1 header, 1 cookie", f.Summary());
        Assert.True(BrowserFile.Is("tools/admin.BROWSER"));
        Assert.False(BrowserFile.Is("browser.json"));
    }

    [Theory]
    [InlineData("http://localhost:3000/", true)]
    [InlineData("http://127.0.0.1:8000/api", true)]
    [InlineData("http://[::1]:5173", true)]
    [InlineData("https://shop.test/index.html", true)]
    [InlineData("http://app.localhost:3000", true)]
    [InlineData("https://github.com/x", false)]
    [InlineData("mailto:a@b.c", false)]
    [InlineData("file:///c:/x", false)]
    public void A_local_link_is_an_app_on_this_pc(string url, bool local) => Assert.Equal(local, LocalLinks.IsLocal(url));

    [Fact]
    public void The_same_app_is_scheme_host_and_port_with_localhost_and_127_as_one()
    {
        Assert.True(LocalLinks.SameApp("http://localhost:3000/a", "http://127.0.0.1:3000/b?x"));
        Assert.False(LocalLinks.SameApp("http://localhost:3000/", "http://localhost:3001/"));
        Assert.False(LocalLinks.SameApp("http://localhost:3000/", "https://localhost:3000/"));
        Assert.False(LocalLinks.SameApp(null, "http://localhost:3000/"));
    }
}
