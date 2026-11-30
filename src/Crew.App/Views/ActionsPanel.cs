using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>AI action cards: what to follow up on, with a ready comment. Click = copy comment + open Jira.</summary>
public sealed class ActionsPanel
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _cards = new() { Spacing = 8 };
    private readonly Button _generate = new() { Content = "Suggest actions" };
    private readonly ProgressRing _busy = new() { IsActive = false, Width = 20, Height = 20 };
    private readonly TextBlock _hint = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    public ActionsPanel()
    {
        _generate.Click += async (_, _) => await GenerateAsync();
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("Actions", "SubtitleTextBlockStyle"));
        Grid.SetColumn(_busy, 1);
        Grid.SetColumn(_generate, 2);
        header.Children.Add(_busy);
        header.Children.Add(_generate);
        Root = Card(new StackPanel { Spacing = 12, Children = { header, _hint, _cards } });

        _host.BriefChanged += o => App.RunOnUi(() => Show(o));
        ShowStored();
    }

    public UIElement Root { get; }

    private async Task GenerateAsync()
    {
        _generate.IsEnabled = false;
        _busy.IsActive = true;
        try { await _host.GenerateBriefAsync(CancellationToken.None); }
        catch (Exception ex) { Show(new BriefOutcome(null, null, null, "Actions unavailable: " + ex.Message)); }
        finally
        {
            _generate.IsEnabled = true;
            _busy.IsActive = false;
        }
    }

    private void ShowStored()
    {
        if (_host.LastBrief() is { } b) Render(b.Brief, $"{b.Provider}/{b.Model} · {b.At.ToLocalTime():ddd HH:mm}");
        else
        {
            _cards.Children.Clear();
            _hint.Text = "";
            _cards.Children.Add(Text("No actions yet. Click Suggest actions, or wait for the daily run.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        }
    }

    private void Show(BriefOutcome o)
    {
        if (o.Brief is { } b) { Render(b, $"{o.Provider}/{o.Model} · {DateTime.Now:ddd HH:mm}"); return; }
        _cards.Children.Clear();
        _hint.Text = "";
        _cards.Children.Add(Text(o.Unavailable ?? "Actions unavailable", "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
    }

    private void Render(ActionBrief b, string meta)
    {
        _cards.Children.Clear();
        _hint.Text = "";
        _cards.Children.Add(Text(b.Headline, "BodyStrongTextBlockStyle"));
        if (b.Cards.Count == 0)
            _cards.Children.Add(Text("Nothing needs you right now.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        foreach (var c in b.Cards) _cards.Children.Add(CardView(c));
        _cards.Children.Add(Text($"Suggested by {meta} · AI-written, check before acting", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
    }

    private UIElement CardView(ActionCard c)
    {
        var accent = c.Priority switch
        {
            "high" => "SystemFillColorCriticalBrush",
            "low" => "TextFillColorTertiaryBrush",
            _ => "SystemFillColorCautionBrush",
        };

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (c.IssueKey is { } key) top.Children.Add(new TextBlock { Text = key, FontWeight = FontWeights.SemiBold });
        top.Children.Add(Text(c.Person, "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        top.Children.Add(Text(c.Priority, "CaptionTextBlockStyle", accent));

        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(top);
        body.Children.Add(Text(c.Issue, "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        body.Children.Add(Text("→ " + c.Action, "BodyStrongTextBlockStyle"));
        if (c.Comment is { } comment)
        {
            var quote = Text($"“{comment}”", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
            quote.FontStyle = Windows.UI.Text.FontStyle.Italic;
            body.Children.Add(quote);
        }

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new Border { Background = Brush(accent), CornerRadius = new CornerRadius(2) });
        Grid.SetColumn(body, 1);
        row.Children.Add(body);

        var button = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10),
            Background = Brush("CardBackgroundFillColorSecondaryBrush"),
        };
        ToolTipService.SetToolTip(button, c.Comment is null ? "Open in Jira" : "Copy the comment and open in Jira");
        button.Click += async (_, _) => await OpenAsync(c);
        return button;
    }

    private async Task OpenAsync(ActionCard c)
    {
        var s = _host.Settings;
        if (c.Comment is { } comment)
        {
            var package = new DataPackage();
            package.SetText(comment);
            Clipboard.SetContent(package);
            _hint.Text = $"Comment copied. In Jira, paste it, then retype the @{First(c.Person)} so Jira tags them.";
        }
        await Windows.System.Launcher.LaunchUriAsync(new Uri(Url(c, s)));
    }

    private static string Url(ActionCard c, CrewSettings s)
    {
        if (c.IssueKey is { } key) return s.IssueUrl(key);
        var member = s.Team.FirstOrDefault(m => m.DisplayName.Equals(c.Person, StringComparison.OrdinalIgnoreCase));
        var jql = member is null
            ? $"project in ({string.Join(",", s.ProjectKeys)}) ORDER BY updated DESC"
            : $"assignee = \"{member.AccountId}\" AND statusCategory != Done ORDER BY updated DESC";
        return $"{s.JiraBaseUrl.TrimEnd('/')}/issues/?jql={Uri.EscapeDataString(jql)}";
    }

    private static string First(string name) => name.Split([' ', '.', '_'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
}
