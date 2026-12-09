using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>AI action cards: what to follow up on, with a ready comment. Click = copy comment + open Jira.</summary>
public sealed class ActionsPanel
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _cards = new() { Spacing = 8 };
    private readonly Button _generate = IconButton("\uE945", "Suggest actions");

    private readonly TextBlock _hint = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");

    public ActionsPanel()
    {
        _generate.Click += async (_, _) => await GenerateAsync();
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("AI suggested actions", "SubtitleTextBlockStyle"));
        Grid.SetColumn(_generate, 2);
        header.Children.Add(_generate);
        Root = Card(new StackPanel { Spacing = 12, Children = { header, _hint, _cards } });

        Action<BriefOutcome> brief = o => App.RunOnUi(() => Show(o));
        Action stored = () => App.RunOnUi(ShowStored);
        _host.BriefChanged += brief;
        _host.ActionTaken += stored;
        _host.AiCacheCleared += stored;
        _unhook = () => { _host.BriefChanged -= brief; _host.ActionTaken -= stored; _host.AiCacheCleared -= stored; };
        SetHint("");
        ShowStored();
    }

    private readonly Action _unhook;

    /// <summary>Stops listening to Crew's events: the window that owns the panel closed (a theme change makes a new one).</summary>
    public void Unhook() => _unhook();

    public UIElement Root { get; }

    /// <summary>The hint line takes no space when empty (no gap under the title).</summary>
    private void SetHint(string text)
    {
        _hint.Text = text;
        _hint.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Fills the New issue box (set by the window).</summary>
    public Action<string, TeamMember?>? NewTaskFor { get; set; }


    private async Task GenerateAsync(bool force = false)
    {
        _generate.IsEnabled = false;
        _cards.Children.Clear();
        SetHint("");
        _cards.Children.Add(new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = Brush("CrewDivider"), Padding = new Thickness(12, 10, 12, 10), Child = new StackPanel { Spacing = 6, Children = { Bone(60, 10), SkeletonLines(2, 12, 0.7) } } });
        _cards.Children.Add(SkeletonCards(3));
        try { await _host.GenerateBriefAsync(CancellationToken.None, force); }
        catch (Exception ex) { Show(new BriefOutcome(null, null, null, "Actions unavailable: " + ex.Message)); }
        finally
        {
            _generate.IsEnabled = true;

        }
    }

    private void ShowStored()
    {
        if (_host.LastBrief() is { } b) Render(b.Brief, $"{b.Provider}/{b.Model} · {b.At.ToLocalTime():ddd HH:mm}", b.At);
        else
        {
            _cards.Children.Clear();
            SetHint("");
            _cards.Children.Add(Text("No actions yet. Click Suggest actions, or wait for the daily run.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        }
    }

    private void Show(BriefOutcome o)
    {
        if (o.Brief is { } b)
        {
            var at = o.At ?? DateTimeOffset.Now;
            Render(b, $"{o.Provider}/{o.Model} · {at.ToLocalTime():ddd HH:mm}", at, o.Cached);
            return;
        }
        _cards.Children.Clear();
        SetHint("");
        _cards.Children.Add(Text(o.Unavailable ?? "Actions unavailable", "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
    }

    /// <summary>The action that carried out each card of the brief on screen (absent while the card is still open).</summary>
    private readonly Dictionary<ActionCard, Crew.Core.State.ActionTaken> _taken = new(ReferenceEqualityComparer.Instance);

    private void Render(ActionBrief b, string meta, DateTimeOffset suggestedAt, bool cached = false)
    {
        _cards.Children.Clear();
        SetHint("");
        _cards.Children.Add(SummaryCallout(b.Headline));
        // Cards carried out since the AI wrote them (the reply, move or assign they asked for) leave the list and wait
        // under a collapsed "Done" section. An older action doesn't count: the AI saw it and still asked.
        _taken.Clear();
        foreach (var c in b.Cards)
            if (Crew.Core.Ai.CardDone.For(c, _host.State.Actions(Crew.Core.State.ActionTaken.TargetOf(c.IssueKey, c.Person), suggestedAt), suggestedAt) is { } t)
                _taken[c] = t;
        var done = b.Cards.Where(_taken.ContainsKey).ToList();
        var open = b.Cards.Except(done).ToList();
        if (open.Count == 0)
            _cards.Children.Add(Text(done.Count > 0 ? "All done. Nothing else needs you right now." : "Nothing needs you right now.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        foreach (var c in open) _cards.Children.Add(CardView(c));
        if (done.Count > 0) _cards.Children.Add(DoneSection(done));
        if (cached)
        {
            var again = new HyperlinkButton { Content = "Ask AI again", Padding = new Thickness(0), FontSize = 12 };
            again.Click += async (_, _) => await GenerateAsync(force: true);
            _cards.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { Text($"Nothing changed since {meta}: showing the saved suggestions.", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"), again },
            });
        }
        else _cards.Children.Add(Text($"Suggested by {meta} · AI-written, check before acting", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
    }

    private bool _doneOpen; // the Done section stays open across redraws once opened

    /// <summary>"Done (3)": a collapsed list of the cards already acted on, opened on click.</summary>
    private UIElement DoneSection(IReadOnlyList<ActionCard> done)
    {
        var list = new StackPanel { Spacing = 8, Visibility = _doneOpen ? Visibility.Visible : Visibility.Collapsed };
        var link = new HyperlinkButton { Padding = new Thickness(0) };
        void SetLink() => link.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new FontIcon { Glyph = _doneOpen ? "\uE70E" : "\uE70D", FontSize = 11 }, new TextBlock { Text = $"Done ({done.Count})" } },
        };
        SetLink();
        var filled = false;
        void Fill()
        {
            if (filled) return;
            filled = true;
            foreach (var c in done) list.Children.Add(CardView(c));
        }
        if (_doneOpen) Fill();
        link.Click += (_, _) =>
        {
            _doneOpen = !_doneOpen;
            if (_doneOpen) Fill();
            list.Visibility = _doneOpen ? Visibility.Visible : Visibility.Collapsed;
            SetLink();
        };
        return new StackPanel { Spacing = 8, Children = { link, list } };
    }

    // Fixed colours so the ranking reads the same in light and dark themes (theme "critical" is pale pink in dark).
    /// <summary>A soft pill (tinted background, coloured text): priority, done tags, health.</summary>
    private static Border Pill(string text, string hex) => MergeDialog.Pill(text, Theme.Soft(hex), Theme.B(Theme.TextOn(hex)), caps: false);

    /// <summary>The AI's one-line summary of all cards: a quiet neutral block in the theme's surface colour.</summary>
    private static UIElement SummaryCallout(string text) => new Border
    {
        Background = Brush("CrewPageBackground"),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(14, 10, 14, 11),
        Child = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = "SUMMARY", FontSize = 10.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 80, Foreground = Brush("TextFillColorTertiaryBrush") },
                Highlighted(text),
            },
        },
    };
    private UIElement CardView(ActionCard c)
    {
        var priorityHex = Theme.Priority(c.Priority);
        var barWidth = c.Priority == "high" ? 5.0 : 3.0;
        var brush = Theme.B(priorityHex);

        // Header: key · person (trims) · pills. A grid, not a horizontal stack, so the pills never run off the card.
        var top = new Grid { ColumnSpacing = 8 };
        void Add(FrameworkElement e, GridLength width)
        {
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            Grid.SetColumn(e, top.ColumnDefinitions.Count - 1);
            top.Children.Add(e);
        }
        if (c.IssueKey is { } key)
        {
            // The key opens the issue in a popup under it (the shared IssueDialog); the rest of the card opens the actions.
            var jump = new HyperlinkButton
            {
                Content = new TextBlock { Text = key, FontWeight = FontWeights.SemiBold },
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            jump.Click += (_, _) => IssueDialog.Show(jump, key);
            Add(jump, GridLength.Auto);
        }
        var person = Text(c.Person, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        person.VerticalAlignment = VerticalAlignment.Center;
        person.TextWrapping = TextWrapping.NoWrap;
        person.TextTrimming = TextTrimming.CharacterEllipsis;
        Add(person, new GridLength(1, GridUnitType.Star));
        Add(Pill(c.Priority.ToUpperInvariant(), priorityHex), GridLength.Auto);

        if (_taken.TryGetValue(c, out var taken)) Add(TakenPill(taken), GridLength.Auto);

        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(top);
        body.Children.Add(Highlighted(c.Issue, "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        var action = Highlighted("→ " + c.Action, "BodyStrongTextBlockStyle");
        if (c.Priority == "low") action.Foreground = Brush("TextFillColorSecondaryBrush");
        body.Children.Add(action);
        if ((c.Comment ?? c.Actions?.FirstOrDefault(a => a.Comment is not null)?.Comment) is { } comment)
        {
            var quote = Text($"“{comment}”", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
            quote.FontStyle = Windows.UI.Text.FontStyle.Italic;
            body.Children.Add(quote);
        }

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(barWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new Border { Background = brush, CornerRadius = new CornerRadius(2) });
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
        // Calm hover: the card keeps its colour (the default hover fill flashed); only a thin border shows.
        var cardBrush = Brush("CardBackgroundFillColorSecondaryBrush");
        button.Resources["ButtonBackgroundPointerOver"] = cardBrush;
        button.Resources["ButtonBackgroundPressed"] = cardBrush;
        button.Resources["ButtonBorderBrushPointerOver"] = Brush("CrewDivider");
        button.Resources["ButtonBorderBrushPressed"] = Brush("CrewDivider");
        button.Resources["ButtonForegroundPointerOver"] = Brush("TextFillColorPrimaryBrush");
        button.Resources["ButtonForegroundPressed"] = Brush("TextFillColorPrimaryBrush");
        if (c.Priority == "high")
        {
            button.BorderBrush = Theme.B(priorityHex, 0x70);
            button.BorderThickness = new Thickness(1);
        }

        button.Flyout = ActionFlyout(c, button);
        if (taken is not null) button.Opacity = 0.6;
        return button;
    }


    private static Border TakenPill(Crew.Core.State.ActionTaken t) => ActionControls.TakenPill(t);

    /// <summary>Click on a card: only the actions the AI chose for it (validated), plus a link to the issue tab.</summary>
    private Flyout ActionFlyout(ActionCard c, FrameworkElement card)
    {
        var flyout = new Flyout { FlyoutPresenterStyle = ActionControls.WideFlyout() };
        var panel = new StackPanel { Spacing = 16, Width = 540 };

        // Header: "KEY – Title" on the left; who's on it and the priority on the right.
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = c.IssueKey is { } k ? IssueTitle(k, flyout) : Text(c.Person, "BodyStrongTextBlockStyle");
        ((FrameworkElement)left).VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top };
        if (c.IssueKey is not null) right.Children.Add(ActionControls.Chip(c.Person));
        right.Children.Add(Pill(c.Priority.ToUpperInvariant(), Theme.Priority(c.Priority)));
        Grid.SetColumn(right, 1);
        header.Children.Add(right);

        var title = Highlighted(c.Action, "SubtitleTextBlockStyle");
        title.FontSize = 18;
        var why = Highlighted(c.Issue, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        panel.Children.Add(header);
        panel.Children.Add(new Border { Height = 1, Background = Brush("CrewDivider"), Margin = new Thickness(0, -4, 0, -4) });
        panel.Children.Add(new StackPanel { Spacing = 6, Children = { title, why } });

        var person = ActionControls.Member(c.Person);
        var first = true;
        foreach (var a in c.Actions ?? [])
        {
            var spec = new ActionSpec(a.Type, a.Label, null, a.Comment, a.Transition, ActionControls.Member(a.Assignee));
            panel.Children.Add(ActionControls.Build(spec, c.IssueKey, person, msg =>
            {
                flyout.Hide();
                SetHint(msg);
            }, NewTaskFor, primary: first));
            first = false;
        }
        if (first) panel.Children.Add(Text("No action available for this card.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));

        // Footer: the issue link on the left; Dismiss (quiet, away from the main action) on the right.
        panel.Children.Add(new Border { Height = 1, Background = Brush("CrewDivider"), Margin = new Thickness(0, 2, 0, 0) });
        var footer = new Grid { ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (c.IssueKey is { } key)
        {
            var details = new HyperlinkButton
            {
                Padding = new Thickness(0),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { new FontIcon { Glyph = "\uE8A7", FontSize = 13 }, new TextBlock { Text = $"Show {key}" } },
                },
            };
            // The issue in a popup at the card (the shared IssueDialog, its open button gives the full tab), once this popup
            // has closed: the link goes with it, and a popup anchored to it would close at once.
            details.Click += (_, _) =>
            {
                void Open(object? s, object e) { flyout.Closed -= Open; IssueDialog.Show(card, key); }
                flyout.Closed += Open;
                flyout.Hide();
            };
            details.VerticalAlignment = VerticalAlignment.Center;
            footer.Children.Add(details);
        }
        var target = Crew.Core.State.ActionTaken.TargetOf(c.IssueKey, c.Person);
        if (_host.State.LastAction(target, DateTimeOffset.UtcNow.AddDays(-Crew.Core.State.ActionTaken.ShowForDays)) is null)
        {
            var dismiss = CrewButton("\uE711", "Dismiss", text: true);
            dismiss.VerticalAlignment = VerticalAlignment.Center;
            dismiss.Click += (_, _) => { flyout.Hide(); _host.MarkActionDone(target, "Dismissed"); };
            Grid.SetColumn(dismiss, 1);
            footer.Children.Add(dismiss);
        }
        if (footer.Children.Count > 0) panel.Children.Add(footer);
        else panel.Children.RemoveAt(panel.Children.Count - 1); // no footer: drop its divider
        flyout.Content = panel;
        return flyout;
    }
    /// <summary>
    /// "KEY – Title", so the lead knows what the card is about. The title comes from the board when the issue is
    /// there, else from Jira the first time the card opens (a skeleton line meanwhile).
    /// </summary>
    private UIElement IssueTitle(string key, Flyout flyout)
    {
        var summary = new Microsoft.UI.Xaml.Documents.Run { Foreground = Brush("TextFillColorSecondaryBrush"), FontWeight = FontWeights.Normal };
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = key });
        text.Inlines.Add(summary);
        // Stretching holder: gives the text a finite width, so a long title wraps instead of running under the chips.
        var holder = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsTabStop = false,
        };

        var known = _host.State.LoadBoard().FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Summary;
        if (known is not null) { summary.Text = " \u2013 " + known; holder.Content = text; return holder; }

        var loading = new Grid { ColumnSpacing = 10 };
        loading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        loading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var bone = Bone(180, 12);
        bone.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(bone, 1);
        loading.Children.Add(text);
        loading.Children.Add(bone);
        holder.Content = loading;
        var asked = false;
        flyout.Opening += async (_, _) =>
        {
            if (asked) return;
            asked = true;
            try
            {
                var issue = await _host.Jira.GetIssueAsync(key, CancellationToken.None);
                summary.Text = " \u2013 " + issue.Summary;
            }
            catch (Exception) { } // the key alone still works
            loading.Children.Clear();
            holder.Content = text;
        };
        return holder;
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
}