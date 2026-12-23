using System.Text.Json.Nodes;
using Crew.App.Services;
using Crew.Core.Browser;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// One page of Crew's browser: a real Chromium (WebView2) with back, forward, reload, an address box, Ask Claude and
/// DevTools. Every page shares one profile, its own folder (LocalState\Browser), kept between runs like a browser's:
/// cookies, local storage, IndexedDB, service workers, sign-ins. It shows in a Crew tab or in the Git tab's files (a
/// project's run): its <see cref="Host"/> says where. Agents drive it through the DevTools protocol (the MCP tool
/// "browser", <see cref="BrowserControl"/>); the page's console and network go into <see cref="Log"/> for them as they
/// happen. A page it opens (target=_blank, window.open) is a new page beside it and still that window to the page
/// (window.opener works). While an agent acts on it, the bar says so.
/// </summary>
public sealed class BrowserPage
{
    private readonly WebView2 _web = new();
    private readonly Grid _root = new();
    private readonly TextBox _address = new();
    private readonly Button _back, _forward, _reload, _ask, _console, _devtools;
    private readonly Border _driving, _line;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<bool>? _navigating;
    private TaskCompletionSource<BrowserDialog>? _dialogWait;
    private readonly CoreWebView2NewWindowRequestedEventArgs? _popupArgs;
    private readonly Windows.Foundation.Deferral? _popupDeferral;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _drivingTimer;
    private int _drivingCount;
    private bool _closed, _deferred;

    /// <summary>The DevTools events kept in <see cref="Log"/>.</summary>
    private static readonly string[] Events =
    [
        "Runtime.consoleAPICalled", "Runtime.exceptionThrown", "Log.entryAdded",
        "Network.requestWillBeSent", "Network.responseReceived", "Network.requestServedFromCache", "Network.loadingFinished", "Network.loadingFailed",
    ];

    /// <summary>The one environment (and so the one profile) every page shares; a popup must come from its opener's.</summary>
    private static Task<CoreWebView2Environment>? _environment;

    private static Task<CoreWebView2Environment> Environment()
    {
        return _environment ??= Make();
        static async Task<CoreWebView2Environment> Make()
        {
            Directory.CreateDirectory(Folder);
            return await CoreWebView2Environment.CreateWithOptionsAsync("", Path.Combine(Folder, "Profile"), new CoreWebView2EnvironmentOptions());
        }
    }

    public UIElement Root => _root;
    public WebView2 Web => _web;
    public BrowserLog Log { get; } = new();
    public Task Ready => _ready.Task;
    public CoreWebView2? Core => _closed ? null : _web.CoreWebView2;
    public bool Closed => _closed;

    /// <summary>The agent's name for it (t1, t2 …).</summary>
    public string Id { get; } = BrowserPages.NextId();

    /// <summary>The project folder it was opened for (a ▶ run), or null.</summary>
    public string? Project { get; }

    /// <summary>The address it started at (before its browser is up).</summary>
    public string? Start { get; }

    /// <summary>The page that opened it (a popup), by id.</summary>
    public string? Opener { get; }

    /// <summary>Where it shows; set by the host that places it.</summary>
    internal IBrowserHost? Host { get; set; }

    /// <summary>A JavaScript dialog waiting for an answer (alert, confirm, prompt), or null.</summary>
    public BrowserDialog? Dialog { get; private set; }

    /// <summary>The page's network routes (the agent's route action): Fetch pauses what they match while there's one.</summary>
    public BrowserRoutes Routes { get; } = new();

    /// <summary>What the page pretends to be (the agent's emulate action).</summary>
    public BrowserEmulation Emulation { get; } = new();

    /// <summary>Scripts run first in every new document (add_script): the agent's id → DevTools' identifier.</summary>
    public Dictionary<string, string> InitScripts { get; } = [];
    private int _nextScript;
    public string NextScriptId() => "s" + ++_nextScript;

    /// <summary>The page's title changed (for its tab's header).</summary>
    public event Action<string>? TitleChanged;

