using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The open file's status line at the window's very bottom, right of the sidebar and under the bottom panel: where the
/// file is; the cursor, language, encoding and line endings. The Git page writes it (<see cref="GitPage.Foot"/>); the
/// window shows it while that page is in front with a file open, and it takes no height otherwise.
/// </summary>
public sealed partial class MainWindow
{
    private readonly Border _statusLine = new() { Height = 28, Visibility = Visibility.Collapsed };

    private Border StatusLine()
    {
        _statusLine.Background = Brush("CrewStripBackground");
        Grid.SetRow(_statusLine, 2);
        Grid.SetColumn(_statusLine, 1);
        _tabs.SelectionChanged += (_, _) => ShowStatus();
        return _statusLine;
    }

    /// <summary>The page's status line, in the window from now on (one Git page for the window's life).</summary>
    private void ShowFootOf(GitPage page)
    {
        _statusLine.Child = page.Foot;
        page.FootChanged += ShowStatus;
    }

    private void ShowStatus()
    {
        _statusLine.Visibility = _fullView is null && _gitPage is { FootShown: true } && _gitTab is not null && ReferenceEquals(_tabs.SelectedItem, _gitTab)
            ? Visibility.Visible : Visibility.Collapsed;
        ShowSideFoot();
    }
}
