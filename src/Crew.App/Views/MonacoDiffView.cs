using System.Text.Json;
using Crew.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Crew.App.Views;

/// <summary>
/// The Diff tab's line view: Monaco's diff editor (the editor in VS Code) in a WebView2, served from the DiffView
/// folder at https://diff.crew/. Monaco draws only the lines on screen and knows every line's height, so a whole file
/// of any size scrolls smoothly, and text selects across lines as in IntelliJ. Crew sends the file, the review
/// threads, the theme and the toolbar's commands as web messages; the page answers with the change position, replies,
/// resolves, @ lookups and the keys Crew handles (see DiffView/src/main.js).
/// The browser closes a minute after the view leaves the screen (its tab closed, the side panel moved on, or another
/// tab picked) and comes back with the same file when it shows again.
/// </summary>
internal sealed class MonacoDiffView
{
    private const string Host = "diff.crew";
    private static readonly TimeSpan IdleClose = TimeSpan.FromMinutes(1);

    private readonly Grid _root = new();
    private readonly DispatcherQueueTimer _idle;
    private WebView2? _web;
    private bool _ready;

    // What the page shows, sent again to a new browser: the file, the threads since, whole file and text size.
    private string? _file;
    private string? _threads;
    private bool _whole;
    private double _font = DiffText.Px;

    public UIElement Root => _root;

    /// <summary>Monaco's changes: the one shown (−1: none yet) and how many there are.</summary>
    public event Action<int, int>? Position;
    /// <summary>Reply in a thread (its key, the text).</summary>
    public event Action<string, string>? Reply;
    /// <summary>Resolve a thread (its key).</summary>
    public event Action<string>? Resolve;
    /// <summary>@ typed in a reply: the thread's key, the letters after @, and the request number to answer with.</summary>
    public event Action<string, string, int>? Mention;
    /// <summary>Discuss in a thread: post the reply, then Claude answers (its key, the text).</summary>
    public event Action<string, string>? Discuss;
    /// <summary>
    /// Ctrl+hover or Ctrl+click on a name not defined in the file: the request number to answer with (<see cref="Definition"/>),
    /// the name, the side (left: the base's), the file it's in, and that file's import lines.
    /// </summary>
    public event Action<int, string, bool, string, string>? Define;
    /// <summary>Ctrl+click on a definition in another file of this diff: open it at this line (of the branch's version).</summary>
    public event Action<string, int>? OpenFile;
    /// <summary>The code size changed (in this diff or another one).</summary>
    public event Action? Resized;
    /// <summary>A key for Crew pressed in the diff: nextFile or prevFile.</summary>
    public event Action<string>? Key;
    /// <summary>The browser couldn't start (no WebView2 runtime): the reason.</summary>
    public event Action<string>? Broken;

    public MonacoDiffView()
    {
        _idle = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _idle.Interval = IdleClose;
        _idle.IsRepeating = false;
        _idle.Tick += (_, _) => { if (!_root.IsLoaded) Shut(); };
        _root.Loaded += (_, _) =>
        {
            _idle.Stop();
            DiffText.Changed -= TakeSize; // Loaded can come twice
            DiffText.Changed += TakeSize;
            TakeSize(); // it may have changed in another diff meanwhile
            if (_web is null) Start();
        };
        _root.Unloaded += (_, _) =>
        {
            if (_root.IsLoaded) return;
            DiffText.Changed -= TakeSize;
            _idle.Start();
        };
    }

    /// <summary>Shows a file side by side: the base's version on the left, the branch's on the right.</summary>
    public void Show(string path, string left, string right, string oldText, string newText, bool whole, IReadOnlyList<object> threads)
    {
        (_whole, _font, _threads) = (whole, DiffText.Px, null);
        _file = Json(new { type = "file", path, left, right, old = oldText, @new = newText, whole, fontSize = _font, threads });
        Post(_file);
    }

    /// <summary>The open file's threads changed: new and changed cards are drawn, the rest (and replies being typed) stay.</summary>
    public void SetThreads(IReadOnlyList<object> threads) => Post(_threads = Json(new { type = "threads", threads }));

    public void SetWhole(bool on)
    {
        _whole = on;
        Post(Json(new { type = "whole", on }));
    }

    /// <summary>The code size as it is now (<see cref="DiffText"/>), in place: the file isn't sent again.</summary>
    private void TakeSize()
    {
        if (_font == DiffText.Px) return;
        _font = DiffText.Px;
        Post(Json(new { type = "fontSize", px = _font }));
        Resized?.Invoke();
    }

    /// <summary>Next (+1) or previous (−1) change.</summary>
    public void Jump(int by) => Post(Json(new { type = "jump", by }));

    /// <summary>The people matching an @ in a reply.</summary>
    public void Mentions(string thread, int req, IReadOnlyList<string> list) => Post(Json(new { type = "mentions", thread, req, list }));

    /// <summary>A reply or resolve didn't go through: its buttons work again.</summary>
    public void Failed(string thread) => Post(Json(new { type = "failed", thread }));

    /// <summary>The answer to a <see cref="Define"/>: the file, line and text of the definition, or null (none found).</summary>
    public void Definition(int req, object? found) => Post(Json(new { type = "definition", req, found }));

    /// <summary>Puts the cursor on a line of the file just shown (and unfolds it), as Ctrl+click lands on a definition.</summary>
    public void Reveal(int line, bool left) => Post(Json(new { type = "reveal", line, left }));

