using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The dashed suggestion chip beside a picker, in the accent: "SUGGESTED [lead] KEY text +". A click takes the
/// suggestion (<see cref="Click"/>); the owner hides it once something is chosen. Shared by the epic suggestion
/// (<see cref="ParentPicker"/>) and Jeff's assignee suggestion in New issue.
/// </summary>
public sealed class SuggestionChip
{
    private readonly Button _button;
    private readonly Border _lead = new() { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly TextBlock _key = new() { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = new() { FontSize = 13, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };

    public SuggestionChip()
    {
        var p = Theme.Current;
        var accent = Theme.B(p.AccentText);
        _key.Foreground = accent;
        _text.Foreground = accent;
        var chip = new Grid { Height = PickerHeight };
        chip.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            RadiusX = 7,
            RadiusY = 7,
            Stroke = Theme.B(p.Accent, 0x99),
            StrokeThickness = 1,
            StrokeDashArray = [4, 3],
            Fill = Theme.Soft(p.Accent),
        });
        chip.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Padding = new Thickness(11, 0, 11, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "SUGGESTED", FontSize = 10.5, FontWeight = Microsoft.UI.Text.FontWeights.Bold, CharacterSpacing = 40, Foreground = accent, VerticalAlignment = VerticalAlignment.Center },
                _lead,
                _key,
                _text,
                new FontIcon { Glyph = "", FontSize = 11, Foreground = accent, VerticalAlignment = VerticalAlignment.Center },
            },
        });
        _button = new Button
        {
            Content = chip,
            Padding = new Thickness(0),
            MinHeight = 0,
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Style(_button, ButtonKind.Text);
        _button.Click += (_, _) => Click?.Invoke();
    }

    public Button Root => _button;

    /// <summary>The user took the suggestion.</summary>
    public event Action? Click;

    /// <summary>
    /// Fills the chip and shows it. <paramref name="lead"/> sits before the key (an avatar), <paramref name="key"/> is
    /// bold, <paramref name="text"/> trims; either may be empty.
    /// </summary>
    public void Show(UIElement? lead, string key, string text, string automationName)
    {
        _lead.Child = lead;
        _lead.Visibility = lead is null ? Visibility.Collapsed : Visibility.Visible;
        _key.Text = key;
        _key.Visibility = key.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _text.Text = text;
        _text.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_button, automationName);
        ToolTipService.SetToolTip(_button, automationName);
        _button.Visibility = Visibility.Visible;
    }

    public void Hide() => _button.Visibility = Visibility.Collapsed;

    public bool Shown => _button.Visibility == Visibility.Visible;
}
