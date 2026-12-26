using System.Text.Json;
using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A Terminal tab's page: xterm.js (TerminalView folder, served at https://terminal.crew/) drawing a
/// <see cref="TerminalSession"/>, in Crew's palette. Typing, pasting and resizing go to the program; Ctrl+C copies a
/// selection; links open in the browser. When the program has ended, Run again starts it once more in the same tab.
/// </summary>
internal sealed class TerminalView
{
    public const string Glyph = ""; // CommandPrompt
    private const string Host = "terminal.crew";

    private readonly TerminalSession _session;
    private readonly Grid _root = new();
    private readonly Button _again = CrewButton("", "Run again");
    private WebView2? _web;
    private bool _ready;
    private readonly bool _bare;
    private readonly Action<string> _viewer;
    private readonly Action _changed;

    public UIElement Root => _root;

    /// <param name="bare">Beside others (<see cref="RunsView"/>): no Run again of its own, and it doesn't take the keyboard as it opens.</param>
    public TerminalView(TerminalSession session, bool bare = false)
    {
        (_session, _bare) = (session, bare);
        _root.Background = Theme.B(Theme.Current.Card);
        _again.HorizontalAlignment = HorizontalAlignment.Right;
        _again.VerticalAlignment = VerticalAlignment.Top;
        _again.Margin = new Thickness(0, 10, 22, 0);
        _again.Click += (_, _) =>
        {
            if (_session.Start() is { } why) Toast(_again, why, error: true);
        };
        _root.Children.Add(_again);
        _viewer = text => App.RunOnUi(() => Post(new { type = "output", data = text }));
        _changed = () => App.RunOnUi(ShowAgain);
        ShowAgain();
        _root.Loaded += (_, _) =>
        {
            _session.Changed += _changed;
            ShowAgain();
            if (_web is null) Start();
            else if (_ready && _web.CoreWebView2 is null) { Shut(); Start(); } // moved (bottom panel) and its browser went: drawn again from the kept output
            else if (!_bare) Post(new { type = "focus" });
        };
        _root.Unloaded += (_, _) => _session.Changed -= _changed;
    }

    private UIElement? _layer;

    /// <summary>
    /// Shows <paramref name="layer"/> over the terminal (a diff its agent opened), in place of one shown before. The
    /// program keeps running under it; closing the layer (<see cref="CloseLayer"/>) brings the terminal back.
    /// </summary>
    public void ShowLayer(UIElement layer)
    {
        if (_layer is not null) _root.Children.Remove(_layer);
        _layer = layer;
        Canvas.SetZIndex(layer, 10);
        _root.Children.Add(layer);
    }

    public void CloseLayer(UIElement layer)
    {
        if (!ReferenceEquals(_layer, layer)) return;
        _root.Children.Remove(layer);
        _layer = null;
        Post(new { type = "focus" });
        _web?.Focus(FocusState.Programmatic);
    }

    /// <summary>What the terminal shows (the screen and the scrollback above it, as text), from xterm.js; null before it is drawn.</summary>
    public async Task<string?> ScreenAsync(int lines)
    {
        if (!_ready || _web?.CoreWebView2 is not { } core) return null;
        try
        {
            var json = await core.ExecuteScriptAsync($"window.crewScreen ? window.crewScreen({lines}) : null");
            return JsonSerializer.Deserialize<string?>(json);
        }
        catch (Exception ex)
        {
            Log.Write("terminal view: screen: " + ex.Message);
            return null;
        }
    }

    private void ShowAgain() => _again.Visibility = _session.Running || _bare ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>The tab closed: stop drawing (the session itself is closed by its owner).</summary>
    public void Shut()
    {
        _session.Detach(_viewer);
        _session.Changed -= _changed;
        var web = _web;
        _web = null;
        _ready = false;
        if (web is null) return;
        _root.Children.Remove(web);
        web.Close();
    }

