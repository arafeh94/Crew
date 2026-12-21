using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// The title bar's dropdown buttons (<see cref="TitleBarPanelButton"/>: the Teams chats): each sits in the title
/// bar's row, as tall as the caption buttons, with its room kept clear of the drag area.
/// </summary>
public sealed partial class MainWindow
{
    private readonly List<TitleBarPanelButton> _titlePanels = [];

    /// <summary>Puts a dropdown button in the title bar's row, where the call is (one call per feature).</summary>
    private void AddTitlePanel(Grid drag, TitleBarPanelButton panel)
    {
        _titlePanels.Add(panel);
        panel.Button.Height = _settingsButton.Height;
        _titleButtons.Children.Add(panel.Root);
        drag.MinWidth += 46; // its room, as SizeTitleDrag counts it
    }
}
