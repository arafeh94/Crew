using System.Text;
using Crew.App.Services;
using Crew.Core.Api;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Crew.App.Views;

/// <summary>
/// current_tab (Crew's tools for agents): the tab the user has open in the tab area, above the bottom panel, and what
/// it shows. When that is a terminal (the agent's own, most likely), it is the tab shown before it.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Each Diff tab's page, to read what it compares.</summary>
    private readonly Dictionary<TabViewItem, DiffPage> _diffPages = [];

    private const int TabTextMax = 60_000, TerminalLines = 400;

    /// <summary>The selected tab's title, for crew.log (what was on screen when layout stopped).</summary>
    public string TabOnScreen => _tabs.SelectedItem is not TabViewItem tab || ReferenceEquals(tab, _home) ? "Home" : TabText(tab);

    public async Task<CrewTab> CurrentTabAsync(CancellationToken ct)
    {
        var tab = _tabs.SelectedItem as TabViewItem ?? _home;
        if (_terminals.ContainsKey(tab)
            && _tabHistory.LastOrDefault(t => !_terminals.ContainsKey(t) && _tabs.TabItems.Contains(t) && !_docked.ContainsKey(t)) is { } before)
            tab = before;
        const string place = "main";
        var title = ReferenceEquals(tab, _home) ? "Crew" : TabText(tab);
        if (ReferenceEquals(tab, _settingsTab)) return new CrewTab("settings", "Settings", place);

        if (_terminals.TryGetValue(tab, out var term))
        {
            var screen = await term.View.ScreenAsync(TerminalLines) ?? term.Session.Tail(TabTextMax);
            var (text, cut) = Cap(screen);
            return new CrewTab("terminal", title, place, Text: text, Cut: cut, Details: new { running = term.Session.Running, exit_code = term.Session.ExitCode });
        }
        if (tab.Tag is string key && _issuePages.ContainsKey(key)) return new CrewTab("issue", title, place, IssueKey: key);
        if (BrowserOf(tab) is { Core: { } web } browser)
        {
            var (text, cut) = Cap(await PageTextAsync(browser.Web));
            return new CrewTab("browser", title, place, Text: text, Cut: cut,
                Details: new { url = web.Source, title = web.DocumentTitle, errors = browser.Log.Errors, hint = "Act on it with the browser tool." });
        }
        if (_diffPages.TryGetValue(tab, out var diff))
        {
            var (text, cut, details) = await diff.ContentAsync(TabTextMax);
            return new CrewTab("diff", title, place, Text: text, Cut: cut, Details: details);
        }
        var kind = ReferenceEquals(tab, _home) ? "board" : _widgetPages.ContainsKey(tab) ? "widget" : "page";
        if (!_tabPages.TryGetValue(tab, out var page)) return new CrewTab(kind, title, place);
        var (pageText, pageCut) = Cap(await PageTextAsync(page));
        return new CrewTab(kind, title, place, Text: pageText, Cut: pageCut);
    }

    private static (string Text, bool Cut) Cap(string text) =>
        text.Length <= TabTextMax ? (text, false) : (text[..TabTextMax], true);

    /// <summary>
    /// The page's text as it reads: its text blocks, rich text and boxes (never password boxes), line by line, and
    /// the text of any web page in it (widgets, Discord). Hidden parts are left out; repeated lines are kept once.
    /// </summary>
    private static async Task<string> PageTextAsync(UIElement page)
    {
        var parts = new List<object>(); // strings, and web views to read after the walk
        void Walk(DependencyObject d, bool root)
        {
            if (!root && d is UIElement { Visibility: Visibility.Collapsed }) return;
            switch (d)
            {
                case PasswordBox:
                    return;
                case TextBlock tb:
                    parts.Add(tb.Text);
                    return;
                case RichTextBlock rich:
                    var b = new StringBuilder();
                    foreach (var p in rich.Blocks.OfType<Paragraph>()) { Inlines(p.Inlines, b); b.AppendLine(); }
                    parts.Add(b.ToString());
                    return;
                case TextBox box:
                    parts.Add(box.Text);
                    return;
                case WebView2 web:
                    parts.Add(web);
                    return;
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i), false);
        }
        Walk(page, true);

        var lines = new List<string>();
        foreach (var part in parts)
        {
            var text = part as string ?? await WebTextAsync((WebView2)part);
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r', ' ', '\t');
                if (line.Length > 0 && (lines.Count == 0 || lines[^1] != line)) lines.Add(line);
            }
            if (lines.Sum(l => l.Length + 1) > TabTextMax) break;
        }
        return string.Join("\n", lines);
    }

    private static void Inlines(InlineCollection inlines, StringBuilder b)
    {
        foreach (var inline in inlines)
            switch (inline)
            {
                case Run r: b.Append(r.Text); break;
                case LineBreak: b.AppendLine(); break;
                case Span s: Inlines(s.Inlines, b); break;
            }
    }

    private static async Task<string> WebTextAsync(WebView2 web)
    {
        if (web.CoreWebView2 is not { } core) return "";
        try
        {
            var json = await core.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
            return System.Text.Json.JsonSerializer.Deserialize<string>(json) ?? "";
        }
        catch (Exception ex)
        {
            Log.Write("current tab: page text: " + ex.Message);
            return "";
        }
    }
}
