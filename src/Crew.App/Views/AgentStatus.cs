using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// What an agent is doing right now, on one line over its box: a ring, what it's on ("Running" pytest tests/…), and
/// how long it has been at it (with the model). Shown while it works, hidden once it's done; the page tells it each step.
/// </summary>
internal sealed class AgentStatus
{
    private readonly TextBlock _label = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _detail = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _meta = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTimeOffset _started;
    private string? _by;

    public Border Root { get; }

    public AgentStatus()
    {
        var p = Theme.Current;
        _label.Foreground = Theme.B(p.Text1);
        _detail.Foreground = Theme.B(p.Text2);
        _meta.Foreground = Theme.B(p.Text3);
        var row = new Grid { ColumnSpacing = 8 };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var ring = new ProgressRing { Width = 14, Height = 14, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_label, 1);
        Grid.SetColumn(_detail, 2);
        Grid.SetColumn(_meta, 3);
        row.Children.Add(ring);
        row.Children.Add(_label);
        row.Children.Add(_detail);
        row.Children.Add(_meta);
        Root = new Border
        {
            Background = Theme.B(p.Card2),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 9),
            Visibility = Visibility.Collapsed,
            Child = row,
        };
        _clock.Tick += (_, _) => ShowClock();
        // Not ticking for a page that isn't on screen.
        Root.Unloaded += (_, _) => _clock.Stop();
        Root.Loaded += (_, _) => { if (Root.Visibility == Visibility.Visible) _clock.Start(); };
    }

    /// <summary>It works: since <paramref name="since"/>, by <paramref name="by"/> (the model), on this.</summary>
    public void Show(string label, string detail, DateTimeOffset since, string? by)
    {
        (_started, _by) = (since, by);
        _label.Text = label;
        _detail.Text = detail;
        Root.Visibility = Visibility.Visible;
        ShowClock();
        _clock.Start();
    }

    public void Hide()
    {
        _clock.Stop();
        Root.Visibility = Visibility.Collapsed;
    }

    private void ShowClock()
    {
        var t = DateTimeOffset.Now - _started;
        var time = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        _meta.Text = string.Join(" · ", new[] { time, _by }.Where(x => !string.IsNullOrEmpty(x)));
    }
}