    private void Post(object message)
    {
        if (!_ready || _web?.CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (Exception ex) { Log.Write("terminal view: post: " + ex.Message); }
    }

    private async void Start()
    {
        var web = _web = new WebView2 { DefaultBackgroundColor = Theme.Parse(Theme.Current.Card) };
        _ready = false;
        _root.Children.Insert(0, web);
        try
        {
            await web.EnsureCoreWebView2Async(await WidgetHost.Instance.EnvironmentAsync());
            if (_web != web) { web.Close(); return; }
            var core = web.CoreWebView2;
            var s = core.Settings;
            s.AreDevToolsEnabled = false;
            s.AreDefaultContextMenusEnabled = false; // right-click copies or pastes, as in Windows Terminal
            s.IsZoomControlEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false; // F5, Ctrl+P, Ctrl+F… reach the program, not the browser
            s.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "TerminalView"), CoreWebView2HostResourceAccessKind.Allow);
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.WebMessageReceived += (_, e) => Received(web, e.WebMessageAsJson);
            await AskKey.WatchAsync(core, findFirst: true);
            core.ProcessFailed += (_, e) =>
            {
                Log.Write($"terminal view: browser {e.ProcessFailedKind}");
                if (_web != web || e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return;
                Shut();
                if (_root.IsLoaded) Start(); // drawn again from the kept output
            };
            core.Navigate($"https://{Host}/index.html");
        }
        catch (Exception ex)
        {
            Log.Write("terminal view: couldn't start: " + ex.Message);
            Toast(_root, $"Couldn't show the terminal: {ex.Message}. The Microsoft Edge WebView2 Runtime may be missing.", error: true);
        }
    }

    private void Received(WebView2 web, string json)
    {
        if (_web != web) return;
        JsonElement m;
        try { m = JsonDocument.Parse(json).RootElement; }
        catch (JsonException) { return; }
        string? Str(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        int Int(string name) => m.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;
        switch (Str("type"))
        {
            case "ready":
                _ready = true;
                Post(new { type = "theme", theme = XtermTheme() });
                Post(new { type = "reset" });
                if (Int("cols") > 1) _session.Resize(Int("cols"), Int("rows"));
                var kept = _session.Attach(_viewer);
                if (kept.Length > 0) Post(new { type = "output", data = kept });
                if (_bare) break;
                Post(new { type = "focus" });
                web.Focus(FocusState.Programmatic);
                break;
            case "input":
                if (Str("data") is { } data) _session.Write(data);
                break;
            case "resize":
                if (Int("cols") > 1 && Int("rows") > 1) _session.Resize(Int("cols"), Int("rows"));
                break;
            case "copy":
                if (Str("text") is { Length: > 0 } text)
                {
                    var package = new DataPackage();
                    package.SetText(text);
                    Clipboard.SetContent(package);
                }
                break;
            case AskKey.Message:
                AskKey.Press();
                break;
            case AskKey.FindMessage:
                AskKey.PressFind();
                break;
            case "paste":
                _ = PasteAsync();
                break;
            case "open":
                if (Uri.TryCreate(Str("url"), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    _ = WindowHelpers.OpenLinkAsync(uri); // in Crew's browser (a dev server's to its page); Ctrl+click the default one
                break;
        }
    }

    private async Task PasteAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text)) return;
            Post(new { type = "paste", text = await content.GetTextAsync() });
        }
        catch (Exception ex) { Log.Write("terminal view: paste: " + ex.Message); }
    }

    /// <summary>xterm.js's colours from Crew's palette: the page, its text, the accent, and the status colours as ANSI.</summary>
    private static object XtermTheme()
    {
        var p = Theme.Current;
        return new
        {
            background = p.Card,
            foreground = p.Text1,
            cursor = p.Accent,
            cursorAccent = p.Card,
            selectionBackground = p.Accent + "55",
            scrollbar = p.Border,
            black = p.Card2, brightBlack = p.Text3,
            red = p.Critical, brightRed = p.CriticalText,
            green = p.Success, brightGreen = p.SuccessText,
            yellow = p.Warning, brightYellow = p.WarningText,
            blue = p.Info, brightBlue = p.InfoText,
            magenta = p.Review, brightMagenta = p.ReviewText,
            cyan = Mix(p.Info, p.Success), brightCyan = Mix(p.InfoText, p.SuccessText),
            white = p.Text2, brightWhite = p.Text1,
        };
    }

    /// <summary>Halfway between two "#RRGGBB" colours (cyan from blue and green).</summary>
    private static string Mix(string a, string b)
    {
        var x = Theme.Parse(a);
        var y = Theme.Parse(b);
        return $"#{(x.R + y.R) / 2:X2}{(x.G + y.G) / 2:X2}{(x.B + y.B) / 2:X2}";
    }
}
