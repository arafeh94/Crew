using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.SettingsKit;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Guide tab, opened from Settings → Models (Decision model: Jeff): what a decision model is, and how to get
/// and add a Jeff API key. Plain words.
/// </summary>
internal static class DecisionGuidePage
{
    public static UIElement Build()
    {
        var p = Theme.Current;
        var page = new StackPanel { Spacing = 6, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(32, 24, 32, 40) };
        page.Children.Add(new TextBlock { Text = "Decision models", FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) });
        page.Children.Add(Body("A decision model makes one quick choice at a time, for example whether a comment should be flagged, " +
            "and says how sure it is. It doesn't write text or do agent work: your main model does that. " +
            "Crew asks it whenever it has to decide something, which is faster and cheaper than asking a chat model."));

        page.Children.Add(SectionLabel("Set up Jeff"));
        page.Children.Add(Group(
            Step(1, "Get your Jeff API key at jeffhub.ai.", null),
            Step(2, "Open Settings → Agentic → Models and paste it under Decision model: Jeff.", null),
            Step(3, "Press Test: Crew asks Jeff for its decision models. Then Save.", null)));
        page.Children.Add(Help("Crew calls Jeff directly with your key; nothing else to install. Without a key, Jeff is off and nothing is decided."));

        return new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static TextBlock Body(string text) => new()
    {
        Text = text,
        FontSize = 14,
        LineHeight = 22,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Theme.B(Theme.Current.Text2),
        Margin = new Thickness(0, 4, 0, 0),
    };

    /// <summary>A numbered step: what to do, and the command to run (with Copy) when there is one.</summary>
    private static UIElement Step(int number, string text, string? command)
    {
        var p = Theme.Current;
        var badge = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12),
            Background = Theme.B(p.Card2),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = number.ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text1), Margin = new Thickness(0, 2, 0, 0) });
        if (command is not null)
        {
            var line = new Grid { ColumnSpacing = 8 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(new Border
            {
                Background = Theme.B(p.Page),
                BorderBrush = Theme.B(p.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Child = new TextBlock { Text = command, FontFamily = Mono, FontSize = 13, IsTextSelectionEnabled = true, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center },
            });
            var copy = CrewButton("\uE8C8", "Copy");
            copy.VerticalAlignment = VerticalAlignment.Center;
            copy.Click += (_, _) =>
            {
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(command);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                Toast(copy, "Copied.");
            };
            Grid.SetColumn(copy, 1);
            line.Children.Add(copy);
            body.Children.Add(line);
        }
        var row = new Grid { ColumnSpacing = 14, Padding = new Thickness(16, 14, 16, 14) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(badge);
        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        return row;
    }
}
