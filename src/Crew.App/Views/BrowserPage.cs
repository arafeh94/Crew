using Crew.App.Services;
using Crew.Core.Browser;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Crew's browser: a real Chromium (WebView2) in a tab, with back, forward, reload, an address box and DevTools. Its
/// profile is its own folder (LocalState\Browser), kept between runs like a browser's: cookies, local storage,
/// IndexedDB, service workers, sign-ins. Agents drive it through the DevTools protocol (the MCP tool "browser",
/// <see cref="BrowserControl"/>); the page's console and network go into <see cref="Log"/> for them as they happen.
/// </summary>
public sealed class BrowserPage
{
    private readonly WebView2 _web = new();
    private readonly Grid _root = new();
    private readonly TextBox _address = new();
    private readonly Button _back, _forward, _reload, _console, _devtools;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<bool>? _navigating;

    /// <summary>The DevTools events kept in <see cref="Log"/>.</summary>
    private static readonly string[] Events =
    [
        "Runtime.consoleAPICalled", "Runtime.exceptionThrown", "Log.entryAdded",
        "Network.requestWillBeSent", "Network.responseReceived", "Network.loadingFinished", "Network.loadingFailed",
    ];

    public UIElement Root => _root;
    public WebView2 Web => _web;
    public BrowserLog Log { get; } = new();
    public Task Ready => _ready.Task;
    public CoreWebView2? Core => _web.CoreWebView2;

    /// <summary>The page's title changed (for the tab's header).</summary>
    public event Action<string>? TitleChanged;

    /// <summary>The page's folder: its profile, and the screenshots agents take.</summary>
    public static string Folder => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "Browser");

    public BrowserPage(string? start)
    {
        _back = ToolButton("\uE72B", "Back");
        _forward = ToolButton("\uE72A", "Forward");
        _reload = ToolButton("\uE72C", "Reload");
        _console = ToolButton("\uE756", "Console");
        _devtools = ToolButton("\uEC7A", "DevTools");
        _back.Click += (_, _) => { if (Core?.CanGoBack == true) Core.GoBack(); };
        _forward.Click += (_, _) => { if (Core?.CanGoForward == true) Core.GoForward(); };
        _reload.Click += (_, _) => Core?.Reload();
        _devtools.Click += (_, _) => Core?.OpenDevToolsWindow();
        _console.Click += (_, _) => Core?.OpenDevToolsWindow(); // DevTools opens where it was last: the console for most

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

        var bar = new Grid { Padding = new Thickness(8, 6, 8, 6), ColumnSpacing = 4, Background = Theme.B(Theme.Current.Page) };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        UIElement[] items = [_back, _forward, _reload, _address, _console, _devtools];
        for (var i = 0; i < items.Length; i++) { Grid.SetColumn((FrameworkElement)items[i], i); bar.Children.Add(items[i]); }
        Hint(_console, "Console errors");

        _web.DefaultBackgroundColor = Theme.Parse(Theme.Current.Page);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(bar);
        var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = Theme.B(Theme.Current.Border) };
        _root.Children.Add(line);
        Grid.SetRow(_web, 1);
        _root.Children.Add(_web);
        Log.Changed += () => _root.DispatcherQueue.TryEnqueue(ShowErrors);
        Paint();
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

    private async Task StartAsync(string? start)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var env = await CoreWebView2Environment.CreateWithOptionsAsync("", Path.Combine(Folder, "Profile"), new CoreWebView2EnvironmentOptions());
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = true;
            core.Settings.IsPasswordAutosaveEnabled = true;
            core.Settings.IsGeneralAutofillEnabled = true;
            foreach (var name in Events)
            {
                var ev = name;
                core.GetDevToolsProtocolEventReceiver(ev).DevToolsProtocolEventReceived += (_, e) => Log.Take(ev, e.ParameterObjectAsJson);
            }
            foreach (var domain in new[] { "Runtime.enable", "Log.enable", "Network.enable", "Page.enable" })
                await core.CallDevToolsProtocolMethodAsync(domain, "{}");
            core.SourceChanged += (_, _) => { if (_address.FocusState == FocusState.Unfocused) _address.Text = core.Source; Paint(); };
            core.HistoryChanged += (_, _) => Paint();
            core.DocumentTitleChanged += (_, _) => TitleChanged?.Invoke(core.DocumentTitle);
            core.NavigationStarting += (_, e) => { if (e.IsRedirected) return; Log.Navigated(e.Uri); };
            core.NavigationCompleted += (_, e) =>
            {
                Paint();
                _navigating?.TrySetResult(e.IsSuccess);
            };
            // A link that opens a window (target=_blank, window.open) opens here: one page an agent can follow.
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                core.Navigate(e.Uri);
            };
            core.PermissionRequested += (_, e) =>
            {
                // A page asking for the clipboard or notifications gets them; the microphone, camera and place are asked as usual.
                if (e.PermissionKind is CoreWebView2PermissionKind.ClipboardRead or CoreWebView2PermissionKind.Notifications) e.State = CoreWebView2PermissionState.Allow;
            };
            _ready.TrySetResult();
            Go(string.IsNullOrWhiteSpace(start) ? "about:blank" : start);
        }
        catch (Exception ex)
        {
            Services.Log.Error("browser start", ex);
            _ready.TrySetException(ex);
        }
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
}
