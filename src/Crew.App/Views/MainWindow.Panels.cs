using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// The bottom panels that aren't tabs (<see cref="AgentsPanel"/>, <see cref="DatabasePanel"/>), in the place of the panel with the terminals
/// (MainWindow.Dock): the same room, height and handle, one of them at a time. The tabs and terminals down there stay as
/// they are meanwhile; opening one shows them again. Which one was open is kept as whether it was hidden is.
/// </summary>
public sealed partial class MainWindow
{
    private static BottomPanel _panelKind = BottomPanel.Terminal;

    /// <summary>Where they are, a card as the one with the tabs.</summary>
    private readonly Grid _toolPanel = new() { Visibility = Visibility.Collapsed };
    private AgentsFeed _agentsFeed = null!;
    private AgentsPanel? _agentsPanel;
    private DatabasePanel? _databasePanel;

    /// <summary>A panel is on screen: the one with the tabs (it has some), or another.</summary>
    private bool PanelOpen => !_dockHidden && (_panelKind != BottomPanel.Terminal || _docked.Count > 0);

    private void BuildPanels(Grid content)
    {
        _toolPanel.Background = Theme.B(Theme.Current.Card);
        _toolPanel.CornerRadius = new CornerRadius(8);
        _toolPanel.Margin = new Thickness(6);
        Grid.SetRow(_toolPanel, 1);
        content.Children.Add(_toolPanel);
        _agentsFeed = new AgentsFeed(() => _gitPage);
        _agentsFeed.Changed += () => { ShowPanelButtons(); _agentsPanel?.Show(); };
        Hook(_agentsFeed.Start, _agentsFeed.Stop);
        Hook(() => { }, () => _databasePanel?.Close());
    }

    /// <summary>Shows this panel, in the place of the one there.</summary>
    private void ShowPanel(BottomPanel kind)
    {
        if (_dockHidden || _panelKind != kind)
        {
            if (PanelOpen) FocusPage(); // the one that goes had the keyboard
            (_dockHidden, _panelKind) = (false, kind);
            UpdateDock();
        }
        ShowDockPage();
    }

    /// <summary>The panels as they should be now, each made the first time it shows.</summary>
    private void ShowTools()
    {
        var kind = _fullView is null && PanelOpen ? _panelKind : BottomPanel.Terminal;
        _toolPanel.Visibility = kind == BottomPanel.Terminal ? Visibility.Collapsed : Visibility.Visible;
        if (kind == BottomPanel.Agents && _agentsPanel is null)
        {
            _agentsPanel = new AgentsPanel(_agentsFeed, () => HideDock(true), (agent, who, changes, file) =>
            {
                OpenGitTab();
                _gitPage?.ShowAgentFile(agent.Folder, who, changes, file);
            });
            _toolPanel.Children.Add(_agentsPanel.Root);
        }
        if (_agentsPanel is not null)
        {
            _agentsPanel.Root.Visibility = kind == BottomPanel.Agents ? Visibility.Visible : Visibility.Collapsed;
            _agentsPanel.Shown = kind == BottomPanel.Agents;
        }
        if (kind == BottomPanel.Database && _databasePanel is null) BuildDatabase();
        if (_databasePanel is not null)
        {
            _databasePanel.Root.Visibility = kind == BottomPanel.Database ? Visibility.Visible : Visibility.Collapsed;
            _databasePanel.Shown = kind == BottomPanel.Database;
        }
    }

    /// <summary>The Database panel, on the repository the Git tab shows from now on.</summary>
    private void BuildDatabase()
    {
        var git = _host.Settings.GitUi ? GitPageReady() : null;
        var panel = _databasePanel = new DatabasePanel(() => HideDock(true), (text, connection, at) => git?.SqlAsFile(text, connection, at, () => OpenGitTab()));
        if (git is not null)
        {
            panel.Repo = git.Repo;
            git.RepoShown += () => panel.Repo = git.Repo;
        }
        _toolPanel.Children.Add(panel.Root);
    }
}
