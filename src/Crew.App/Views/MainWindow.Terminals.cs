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
        if (RunsView.SlotOf(session.Id) is { } slot)
        {
            OpenRunsTab(slot.Link, slot.Repo, session, select);
            return;
        }
        var tag = "term:" + session.Id;
        var item = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => t.Tag as string == tag);
        if (item is null)
        {
            var view = new TerminalView(session);
            item = new TabViewItem
            {
                Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { TabTitle(session.Title), FixButton(session) } },
                Tag = tag,
                IconSource = TerminalIcon(session),
                Content = Opening(Page(view.Root)),
            };
            var tab = item;
            Action changed = () => App.RunOnUi(() =>
            {
                tab.IconSource = TerminalIcon(session);
                ShowFix(session);
            });
            session.Changed += changed;
            _terminals[tab] = (session, view, changed);
            _tabs.TabItems.Add(tab);
            // Opened from the bottom panel, or there before the window was made again (theme change).
            if (DockedTerminals.Contains(session.Id)) DockTab(tab, show: select);
        }
        if (select) _tabs.SelectedItem = item;
        ShowPanelButtons();
    }

    /// <summary>A linked project's runs, side by side in one tab of the bottom panel.</summary>
    private readonly Dictionary<TabViewItem, RunsView> _runTabs = [];

    private void OpenRunsTab(string link, string repo, TerminalSession session, bool select)
    {
        var tag = "runs:" + link;
        var item = _runTabs.Keys.FirstOrDefault(t => t.Tag as string == tag);
        if (item is null)
        {
            var view = new RunsView(link, () => _gitPage);
            view.Add(session, repo);
            item = new TabViewItem
            {
                Header = TabTitle(view.Title),
                Tag = tag,
                IconSource = new FontIconSource { Glyph = TerminalView.Glyph },
                Content = Opening(Page(view.Root)),
            };
            var tab = item;
            view.TitleChanged += () => tab.Header = TabTitle(view.Title);
            _runTabs[tab] = view;
            _tabs.TabItems.Add(tab);
            DockTab(tab, show: select);
        }
        else _runTabs[item].Add(session, repo);
        ShowPanelButtons();
        if (!select) return;
        // In the panel straight away: picking it in the tab area first (it goes back from there) sometimes left Home picked.
        if (_docked.TryGetValue(item, out var proxy))
        {
            _dock.SelectedItem = proxy;
            HideDock(false);
        }
        else _tabs.SelectedItem = item;
    }

    /// <summary>Each terminal's Fix buttons: its tab's, and the bottom panel's copy of the tab.</summary>
    private readonly Dictionary<TerminalSession, List<Button>> _fixes = [];

    /// <summary>
    /// A failed run of Crew's (a run configuration, the tests): Fix beside its name, to Ask Claude's thread. Shown once
    /// it ends with an exit code other than 0; gone when it runs again.
    /// </summary>
    private Button FixButton(TerminalSession session)
    {
        var fix = CrewButton(ClaudeIcon(), "Fix");
        fix.Padding = new Thickness(8, 2, 8, 2);
        fix.MinHeight = 0;
        fix.VerticalAlignment = VerticalAlignment.Center;
        fix.Visibility = session.ShowsFix ? Visibility.Visible : Visibility.Collapsed;
        fix.Click += (_, _) => session.Fix?.Invoke();
        Hint(fix, "Ask Claude to fix it");
        if (!_fixes.TryGetValue(session, out var all)) _fixes[session] = all = [];
        all.Add(fix);
        return fix;
    }

    private void ShowFix(TerminalSession session)
    {
        foreach (var b in _fixes.GetValueOrDefault(session) ?? []) b.Visibility = session.ShowsFix ? Visibility.Visible : Visibility.Collapsed;
    }

    private static IconSource TerminalIcon(TerminalSession s) => new FontIconSource
    {
        Glyph = s.Running ? TerminalView.Glyph : s.ExitCode == 0 ? "" : "",
    };

    /// <summary>Before a tab closes: a terminal's program ends with it, without asking. True when it may close.</summary>
    private Task<bool> CloseTerminalTabAsync(TabViewItem tab)
    {
        if (_runTabs.Remove(tab, out var runs)) runs.Close();
        if (!_terminals.TryGetValue(tab, out var t)) return Task.FromResult(true);
        _terminals.Remove(tab);
        _fixes.Remove(t.Session);
        t.Session.Changed -= t.Changed;
        t.View.Shut();
        Terminals.Remove(t.Session);
        DockedTerminals.Remove(t.Session.Id);
        return Task.FromResult(true);
    }

    /// <summary>The window goes (a theme change makes a new one): the views stop, the sessions keep running for the next window.</summary>
    private void DetachTerminals()
    {
        foreach (var (_, t) in _terminals)
        {
            t.Session.Changed -= t.Changed;
            t.View.Shut();
        }
        foreach (var view in _runTabs.Values) view.Detach();
        _runTabs.Clear();
        _terminals.Clear();
        _fixes.Clear();
    }

    /// <summary>The ⌄ beside the tab bar's +: every terminal from Settings → Terminals (+ opens the default one).</summary>
    private Button _terminalMenu = null!;

    private void SetupTerminalMenu() => _terminalMenu = TerminalMenuButton(dock: false);

    /// <summary>The room a TabView keeps over its tabs and +: a button beside them needs it too, to sit on their line.</summary>
    private const double StripTop = 8;

    /// <summary>A ⌄ listing every terminal (the tab bar's, and the bottom panel's, which opens them there).</summary>
    private Button TerminalMenuButton(bool dock)
    {
        // A header's button (32, as the tab bar's +), as the bottom panel's – beside it.
        var button = TitleBarPanelButton.HeaderButton(new FontIcon { Glyph = "\uE70D", FontSize = 12 }, "Terminals");
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Margin = new Thickness(0, StripTop, 0, 0);
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var p in Terminals.Profiles(_host.Settings))
            {
                var profile = p;
                menu.Items.Add(MenuItem(string.IsNullOrWhiteSpace(p.Name) ? p.Command : p.Name, TerminalView.Glyph,
                    () => OpenTerminalProfile(profile, button, dock), p.Default ? "Default" : ""));
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            if (!dock) menu.Items.Add(MenuItem("Browser", "\uE774", () => OpenBrowserTab()));
            menu.Items.Add(MenuItem("Terminal settings…", "", () => OpenSettingsTab("Terminals")));
        };
        // Its hover fill goes with the menu: the pointer left the button for the menu, which it doesn't hear.
        menu.Closed += (_, _) => VisualStateManager.GoToState(button, "Normal", false);
        button.Flyout = menu;
        return button;
    }

    /// <summary>
    /// Opens a terminal from Settings → Terminals; its "{…}" inputs are asked first (the shared prompt). In the
    /// bottom panel when <paramref name="dock"/> (its own + and ⌄).
    /// </summary>
    private void OpenTerminalProfile(Crew.Core.Settings.TerminalProfile p, Button? anchor = null, bool dock = false)
    {
        anchor ??= _terminalMenu;
        string? Open(string? command)
        {
            var id = Terminals.NewId();
            if (dock) DockedTerminals.Add(id);
            var why = Terminals.OpenProfile(p, command, id);
            if (why is not null) DockedTerminals.Remove(id);
            return why;
        }
        var inputs = Crew.Core.Settings.CommandInputs.Parse(p.Command);
        if (inputs.Count == 0)
        {
            if (Open(null) is { } why) Toast(anchor, why, error: true);
            return;
        }
        var flyout = IssuePage.PickerFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft);
        CommandPrompt.Show(flyout, string.IsNullOrWhiteSpace(p.Name) ? "Terminal" : p.Name, "Terminal · " + p.Command, inputs, _host.Settings,
            values => Open(Crew.Core.Settings.CommandInputs.Fill(p.Command, values)));
        flyout.ShowAt(anchor);
    }

    /// <summary>A new window (theme change) shows the terminals that were open.</summary>
    private void RestoreTerminals()
    {
        foreach (var s in Terminals.All) OpenTerminalTab(s, select: false);
    }
}