    private static string Json(object o) => JsonSerializer.Serialize(o);

    private void Post(string json)
    {
        if (!_ready || _web?.CoreWebView2 is not { } core) return; // sent with the rest once the page is ready
        try { core.PostWebMessageAsJson(json); }
        catch (Exception ex) { Log.Write("diff view: post: " + ex.Message); }
    }

    private async void Start()
    {
        var web = _web = new WebView2 { DefaultBackgroundColor = Theme.Parse(Theme.Current.Card) };
        _ready = false;
        _root.Children.Insert(0, web);
        try
        {
            var env = await WidgetHost.Instance.EnvironmentAsync();
            await web.EnsureCoreWebView2Async(env);
            if (_web != web) { web.Close(); return; } // closed while starting
            var core = web.CoreWebView2;
            var s = core.Settings;
            s.AreDevToolsEnabled = false;
            s.AreDefaultContextMenusEnabled = false; // Monaco has its own (Copy, Find…)
            s.IsZoomControlEnabled = false; // Ctrl + wheel and Ctrl +/− size the code through Crew (DiffText)
            s.AreBrowserAcceleratorKeysEnabled = false; // no reload, print or the browser's find bar; copy still works
            s.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "DiffView"), CoreWebView2HostResourceAccessKind.Allow);
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.WebMessageReceived += (_, e) => Received(web, e.WebMessageAsJson);
            core.ProcessFailed += (_, e) =>
            {
                Log.Write($"diff view: browser {e.ProcessFailedKind}");
                if (_web == web && e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                {
                    Shut();
                    if (_root.IsLoaded) Start();
                }
            };
            core.Navigate($"https://{Host}/index.html");
        }
        catch (Exception ex)
        {
            Log.Write("diff view: couldn't start: " + ex.Message);
            Broken?.Invoke(ex.Message);
        }
    }

    /// <summary>Closes the browser; the view starts a new one when it shows again.</summary>
    private void Shut()
    {
        if (_web is not { } web) return;
        _web = null;
        _ready = false;
        _root.Children.Remove(web);
        try { web.Close(); }
        catch (Exception ex) { Log.Write("diff view: close: " + ex.Message); }
    }

    private void Received(WebView2 web, string json)
    {
        if (web != _web) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            string S(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            int I(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
            bool B(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            switch (S("type"))
            {
                case "ready":
                    _ready = true;
                    Post(ThemeMessage());
                    if (_file is not null)
                    {
                        Post(_file);
                        if (_threads is not null) Post(_threads);
                        Post(Json(new { type = "whole", on = _whole }));
                        Post(Json(new { type = "fontSize", px = _font }));
                    }
                    break;
                case "position": Position?.Invoke(I("at"), I("count")); break;
                case "reply": Reply?.Invoke(S("thread"), S("text")); break;
                case "resolve": Resolve?.Invoke(S("thread")); break;
                case "mention": Mention?.Invoke(S("thread"), S("partial"), I("req")); break;
                case "discuss": Discuss?.Invoke(S("thread"), S("text")); break;
                case "define": Define?.Invoke(I("req"), S("name"), B("left"), S("from"), S("imports")); break;
                case "openFile": OpenFile?.Invoke(S("path"), I("line")); break;
                case "key" when S("key") is "zoomIn" or "zoomOut": DiffText.By(S("key") == "zoomIn" ? +1 : -1); break;
                case "key": Key?.Invoke(S("key")); break;
            }
        }
        catch (Exception ex) { Log.Write("diff view: message: " + ex.Message); }
    }

    /// <summary>
    /// Crew's theme for the page: its surfaces, text and status colours, and the code colours (PyCharm's dark ones,
    /// see <see cref="Syntax"/>; IntelliJ Light's on a light theme, where the dark ones are too pale to read).
    /// </summary>
    private static string ThemeMessage()
    {
        var p = Theme.Current;
        object syntax = p.Dark
            ? new
            {
                plain = Syntax.Plain, keyword = Syntax.Keyword, str = Syntax.Str, number = Syntax.Number, comment = Syntax.Comment,
                function = Syntax.Function, builtin = Syntax.Builtin, self = Syntax.Self, decorator = Syntax.Decorator,
                constant = Syntax.Constant, tag = Syntax.Tag, kwarg = Syntax.Kwarg, doc = Syntax.Doc, dunder = Syntax.Dunder,
            }
            : new
            {
                plain = "#080808", keyword = "#0033B3", str = "#067D17", number = "#1750EB", comment = "#8C8C8C",
                function = "#00627A", builtin = "#000080", self = "#94558D", decorator = "#9E880D",
                constant = "#871094", tag = "#0033B3", kwarg = "#660099", doc = "#8C8C8C", dunder = "#B200B2",
            };
        return Json(new
        {
            type = "theme",
            theme = new
            {
                dark = p.Dark, page = p.Page, card = p.Card, card2 = p.Card2, border = p.Border,
                text1 = p.Text1, text2 = p.Text2, text3 = p.Text3,
                accent = p.Accent, accentHover = p.AccentHover, accentPressed = p.AccentPressed, accentText = p.AccentText, onAccent = p.OnAccent,
                success = p.Success, warning = p.Warning, critical = p.Critical, info = p.Info,
                syntax,
            },
        });
    }
}
