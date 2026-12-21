using Crew.App.Services;
using Crew.Core.Changes;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Settings → Notifications: the Inbox rules as sentence cards ("When a notification contains [replied on] and not [bot]
/// → [Move to Focused]"). Each card has a switch, keyword chips edited in place, action chips with a menu, its live match count
/// and a ⋯ menu; clicking a card's empty part opens "Would catch" (its newest matches). Cards are dragged (or
/// Alt+↑/↓) to reorder. Every change is saved at once. New rule puts a draft at the top that saves itself once it has
/// words and an action; the AI's rules arrive as drafts to accept. Rules run top to bottom; every match applies
/// unless one says Stop here.
/// </summary>
public sealed class RulesEditor
{
    private readonly AppHost _host;
    /// <summary>Your name, for the about-me conditions (as the Inbox's Mine tab reads notifications).</summary>
    private string? Me => _host.Settings.MyName();
    private readonly ListView _list = new()
    {
        SelectionMode = ListViewSelectionMode.None,
        CanReorderItems = true,
        CanDragItems = true,
        AllowDrop = true,
        IsItemClickEnabled = false,
    };
    private readonly Dictionary<UIElement, RuleCard> _cards = [];
    private readonly Grid _aiSlot = new();
    private readonly StackPanel _acceptAll = new() { Orientation = Orientation.Horizontal, Spacing = 12, Visibility = Visibility.Collapsed };
    private readonly TextBlock _acceptAllText = Text("", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _recount, _save;

    /// <summary>The newest notifications (up to 500), read once, for the counts and "Would catch".</summary>
    private readonly IReadOnlyList<Crew.Core.State.StateStore.SentToast> _notes;
    private readonly IReadOnlyList<(string Title, string Body)> _texts;

    public FrameworkElement Root { get; }

    /// <summary>New rule: in the header, or for the caller to place when there's no header.</summary>
    public Button NewRuleButton { get; }

    /// <param name="titled">With its own title and subtitle (Settings' tab has them already when false).</param>
    public RulesEditor(AppHost host, bool titled = true)
    {
        _host = host;
        _notes = host.State.Toasts(500);
        _texts = _notes.Select(n => (n.Title, n.Body)).ToList();
        var p = Theme.Current;

        var title = Text("Notification rules", "SubtitleTextBlockStyle");
        var subtitle = Text("Each rule reads as a sentence. Top to bottom, every rule that matches applies, unless one says Stop here. Right-click a notification → Create rule to start one from it.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        subtitle.TextWrapping = TextWrapping.Wrap;
        var add = CrewButton("\uE710", "New rule", primary: true);
        add.VerticalAlignment = VerticalAlignment.Top;
        add.Click += (_, _) => NewRule();
        NewRuleButton = add;
        var head = new Grid { ColumnSpacing = 16 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new StackPanel { Spacing = 4, Children = { title, subtitle } });
        if (titled)
        {
            Grid.SetColumn(add, 1);
            head.Children.Add(add);
        }

        var acceptAll = CrewButton("\uE73E", "Accept all");
        acceptAll.Click += async (_, _) =>
        {
            foreach (var c in Ordered().Where(c => c.FromAi).ToList()) await AcceptAsync(c, quiet: true);
        };
        _acceptAll.Children.Add(_acceptAllText);
        _acceptAll.Children.Add(acceptAll);

        SettingsKit.Plain(_list, 8); // reorders by drag, no scrolling of its own (the Settings page scrolls), no row looks
        _list.DragItemsCompleted += (_, _) => { Recount(); SaveSoon(); };
        _list.KeyDown += OnKey;

        _recount = _list.DispatcherQueue.CreateTimer();
        _recount.Interval = TimeSpan.FromMilliseconds(150);
        _recount.IsRepeating = false;
        _recount.Tick += (_, _) => Recount();
        _save = _list.DispatcherQueue.CreateTimer();
        _save.Interval = TimeSpan.FromMilliseconds(400);
        _save.IsRepeating = false;
        _save.Tick += (_, _) => Save();

        Root = titled ? new StackPanel { Spacing = 12, Children = { head, _aiSlot, _acceptAll, _list } }
            : new StackPanel { Spacing = 12, Children = { _aiSlot, _acceptAll, _list } };
    }

    /// <summary>The AI bar, under the header (Settings' shared AI box).</summary>
    public void SetAiBar(FrameworkElement bar) => _aiSlot.Children.Add(bar);

    /// <summary>The saved rules as cards, in order.</summary>
    public void Load(IEnumerable<InboxRule> rules)
    {
        foreach (var r in rules) Add(new RuleCard(this, r, draft: false, fromAi: false), top: false);
        Recount();
    }

    /// <summary>The rules as they are saved now, in order.</summary>
    public List<InboxRule> Rules() =>
        Ordered().Where(c => !c.Draft).Select(c => c.Current() ?? c.Saved).OfType<InboxRule>().ToList();

    /// <summary>
    /// A draft at the top, open, with the cursor in its first keyword (filled with <paramref name="words"/>, from a
    /// notification's Create rule); it saves itself once it has words and an action.
    /// </summary>
    public void NewRule(string? words = null)
    {
        foreach (var d in Ordered().Where(c => c.Draft && !c.FromAi && c.Current() is null).ToList()) Remove(d); // one at a time
        var card = new RuleCard(this, words is null ? null : new InboxRule(words), draft: true, fromAi: false, noAction: true);
        Add(card, top: true);
        Expand(card);
        card.FocusFirstWord();
        Recount();
    }

    /// <summary>The AI's rules: drafts at the top to Accept, Edit or Dismiss (those already here are left out).</summary>
    public string AddAiDrafts(IReadOnlyList<InboxRule> rules)
    {
        var have = Ordered().Select(c => KeyOf(c.Words())).ToHashSet();
        var fresh = rules.Where(r => have.Add(KeyOf(r.Conditions))).ToList();
        foreach (var r in Enumerable.Reverse(fresh)) Add(new RuleCard(this, r, draft: true, fromAi: true), top: true);
        Recount();
        return fresh.Count == 0 ? "Those rules are already here." : $"{fresh.Count} rule{(fresh.Count == 1 ? "" : "s")} written. Accept the ones you want.";
    }

    // ------------------------------------------------------------------ list

    private IEnumerable<RuleCard> Ordered() => _list.Items.OfType<UIElement>().Select(e => _cards[e]);

    private void Add(RuleCard card, bool top)
    {
        _cards[card.Root] = card;
        if (top) _list.Items.Insert(0, card.Root); else _list.Items.Add(card.Root);
    }

    private void Remove(RuleCard card)
    {
        _list.Items.Remove(card.Root);
        _cards.Remove(card.Root);
        Recount();
    }

    private void Move(RuleCard card, int to)
    {
        var from = _list.Items.IndexOf(card.Root);
        to = Math.Clamp(to, 0, _list.Items.Count - 1);
        if (from < 0 || from == to) return;
        _list.Items.RemoveAt(from);
        _list.Items.Insert(to, card.Root);
        card.FocusCard();
        Recount();
        if (!card.Draft) SaveSoon();
    }

    /// <summary>Only one card shows "Would catch" at a time.</summary>
    private void Expand(RuleCard card)
    {
        foreach (var c in _cards.Values) if (c != card) c.SetExpanded(false);
        card.SetExpanded(!card.Expanded || card.Draft);
        Recount();
    }

    private ListViewItem? ContainerOf(RuleCard card) => _list.ContainerFromItem(card.Root) as ListViewItem;

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        var card = CardOf(e.OriginalSource as DependencyObject);
        if (card is null) return;
        var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var inBox = e.OriginalSource is TextBox;
        if (alt && e.Key is VirtualKey.Up or VirtualKey.Down)
        {
            Move(card, _list.Items.IndexOf(card.Root) + (e.Key == VirtualKey.Up ? -1 : 1));
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape && card.Draft && !card.FromAi)
        {
            Remove(card);
            e.Handled = true;
        }
        else if (e.Key is VirtualKey.Enter or VirtualKey.Space && e.OriginalSource is ListViewItem)
        {
            Expand(card); // the keyboard's click on the card's empty part
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Delete && !inBox)
        {
            _ = DeleteAsync(card, ask: true);
            e.Handled = true;
        }
    }

    private RuleCard? CardOf(DependencyObject? o)
    {
        for (; o is not null; o = VisualTreeHelper.GetParent(o))
        {
            if (o is UIElement u && _cards.TryGetValue(u, out var c)) return c;
            if (o is ListViewItem { Content: UIElement content } && _cards.TryGetValue(content, out var held)) return held;
        }
        return null;
    }

    // ------------------------------------------------------------------ saving

    private void SaveSoon()
    {
        _save.Stop();
        _save.Start();
    }

    private void Save()
    {
        _save.Stop();
        var rules = Rules();
        foreach (var c in Ordered().Where(c => !c.Draft)) c.Saved = c.Current() ?? c.Saved;
        _host.SaveInboxRules(rules);
    }

    /// <summary>A card changed: counts again soon, and a saved card is saved; a draft with words and an action saves itself.</summary>
    private void Changed(RuleCard card, bool commit)
    {
        _recount.Stop();
        _recount.Start();
        if (!card.Draft) SaveSoon();
        else if (commit && !card.FromAi && card.Current() is not null) Commit(card);
    }

    private void Commit(RuleCard card)
    {
        card.Commit();
        Save();
        Recount();
        Toast(Root, "Rule added", action: ("Undo", () =>
        {
            Remove(card);
            Save();
        }));
    }

    private async Task AcceptAsync(RuleCard card, bool quiet = false)
    {
        if (card.Current() is null) { card.FocusFirstWord(); return; }
        if (card.HasDelete && !await ConfirmDeleteAsync(card)) return;
        card.Commit();
        Save();
        Recount();
        if (!quiet) Toast(Root, "Rule added");
    }

    private async Task DeleteAsync(RuleCard card, bool ask)
    {
        // Asked at the card (InlineConfirm), not in a dialog: the Delete key on a card.
        if (ask && !card.Draft && !await InlineConfirm.AtAsync(card.Root, "Delete this rule?", "Delete", card.Sentence()))
            return;
        var wasSaved = !card.Draft;
        Remove(card);
        if (wasSaved) Save();
    }

    /// <summary>A rule that deletes notifications, asked at the card (or the action chip it was picked from).</summary>
    private async Task<bool> ConfirmDeleteAsync(RuleCard card, FrameworkElement? at = null)
    {
        var n = Matching(card.Current() ?? card.Partial()).Count;
        return await InlineConfirm.AtAsync(at ?? card.Root, "Delete matching notifications from now on?", "Delete them",
            $"New notifications like these will be deleted without showing. {n} in the Inbox match now.");
    }

    // ------------------------------------------------------------------ counts and preview

    private List<int> Matching(InboxRule? rule) =>
        rule is null ? [] : Enumerable.Range(0, _texts.Count).Where(i => InboxRules.Matches(rule, _texts[i].Title, _texts[i].Body, Me)).ToList();

    /// <summary>Every card's count, notes and (the open one's) preview, from the rules as they stand; nothing saved.</summary>
    private void Recount()
    {
        _recount.Stop();
        var cards = Ordered().ToList();
        var saved = cards.Where(c => !c.Draft).ToList();
        var never = new InboxRule("\u0001") { Enabled = false };
        var caught = InboxRules.MatchRules(saved.Select(c => c.Current() ?? c.Saved ?? never).ToList(), _texts, Me);
        var keys = cards.Select(c => KeyOf(c.Words())).ToList();
        for (var i = 0; i < cards.Count; i++)
        {
            var c = cards[i];
            var s = saved.IndexOf(c);
            var hits = s >= 0 ? caught[s].ToList() : Matching(c.Partial());
            var same = keys[i].Length == 0 ? -1 : keys.FindIndex(k => k == keys[i]);
            RuleCard? twin = same >= 0 && same != i ? cards[same] : null;
            if (twin is null && keys[i].Length > 0)
            {
                var later = keys.FindIndex(i + 1, k => k == keys[i]);
                if (later > 0) twin = cards[later];
            }
            c.Show(first: i == 0, hits, twin is null ? null : (cards.IndexOf(twin) + 1, twin));
        }
        var drafts = cards.Count(c => c.FromAi);
        _acceptAll.Visibility = drafts > 1 ? Visibility.Visible : Visibility.Collapsed;
        _acceptAllText.Text = $"{drafts} rules from the AI";
    }

    /// <summary>Words a keyword chip could become: phrases of 1–3 words from recent notifications, with how many have them.</summary>
    private List<(string Phrase, int Count)> Phrases(string typed)
    {
        typed = typed.Trim();
        if (typed.Length == 0) return [];
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (title, _) in _texts)
        {
            var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim('"', '“', '”', '.', ',', ':', '(', ')')).Where(w => w.Length > 0).ToArray();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var n = 1; n <= 3; n++)
                for (var k = 0; k + n <= words.Length; k++)
                {
                    var phrase = string.Join(' ', words, k, n);
                    if (phrase.Contains(typed, StringComparison.OrdinalIgnoreCase) && seen.Add(phrase))
                        counts[phrase] = counts.GetValueOrDefault(phrase) + 1;
                }
        }
        return counts.Where(x => x.Value > 1 || x.Key.Equals(typed, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Value).ThenBy(x => x.Key.Length).Take(6).Select(x => (x.Key, x.Value)).ToList();
    }

    /// <summary>The tabs rules send notifications to, for the action menu (Focused and Favorites first).</summary>
    private List<string> KnownTabs() =>
        ["Focused", "Favorites", .. Ordered().SelectMany(c => c.ActionList()).Select(a => a is null ? null : InboxRule.TabOf(a))
            .OfType<string>().Where(t => t is not ("Focused" or "Favorites")).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>What a rule's conditions come to, whatever their order: two cards with the same one are the same rule.</summary>
    private static string KeyOf(IEnumerable<string> conditions) =>
        string.Join("\n", conditions.Select(c => InboxRule.Clean(c).ToLowerInvariant()).Where(c => c.Length > 0).Order());

    private static string Age(DateTimeOffset at)
    {
        var d = DateTimeOffset.Now - at;
        return d.TotalMinutes < 1 ? "now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes}m" : d.TotalDays < 1 ? $"{(int)d.TotalHours}h" : $"{(int)d.TotalDays}d";
    }

    // ================================================================== one card

    // ---------------------------------------------------------- chips, shared with the decision setup (Settings → Jeff)

    /// <summary>A keyword chip: an editable text box tinted like the words a rule matches, or red for ones it must not (<see cref="Tint"/>).</summary>
    public static TextBox WordChip(TextBox box, bool not = false)
    {
        var p = Theme.Current;
        box.MinWidth = 36;
        box.MinHeight = 0;
        box.Padding = new Thickness(8, 3, 8, 4);
        box.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        box.VerticalAlignment = VerticalAlignment.Center;
        box.BorderThickness = new Thickness(0, 0, 0, 1);
        box.CornerRadius = new CornerRadius(6);
        var chip = Theme.Soft(not ? p.Critical : p.Info);
        var ink = Theme.B(Theme.TextOn(not ? p.Critical : p.Info));
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused" }) box.Resources[key] = chip;
        foreach (var key in new[] { "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused" }) box.Resources[key] = ink;
        foreach (var key in new[] { "TextControlBorderBrush", "TextControlBorderBrushPointerOver" }) box.Resources[key] = Theme.B(p.Page, 0);
        box.Resources["TextControlBorderBrushFocused"] = Theme.B(p.Accent);
        box.Resources["TextControlPlaceholderForeground"] = Theme.B(p.Text3);
        box.Resources["TextControlPlaceholderForegroundFocused"] = Theme.B(p.Text3);
        return box;
    }

    /// <summary>Changes a chip's colours where it stands: its own brushes take them (a resource set anew isn't read again).</summary>
    private static void Tint(TextBox chip, bool not)
    {
        var p = Theme.Current;
        if (chip.Resources["TextControlBackground"] is SolidColorBrush fill) fill.Color = Theme.Soft(not ? p.Critical : p.Info).Color;
        if (chip.Resources["TextControlForeground"] is SolidColorBrush ink) ink.Color = Theme.B(Theme.TextOn(not ? p.Critical : p.Info)).Color;
    }

    /// <summary>
    /// An action chip's inside: its icon and label, and a chevron when the chip opens a menu. <paramref name="ink"/>
    /// colours them when the chip isn't a button (a button's foreground carries down by itself).
    /// </summary>
    public static StackPanel ChipContent(string glyph, string label, bool menu, Brush? ink = null)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        if (ink is not null) { icon.Foreground = ink; text.Foreground = ink; }
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { icon, text } };
        if (menu) s.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 8, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
        return s;
    }

    /// <summary>An action chip that only shows (no menu): the look of a rule's action, for actions the system supplies.</summary>
    public static Border TagChip(string glyph, string label)
    {
        var p = Theme.Current;
        var b = new Border
        {
            Padding = new Thickness(10, 3, 10, 4),
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(6),
            Background = Theme.B(p.Card2),
            Child = ChipContent(glyph, label, menu: false, Theme.B(p.Text1)),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, label);
        return b;
    }

    private sealed class RuleCard
    {
        private readonly RulesEditor _ed;
        private readonly ToggleSwitch _toggle = new() { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        private readonly Panel _sentence = new PullRequestsPage.WrapRow { Spacing = 8, LineSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _lead = Text("When it", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        private readonly List<TextBox> _words = [];
        /// <summary>The chips of words the notification must not contain.</summary>
        private readonly HashSet<TextBox> _nots = [];
        private readonly List<(Button Chip, string? Action)> _actions = [];
        private readonly Border _pill = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 4), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _count = new() { FontSize = 12 };
        private readonly StackPanel _notes = new() { Spacing = 6, Margin = new Thickness(56, 0, 16, 12) };
        private readonly StackPanel _catch = new() { Spacing = 6, Margin = new Thickness(56, 0, 16, 14), Visibility = Visibility.Collapsed };
        private readonly Rectangle _dashes = new() { RadiusX = 8, RadiusY = 8, StrokeThickness = 1, StrokeDashArray = [4, 3], IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        private readonly FontIcon _grip = new() { Glyph = "\uE76F", FontSize = 12, Opacity = 0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        private readonly Border _card;
        private bool _seeAll;
        private List<int> _hits = [];

        public Grid Root { get; }
        public InboxRule? Saved { get; set; }
        public bool Draft { get; private set; }
        public bool FromAi { get; private set; }
        public bool Expanded => _catch.Visibility == Visibility.Visible;
        public bool HasDelete => _actions.Any(a => a.Action == InboxRule.Delete);

        public RuleCard(RulesEditor ed, InboxRule? rule, bool draft, bool fromAi, bool noAction = false)
        {
            _ed = ed;
            Saved = draft ? null : rule;
            Draft = draft;
            FromAi = fromAi;
            var p = Theme.Current;
            _toggle.IsOn = rule?.Enabled ?? true;
            _toggle.Toggled += (_, _) => { Dim(); _ed.Changed(this, commit: false); };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_toggle, "Rule on");
            _pill.Child = _count;

            foreach (var w in rule?.Conditions ?? [""]) AddWord(w, focus: false, rebuild: false);
            if (!noAction) foreach (var a in rule?.Actions ?? []) AddAction(a, rebuild: false);
            if (_actions.Count == 0) AddAction(null, rebuild: false);

            var more = IconButton("\uE712", "More");
            more.VerticalAlignment = VerticalAlignment.Center;
            more.Flyout = MoreMenu();

            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 12, 12, 12) };
            foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            row.Children.Add(_grip);
            Grid.SetColumn(_toggle, 1);
            row.Children.Add(_toggle);
            Grid.SetColumn(_sentence, 2);
            row.Children.Add(_sentence);
            Grid.SetColumn(_pill, 3);
            row.Children.Add(_pill);
            Grid.SetColumn(more, 4);
            row.Children.Add(more);

            _card = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Background = Theme.B(p.Page),
                Child = new StackPanel { Children = { row, _notes, _catch } },
            };
            _dashes.Stroke = Theme.B(p.Accent);
            Root = new Grid { Children = { _card, _dashes } };
            Root.PointerEntered += (_, _) => _grip.Opacity = 0.6; // it can be dragged
            Root.PointerExited += (_, _) => _grip.Opacity = 0;
            // A click on the card's empty part opens "Would catch" (not one on its chips, switch or buttons).
            Root.Tapped += (_, e) =>
            {
                if (OnControl(e.OriginalSource as DependencyObject)) return;
                _ed.Expand(this);
            };
            Root.LostFocus += (_, _) => _ed._list.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, DropIfLeft);
            Style();
            Rebuild();
            Dim();
        }

        // ---------------------------------------------------------- reading

        /// <summary>The conditions as they stand, blank ones too (an about-me chip keeps its own in Tag).</summary>
        public IEnumerable<string> Words() => _words.Select(w => w.Tag as string ?? InboxRule.Condition(w.Text, _nots.Contains(w)));
        public IEnumerable<string?> ActionList() => _actions.Select(a => a.Action);

        /// <summary>The rule as it stands; null while it has no words or no action.</summary>
        public InboxRule? Current()
        {
            var does = _actions.Select(a => a.Action).OfType<string>().ToList();
            if (does.Count == 0) return null;
            return InboxRule.Of(Words(), does) is { } r ? r with { Enabled = _toggle.IsOn } : null;
        }

        /// <summary>The words alone, for counting while the action isn't picked yet.</summary>
        public InboxRule? Partial() => Current() ?? InboxRule.Of(Words());

        public string Sentence()
        {
            var does = string.Join(", ", _actions.Select(a => Label(a.Action)));
            return $"When a notification {InboxRule.Sentence(Words())}: {does}";
        }

        // ---------------------------------------------------------- state

        public void Commit()
        {
            Draft = false;
            FromAi = false;
            Saved = Current();
            Style();
            Rebuild();
        }

        public void SetExpanded(bool open)
        {
            _catch.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (!open) _seeAll = false;
        }

        public void FocusFirstWord()
        {
            var box = _words.FirstOrDefault(w => w.Text.Length == 0) ?? _words.First();
            void Go() { box.Focus(FocusState.Programmatic); box.SelectionStart = box.Text.Length; }
            if (box.IsLoaded) Go();
            else box.Loaded += (_, _) => Go();
        }

        public void FocusCard() => _ed.ContainerOf(this)?.Focus(FocusState.Programmatic);

        private void Style()
        {
            var p = Theme.Current;
            _card.BorderBrush = Theme.B(Draft && !FromAi ? p.Accent : p.Border);
            _dashes.Visibility = FromAi ? Visibility.Visible : Visibility.Collapsed;
            if (FromAi) _card.BorderBrush = Theme.B(p.Page, 0);
        }

        private void Dim()
        {
            _sentence.Opacity = _toggle.IsOn ? 1 : 0.5;
        }

        /// <summary>The count, the notes (delete warning, same words, the AI's buttons) and the open preview.</summary>
        public void Show(bool first, List<int> hits, (int Number, RuleCard Card)? twin)
        {
            var p = Theme.Current;
            _lead.Text = first ? "When a notification" : "When it";
            _hits = hits;
            if (!_toggle.IsOn && !Draft)
            {
                _count.Text = "Paused";
                _count.Foreground = Theme.B(p.Text3);
                _pill.Background = Theme.B(p.Page, 0);
            }
            else
            {
                _count.Text = hits.Count == 0 ? "No matches" : hits.Count == 1 ? "1 match" : $"{hits.Count} matches";
                _count.Foreground = Theme.B(p.Text2);
                _pill.Background = Theme.B(p.Card2);
            }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, Sentence());

            _notes.Children.Clear();
            if (HasDelete && hits.Count > 0)
            {
                var warn = Text($"Deletes {hits.Count} notification{(hits.Count == 1 ? "" : "s")} like these", "CaptionTextBlockStyle");
                warn.Foreground = Theme.B(Theme.TextOn(p.Critical));
                _notes.Children.Add(warn);
            }
            if (twin is { } t)
            {
                var open = new HyperlinkButton { Content = "Open it", Padding = new Thickness(4, 0, 4, 0) };
                open.Click += (_, _) => { _ed.Expand(t.Card); t.Card.FocusCard(); };
                _notes.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children = { Text($"Same words as rule #{t.Number}", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"), open },
                });
            }
            if (FromAi)
            {
                var accept = CrewButton("\uE73E", "Accept", primary: true);
                accept.Click += async (_, _) => await _ed.AcceptAsync(this);
                var edit = CrewButton("\uE70F", "Edit", text: true);
                edit.Click += (_, _) => FocusFirstWord();
                var dismiss = CrewButton("\uE711", "Dismiss", text: true);
                dismiss.Click += (_, _) => _ed.Remove(this);
                _notes.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { accept, edit, dismiss } });
            }
            _notes.Visibility = _notes.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (Expanded) Preview();
        }

        /// <summary>"Would catch": the newest matches (two, or all with See all), their words lit, and how old.</summary>
        private void Preview()
        {
            var p = Theme.Current;
            _catch.Children.Clear();
            var head = Text("WOULD CATCH", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
            head.CharacterSpacing = 60;
            _catch.Children.Add(head);
            if (_hits.Count == 0)
            {
                _catch.Children.Add(Text(Partial() is null ? "Type the words a notification contains." : "Nothing in the Inbox yet.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
                return;
            }
            var words = Words().Where(w => !InboxRule.IsNot(w) && !InboxRule.IsAboutMe(w)).Select(w => w.Trim()).Where(w => w.Length > 0).ToList();
            foreach (var i in _hits.Take(_seeAll ? 50 : 2))
            {
                var n = _ed._notes[i];
                var line = n.Body.Length > 0 ? $"{n.Title} · {n.Body.ReplaceLineEndings(" ")}" : n.Title;
                var text = new TextBlock { Text = line, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                var lit = new TextHighlighter { Background = Theme.Soft(p.Info), Foreground = Theme.B(Theme.TextOn(p.Info)) };
                foreach (var w in words)
                    for (var at = line.IndexOf(w, StringComparison.OrdinalIgnoreCase); at >= 0; at = line.IndexOf(w, at + w.Length, StringComparison.OrdinalIgnoreCase))
                        lit.Ranges.Add(new TextRange { StartIndex = at, Length = w.Length });
                text.TextHighlighters.Add(lit);
                var age = Text(Age(n.At), "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
                age.VerticalAlignment = VerticalAlignment.Center;
                var avatar = Avatar(n.Title.Split(' ', 2)[0], 22);
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(avatar);
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                Grid.SetColumn(age, 2);
                row.Children.Add(age);
                _catch.Children.Add(row);
            }
            if (!_seeAll && _hits.Count > 2)
            {
                var all = new HyperlinkButton { Content = $"See all {_hits.Count}", Padding = new Thickness(0) };
                all.Click += (_, _) => { _seeAll = true; Preview(); };
                _catch.Children.Add(all);
            }
        }

        /// <summary>A draft still without words or action is dropped when the focus leaves it (not for one of its menus).</summary>
        private void DropIfLeft()
        {
            if (!Draft || FromAi || Current() is not null || Root.XamlRoot is not { } xr || !_ed._cards.ContainsKey(Root)) return;
            if (VisualTreeHelper.GetOpenPopupsForXamlRoot(xr).Count > 0) return;
            var focused = FocusManager.GetFocusedElement(xr) as DependencyObject;
            if (focused is null) return;
            var container = _ed.ContainerOf(this);
            for (var o = focused; o is not null; o = VisualTreeHelper.GetParent(o))
                if (ReferenceEquals(o, Root) || ReferenceEquals(o, container)) return;
            _ed.Remove(this);
        }

        // ---------------------------------------------------------- the sentence

        private void Rebuild()
        {
            _sentence.Children.Clear();
            _sentence.Children.Add(_lead);
            for (var i = 0; i < _words.Count; i++)
            {
                // What joins it to the sentence: a switch for words ("contains", "and not"), plain text for "about me".
                if (_words[i].Tag is null) _sentence.Children.Add(Switch(_words[i], first: i == 0));
                else _sentence.Children.Add(Text(i == 0 ? "is" : "and", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
                _sentence.Children.Add(_words[i]);
            }
            // "+ and": more words, words it must not have, or whether it's about you (the Inbox's Mine tab).
            var and = Ghost("+ and");
            var more = new MenuFlyout();
            void Add(string label, string condition)
            {
                var item = new MenuFlyoutItem { Text = label };
                var typed = InboxRule.WordsOf(condition).Length == 0;
                item.Click += (_, _) => { AddWord(condition, focus: typed); if (!typed) _ed.Changed(this, commit: true); };
                more.Items.Add(item);
            }
            Add("Words", "");
            Add("Without words", InboxRule.NotPrefix);
            if (!_words.Any(w => InboxRule.IsAboutMe(w.Tag as string)))
            {
                Add("About me", InboxRule.AboutMe);
                Add("Not about me", InboxRule.NotAboutMe);
            }
            and.Flyout = more;
            _sentence.Children.Add(and);
            _sentence.Children.Add(Text("→", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
            foreach (var (chip, _) in _actions) _sentence.Children.Add(chip);
            if (_actions.All(a => a.Action is not null))
            {
                var act = Ghost("+ action");
                act.Click += (_, _) =>
                {
                    var chip = AddAction(null);
                    chip.Flyout?.ShowAt(chip);
                };
                _sentence.Children.Add(act);
            }
        }

        /// <summary>
        /// The word before a keyword chip, which turns it around: "contains" / "does not contain" for the first, "and" /
        /// "and not" for the next ones. Picking changes this word and the chip's colour in place.
        /// </summary>
        private Button Switch(TextBox box, bool first)
        {
            var p = Theme.Current;
            string Word(bool not) => first ? not ? "does not contain" : "contains" : not ? "and not" : "and";
            var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            var b = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Children = { label, new FontIcon { Glyph = "\uE70D", FontSize = 8, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 } },
                },
                Padding = new Thickness(6, 3, 6, 4),
                MinHeight = 0,
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(6),
            };
            WindowHelpers.Paint(b, Theme.B(p.Page, 0), Theme.B(p.Card2), Theme.B(p.Card2), Theme.B(p.Text2), Theme.B(p.Text1), Theme.B(p.Page, 0), Theme.B(p.Page, 0));
            void Show()
            {
                label.Text = Word(_nots.Contains(box));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, label.Text);
            }
            Show();
            var menu = new MenuFlyout();
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                foreach (var not in new[] { false, true })
                {
                    var item = new RadioMenuFlyoutItem { Text = Word(not), GroupName = "contains", IsChecked = _nots.Contains(box) == not };
                    item.Click += (_, _) =>
                    {
                        if (_nots.Contains(box) == not) return;
                        if (not) _nots.Add(box); else _nots.Remove(box);
                        Tint(box, not);
                        Name(box);
                        Show();
                        _ed.Changed(this, commit: true);
                    };
                    menu.Items.Add(item);
                }
            };
            b.Flyout = menu;
            return b;
        }

        private void Name(TextBox box) =>
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, _nots.Contains(box) ? "Does not contain" : "Contains");

        private static Button Ghost(string label)
        {
            var p = Theme.Current;
            return new Button
            {
                Content = label,
                Padding = new Thickness(8, 3, 8, 4),
                MinHeight = 0,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Theme.B(p.Page, 0),
                BorderBrush = Theme.B(p.Border),
                BorderThickness = new Thickness(1),
                Foreground = Theme.B(p.Text2),
                CornerRadius = new CornerRadius(6),
            };
        }

        /// <summary>A keyword chip: edited in place; Backspace when empty removes it; typing offers phrases from the Inbox.</summary>
        private void AddWord(string text, bool focus, bool rebuild = true)
        {
            var p = Theme.Current;
            if (InboxRule.IsAboutMe(text))
            {
                // Not words: a fixed chip that reads "about me" / "not about me"; Backspace or Delete takes it away.
                var fixedChip = WordChip(new TextBox { Text = InboxRule.Describe(text), Tag = text, IsReadOnly = true });
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(fixedChip, "Condition: " + InboxRule.Describe(text));
                fixedChip.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key is not (VirtualKey.Back or VirtualKey.Delete)) return;
                    _words.Remove(fixedChip);
                    if (_words.Count == 0) AddWord("", focus: true, rebuild: false); // a rule keeps one condition to type in
                    Rebuild();
                    _ed.Changed(this, commit: true);
                    e.Handled = true;
                };
                _words.Add(fixedChip);
                if (rebuild) Rebuild();
                return;
            }
            var not = InboxRule.IsNot(text);
            var box = WordChip(new TextBox { Text = not ? InboxRule.WordsOf(text) : text, PlaceholderText = "words" }, not);
            if (not) _nots.Add(box);
            Name(box);

            var suggestions = new StackPanel { Spacing = 2, MinWidth = 200 };
            var pop = new Flyout { Content = suggestions, ShouldConstrainToRootBounds = true };
            var picks = new List<(Button Row, string Phrase)>();
            var lit = -1;
            void Light(int i)
            {
                lit = i;
                for (var k = 0; k < picks.Count; k++) picks[k].Row.Background = Theme.B(k == i ? p.Card2 : p.Card, k == i ? (byte)255 : (byte)0);
            }
            void Take(string phrase)
            {
                pop.Hide();
                box.Text = phrase;
                box.SelectionStart = phrase.Length;
                _ed.Changed(this, commit: true);
            }
            box.TextChanged += (_, _) =>
            {
                _ed.Changed(this, commit: false);
                if (box.FocusState == FocusState.Unfocused) return;
                var found = _ed.Phrases(box.Text);
                suggestions.Children.Clear();
                picks.Clear();
                foreach (var (phrase, count) in found)
                {
                    var row = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Background = Theme.B(p.Card, 0),
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(8, 4, 8, 5),
                        Content = new TextBlock { Inlines = { new Run { Text = phrase }, new Run { Text = $"  ·  {count}", Foreground = Theme.B(p.Text3) } } },
                    };
                    row.Click += (_, _) => Take(phrase);
                    picks.Add((row, phrase));
                    suggestions.Children.Add(row);
                }
                if (picks.Count == 0 || picks.Count == 1 && picks[0].Phrase.Equals(box.Text.Trim(), StringComparison.OrdinalIgnoreCase)) { pop.Hide(); return; }
                Light(0);
                if (!pop.IsOpen) pop.ShowAt(box, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Transient, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
            };
            box.PreviewKeyDown += (_, e) =>
            {
                if (pop.IsOpen && e.Key is VirtualKey.Down or VirtualKey.Up && picks.Count > 0)
                {
                    Light((lit + (e.Key == VirtualKey.Down ? 1 : -1) + picks.Count) % picks.Count);
                    e.Handled = true;
                }
                else if (e.Key == VirtualKey.Enter)
                {
                    if (pop.IsOpen && lit >= 0 && lit < picks.Count) Take(picks[lit].Phrase);
                    else
                    {
                        _ed.Changed(this, commit: true);
                        if (_actions.FirstOrDefault(a => a.Action is null).Chip is { } open) { open.Focus(FocusState.Keyboard); open.Flyout?.ShowAt(open); }
                    }
                    e.Handled = true;
                }
                else if (e.Key == VirtualKey.Tab) pop.Hide();
                else if (e.Key == VirtualKey.Escape && pop.IsOpen) { pop.Hide(); e.Handled = true; }
                else if (e.Key == VirtualKey.Back && box.Text.Length == 0 && _words.Count > 1)
                {
                    var i = _words.IndexOf(box);
                    _words.Remove(box);
                    _nots.Remove(box);
                    Rebuild();
                    var to = _words[Math.Max(0, i - 1)];
                    to.Focus(FocusState.Keyboard);
                    to.SelectionStart = to.Text.Length;
                    _ed.Changed(this, commit: true);
                    e.Handled = true;
                }
            };
            box.LostFocus += (_, _) => { if (!pop.IsOpen) _ed.Changed(this, commit: true); };
            _words.Add(box);
            if (rebuild) Rebuild();
            if (focus) box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        }

        // ---------------------------------------------------------- actions

        private static string Label(string? action) => action switch
        {
            null => "Choose action",
            InboxRule.Read => "Mark read",
            InboxRule.Important => "Mark important",
            InboxRule.Quiet => "Arrive silently",
            InboxRule.Ignore => "Don't notify",
            InboxRule.Delete => "Delete",
            InboxRule.Stop => "Stop here",
            _ => InboxRule.TabOf(action) is { } tab ? "Move to " + tab : action,
        };

        private static string Glyph(string? action) => action switch
        {
            null => "\uE710",
            InboxRule.Read => "\uE8C3",
            InboxRule.Important => "\uE8C9",
            InboxRule.Quiet => "\uE74F",
            InboxRule.Ignore => "\uE7ED",
            InboxRule.Delete => "\uE74D",
            InboxRule.Stop => "\uE71A",
            _ => "\uE8B7",
        };

        /// <summary>An action chip: what it does, as a button whose menu changes it (or removes it).</summary>
        private Button AddAction(string? action, bool rebuild = true)
        {
            var chip = new Button
            {
                Padding = new Thickness(10, 3, 8, 4),
                MinHeight = 0,
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
            };
            var menu = new MenuFlyout();
            menu.Opening += (_, _) => FillMenu(menu, chip);
            chip.Flyout = menu;
            _actions.Add((chip, action));
            Paint(chip, action);
            if (rebuild) Rebuild();
            return chip;
        }

        private void Paint(Button chip, string? action)
        {
            var p = Theme.Current;
            var (fill, ink) = action switch
            {
                InboxRule.Important => (Theme.Soft(p.Warning), Theme.B(Theme.TextOn(p.Warning))),
                InboxRule.Delete => (Theme.Soft(p.Critical), Theme.B(Theme.TextOn(p.Critical))),
                null => (Theme.B(p.Page, 0), Theme.B(p.AccentText)),
                _ => (Theme.B(p.Card2), Theme.B(p.Text1)),
            };
            chip.Background = fill;
            chip.Foreground = ink;
            chip.BorderThickness = new Thickness(action is null ? 1 : 0);
            chip.BorderBrush = Theme.B(p.Accent);
            chip.Content = ChipContent(Glyph(action), Label(action), menu: true);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, Label(action));
        }

        /// <summary>The chip's menu: Move to tab ▸, the other actions (those already used greyed), Remove.</summary>
        private void FillMenu(MenuFlyout menu, Button chip)
        {
            menu.Items.Clear();
            var used = _actions.Where(a => a.Chip != chip).Select(a => a.Action).OfType<string>().ToHashSet();
            var move = new MenuFlyoutSubItem { Text = "Move to tab", Icon = new FontIcon { Glyph = "\uE8B7" } };
            foreach (var tab in _ed.KnownTabs())
            {
                var a = InboxRule.Normal(InboxRule.TabPrefix + tab)!;
                var item = new MenuFlyoutItem { Text = tab, IsEnabled = !used.Contains(a) };
                item.Click += (_, _) => _ = SetAsync(chip, a);
                move.Items.Add(item);
            }
            move.Items.Add(new MenuFlyoutSeparator());
            var named = new MenuFlyoutItem { Text = "New tab…", Icon = new FontIcon { Glyph = "\uE710" } };
            named.Click += (_, _) => AskTab(chip);
            move.Items.Add(named);
            menu.Items.Add(move);
            foreach (var a in new[] { InboxRule.Important, InboxRule.Read, InboxRule.Quiet, InboxRule.Ignore, InboxRule.Delete, InboxRule.Stop })
            {
                var item = new MenuFlyoutItem { Text = Label(a), Icon = new FontIcon { Glyph = Glyph(a) }, IsEnabled = !used.Contains(a) };
                item.Click += (_, _) => _ = SetAsync(chip, a);
                menu.Items.Add(item);
            }
            if (_actions.Count > 1)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                var remove = new MenuFlyoutItem { Text = "Remove", Icon = new FontIcon { Glyph = "\uE711" } };
                remove.Click += (_, _) =>
                {
                    _actions.RemoveAll(x => x.Chip == chip);
                    Rebuild();
                    _ed.Changed(this, commit: true);
                };
                menu.Items.Add(remove);
            }
        }

        /// <summary>A tab of its own: its name typed under the chip.</summary>
        private void AskTab(Button chip)
        {
            var name = new TextBox { PlaceholderText = "Tab name, e.g. Releases", MinWidth = 220 };
            var ask = new Flyout { Content = name };
            name.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                e.Handled = true;
                ask.Hide();
                if (InboxRule.Normal(InboxRule.TabPrefix + name.Text) is { } a) _ = SetAsync(chip, a);
            };
            ask.Opened += (_, _) => name.Focus(FocusState.Programmatic);
            ask.ShowAt(chip);
        }

        private async Task SetAsync(Button chip, string action)
        {
            var i = _actions.FindIndex(x => x.Chip == chip);
            if (i < 0) return;
            // Deleting is asked first: from now on, notifications like these won't be kept.
            if (action == InboxRule.Delete && !FromAi)
            {
                var was = _actions[i];
                _actions[i] = (chip, action);
                var yes = await _ed.ConfirmDeleteAsync(this, chip);
                if (!yes) { _actions[i] = was; return; }
            }
            _actions[i] = (chip, action);
            Paint(chip, action);
            Rebuild();
            _ed.Changed(this, commit: true);
        }

        private Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase MoreMenu()
        {
            var menu = new MenuFlyout();
            void Item(string text, string glyph, Action run)
            {
                var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
                item.Click += (_, _) => run();
                menu.Items.Add(item);
            }
            Item("Duplicate", "\uE8C8", () =>
            {
                if ((Current() ?? Partial()) is not { } r) return;
                var copy = new RuleCard(_ed, r, draft: Draft, fromAi: false);
                _ed._cards[copy.Root] = copy;
                _ed._list.Items.Insert(_ed._list.Items.IndexOf(Root) + 1, copy.Root);
                _ed.Changed(copy, commit: false);
            });
            Item("Move to top", "\uE74A", () => _ed.Move(this, 0));
            Item("Move to bottom", "\uE74B", () => _ed.Move(this, _ed._list.Items.Count - 1));
            menu.Items.Add(new MenuFlyoutSeparator());
            Item("Delete rule", "\uE74D", () => _ = _ed.DeleteAsync(this, ask: false));
            return menu;
        }

        /// <summary>The tap was on one of the card's controls (a chip, the switch, a button), not its empty part.</summary>
        private bool OnControl(DependencyObject? o)
        {
            for (; o is not null && !ReferenceEquals(o, Root); o = VisualTreeHelper.GetParent(o))
                if (o is Control) return true;
            return false;
        }
    }
}
