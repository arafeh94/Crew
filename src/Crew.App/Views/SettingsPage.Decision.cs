using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.SettingsKit;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Settings → Agentic → Models, when the decision model is a decision function (Jeff, a Relay decision provider):
/// a card in the look of a notification rule. Crew supplies the actions the function chooses between; the lead
/// describes the situation in plain words and the AI chain (through Relay) turns them into the context fields the
/// function asks for, which stay editable. Relay's `describe` says which fields those are.
/// </summary>
public sealed partial class SettingsPage
{
    private readonly StackPanel _decisionWrap = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _decisionCard = new() { Spacing = 12 };
    private DecisionFunction? _decisionFn;
    private string? _decisionFnFor; // the pick (its Id) _decisionFn describes
    private Dictionary<string, string> _decisionContext = [];
    private string? _decisionContextFor; // the pick the fields were written for: fields differ per function
    private string _decisionText = "";
    private readonly TextBlock _writtenFrom = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private int _describing; // an older describe that finishes last is dropped

    private void LoadDecisionSetup()
    {
        _decisionContext = new(_s.DecisionContext);
        _decisionContextFor = _s.DecisionContextFor;
        _decisionText = _s.DecisionContextText ?? "";
    }

    private void SaveDecisionSetup()
    {
        _s.DecisionContextText = _decisionText.Length > 0 ? _decisionText : null;
        _s.DecisionContext = new(_decisionContext);
        _s.DecisionContextFor = _decisionContext.Count > 0 || _decisionText.Length > 0 ? _decisionContextFor : null;
    }

    private void TrackDecisionSetup() => Track(
        () => $"{_decisionContextFor}\n{_decisionText}\n{string.Join("\n", _decisionContext.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value))}",
        () =>
        {
            var (text, context, forId) = (_decisionText, new Dictionary<string, string>(_decisionContext), _decisionContextFor);
            return () => { _decisionText = text; _decisionContext = new(context); _decisionContextFor = forId; ShowContext(); };
        });

    private UIElement DecisionSetupPanel()
    {
        var p = Theme.Current;
        _writtenFrom.Foreground = Theme.B(p.Text3);
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.B(p.Border),
            Background = Theme.B(p.Page),
            Padding = new Thickness(16, 14, 16, 16),
            Child = _decisionCard,
        };
        _decisionWrap.Children.Add(SectionLabel("Decision setup"));
        _decisionWrap.Children.Add(card);
        return _decisionWrap;
    }

    /// <summary>Shows the setup when the pick is a decision function, reading what it needs (once per pick).</summary>
    private async Task ShowDecisionSetupAsync()
    {
        if (_decisionPick is not { Provider: { } provider, Model: { } model } pick || _decisionChoices.All(c => Id(c) != pick.Id))
        {
            _decisionWrap.Visibility = Visibility.Collapsed;
            return;
        }
        _decisionWrap.Visibility = Visibility.Visible;
        if (_decisionFnFor == pick.Id) return; // already built for this function
        var turn = ++_describing;
        _decisionCard.Children.Clear();
        _decisionCard.Children.Add(SkeletonLines(3));
        DecisionFunction? fn;
        try
        {
            var key = EnteredRelayKey() ?? "";
            var described = await Task.Run(async () =>
            {
                await using var relay = new RelayClient(RelayClient.DefaultEndpoint, key);
                return await relay.DescribeAsync(provider, model, CancellationToken.None);
            });
            fn = DecisionSetup.Parse(described) ?? throw new InvalidOperationException("Relay's answer doesn't describe a decision function");
        }
        catch (Exception ex)
        {
            if (turn != _describing) return;
            _decisionWrap.Visibility = Visibility.Collapsed;
            Toast(_decisionModel.Root as FrameworkElement ?? _decisionWrap, $"Couldn't read what {model} needs: {(ex is HttpRequestException ? RelayClient.NotRunning : ex.Message)}", error: true);
            return;
        }
        if (turn != _describing || _decisionPick?.Id != pick.Id) return; // the pick changed meanwhile
        _decisionFn = fn;
        _decisionFnFor = pick.Id;
        if (_decisionContextFor != pick.Id) // another function's fields don't carry over; the words do
        {
            _decisionContext = [];
            _decisionContextFor = pick.Id;
        }
        BuildDecisionCard(fn);
    }

    /// <summary>The card for one function: what it decides between (one scrolling line), then the lead's own
    /// description of the situation (the AI turns it into what the function needs). Built once per function.</summary>
    private void BuildDecisionCard(DecisionFunction f)
    {
        _decisionCard.Children.Clear();

        // What it decides between: one line that scrolls sideways (a function can have dozens of answers).
        IEnumerable<string> answers = f.TakesActions ? DecisionSetup.Options(f, DecisionSetup.Actions).Select(a => a.Label)
            : f.FixedOptions.Count > 0 ? f.FixedOptions.Select(o => o.Replace('_', ' ').Replace('-', ' '))
            : ["yes", "no"];
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(0, 0, 0, 10) };
        foreach (var a in answers) row.Children.Add(RulesEditor.TagChip(f.TakesActions ? "\uE7C1" : "\uE73E", a));
        _decisionCard.Children.Add(Caps("Decides between"));
        _decisionCard.Children.Add(new ScrollViewer
        {
            Content = row,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        if (f.Context.Count == 0) return; // nothing to describe

        _decisionCard.Children.Add(Caps("Context"));
        _decisionCard.Children.Add(AiBox(
            "Describe your team and your work in plain words",
            "Write context", "Couldn't write the context: ",
            async text =>
            {
                if (_decisionFn is not { } fn || _decisionFnFor is null) return (null, "pick the decision model again");
                var (context, error) = await _host.WriteDecisionContextAsync(text, fn, CancellationToken.None);
                if (context is null) return (null, error);
                _decisionText = text.Trim();
                _decisionContextFor = _decisionFnFor;
                foreach (var (name, value) in context) _decisionContext[name] = value;
                ShowContext();
                return ("Context written.", null);
            }).Root);
        _decisionCard.Children.Add(_writtenFrom);
        ShowContext();
    }

    /// <summary>Shows the saved description under the box (in place: no rebuild).</summary>
    private void ShowContext()
    {
        _writtenFrom.Text = _decisionText.Length > 0 ? $"You wrote: “{_decisionText}”" : "";
        _writtenFrom.Visibility = _decisionText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static TextBlock Caps(string text)
    {
        var t = Text(text.ToUpperInvariant(), "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        t.CharacterSpacing = 60;
        return t;
    }
}
