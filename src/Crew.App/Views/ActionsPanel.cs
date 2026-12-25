using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Issues;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>AI action cards: what the person using Crew should do next on their own issues, with the buttons to do it.</summary>
public sealed class ActionsPanel
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _cards = new() { Spacing = 8 };
    private readonly Button _generate = IconButton("\uE945", "Suggest actions");

    private readonly TextBlock _hint = Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text2));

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
            _cards.Children.Add(Text("No actions yet. Click Suggest actions, or wait for the daily run.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)));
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
        _cards.Children.Add(Text(o.Unavailable ?? "Actions unavailable", "BodyTextBlockStyle", Theme.B(Theme.Current.Warning)));
    }

    /// <summary>The action that carried out each card of the brief on screen (absent while the card is still open).</summary>
    private readonly Dictionary<ActionCard, Crew.Core.State.ActionTaken> _taken = new(ReferenceEqualityComparer.Instance);

    private void Render(ActionBrief b, string meta, DateTimeOffset suggestedAt, bool cached = false)
    {
        _cards.Children.Clear();
        SetHint("");
        if (b.Headline.Length > 0) _cards.Children.Add(SummaryCallout(b.Headline));
        // Cards acted on since the AI wrote them (any reply, move or assign on the issue: a card has buttons for all of
        // them) leave the list and wait under a collapsed "Done" section. An older action doesn't count: the AI saw it and still asked.
        _taken.Clear();
        foreach (var c in b.Cards)
            if (_host.State.Actions(Crew.Core.State.ActionTaken.TargetOf(c.IssueKey, c.Person), suggestedAt).FirstOrDefault(a => a.Kind is "comment" or "moved" or "assigned" or "unassigned" or "done") is { } t)
                _taken[c] = t;
        var done = b.Cards.Where(_taken.ContainsKey).ToList();
        var open = b.Cards.Except(done).ToList();
        if (open.Count == 0)
            _cards.Children.Add(Text(done.Count > 0 ? "All done. Nothing else needs you right now." : "Nothing needs you right now.", "BodyTextBlockStyle", Theme.B(Theme.Current.Text2)));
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
                Children = { Text($"Nothing changed since {meta}: showing the saved suggestions.", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text3)), again },
            });
        }
        else if (b.Cards.Count > 0) _cards.Children.Add(Text($"Suggested by {meta} · AI-written, check before acting", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text3)));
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
                new TextBlock { Text = "SUMMARY", FontSize = 10.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 80, Foreground = Theme.B(Theme.Current.Text3) },
                Highlighted(text),
            },
        },
    };
    /// <summary>One card: the issue, the user's role on it, why it needs them, what to do, and the buttons to do it.</summary>
    private UIElement CardView(ActionCard c)
    {
        var key = c.IssueKey!;
        // Header: key · person (trims) · role. A grid, not a horizontal stack, so the role never runs off the card.
        var top = new Grid { ColumnSpacing = 8 };
        void Add(FrameworkElement e, GridLength width)
        {
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            Grid.SetColumn(e, top.ColumnDefinitions.Count - 1);
            top.Children.Add(e);
        }
        var jump = new HyperlinkButton
        {
            Content = new TextBlock { Text = key, FontWeight = FontWeights.SemiBold },
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        jump.Click += (_, _) => IssueDialog.Show(jump, key);
        Add(jump, GridLength.Auto);
        var person = Text(c.Person, "BodyTextBlockStyle", Theme.B(Theme.Current.Text2));
        person.VerticalAlignment = VerticalAlignment.Center;
        person.TextWrapping = TextWrapping.NoWrap;
        person.TextTrimming = TextTrimming.CharacterEllipsis;
        Add(person, new GridLength(1, GridUnitType.Star));
        if (c.Role is { Length: > 0 } role) Add(RolePill(role), GridLength.Auto);
        var done = _taken.TryGetValue(c, out var taken);
        if (done) Add(ActionControls.TakenPill(taken!), GridLength.Auto);

        var body = new StackPanel { Spacing = 5 };
        body.Children.Add(top);
        body.Children.Add(Highlighted(c.Issue, "BodyTextBlockStyle", Theme.B(Theme.Current.Text2)));
        body.Children.Add(Highlighted("→ " + c.Action, "BodyStrongTextBlockStyle"));
        if (c.Actions?.FirstOrDefault(a => a.Comment is not null)?.Comment is { } comment)
        {
            var quote = Text($"“{comment}”", "BodyTextBlockStyle", Theme.B(Theme.Current.Text2));
            quote.FontStyle = Windows.UI.Text.FontStyle.Italic;
            body.Children.Add(quote);
        }
        if (!done) body.Children.Add(Buttons(c, key));
        return new Border
        {
            Background = Theme.B(Theme.Current.Card2),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 13),
            Opacity = done ? 0.6 : 1,
            Child = body,
        };
    }

    /// <summary>"You: QA": the user's role on the issue, as its people field is named in Jira.</summary>
    private static Border RolePill(string role)
    {
        var text = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "You: ", Foreground = Theme.B(Theme.Current.Text2) });
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = role, Foreground = Theme.B(Theme.Current.Text1), FontWeight = FontWeights.SemiBold });
        return new Border { Background = Brush("CrewChipBackground"), CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 2, 9, 3), VerticalAlignment = VerticalAlignment.Center, Child = text };
    }

    /// <summary>
    /// The card's buttons: what the AI suggests first (its best one filled), then the same ones on every card: Reply,
    /// Move, Assign, Open, Dismiss. None changes Jira by itself: each opens the text, a confirmation or a picker first.
    /// </summary>
    private UIElement Buttons(ActionCard c, string key)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
        void Add(string glyph, string label, Action<Button> click, bool primary = false)
        {
            var b = CrewButton(glyph, label, primary);
            b.Click += (_, _) => click(b);
            row.Children.Add(b);
        }
        var replied = false;
        foreach (var a in c.Actions ?? [])
        {
            var first = row.Children.Count == 0;
            var spec = new ActionSpec(a.Type, a.Label, null, a.Comment, a.Transition, ActionControls.Member(a.Assignee));
            switch (a.Type)
            {
                case SupportedActions.Comment when !replied:
                    replied = true;
                    Add("\uE90A", "Reply", b => Reply(b, key, a.Comment), first);
                    break;
                case SupportedActions.Transition: Add("\uE72A", a.Transition!, b => Confirm(b, key, spec), first); break;
                case SupportedActions.Assign: Add("\uE8FA", a.Assignee!, b => Confirm(b, key, spec), first); break;
                case SupportedActions.Unassign: Add("\uE8F8", "Unassign", b => Confirm(b, key, spec), first); break;
            }
        }
        if (!replied) Add("\uE90A", "Reply", b => Reply(b, key, null));
        Add("\uE8AB", "Move", b => _ = MoveAsync(b, key));
        Add("\uE77B", "Assign", b => Assign(b, key));
        Add("\uE8A7", "Open", b => IssueDialog.Show(b, key));
        Add("\uE711", "Dismiss", _ => _host.MarkActionDone(Crew.Core.State.ActionTaken.TargetOf(key, c.Person), "Dismissed"));
        var line = ArrowScroll(row); // one line, whatever the panel's width
        line.Margin = new Thickness(0, 6, 0, 0);
        return line;
    }

    private void Say(string message, bool error = false) => Toast((FrameworkElement)Root, message, error);

    /// <summary>The issue's own comment box in a popup, with the AI's text in it to change before it's sent.</summary>
    private void Reply(Button at, string key, string? text) =>
        Popup(at, done => ActionControls.Build(new ActionSpec(SupportedActions.Comment, "Reply", null, text ?? "", null, null), key, null, done, null, primary: true, bare: true));

    /// <summary>What the button will do, with the button that does it.</summary>
    private void Confirm(Button at, string key, ActionSpec spec) =>
        Popup(at, done => ActionControls.Build(spec, key, null, done, null, primary: true));

    private void Popup(Button at, Func<Action<string>, UIElement> content)
    {
        var flyout = new Flyout { FlyoutPresenterStyle = ActionControls.WideFlyout() };
        flyout.Content = new Border { Width = 460, Child = content(message => { flyout.Hide(); Say(message); }) };
        flyout.ShowAt(at);
    }

    /// <summary>The shared move picker, from the status the issue is in now.</summary>
    private async Task MoveAsync(Button at, string key)
    {
        at.IsEnabled = false;
        try
        {
            var status = (await _host.Jira.GetIssueAsync(key, CancellationToken.None)).Status; // the card can be hours old
            var moves = await _host.MovesAsync(key, status, CancellationToken.None);
            if (MovePicker.Build(key, status, await MovePicker.MenuAsync(key, status, moves)) is not { } pick) { Say(MovePicker.Nowhere(key, status)); return; }
            pick.Changed += async id =>
            {
                try { Say($"{key} moved to {(await _host.TransitionAsync(key, id, CancellationToken.None, moves)).ToStatus}."); }
                catch (Exception ex) { Say($"Couldn't move {key}: {ex.Message}", error: true); }
            };
            pick.OpenAt(at);
        }
        catch (Exception ex) { Say("Couldn't read the next statuses: " + ex.Message, error: true); }
        finally { at.IsEnabled = true; }
    }

    /// <summary>The shared people picker: a pick assigns the issue.</summary>
    private void Assign(Button at, string key)
    {
        var picker = new PeoplePicker(pickGroups: false) { Placeholder = "Assign" };
        picker.Set([], _host.Settings.Team, "");
        picker.Changed += async id =>
        {
            if (_host.Settings.Team.FirstOrDefault(m => m.AccountId == id) is not { } member) return;
            try
            {
                await _host.AssignAsync(key, member, CancellationToken.None);
                Say($"{key} assigned to {PeopleNames.Of(member)}.");
            }
            catch (Exception ex) { Say($"Couldn't assign {key}: {ex.Message}", error: true); }
        };
        picker.OpenAt(at);
    }
}
