using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// Pinned tabs, as in browsers: right-click a tab → Pin tab. A pinned tab is only its icon, has no ✕, and sits first in
/// the strip, before Crew (with the pinned widgets). Crew reopens them at start, in the same order. Crew and Settings
/// can't be pinned; widgets pin through the launcher or their own menu, which this follows.
/// </summary>
public sealed partial class MainWindow
{
    private readonly HashSet<TabViewItem> _pinnedTabs = [];
    /// <summary>A pinned tab's title, kept for when it is unpinned (an issue's title can arrive meanwhile).</summary>
    private readonly Dictionary<TabViewItem, object?> _pinnedHeaders = [];
    /// <summary>True while a tab is taken out of the strip and put back elsewhere: its page must stay.</summary>
    private bool _moving;
    /// <summary>The Discord tab's channel, to reopen it pinned.</summary>
    private Uri? _discordUrl;

    /// <summary>How a pinned tab is saved: "issue:KEY", "diff:KEY", "reports", "notifications", "discord:URL"; null if it can't be pinned.</summary>
    private string? PinId(TabViewItem t)
    {
        if (ReferenceEquals(t, _home) || ReferenceEquals(t, _settingsTab) || ReferenceEquals(t, _inboxTab) || _widgetPages.ContainsKey(t)) return null;
        if (ReferenceEquals(t, _reportsTab)) return "reports";
        if (ReferenceEquals(t, _notificationsTab)) return "notifications";
        if (ReferenceEquals(t, _discordTab)) return _discordUrl is { } u ? "discord:" + u : null;
        if (t.Tag is not string tag) return null;
        if (tag.StartsWith("diff:", StringComparison.Ordinal)) return tag;
        return tag.Contains(':') ? null : "issue:" + tag;
    }

