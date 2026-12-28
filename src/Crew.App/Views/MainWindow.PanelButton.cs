using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Crew.App.Views;

/// <summary>
/// The bottom panels' buttons at the sidebar's foot (in the tab strip, beside the sidebar's toggle, while the sidebar is
/// hidden): agents, databases, and the panel with the terminals. They share one place: a click shows its panel instead of the one
/// there, or hides it when it's the one there. The terminals' button opens the default terminal when there is none, and
/// says what goes on in them while they aren't on screen: how many are running, or a red dot when one failed meanwhile.
/// The agents' has a dot while one needs an answer. Over them Changes: how many files are uncommitted, and a click shows
/// or hides the Git tab's own panel with them.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Over the window's bottom edge: where the last button stays, whether or not the status line shows.</summary>
    private const double PanelButtonFoot = 37;

    private enum BottomPanel { Agents, Database, Terminal }

    private sealed class PanelButton
    {
        /// <summary>Null: the Git tab's Changes, a panel of that page.</summary>
        public required BottomPanel? Kind;
        public required string Name;
        public required Button Button;
        public required TitleBadge Badge;
        public Border Back { get; } = new() { CornerRadius = new CornerRadius(7), Background = Theme.B(Theme.Current.Card2) };
        public Border Mark { get; } = SideMark();
        public Grid Cell { get; } = new();
        /// <summary>Its hover colour: the open one's own fill while its panel is open.</summary>
        public SolidColorBrush Hover { get; } = new();
    }

    private readonly List<PanelButton> _panelButtons = [];
    private readonly StackPanel _panelCells = new() { Spacing = 4 };

    /// <summary>What the buttons add to the tab strip's start while the sidebar is hidden.</summary>
    private double PanelButtonsRoom => _panelButtons.Count(b => b.Cell.Visibility == Visibility.Visible) * 40;

    /// <summary>Failed terminals the panel has shown since they failed, by id (kept across windows, as the terminals).</summary>
    private static readonly HashSet<string> SeenFailures = [];

    private void BuildPanelButtons()
    {
        Add(null, "Changes", WindowHelpers.ChangesIcon());
        Add(BottomPanel.Agents, "Agents", AgentsBlock.Mark(Theme.Current.Text1));
        Add(BottomPanel.Database, "Database", new FontIcon { Glyph = SqlResultsView.Glyph, FontSize = 16 });
        Add(BottomPanel.Terminal, "Terminal panel", new FontIcon { Glyph = TerminalView.Glyph, FontSize = 16 });

        _tabs.SelectionChanged += (_, _) => ShowPanelButtons();
        ShowPanelButtons();

        void Add(BottomPanel? kind, string name, UIElement icon)
        {
            var button = SideButton(icon, name);
            var one = new PanelButton { Kind = kind, Name = name, Button = button, Badge = new TitleBadge(button, name, side: true) };
            WindowHelpers.SetResource(button.Resources, "ButtonBackgroundPointerOver", one.Hover);
            button.Click += (_, _) => { if (kind is { } panel) TogglePanel(panel); else ToggleChanges(); };
            _panelButtons.Add(one);
            foreach (var e in new UIElement[] { one.Back, one.Badge.Root, one.Mark }) one.Cell.Children.Add(e);
            _panelCells.Children.Add(one.Cell);
        }
    }

    /// <summary>At the sidebar's foot, or after the toggle in the tab strip while the sidebar is hidden.</summary>
    private void PlacePanelButtons()
    {
        var to = SidebarHidden ? _stripHeader : _sideBody;
        if (_panelCells.Parent is Panel from)
        {
            if (ReferenceEquals(from, to)) return;
            from.Children.Remove(_panelCells);
        }
        _panelCells.Orientation = SidebarHidden ? Orientation.Horizontal : Orientation.Vertical;
        _panelCells.HorizontalAlignment = SidebarHidden ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        _panelCells.VerticalAlignment = VerticalAlignment.Center;
        _panelCells.Margin = SidebarHidden ? new Thickness(0, 0, 4, 0) : new Thickness(0, 6, 0, PanelButtonFoot);
        Grid.SetColumn(_panelCells, SidebarHidden ? 1 : 0);
        Grid.SetRow(_panelCells, SidebarHidden ? 0 : 1);
        to.Children.Add(_panelCells);
    }

    private void TogglePanel(BottomPanel kind)
    {
        _launcher?.Close(); // it covers the panel
        if (PanelOpen && _panelKind == kind) HideDock(true);
        else if (kind == BottomPanel.Terminal && _docked.Count == 0) OpenTerminalProfile(Terminals.DefaultProfile(_host.Settings), _panelButtons.First(b => b.Kind == kind).Button, dock: true); // as the panel's +
        else ShowPanel(kind);
    }

    private bool ChangesOnScreen => _gitPage is { ChangesShown: true } && _gitTab is not null && ReferenceEquals(_tabs.SelectedItem, _gitTab);

    private void ToggleChanges()
    {
        _launcher?.Close();
        var shown = ChangesOnScreen;
        if (!shown) OpenGitTab();
        _gitPage?.ShowChanges(!shown);
    }

    /// <summary>The terminals in the panel: its terminal tabs, and those in its linked projects' runs.</summary>
    private IEnumerable<TerminalSession> DockSessions() => _docked.Keys.SelectMany(t =>
        _terminals.TryGetValue(t, out var one) ? [one.Session] : _runTabs.TryGetValue(t, out var runs) ? runs.Sessions : []);

    private void TerminalsChanged() => App.RunOnUi(ShowPanelButtons);

    /// <summary>The buttons as the panels are now: which is open, and what goes on in the others. Changed in place.</summary>
    private void ShowPanelButtons()
    {
        foreach (var b in _panelButtons)
        {
            var open = b.Kind is null ? ChangesOnScreen : PanelOpen && _panelKind == b.Kind;
            b.Back.Opacity = open ? 1 : 0;
            b.Mark.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            b.Hover.Color = Theme.Parse(open ? Theme.Current.Card2 : Theme.Current.Card);
            if (b.Kind is null) ShowChangesMark(b);
            else if (b.Kind == BottomPanel.Agents) ShowAgentsMark(b, open);
            else if (b.Kind == BottomPanel.Terminal) ShowTerminalsMark(b, open);
        }
    }

    private void ShowChangesMark(PanelButton b)
    {
        b.Cell.Visibility = _host.Settings.GitUi && _host.Settings.GitRepos().Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var n = _gitPage?.ChangedFiles ?? 0;
        b.Badge.SetBadge(n, n == 1 ? "file" : "files");
        Named(b.Button, n == 0 ? b.Name : $"{b.Name}, {n} file{(n == 1 ? "" : "s")}");
    }

    private void ShowAgentsMark(PanelButton b, bool open)
    {
        var asks = _agentsFeed?.All.Count(a => a.Asks) ?? 0;
        b.Badge.SetMark(asks > 0 && !open ? "an agent needs you" : null, Theme.Current.Warning);
        Named(b.Button, asks == 0 ? b.Name : asks == 1 ? b.Name + ", 1 needs you" : $"{b.Name}, {asks} need you");
    }

    private void ShowTerminalsMark(PanelButton b, bool open)
    {
        var (running, failed) = (0, false);
        foreach (var s in DockSessions())
        {
            if (s.Running) running++;
            if (!s.Failed) SeenFailures.Remove(s.Id);
            else if (open) SeenFailures.Add(s.Id);
            else if (!SeenFailures.Contains(s.Id)) failed = true;
        }
        if (failed) b.Badge.SetMark("failed", Theme.Current.Critical);
        else b.Badge.SetBadge(open ? 0 : running, "running");
        Named(b.Button, failed ? b.Name + ", a terminal failed" : open || running == 0 ? b.Name : $"{b.Name}, {running} running");
    }
}
