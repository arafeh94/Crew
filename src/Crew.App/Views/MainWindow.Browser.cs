using Crew.Core.Browser;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>Crew's Browser tab: one, kept while Crew runs (its page and log stay when the tab is closed and comes back).</summary>
public sealed partial class MainWindow
{
    private TabViewItem? _browserTab;
    private BrowserPage? _browser;

    /// <summary>Opens the Browser tab (at <paramref name="url"/> when given) or switches to it.</summary>
    public BrowserPage OpenBrowserTab(string? url = null, bool select = true)
    {
        if (_browserTab is null || !_tabs.TabItems.Contains(_browserTab))
        {
            var fresh = _browser is null;
            _browser ??= new BrowserPage(url);
            if (!fresh && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(_browser.Root) is Panel old) old.Children.Remove(_browser.Root);
            var title = TabTitle("Browser");
            _browser.TitleChanged += t => title.Text = string.IsNullOrWhiteSpace(t) ? "Browser" : t;
            _browserTab = new TabViewItem
            {
                Header = title,
                IconSource = new FontIconSource { Glyph = "\uE774" },
                Content = Page(_browser.Root),
            };
            _tabs.TabItems.Add(_browserTab);
            if (!fresh && url is { Length: > 0 }) _browser.Go(url);
        }
        else if (url is { Length: > 0 }) _browser!.Go(url);
        if (select) _tabs.SelectedItem = _browserTab;
        return _browser!;
    }

    /// <summary>
    /// An agent's action in the browser (the MCP tool "browser"). Actions that act on the page as a person would bring
    /// the tab to the front, so the developer sees them; reading the console, network or cookies doesn't.
    /// </summary>
    public Task<BrowserReply> BrowserAsync(BrowserCall call, CancellationToken ct)
    {
        var shows = call.Action is "open" or "navigate" or "goto" or "click" or "type" or "press" or "scroll" or "hover" or "screenshot" or "back" or "forward" or "reload";
        var page = _browser is not null && !shows ? _browser
            : OpenBrowserTab(select: shows || _browserTab is null || !_tabs.TabItems.Contains(_browserTab));
        return BrowserControl.RunAsync(page, call, ct);
    }

    /// <summary>The Browser tab's page, when it's the tab (for current_tab).</summary>
    private BrowserPage? BrowserOf(TabViewItem tab) => ReferenceEquals(tab, _browserTab) ? _browser : null;
}
