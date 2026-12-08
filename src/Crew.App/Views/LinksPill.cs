using Crew.App.Services;
using Crew.Core.Jira;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The New issue panel's Link pill: the linked work items to make once the issue exists. It reads "Link", then
/// "2 links"; its dropdown lists them, each with ✕, over the shared add row (<see cref="LinkAdder"/>). The panel calls
/// <see cref="MakeAsync"/> right after Jira creates the issue.
/// </summary>
internal sealed class LinksPill
{
    private readonly TextBlock _label = new();
    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly LinkAdder _adder = new("Add");
    private readonly List<(LinkRelation Relation, JiraIssue Other)> _pending = [];

    /// <summary>The dropdown's content width.</summary>
    private const double Wide = 500;

    public FrameworkElement Root { get; }

    /// <summary>The links waiting for the issue.</summary>
    public int Count => _pending.Count;

    public LinksPill()
    {
        var button = PickerButton(new FontIcon { Glyph = "\uE71B", FontSize = 13 }, _label);
        button.Flyout = _flyout;
        Root = button;
        _adder.Taken = () => _pending.Select(p => p.Other.Key).ToList();
        _adder.Add = (relation, other) =>
        {
            _pending.Add((relation, other));
            Show();
            return Task.CompletedTask;
        };
        // A set width, inside the presenter's (WinUI caps a flyout at 456 px and scrolls the rest sideways, which cut
        // the Add button off): the issue box takes what the relation and Add leave.
        _flyout.Content = new StackPanel { Spacing = 10, Width = Wide, Children = { _list, _adder.Root } };
        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
        {
            BasedOn = FlyoutBase(),
            Setters =
            {
                new Setter(Control.PaddingProperty, new Thickness(12)),
                new Setter(FrameworkElement.MaxWidthProperty, Wide + 24 + 2),
                new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled),
                new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
            },
        };
        _flyout.Opening += (_, _) => _ = _adder.LoadAsync();
        Show();
    }

    /// <summary>Back to none (the panel was reset for the next issue).</summary>
    public void Clear()
    {
        _pending.Clear();
        _adder.Clear();
        Show();
    }

    private void Show()
    {
        _label.Text = _pending.Count switch { 0 => "Link", 1 => "1 link", var n => $"{n} links" };
        _list.Children.Clear();
        if (_pending.Count == 0)
            _list.Children.Add(new TextBlock
            {
                Text = "Linked to the new issue as soon as it's created.",
                FontSize = 12.5,
                Foreground = Theme.B(Theme.Current.Text3),
                TextWrapping = TextWrapping.Wrap,
            });
        foreach (var p in _pending)
        {
            var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(4, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var how = new TextBlock { Text = p.Relation.Label, Foreground = Theme.B(Theme.Current.Text2), VerticalAlignment = VerticalAlignment.Center };
            var key = new TextBlock { Text = p.Other.Key, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Foreground = Theme.B(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = p.Other.Summary, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var remove = IconButton("\uE711", $"Don't link {p.Other.Key}");
            remove.Width = remove.Height = 28;
            var item = p;
            remove.Click += (_, _) =>
            {
                _pending.Remove(item);
                Show();
            };
            Grid.SetColumn(key, 1);
            Grid.SetColumn(title, 2);
            Grid.SetColumn(remove, 3);
            g.Children.Add(how);
            g.Children.Add(key);
            g.Children.Add(title);
            g.Children.Add(remove);
            _list.Children.Add(g);
        }
    }

    /// <summary>
    /// Makes the links on the issue just created, one after another. Returns how many were made and why the first
    /// one that failed did (the issue exists either way).
    /// </summary>
    public async Task<(int Made, string? Error)> MakeAsync(string issueKey)
    {
        var made = 0;
        string? error = null;
        IReadOnlyCollection<string> known = [];
        foreach (var (relation, other) in _pending)
        {
            try
            {
                known = (await AppHost.Instance.LinkAsync(issueKey, relation, other.Key, known, CancellationToken.None)).Select(l => l.Id).ToList();
                made++;
            }
            catch (Exception ex)
            {
                Log.Write($"links: {issueKey} {relation.Label} {other.Key}: {ex.Message}");
                error ??= $"{issueKey} was created, but linking {other.Key} failed: " + (ex is JiraException je ? je.Message : ex.Message);
            }
        }
        return (made, error);
    }
}
