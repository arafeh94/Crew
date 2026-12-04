using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A Jira issue in a popup under what was clicked (a pull request's title that names it): the Home page's task panel
/// (<see cref="IssuePage"/> in panel mode, the same cards, pickers and comment box as everywhere). Its ✕ or a click
/// outside closes the popup; its open button opens the issue in a Crew tab.
/// </summary>
public static class IssueDialog
{
    public static void Show(FrameworkElement anchor, string key)
    {
        var window = anchor.XamlRoot?.Size ?? new Windows.Foundation.Size(1200, 900);
        var holder = new Grid
        {
            Width = Math.Min(480, Math.Max(360, window.Width - 80)),
            Height = Math.Min(760, Math.Max(360, window.Height - 160)),
        };
        var flyout = new Flyout
        {
            Content = holder,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = FlyoutBase(),
                Setters =
                {
                    new Setter(FrameworkElement.MaxWidthProperty, 520),
                    new Setter(FrameworkElement.MaxHeightProperty, 840),
                    new Setter(Control.PaddingProperty, new Thickness(0)),
                    new Setter(ScrollViewer.VerticalScrollModeProperty, ScrollMode.Disabled),
                    new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
                },
            },
        };
        var page = new IssuePage(key, back: flyout.Hide, panel: true, openTab: () => { flyout.Hide(); App.OpenIssue(key); });
        holder.Children.Add(page.Root);
        flyout.Closed += (_, _) => holder.Children.Clear();
        flyout.ShowAt(anchor);
    }
}
