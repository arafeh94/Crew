using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Crew.App.Views;

/// <summary>
/// The bottom panel's button at the sidebar's foot (in the tab strip, beside the sidebar's toggle, while the sidebar is
/// hidden): a click shows or hides the panel, or opens the default terminal there when it's empty. While the panel is
/// hidden it says what goes on in it: how many terminals are running, or a red dot when one failed since it was hidden.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>What the button adds to the tab strip's start while the sidebar is hidden.</summary>
    private const double PanelButtonRoom = 40;
    /// <summary>Over the window's bottom edge: where the button stays, whether or not the status line shows.</summary>
    private const double PanelButtonFoot = 37;

    private Button _panelButton = null!;
    private TitleBadge _panelBadge = null!;
    private Grid _panelCell = null!;
    private readonly Border _panelBack = new() { CornerRadius = new CornerRadius(7) };
    private readonly Border _panelMark = SideMark();
    /// <summary>Its hover colour: the open one's own fill while the panel is open.</summary>
    private readonly SolidColorBrush _panelHover = new();

    /// <summary>Failed terminals the panel has shown since they failed, by id (kept across windows, as the terminals).</summary>
    private static readonly HashSet<string> SeenFailures = [];

    private void BuildPanelButton()
    {
        _panelButton = SideButton(new FontIcon { Glyph = TerminalView.Glyph, FontSize = 16 }, "Terminal panel");
        WindowHelpers.SetResource(_panelButton.Resources, "ButtonBackgroundPointerOver", _panelHover);
        _panelButton.Click += (_, _) => TogglePanel();
        _panelBadge = new TitleBadge(_panelButton, "Terminal panel", side: true);
        _panelBack.Background = Theme.B(Theme.Current.Card2);
        _panelCell = new Grid { Children = { _panelBack, _panelBadge.Root, _panelMark } };
    }

    /// <summary>At the sidebar's foot, or after the toggle in the tab strip while the sidebar is hidden.</summary>
    private void PlacePanelButton()
    {
        var to = SidebarHidden ? _stripHeader : _sideBody;
        if (_panelCell.Parent is Panel from)
        {
            if (ReferenceEquals(from, to)) return;
            from.Children.Remove(_panelCell);
        }
        _panelCell.HorizontalAlignment = SidebarHidden ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        _panelCell.VerticalAlignment = VerticalAlignment.Center;
        _panelCell.Margin = SidebarHidden ? new Thickness(0, 0, PanelButtonRoom - _panelButton.Width, 0) : new Thickness(0, 6, 0, PanelButtonFoot);
        Grid.SetColumn(_panelCell, SidebarHidden ? 1 : 0);
        Grid.SetRow(_panelCell, SidebarHidden ? 0 : 1);
        to.Children.Add(_panelCell);
    }

    private void TogglePanel()
    {
        _launcher?.Close(); // it covers the panel
        if (_docked.Count == 0) OpenTerminalProfile(Terminals.DefaultProfile(_host.Settings), _panelButton, dock: true); // as the panel's +
        else HideDock(DockOpen);
    }

    /// <summary>The terminals in the panel: its terminal tabs, and those in its linked projects' runs.</summary>
    private IEnumerable<TerminalSession> DockSessions() => _docked.Keys.SelectMany(t =>
        _terminals.TryGetValue(t, out var one) ? [one.Session] : _runTabs.TryGetValue(t, out var runs) ? runs.Sessions : []);

    private void TerminalsChanged() => App.RunOnUi(ShowPanelButton);

    /// <summary>The button as the panel is now: open, or what its terminals do while it's hidden. Changed in place.</summary>
    private void ShowPanelButton()
    {
        var open = DockOpen;
        var (running, failed) = (0, false);
        foreach (var s in DockSessions())
        {
            if (s.Running) running++;
            if (!s.Failed) SeenFailures.Remove(s.Id);
            else if (open) SeenFailures.Add(s.Id);
            else if (!SeenFailures.Contains(s.Id)) failed = true;
        }
        _panelBack.Opacity = open ? 1 : 0;
        _panelMark.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _panelHover.Color = Theme.Parse(open ? Theme.Current.Card2 : Theme.Current.Card);
        if (failed) _panelBadge.SetMark("failed", failed: true);
        else _panelBadge.SetBadge(open ? 0 : running, "running");
        Named(_panelButton, failed ? "Terminal panel, a terminal failed" : open || running == 0 ? "Terminal panel" : $"Terminal panel, {running} running");
    }
}
