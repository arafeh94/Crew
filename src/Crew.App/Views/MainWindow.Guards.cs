using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Inbox, Settings, Git and Pull Requests have no tab: they open from their title-bar buttons, which already sit in the bar like pinned
/// tabs. While one is showing, its button takes the selected tab's shape (page colour, rounded top corners, a border,
/// the icon in the accent), reaching down to the page it shows. Behind the scenes each is a hidden tab, so pages,
/// selection and closing work as for any tab.
/// </summary>
public sealed partial class MainWindow
{
    private void UpdateGuards()
    {
        Guard(_bellButton, _inboxTab is not null && ReferenceEquals(_tabs.SelectedItem, _inboxTab));
        Guard(_settingsButton, _settingsTab is not null && ReferenceEquals(_tabs.SelectedItem, _settingsTab));
        Guard(_gitButton, _gitTab is not null && ReferenceEquals(_tabs.SelectedItem, _gitTab));
        Guard(_prButton, _prTab is not null && ReferenceEquals(_tabs.SelectedItem, _prTab));
    }

    private void Guard(Button b, bool on)
    {
        var p = Crew.App.Services.Theme.Current;
        if (on)
        {
            var page = Hex(p.Page);
            Paint(b, page, page, page, Hex(p.Accent), Hex(p.Accent), Hex(p.Border), Hex(p.Border));
            b.BorderThickness = new Thickness(1, 1, 1, 0);
            b.CornerRadius = new CornerRadius(8, 8, 0, 0);
            // Down to the page, as a selected tab joins it (the strip can be taller than the caption buttons).
            var strip = (_tabs.TabStripFooter as FrameworkElement)?.ActualHeight ?? 0;
            b.Height = Math.Max(_widgetButton.Height, strip);
        }
        else
        {
            var clear = new SolidColorBrush(Colors.Transparent);
            Paint(b, clear, Hex(p.Card), Hex(p.Card), Hex(p.Text2), Hex(p.Text1), clear, clear);
            b.BorderThickness = new Thickness(0);
            b.CornerRadius = new CornerRadius(0);
            b.Height = _widgetButton.Height;
        }
    }
}
