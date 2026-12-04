using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A Jira issue in a popup under what was clicked (a pull request's title that names it): the Home page's task panel
/// (<see cref="IssuePage"/> in panel mode, the same cards, pickers and comment box as everywhere). Its ✕ or a click
/// outside closes the popup, and so does its page going out of sight (another tab shown: Crew hides the page rather
/// than unloading it, and a click on a widget's web page never reaches the popup); its open button opens the issue in
/// a Crew tab.
/// </summary>
public static class IssueDialog
{
    public static void Show(FrameworkElement anchor, string key)
    {
        var window = anchor.XamlRoot?.Size ?? new Windows.Foundation.Size(1200, 900);
        // Opens on the roomier side of the title, as tall as fits there (it never runs off the window).
        var top = anchor.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        var below = window.Height - top - anchor.ActualHeight - 24;
        var above = top - 24;
        var holder = new Grid
        {
            Width = Math.Min(440, Math.Max(340, window.Width - 80)),
            Height = Math.Clamp(Math.Max(below, above), 280, 760),
        };
        var flyout = new Flyout
        {
            Content = holder,
            Placement = below >= above
                ? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft
                : Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = FlyoutBase(),
                Setters =
                {
                    new Setter(FrameworkElement.MaxWidthProperty, 480),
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
        CloseWhenHidden(flyout, anchor);
        flyout.ShowAt(anchor);
    }

    /// <summary>Hides the popup once its anchor, or anything holding it, is collapsed or leaves the window.</summary>
    /// <remarks>
    /// Hiding and unhooking wait for the dispatcher: done inside the Visibility callback (a tab switch), unregistering
    /// the callback that is running made WinUI fail fast with E_INVALIDARG ("The parameter is incorrect").
    /// </remarks>
    internal static void CloseWhenHidden(Flyout flyout, FrameworkElement anchor)
    {
        var queue = anchor.DispatcherQueue;
        void HideLater() => queue.TryEnqueue(flyout.Hide);
        var watched = new List<(UIElement Element, long Token)>();
        for (var e = anchor as DependencyObject; e is not null; e = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(e))
            if (e is UIElement u)
                watched.Add((u, u.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
                {
                    if (u.Visibility == Visibility.Collapsed) HideLater();
                })));
        void Unloaded(object s, RoutedEventArgs e) => HideLater();
        anchor.Unloaded += Unloaded;
        flyout.Closed += (_, _) => queue.TryEnqueue(() =>
        {
            foreach (var (u, token) in watched) u.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
            anchor.Unloaded -= Unloaded;
        });
    }
}
