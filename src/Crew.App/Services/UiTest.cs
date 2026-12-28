#if CREW_TEST
using System.Net;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Crew.App.Services;

/// <summary>
/// Only in the test copy (build\test-copy.ps1, "Crew Test"): its window is off the screen and never takes the focus,
/// and it's driven in code over http://127.0.0.1:4893, so a test needs neither the mouse nor the user's own Crew.
/// POST {"do": "press" | "menu" | "type" | "drag" (text: px) | "list" | "window" | "switcher" | "theme" | "terminal" | "agents", "name": regex, "nth": 0, "text": ""}.
/// </summary>
internal static class UiTest
{
    private static readonly string Address = $"http://127.0.0.1:{JointTest.Port}/";
    private static Window? _window;
    private static string _page = "";

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    private const int ExStyle = -20;
    private const nint NoActivate = 0x08000000;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);

    /// <summary>Puts Crew's main window off the screen, for good: it never fills the screen by itself, as Crew does when a terminal opens.</summary>
    public static void Hide(Window window)
    {
        if (window is not Views.MainWindow main || ReferenceEquals(_window, main)) return;
        _window = main;
        main.OpenMaximized = false;
        var at = window.AppWindow;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        SetWindowLongPtr(hwnd, ExStyle, GetWindowLongPtr(hwnd, ExStyle) | NoActivate); // Windows never gives it the keyboard
        at.IsShownInSwitchers = false;
        at.MoveAndResize(new Windows.Graphics.RectInt32(-12000, 0, 2400, 1500));
    }

    public static void Start(Window window)
    {
        Hide(window);
        window.AppWindow.Show(activateWindow: false);
        var listener = new HttpListener();
        listener.Prefixes.Add(Address);
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var c = await listener.GetContextAsync();
                string said;
                try
                {
                    using var r = new StreamReader(c.Request.InputStream);
                    var body = JsonDocument.Parse(await r.ReadToEndAsync()).RootElement.Clone();
                    var done = new TaskCompletionSource<string>();
                    App.RunOnUi(() => { try { done.TrySetResult(Do(body)); } catch (Exception ex) { done.TrySetResult("failed: " + ex); } });
                    said = await done.Task;
                }
                catch (Exception ex) { said = "failed: " + ex.Message; }
                var bytes = System.Text.Encoding.UTF8.GetBytes(said);
                await c.Response.OutputStream.WriteAsync(bytes);
                c.Response.Close();
            }
        });
    }

    private static string Text(JsonElement body, string name) => body.TryGetProperty(name, out var v) ? v.ToString() : "";

    private static string Do(JsonElement body)
    {
        var what = Text(body, "do");
        if (what == "window") return WinRT.Interop.WindowNative.GetWindowHandle(_window).ToString();
        if (what == "switcher") { ((Views.MainWindow)_window!).OpenSwitcher(); return "ok"; } // Ctrl+P
        if (what == "focus") // what has the keyboard; with a text, "find" is pressed as a terminal's page says it
        {
            if (Text(body, "text") == "find") Views.AskKey.PressFind();
            return Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(_window!.Content.XamlRoot) is FrameworkElement f ? $"{f.GetType().Name} | {NameOf(f)}" : "nothing";
        }
        if (what == "page") // runs the text in the widget on screen, as if the user had clicked; "said" gives what it answered
        {
            var web = All().OfType<WebView2>().First(w => w.ActualWidth > 0 && w.CoreWebView2 is not null && w.CoreWebView2.Source.Contains(".widget.crew"));
            _page = "waiting";
            _ = Ask(web);
            return "ok";
            async Task Ask(WebView2 w)
            {
                try
                {
                    await w.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}");
                    _page = await w.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression = Text(body, "text"), userGesture = true, awaitPromise = true, returnByValue = true }));
                }
                catch (Exception ex) { _page = "failed: " + ex.Message; }
            }
        }
        if (what == "cdp") // a DevTools command (its name in "text", its input in "args") for the page whose address has "name": keys and text for an editor, never the user's keyboard
        {
            var web = All().OfType<WebView2>().First(w => w.ActualWidth > 0 && w.CoreWebView2?.Source.Contains(Text(body, "name")) == true);
            _page = "waiting";
            _ = Call(web);
            return "ok";
            async Task Call(WebView2 w)
            {
                try { _page = await w.CoreWebView2.CallDevToolsProtocolMethodAsync(Text(body, "text"), Text(body, "args")); }
                catch (Exception ex) { _page = "failed: " + ex.Message; }
            }
        }
        if (what == "said") return _page;
        if (what == "cloak") { var yes = 1; return DwmSetWindowAttribute(WinRT.Interop.WindowNative.GetWindowHandle(_window), 13, ref yes, 4) + ""; } // invisible and out of the way, also in full screen
        if (what == "state") // the window's kind and size, and whether a widget on screen has the pointer hidden
        {
            var at0 = _window!.AppWindow;
            return $"{at0.Presenter.Kind} {(at0.Presenter as Microsoft.UI.Windowing.OverlappedPresenter)?.State} {at0.Position.X},{at0.Position.Y} {at0.Size.Width}x{at0.Size.Height} pointer {(All().OfType<Views.GameWebView>().Any(w => w.ActualWidth > 0 && w.PointerHidden) ? "hidden" : "shown")}";
        }
        if (what == "path") { Environment.SetEnvironmentVariable("PATH", Text(body, "text") + ";" + Environment.GetEnvironmentVariable("PATH")); return "ok"; } // a stand-in gh first
        if (what == "theme") { App.ApplyTheme(Text(body, "text")); return "ok"; } // a new window, as Settings does
        if (what == "agents") return UiTestAgents.Show(Text(body, "text")); // made-up ones: "working", "asks" or "none"
        if (what == "agent-step") return UiTestAgents.Step(Text(body, "text"));
        if (what == "relay") // setup's Relay step in a made-up state: "Working 1 0.6", "NoAi", "SigningIn", "Failed 0", "Ready"
        {
            var words = Text(body, "text").Split(' ');
            var stage = Enum.Parse<RelayStart.At>(words[0]);
            var problem = Text(body, "args");
            RelayStart.Shown!.Pretend(new(stage, (RelayStart.Part)int.Parse(words.ElementAtOrDefault(1) ?? "3"), double.Parse(words.ElementAtOrDefault(2) ?? "1", System.Globalization.CultureInfo.InvariantCulture), problem.Length > 0 ? problem : null),
                stage == RelayStart.At.Ready ? [new("Claude", new("claude", "x")), new("Codex", new("codex", "y"))] : []);
            return "ok";
        }
        if (what == "terminal") // the text's command in the bottom panel, unasked for (a phone's merge): the panel stays as it is
        {
            var id = Terminals.NewId();
            Views.MainWindow.OpenDocked(id, quiet: true);
            return Terminals.OpenProfile(new() { Name = Text(body, "name"), Command = Text(body, "text") }, id: id, show: false) ?? "ok " + id;
        }
        if (what == "size")
        {
            var wh = Text(body, "text").Split('x');
            _window!.AppWindow.Resize(new Windows.Graphics.SizeInt32(int.Parse(wh[0]), int.Parse(wh[1])));
            return "ok";
        }
        var name = new System.Text.RegularExpressions.Regex(Text(body, "name"));
        var found = All().Where(e => name.IsMatch(NameOf(e))).ToList();
        if (what == "list") return string.Join("\n", found.Select(e => $"{e.GetType().Name} | {NameOf(e)}{(e is Control { IsEnabled: false } ? " | off" : "")}"));
        if (what == "drag") found = found.Where(e => Views.ResizeGrip.Drags.TryGetValue(e, out _)).ToList();
        else if (what != "type") found = found.Where(e => what == "menu" ? e.ContextFlyout is not null : CanPress(e)).ToList();
        else found = found.Where(e => e is TextBox).ToList();
        var nth = body.TryGetProperty("nth", out var n) ? n.GetInt32() : 0;
        if (found.Count <= nth) return "failed: not found: " + name;
        var at = found[nth];
        switch (what)
        {
            case "menu": at.ContextFlyout.ShowAt(at); return "ok " + NameOf(at);
            case "drag": Views.ResizeGrip.Drags.TryGetValue(at, out var drag); drag!(double.Parse(Text(body, "text"))); return "ok " + NameOf(at);
            case "type": ((TextBox)at).Text = Text(body, "text"); return "ok " + NameOf(at);
            default: return Press(at) ? "ok " + NameOf(at) : "failed: can't press " + NameOf(at);
        }
    }

    private static bool CanPress(FrameworkElement e) => Views.WindowHelpers.Presses.TryGetValue(e, out _) || RowPeer(e) is not null || e is Control { IsEnabled: true } and not TextBox && PeerOf(e) is IInvokeProvider or IToggleProvider or ISelectionItemProvider;

    private static AutomationPeer? PeerOf(FrameworkElement e) => e is ListViewItem ? null : FrameworkElementAutomationPeer.CreatePeerForElement(e);

    /// <summary>A list's row, as its list presses it (a click on it).</summary>
    private static IInvokeProvider? RowPeer(FrameworkElement e)
    {
        if (e is not ListViewItem { IsEnabled: true } row || ItemsControl.ItemsControlFromItemContainer(row) is not ListViewBase list) return null;
        var index = list.IndexFromContainer(row);
        return (FrameworkElementAutomationPeer.CreatePeerForElement(list) as ItemsControlAutomationPeer)?.CreateItemAutomationPeer(list.Items[index])
            ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
    }

    private static bool Press(FrameworkElement e)
    {
        if (RowPeer(e) is { } picked) { picked.Invoke(); return true; }
        if (Views.WindowHelpers.Presses.TryGetValue(e, out var run)) { run(); return true; }
        switch (PeerOf(e))
        {
            case IInvokeProvider i: i.Invoke(); return true;
            case IToggleProvider t: t.Toggle(); return true;
            case ISelectionItemProvider s: s.Select(); return true;
            default: return false;
        }
    }

    private static string NameOf(FrameworkElement e)
    {
        var named = AutomationProperties.GetName(e);
        return named.Length > 0 ? named : e switch
        {
            TextBlock t => t.Text,
            MenuFlyoutItem m => m.Text,
            MenuFlyoutSubItem m => m.Text,
            TextBox t => t.PlaceholderText,
            ContentControl { Content: string s } => s,
            ContentControl { Content: Panel p } => string.Join(" ", Under(p).OfType<TextBlock>().Where(t => t.FontFamily.Source.IndexOf("Icons", StringComparison.Ordinal) < 0).Select(t => t.Text)),
            _ => "",
        };
    }

    /// <summary>What's on screen: open popups first, then the window.</summary>
    private static IEnumerable<FrameworkElement> All()
    {
        var root = _window!.Content.XamlRoot;
        foreach (var p in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
            if (p.Child is { } child) foreach (var e in Under(child)) yield return e;
        foreach (var e in Under(_window.Content)) yield return e;
    }

    private static IEnumerable<FrameworkElement> Under(DependencyObject at)
    {
        if (at is UIElement { Visibility: Visibility.Collapsed }) yield break;
        if (at is FrameworkElement f) yield return f;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            foreach (var e in Under(VisualTreeHelper.GetChild(at, i))) yield return e;
    }
}
#endif
