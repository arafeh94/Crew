using Crew.App.Services;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// Open tabs stay open: Crew keeps the tab area's tabs and the bottom panel's (in order, and the selected one) in
/// Settings, and opens them again at start (a reload, an update, a theme change), after the pinned ones. Terminals
/// don't come back (their programs end with Crew); Inbox and Settings open from their buttons. The Chats tab comes back
/// empty and reads nothing until it's shown (<see cref="AddChatsTab"/>).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>True until the start's reopening is done: what's open then isn't saved over what will be.</summary>
    private bool _restoringTabs = true;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _saveTabs;

    /// <summary>How an open tab is kept: its pin id, or compare:…, prdiff:…, pull_requests, widget:ID. Null: not kept.</summary>
    private string? TabId(TabViewItem t)
    {
        if (ReferenceEquals(t, _prTab)) return "pull_requests";
        if (ReferenceEquals(t, _chatsTab)) return ChatsTabId;
        if (_widgetPages.TryGetValue(t, out var widget)) return IsPinned(widget) || !widget.Saved ? null : WidgetTag + widget.Id;
        if (t.Tag is string tag && (tag.StartsWith("compare:", StringComparison.Ordinal) || tag.StartsWith("prdiff:", StringComparison.Ordinal))) return tag;
        return PinId(t);
    }

    /// <summary>Saves the open tabs once they've been still for a moment (a tab switch doesn't write Settings each time).</summary>
    private void SaveTabsSoon()
    {
        if (_restoringTabs) return;
        if (_saveTabs is null)
        {
            _saveTabs = DispatcherQueue.CreateTimer();
            _saveTabs.Interval = TimeSpan.FromSeconds(1.5);
            _saveTabs.IsRepeating = false;
            // A timer's exception ends Crew (WinUI fails fast, nothing in crew.log): a failed save is logged instead.
            _saveTabs.Tick += (_, _) =>
            {
                try { SaveTabs(); }
                catch (Exception ex) { Log.Error("tabs: saving", ex); }
            };
            Closed += (_, _) => _saveTabs.Stop();
        }
        _saveTabs.Stop();
        _saveTabs.Start();
    }

    private void SaveTabs()
    {
        var open = _tabs.TabItems.OfType<TabViewItem>().Where(t => !IsPinnedTab(t) && !_docked.ContainsKey(t)).Select(TabId).OfType<string>().ToList();
        var docked = _dock.TabItems.OfType<TabViewItem>().Select(p => p.Tag).OfType<TabViewItem>().Select(TabId).OfType<string>().ToList();
        var selected = _tabs.SelectedItem is TabViewItem s && !_pinnedTabs.Contains(s) ? TabId(s) : null;
        var now = _host.Settings;
        if (now.OpenTabs.SequenceEqual(open) && now.DockedTabs.SequenceEqual(docked) && now.SelectedTab == selected) return;
        void Remember(Crew.Core.Settings.CrewSettings x)
        {
            x.OpenTabs = open;
            x.DockedTabs = docked;
            x.SelectedTab = selected;
        }
        Remember(now);
        var onDisk = _host.SettingsStore.Load();
        Remember(onDisk);
        _host.SettingsStore.Save(onDisk);
    }

    /// <summary>At start, after the pins: the tabs that were open, those of the bottom panel back in it, then the selected one.</summary>
    private async Task RestoreTabsAsync()
    {
        try
        {
            var s = _host.Settings;
            var open = s.OpenTabs.ToList();
            var docked = s.DockedTabs.ToList();
            var selected = s.SelectedTab;
            foreach (var id in open)
                await ReopenAsync(id, "tabs");
            foreach (var id in docked)
                if (await ReopenAsync(id, "tabs") is { } t) DockTab(t, show: false);
            // Not the Chats tab: in front, it would read Teams at start. It waits, empty, for a click.
            if (selected is not null && selected != ChatsTabId && ReferenceEquals(_tabs.SelectedItem, _home)
                && _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => !_docked.ContainsKey(t) && TabId(t) == selected) is { } pick)
                _tabs.SelectedItem = pick;
            if (open.Count + docked.Count > 0) Log.Write($"tabs: reopened {open.Count} tab(s), {docked.Count} in the bottom panel");
        }
        catch (Exception ex) { Log.Error("tabs: reopening", ex); }
        finally
        {
            _restoringTabs = false;
            SaveTabsSoon(); // what was opened meanwhile, too
        }
    }
}