    /// <summary>A drag DevTools held (Input.dragIntercepted): its data, for the drop.</summary>
    internal TaskCompletionSource<string>? DragWait { get; set; }

    /// <summary>The page's folder: its profile, and the screenshots agents take.</summary>
    public static string Folder => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "Browser");

    public BrowserPage(string? start, string? project = null) : this(start, project, null, null, null) { }

    /// <summary>A page another one opened (NewWindowRequested, its deferral held): it becomes that window.</summary>
    private BrowserPage(string? start, string? project, BrowserPage? opener, CoreWebView2NewWindowRequestedEventArgs? popupArgs, Windows.Foundation.Deferral? deferral)
    {
        Start = start;
        Project = project;
        Opener = opener?.Id;
        _popupArgs = popupArgs;
        _popupDeferral = deferral;
        _back = ToolButton("\uE72B", "Back");
        _forward = ToolButton("\uE72A", "Forward");
        _reload = ToolButton("\uE72C", "Reload");
        _ask = ToolButton(ClaudeMark(14), "Ask Claude");
        _console = ToolButton("\uE756", "Console");
        _devtools = ToolButton("\uEC7A", "DevTools");
        _back.Click += (_, _) => { if (Core?.CanGoBack == true) Core.GoBack(); };
        _forward.Click += (_, _) => { if (Core?.CanGoForward == true) Core.GoForward(); };
        _reload.Click += (_, _) => Core?.Reload();
        _devtools.Click += (_, _) => Core?.OpenDevToolsWindow();
        _console.Click += (_, _) => Core?.OpenDevToolsWindow(); // DevTools opens where it was last: the console for most
        _ask.Click += (_, _) => AskClaude();
        Hint(_ask, "Ask Claude about this page");

        _address.PlaceholderText = "Address";
        _address.VerticalAlignment = VerticalAlignment.Center;
        _address.FontSize = 13;
        _address.Foreground = Theme.B(Theme.Current.Text1);
        _address.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Go(_address.Text);
            _web.Focus(FocusState.Programmatic);
        };
        _address.GotFocus += (_, _) => _address.SelectAll();

        // While an agent acts on the page: Claude's mark and name in the accent, and the bar's line in the accent.
        _driving = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 10, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Theme.Soft(Theme.Current.Accent),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    ClaudeMark(12, accent: true),
                    new TextBlock { Text = "Claude", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.B(Theme.Current.AccentText) },
                },
            },
        };
        Hint(_driving, "Claude is using this page");

        var bar = new Grid { Padding = new Thickness(8, 6, 8, 6), ColumnSpacing = 4, Background = Theme.B(Theme.Current.Page) };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto })
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        UIElement[] items = [_back, _forward, _reload, _address, _driving, _ask, _console, _devtools];
        for (var i = 0; i < items.Length; i++) { Grid.SetColumn((FrameworkElement)items[i], i); bar.Children.Add(items[i]); }
        Hint(_console, "Console errors");

        _web.DefaultBackgroundColor = Theme.Parse(Theme.Current.Page);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(bar);
        _line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = Theme.B(Theme.Current.Border) };
        _root.Children.Add(_line);
        Grid.SetRow(_web, 1);
        _root.Children.Add(_web);
        Log.Changed += () => _root.DispatcherQueue.TryEnqueue(ShowErrors);
        _web.GotFocus += (_, _) => BrowserPages.Use(this);
        Paint();
        BrowserPages.Add(this);
        _ = StartAsync(start);
    }

    private void Paint()
    {
        _back.IsEnabled = Core?.CanGoBack == true;
        _forward.IsEnabled = Core?.CanGoForward == true;
    }

    /// <summary>The console button tinted while the page has errors, its count in the hint.</summary>
    private void ShowErrors()
    {
        var n = Log.Errors;
        if (_console.Content is FontIcon icon) icon.Foreground = n > 0 ? Theme.B(Theme.Current.Critical) : Theme.B(Theme.Current.Text2);
        Hint(_console, n > 0 ? $"{n} error{(n == 1 ? "" : "s")}" : "Console errors");
    }

    /// <summary>An agent's action starts (on) or ends: the bar shows Claude at work until a few seconds after the last one ends.</summary>
    public void Driving(bool on)
    {
        _drivingCount = Math.Max(0, _drivingCount + (on ? 1 : -1));
        if (_drivingTimer is null)
        {
            _drivingTimer = _root.DispatcherQueue.CreateTimer();
            _drivingTimer.Interval = TimeSpan.FromSeconds(4);
            _drivingTimer.IsRepeating = false;
            _drivingTimer.Tick += (_, _) =>
            {
                if (_drivingCount > 0) return;
                _driving.Visibility = Visibility.Collapsed;
                _line.Background = Theme.B(Theme.Current.Border);
            };
        }
        if (on)
        {
            _drivingTimer.Stop();
            _driving.Visibility = Visibility.Visible;
            _line.Background = Theme.B(Theme.Current.Accent);
        }
        else if (_drivingCount == 0) _drivingTimer.Start();
    }

    private async Task StartAsync(string? start)
    {
        try
        {
            var env = await Environment();
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            if (_popupArgs is { } popup)
            {
                // The opener's window.open gets this page: same session; window.opener and postMessage work.
                popup.NewWindow = core;
                popup.Handled = true;
                Undefer();
            }
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = true;
            core.Settings.IsPasswordAutosaveEnabled = true;
            core.Settings.IsGeneralAutofillEnabled = true;
            core.Settings.IsZoomControlEnabled = true;
            // Each receiver is kept as long as the page: one only subscribed to and dropped can be collected while
            // WebView2 still calls it, and that crashes the whole app (an access violation in its window's messages).
            void On(string ev, Action<string> run)
            {
                var receiver = core.GetDevToolsProtocolEventReceiver(ev);
                _receivers.Add(receiver);
                receiver.DevToolsProtocolEventReceived += (_, e) => Guard(ev, () => run(e.ParameterObjectAsJson));
            }
            foreach (var name in Events)
            {
                var ev = name;
                On(ev, json => Log.Take(ev, json));
            }
            On("Page.javascriptDialogOpening", DialogOpened);
            On("Page.javascriptDialogClosed", _ => Dialog = null);
            On("Fetch.requestPaused", json => _ = RouteAsync(json));
            On("Input.dragIntercepted", json => DragWait?.TrySetResult(JsonNode.Parse(json)?["data"]?.ToJsonString() ?? "{}"));
            foreach (var domain in new[] { "Runtime.enable", "Log.enable", "Network.enable", "Page.enable" })
                await core.CallDevToolsProtocolMethodAsync(domain, "{}");
            core.SourceChanged += (_, _) => Guard("source", () => { if (_address.FocusState == FocusState.Unfocused) _address.Text = core.Source; Paint(); });
            core.HistoryChanged += (_, _) => Guard("history", Paint);
            core.DocumentTitleChanged += (_, _) => Guard("title", () => TitleChanged?.Invoke(core.DocumentTitle));
            core.NavigationStarting += (_, e) => Guard("navigation", () => { if (e.IsRedirected) return; Dialog = null; Log.Navigated(e.Uri); });
            core.NavigationCompleted += (_, e) => Guard("navigated", () =>
            {
                Paint();
                _navigating?.TrySetResult(e.IsSuccess);
            });
            // A link that opens a window (target=_blank, window.open) opens a page beside this one, in Crew.
            core.NewWindowRequested += (_, e) => Guard("new window", () =>
            {
                if (Host is not { } host)
                {
                    e.Handled = true;
                    core.Navigate(e.Uri);
                    return;
                }
                var page = new BrowserPage(e.Uri, Project, this, e, e.GetDeferral());
                host.Adopt(page, this);
                BrowserPages.Use(page);
            });
            core.WindowCloseRequested += (_, _) => Guard("close", () => Host?.Close(this));
            core.PermissionRequested += (_, e) => Guard("permission", () =>
            {
                // A page asking for the clipboard or notifications gets them, and for its place while an agent emulates one;
                // the microphone, camera and the real place are asked as usual.
                if (e.PermissionKind is CoreWebView2PermissionKind.ClipboardRead or CoreWebView2PermissionKind.Notifications
                    || (e.PermissionKind == CoreWebView2PermissionKind.Geolocation && Emulation.Geolocation is not null))
                    e.State = CoreWebView2PermissionState.Allow;
            });
            core.DownloadStarting += (_, e) => Guard("download", () => Downloading(e.DownloadOperation));
            core.ProcessFailed += (_, e) => Guard("process failed", () =>
            {
                Log.Note("error", $"The page's browser process failed ({e.ProcessFailedKind}): reload to start it again.");
                Services.Log.Write($"browser {Id}: process failed ({e.ProcessFailedKind}, {e.Reason})");
            });
            _ready.TrySetResult();
            if (_popupArgs is null) Go(string.IsNullOrWhiteSpace(start) ? "about:blank" : start);
        }
        catch (Exception ex)
        {
            Undefer();
            Services.Log.Error("browser start", ex);
            _ready.TrySetException(ex);
        }
    }

    /// <summary>The page's DevTools event receivers, kept while it lives (see StartAsync).</summary>
    private readonly List<CoreWebView2DevToolsProtocolEventReceiver> _receivers = [];

    /// <summary>
    /// Runs a WebView2 event's handler so nothing escapes it: an exception going back into WebView2 ends Crew at once
    /// (no handler of ours sees it). It's logged instead, by the event's name only (never a page's address or data).
    /// </summary>
    private void Guard(string what, Action run)
    {
        try { run(); }
        catch (Exception ex) { Services.Log.Write($"browser {Id}: {what} failed: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>The opener's window.open waits until this page is its window (or failed to be): once.</summary>
    private void Undefer()
    {
        if (_deferred || _popupDeferral is null) return;
        _deferred = true;
        _popupDeferral.Complete();
    }

    private void DialogOpened(string json)
    {
        var p = JsonNode.Parse(json);
        var d = new BrowserDialog(p?["type"]?.GetValue<string>() ?? "alert", p?["message"]?.GetValue<string>() ?? "", p?["defaultPrompt"]?.GetValue<string>(), DateTimeOffset.Now);
        Dialog = d;
        Log.Note("dialog", "The page opened a dialog: " + d.Describe());
        _dialogWait?.TrySetResult(d);
    }

    /// <summary>A dialog the page opens from now on (while an agent's action waits on the page).</summary>
    public Task<BrowserDialog> NextDialog() => (_dialogWait = new TaskCompletionSource<BrowserDialog>(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    /// <summary>A request Fetch paused for the routes: blocked, answered, or sent on; never left hanging.</summary>
    private async Task RouteAsync(string json)
    {
        if (Core is not { } core) return;
        var (method, args, route) = Routes.Answer(json);
        try
        {
            await core.CallDevToolsProtocolMethodAsync(method, args);
        }
        catch (Exception ex)
        {
            Services.Log.Write($"browser {Id}: route {route?.Id ?? "none"}: {ex.Message}");
            var id = JsonNode.Parse(json)?["requestId"]?.GetValue<string>();
            try { await core.CallDevToolsProtocolMethodAsync("Fetch.continueRequest", new JsonObject { ["requestId"] = id }.ToJsonString()); }
            catch (Exception) { } // the page went
        }
    }

    /// <summary>Fetch on while there are routes (pausing only what they match), off when the last one goes.</summary>
    public async Task ApplyRoutesAsync()
    {
        if (Core is not { } core) return;
        if (Routes.Count > 0) await core.CallDevToolsProtocolMethodAsync("Fetch.enable", Routes.EnableParams());
        else await core.CallDevToolsProtocolMethodAsync("Fetch.disable", "{}");
    }

    /// <summary>A download: where it goes (the computer's Downloads, as in Edge), kept for the agent; only its file name goes in crew.log.</summary>
    private void Downloading(CoreWebView2DownloadOperation op)
    {
        var at = DateTimeOffset.Now;
        BrowserDownload Now(string state) => new(op.ResultFilePath, op.Uri, state, op.BytesReceived, op.TotalBytesToReceive, at, Id,
            op.State == CoreWebView2DownloadState.Interrupted ? op.InterruptReason.ToString() : null);
        BrowserPages.Downloaded(Now("downloading"));
        Log.Note("info", "Download started: " + op.ResultFilePath);
        op.StateChanged += (_, _) => Guard("download state", () =>
        {
            var state = op.State switch { CoreWebView2DownloadState.Completed => "completed", CoreWebView2DownloadState.Interrupted => "interrupted", _ => "downloading" };
            BrowserPages.Downloaded(Now(state));
            if (state == "downloading") return;
            Log.Note(state == "completed" ? "info" : "error", $"Download {state}: {op.ResultFilePath}");
            Services.Log.Write($"browser {Id}: download {state}: {Path.GetFileName(op.ResultFilePath)}");
        });
        op.BytesReceivedChanged += (_, _) => Guard("download bytes", () => { if (op.State == CoreWebView2DownloadState.InProgress) BrowserPages.Downloaded(Now("downloading")); });
    }

    /// <summary>Ask Claude about the page: the Git tab's box gets it (not sent), with what's wrong on it.</summary>
    private void AskClaude()
    {
        if (Core is not { } core) return;
        var text = BrowserText.Ask(Id, core.Source, core.DocumentTitle, Log.Console(), Log.Requests());
        if (App.AskClaudeAbout(text, Project) is { } why) Toast(_root, why, error: true);
    }

    /// <summary>
    /// The address typed: http for localhost, an IP or a name with a port (a dev server), https for any other host, a
    /// search for words.
    /// </summary>
    public static string Address(string typed)
    {
        var t = typed.Trim();
        if (t.Length == 0) return "about:blank";
        if (System.Text.RegularExpressions.Regex.IsMatch(t, "^[a-z][a-z0-9+.-]*:", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            && !System.Text.RegularExpressions.Regex.IsMatch(t, @"^[^/:]+:\d+")) return t;
        if (t.Contains(' ') || (!t.Contains('.') && !t.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) && !t.Contains(':')))
            return "https://www.bing.com/search?q=" + Uri.EscapeDataString(t);
        var local = System.Text.RegularExpressions.Regex.IsMatch(t, @"^(localhost|127\.|\d+\.\d+\.\d+\.\d+|\[::1\]|[^/]+:\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return (local ? "http://" : "https://") + t;
    }

    /// <summary>Opens an address (typed as a person would: "localhost:5173", "example.com").</summary>
    public void Go(string typed)
    {
        var url = Address(typed);
        _address.Text = url == "about:blank" ? "" : url;
        try { Core?.Navigate(url); }
        catch (ArgumentException) { Toast(_root, "That isn't an address.", error: true); }
    }

    /// <summary>
    /// Opens an address and waits until it has loaded (or <paramref name="limit"/> passed): false when it failed to load.
    /// </summary>
    public async Task<bool?> GoAndWaitAsync(string typed, TimeSpan limit)
    {
        await Ready;
        var done = _navigating = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Go(typed);
        return await Task.WhenAny(done.Task, Task.Delay(limit)) == done.Task ? done.Task.Result : null;
    }

    /// <summary>Runs <paramref name="act"/> (back, forward, reload) and waits for the page it brings, up to <paramref name="limit"/>.</summary>
    public async Task<bool?> WaitAsync(Action act, TimeSpan limit)
    {
        await Ready;
        var done = _navigating = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        act();
        return await Task.WhenAny(done.Task, Task.Delay(limit)) == done.Task ? done.Task.Result : null;
    }

    /// <summary>The .browser file this page was opened from (its full path), or null.</summary>
    public string? FromFile { get; set; }

    /// <summary>The .browser file whose headers the page's requests get now (the last one launched here).</summary>
    private BrowserFile? _launched;

    /// <summary>The origins whose requests WebResourceRequested sees already (added once each).</summary>
    private readonly HashSet<string> _headerFilters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Opens a .browser file's link with what it sets: its cookies first, its local and session storage put in as the
    /// first document on its origin is created, and its headers on every request to its own origin and headerOrigins
    /// (never to the other sites the page loads from). Launching again (the file changed) uses the file as it is now.
    /// </summary>
    public async Task LaunchAsync(BrowserFile file)
    {
        await Ready;
        if (Core is not { } core) return;
        _launched = file;
        foreach (var origin in file.Headers.Count > 0 ? file.HeaderTargets : [])
        {
            if (!_headerFilters.Add(origin)) continue;
            if (_headerFilters.Count == 1) core.WebResourceRequested += (_, e) => Guard("launch headers", () =>
            {
                if (_launched is not { } f || !f.SendsHeadersTo(e.Request.Uri)) return;
                foreach (var (name, value) in f.Headers) e.Request.Headers.SetHeader(name, value);
            });
            core.AddWebResourceRequestedFilter(origin + "/*", CoreWebView2WebResourceContext.All);
        }
        var host = new Uri(file.Url).Host;
        foreach (var c in file.Cookies)
        {
            try
            {
                var cookie = core.CookieManager.CreateCookie(c.Name, c.Value, c.Domain ?? host, c.Path);
                cookie.IsHttpOnly = c.HttpOnly;
                cookie.IsSecure = c.Secure;
                if (c.Expires is { } at) cookie.Expires = at;
                core.CookieManager.AddOrUpdateCookie(cookie);
            }
            catch (ArgumentException) { Services.Log.Write($"browser {Id}: a .browser cookie was refused (its name or domain)"); }
        }
        if (file.StorageScript() is { } script)
        {
            var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            void Loaded(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs e)
            {
                if (sender.Source.StartsWith("about:", StringComparison.Ordinal)) return;
                sender.NavigationCompleted -= Loaded;
                Guard("launch storage", () => sender.RemoveScriptToExecuteOnDocumentCreated(id));
            }
            core.NavigationCompleted += Loaded;
        }
        Services.Log.Write($"browser {Id}: launched {Path.GetFileName(FromFile ?? "a .browser file")}{(file.Summary() is { Length: > 0 } sum ? " (" + sum + ")" : "")}");
        Go(file.Url);
    }

    /// <summary>
    /// Opens a folder of web pages as a site (▶ of plain pages): served at https://&lt;name&gt;.test/ from the folder as it
    /// is, so modules, fetch and relative links work as on a server, with no server to start.
    /// </summary>
    public async Task OpenFolderAsync(string folder, string page)
    {
        await Ready;
        if (Core is not { } core) return;
        var name = System.Text.RegularExpressions.Regex.Replace(Path.GetFileName(folder.TrimEnd('\\', '/')).ToLowerInvariant(), "[^a-z0-9-]+", "-").Trim('-');
        var host = (name.Length == 0 ? "site" : name) + ".test";
        core.SetVirtualHostNameToFolderMapping(host, folder, CoreWebView2HostResourceAccessKind.Allow);
        Go($"https://{host}/{page.TrimStart('/')}");
    }

    /// <summary>The page's address and title, as the agent is told them.</summary>
    public string Where => Core is { } c ? $"{c.Source}{(string.IsNullOrWhiteSpace(c.DocumentTitle) ? "" : " · " + c.DocumentTitle)}" : "(starting)";

    /// <summary>The page goes: its browser closes and it leaves the agent's tabs.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        BrowserPages.Remove(this);
        _drivingTimer?.Stop();
        _navigating?.TrySetResult(false);
        Undefer();
        try { _web.Close(); }
        catch (Exception ex) { Services.Log.Write($"browser {Id}: close: {ex.Message}"); }
    }
}
