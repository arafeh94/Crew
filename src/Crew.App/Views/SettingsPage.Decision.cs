using System.Text.Json;
using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Signals;
using Crew.Core.State;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.SettingsKit;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Settings → Agentic → Models, under the decision model (a decision provider such as Jeff, which hears everything
/// Crew broadcasts): the lead's plain words about the team (the AI turns them into each model's context), the
/// decision rules (which events to act on, which of the provider's models decides, what each answer does), and the
/// latest decisions. Rule cards are kept by rule and changed in place; only adding or removing one adds or removes a card.
/// </summary>
public sealed partial class SettingsPage
{
    private readonly StackPanel _decisionWrap = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _ruleCards = new() { Spacing = 10 };
    private readonly StackPanel _decisionLog = new() { Spacing = 10 };
    private readonly Dictionary<long, FrameworkElement> _logRows = [];
    private readonly TextBlock _noDecisions = Help("Nothing decided yet. Decisions show here as Crew makes them.");
    private readonly TextBlock _writtenFrom = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _rulesHelp = Help("");
    private readonly TextBlock _noRules = Help("No rules yet: the decision model hears everything but acts on nothing.");
    private readonly Dictionary<string, RuleCard> _cards = []; // by rule id
    private List<DecisionRule> _decisionRules = [];
    private Dictionary<string, Dictionary<string, string>> _decisionContexts = [];
    private string _decisionText = "";

    private sealed class RuleCard
    {
        public required Border Root { get; init; }
        public required SearchPicker Model { get; init; }
        public required StackPanel Answers { get; init; }
        public int Turn; // an older read of the model's answers that finishes last is dropped
    }

    private void LoadDecisionSetup()
    {
        _decisionRules = Copy(_s.DecisionRules);
        _decisionContexts = Copy(_s.DecisionContexts);
        _decisionText = _s.DecisionContextText ?? "";
        BuildRuleCards(); // settings read again: the cards show the saved rules
        ShowWrittenFrom();
        ShowDecisionSetup();
    }

    private void SaveDecisionSetup()
    {
        _s.DecisionRules = Copy(_decisionRules);
        _s.DecisionContexts = Copy(_decisionContexts);
        _s.DecisionContextText = _decisionText.Length > 0 ? _decisionText : null;
    }

    private static List<DecisionRule> Copy(IEnumerable<DecisionRule> rules) =>
        rules.Select(r => r with { Events = [.. r.Events], Words = [.. r.Words], Answers = new(r.Answers) }).ToList();

    private static Dictionary<string, Dictionary<string, string>> Copy(Dictionary<string, Dictionary<string, string>> contexts) =>
        contexts.ToDictionary(kv => kv.Key, kv => new Dictionary<string, string>(kv.Value));

    private void TrackDecisionSetup() => Track(
        () => JsonSerializer.Serialize(new { _decisionText, _decisionRules, _decisionContexts }),
        () =>
        {
            var (text, rules, contexts) = (_decisionText, Copy(_decisionRules), Copy(_decisionContexts));
            return () => { _decisionText = text; _decisionRules = Copy(rules); _decisionContexts = Copy(contexts); BuildRuleCards(); ShowWrittenFrom(); };
        });

    private UIElement DecisionSetupPanel()
    {
        var p = Theme.Current;
        _writtenFrom.Foreground = Theme.B(p.Text3);
        var context = new StackPanel { Spacing = 10 };
        context.Children.Add(Caps("Context"));
        context.Children.Add(Help("Every rule's model reads this about your team and your work. Write it once; Crew fills in what each model asks for."));
        context.Children.Add(AiBox("Describe your team and your work in plain words", "Write context", "Couldn't write the context: ",
            async text =>
            {
                _decisionText = text.Trim();
                ShowWrittenFrom();
                var models = _decisionRules.Select(r => r.Model).Where(m => m.Length > 0).Distinct().ToList();
                var failed = new List<string>();
                foreach (var model in models)
                    if (await WriteContextAsync(model) is { } error) failed.Add($"{DecisionEngine.ModelLabel(_decisionProvider, model)}: {error}");
                return failed.Count > 0 ? (null, string.Join("; ", failed))
                    : (models.Count == 0 ? "Saved. Each rule's model gets its context from it." : "Context written.", null);
            }).Root);
        context.Children.Add(_writtenFrom);

        var add = CrewButton("\uE710", "New rule", primary: true);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 10, 0, 0);
        add.Click += (_, _) => AddRule();
        _rulesHelp.Margin = new Thickness(0, 0, 0, 10);

        _decisionWrap.Children.Add(SectionLabel("Decision setup"));
        _decisionWrap.Children.Add(Card(context));
        _decisionWrap.Children.Add(SectionLabel("Decision rules"));
        _decisionWrap.Children.Add(_rulesHelp);
        _decisionWrap.Children.Add(_noRules);
        _decisionWrap.Children.Add(_ruleCards);
        _decisionWrap.Children.Add(add);
        _decisionWrap.Children.Add(SectionLabel("Recent decisions"));
        _decisionWrap.Children.Add(Card(_decisionLog));
        _decisionWrap.Loaded += (_, _) => { _host.Decisions.Decided += ShowLog; ShowLog(); };
        _decisionWrap.Unloaded += (_, _) => _host.Decisions.Decided -= ShowLog;
        BuildRuleCards();
        ShowWrittenFrom();
        ShowDecisionSetup();
        return _decisionWrap;
    }

    /// <summary>Shows the setup when a decision provider is chosen, and gives the rules its models.</summary>
    private void ShowDecisionSetup()
    {
        var on = _decisionProvider.Length > 0 && _decisionProvider != DecisionGuideTag;
        _decisionWrap.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        _rulesHelp.Text = $"Everything Crew does or notices goes to {_decisionProvider}. A rule says which of it to act on, which model decides, " +
            "and what each answer does. Its pick comes first: it replaces what your notification rules would do.";
        foreach (var (id, card) in _cards)
            if (_decisionRules.FirstOrDefault(r => r.Id == id) is { } rule) FillModels(card, rule);
    }

    private void ShowWrittenFrom()
    {
        _writtenFrom.Text = _decisionText.Length > 0 ? $"You wrote: “{_decisionText}”" : "";
        _writtenFrom.Visibility = _decisionText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The lead's words → one model's context fields (by the AI chain). Null when written, else the error.</summary>
    private async Task<string?> WriteContextAsync(string model)
    {
        if (_decisionText.Length == 0 || _decisionProvider.Length == 0) return null;
        try
        {
            var f = await _host.Decisions.FunctionAsync(_decisionProvider, model, CancellationToken.None);
            var (context, error) = await _host.WriteDecisionContextAsync(_decisionText, f, CancellationToken.None);
            if (context is null) return error;
            _decisionContexts[model] = context;
            return null;
        }
        catch (Exception ex) { return ex is HttpRequestException ? RelayClient.NotRunning : ex.Message; }
    }

    /// <summary>A rule's new model gets its context from the words already written (failures go to the log).</summary>
    private async Task WriteContextQuietlyAsync(string model)
    {
        if (await WriteContextAsync(model) is { } error) Log.Write($"decision context for {model}: {error}");
    }

    // ------------------------------------------------------------------ rules

    private void BuildRuleCards()
    {
        _ruleCards.Children.Clear();
        _cards.Clear();
        foreach (var rule in _decisionRules) _ruleCards.Children.Add(RuleCardFor(rule));
        _noRules.Visibility = _decisionRules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddRule()
    {
        var rule = new DecisionRule { Events = [SignalKinds.Comment] };
        _decisionRules.Add(rule);
        _ruleCards.Children.Add(RuleCardFor(rule));
        _noRules.Visibility = Visibility.Collapsed;
    }

    private void RemoveRule(string id)
    {
        _decisionRules.RemoveAll(r => r.Id == id);
        if (_cards.Remove(id, out var card)) _ruleCards.Children.Remove(card.Root);
        _noRules.Visibility = _decisionRules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Update(string id, Func<DecisionRule, DecisionRule> change)
    {
        var i = _decisionRules.FindIndex(r => r.Id == id);
        if (i >= 0) _decisionRules[i] = change(_decisionRules[i]);
    }

    /// <summary>One rule: "When [event] containing [words]", "ask [model]", then what its answers do.</summary>
    private Border RuleCardFor(DecisionRule rule)
    {
        var id = rule.Id;
        var on = Switch(new ToggleSwitch { IsOn = rule.Enabled }, "Rule on");
        on.Toggled += (_, _) => Update(id, r => r with { Enabled = on.IsOn });

        var events = new SearchPicker("\uE81C", "Search events") { Placeholder = "any event" };
        events.Set([new SearchPicker.Choice("", "any event"), .. SignalKinds.All.Select(k => new SearchPicker.Choice(k.Key, k.Label))], rule.Events.FirstOrDefault() ?? "");
        events.Changed += tag => Update(id, r => r with { Events = tag.Length > 0 ? [tag] : [] });

        var words = RulesEditor.WordChip(new TextBox { Text = string.Join(", ", rule.Words), PlaceholderText = "any words" });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(words, "Words, separated by commas");
        words.TextChanged += (_, _) => Update(id, r => r with
        {
            Words = words.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        });

        var delete = CrewButton("\uE74D", "Delete", text: true);
        delete.VerticalAlignment = VerticalAlignment.Top;
        delete.Click += (_, _) => RemoveRule(id);

        var when = new PullRequestsPage.WrapRow { Spacing = 8, LineSpacing = 8, Children = { Lead("When"), events.Root, Lead("containing"), words } };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(on);
        Grid.SetColumn(when, 1);
        head.Children.Add(when);
        Grid.SetColumn(delete, 2);
        head.Children.Add(delete);

        var model = new SearchPicker("\uE8FB", "Search models") { Placeholder = "pick a model" };
        var answers = new StackPanel { Spacing = 8 };
        var card = new RuleCard
        {
            Root = Card(new StackPanel
            {
                Spacing = 12,
                Children = { head, new PullRequestsPage.WrapRow { Spacing = 8, LineSpacing = 8, Children = { Lead("ask"), model.Root } }, answers },
            }),
            Model = model,
            Answers = answers,
        };
        model.Changed += tag =>
        {
            Update(id, r => r with { Model = tag, Answers = [] });
            _ = ShowAnswersAsync(id);
            if (_decisionText.Length > 0 && !_decisionContexts.ContainsKey(tag)) _ = WriteContextQuietlyAsync(tag);
        };
        _cards[id] = card;
        FillModels(card, rule);
        _ = ShowAnswersAsync(id);
        return card.Root;
    }

    /// <summary>The decision provider's models, in words; the rule's own stays listed when Relay no longer has it.</summary>
    private void FillModels(RuleCard card, DecisionRule rule)
    {
        var models = _decisionChoices.Where(c => string.Equals(c.Provider, _decisionProvider, StringComparison.OrdinalIgnoreCase) && c.Model is not null)
            .Select(c => new SearchPicker.Choice(c.Model!, DecisionEngine.ModelLabel(c.Provider, c.Model))).ToList();
        if (rule.Model.Length > 0 && models.All(m => m.Tag != rule.Model))
            models.Insert(0, new SearchPicker.Choice(rule.Model, DecisionEngine.ModelLabel(_decisionProvider, rule.Model)));
        card.Model.Set(models, rule.Model);
    }

    /// <summary>
    /// What the rule's model answers: Crew's actions (it chooses one), or answers of its own, each with the action it
    /// means here (none: nothing is done).
    /// </summary>
    private async Task ShowAnswersAsync(string id)
    {
        if (!_cards.TryGetValue(id, out var card) || _decisionRules.FirstOrDefault(r => r.Id == id) is not { } rule) return;
        var turn = ++card.Turn;
        card.Answers.Children.Clear();
        if (rule.Model.Length == 0 || _decisionProvider.Length == 0) return;
        card.Answers.Children.Add(SkeletonLines(1));
        DecisionFunction f;
        try { f = await _host.Decisions.FunctionAsync(_decisionProvider, rule.Model, CancellationToken.None); }
        catch (Exception ex)
        {
            if (turn != card.Turn) return;
            card.Answers.Children.Clear();
            card.Answers.Children.Add(Help("Couldn't read what it answers: " + (ex is HttpRequestException ? RelayClient.NotRunning : ex.Message)));
            return;
        }
        if (turn != card.Turn) return;
        card.Answers.Children.Clear();
        if (f.TakesActions)
        {
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(0, 0, 0, 10) };
            foreach (var a in DecisionSetup.Options(f, DecisionSetup.Actions)) chips.Children.Add(RulesEditor.TagChip("\uE7C1", a.Label));
            card.Answers.Children.Add(Lead("and does what it chooses of"));
            card.Answers.Children.Add(Sideways(chips));
            return;
        }
        card.Answers.Children.Add(Lead("and when it answers"));
        foreach (var answer in f.FixedOptions.Count > 0 ? f.FixedOptions : ["true", "false"])
        {
            var pick = new SearchPicker("\uE7C1", "Search actions") { Placeholder = "do nothing" };
            pick.Set([new SearchPicker.Choice("", "do nothing"), .. DecisionSetup.Actions.Select(a => new SearchPicker.Choice(a.Key, a.Label))],
                rule.Answers.GetValueOrDefault(answer) ?? "");
            pick.Changed += tag => Update(id, r =>
            {
                var map = new Dictionary<string, string>(r.Answers);
                if (tag.Length > 0) map[answer] = tag; else map.Remove(answer);
                return r with { Answers = map };
            });
            var said = answer switch { "true" => "yes", "false" => "no", _ => answer.Replace('_', ' ').Replace('-', ' ') };
            card.Answers.Children.Add(new PullRequestsPage.WrapRow
            {
                Spacing = 8, LineSpacing = 8,
                Children = { RulesEditor.TagChip("\uE73E", said), Lead("→"), pick.Root },
            });
        }
    }

    // ------------------------------------------------------------------ the log

    /// <summary>The latest decisions, newest first: rows kept by decision and moved, not rebuilt.</summary>
    private void ShowLog()
    {
        IReadOnlyList<StateStore.Decision> list;
        try { list = _host.State.Decisions(15); }
        catch (Exception ex) { Log.Write("decision log: " + ex.Message); return; }
        var ids = list.Select(d => d.Id).ToHashSet();
        foreach (var gone in _logRows.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            _decisionLog.Children.Remove(_logRows[gone]);
            _logRows.Remove(gone);
        }
        if (list.Count == 0)
        {
            if (!_decisionLog.Children.Contains(_noDecisions)) _decisionLog.Children.Add(_noDecisions);
            return;
        }
        _decisionLog.Children.Remove(_noDecisions);
        for (var i = 0; i < list.Count; i++)
        {
            if (!_logRows.TryGetValue(list[i].Id, out var row)) _logRows[list[i].Id] = row = LogRow(list[i]);
            var at = _decisionLog.Children.IndexOf(row);
            if (at == i) continue;
            if (at >= 0) _decisionLog.Children.RemoveAt(at);
            _decisionLog.Children.Insert(Math.Min(i, _decisionLog.Children.Count), row);
        }
    }

    private FrameworkElement LogRow(StateStore.Decision d)
    {
        var p = Theme.Current;
        var model = DecisionEngine.ModelLabel(_decisionProvider, d.Model);
        var sure = d.Confidence is { } c ? $" ({c:P0} sure)" : "";
        var what = d.Error is { } error ? $"{model} couldn't decide: {error}"
            : d.Action is { } action ? $"{model} answered “{d.Answer}”{sure} → {DecisionEngine.Label(action)}"
            : $"{model} answered “{d.Answer}”{sure} → nothing done (not sure enough, or no action for it)";
        return new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = d.Title, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.B(p.Text1) },
                new TextBlock
                {
                    Text = $"{d.At.ToLocalTime():MMM d, HH:mm} · {SignalKinds.Label(d.Kind)} · {what}",
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Theme.B(d.Error is null ? p.Text3 : p.Critical),
                },
            },
        };
    }

    // ------------------------------------------------------------------ pieces

    /// <summary>A row that scrolls sideways instead of wrapping (a model can have dozens of answers).</summary>
    private static ScrollViewer Sideways(UIElement row) => new()
    {
        Content = row,
        HorizontalScrollMode = ScrollMode.Enabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    private static TextBlock Lead(string text) => new()
    {
        Text = text,
        FontSize = 14,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Theme.B(Theme.Current.Text2),
    };

    private static TextBlock Caps(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11.5,
        CharacterSpacing = 60,
        Foreground = Theme.B(Theme.Current.Text2),
    };
}