    /// <summary>
    /// Right-click a tab: Pin tab / Unpin tab (tabs that can be pinned), Move to bottom panel (any but Crew, Inbox and
    /// Settings). Widget tabs have their own menu, which gets Move to bottom panel where they're made.
    /// </summary>
    private void AddTabMenu(TabViewItem t)
    {
        if (t.ContextFlyout is not null || ReferenceEquals(t, _home) || ReferenceEquals(t, _inboxTab) || ReferenceEquals(t, _settingsTab)) return;
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (PinId(t) is not null)
            {
                var pinned = _pinnedTabs.Contains(t);
                var pin = new MenuFlyoutItem { Text = pinned ? "Unpin tab" : "Pin tab", Icon = new FontIcon { Glyph = pinned ? "\uE77A" : "\uE718" } };
                pin.Click += (_, _) => PinTab(t, !pinned);
                menu.Items.Add(pin);
            }
            AddDockItem(menu, t);
        };
        t.ContextFlyout = menu;
    }

    /// <summary>Pins (icon only, no ✕, before Crew) or unpins (its title back, just after Crew) a tab, and saves the pins.</summary>
    private void PinTab(TabViewItem t, bool pin, bool save = true)
    {
        if (PinId(t) is null || pin == _pinnedTabs.Contains(t)) return;
        var selected = ReferenceEquals(_tabs.SelectedItem, t);
        if (pin)
        {
            _pinnedTabs.Add(t);
            _pinnedHeaders[t] = t.Header;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(t, (t.Header as TextBlock)?.Text ?? "Pinned tab");
            t.Header = null;
            t.IsClosable = false;
        }
        else
        {
            _pinnedTabs.Remove(t);
            if (_pinnedHeaders.Remove(t, out var header)) t.Header = header;
            t.IsClosable = true;
        }
        if (_tabs.TabItems.Contains(t)) MoveTab(t, () => pin ? PinnedEnd() : PinnedEnd() + 1);
        if (selected) _tabs.SelectedItem = t;
        if (save) SavePins();
    }

    /// <summary>A tab's new title (an issue's summary arrives): kept aside while the tab is pinned (icon only).</summary>
    private void SetTabTitle(TabViewItem t, object header)
    {
        if (_pinnedTabs.Contains(t))
        {
            _pinnedHeaders[t] = header;
            if (header is TextBlock tb) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(t, tb.Text);
        }
        else t.Header = header;
    }

    /// <summary>Takes a tab out of the strip and puts it back at <paramref name="at"/> (worked out once it is out), keeping its page.</summary>
    private void MoveTab(TabViewItem t, Func<int> at)
    {
        _moving = true;
        try
        {
            _tabs.TabItems.Remove(t);
            _tabs.TabItems.Insert(Math.Clamp(at(), 0, _tabs.TabItems.Count), t);
        }
        finally { _moving = false; }
        SyncPages();
    }

    /// <summary>Saves the pinned tabs in strip order (Settings keeps them; Crew reopens them at start).</summary>
    private void SavePins()
    {
        // Still reopening the pins at start: saving now would keep only those reopened so far. Saved once at the end.
        if (_restoringPins) { _pinsChangedWhileRestoring = true; return; }
        var ids = _tabs.TabItems.OfType<TabViewItem>().Where(_pinnedTabs.Contains).Select(PinId).OfType<string>().ToList();
        void Remember(Crew.Core.Settings.CrewSettings s) => s.PinnedTabs = ids;
        Remember(_host.Settings);
        var onDisk = _host.SettingsStore.Load();
        Remember(onDisk);
        _host.SettingsStore.Save(onDisk);
    }

    private bool _restoringPins, _pinsChangedWhileRestoring;

    /// <summary>At start: reopens the pinned tabs, in order, without leaving Crew's tab.</summary>
    private async Task RestorePinsAsync()
    {
        _restoringPins = true;
        try { await ReopenPinsAsync(); }
        finally
        {
            _restoringPins = false;
            // A pin or tab move made meanwhile is saved now, with every pin reopened.
            if (_pinsChangedWhileRestoring) { _pinsChangedWhileRestoring = false; SavePins(); }
        }
    }

    private async Task ReopenPinsAsync()
    {
        // A pinned tab goes in before the selected one, and TabView keeps the selected index rather than the tab, so
        // the selection would slide onto a pinned tab: put it back (Home, at start).
        void Keep(object? was)
        {
            if (was is not null && !ReferenceEquals(_tabs.SelectedItem, was) && _tabs.TabItems.Contains(was)) _tabs.SelectedItem = was;
        }
        foreach (var id in _host.Settings.PinnedTabs.ToList())
        {
            try
            {
                var was = _tabs.SelectedItem;
                TabViewItem? t = null;
                if (id == "reports") { OpenReportsTab(select: false); t = _reportsTab; }
                else if (id == "notifications") { OpenNotificationsTab(select: false); t = _notificationsTab; }
                else if (id.StartsWith("discord:", StringComparison.Ordinal)) { OpenDiscordTab(new Uri(id["discord:".Length..]), select: false); t = _discordTab; }
                else if (id.StartsWith("issue:", StringComparison.Ordinal))
                {
                    var key = id["issue:".Length..];
                    OpenIssueTab(key, select: false);
                    t = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(x => x.Tag as string == key);
                }
                else if (id.StartsWith("diff:", StringComparison.Ordinal))
                {
                    // The Diff tab compares the issue's branches: found again (no fetch, so start never waits on the network).
                    var key = id["diff:".Length..];
                    var facts = await _host.GitFactsAsync([key], CancellationToken.None, fetch: false);
                    if (facts?.GetValueOrDefault(key) is not { Branches.Count: > 0 } f) continue;
                    was = _tabs.SelectedItem; // picked meanwhile, maybe
                    OpenDiffTab(key, f.Branches, select: false);
                    t = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(x => x.Tag as string == id);
                }
                if (t is not null) PinTab(t, true, save: false);
                Keep(was);
            }
            catch (Exception ex) { Log.Write($"pins: couldn't reopen {id}: {ex.Message}"); }
        }
    }
}
