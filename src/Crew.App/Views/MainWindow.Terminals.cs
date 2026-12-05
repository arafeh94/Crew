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
            // Opened from the bottom panel, or there before the window was made again (theme change).
            if (DockedTerminals.Contains(session.Id)) DockTab(tab, show: select);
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
        DockedTerminals.Remove(t.Session.Id);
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

    /// <summary>The ⌄ beside the tab bar's +: every terminal from Settings → Terminals (+ opens the default one).</summary>
    private Button _terminalMenu = null!;

    private void SetupTerminalMenu() => _terminalMenu = TerminalMenuButton(dock: false);

    /// <summary>A ⌄ listing every terminal (the tab bar's, and the bottom panel's, which opens them there).</summary>
    private Button TerminalMenuButton(bool dock)
    {
        var button = IconButton(new FontIcon { Glyph = "\uE70D", FontSize = 12 }, "Terminals");
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Width = button.Height = 32;
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var p in Terminals.Profiles(_host.Settings))
            {
                var item = new MenuFlyoutItem
                {
                    Text = string.IsNullOrWhiteSpace(p.Name) ? p.Command : p.Name,
                    Icon = new FontIcon { Glyph = TerminalView.Glyph },
                    KeyboardAcceleratorTextOverride = p.Default ? "Default" : "",
                };
                var profile = p;
                item.Click += (_, _) => OpenTerminalProfile(profile, button, dock);
                menu.Items.Add(item);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            var settings = new MenuFlyoutItem { Text = "Terminal settings…", Icon = new FontIcon { Glyph = "" } };
            settings.Click += (_, _) => OpenSettingsTab("Terminals");
            menu.Items.Add(settings);
        };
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
