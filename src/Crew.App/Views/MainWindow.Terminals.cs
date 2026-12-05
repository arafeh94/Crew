using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>Terminal tabs: one per run (<see cref="Terminals"/>), never closed by the program ending.</summary>
public sealed partial class MainWindow
{
    private readonly Dictionary<TabViewItem, (TerminalSession Session, TerminalView View, Action Changed)> _terminals = [];

    /// <summary>The session's Terminal tab, made if needed. Its icon: running, finished (check) or failed (exit code ≠ 0).</summary>
    public void OpenTerminalTab(TerminalSession session, bool select = true)
    {
        var tag = "term:" + session.Id;
        var item = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => t.Tag as string == tag);
        if (item is null)
        {
            var view = new TerminalView(session);
            item = new TabViewItem
            {
                Header = TabTitle(session.Title),
                Tag = tag,
                IconSource = TerminalIcon(session),
                Content = Opening(Page(view.Root)),
            };
            var tab = item;
            Action changed = () => App.RunOnUi(() => tab.IconSource = TerminalIcon(session));
            session.Changed += changed;
            _terminals[tab] = (session, view, changed);
            _tabs.TabItems.Add(tab);
        }
        if (select) _tabs.SelectedItem = item;
    }

    private static IconSource TerminalIcon(TerminalSession s) => new FontIconSource
    {
        Glyph = s.Running ? TerminalView.Glyph : s.ExitCode == 0 ? "" : "",
    };

    /// <summary>Before a tab closes: a running terminal asks first, since closing ends its program. True when it may close.</summary>
    private async Task<bool> CloseTerminalTabAsync(TabViewItem tab)
    {
        if (!_terminals.TryGetValue(tab, out var t)) return true;
        if (t.Session.Running && _tabs.XamlRoot is { } root
            && !await ConfirmAsync(root, $"End {t.Session.Title}?", "It is still running. Closing the tab ends it.", "End it", "Keep running"))
            return false;
        _terminals.Remove(tab);
        t.Session.Changed -= t.Changed;
        t.View.Shut();
        Terminals.Remove(t.Session);
        return true;
    }

    /// <summary>The window goes (a theme change makes a new one): the views stop, the sessions keep running for the next window.</summary>
    private void DetachTerminals()
    {
        foreach (var (_, t) in _terminals)
        {
            t.Session.Changed -= t.Changed;
            t.View.Shut();
        }
        _terminals.Clear();
    }

    /// <summary>A new window (theme change) shows the terminals that were open.</summary>
    private void RestoreTerminals()
    {
        foreach (var s in Terminals.All) OpenTerminalTab(s, select: false);
    }
}
