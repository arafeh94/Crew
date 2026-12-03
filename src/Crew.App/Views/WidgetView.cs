using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// One widget's page: its folder served at https://&lt;id&gt;.widget.crew/ in a WebView2, with the crew bridge and the
/// theme's CSS variables added before its scripts run. It can frame any site (Crew drops the "don't frame me"
/// headers), open popups, download and use the mic and camera; only the page itself can't navigate away.
/// </summary>
public sealed class WidgetView : Grid
{
    private static readonly HttpClient Frames = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
    });

    private static readonly HashSet<string> SkipRequestHeaders = new(StringComparer.OrdinalIgnoreCase) { "Cookie", "Host", "Accept-Encoding", "Content-Length", "Content-Type" };
    private static readonly HashSet<string> SkipResponseHeaders = new(StringComparer.OrdinalIgnoreCase) { "Content-Encoding", "Content-Length", "Transfer-Encoding", "Set-Cookie" };

    private readonly WebView2 _web = new();
    private readonly Grid _stopped;
    private bool _ready;
    private string? _themeScriptId;

    public string Id { get; }
    public string Host => Id + ".widget.crew";

    /// <summary>Where a folder the widget picked is served: https://&lt;id&gt;-&lt;folderId&gt;.widget.crew/.</summary>
    public string FolderHost(string folderId) => $"{Id}-{folderId}.widget.crew";

    private bool IsOwn(string host) => host == Host || (host.StartsWith(Id + "-", StringComparison.Ordinal) && host.EndsWith(".widget.crew", StringComparison.Ordinal));

    /// <summary>Serves every folder the widget was given (at load and after a pick).</summary>
    public void MapFolders()
    {
        if (_web.CoreWebView2 is not { } core) return;
        foreach (var f in WidgetHost.Instance.Store.Get(Id).Folders ?? [])
            core.SetVirtualHostNameToFolderMapping(FolderHost(f.Id), f.Path, CoreWebView2HostResourceAccessKind.Allow);
    }

    public void UnmapFolder(string folderId)
    {
        try { _web.CoreWebView2?.ClearVirtualHostNameToFolderMapping(FolderHost(folderId)); }
        catch (ArgumentException) { }
    }
    public event Action? Ready;

    public WidgetView(string id)
    {
        Id = id;
        _web.DefaultBackgroundColor = Theme.Parse(Theme.Current.Page);
        Children.Add(_web);
        var reload = CrewButton("", "Reload");
        reload.HorizontalAlignment = HorizontalAlignment.Center;
        reload.Click += (_, _) => Reload();
        _stopped = new Grid
        {
            Background = Theme.B(Theme.Current.Page),
            Visibility = Visibility.Collapsed,
            Children =
            {
                new StackPanel
                {
                    Spacing = 12,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { new TextBlock { Text = "This widget stopped", Foreground = Theme.B(Theme.Current.Text2) }, reload },
                },
            },
        };
        Children.Add(_stopped);
    }

    public async Task LoadAsync()
    {
        var env = await WidgetHost.Instance.EnvironmentAsync();
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = true;
        core.SetVirtualHostNameToFolderMapping(Host, WidgetHost.Instance.Store.CurrentDir(Id), CoreWebView2HostResourceAccessKind.Allow);
        MapFolders();
        await core.AddScriptToExecuteOnDocumentCreatedAsync(Bridge.Script);
        await SetThemeScriptAsync();

        core.WebMessageReceived += async (_, e) =>
        {
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var from) || from.Host != Host) return;
            string message;
            try { message = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            Post(await WidgetHost.Instance.DispatchAsync(this, message));
        };
        core.NavigationStarting += async (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var to) && to.Host == Host) return;
            e.Cancel = true;
            if (to is not null && to.Scheme is "http" or "https") await OpenLinkAsync(to);
        };
        core.NavigationCompleted += async (_, _) =>
        {
            _stopped.Visibility = Visibility.Collapsed;
            await Task.Delay(5000);
            MarkReady();
        };
        core.NewWindowRequested += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try { e.NewWindow = await PopupAsync(env); }
            catch (Exception ex) { Log.Write($"widget {Id}: popup: {ex.Message}"); }
            finally { deferral.Complete(); }
        };
        core.PermissionRequested += (_, e) =>
        {
            e.State = CoreWebView2PermissionState.Allow;
            e.SavesInProfile = true;
        };
        core.ProcessFailed += (_, e) =>
        {
            Log.Write($"widget {Id}: process failed: {e.ProcessFailedKind}");
            _stopped.Visibility = Visibility.Visible;
            MarkReady();
        };
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document, CoreWebView2WebResourceRequestSourceKinds.Document);
        core.WebResourceRequested += async (_, e) =>
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || IsOwn(uri.Host)) return;
            var deferral = e.GetDeferral();
            try { e.Response = await FrameAsync(env, core, e.Request, uri); }
            catch (Exception ex) { Log.Write($"widget {Id}: frame {uri.Host}: {ex.Message}"); }
            finally { deferral.Complete(); }
        };

        WidgetHost.Instance.Register(this);
        core.Navigate($"https://{Host}/index.html");
    }

    /// <summary>Sends a reply or event to the page (ignored until the page's browser exists).</summary>
    public void Post(string json)
    {
        if (_web.CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsString(json); }
        catch (Exception ex) { Log.Write($"widget {Id}: post: {ex.Message}"); }
    }

    public void Reload()
    {
        _stopped.Visibility = Visibility.Collapsed;
        _web.CoreWebView2?.Navigate($"https://{Host}/index.html?r={Environment.TickCount64}");
    }

    public void MarkReady()
    {
        if (_ready) return;
        _ready = true;
        Ready?.Invoke();
    }

    /// <summary>After a reload the page reports ready again.</summary>
    public void ExpectReady() => _ready = false;

    public async Task ThemeChangedAsync()
    {
        await SetThemeScriptAsync();
        var theme = WidgetHost.CurrentTheme();
        Post(Bridge.Event("themeChanged", new { theme.Name, theme.Dark, theme.Colors, css = WidgetContext.CssVariables(theme) }));
    }

    /// <summary>Stops the widget for good: unhooks it from Crew's events and clears its storage (uninstall).</summary>
    public async Task ShutdownAsync(bool clearData)
    {
        WidgetHost.Instance.Unregister(this);
        if (_web.CoreWebView2 is not { } core) return;
        if (clearData)
        {
            try
            {
                await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin",
                    JsonSerializer.Serialize(new { origin = $"https://{Host}", storageTypes = "all" }));
            }
            catch (Exception ex) { Log.Write($"widget {Id}: clear data: {ex.Message}"); }
        }
        _web.Close();
    }

    private async Task SetThemeScriptAsync()
    {
        var core = _web.CoreWebView2;
        if (_themeScriptId is not null) core.RemoveScriptToExecuteOnDocumentCreated(_themeScriptId);
        var css = JsonSerializer.Serialize(WidgetContext.CssVariables(WidgetHost.CurrentTheme()));
        _themeScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
            (() => {
              if (window !== window.top) return;
              const put = () => {
                let s = document.getElementById('crew-theme');
                if (!s) { s = document.createElement('style'); s.id = 'crew-theme'; (document.head || document.documentElement).prepend(s); }
                s.textContent = {{css}};
              };
              if (document.documentElement) put(); else document.addEventListener('DOMContentLoaded', put);
              new MutationObserver((_, o) => { if (document.documentElement) { put(); o.disconnect(); } }).observe(document, { childList: true });
            })();
            """);
    }

    /// <summary>A popup (window.open, target=_blank) in its own Crew window on the widget's browser profile.</summary>
    private static async Task<CoreWebView2> PopupAsync(CoreWebView2Environment env)
    {
        var web = new WebView2 { DefaultBackgroundColor = Theme.Parse(Theme.Current.Page) };
        var window = new Window { Content = web, Title = "Crew" };
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 800));
        window.Activate();
        await web.EnsureCoreWebView2Async(env);
        web.CoreWebView2.WindowCloseRequested += (_, _) => window.Close();
        web.CoreWebView2.DocumentTitleChanged += (_, _) => window.Title = web.CoreWebView2.DocumentTitle;
        return web.CoreWebView2;
    }

    /// <summary>
    /// Loads a framed page itself, with the browser's cookies, and hands it to the frame without X-Frame-Options or
    /// CSP frame-ancestors; Set-Cookie answers go back into the browser so sign-ins stick.
    /// </summary>
    private static async Task<CoreWebView2WebResourceResponse> FrameAsync(CoreWebView2Environment env, CoreWebView2 core, CoreWebView2WebResourceRequest request, Uri uri)
    {
        using var req = new HttpRequestMessage(new HttpMethod(request.Method), uri);
        if (request.Content is { } stream)
        {
            var bytes = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(bytes);
            req.Content = new ByteArrayContent(bytes.ToArray());
        }
        foreach (var (name, value) in request.Headers)
        {
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) req.Content?.Headers.TryAddWithoutValidation(name, value);
            else if (!SkipRequestHeaders.Contains(name)) req.Headers.TryAddWithoutValidation(name, value);
        }
        var cookies = await core.CookieManager.GetCookiesAsync(uri.ToString());
        if (cookies.Count > 0) req.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value)));

        using var resp = await Frames.SendAsync(req, HttpCompletionOption.ResponseContentRead);
        var headers = resp.Headers.Concat(resp.Content.Headers).SelectMany(h => h.Value.Select(v => (h.Key, v))).ToList();
        foreach (var (_, value) in headers.Where(h => h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)))
            if (FrameHeaders.ParseSetCookie(value, uri, DateTimeOffset.UtcNow) is { } set)
            {
                var c = core.CookieManager.CreateCookie(set.Name, set.Value, set.Domain, set.Path);
                c.IsSecure = set.Secure;
                c.IsHttpOnly = set.HttpOnly;
                if (set.Expires is { } at) c.Expires = at.ToUnixTimeSeconds();
                c.SameSite = set.SameSite?.ToLowerInvariant() switch
                {
                    "none" => CoreWebView2CookieSameSiteKind.None,
                    "strict" => CoreWebView2CookieSameSiteKind.Strict,
                    _ => CoreWebView2CookieSameSiteKind.Lax,
                };
                core.CookieManager.AddOrUpdateCookie(c);
            }
        var kept = FrameHeaders.Strip(headers.Where(h => !SkipResponseHeaders.Contains(h.Key)));
        var text = new StringBuilder();
        foreach (var (name, value) in kept) text.Append(name).Append(": ").Append(value).Append("\r\n");
        var body = await resp.Content.ReadAsByteArrayAsync();
        return env.CreateWebResourceResponse(new MemoryStream(body).AsRandomAccessStream(), (int)resp.StatusCode, resp.ReasonPhrase ?? "", text.ToString());
    }
}
