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

    /// <summary>Where the widget's own files (crew.files) are served: https://&lt;id&gt;-files.widget.crew/.</summary>
    public string FilesHost => Id + "-files.widget.crew";

    private bool IsOwn(string host) => host == Host || (host.StartsWith(Id + "-", StringComparison.Ordinal) && host.EndsWith(".widget.crew", StringComparison.Ordinal));

    // Folders picked after the page loaded. WebView2 applies a folder mapping only from the page's next load, so
    // until then Crew answers their requests itself (FolderServe); otherwise the first play after a pick fails.
    private readonly HashSet<string> _liveFolders = [];
    private bool _navigated;
    private bool _shutdown; // ShutdownAsync ran: a load still under way must not register or navigate

    /// <summary>Serves every folder the widget was given (at load and after a pick).</summary>
    public void MapFolders()
    {
        if (_web.CoreWebView2 is not { } core) return;
        foreach (var f in WidgetHost.Instance.Store.Get(Id).Folders ?? [])
        {
            core.SetVirtualHostNameToFolderMapping(FolderHost(f.Id), f.Path, CoreWebView2HostResourceAccessKind.Allow);
            if (_navigated && _liveFolders.Add(f.Id))
                core.AddWebResourceRequestedFilter($"https://{FolderHost(f.Id)}/*", CoreWebView2WebResourceContext.All);
        }
    }

    private string? LiveFolderPath(string host) =>
        (WidgetHost.Instance.Store.Get(Id).Folders ?? []).FirstOrDefault(f => _liveFolders.Contains(f.Id) && FolderHost(f.Id) == host)?.Path;

    /// <summary>One file from a live folder: whole, or the asked byte range (at most FolderServe.Chunk), so media can seek.</summary>
    private static async Task<CoreWebView2WebResourceResponse> ServeFileAsync(CoreWebView2Environment env, string root, Uri uri, string? range)
    {
        var file = FolderServe.Resolve(root, uri.AbsolutePath);
        if (file is null) return env.CreateWebResourceResponse(null, 404, "Not Found", "");
        var type = FolderServe.ContentType(file);
        var length = new FileInfo(file).Length;
        var r = FolderServe.Range(range, length, out var unsatisfiable);
        if (unsatisfiable) return env.CreateWebResourceResponse(null, 416, "Range Not Satisfiable", $"Content-Range: bytes */{length}");
        if (r is not { } span)
        {
            var whole = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, useAsync: true);
            return env.CreateWebResourceResponse(whole.AsRandomAccessStream(), 200, "OK",
                $"Content-Type: {type}\r\nContent-Length: {length}\r\nAccept-Ranges: bytes\r\nCache-Control: no-cache");
        }
        var bytes = new byte[span.End - span.Start + 1];
        await using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, useAsync: true))
        {
            fs.Seek(span.Start, SeekOrigin.Begin);
            await fs.ReadExactlyAsync(bytes);
        }
        return env.CreateWebResourceResponse(new MemoryStream(bytes).AsRandomAccessStream(), 206, "Partial Content",
            $"Content-Type: {type}\r\nContent-Length: {bytes.Length}\r\nContent-Range: bytes {span.Start}-{span.End}/{length}\r\nAccept-Ranges: bytes\r\nCache-Control: no-cache");
    }

    public void UnmapFolder(string folderId)
    {
        try { _web.CoreWebView2?.ClearVirtualHostNameToFolderMapping(FolderHost(folderId)); }
        catch (ArgumentException) { }
    }
    public event Action? Ready;

    /// <summary>The buttons the page put on Crew's components (crew.buttons); empty again after a reload.</summary>
    public IReadOnlyList<WidgetButton> Buttons { get; private set; } = [];

    /// <summary>crew.buttons: replaces all of the page's buttons.</summary>
    public void SetButtons(IReadOnlyList<WidgetButton> buttons)
    {
        if (buttons.Count == 0 && Buttons.Count == 0) return;
        Buttons = buttons;
        WidgetHost.Instance.RaiseButtonsChanged();
    }

    /// <summary>crew.tabButtons (the older call): replaces only the buttons on the widget's tab.</summary>
    public void SetTabButtons(IReadOnlyList<WidgetButton> buttons) =>
        SetButtons([.. Buttons.Where(b => b.Place != ButtonPlaces.Tab), .. buttons]);

    /// <summary>
    /// One of the page's buttons was clicked: the button event with its place's payload. Tab buttons also send the
    /// older tabButton event, for widgets built before crew.buttons.
    /// </summary>
    public void ClickButton(WidgetButton b, object payload)
    {
        Post(Bridge.Event("button", new { id = b.Id, place = b.Place, payload }));
        if (b.Place == ButtonPlaces.Tab) Post(Bridge.Event("tabButton", new { id = b.Id }));
    }

    public WidgetView(string id)
    {
        Id = id;
        _web.DefaultBackgroundColor = Theme.Parse(Theme.Current.Page);
        Children.Add(_web);
        var reload = CrewButton("\uE72C", "Reload");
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
        // Shut down while loading (its tab closed): close the browser and never register or navigate.
        bool Gone()
        {
            if (!_shutdown) return false;
            _web.Close();
            return true;
        }
        var env = await WidgetHost.Instance.EnvironmentAsync();
        if (Gone()) return;
        await _web.EnsureCoreWebView2Async(env);
        if (Gone()) return;
        var core = _web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = true;
        core.SetVirtualHostNameToFolderMapping(Host, WidgetHost.Instance.Store.CurrentDir(Id), CoreWebView2HostResourceAccessKind.Allow);
        var files = WidgetHost.Instance.Files.Dir(Id);
        Directory.CreateDirectory(files);   // mapped from the start, so files saved later load at once
        core.SetVirtualHostNameToFolderMapping(FilesHost, files, CoreWebView2HostResourceAccessKind.Allow);
        MapFolders();
        await core.AddScriptToExecuteOnDocumentCreatedAsync(Bridge.Script);
        if (Gone()) return;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(PointerScript);
        if (Gone()) return;
        await SetThemeScriptAsync();
        if (Gone()) return;
        core.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(core.ContainsFullScreenElement);
        // Downloads (a file card in Jira Chat, an export): Crew's own, never WebView2's Downloads popup, which is a
        // separate window drawn over Crew with a black frame. The file goes to Downloads as usual, then opens in its
        // app, with a toast; a failed one says why.
        core.DownloadStarting += (_, e) =>
        {
            e.Handled = true;
            var op = e.DownloadOperation;
            op.StateChanged += async (_, _) =>
            {
                var name = Path.GetFileName(op.ResultFilePath);
                if (op.State == CoreWebView2DownloadState.Interrupted)
                    Toast(this, $"Couldn't download {name}: {op.InterruptReason}", error: true);
                if (op.State == CoreWebView2DownloadState.Completed) await DownloadedAsync(op.ResultFilePath);
            };
        };

        // Reload on every right-click menu: a page drawn on a canvas (Bug Hop) only got the image menu (Save image as,
        // Copy image, Inspect), which has no Refresh. Crew's Reload replaces WebView2's own, which kept cached files.
        core.ContextMenuRequested += (_, e) =>
        {
            var items = e.MenuItems;
            for (var i = items.Count - 1; i >= 0; i--)
                if (items[i].Name == "reload") items.RemoveAt(i);
            var reload = core.Environment.CreateContextMenuItem("Reload", null, CoreWebView2ContextMenuItemKind.Command);
            reload.CustomItemSelected += (_, _) => Reload();
            if (items.Count > 0 && items[0].Kind != CoreWebView2ContextMenuItemKind.Separator)
                items.Insert(0, core.Environment.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
            items.Insert(0, reload);
        };
        TextAssistUi.AttachWeb(_web, core); // after Reload's: the AI group goes above it

        core.WebMessageReceived += async (_, e) =>
        {
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var from) || from.Host != Host) return;
            string message;
            try { message = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            if (message.StartsWith(PointerMessage, StringComparison.Ordinal))
            {
                HoldPointer(message.EndsWith('1'));
                return;
            }
            Post(await WidgetHost.Instance.DispatchAsync(this, message));
        };
        core.NavigationStarting += async (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var to) && to.Host == Host)
            {
                WidgetHost.Instance.StopKvWatches(this); // the page that listened is going away
                LetGo();
                return;
            }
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
            LetGo();
            _stopped.Visibility = Visibility.Visible;
            MarkReady();
        };
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document, CoreWebView2WebResourceRequestSourceKinds.Document);
        core.WebResourceRequested += async (_, e) =>
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
            if (IsOwn(uri.Host))
            {
                if (uri.Host == Host || LiveFolderPath(uri.Host) is not { } root) return;
                var range = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
                var wait = e.GetDeferral();
                try { e.Response = await ServeFileAsync(env, root, uri, range); }
                catch (Exception ex) { Log.Write($"widget {Id}: file {uri.AbsolutePath}: {ex.Message}"); }
                finally { wait.Complete(); }
                return;
            }
            var deferral = e.GetDeferral();
            try { e.Response = await FrameAsync(env, core, e.Request, uri); }
            catch (Exception ex) { Log.Write($"widget {Id}: frame {uri.Host}: {ex.Message}"); }
            finally { deferral.Complete(); }
        };

        WidgetHost.Instance.Register(this);
        core.Navigate($"https://{Host}/index.html");
        _navigated = true;
    }

    /// <summary>Sends a reply or event to the page (ignored until the page's browser exists).</summary>
    /// <summary>A file this widget downloaded is in Downloads: say so, and open it in its app.</summary>
    public async Task DownloadedAsync(string path)
    {
        var name = Path.GetFileName(path);
        Toast(this, $"Downloaded {name} · saved in Downloads");
        try { await Windows.System.Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path)); }
        catch (Exception ex) { Log.Write($"widget {Id}: open {name}: {ex.Message}"); }
    }

    /// <summary>crew.files.open: a file in the widget's own storage, opened in its app.</summary>
    public async Task OpenFileAsync(string path)
    {
        try { await Windows.System.Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path)); }
        catch (Exception ex) { Log.Write($"widget {Id}: open {Path.GetFileName(path)}: {ex.Message}"); throw new InvalidOperationException("Windows couldn't open it"); }
    }

    /// <summary>crew.files.export: a copy is in Downloads.</summary>
    public void Saved(string path) => Toast(this, $"Saved {Path.GetFileName(path)} in Downloads");

    /// <summary>
    /// Gives the page the keyboard (its tab was just picked): typing goes to the field it last focused, e.g. Jira
    /// Chat's message box.
    /// </summary>
    public void FocusPage() => _web.Focus(FocusState.Programmatic);

    /// <summary>
    /// What the page shows now, for its builder agent: a screenshot (saved as a PNG under LocalState\attachments) and
    /// its visible text. Null when the page isn't loaded; either part is null when it couldn't be read.
    /// </summary>
    public async Task<WidgetScreen?> ScreenAsync()
    {
        if (_web.CoreWebView2 is not { } core || !_navigated) return null;
        string? image = null, text = null;
        try
        {
            var folder = Path.Combine(Paths.LocalState, "attachments", "screens");
            Directory.CreateDirectory(folder);
            image = Path.Combine(folder, $"{Id}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
            using (var file = File.Create(image))
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file.AsRandomAccessStream());
        }
        catch (Exception ex)
        {
            Log.Write($"widget {Id}: screenshot: {ex.Message}");
            image = null;
        }
        try
        {
            var json = await core.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
            text = JsonSerializer.Deserialize<string>(json);
        }
        catch (Exception ex) { Log.Write($"widget {Id}: page text: {ex.Message}"); }
        return new WidgetScreen(image, text);
    }

    public void Post(string json)
    {
        if (_web.CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsString(json); }
        catch (Exception ex) { Log.Write($"widget {Id}: post: {ex.Message}"); }
    }

    /// <summary>
    /// Loads the page again with its files fresh from disk. A plain navigate reused the cached scripts and styles, so
    /// a widget whose files changed (edited, reinstalled from the gallery) kept showing its old version.
    /// </summary>
    public void Reload()
    {
        _stopped.Visibility = Visibility.Collapsed;
        SetButtons([]);
        _ = ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        if (_web.CoreWebView2 is not { } core) return;
        try { await core.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}"); }
        catch (Exception ex)
        {
            Log.Write($"widget {Id}: reload: {ex.Message}");
            core.Navigate($"https://{Host}/index.html?r={Environment.TickCount64}");
        }
    }

    /// <summary>The page has an element in full screen (requestFullscreen): the window gives it the whole screen.</summary>
    public bool IsFullScreen { get; private set; }

    private void SetFullScreen(bool on)
    {
        if (IsFullScreen == on) return;
        IsFullScreen = on;
        WidgetHost.Instance.FullScreenChanged?.Invoke(this);
    }

    /// <summary>Its tab is being left: the page comes out of full screen.</summary>
    public async Task LeaveFullScreenAsync()
    {
        if (!IsFullScreen || _web.CoreWebView2 is not { } core) return;
        try { await core.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()"); }
        catch (Exception ex) { Log.Write($"widget {Id}: leave full screen: {ex.Message}"); }
        SetFullScreen(false);
    }

    // A page that takes the mouse (requestPointerLock: a first-person game) expects the pointer to vanish. The browser
    // hides it in its own process, but Crew's window draws the pointer over the page, so it stayed: Crew hides it too.
    private const string PointerMessage = "crew-pointer:";
    private const string PointerScript = """
        if (window === window.top && window.chrome && window.chrome.webview)
          document.addEventListener('pointerlockchange', () => window.chrome.webview.postMessage('crew-pointer:' + (document.pointerLockElement ? 1 : 0)));
        """;
    private bool _holdsPointer;

    private void HoldPointer(bool on)
    {
        if (_holdsPointer == on) return;
        _holdsPointer = on;
        ShowCursor(!on); // Windows counts these: each hide is matched by one show
    }

    /// <summary>The page is going away (reloaded, closed, crashed): the pointer and the window come back.</summary>
    private void LetGo()
    {
        HoldPointer(false);
        SetFullScreen(false);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int ShowCursor([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool show);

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
        _shutdown = true; // a load still under way stops at its next step
        LetGo();
        WidgetHost.Instance.Unregister(this);
        if (_web.CoreWebView2 is null && clearData && !_navigated)
        {
            // Never loaded (paused): its storage is still in the shared profile, so open a browser just to clear it.
            try { await _web.EnsureCoreWebView2Async(await WidgetHost.Instance.EnvironmentAsync()); }
            catch (Exception ex) { Log.Write($"widget {Id}: clear data: {ex.Message}"); }
        }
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
