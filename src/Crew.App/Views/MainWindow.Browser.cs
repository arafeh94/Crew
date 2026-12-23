using Crew.Core.Browser;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// Crew's Browser tabs: a page of Crew's browser each (<see cref="BrowserPage"/>). A page opened from one (a popup,
/// target=_blank) is a tab beside it. Closing a tab closes its page, except the last one: it's kept while Crew runs (its
/// page, history and log stay for the agent, and the tab comes back with them). The agent's tool "browser" acts on any
/// page, here or in the Git tab's files (a project's run), by its id.
/// </summary>
public sealed partial class MainWindow : IBrowserHost
{
    private readonly Dictionary<TabViewItem, BrowserPage> _browserTabs = [];
    /// <summary>The last Browser tab's page, kept when its tab was closed.</summary>
    private BrowserPage? _browserKept;

    /// <summary>
    /// Opens a Browser tab (at <paramref name="url"/> when given) or switches to one: the one in front, else the last
    /// used. <paramref name="fresh"/>: always a new tab.
    /// </summary>
    public BrowserPage OpenBrowserTab(string? url = null, bool select = true, bool fresh = false)
    {
        var page = fresh ? null
            : _tabs.SelectedItem is TabViewItem on && _browserTabs.TryGetValue(on, out var shown) ? shown
            : BrowserPages.Front is { Host: MainWindow, Closed: false } front ? front
            : _browserTabs.Values.LastOrDefault() ?? _browserKept;
        if (page is null)
        {
            page = new BrowserPage(url);
            AddBrowserTab(page, null, select);
            BrowserPages.Use(page);
            return page;
        }
        if (TabOf(page) is null) AddBrowserTab(page, null, select); // the kept page: its tab back
        if (url is { Length: > 0 }) page.Go(url);
        if (select) _tabs.SelectedItem = TabOf(page);
        BrowserPages.Use(page);
        return page;
    }

    private TabViewItem? TabOf(BrowserPage page) => _browserTabs.FirstOrDefault(kv => kv.Value == page).Key;

    private void AddBrowserTab(BrowserPage page, BrowserPage? after, bool select)
    {
        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(page.Root) is Panel old) old.Children.Remove(page.Root);
        page.Host = this;
        if (_browserKept == page) _browserKept = null;
        var title = TabTitle(page.Core?.DocumentTitle is { Length: > 0 } t ? t : "Browser");
        page.TitleChanged += name => title.Text = string.IsNullOrWhiteSpace(name) ? "Browser" : name;
        var tab = new TabViewItem
        {
            Header = title,
            IconSource = new FontIconSource { Glyph = "\uE774" },
            Content = Page(page.Root),
        };
        _browserTabs[tab] = page;
        var at = after is not null && TabOf(after) is { } opener ? _tabs.TabItems.IndexOf(opener) + 1 : -1;
        if (at > 0) _tabs.TabItems.Insert(at, tab);
        else _tabs.TabItems.Add(tab);
        if (select) _tabs.SelectedItem = tab;
    }

    /// <summary>A Browser tab closes: its page goes, unless it's the last one (kept for when the tab comes back).</summary>
    private bool CloseBrowserTab(TabViewItem tab)
    {
        if (!_browserTabs.Remove(tab, out var page)) return true;
        if (_browserTabs.Count == 0 && _browserKept is null) _browserKept = page;
        else page.Close();
        return true;
    }

    string IBrowserHost.Place(BrowserPage page) => TabOf(page) is null ? "Browser tab, closed (switch_tab brings it back)" : "Browser tab";

    void IBrowserHost.Show(BrowserPage page)
    {
        if (TabOf(page) is { } tab) _tabs.SelectedItem = tab;
        else AddBrowserTab(page, null, select: true);
    }

    void IBrowserHost.Adopt(BrowserPage page, BrowserPage opener) => AddBrowserTab(page, opener, select: true);

    void IBrowserHost.Close(BrowserPage page)
    {
        if (TabOf(page) is { } tab)
        {
            _browserTabs.Remove(tab);
            _tabs.TabItems.Remove(tab);
        }
        if (_browserKept == page) _browserKept = null;
        page.Close();
    }

    /// <summary>The window goes: every page of the browser with it (the Git tab's too: it's this window's).</summary>
    private void DetachBrowser()
    {
        _browserTabs.Clear();
        _browserKept = null;
        BrowserPages.CloseAll();
    }

    /// <summary>
    /// An agent's action in the browser (the MCP tool "browser"): the tabs' own actions here, the rest on the page named
    /// (tab) or the one in front. Actions that act on the page as a person would bring its tab to the front, so the
    /// developer sees them; reading the console, network or cookies doesn't.
    /// </summary>
    public async Task<BrowserReply> BrowserAsync(BrowserCall call, CancellationToken ct)
    {
        switch (call.Action)
        {
            case "tabs": return new(BrowserText.Tabs(BrowserPages.Infos()));
            case "new_tab":
            {
                var page = OpenBrowserTab(select: true, fresh: true);
                if (call.Url is not { Length: > 0 } url) return new($"Opened a new tab, {page.Id}; actions go there now.");
                await page.Ready;
                await Task.Delay(100, ct); // about:blank first: its load isn't the one waited for
                var loaded = await BrowserControl.RunAsync(page, new BrowserCall("open") { Url = url }, ct);
                return loaded with { Text = loaded.Text + $"\nOpened a new tab, {page.Id}; actions go there now." };
            }
            case "switch_tab":
            {
                if (call.Tab is not { Length: > 0 } id || BrowserPages.Find(id) is not { } page) return new($"No tab {call.Tab}.\n{BrowserText.Tabs(BrowserPages.Infos())}");
                BrowserPages.Use(page);
                (page.Host ?? this).Show(page);
                return new($"{page.Id} is in front: {page.Where}");
            }
            case "close_tab":
            {
                var page = call.Tab is { Length: > 0 } id ? BrowserPages.Find(id) : BrowserPages.Front;
                if (page is null) return new($"No tab {call.Tab}.");
                ((IBrowserHost?)page.Host ?? this).Close(page);
                return new($"Closed {page.Id}.{(BrowserPages.Front is { } now ? $" {now.Id} is in front: {now.Where}" : " No tab is open now.")}");
            }
        }
        BrowserPage target;
        if (call.Tab is { Length: > 0 } named)
        {
            if (BrowserPages.Find(named) is not { } found) return new($"No tab {named}.\n{BrowserText.Tabs(BrowserPages.Infos())}");
            target = found;
        }
        else target = BrowserPages.Front is { Closed: false } front ? front : OpenBrowserTab(select: true);
        BrowserPages.Use(target);
        if (call.Shows) ((IBrowserHost?)target.Host ?? this).Show(target);
        return await BrowserControl.RunAsync(target, call, ct);
    }

    /// <summary>The Browser tab's page, when the tab is one (for current_tab).</summary>
    private BrowserPage? BrowserOf(TabViewItem tab) => _browserTabs.GetValueOrDefault(tab);
}
