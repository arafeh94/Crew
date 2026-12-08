using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A wrapping row of filter chips, each with how many it holds ("All 48", "opencode 24"): one picked at a time, the
/// picked one in the accent. The model list's providers (<see cref="SearchPicker.GroupFilters"/>). The chips are kept
/// and repainted; they're built again only when the set of chips changes.
/// </summary>
internal sealed class FilterChips
{
    private readonly PullRequestsPage.WrapRow _row = new() { Spacing = 6, LineSpacing = 6 };
    private readonly List<(string Tag, Button Box, TextBlock Label, TextBlock Count)> _chips = [];
    private string _shape = "";

    public FrameworkElement Root => _row;

    /// <summary>The picked chip's tag.</summary>
    public string Selected { get; private set; } = "";

    /// <summary>The user picked a chip.</summary>
    public event Action<string>? Picked;

    public void Set(IReadOnlyList<(string Tag, string Label, int Count)> chips, string selected)
    {
        var shape = string.Join("\n", chips.Select(c => $"{c.Tag}\t{c.Label}"));
        if (shape != _shape)
        {
            _shape = shape;
            _row.Children.Clear();
            _chips.Clear();
            foreach (var (tag, text, _) in chips)
            {
                var label = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                var count = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                var box = Style(new Button
                {
                    CornerRadius = new CornerRadius(13),
                    Padding = new Thickness(11, 3, 11, 4),
                    MinHeight = 0,
                    BorderThickness = new Thickness(0),
                    Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { label, count } },
                }, ButtonKind.Text);
                box.Click += (_, _) =>
                {
                    Select(tag);
                    Picked?.Invoke(tag);
                };
                _chips.Add((tag, box, label, count));
                _row.Children.Add(box);
            }
        }
        for (var i = 0; i < chips.Count; i++)
        {
            _chips[i].Count.Text = chips[i].Count.ToString();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_chips[i].Box, $"{chips[i].Label}, {chips[i].Count}");
        }
        Select(selected);
    }

    /// <summary>Shows <paramref name="tag"/> as the picked chip (no <see cref="Picked"/>).</summary>
    public void Select(string tag)
    {
        Selected = tag;
        var p = Theme.Current;
        foreach (var (t, box, label, count) in _chips)
        {
            var on = t == tag;
            box.Background = Theme.B(on ? p.Accent : p.Border);
            label.Foreground = Theme.B(on ? p.OnAccent : p.Text1);
            label.FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            count.Foreground = on ? Theme.B(p.OnAccent, 0xCC) : Theme.B(p.Text3);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(box, on ? "Current" : "");
        }
    }
}
