using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// New issue, in two steps.
/// <para><b>Asking:</b> a tile per issue type (Task, Bug…). A click opens a description box for that type with
/// Generate. @tokens typed there (people, types, difficulty, dates, parent) become chips; a dropdown inside the card
/// (never over the Actions below) lists the @ suggestions and the existing issues that look like the note, so a
/// duplicate is caught first. ↑↓ moves, Enter on a suggestion picks it, Ctrl+Enter or Generate drafts.</para>
/// <para><b>Draft:</b> the AI writes the title and description (both editable) while the pills already hold what the
/// tokens set; tokens always win over the AI. Parent picker with the suggested parent, a "Looks similar to" strip,
/// Ctrl+Enter creates.</para>
/// </summary>
public sealed class QuickIssuePanel
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly TextBlock _projectKey = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };

    // ---- Step 1: a tile per issue type, then the description box for the one picked and its dropdown.
    private readonly StackPanel _step1 = new() { Spacing = 8 };
    private readonly Grid _kinds = new() { ColumnSpacing = 8, RowSpacing = 8 };
    private readonly Dictionary<string, Border> _kindTiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly StackPanel _compose = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly FontIcon _composeIcon = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _composeTitle = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>The type picked from the tiles (null on the tiles).</summary>
    private string? _kind;
    private readonly TextBox _input = new()
    {
        FontSize = 14,
        MinHeight = 110,
        MaxHeight = 260,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalContentAlignment = VerticalAlignment.Top,
    };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 4, Visibility = Visibility.Collapsed };
    private readonly List<NoteToken> _tokens = [];
    private readonly Border _drop = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(4) };
    private readonly StackPanel _dropList = new();
    private readonly List<(Border Row, Action Run, bool Issue, TextBlock? Hint)> _options = [];
    private int _hi = -1;
    private ActiveToken? _lastActive;
    private bool _dismissed;
    private bool _settingInput;
    private readonly Dictionary<string, (Border Row, TextBlock? Hint)> _sugRows = [];
    private readonly Dictionary<string, IssueRow> _issueRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, StackPanel> _heads = [];
    private StackPanel? _matchingIn;
    private readonly TextBlock _matching = new() { FontSize = 11, Margin = new Thickness(6, 0, 0, 0) };
    private UIElement _similarHead = null!;
    private Border _divider = null!;
    private UIElement _hints = null!;

    // What similar issues are matched against: the projects' open issues, the board, and Jira's text search.
    private IReadOnlyList<JiraIssue> _open = [];
    private IReadOnlyList<JiraIssue> _board = [];
    private readonly Dictionary<string, IReadOnlyList<JiraIssue>> _textHits = [];
    private DispatcherQueueTimer? _searchSoon;
    private IReadOnlyList<string> _types = ["Task", "Bug"];

    // ---- Step 2: the draft.
    private readonly StackPanel _step2 = new() { Spacing = 12, Visibility = Visibility.Collapsed };
    private readonly TextBlock _sourceLabel = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sourceNote = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly HyperlinkButton _editNote = new() { Content = "Edit note", Padding = new Thickness(4, 0, 4, 0), MinHeight = 0, FontSize = 12.5 };
    private readonly Border _strip = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 7, 6, 7) };
    private readonly TextBlock _stripText = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _stripBadge = new();
    private string? _stripKey;
    private string? _stripDismissed;
    private readonly TextBox _title = new() { MaxLength = QuickIssueService.CreateMax, FontSize = 16, FontWeight = FontWeights.SemiBold, MinHeight = 40, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, MaxHeight = 280, FontSize = 13.5 };
    private readonly UIElement _titleBone = Bone(0, 16, 4);
    private readonly UIElement _descBone = SkeletonLines(3);
    private readonly GridPicker _type = new();
    private readonly PeoplePicker _assignee = new(pickGroups: false);
    private readonly PlanPicker _plan = new(pills: true);
    private readonly ParentPicker _parent = new();
    private readonly LinksPill _links = new();
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, Visibility = Visibility.Collapsed };
    private readonly Button _create;
    /// <summary>Files attached to the new issue (any type: screenshots, videos, logs): the shared list under the box.</summary>
    private readonly AttachedFiles _files;
    private DispatcherQueueTimer? _draftSoon;

    /// <summary>Jeff's assignee suggestion beside the assignee pill: the dashed chip, like the epic's.</summary>
    private readonly SuggestionChip _assigneeSuggest = new();
    private DispatcherQueueTimer? _assigneeSoon;
    private CancellationTokenSource? _assigneeAsk;
    /// <summary>The type, title and description Jeff was last asked about (it isn't asked twice for the same).</summary>
    private string? _assigneeAskedFor;
    private Crew.Core.Ai.AutoAssign.Pick? _assigneePick;
    private IReadOnlyList<(string Tag, string Label)> _assigneeFixed = [];
    // The other people fields (QA, Dev, Lead…) of the issue type, read from Jira's create screen (kept per project and
    // type): the assignee pill opens a row for each, and the people chosen go into the new issue.
    private IReadOnlyList<AssignmentField> _roleFields = [];
    private readonly Dictionary<string, string> _roleChosen = [];
    private AssignmentsPicker? _roles;
    private static readonly Dictionary<string, IReadOnlyList<AssignmentField>> RoleFieldsByType = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The note behind the draft, for Edit note: its text and chips.</summary>
    private (string Text, List<NoteToken> Tokens, string? Kind)? _note;
    /// <summary>The draft's base: a widget's report keeps its labels; null for a draft from the note.</summary>
    private IssueDraft? _base;
    private string _freeText = "";
    private string? _draftedBy;
    private bool _drafting, _titleTyped, _descTyped;
    /// <summary>What Crew last put in the title and description: different text there was typed by hand.</summary>
    private string _titleSet = "", _descSet = "";
    private int _run;
    private (int Points, DateOnly Due) _defaults;

    public QuickIssuePanel()
    {
        _files = new AttachedFiles(ShowError);
        var p = Theme.Current;
        _create = CrewButton("\uE710", "Create", primary: true);
        Root = Card(new StackPanel { Spacing = 12, Children = { Header(), _step1, _step2 } });
        BuildStep1();
        BuildStep2();
        ActionControls.AcceptImageDrops((Border)Root, files => { if (_step2.Visibility == Visibility.Visible) AddImages(files); }, ShowError, anyFile: true);
        // Ctrl+Enter creates from anywhere in the card; Esc in the draft goes back to an empty note.
        var create = new KeyboardAccelerator { Key = VirtualKey.Enter, Modifiers = VirtualKeyModifiers.Control };
        create.Invoked += async (_, e) => { if (_step2.Visibility == Visibility.Visible) { e.Handled = true; await CreateAsync(); } };
        Root.KeyboardAccelerators.Add(create);
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        ShowProject();
        // The project's own types for the tiles, once the panel shows.
        var loaded = false;
        ((FrameworkElement)Root).Loaded += (_, _) => { if (loaded) return; loaded = true; _ = LoadPoolAsync(); };
    }

    public UIElement Root { get; }

    private UIElement Header()
    {
        var p = Theme.Current;
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = "New issue", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) });
        _projectKey.Foreground = Theme.B(p.Text2);
        Grid.SetColumn(_projectKey, 1);
        head.Children.Add(_projectKey);
        return head;
    }

    private string Project => _host.Settings.ProjectKeys.FirstOrDefault() ?? "Jira";

    private void ShowProject()
    {
        _projectKey.Text = Project;
    }

    // =====================================================================================================
    // Step 1
    // =====================================================================================================

    private void BuildStep1()
    {
        var p = Theme.Current;
        _input.Padding = new Thickness(12, 10, 12, 10);
        _input.TextChanged += (_, _) => OnInput();
        _input.SelectionChanged += (_, _) =>
        {
            if (_settingInput || _input.FocusState == FocusState.Unfocused) return;
            var at = NoteTokens.At(_input.Text, _input.SelectionStart);
            if (at?.Start != _lastActive?.Start || at?.Partial != _lastActive?.Partial) UpdateDrop();
        };
        _input.PreviewKeyDown += OnInputKey;
        _input.GotFocus += (_, _) => _ = LoadPoolAsync();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_input, "New issue note");

        _drop.Background = Theme.B(p.Card2);
        _drop.BorderBrush = Theme.B(p.Border);
        _drop.Child = _dropList;
        _matching.Foreground = Theme.B(p.Text3);
        _similarHead = Head("SIMILAR ISSUES", "· check it doesn't exist already");
        _divider = new Border { Height = 1, Background = Theme.B(p.Border), Margin = new Thickness(6, 4, 6, 4) };
        _hints = Hints();

        // The picked type's head: its icon and name, Back to the tiles.
        var back = CrewButton("\uE72B", "Back", text: true);
        back.Click += (_, _) => ShowKinds();
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _composeIcon.Foreground = Theme.B(p.Text1);
        _composeTitle.Foreground = Theme.B(p.Text1);
        head.Children.Add(_composeIcon);
        Grid.SetColumn(_composeTitle, 1);
        head.Children.Add(_composeTitle);
        Grid.SetColumn(back, 2);
        head.Children.Add(back);

        var generate = CrewButton("\uE945", "Generate", primary: true);
        generate.HorizontalAlignment = HorizontalAlignment.Right;
        generate.Click += async (_, _) => await GoDraftAsync(ai: true);

        _compose.Children.Add(head);
        _compose.Children.Add(_chips);
        _compose.Children.Add(_input);
        _compose.Children.Add(_drop);
        _compose.Children.Add(generate);
        _step1.Children.Add(_kinds);
        _step1.Children.Add(_compose);
        ArrangeKinds();
    }

    /// <summary>The tile for a type, built once and kept.</summary>
    private Border KindTile(string type)
    {
        if (_kindTiles.TryGetValue(type, out var have)) return have;
        var p = Theme.Current;
        var icon = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            Background = Theme.B(p.Card2),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            Child = new FontIcon { Glyph = Glyphs.Type(type), FontSize = 15, Foreground = Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        text.Children.Add(new TextBlock { Text = KindLabel(type), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = "New " + KindLabel(type).ToLowerInvariant(), FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis });
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(icon);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var tile = new Border
        {
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 9, 12, 9),
            Child = row,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, "New " + KindLabel(type).ToLowerInvariant());
        Pressable(tile, () => ShowCompose(type));
        _kindTiles[type] = tile;
        return tile;
    }

    /// <summary>
    /// The tiles, in this order: Issue (Jira's Bug), Task, Epic, each only where the project has the type (spelled as
    /// Jira has it). Every other type stays in the draft's type picker and @type. Kept tiles are re-arranged, never
    /// rebuilt.
    /// </summary>
    private void ArrangeKinds()
    {
        var types = new[] { "Bug", "Task", "Epic" }
            .Select(k => _types.FirstOrDefault(t => t.Equals(k, StringComparison.OrdinalIgnoreCase)))
            .OfType<string>().ToList();
        if (types.Count == 0) types = ["Bug", "Task", "Epic"];
        _kinds.Children.Clear();
        _kinds.ColumnDefinitions.Clear();
        for (var i = 0; i < types.Count; i++)
        {
            _kinds.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tile = KindTile(types[i]);
            Grid.SetColumn(tile, i);
            _kinds.Children.Add(tile);
        }
    }

    /// <summary>What a tile calls a type: Jira's Bug is an Issue here.</summary>
    private static string KindLabel(string type) => type.Equals("Bug", StringComparison.OrdinalIgnoreCase) ? "Issue" : type;

    /// <summary>The description box for a type, focused.</summary>
    private void ShowCompose(string type)
    {
        _kind = type;
        _composeIcon.Glyph = Glyphs.Type(type);
        var label = KindLabel(type).ToLowerInvariant();
        _composeTitle.Text = "New " + label;
        _input.PlaceholderText = $"Describe the {label}: what to do and why. @ tags a person, sets difficulty, a date or an epic.";
        _kinds.Visibility = Visibility.Collapsed;
        _compose.Visibility = Visibility.Visible;
        _ = LoadPoolAsync();
        _input.Focus(FocusState.Programmatic);
    }

    /// <summary>Back to the tiles; what was typed goes.</summary>
    private void ShowKinds()
    {
        _kind = null;
        _tokens.Clear();
        RenderChips();
        SetInput("", 0);
        _drop.Visibility = Visibility.Collapsed;
        _compose.Visibility = Visibility.Collapsed;
        _kinds.Visibility = Visibility.Visible;
    }

    /// <summary>The chips show above the box while there are any.</summary>
    private void PadInput() => _chips.Visibility = _tokens.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

    private UIElement Hints()
    {
        var p = Theme.Current;
        static Border Key(string k, string border, string fg) => new()
        {
            BorderBrush = Theme.B(border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 0, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = k, FontSize = 11, FontFamily = SettingsKit.Mono, Foreground = Theme.B(fg) },
        };
        StackPanel Hint(string k, string text) => new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                Key(k, p.Border, p.Text2),
                new TextBlock { Text = text, FontSize = 12, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center },
            },
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Padding = new Thickness(10, 8, 10, 4) };
        row.Children.Add(Hint("↑↓", "move"));
        row.Children.Add(Hint("↵", "on an issue: open it"));
        return new Border { BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 4, 0, 0), Child = row };
    }

    private UIElement Head(string title, string? note = null)
    {
        var p = Theme.Current;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Padding = new Thickness(10, 8, 10, 4) };
        head.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold, CharacterSpacing = 80, Foreground = Theme.B(p.Text2) });
        if (note is not null) head.Children.Add(new TextBlock { Text = note, FontSize = 11, Margin = new Thickness(6, 0, 0, 0), Foreground = Theme.B(p.Text3) });
        return head;
    }

    /// <summary>The open issues (parents and similar) and the issue types, shown as kept, then with what changed in Jira since.</summary>
    private async Task LoadPoolAsync()
    {
        try { _board = _host.State.LoadBoard(); } catch (Exception ex) { Log.Write("new issue: board: " + ex.Message); }
        try
        {
            _types = await _host.IssueTypeNamesAsync(CancellationToken.None);
            ArrangeKinds();
            Take(await _host.OpenIssues.ListAsync());
            Take(await _host.OpenIssues.CheckAsync());
        }
        catch (Exception ex) { Log.Write("new issue: issues: " + ex.Message); }
    }

    private void Take(IReadOnlyList<JiraIssue> open)
    {
        if (ReferenceEquals(open, _open)) return;
        _open = open;
        _textHits.Clear(); // found before the change: a deleted issue would still be offered
        if (_input.Text.Length > 0) UpdateDrop();
    }

    private NoteContext Ctx()
    {
        var s = _host.Settings;
        var reserved = s.DiscordChannels.Select(c => c.Handle).Concat(s.BaseBranches).ToList();
        return new NoteContext(s.Team, s.Me(), _types, _open, DateOnly.FromDateTime(DateTime.Today), reserved, s.ClaudeTasks);
    }

    private void OnInput()
    {
        if (_settingInput) return;
        _dismissed = false;
        AutoChip();
        UpdateDrop();
    }

    /// <summary>A whole @token followed by a space (typed, not picked) becomes a chip too.</summary>
    private void AutoChip()
    {
        var text = _input.Text;
        var caret = _input.SelectionStart;
        if (caret < 2 || caret > text.Length || text[caret - 1] != ' ') return;
        var start = caret - 2;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
        if (text[start] != '@') return;
        // An @person stays text: it tags them (a mention in Jira), it doesn't assign.
        if (NoteTokens.Resolve(text[(start + 1)..(caret - 1)], Ctx()) is not { } token || token.Kind == TokenKind.Person) return;
        AddChip(token);
        SetInput(text.Remove(start, caret - start), start);
    }

    private void SetInput(string text, int caret)
    {
        _settingInput = true;
        _input.Text = text;
        _input.SelectionStart = Math.Clamp(caret, 0, text.Length);
        _settingInput = false;
    }

    private void AddChip(NoteToken token)
    {
        _tokens.RemoveAll(t => t.Kind == token.Kind); // one of a kind: the last one wins
        _tokens.Add(token);
        RenderChips();
    }

    private void RenderChips()
    {
        var p = Theme.Current;
        _chips.Children.Clear();
        foreach (var t in _tokens)
        {
            var (bg, fg) = t.Kind switch
            {
                TokenKind.Type => (Theme.Soft(p.Info), p.InfoText),
                TokenKind.Person => (Theme.Soft(p.Accent), p.AccentText),
                _ => (Theme.B(p.Card2), p.Text1),
            };
            var label = t.Kind == TokenKind.Parent ? t.Value : t.Label;
            var chip = new Button
            {
                Padding = new Thickness(7, 2, 5, 3),
                MinHeight = 0,
                CornerRadius = new CornerRadius(5),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = 13, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.B(fg), VerticalAlignment = VerticalAlignment.Center },
                        new FontIcon { Glyph = "\uE711", FontSize = 8, Foreground = Theme.B(fg), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            Style(chip, ButtonKind.Text);
            chip.Background = bg; // after Style: the chip's own colour
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, $"Remove {label}");
            var token = t;
            chip.Click += (_, _) => { _tokens.Remove(token); RenderChips(); _input.Focus(FocusState.Programmatic); UpdateDrop(); };
            _chips.Children.Add(chip);
        }
        PadInput();
    }

    private void OnInputKey(object sender, KeyRoutedEventArgs e)
    {
        var open = _drop.Visibility == Visibility.Visible && _options.Count > 0;
        switch (e.Key)
        {
            case VirtualKey.Down when open:
                Highlight(Math.Min(_hi + 1, _options.Count - 1));
                e.Handled = true;
                break;
            case VirtualKey.Up when open:
                Highlight(Math.Max(_hi - 1, -1));
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                // Enter picks the highlighted suggestion, Ctrl+Enter generates; a plain Enter is a new line.
                if (open && _hi >= 0) { _options[_hi].Run(); e.Handled = true; }
                else if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
                {
                    e.Handled = true;
                    _ = GoDraftAsync(ai: true);
                }
                break;
            case VirtualKey.Tab:
                if (open && _hi >= 0 && !_options[_hi].Issue) { _options[_hi].Run(); e.Handled = true; }
                else if (open && _hi < 0 && _options.FirstOrDefault(o => !o.Issue) is { Row: not null } first) { first.Run(); e.Handled = true; }
                else if (_input.Text.Trim().Length > 0 || _tokens.Count > 0) { _ = GoDraftAsync(ai: false); e.Handled = true; }
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                if (open) { _dismissed = true; _drop.Visibility = Visibility.Collapsed; }
                else ShowKinds();
                break;
            case VirtualKey.Back when _input.SelectionStart == 0 && _input.SelectionLength == 0 && _tokens.Count > 0:
                _tokens.RemoveAt(_tokens.Count - 1);
                RenderChips();
                UpdateDrop();
                e.Handled = true;
                break;
        }
    }

    /// <summary>The dropdown: @ suggestions for the token at the caret, then similar issues; rows kept by id and re-arranged.</summary>
    private void UpdateDrop()
    {
        var text = _input.Text;
        var ctx = Ctx();
        var active = _lastActive = NoteTokens.At(text, _input.SelectionStart);
        var groups = new List<(string Head, List<(string Id, string Label, string? Detail, Action Run, Func<UIElement> Lead)> Rows)>();
        if (active is not null)
        {
            var sugs = NoteTokens.Suggest(active.Partial, ctx);
            foreach (var kind in new[] { TokenKind.Watcher, TokenKind.Person, TokenKind.Type, TokenKind.Points, TokenKind.Due, TokenKind.Parent })
            {
                var rows = sugs.Where(s => s.Token.Kind == kind).Select(s => (
                    Id: $"{kind}|{s.Insert}",
                    Label: s.Token.Kind == TokenKind.Parent ? s.Token.Label : s.Token.Label,
                    Detail: s.Detail,
                    Run: s.Token.Kind == TokenKind.Person ? (Action)(() => PickText(active, s.Insert)) : () => PickToken(active, s.Token), // a person: an @tag in the text
                    Lead: (Func<UIElement>)(() => LeadFor(s.Token)))).ToList();
                if (rows.Count > 0) groups.Add((KindHead(kind), rows));
            }
            // Discord channels (@discord adds the meet link) and base branches stay text in the note.
            var partial = active.Partial;
            var discord = _host.Settings.DiscordChannels.Where(c => c.Handle.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                .Select(c => ($"discord|{c.Handle}", $"@{c.Handle}", (string?)$"add the {c.Name} link", (Action)(() => PickText(active, c.Handle)), (Func<UIElement>)(() => Glyph("\uE8F2")))).ToList();
            if (discord.Count > 0) groups.Add(("LINKS", discord));
            var branches = _host.Settings.BaseBranches.Where(b => b.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                .Select(b => ($"branch|{b}", $"@{b}", (string?)"branch", (Action)(() => PickText(active, b)), (Func<UIElement>)(() => Glyph("\uE8B7")))).ToList();
            if (branches.Count > 0) groups.Add(("BRANCH", branches));
        }

        // Similar issues: the note's words without its @tokens.
        var (free, _) = NoteTokens.Parse(text, ctx);
        free = string.Join(' ', free.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !w.StartsWith('@')));
        var similar = free.Length >= 3 ? SimilarIssues.Find(free, Pool(free)) : [];
        if (free.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3) SearchSoon(free);

        _dropList.Children.Clear();
        _options.Clear();
        var first = true;
        foreach (var (head, rows) in groups)
        {
            _dropList.Children.Add(KindHeadRow(head, first ? active?.Partial : null));
            first = false;
            foreach (var r in rows)
            {
                var (row, hint) = SugRow(r.Id, r.Label, r.Detail, r.Lead);
                _dropList.Children.Add(row);
                _options.Add((row, r.Run, false, hint));
            }
        }
        if (similar.Count > 0)
        {
            if (groups.Count > 0) _dropList.Children.Add(_divider);
            _dropList.Children.Add(_similarHead);
            foreach (var s in similar)
            {
                var row = IssueRowFor(s);
                _dropList.Children.Add(row.Root);
                var key = s.Issue.Key;
                _options.Add((row.Root, () => App.OpenIssue(key), true, null));
            }
        }
        _dropList.Children.Add(_hints);
        _drop.Visibility = _options.Count > 0 && !_dismissed && (text.Length > 0 || _tokens.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        Highlight(-1);
    }

    private IEnumerable<JiraIssue> Pool(string free) =>
        _open.Concat(_board).Concat(_textHits.TryGetValue(free, out var hits) ? hits : []);

    /// <summary>For a note of 3+ words: Jira's text search too (debounced, once per note), merged into the matches.</summary>
    private void SearchSoon(string free)
    {
        if (_textHits.ContainsKey(free)) return;
        _searchSoon ??= CreateTimer(400, async () =>
        {
            var q = _pendingSearch;
            if (q is null || _textHits.ContainsKey(q)) return;
            try { _textHits[q] = await _host.TextSearchAsync(q, CancellationToken.None); }
            catch (Exception ex) { _textHits[q] = []; Log.Write("new issue: text search: " + ex.Message); }
            if (_step1.Visibility == Visibility.Visible && _input.Text.Contains(q.Split(' ')[0], StringComparison.OrdinalIgnoreCase)) UpdateDrop();
        });
        _pendingSearch = free;
        _searchSoon.Stop();
        _searchSoon.Start();
    }

    private string? _pendingSearch;

    private static DispatcherQueueTimer CreateTimer(int ms, Action tick)
    {
        var t = DispatcherQueue.GetForCurrentThread().CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = false;
        t.Tick += (_, _) => tick();
        return t;
    }

    private static string KindHead(TokenKind kind) => kind switch
    {
        TokenKind.Person => "TAG",
        TokenKind.Type => "TYPE",
        TokenKind.Points => "DIFFICULTY",
        TokenKind.Due => "EXPECTED BY",
        TokenKind.Watcher => "AGENT",
        _ => "PARENT",
    };

    private UIElement KindHeadRow(string head, string? partial)
    {
        if (!_heads.TryGetValue(head, out var row))
        {
            var p = Theme.Current;
            row = new StackPanel { Orientation = Orientation.Horizontal, Padding = new Thickness(10, 8, 10, 4) };
            row.Children.Add(new TextBlock { Text = head, FontSize = 11, FontWeight = FontWeights.SemiBold, CharacterSpacing = 80, Foreground = Theme.B(p.Text2) });
            _heads[head] = row;
        }
        // The one "matching" note moves to the first head. Its holder is kept here: Parent comes back null once the
        // list was cleared, and adding it again while still held threw (and the dropdown never showed).
        _matchingIn?.Children.Remove(_matching);
        _matchingIn = null;
        if (partial is not null)
        {
            _matching.Text = $"· matching “@{partial}”";
            row.Children.Add(_matching);
            _matchingIn = row;
        }
        return row;
    }

    private UIElement LeadFor(NoteToken t) => t.Kind switch
    {
        TokenKind.Person => Avatar(t.Label, 22),
        TokenKind.Type => Glyph(Glyphs.Type(t.Value.ToLowerInvariant())),
        TokenKind.Points => Glyph("\uE7B8"),
        TokenKind.Due => Glyph("\uE787"),
        TokenKind.Watcher => Glyph("\uE99A"),
        _ => Glyph(Glyphs.Type("epic")),
    };

    private static FontIcon Glyph(string glyph) => new() { Glyph = glyph, FontSize = 14, Width = 22, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.B(Theme.Current.Text2) };

    private (Border Row, TextBlock? Hint) SugRow(string id, string label, string? detail, Func<UIElement> makeLead)
    {
        if (_sugRows.TryGetValue(id, out var kept)) return kept;
        var lead = makeLead();
        var p = Theme.Current;
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(lead);
        var text = new TextBlock { Text = label, FontSize = 13.5, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (detail is not null)
        {
            var d = new TextBlock { Text = detail, FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(d, 2);
            grid.Children.Add(d);
        }
        var hint = new TextBlock { Text = "Tab to insert", FontSize = 12, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        Grid.SetColumn(hint, 3);
        grid.Children.Add(hint);
        var row = OptionRow(grid);
        _sugRows[id] = (row, hint);
        return (row, hint);
    }

    private Border OptionRow(UIElement content)
    {
        var row = new Border { Padding = new Thickness(10, 7, 10, 7), CornerRadius = new CornerRadius(6), Background = Theme.B(Theme.Current.Card2, 0), Child = content };
        row.Tapped += (_, _) => { if (_options.FindIndex(o => o.Row == row) is var i and >= 0) _options[i].Run(); };
        Hover(row, () => { if (_options.FindIndex(o => o.Row == row) is var i and >= 0 && i != _hi) row.Background = Theme.B(Theme.Current.Border, 0x80); },
            () => { if (_options.FindIndex(o => o.Row == row) is var i && i != _hi) row.Background = Theme.B(Theme.Current.Card2, 0); });
        return row;
    }

    private void Highlight(int index)
    {
        var p = Theme.Current;
        _hi = index;
        for (var i = 0; i < _options.Count; i++)
        {
            var on = i == index;
            _options[i].Row.Background = on ? Theme.Soft(p.Accent) : Theme.B(p.Card2, 0);
            if (_options[i].Hint is { } h) h.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        if (index >= 0) _options[index].Row.StartBringIntoView();
    }

    private sealed record IssueRow(Border Root, TextBlock Key, TextBlock Summary, Border Badge);

    private IssueRow IssueRowFor(SimilarIssue s)
    {
        var p = Theme.Current;
        if (!_issueRows.TryGetValue(s.Issue.Key, out var row))
        {
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var key = new TextBlock { Text = s.Issue.Key, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var summary = new TextBlock { FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
            var badge = new Border();
            Grid.SetColumn(summary, 1);
            Grid.SetColumn(badge, 2);
            grid.Children.Add(key);
            grid.Children.Add(summary);
            grid.Children.Add(badge);
            row = new IssueRow(OptionRow(grid), key, summary, badge);
            _issueRows[s.Issue.Key] = row;
        }
        // What changes with the note: the bold words, and the status.
        var struck = Struck(s.Issue);
        row.Key.Foreground = Theme.B(struck ? p.Text3 : p.AccentText);
        row.Summary.Foreground = Theme.B(struck ? p.Text3 : p.Text1);
        row.Summary.TextDecorations = struck ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None;
        row.Summary.Inlines.Clear();
        foreach (var (text, bold) in SimilarIssues.Spans(s.Issue.Summary, s.Matched))
            row.Summary.Inlines.Add(new Run { Text = text, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal });
        PaintBadge(row.Badge, s.Issue);
        return row;
    }

    /// <summary>Won't Do (and the like): greyed and struck through.</summary>
    private static bool Struck(JiraIssue i) =>
        !SimilarIssues.IsOpen(i) && System.Text.RegularExpressions.Regex.IsMatch(i.Status, @"won'?t|cancel|reject|duplicate|invalid", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The status as a small badge in its category's colour: new grey, in progress accent, review blue, done green.</summary>
    private static void PaintBadge(Border badge, JiraIssue i)
    {
        var p = Theme.Current;
        var review = i.Status.Contains("review", StringComparison.OrdinalIgnoreCase);
        var (bg, fg, outline) = Struck(i) ? (Theme.B(p.Card2, 0), p.Text2, true)
            : !SimilarIssues.IsOpen(i) ? (Theme.Soft(p.Success), p.SuccessText, false)
            : review ? (Theme.Soft(p.Info), p.InfoText, false)
            : i.StatusCategory == "indeterminate" ? (Theme.Soft(p.Accent), p.AccentText, false)
            : (Theme.B(p.Border), p.Text1, false);
        badge.Background = bg;
        badge.BorderBrush = Theme.B(p.Border);
        badge.BorderThickness = new Thickness(outline ? 1 : 0);
        badge.CornerRadius = new CornerRadius(4);
        badge.Padding = new Thickness(7, 1, 7, 2);
        badge.VerticalAlignment = VerticalAlignment.Center;
        badge.Child = new TextBlock { Text = i.Status.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Theme.B(fg) };
    }

    private void PickToken(ActiveToken active, NoteToken token)
    {
        AddChip(token);
        var text = _input.Text;
        var end = Math.Min(active.End, text.Length);
        var start = Math.Min(active.Start, end);
        // The @word goes (and one space after it), the caret stays where it was.
        if (end < text.Length && text[end] == ' ') end++;
        SetInput(text.Remove(start, end - start), start);
        _input.Focus(FocusState.Programmatic);
        UpdateDrop();
    }

    private void PickText(ActiveToken active, string handle)
    {
        var text = _input.Text;
        var end = Math.Min(active.End, text.Length);
        var insert = "@" + handle + " ";
        SetInput(text[..active.Start] + insert + text[end..].TrimStart(), active.Start + insert.Length);
        _input.Focus(FocusState.Programmatic);
        UpdateDrop();
    }

    /// <summary>
    /// <see cref="Prefill"/> that never loses work: text already in the description gets this under it. False, and
    /// nothing changes, while an issue is on its second step (finish or cancel it first).
    /// </summary>
    public bool Offer(string text)
    {
        if (_step2.Visibility == Visibility.Visible) return false;
        if (_input.Text.Trim().Length == 0) { Prefill(text); return true; }
        _input.Text = _input.Text.TrimEnd() + "\n\n" + text;
        _input.Focus(FocusState.Programmatic);
        _input.SelectionStart = _input.Text.Length;
        return true;
    }

    /// <summary>Opens the description box (a Task unless the text has an @type) with text in it, focused at the end.</summary>
    /// <param name="assignTo">Someone the new issue is for: their assignee chip is set (an @name in the text only tags).</param>
    public void Prefill(string text, TeamMember? assignTo = null)
    {
        ResetAll();
        ShowCompose("Task");
        if (assignTo is not null && NoteTokens.Resolve(NoteTokens.HandleOf(assignTo, Ctx()), Ctx()) is { Kind: TokenKind.Person } person) AddChip(person);
        _input.Text = text;
        _input.Focus(FocusState.Programmatic);
        _input.SelectionStart = _input.Text.Length;
    }

    // =====================================================================================================
    // Step 2
    // =====================================================================================================

    private void BuildStep2()
    {
        var p = Theme.Current;
        // ✦ Drafted from `note` · Edit note
        var spark = new FontIcon { Glyph = "\uE945", FontSize = 13, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center };
        _sourceLabel.Foreground = Theme.B(p.Text2);
        _sourceNote.FontFamily = SettingsKit.Mono;
        _sourceNote.Foreground = Theme.B(p.Text1);
        var noteChip = new Border { Background = Theme.B(p.Card2), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Child = _sourceNote, VerticalAlignment = VerticalAlignment.Center };
        var source = new Grid { ColumnSpacing = 8 };
        source.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        source.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        source.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        source.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_sourceLabel, 1);
        Grid.SetColumn(noteChip, 2);
        noteChip.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(_editNote, 3);
        _editNote.Foreground = Theme.B(p.AccentText);
        _editNote.Click += (_, _) => EditNote();
        source.Children.Add(spark);
        source.Children.Add(_sourceLabel);
        source.Children.Add(noteChip);
        source.Children.Add(_editNote);

        // Looks similar to KEY summary · STATUS · Open · ✕
        _strip.Background = Theme.Soft(p.Info);
        _strip.BorderBrush = Theme.B(p.Info, 0x55);
        _stripText.Foreground = Theme.B(p.Text1);
        var open = new HyperlinkButton { Content = "Open", Padding = new Thickness(6, 0, 6, 0), MinHeight = 0, FontSize = 12.5, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center };
        open.Click += (_, _) => { if (_stripKey is { } k) App.OpenIssue(k); };
        var dismiss = IconButton("\uE711", "Dismiss");
        dismiss.Width = dismiss.Height = 24;
        ((FontIcon)dismiss.Content).FontSize = 9;
        dismiss.Click += (_, _) => { _stripDismissed = _stripKey; _strip.Visibility = Visibility.Collapsed; };
        var strip = new Grid { ColumnSpacing = 10 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            strip.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var lens = new FontIcon { Glyph = "\uE721", FontSize = 13, Foreground = Theme.B(p.InfoText), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_stripText, 1);
        Grid.SetColumn(_stripBadge, 2);
        Grid.SetColumn(open, 3);
        Grid.SetColumn(dismiss, 4);
        strip.Children.Add(lens);
        strip.Children.Add(_stripText);
        strip.Children.Add(_stripBadge);
        strip.Children.Add(open);
        strip.Children.Add(dismiss);
        _strip.Child = strip;

        // Title and description: boxed, editable, with a skeleton while the AI writes them.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_title, "Title");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_description, "Description");
        _description.PlaceholderText = DescriptionHint;
        ((FrameworkElement)_titleBone).Margin = new Thickness(12, 0, 140, 0);
        ((FrameworkElement)_titleBone).VerticalAlignment = VerticalAlignment.Center;
        ((FrameworkElement)_titleBone).IsHitTestVisible = false;
        ((FrameworkElement)_descBone).Margin = new Thickness(12, 12, 40, 0);
        ((FrameworkElement)_descBone).IsHitTestVisible = false;
        ((FrameworkElement)_descBone).VerticalAlignment = VerticalAlignment.Top;
        // TextChanged comes after the change has returned, so a flag set around Crew's own edit can't tell them apart:
        // the text is compared with what Crew put there instead.
        _title.TextChanged += (_, _) => { if (_title.Text != _titleSet) { _titleTyped = true; HideError(); } ShowBones(); DraftSoon(); };
        _description.TextChanged += (_, _) => { if (_description.Text != _descSet) { _descTyped = true; HideError(); } ShowBones(); DraftSoon(); };
        _title.KeyDown += async (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; await CreateAsync(); } };
        _step2.PreviewKeyDown += async (_, e) =>
        {
            var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (e.Key == VirtualKey.Enter && ctrl) { e.Handled = true; await CreateAsync(); }
            else if (e.Key == VirtualKey.Escape) { e.Handled = true; await CancelAsync(); }
        };
        // Screenshots, copied files (a video too) and image paths attach; other text is inserted at the caret.
        _description.Paste += async (_, e) =>
        {
            e.Handled = true;
            try
            {
                var (pasted, plain) = await Images.ReadPasteAsync(Windows.ApplicationModel.DataTransfer.Clipboard.GetContent(), anyFile: true);
                if (pasted.Count > 0) { AddImages(pasted); return; }
                if (string.IsNullOrEmpty(plain)) return;
                PasteText(_description, plain, AddImages); // a long paste can become an attached file
            }
            catch (Exception ex) { ShowError("Couldn't paste: " + ex.Message); }
        };

        // Pills, one wrapping row: type, difficulty, expected by, assignee and epic (each with its suggestion).
        var pills = new PullRequestsPage.WrapRow { Spacing = 6, LineSpacing = 6 };
        pills.Children.Add(_type.Root);
        pills.Children.Add(_plan.Root);
        // Auto: Jeff picks the dev who fits the issue as typed so far.
        _assignee.Auto = _host.AutoAssigner.For(() => new Crew.Core.Ai.AutoAssign.Issue(null, _title.Text, _description.Text, _type.Selected, People: RolePeople()));
        // And without a click: with Jeff set up, its pick shows as a suggestion once typing stops.
        _assignee.Changed += _ => ShowAssigneeSuggestion();
        _type.Changed += _ => SuggestAssigneeSoon();
        _type.Changed += t => _ = LoadRoleFieldsAsync();
        _assigneeSuggest.Click += () =>
        {
            if (_assigneePick is not { } pick) return;
            _assignee.Set(_assigneeFixed, _host.Settings.Team, pick.Member.AccountId);
            ShowAssigneeSuggestion();
        };
        pills.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _assignee.Root, _assigneeSuggest.Root } });
        // Auto: Jeff picks the epic the issue belongs under, from the active sprint's epics.
        _parent.Picker.Auto = _host.AutoAssigner.ForParent(() => new Crew.Core.Ai.AutoAssign.Issue(null, _title.Text, _description.Text, _type.Selected));
        pills.Children.Add(_parent.Root);
        // Linked work items, made once the issue exists.
        pills.Children.Add(_links.Root);

        _error.Foreground = Theme.B(p.CriticalText);

        // Footer: Ctrl ↵ create · Cancel · Create. The hint shows only when the card is wide enough for it.
        var hint = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0, 6, 1),
                    Child = new TextBlock { Text = "Ctrl ↵", FontSize = 11, FontFamily = SettingsKit.Mono, Foreground = Theme.B(p.Text2) },
                },
                new TextBlock { Text = "create", FontSize = 12, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center },
            },
        };
        var cancel = CrewButton("\uE711", "Cancel", text: true);
        cancel.Click += async (_, _) => await CancelAsync();
        _create.Click += async (_, _) => await CreateAsync();
        var footer = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 10, 0, 0), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 1, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(cancel, 1);
        Grid.SetColumn(_create, 2);
        footer.Children.Add(hint);
        footer.Children.Add(cancel);
        footer.Children.Add(_create);
        footer.SizeChanged += (_, e) =>
        {
            // Measured from its parts: a collapsed panel measures 0 wide.
            var inf = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
            var need = hint.Spacing * (hint.Children.Count - 1);
            foreach (var c in hint.Children) { c.Measure(inf); need += c.DesiredSize.Width; }
            var room = e.NewSize.Width - cancel.ActualWidth - _create.ActualWidth - footer.ColumnSpacing * 2;
            hint.Visibility = need <= room ? Visibility.Visible : Visibility.Collapsed;
        };

        _step2.Children.Add(source);
        _step2.Children.Add(_strip);
        _step2.Children.Add(Field("Title", new Grid { Children = { _title, _titleBone } }));
        _step2.Children.Add(Field("Description", new StackPanel { Spacing = 6, Children = { new Grid { Children = { _description, _descBone } }, _files.Root, LinksUnder(_description) } }));
        _step2.Children.Add(pills);
        _step2.Children.Add(_error);
        _step2.Children.Add(footer);
    }

    private static UIElement Field(string label, UIElement box)
    {
        var p = Theme.Current;
        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 0, 0, 5),
            Children =
            {
                new TextBlock { Text = label, FontSize = 12, Foreground = Theme.B(p.Text2) },
                new FontIcon { Glyph = "\uE70F", FontSize = 11, Foreground = Theme.B(p.Text2) },
            },
        };
        return new StackPanel { Children = { head, box } };
    }

    private const string DescriptionHint = "Paste or drop screenshots, videos or files here to attach them.";

    private void ShowBones()
    {
        _titleBone.Visibility = _drafting && _title.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _descBone.Visibility = _drafting && _description.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        // The hint stays out while the skeleton shows: it was drawn over the skeleton's lines.
        _description.PlaceholderText = _descBone.Visibility == Visibility.Visible ? "" : DescriptionHint;
    }

    /// <summary>The suggested parent and the similar strip follow the title and description, a moment after typing stops.</summary>
    private void DraftSoon()
    {
        if (_step2.Visibility != Visibility.Visible) return;
        _draftSoon ??= CreateTimer(400, () => { SuggestParent(); ShowSimilarStrip(); });
        _draftSoon.Stop();
        _draftSoon.Start();
        SuggestAssigneeSoon();
    }

    /// <summary>Asks Jeff who fits, a while after typing stops (longer than the epic: each ask reads Jira and calls Jeff).</summary>
    private void SuggestAssigneeSoon()
    {
        if (_step2.Visibility != Visibility.Visible || !_host.Jeff.Configured) return;
        _assigneeSoon ??= CreateTimer(1200, () => _ = SuggestAssigneeAsync());
        _assigneeSoon.Stop();
        _assigneeSoon.Start();
    }

    /// <summary>
    /// Jeff's pick for the issue as typed, shown as the suggestion while no one is assigned. Only with Jeff set up and
    /// a title; nothing shows when it can't pick (the Auto row in the list says why when asked).
    /// </summary>
    private async Task SuggestAssigneeAsync()
    {
        if (_step2.Visibility != Visibility.Visible || _drafting || !_host.Jeff.Configured) return;
        if (_assignee.Selected.Length > 0) { ShowAssigneeSuggestion(); return; }
        var issue = new Crew.Core.Ai.AutoAssign.Issue(null, _title.Text.Trim(), _description.Text.Trim(), _type.Selected, People: RolePeople());
        if (issue.Title.Length == 0) { _assigneePick = null; _assigneeAskedFor = null; ShowAssigneeSuggestion(); return; }
        var askFor = issue.Type + "\n" + issue.Title + "\n" + issue.Description;
        if (askFor == _assigneeAskedFor) return;
        _assigneeAskedFor = askFor;
        _assigneeAsk?.Cancel();
        var ask = _assigneeAsk = new CancellationTokenSource();
        var run = _run;
        try
        {
            var (result, problem) = await _host.AutoAssigner.RunAsync(issue, ask.Token);
            if (ask.IsCancellationRequested || run != _run) return;
            _assigneePick = result?.Pick;
            if (problem is not null) Crew.App.Services.Log.Write("assignee suggestion: " + problem);
            ShowAssigneeSuggestion();
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The chip shows Jeff's pick while no one is assigned; choosing anyone hides it.</summary>
    private void ShowAssigneeSuggestion()
    {
        if (_assigneePick is not { } pick || _assignee.Selected.Length > 0 || _step2.Visibility != Visibility.Visible) { _assigneeSuggest.Hide(); return; }
        var name = Crew.App.Services.PeopleNames.Of(pick.Member.AccountId, pick.Member.DisplayName); // as the dropdown names them
        _assigneeSuggest.Show(Avatar(name, 18), name, pick.Fit, $"Assign to the suggested {name}, {pick.Fit}");
    }

    /// <summary>A new draft or none: no suggestion, and no ask still running.</summary>
    private void ResetAssigneeSuggestion()
    {
        _assigneeSoon?.Stop();
        _assigneeAsk?.Cancel();
        _assigneeAsk = null;
        _assigneeAskedFor = null;
        _assigneePick = null;
        _assigneeSuggest.Hide();
    }

    /// <summary>From the title, the description and the note's words (all the AI hasn't written yet is the note).</summary>
    private void SuggestParent() => _parent.For(_freeText + " " + _title.Text + "\n" + _description.Text);

    private void ShowSimilarStrip()
    {
        var p = Theme.Current;
        var top = SimilarIssues.Find(_title.Text + " " + _freeText, Pool(_freeText)).FirstOrDefault();
        if (top is null || top.Score < SimilarIssues.WarnAt || !top.Open || top.Issue.Key == _stripDismissed)
        {
            _strip.Visibility = Visibility.Collapsed;
            _stripKey = null;
            return;
        }
        _stripKey = top.Issue.Key;
        _stripText.Inlines.Clear();
        _stripText.Inlines.Add(new Run { Text = "Looks similar to " });
        _stripText.Inlines.Add(new Run { Text = top.Issue.Key, FontWeight = FontWeights.Bold, Foreground = Theme.B(p.AccentText) });
        _stripText.Inlines.Add(new Run { Text = " " + top.Issue.Summary });
        PaintBadge(_stripBadge, top.Issue);
        _strip.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// From the note to the draft: the tokens set the pills at once (Task, Unassigned, 1 pt and two working days when
    /// none), then the AI writes the title and description. Tokens are never overwritten; a title typed meanwhile wins.
    /// </summary>
    /// <param name="ai">False (Tab): no AI, the note's words become the title.</param>
    private async Task GoDraftAsync(bool ai)
    {
        if (!_host.IsConfigured) { Toast(Root as FrameworkElement ?? _input, "Connect Crew to Jira first (Settings).", error: true); return; }
        var ctx = Ctx();
        var text = _input.Text;
        if (WatcherTask.AskedWhileOff(text, ctx))
        {
            // Without the switch, @claude would be dropped and a plain task drafted: say so, and keep the note.
            Toast(Root as FrameworkElement ?? _input, "@claude needs Claude tasks on in Settings.", error: true,
                action: ("Settings", () => App.ShowSettings("ClaudeTasks")));
            return;
        }
        var (free, typed) = NoteTokens.Parse(text, ctx);
        var tokens = _tokens.Where(t => typed.All(x => x.Kind != t.Kind)).Concat(typed).ToList();
        if (free.Trim().Length == 0 && tokens.Count == 0) return;
        _note = (text, _tokens.ToList(), _kind);

        var s = _host.Settings;
        var channels = s.DiscordChannels;
        var invites = CommentService.Invited(free, channels);
        // @people tag them: their names read as words in the note, and a "cc @sara" line in the description mentions
        // them in Jira. They aren't assigned (the assignee stays as picked, Unassigned by default).
        var tagged = NoteTokens.Tagged(free, ctx);
        var ccLine = tagged.Count > 0 ? "cc " + string.Join(' ', tagged.Select(m => "@" + NoteTokens.HandleOf(m, ctx))) : "";
        var note = CommentService.ExpandBranches(CommentService.WithoutInvites(NoteTokens.Untagged(free, ctx), channels), s.BaseBranches).Trim();
        _freeText = string.Join(' ', note.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !w.StartsWith('@')));
        var invitesText = string.Join("\n\n", new[] { invites.Count > 0 ? CommentService.InviteLines(invites) : "", ccLine }.Where(t => t.Length > 0));

        var type = tokens.FirstOrDefault(t => t.Kind == TokenKind.Type)?.Value ?? _kind ?? _types.FirstOrDefault(t => t.Equals("Task", StringComparison.OrdinalIgnoreCase)) ?? "Task";
        var today = DateOnly.FromDateTime(DateTime.Today);
        _defaults = (1, today.AddDays(QuickIssueService.CalendarDays(today, 2)));
        var points = tokens.FirstOrDefault(t => t.Kind == TokenKind.Points)?.Points ?? _defaults.Points;
        var due = tokens.FirstOrDefault(t => t.Kind == TokenKind.Due)?.Due ?? _defaults.Due;
        // @claude: a task for your own Jira watcher. It's yours (the watcher only picks up your tasks), and only the AI can
        // pick its projects and branches, so it's always drafted with AI.
        var watcher = tokens.Any(t => t.Kind == TokenKind.Watcher);
        if (watcher) ai = true;
        var person = tokens.FirstOrDefault(t => t.Kind == TokenKind.Person)?.Value ?? (watcher ? s.Me()?.AccountId : null);
        var parent = tokens.FirstOrDefault(t => t.Kind == TokenKind.Parent);

        _base = null;
        ShowDraft(
            source: ai ? "Drafted from" : "From",
            noteShown: string.Join(' ', tokens.Select(t => "@" + (t.Kind == TokenKind.Parent ? t.Value : t.Label)).Append(free)).Trim(),
            type, person, points, due,
            parent is null ? null : new IssueParent(parent.Value, _open.FirstOrDefault(i => i.Key == parent.Value)?.Summary ?? "", null));

        if (!ai)
        {
            SetText(_title, QuickIssueService.Clip(note.Length > 0 ? char.ToUpperInvariant(note[0]) + note[1..] : note, QuickIssueService.CreateMax));
            SetText(_description, invitesText);
            _draftedBy = null;
            Drafted();
            _title.Focus(FocusState.Programmatic);
            return;
        }

        _drafting = true;
        ShowBones();
        var run = ++_run;
        DraftedText? d = null;
        ClaudePicks? picks = null;
        string? watcherError = null;
        try
        {
            if (watcher) (d, picks, watcherError) = await _host.WatcherDraftAsync(note.Length > 0 ? note : type, type, CancellationToken.None);
            else d = await _host.DraftTextAsync(note.Length > 0 ? note : type, type, CancellationToken.None);
        }
        catch (Exception ex) { Log.Write("new issue: draft: " + ex.Message); }
        if (run != _run) return; // Edit note, Cancel or another draft since
        _drafting = false;
        d ??= new DraftedText(watcher ? WatcherTask.Title(QuickIssueService.Fallback(note)) : QuickIssueService.Fallback(note), note, null, null, null);
        if (watcher && d.By is null) watcherError ??= "The AI didn't answer, so no projects or branches were picked. Try again, or add the projects: and bases: lines by hand.";
        _draftedBy = d.By;
        if (!_titleTyped) SetText(_title, d.Summary);
        var description = (d.Description.TrimEnd() + (invitesText.Length > 0 ? "\n\n" + invitesText : "")).Trim();
        if (picks is not null) description = WatcherTask.WithLines(description, picks); // the watcher's lines stay last
        if (!_descTyped) SetText(_description, description);
        // The AI's estimate only where no token and no pick set one.
        var setPoints = tokens.Any(t => t.Kind == TokenKind.Points) || _plan.Points != _defaults.Points;
        var setDue = tokens.Any(t => t.Kind == TokenKind.Due) || _plan.Due != _defaults.Due;
        _plan.Set(setPoints ? _plan.Points : d.Points ?? _defaults.Points, setDue ? _plan.Due : d.Days is { } n ? today.AddDays(n) : _defaults.Due);
        _sourceLabel.Text = d.By is null ? "AI unavailable · from" : "Drafted from";
        Drafted();
        if (watcherError is not null) ShowError(watcherError);
    }

    private void Drafted()
    {
        ShowBones();
        SuggestParent();
        _ = _parent.LoadAsync();
        ShowSimilarStrip();
        SuggestAssigneeSoon();
    }

    private void SetText(TextBox box, string text)
    {
        box.Text = text;
        // Read back: the box keeps line breaks its own way (as carriage returns), and TextChanged compares with that.
        if (box == _title) _titleSet = box.Text;
        else _descSet = box.Text;
    }

    /// <summary>Shows the draft view with its pills set; title and description empty (the AI or the caller fills them).</summary>
    private void ShowDraft(string source, string noteShown, string type, string? personId, int? points, DateOnly? due, IssueParent? parent)
    {
        var s = _host.Settings;
        ShowProject();
        _sourceLabel.Text = source;
        _sourceNote.Text = string.Join(' ', noteShown.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)); // one line
        _stripDismissed = null;
        _strip.Visibility = Visibility.Collapsed;
        HideError();
        var types = _types.Contains(type, StringComparer.OrdinalIgnoreCase) ? _types : _types.Append(type).ToList();
        _type.Set(types.Select(t => (t, t, Glyphs.Type(t.ToLowerInvariant()))).ToList(), types.First(t => t.Equals(type, StringComparison.OrdinalIgnoreCase)));
        List<(string Tag, string Label)> fixedChoices = [("", "Unassigned")];
        if (s.Me() is { } me && s.Team.All(m => m.AccountId != me.AccountId)) fixedChoices.Add((me.AccountId, me.DisplayName + " (me)"));
        _assigneeFixed = fixedChoices;
        _assignee.Set(fixedChoices, s.Team, personId ?? "");
        ResetAssigneeSuggestion();
        _roleChosen.Clear();
        _ = LoadRoleFieldsAsync();
        _plan.Set(points, due);
        _parent.Reset();
        if (parent is not null) _parent.For("", null, parent);
        _titleTyped = _descTyped = false;
        SetText(_title, "");
        SetText(_description, "");
        _drop.Visibility = Visibility.Collapsed;
        _step1.Visibility = Visibility.Collapsed;
        _step2.Visibility = Visibility.Visible;
    }

    /// <summary>The people fields Jira's create screen has for the chosen type; with more than Assignee, the pill opens them.</summary>
    private async Task LoadRoleFieldsAsync()
    {
        var type = _type.Selected;
        var cacheKey = Project + "|" + type;
        try
        {
            if (!RoleFieldsByType.TryGetValue(cacheKey, out var fields))
                RoleFieldsByType[cacheKey] = fields = await _host.Jira.AssignmentFieldsAsync(Project, type, CancellationToken.None);
            if (_type.Selected != type) return; // another type picked meanwhile
            _roleFields = fields;
            foreach (var id in _roleChosen.Keys.Where(id => fields.All(f => f.Id != id)).ToList()) _roleChosen.Remove(id);
            _assignee.OpenInstead = fields.Any(f => f.Id != AssignmentFields.Assignee) ? OpenRoles : null; // only Assignee: its list, as before
        }
        catch (Exception ex) { Log.Write($"new issue: people fields of {type}: {ex.Message}"); }
    }

    /// <summary>The pill's click: a row per people field, the assignee's being the pill's own choice.</summary>
    private void OpenRoles()
    {
        var team = _host.Settings.Team;
        IReadOnlyList<JiraUser> me = _host.Settings.Me() is { } m ? [new JiraUser(m.AccountId, m.DisplayName + " (me)")] : [];
        _roles ??= NewRoles();
        _roles.Set(_roleFields.Select(f => new AssignmentsPicker.Row(f,
            f.Id == AssignmentFields.Assignee ? _assignee.Selected : _roleChosen.GetValueOrDefault(f.Id, ""),
            AssignmentsPicker.Fixed(f, me, team, _assigneeFixed))).ToList(), team);
        _roles.ShowAt((FrameworkElement)_assignee.Root);
    }

    /// <summary>Who is chosen for the other people fields so far (field name → name), for Jeff's assignee pick.</summary>
    private IReadOnlyDictionary<string, string> RolePeople() => _roleFields
        .Where(f => f.Id != AssignmentFields.Assignee && _roleChosen.GetValueOrDefault(f.Id, "").Length > 0)
        .Select(f => (f.Name, Who: _host.Settings.Team.FirstOrDefault(m => m.AccountId == _roleChosen[f.Id])?.DisplayName
            ?? (_host.Settings.Me() is { } me && me.AccountId == _roleChosen[f.Id] ? me.DisplayName : null)))
        .Where(x => x.Who is not null).DistinctBy(x => x.Name)
        .ToDictionary(x => x.Name, x => x.Who!);

    private AssignmentsPicker NewRoles()
    {
        // Jeff is told which field it fills and who is in the card's other rows at the click.
        var roles = new AssignmentsPicker((f, others) => _host.AutoAssigner.For(() => new Crew.Core.Ai.AutoAssign.Issue(null,
            _title.Text, _description.Text, _type.Selected, Role: f.Id == AssignmentFields.Assignee ? null : f.Name, People: others().Names, FieldId: f.Id, Held: others().Held)))
        {
            Counts = f => _host.RoleCountsAsync(f, null), // open tasks each person already holds in the role
            Joint = _host.AutoAssigner.JointAsync, // ⚡ Auto: the roles chosen together, as the team's history goes
        };
        roles.Changed += (f, id) =>
        {
            if (f.Id != AssignmentFields.Assignee) { _roleChosen[f.Id] = id; return; }
            _assignee.Set(_assigneeFixed, _host.Settings.Team, id);
            ShowAssigneeSuggestion();
        };
        return roles;
    }

    private TeamMember? ChosenAssignee()
    {
        var id = _assignee.Selected;
        if (id.Length == 0) return null;
        return _host.Settings.Team.FirstOrDefault(m => m.AccountId == id)
            ?? (_host.Settings.Me() is { } me && me.AccountId == id ? me : null);
    }

    private async Task CreateAsync()
    {
        if (_step2.Visibility != Visibility.Visible || !_create.IsEnabled) return;
        var title = _title.Text.Trim();
        if (title.Length == 0) { ShowError(_drafting ? "The AI is still writing the title: wait a moment or type one." : "Add a title."); return; }
        if (_plan.Problem is { } problem) { ShowError(problem); return; }
        var assignee = ChosenAssignee();
        // An @claude task must be what the watcher reads: assigned to you, with valid projects: and bases: lines.
        var watcherTask = _host.Settings.ClaudeTasks && WatcherTask.IsTitle(title);
        if (watcherTask)
        {
            var s = _host.Settings;
            var (_, why) = WatcherTask.Read(_description.Text, WatcherTask.Projects(s.ProjectPaths), s.BaseBranches);
            if (why is not null) { ShowError(why); return; }
            if (s.Me() is not { } me || assignee?.AccountId != me.AccountId) { ShowError("An @claude task must be assigned to you: your watcher only picks up your own tasks."); return; }
        }
        var draft = (_base ?? new IssueDraft(Project, _type.Selected, null, "", "", _note?.Text ?? "", _draftedBy)) with
        {
            Type = _type.Selected,
            Assignee = assignee,
            Summary = title,
            Description = _description.Text.Trim(),
            Parent = _parent.Selected.Length > 0 ? _parent.Selected : null,
            Points = _plan.Points,
            Roles = _roleFields.Where(f => f.Id != AssignmentFields.Assignee && _roleChosen.GetValueOrDefault(f.Id, "").Length > 0)
                .Select(f => (f, _roleChosen[f.Id])).ToList(),
        };
        _create.IsEnabled = false;
        HideError();
        try
        {
            var created = await _host.CreateIssueAsync(draft, CancellationToken.None, _plan.Plan, _files.Files.ToList());
            // Its linked work items, now that it exists (a failure leaves the issue as it is, and says so).
            var (made, linkError) = _links.Count > 0 ? await _links.MakeAsync(created.Key) : (0, null);
            Done(created, made);
            if (linkError is not null) Toast((FrameworkElement)Root, linkError, error: true, action: ("Open", () => App.OpenIssue(created.Key)));
            if (watcherTask) _ = CheckWatcherTitleAsync(created.Key);
        }
        catch (JiraException ex) when (ex.Message.StartsWith("Created ", StringComparison.Ordinal))
        {
            // The issue exists (its images, tier or date failed): never leave a draft that would create it twice.
            Settle(null);
            ResetAll();
            Show(ex.Message["Created ".Length..].Split(',')[0], ex.Message, error: true);
        }
        catch (JiraException ex) { ShowError(ex.Message); }
        catch (HttpRequestException ex) { ShowError("Can't reach Jira: " + ex.Message); }
        finally { _create.IsEnabled = true; }
    }

    /// <summary>
    /// A Jira automation can rewrite a new issue's title (INSTRUCT does, for bugs) a little after it's created. Without
    /// "@claude" at its start the watcher never picks the task up, so check once and say so.
    /// </summary>
    private async Task CheckWatcherTitleAsync(string key)
    {
        await Task.Delay(TimeSpan.FromSeconds(20));
        try
        {
            var issue = await _host.Jira.GetIssueAsync(key, CancellationToken.None);
            if (!WatcherTask.IsTitle(issue.Summary))
                Toast((FrameworkElement)Root, $"{key}'s title no longer starts with @claude, so your watcher won't pick it up.", error: true,
                    action: ("Open", () => App.OpenIssue(key)));
        }
        catch (Exception ex) { Log.Write($"new issue: {key}: title check: {ex.Message}"); }
    }

    /// <param name="links">The linked work items made on it.</param>
    private void Done(CreatedIssue created, int links = 0)
    {
        Settle(created);
        var with = links switch { 0 => "", 1 => " with 1 link", var n => $" with {n} links" };
        ResetAll(); // the tiles, ready for the next one
        Show(created.Key, $"Created {created.Key}{with}");
    }

    /// <summary>
    /// Opens a new issue beside the board, to change the rest or comment on it at once. False when it didn't (another
    /// issue was opened there meanwhile): the toast then has Open.
    /// </summary>
    public Func<string, bool>? ShowCreated { get; set; }

    private void Show(string key, string message, bool error = false)
    {
        var shown = ShowCreated?.Invoke(key) == true;
        Toast((FrameworkElement)Root, message, error, shown ? null : ("Open", () => App.OpenIssue(key)));
    }

    /// <summary>Back to an empty note; asks first when the title or description was typed by hand.</summary>
    private async Task CancelAsync()
    {
        if ((_titleTyped || _descTyped) && ((FrameworkElement)Root).XamlRoot is { } xr
            && !await ConfirmAsync(xr, "Drop this draft?", "The title or description you typed will be lost.", "Drop", "Keep editing"))
            return;
        Settle(null);
        ResetAll();
    }

    /// <summary>Back to the note as it was typed (its chips too).</summary>
    private void EditNote()
    {
        _run++;
        _drafting = false;
        var note = _note;
        ResetAll();
        if (note is { } n)
        {
            ShowCompose(n.Kind ?? "Task");
            _tokens.AddRange(n.Tokens);
            RenderChips();
            _input.Text = n.Text;
            _input.SelectionStart = n.Text.Length;
        }
    }

    private void ResetAll()
    {
        _run++;
        _drafting = false;
        ShowBones(); // no skeleton now: the description's hint is back
        _base = null;
        _note = null;
        _draftedBy = null;
        _files.Clear();
        HideError();
        _step2.Visibility = Visibility.Collapsed;
        _step1.Visibility = Visibility.Visible;
        ResetAssigneeSuggestion();
        ShowKinds();
        _links.Clear();
        _titleTyped = _descTyped = false;
    }

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
    }

    private void HideError() => _error.Visibility = Visibility.Collapsed;

    // =====================================================================================================
    // A widget's bug report, images
    // =====================================================================================================

    /// <summary>A widget's open bug report (crew.reportBug), waiting for Create or for the user to drop it.</summary>
    private TaskCompletionSource<CreatedIssue?>? _report;

    /// <summary>
    /// A widget's bug (crew.reportBug) in the draft as written, no AI, with its files attached. Ends with the created
    /// issue, or null when the user cancels, drafts another issue, or another report takes its place.
    /// </summary>
    /// <param name="from">The widget's name, shown at the top of the draft.</param>
    public Task<CreatedIssue?> ShowReport(IssueDraft draft, IReadOnlyList<UploadFile> files, string from)
    {
        Settle(null);
        ResetAll();
        var today = DateOnly.FromDateTime(DateTime.Today);
        _defaults = (1, today.AddDays(QuickIssueService.CalendarDays(today, 2)));
        ShowDraft("From", from, draft.Type, draft.Assignee?.AccountId, draft.Points ?? _defaults.Points,
            draft.Days is { } n ? today.AddDays(n) : _defaults.Due, null);
        _base = draft;
        _freeText = draft.Summary;
        SetText(_title, draft.Summary);
        SetText(_description, draft.Description);
        Drafted();
        AddImages(files);
        _report = new TaskCompletionSource<CreatedIssue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _report.Task;
    }

    /// <summary>Drops an open report (its widget gets null): the window is going away.</summary>
    public void Abandon() => Settle(null);

    private void Settle(CreatedIssue? created)
    {
        var report = _report;
        _report = null;
        report?.TrySetResult(created);
    }

    private void AddImages(IReadOnlyList<UploadFile> files) => _files.Add(files);
}
