using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// A widget's full screen (its page calls requestFullscreen, e.g. Breachline's Full): the window covers the screen and
/// everything around the page hides. Nothing moves in the tree, so the page keeps running and keeps the mouse.
/// </summary>
public sealed partial class MainWindow
{
    private WidgetView? _fullView;
    private AppWindowPresenter? _presenterBefore;
    private (Thickness Margin, Thickness Padding, CornerRadius Corner, Thickness Pages) _dockBefore;

    private void WidgetFullScreen(WidgetView view)
    {
        if (view.IsFullScreen)
        {
            // Only the widget on screen gets it; one behind another tab comes back out.
            var docked = _dockShown is { } d && _tabPages.TryGetValue(d, out var dockPage) && Holds(dockPage, view);
            var main = _tabs.SelectedItem is TabViewItem t && _tabPages.TryGetValue(t, out var page) && Holds(page, view);
            if (_fullView is not null || !(docked || main)) { _ = view.LeaveFullScreenAsync(); return; }
            _fullView = view;
            _presenterBefore = AppWindow.Presenter;
            Around(Visibility.Collapsed);
            if (docked) DockFull(true);
            else
            {
                _dockPanel.Visibility = _toolPanel.Visibility = Visibility.Collapsed;
                Grid.SetRowSpan(_pages, 2);
            }
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        else if (ReferenceEquals(_fullView, view))
        {
            _fullView = null;
            if (_presenterBefore is { } before) AppWindow.SetPresenter(before); // as it was: maximized or its own size
            _presenterBefore = null;
            Around(Visibility.Visible);
            if (Grid.GetRowSpan(_dockPanel) == 2) DockFull(false);
            Grid.SetRowSpan(_pages, 1);
            UpdateDock();
        }
    }

    private static bool Holds(UIElement page, WidgetView view)
    {
        for (DependencyObject? d = view; d is not null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, page)) return true;
        return false;
    }

    /// <summary>The tab strip, the sidebar, the page's corner, the bottom panel's grip and the status line.</summary>
    private void Around(Visibility v)
    {
        _tabs.Visibility = _sidebar.Visibility = _sideCorner.Visibility = v;
        if (_dockGrip is not null) _dockGrip.Visibility = v;
        ShowStatus();
    }

    /// <summary>The widget is in the bottom panel: the panel takes the whole window, without its strip and gaps.</summary>
    private void DockFull(bool on)
    {
        if (on) _dockBefore = (_dockPanel.Margin, _dockPanel.Padding, _dockPanel.CornerRadius, _dockPages.Margin);
        _pages.Visibility = _dockPanel.Children[0].Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetRow(_dockPanel, on ? 0 : 1);
        Grid.SetRowSpan(_dockPanel, on ? 2 : 1);
        _dockPanel.Margin = on ? default : _dockBefore.Margin;
        _dockPanel.Padding = on ? default : _dockBefore.Padding;
        _dockPanel.CornerRadius = on ? default : _dockBefore.Corner;
        _dockPages.Margin = on ? default : _dockBefore.Pages;
    }
}
