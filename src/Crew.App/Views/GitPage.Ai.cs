using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Phone;
using Crew.Core.Settings;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's assistant (the right column): conversations about this repo, each a thread kept with the repo
/// (<see cref="GitThreadStore"/>), with what's on screen as their context (<see cref="GitAssist"/>). The answer streams
/// in as it's written; while Claude works, the line over the box says what it's on, and the box's Send is Stop. A change
/// becomes a commit (<see cref="GitChangeCard"/>), and Claude can hand parts of the work to agents, each a thread of its
/// own under the one that started it. The threads list, and an agent's thread, are in GitPage.Threads.cs.
/// </summary>
internal sealed partial class GitPage
{
    private readonly AgentBar _ask = new("Ask AI…");

    /// <summary>Auto or Read only, in the ask box (kept between runs). A model without an auto mode has Read only alone.</summary>
    private readonly SearchPicker _mode = new("", "") { NoSearch = true };
    /// <summary>Its agents, in the ask box after the model: how many at once, their names, roles and models; hidden when the model's provider has none.</summary>
    private AgentTeamPicker? _team;
    private readonly TextBlock _modelName = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200 };

    /// <summary>
    /// The model, beside the mode (design M1): opens Settings → Models → Git AI's list (Relay default, then every model
    /// under its provider, free / paid / local); a pick is saved there, for every thread's next ask.
    /// </summary>
    private readonly SearchPicker _modelPicker = new("\uE943", "Search models") { Placeholder = "Relay default", GroupFilters = true };
    private Button? _modelButton;
    private Dictionary<string, ModelRef> _modelRefs = [];

    /// <summary>What Claude is on now, over the box, for the thread on screen.</summary>
    private readonly AgentStatus _status = new(step => AppHost.Instance.Relay.StopAgentAsync(step.Id!, CancellationToken.None));

    /// <summary>The thread on screen's conversation (one kept a thread, by repo and id: switching back shows it as it was).</summary>
    private readonly Grid _convHolder = new();
    private readonly Dictionary<string, AgentConversation> _convs = [];

    /// <summary>The thread on screen, and the new one not saved yet (no turns): it's saved with its first question.</summary>
    private string _threadId = "";
    private GitThread? _draft;

    /// <summary>A question being answered: how to stop it, and what the status line says meanwhile.</summary>
    private sealed class AskRun
    {
        public CancellationTokenSource Stop { get; } = new();
        public bool Writing { get; set; }
        /// <summary>What it said last before it went on working, the agents that help it, and the session it runs in.</summary>
        public string? Said { get; set; }
        /// <summary>Steps told again after a lost connection, still to pass over.</summary>
        public int Known { get; set; }
        public AgentRuns Agents { get; } = new();
        public AgentsBlock? Block { get; set; }
        public GitSession? Session { get; set; }
        /// <summary>The answer written so far, for a phone that looks at it, and the permission the phone was told of.</summary>
        public string SoFar { get; set; } = "";
        public string? Waits { get; set; }
        /// <summary>The thread's repository, and the number Relay has the ask under (the Agents panel's list).</summary>
        public required string Repo { get; init; }
        public string? Job { get; set; }
    }

    private readonly Dictionary<string, AskRun> _asks = [];

    /// <summary>
    /// Who writes a thread's answer, by the thread's id. A theme change builds the page again, and the new one picks the
    /// answer up: the page before it, still waiting for the same one, then leaves it alone.
    /// </summary>
    private static readonly Dictionary<string, AskRun> Writers = [];

    /// <summary>What each working thread is on, for the status line: label, detail, since when, by which model.</summary>
    private readonly Dictionary<string, (string Label, string Detail, DateTimeOffset Since, string? By)> _activity = [];

    // Header: the thread's title under its repo and branch; the threads list, a new thread, wider, fold.
    // One line each: a title saved with line breaks in it (pasted terminal output) shows its first line.
    private readonly TextBlock _crumb = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
    private readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
    private Button _listButton = null!, _backButton = null!, _newThread = null!;
    private Border _agentChip = null!;

    // Follow-ups Claude offered after its last answer, each a click away (kept by their text).
    private readonly PullRequestsPage.WrapRow _next = new() { Spacing = 8, LineSpacing = 8, Visibility = Visibility.Collapsed };
    /// <summary>Under the thread's last message (design T1): what Claude is doing, then the follow-ups it offers.</summary>
    private readonly StackPanel _footer = new() { Spacing = 10 };
    private Border? _footerHolder;
    /// <summary>The steps of the ask running in each thread, as Relay reports them ("Reading src/app.rs").</summary>
    private readonly Dictionary<string, List<WorkStep>> _steps = [];
    private readonly Dictionary<string, Button> _nextButtons = [];

    /// <summary>The picked commit's diff for the assistant, and the open file it starts with (null: not read yet).</summary>
    private (string Commit, string? Open, bool Whole, string Text)? _commitDiffForAi;

    // Ask AI folds to a strip on the right edge (kept between runs).
    private readonly ColumnDefinition _aiColumn = new();
    private Grid _aiPanel = null!;
    private Border _aiStrip = null!;
    private ResizeGrip? _aiGrip;
    private bool _aiFolded, _aiWide;
    private Grid _aiHolder = null!;
    private Grid _middle = null!;
    private readonly FontIcon _wideIcon = new() { Glyph = "\uE740", FontSize = 14 }; // outward arrows widen; inward ones go back

    private const string AutoTag = "auto", ReadOnlyTag = "read";

    private Grid AssistantColumn()
    {
        var p = P;
        _crumb.Foreground = Theme.B(p.Text3);
        _title.Foreground = Theme.B(p.Text1);
        _modelName.Foreground = Theme.B(p.Text3);

        // The fold button sits where the strip has its arrow: a double click lands on both.
        var head = new Grid { ColumnSpacing = 6, Padding = new Thickness(12, 10, 4, 10) };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto })
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        _listButton = IconButton("\uE700", "Show conversations");
        _listButton.Click += (_, _) => NextSide();
        _backButton = IconButton("\uE72B", "Back");
        // From an agent: to the thread that started it.
        _backButton.Click += (_, _) => { if (Thread(_threadId)?.ParentId is { } parent) OpenThread(parent); };
        var lead = new StackPanel { Orientation = Orientation.Horizontal, Children = { _listButton, _backButton } };
        // Claude's mark before the title, in the accent: the panel is Claude's (design L1).
        var titleRow = new Grid { ColumnSpacing = 6 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mark = Spark(13);
        Grid.SetColumn(_title, 1);
        titleRow.Children.Add(mark);
        titleRow.Children.Add(_title);
        var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { _crumb, titleRow } };
        _agentChip = new Border
        {
            Background = Theme.B(p.Card2),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(8, 3, 10, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uE99A", FontSize = 11, Foreground = Theme.B(p.Text2) },
                    new TextBlock { Text = "Agent", FontSize = 11.5, Foreground = Theme.B(p.Text2) },
                },
            },
        };
        _newThread = IconButton("\uE710", "New thread");
        _newThread.Click += (_, _) => NewThread();
        // Across the middle too (the graph and commit step aside), or back.
        var wide = IconButton(_wideIcon, "Expand Ask AI");
        wide.Click += (_, _) => WidenAssistant(!_aiWide);
        var fold = FoldButton(toLeft: false, "Fold Ask AI", ToggleAssistant);
        var column = 0;
        foreach (var e in new FrameworkElement[] { lead, words, _agentChip, ShareButton(), _newThread, wide, fold })
        {
            Grid.SetColumn(e, column++);
            head.Children.Add(e);
        }

        _ask.Root.Margin = new Thickness(10, 6, 10, 12);
        _ask.Root.MaxWidth = double.PositiveInfinity;
        // "/new", "/clear", "/threads" run in Crew; a skill ("/code-review …") goes to Claude as that skill.
        _ask.Send += () => { if (!RunCrewCommand(_ask.Input.Text)) Ask(_ask.Request(), fromBox: true); };
        _ask.Queue += () => QueueAsk(now: false);
        _ask.SendNow += () => QueueAsk(now: true);
        _ask.AddTool((FrameworkElement)_mode.Root);
        // A narrow box: the mode keeps its icon only, so the model's name and the buttons beside it have room.
        _ask.Root.SizeChanged += (_, e) => _mode.IconOnly(e.NewSize.Width < 380);
        _ask.AddTool(ModelButton(), shrinks: true);
        _team = new AgentTeamPicker(_host);
        _ask.AddTool(_team.Root);
        _ask.Root.SizeChanged += (_, e) => _team.Narrow(e.NewSize.Width < 460);
        var mentioning = MentionPopup.Attach(_ask.Input, Mentions);
        var commanding = MentionPopup.Attach(_ask.Input, SlashCommands, '/', s => s.Handle != "btw" && RunCrewCommand("/" + s.Handle)); // btw goes in the box, for its question
        _ask.Holding = () => mentioning() || commanding();
        _ask.Input.GotFocus += (_, _) => LoadChatFiles();
        _mode.Changed += tag => PickMode(readOnly: tag == ReadOnlyTag);
        ShowMode();
        _status.Root.Margin = new Thickness(2, 0, 0, 0);
        _next.Margin = new Thickness(0, 0, 0, 4);
        _footer.Children.Add(_status.Root);
        _footer.Children.Add(_next);

        var list = ThreadsList();
        var body = new Grid { Children = { _convHolder, StartersView() } };
        var panel = new Grid();
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(body, 1);
        var overBox = new StackPanel { Spacing = 6, Children = { QueueView(), SideAnswer() } };
        Grid.SetRow(overBox, 3);
        Grid.SetRow(_ask.Root, 4);
        // A thread from an issue: its issue, pull request and steps under the title (spec 1).
        panel.Children.Add(new Border { BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 0, 1), Child = new StackPanel { Children = { head, IssueBar() } } });
        panel.Children.Add(body);
        panel.Children.Add(overBox);
        panel.Children.Add(_ask.Root);
        // Files dragged anywhere over the panel attach to the box.
        _ask.AcceptDropsOn(panel);
        // The conversations beside it, or over it (GitPage.Threads.cs).
        var whole = new Grid { Background = Theme.B(p.Card), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Margin = new Thickness(8, 12, 12, 12) };
        whole.ColumnDefinitions.Add(_sideColumn);
        whole.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(panel, 1);
        Grid.SetColumnSpan(_sideShade, 2);
        whole.Children.Add(panel);
        whole.Children.Add(ThreadBoxes());
        whole.Children.Add(_sideShade);
        whole.Children.Add(list);
        panel.RenderTransform = _chatAt;
        // Nothing slides past the panel's edges.
        var edge = new Microsoft.UI.Xaml.Media.RectangleGeometry();
        whole.Clip = edge;
        whole.SizeChanged += (_, e) =>
        {
            edge.Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
            SideFits(e.NewSize.Width);
        };
        _aiPanel = whole;

        // Folded: a strip with the panel's mark; a click opens it again.
        _aiStrip = FoldedStrip("\uE8A0", AiMark(16), "Open Ask AI", new Thickness(0, 12, 12, 12), ToggleAssistant);
        PlaceSide();
        var holder = new Grid { Children = { whole, _aiStrip } };
        // A double click on the strip's mark: its second press comes down on the panel, which opened under it.
        holder.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            var at = e.GetCurrentPoint(null).Position;
            if (!fold.IsPointerOver && !_aiFolded && JustToggled && Math.Abs(at.X - _pressedAt.X) < 6 && Math.Abs(at.Y - _pressedAt.Y) < 6) ToggleAssistant();
            _pressedAt = at;
        }), handledEventsToo: true);
        return holder;
    }

    private long _toggledAt = -10_000;
    private Windows.Foundation.Point _pressedAt;
    private bool JustToggled => Environment.TickCount64 - _toggledAt <= new Windows.UI.ViewManagement.UISettings().DoubleClickTime;

    /// <summary>
    /// The button on the panel's edge: a click folds it, however wide it was, or opens it at its kept width; a double
    /// click opens it across the middle. The first click acts at once, so a click never waits to see if another follows.
    /// </summary>
    private void ToggleAssistant()
    {
        var twice = JustToggled;
        _toggledAt = twice ? -10_000 : Environment.TickCount64;
        FoldAssistant(!twice && !_aiFolded);
        if (twice) WidenAssistant(true);
        AiFolded.Save(_aiFolded ? 1 : 0);
    }

    /// <summary>A side panel folded (Ask AI, the branches): an arrow and the panel's icon, and either opens it again.</summary>
    /// <summary>
    /// Folds a side panel, the same for both: Fluent's ClosePane (an arrow into the panel's bar), mirrored for the left
    /// one (the font has no left ClosePane). Its folded <see cref="FoldedStrip"/> opens with the matching OpenPane.
    /// </summary>
    private static Button FoldButton(bool toLeft, string name, Action fold)
    {
        var icon = new FontIcon { Glyph = "\uE89F", FontSize = 14 };
        if (toLeft)
        {
            icon.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            icon.RenderTransform = new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = -1 };
        }
        var button = IconButton(icon, name);
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Click += (_, _) => fold();
        return button;
    }

    private static Border FoldedStrip(string arrow, UIElement icon, string name, Thickness margin, Action open)
    {
        var p = P;
        var byArrow = IconButton(new FontIcon { Glyph = arrow, FontSize = 14 }, name);
        var byIcon = IconButton(icon, name);
        byArrow.Click += (_, _) => open();
        byIcon.Click += (_, _) => open();
        return new Border
        {
            Width = 44,
            Margin = margin,
            Padding = new Thickness(0, 8, 0, 8),
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Children = { byArrow, byIcon } },
        };
    }

    /// <summary>Folds Ask AI to its strip (the middle takes the room) or opens it at its kept width.</summary>
    private void FoldAssistant(bool fold)
    {
        if (fold && _aiWide) WidenAssistant(false);
        _aiFolded = fold;
        _aiPanel.Visibility = fold ? Visibility.Collapsed : Visibility.Visible;
        _aiStrip.Visibility = fold ? Visibility.Visible : Visibility.Collapsed;
        if (_aiGrip is not null) _aiGrip.Visibility = _aiPanel.Visibility;
        _aiColumn.Width = fold ? GridLength.Auto : ResizeGrip.ColumnWidth(AiWidth, 440, 280, 760);
    }

    /// <summary>Ask AI across the middle too (the branch's graph and commit step aside), or back beside them.</summary>
    private void WidenAssistant(bool wide)
    {
        _aiWide = wide;
        _middle.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(_aiHolder, wide ? 1 : 2);
        Grid.SetColumnSpan(_aiHolder, wide ? 2 : 1);
        if (_aiGrip is not null) _aiGrip.Visibility = wide || _aiFolded ? Visibility.Collapsed : Visibility.Visible;
        _wideIcon.Glyph = wide ? "\uE73F" : "\uE740";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName((UIElement)_wideIcon.Parent ?? _wideIcon, wide ? "Back beside the graph" : "Expand Ask AI");
    }

    /// <summary>The header's "repo · branch" over the thread's title (the branch Claude is looking at for a new one).</summary>
    private void ShowAskWhere()
    {
        ShowMode(); // Settings may have another model now
        ShowHeader();
        ShowAskContext();
    }

    /// <summary>Opens the model list over the box and refreshes it (the model's button, "/model").</summary>
    private Action _openModels = () => { };

    private Button ModelButton()
    {
        var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 9, Foreground = Theme.B(P.Text3), VerticalAlignment = VerticalAlignment.Center };
        var button = _modelButton = CrewButton("", "", text: true);
        // The name is cut when the row is short of room, the chevron stays.
        var words = new Grid { ColumnSpacing = 6 };
        words.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        words.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(chevron, 1);
        words.Children.Add(_modelName);
        words.Children.Add(chevron);
        button.Content = words;
        button.Padding = new Thickness(8, 4, 8, 4);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Model");
        void Fill(IReadOnlyList<ModelChoice> all)
        {
            var s = _host.Settings;
            var models = all.Where(m => !m.IsAuto).ToList();
            _modelRefs = models.ToDictionary(m => new ModelRef(m.Provider, m.Model).Id, m => new ModelRef(m.Provider, m.Model));
            var saved = s.JobModel(AiJob.Git);
            var first = s.EffectiveChain().FirstOrDefault();
            var choices = new List<SearchPicker.Choice> { new("", "Relay default", null, first is null ? "the models in Settings → Relay" : $"{first.Model ?? first.Provider} first") };
            if (saved is not null && !_modelRefs.ContainsKey(saved.Id)) { choices.Add(new(saved.Id, saved.Model ?? saved.Id, saved.Provider, null)); _modelRefs[saved.Id] = saved; }
            choices.AddRange(models.Select(m => BuilderAgents.Model(m, s)));
            _modelPicker.Set(choices, saved?.Id ?? "");
        }
        _openModels = async () =>
        {
            Fill(await BuilderAgents.ModelsAsync());
            _modelPicker.OpenAt(button);
            // What's known shows at once; what changed meanwhile (a tool installed or gone) comes in place.
            _modelPicker.Loading(true);
            if (await BuilderAgents.RefreshAsync() is { } now) Fill(now);
            _modelPicker.Loading(false);
        };
        button.Click += (_, _) => _openModels();
        _modelPicker.Changed += tag =>
        {
            var picked = tag.Length > 0 && _modelRefs.TryGetValue(tag, out var m) ? m : null;
            MergeDialog.Remember(s => s.SetJobModel(AiJob.Git, picked));
            ShowMode();
        };
        return button;
    }

    /// <summary>Auto or Read only picked (in the box, or by Do it): saved for every thread's next ask, and the box shows it.</summary>
    private void PickMode(bool readOnly)
    {
        _host.SaveGitAskReadOnly(readOnly);
        ShowMode();
    }

    private void ShowMode()
    {
        var model = GitAssist.Model(_host.Settings);
        var can = GitAssist.CanAuto(_host.Settings);
        static Func<IconElement> Glyph(string glyph) => () => new FontIcon { Glyph = glyph, FontSize = 13 };
        var readOnly = new SearchPicker.Choice(ReadOnlyTag, "Read only", Sub: can ? "Answers questions, changes nothing" : $"{model.Provider ?? "Relay's default route"} has no Auto", Icon: Glyph("\uE890"));
        var auto = GitAssist.Auto(_host.Settings);
        _mode.Set(can ? [new(AutoTag, "Auto", Sub: "Edits files and runs commands here", Icon: Glyph("\uE945")), readOnly] : [readOnly], auto ? AutoTag : ReadOnlyTag);
        // The pick's icon on the button: Auto's lightning in the accent, Read only's eye.
        var autoOn = _mode.Selected == AutoTag;
        _mode.ShowGlyph(autoOn ? "\uE945" : "\uE890", autoOn ? Theme.B(P.AccentText) : null);
        _modelName.Text = RelayAgentCli.PlainName(model.Model ?? model.Provider ?? "");
        ShowTeam(model);
        ShowBox();
        ShowDoIts(); // another model may have no Auto, or have one now
    }

    private void ShowTeam(ModelRef model)
    {
        if (_team is null) return;
        _team.Show(model, RelayAgents.LeadsTeam(model.Provider));
        _team.Root.Visibility = RelayAgents.HasAgents(model.Provider) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Crew AI's mark in the accent (the header, the empty thread, a follow-up).</summary>
    private static Viewbox Spark(double size) => AiMark(size, accent: true);

    // ---- Threads: which is on screen, its conversation, saving it ----------------------------------------------------

    /// <summary>A repo was opened: its threads (any left working when Crew closed say they stopped), the newest on screen.</summary>
    private void ResetAssistant()
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: repo's threads");
        if (_repo.Length == 0 || _aiPanel is null) return;
        var chat = ChatRepo + "|" + ChatLink?.Id;
        if (chat == _chatShown && Thread(_threadId) is not null)
        {
            // Another of the linked project's repositories: the chat is the same one.
            ShowAskContext();
            ShowHeader();
            return;
        }
        _chatShown = chat;
        // Questions Relay went on with while Crew was closed are picked up; other work that was left says it stopped.
        var goOn = _threadsChecked.Add(ChatRepo) ? _host.GitThreads.Interrupted(ChatRepo) : [];
        if (ChatLink is { } project) GatherThreads(project);
        ForgetThreadRows();
        _draft = null; // the empty thread on screen was the other repo's
        var newest = ChatThreads().FirstOrDefault(t => !t.IsAgent);
        if (newest is not null && DateTimeOffset.Now - newest.Updated < TimeSpan.FromHours(12)) OpenThread(newest.Id);
        else NewThread();
        ShowAskContext();
        LoadChatFiles();
        foreach (var t in goOn) Ask(t.Turns[^1].Text, into: t.Id, follow: t.Job);
        _ = PickUpElsewhereAsync();
    }

    private readonly HashSet<string> _threadsChecked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The thread with this id in the repo on screen (the draft included).</summary>
    private GitThread? Thread(string id) => _draft is { } d && d.Id == id ? d : _repo.Length == 0 ? null : _host.GitThreads.Get(ChatRepo, id);

    private GitThread? Thread(string repo, string id) => repo == ChatRepo ? Thread(id) : _host.GitThreads.Get(repo, id);

    /// <summary>A new, empty thread on screen (about the branch picked, else the one checked out).</summary>
    private void NewThread()
    {
        if (_draft is { } d && _threadId == d.Id) { CloseOver(); _ask.Focus(); return; }
        _draft = GitThread.New(ChatBranch, DateTimeOffset.Now) with { Link = ChatLink?.Id };
        OpenThread(_draft.Id);
        _ask.Focus();
    }

    /// <summary>Shows the thread: its conversation (kept, or built the first time), its header, status and box.</summary>
    private void OpenThread(string id)
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: open thread");
        if (Thread(id) is not { } thread) return;
        var before = _threadId;
        _threadId = id;
        var conv = Conversation(ChatRepo, id);
        if (!ReferenceEquals(_convHolder.Children.FirstOrDefault(), conv.Root))
        {
            _convHolder.Children.Clear();
            _convHolder.Children.Add(conv.Root);
        }
        // The status and follow-ups go under this thread's last message (one set, moved with the thread on screen).
        if (!ReferenceEquals(_footerHolder, conv.Footer))
        {
            // Out of the conversation that had it first: WinUI's Parent doesn't say (a hidden repo's conversation), so it's kept here.
            if (_footerHolder is { } was) was.Child = null;
            conv.Footer.Child = _footer;
            _footerHolder = conv.Footer;
        }
        conv.Show(thread.Turns, thinking: _asks.ContainsKey(id));
        ShowStarters(thread.Turns.Count == 0);
        MarkShown(before);
        CloseOver(); // picked from over it
        ShowHeader();
        ShowSideAnswer();
        ShowWorking();
        ShowNext(thread);
        ShowQueue();
        ShowBox();
        SendQueued(ChatRepo, id); // left waiting while another repo was on screen
    }

    private AgentConversation Conversation(string repo, string id)
    {
        var key = repo + "|" + id;
        if (_convs.TryGetValue(key, out var conv)) return conv;
        conv = new AgentConversation("") { OwnStatus = true }; // an empty thread shows the starters over it
        conv.Root.Padding = new Thickness(14, 8, 14, 0);
        // `app/main.py:42` in an answer: a link to that line, when the repo has that file.
        conv.CodeLinks = text => CodeRef.Parse(text) is { } at && ChatFile(at, repo, Thread(repo, id)?.Link) is { } file
            ? () => { if (file.Repo == _repo) ShowCode(file.Rel, at.Line, at.Col); else if (_link?.Has(file.Repo) == true) _ = InPartAsync(file.Repo, () => ShowCode(file.Rel, at.Line, at.Col)); }
            : null;
        conv.Custom = turn => OwnTurn(repo, id, turn);
        conv.UnderAnswer = turn => DoItButton(repo, id, turn);
        conv.NewAgents = () => AgentsOf(repo);
        return _convs[key] = conv;
    }

    /// <summary>The thread changed (a turn, its state): saved, and shown where it shows (its conversation, its row, its card).</summary>
    private GitThread? Change(string repo, string id, Func<GitThread, GitThread> change)
    {
        GitThread? changed, before = null;
        if (repo == ChatRepo && _draft is { } d && d.Id == id)
        {
            before = d;
            changed = change(d) with { Updated = DateTimeOffset.Now };
            if (changed.Turns.Count > 0) { _draft = null; _host.GitThreads.Put(repo, changed); }
            else _draft = changed;
        }
        else changed = _host.GitThreads.Change(repo, id, t => change(before = t) with { Updated = DateTimeOffset.Now });
        if (changed is null) return null;
        if (before?.State != changed.State) ThreadStateChanged(repo, before, changed);
        if (_convs.TryGetValue(repo + "|" + id, out var conv))
        {
            conv.Show(changed.Turns, thinking: _asks.ContainsKey(id));
            ShowDoIt(repo, id, changed); // a newer turn: Do it goes from the answer before it
        }
        if (repo != ChatRepo) return changed;
        ThreadChanged(changed);
        if (id == _threadId)
        {
            ShowStarters(changed.Turns.Count == 0);
            ShowHeader();
            ShowNext(changed);
            ShowBox();
        }
        return changed;
    }

    private void ShowHeader()
    {
        if (_listButton is null) return; // the column isn't built yet
        ShowIssueBar();
        var thread = Thread(_threadId);
        var agent = thread?.IsAgent == true;
        _backButton.Visibility = agent ? Visibility.Visible : Visibility.Collapsed;
        _agentChip.Visibility = agent ? Visibility.Visible : Visibility.Collapsed;
        _newThread.Visibility = !agent ? Visibility.Visible : Visibility.Collapsed;
        var p = P;
        if (agent && Thread(thread!.ParentId!) is { } parent)
        {
            _crumb.Text = parent.Title;
            _crumb.Foreground = Theme.B(p.AccentText);
        }
        else
        {
            var branch = ChatLink is not null ? "" : thread is { Turns.Count: > 0 } ? thread.Branch : ChatBranch;
            _crumb.Text = _repo.Length == 0 ? "" : ChatLink is { } link ? $"{link.Name} · {link.Repos.Count} repos" : branch is { Length: > 0 } ? $"{ChatName} · {branch}" : ChatName;
            _crumb.Foreground = Theme.B(p.Text3);
        }
        _title.Text = thread is { Turns.Count: > 0 } ? thread.Title : "Ask AI";
    }

    /// <summary>The box for the thread on screen: an agent takes its work from Claude, so its box only stops it.</summary>
    private void ShowBox()
    {
        var thread = Thread(_threadId);
        var agent = thread?.IsAgent == true;
        _ask.Input.IsReadOnly = agent;
        _ask.Input.PlaceholderText = agent ? "Agent thread"
            : _ask.Working ? "Crew AI is working…"
            : "Ask AI…";
    }

    // ---- What Claude sees: the chips over the box ----------------------------------------------------------------------

    /// <summary>The commit and file taken off the box's chips (×): left out of what's asked until something else is picked.</summary>
    private string? _dropCommit, _dropFile;

    /// <summary>The commit Claude is asked about: the one picked, unless its chip was taken off or a file from Files covers it.</summary>
    private LogCommit? AskCommit => ChatSeesPage && _dirShown is null && _selCommit is { } c && c.Hash != _dropCommit ? c : null;

    /// <summary>The file on screen: one opened from Files, else the one open in the picked commit.</summary>
    private string? ViewedFile => _dirShown is { } on ? on.Repo == _repo ? on.Path : null : _selCommit is null ? null : _openFile;

    /// <summary>The file Claude is asked about: the one on screen (a commit's only with its commit), unless its chip was taken off.</summary>
    private string? AskFile => ChatSeesPage && (_dirShown is not null || AskCommit is not null) && ViewedFile is { Length: > 0 } f && f != _dropFile ? f : null;

    /// <summary>
    /// The box's chips follow what's picked (design L1): the branch, the commit and the file open in it, the last two
    /// with × to leave them out. An empty thread's starters follow too. Called when the branch, commit or file changes.
    /// </summary>
    private void ShowAskContext()
    {
        if (_aiPanel is null) return; // the column isn't built yet
        if (_dropCommit is { } dc && _selCommit?.Hash != dc) _dropCommit = null;
        if (_dropFile is { } df && ViewedFile != df) _dropFile = null;
        var items = new List<AgentBar.ContextItem>();
        if (_link is { } linked && linked.Has(_repo)) items.Add(new("scope", "\uE71B", ChatLink is null ? Name(ChatRepo) : "All repos", null, ChatScopeMenu));
        if (_repo.Length > 0 && (ChatLink is null ? ChatBranch : Parts() is { Count: > 0 } parts && LinkedGit.Describe(parts, Name) is { Same: true } all ? all.Text : "") is { Length: > 0 } branch)
            items.Add(new("branch", "\uE8AB", branch, null));
        if (AskCommit is { } c) items.Add(new("commit", "\uF003", c.Short, () => { _dropCommit = c.Hash; ShowAskContext(); }));
        if (AskFile is { } file) items.Add(new("file", "\uE8A5", System.IO.Path.GetFileName(file), () => { _dropFile = file; ShowAskContext(); }));
        if (AttachedChip() is { } attached) items.Add(attached);
        _ask.SetContext(items);
        if (_starters.Visibility == Visibility.Visible) ShowSuggestions();
    }

    // ---- Asking -----------------------------------------------------------------------------------------------------

    /// <summary>The file on screen in Files for <paramref name="repo"/> (a name in an answer is looked for beside it too).</summary>
    private string? NearFile(string repo) => _activeTab is { Diff: false, Project: null } t && t.Repo == repo ? t.Path : null;

    /// <summary>
    /// A file of the repo in Files, in front, at a line (0: where it was): an answer's link, a file Ask AI opened or
    /// made. Files comes forward if another left tab was showing.
    /// </summary>
    private void ShowCode(string rel, int line = 0, int col = 0)
    {
        if (!FilesShown)
        {
            _tabs.Select(FilesTab);
            ShowLeft();
        }
        _ = OpenTabAsync(rel, focus: true, line > 0 ? (line, Math.Max(1, col), 0) : null);
    }

    /// <summary>The files an answer asked to open: each in a tab of Files, the first one in front.</summary>
    private void OpenAll(string repo, IReadOnlyList<CodeRef> opens)
    {
        var link = ChatLink;
        var found = opens.Select(o => (At: o, File: ChatFile(o, repo, link?.Id))).Where(x => x.File is not null).ToList();
        var missing = opens.Count - found.Count;
        if (missing > 0) Toast(_root, missing == 1 && opens.Count == 1 ? $"No file {opens[0].Path} in {link?.Name ?? Name(repo)}" : $"{missing} of the files to open aren't in {link?.Name ?? Name(repo)}", error: true);
        if (found.Count == 0) return;
        _ = Task.Run(async () =>
        {
            // In reverse, so the first one asked for ends up in front.
            for (var i = found.Count - 1; i >= 0; i--)
            {
                var (at, (home, rel), front) = (found[i].At, found[i].File!.Value, i == 0);
                var done = new TaskCompletionSource();
                _root.DispatcherQueue.TryEnqueue(async () =>
                {
                    try
                    {
                        if (home != _repo && _link?.Has(home) == true) await InPartAsync(home, () => { });
                        if (home != _repo) return;
                        if (!FilesShown)
                        {
                            _tabs.Select(FilesTab);
                            ShowLeft();
                        }
                        await OpenTabAsync(rel, focus: front, at.Line > 0 ? (at.Line, Math.Max(1, at.Col), 0) : null);
                    }
                    finally { done.TrySetResult(); }
                });
                await done.Task;
            }
        });
    }

    /// <summary>What the assistant sees: the repo's state and what's picked on screen.</summary>
    private GitState State() => new(Name(_repo), _current, _dirty, _branches, _stashes, _lastPullAll, _selBranch, AskCommit,
        AskCommit is null ? null : _commitFiles);

    /// <summary>
    /// Asks the assistant (the box, a follow-up, a toast's Ask AI, a starter, Explain, an issue's Start plan). The box and
    /// a follow-up carry on the thread on screen; anything else is a topic of its own, so a new thread asks (an empty one
    /// is used as it is). One that's working, or an agent's, is left be too.
    /// </summary>
    /// <param name="whole">About the commit itself: its whole diff goes, not only the open file's.</param>
    /// <param name="into">A queued message's thread: it asks there, whatever is on screen.</param>
    /// <param name="readOnly">Asked read only whatever the box's mode (Start plan): nothing changes, and no change comes back.</param>
    /// <param name="title">A new thread's title, instead of the question's first line.</param>
    /// <param name="carryOut">
    /// Do it: the answer given read only that Claude is asked to carry out. The thread shows the short question; Claude
    /// is sent <see cref="GitAssist.CarryOut"/>, the answer whole, after the turns before it.
    /// </param>
    /// <param name="away">
    /// Asked from the phone, in a thread that may be another repository's than the one on screen (<paramref name="into"/> says
    /// which): the same ask, but it leaves the screen as it is, and what's picked there isn't part of the question.
    /// </param>
    /// <param name="follow">Asks nothing: the last question of <paramref name="into"/>, which Relay went on with while Crew was closed.</param>
    private async void Ask(string question, bool whole = false, bool fromBox = false, bool followUp = false, string? into = null, bool readOnly = false,
        string? title = null, ChatTurn? carryOut = null, string? issueKey = null, IReadOnlyList<ModelRef>? compare = null, AskFrom.Attached? attach = null, AskAway? away = null, GitJob? follow = null)
    {
        question = question.Trim();
        if (question.Length == 0 || away is null && _repo.Length == 0) return;
        if (_aiFolded && away is null && follow is null) { FoldAssistant(false); AiFolded.Save(0); }
        // From a thread that's working, or an agent's: a new thread asks.
        if (into is null && (Thread(_threadId) is not { } current || Busy(ChatRepo, current.Id) || current.IsAgent
            || (!fromBox && !followUp && current.Turns.Count > 0))) NewThread();
        var (repo, id) = (away?.Repo ?? ChatRepo, into ?? _threadId);
        if (Thread(repo, id) is not { } thread) return;
        // The project the thread is about, whatever the chip or the page says by now (a queued message, one picked up again).
        var link = away is not null ? away.Link : thread.Link is { } its ? Links().FirstOrDefault(l => l.Id == its) : null;
        var page = away is null ? _repo : repo; // a commit or file picked on the page is that repository's
        var onScreen = away is null && link?.Id == ChatLink?.Id;
        if (follow is not null) (thread, readOnly) = (thread with { Turns = [.. thread.Turns.Take(thread.Turns.Count - 1)] }, follow.ReadOnly);
        // The answer Do it carries out goes whole in the question, so not again (cut) among the turns before it.
        var history = thread.Turns.Where(t => carryOut is null || t.Role != ChatTurn.Claude || t.At != carryOut.At)
            .Select(t => (Mine: t.Role == ChatTurn.User, Text: ForClaude(t))).Where(t => t.Text.Length > 0).ToList();
        // What the session behind the last answer hasn't seen: a stopped question, another model's answer, Crew's own turns.
        var session = thread.Session is { } last && last.Turns <= thread.Turns.Count ? last : null;
        var missed = thread.Turns.Skip(session?.Turns ?? 0).Select(t => (Mine: t.Role == ChatTurn.User, Text: ForClaude(t))).Where(t => t.Text.Length > 0).ToList();
        var asked = carryOut is { } answered ? GitAssist.CarryOut(answered.Text) : ForSkill(question);
        // What's attached (a selection, a commit, a failed run's output): the box's chip goes with the box's question.
        if (fromBox) (attach, _attached) = (attach ?? _attached, null);
        // What a change or an agent it starts is told was asked: for Do it, the answer it carries out, whole.
        var request = carryOut is null ? AskFrom.With(question, attach) : asked;
        var run = Writers[id] = _asks[id] = new AskRun { Repo = repo };
        bool Mine() => _asks.TryGetValue(id, out var now) && ReferenceEquals(now, run) && ReferenceEquals(Writers.GetValueOrDefault(id), run);
        Dictionary<string, WorkSnapshot>? before = null;
        if (away is null || follow is not null) _fromPhone.Remove(id); else _fromPhone.Add(id); // one picked up again says when it's done
        var settings = away?.Settings ?? _host.Settings;
        var model = follow is null ? GitAssist.Model(settings) : new ModelRef(follow.Provider, follow.Model);
        if (follow is not null) settings = GitCompare.Only(settings, model);
        _activity[id] = ("Thinking", "", follow is null ? DateTimeOffset.Now : Thread(repo, id)!.Turns[^1].At, model.Model ?? model.Provider);
        _steps[id] = [];
        if (follow is null) Change(repo, id, t => t with
        {
            Title = t.Turns.Count == 0 ? title ?? ThreadTitles.Unnamed : t.Title,
            Branch = t.Turns.Count == 0 && away is null ? ChatBranch : t.Branch,
            IssueKey = t.IssueKey ?? issueKey,
            Turns = [.. t.Turns, new ChatTurn(ChatTurn.User, question, DateTimeOffset.Now)],
            State = GitThreadState.Working,
            Status = "Thinking",
            Next = null,
            Job = null,
        });
        if (follow is null && title is null && Thread(repo, id) is { } asks && ThreadTitles.Needs(asks)) _ = NameAsync(repo, id, asks.Title);
        AgentsMoved();
        if (fromBox) _ask.Clear();
        if (fromBox && attach is not null) ShowAskContext(); // its chip goes
        ShowWorking();
        var ui = _root.DispatcherQueue;
        try
        {
            // What's on screen when the question is sent: picking something else while its diff is read doesn't change it.
            var state = onScreen ? ChatState() : await AwayStateAsync(repo, link, thread.Branch);
            var (commit, open) = onScreen ? (AskCommit, AskFile) : (null, null); // a chip taken off (×) leaves it out
            // Asked now: files may have changed in an editor since the page was read, and a new file counts.
            state = state with { Dirty = await Task.Run(() => _git.DirtyAsync(repo, CancellationToken.None, newFiles: true)) };
            var (sees, cursor) = (onScreen && ChatSeesPage, _activeTab is { Diff: false } on && on.Repo == page && on.Path == open ? on.Cursor.Line : 0);
            state = state with { OpenFile = open is null || link is null ? open : Name(page) + "/" + open, WholeCommit = whole && commit is not null, Context = attach?.Text }; // without a commit: a file from Files
            // What else is open in Files, and where the cursor is in the open file: "open the other one", "this line".
            var tabs = !onScreen ? [] : AllTabs(t => !t.Diff && t.Project is null && t.Web is null && (link is not null ? link.Has(t.Repo) : t.Repo == repo)).Select(t => link is null ? t.Path : Name(t.Repo) + "/" + t.Path).Distinct().ToList();
            state = state with
            {
                OpenTabs = tabs.Count > 0 ? tabs : null,
                OpenLine = commit is null && sees ? cursor : 0,
                Browser = link is null ? BrowserOfRepo(repo) : link.Repos.SelectMany(r => BrowserOfRepo(r) ?? []).ToList(),
            };
            // A .sql file: where its run configuration's database is (Crew keeps it, not the repository).
            if (commit is null && open is { } sqlFile && sqlFile.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                state = state with { Database = DatabaseOf(Runs, page, sqlFile) };
            // The installed file handlers' skills (how to read and make their files), the open file's in full.
            if (Crew.Core.Handlers.FileSkills.List(FileHandlerHost.Installed) is { Count: > 0 } skills)
            {
                var openSkill = open is { } of ? Crew.Core.Handlers.FileSkills.For(FileHandlerHost.Installed, of) : null;
                state = state with
                {
                    Skills = skills,
                    OpenSkill = openSkill,
                    OpenSkillText = openSkill is null ? null : await Task.Run(() => Crew.Core.Handlers.FileSkills.Text(openSkill)),
                };
            }
            // Read only for a model that can't run git: one in Auto looks the commit up itself.
            if (commit is { } c && GitAssist.NeedsDiff(settings, readOnly || settings.GitAskReadOnly))
            {
                if (_commitDiffForAi is not { } kept || kept.Commit != c.Hash || kept.Open != open || kept.Whole != whole)
                {
                    var files = await _git.FilesAsync(page, c.Hash, CancellationToken.None); // remembered: the list may still be loading
                    kept = (c.Hash, open, whole, await CommitDiffAsync(page, c, GitAssist.DiffFiles(files, open, whole), whole ? GitAssist.MaxDiff : GitAssist.ShortDiff));
                    state = state with { CommitFiles = files };
                    _commitDiffForAi = kept;
                }
                state = state with { CommitDiff = kept.Text };
            }
            var images = AgentAttachments.ForModel(AgentAttachments.Paths(question)).Where(AgentAttachments.IsImage).ToList();
            // Relay went away in the middle of it: the thread says so until it's heard from again.
            void Back()
            {
                if (_activity.TryGetValue(id, out var a) && a is { Label: "Waiting", Detail: "for Relay" }) _activity[id] = a with { Label = run.Writing ? "Writing" : "Thinking", Detail = run.Writing ? "the answer" : "" };
            }
            void Written(string soFar) => ui.TryEnqueue(() =>
            {
                if (!Mine()) return;
                Back();
                run.SoFar = soFar;
                if (!run.Writing)
                {
                    run.Writing = true;
                    if (_steps.GetValueOrDefault(id) is [.., var lastStep]) lastStep.End(DateTimeOffset.Now);
                    if (run.Agents.Running == 0) _activity[id] = _activity[id] with { Label = "Writing", Detail = "the answer" };
                    if (id == _threadId && repo == ChatRepo) ShowWorking();
                }
                if (_convs.TryGetValue(repo + "|" + id, out var conv)) conv.Write(soFar);
            });
            void Happened(RelayEvent e) => ui.TryEnqueue(() =>
            {
                if (!Mine()) return;
                if (e.Again)
                {
                    run.Agents.Again();
                    run.Known = _steps.GetValueOrDefault(id)?.Count ?? 0;
                    _activity[id] = _activity[id] with { Label = "Waiting", Detail = "for Relay" };
                    if (id == _threadId && repo == ChatRepo) ShowWorking();
                    return;
                }
                Back();
                if (e.Job is { } job) run.Job = job;
                if (e.Job is not null && id == _threadId && repo == ChatRepo) ShowWorking();
                if (e.Command is not null)
                {
                    if (WorkStep.Apply(_steps.GetValueOrDefault(id) ?? NoSteps, e, DateTimeOffset.Now) && id == _threadId && repo == ChatRepo) ShowWorking();
                    return;
                }
                if (e.Said is { Length: > 0 } said) run.Said = said;
                if (run.Agents.Apply(e, DateTimeOffset.Now))
                {
                    if (PhoneMap.Waits(run.Agents) is var waiting && waiting != run.Waits)
                    {
                        run.Waits = waiting;
                        AskWaitsChanged?.Invoke();
                    }
                    (run.Block ??= AgentsOf(repo)).Show(run.Agents, working: true);
                    // Also once it wrote something: some say what they're about to do as the start of their answer.
                    var (label, detail) = run.Agents.Running switch { 0 => run.Writing ? ("Writing", "the answer") : ("Thinking", ""), 1 => ("Waiting", "for 1 agent"), var n => ("Waiting", $"for {n} agents") };
                    if (run.Agents.Waits is { } who) (label, detail) = (who.Length > 0 ? who : "Crew AI", "is waiting for you");
                    if (e.Asks is { } question) _ = SayWaitsAsync(question, label);
                    _activity[id] = _activity[id] with { Label = label, Detail = detail };
                    AgentsMoved();
                }
                else if (e.Said is null) return;
                if (_convs.TryGetValue(repo + "|" + id, out var conv)) conv.Working(run.Said, run.Block?.Root);
                if (id == _threadId && repo == ChatRepo) ShowWorking();
            });
            // A moment later: after a restart the whole answer is told again, with questions that were answered long ago.
            async Task SayWaitsAsync(RelayQuestion question, string who)
            {
                await Task.Delay(1500);
                if (!Mine() || !ReferenceEquals(run.Agents.Asks, question) && run.Agents.All.All(a => !ReferenceEquals(a.Asks, question))) return;
                if (!WindowHelpers.CrewInFront && Thread(repo, id) is { } waits) Toasts.ShowThread(repo, id, $"{who} is waiting for you: {waits.Title}", question.What, true);
            }
            void Began(GitSession session) => ui.TryEnqueue(() => run.Session = session);
            void Lasts(GitJob job) => ui.TryEnqueue(() =>
            {
                if (!Mine()) return;
                var kept = before?.ToDictionary(b => b.Key, b => b.Value.Lines());
                if (kept?.Sum(k => k.Value.Count) > 2000) kept = null; // saved with every change of the thread
                Change(repo, id, t => t with { Job = job with { Before = kept } });
            });
            void Stepped(string step) => ui.TryEnqueue(() =>
            {
                if (!Mine() || !_steps.TryGetValue(id, out var steps)) return;
                Back();
                if (step.StartsWith("Starting an agent", StringComparison.Ordinal)) return; // it has its own row
                if (run.Known > 0) { run.Known--; return; } // told again
                var at = DateTimeOffset.Now;
                if (steps.Count > 0) steps[^1].End(at);
                steps.Add(new WorkStep(step, at));
                AgentsMoved();
                if (id == _threadId && repo == ChatRepo) ShowWorking();
            });
            // Kept on the answer: one given read only changed nothing, and Do it under it carries it out.
            var answeredReadOnly = follow?.ReadOnly ?? (readOnly || !GitAssist.Auto(settings));
            // Compare, read only: each model answers alone, their answers together.
            if (compare is { Count: > 0 } && answeredReadOnly)
            {
                var compared = await CompareAnswersAsync(compare, m => GitAssist.AskAsync(_host.Relay, state, history, asked, GitCompare.Only(settings, m), run.Stop.Token,
                    _host.Health, repo, p => RelayAgents.ReadOnlyRunsGit(p), null, images, null, readOnly: true));
                run.Stop.Token.ThrowIfCancellationRequested();
                _asks.Remove(id);
                _steps.Remove(id);
                var none = compared.All(t => t.Error is not null);
                Change(repo, id, t => t with
                {
                    Turns = [.. t.Turns, .. compared],
                    State = none ? GitThreadState.Failed : GitThreadState.Done,
                    Status = none ? "Couldn't answer" : $"Compared {compare.Count} models",
                    Next = null,
                });
                return;
            }
            // Auto works in the checkout itself: what it changed there is read from the working tree before and after.
            IReadOnlyList<string> repos = link is null ? [repo] : link.Repos.ToList();
            before = answeredReadOnly ? null : follow is null ? await SnapshotsAsync(repos)
                : follow.Before is { } was && repos.All(was.ContainsKey) ? repos.ToDictionary(r => r, r => WorkSnapshot.From(was[r]), StringComparer.OrdinalIgnoreCase) : null;
            var (answer, by, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, state, history, asked, settings, run.Stop.Token,
                follow is null ? _host.Health : null, repo, // one picked up is answered already, or soon: a model that rests isn't asked anything
                p => RelayAgents.ReadOnlyRunsGit(p), Written, images, Stepped, readOnly, session, missed, new GitAskLive(p => RelayAgents.HasAgents(p), Happened, Began) { Leads = p => RelayAgents.LeadsTeam(p), Thread = id, Lasts = Lasts, Follow = follow }));
            if (!Mine()) return;
            run.Agents.End(DateTimeOffset.Now);
            var touchedIn = before is null || await SnapshotsAsync(repos) is not { } after ? [] : TouchedIn(before, after);
            var touched = touchedIn.SelectMany(t => t.Files.Select(f => link is null ? f : Path.Combine(t.Repo, f))).ToList();
            // A design it made: Claude sees it once, as Crew draws it, and fixes what looks wrong.
            if (before is not null && answer is not null && touched.Where(p => DesignShots.Is(p) && File.Exists(Path.Combine(repo, p))).Take(2).ToList() is { Count: > 0 } designs)
            {
                answer = await LookAtDesignsAsync(repo, id, run, state, history, asked, answer, designs, Written, Stepped, settings);
                if (await SnapshotsAsync(repos) is { } looked)
                {
                    touchedIn = TouchedIn(before, looked);
                    touched = touchedIn.SelectMany(t => t.Files.Select(f => link is null ? f : Path.Combine(t.Repo, f))).ToList();
                }
            }
            if (touched.Count > 0)
            {
                Log.Write($"git ask: {string.Join(", ", touchedIn.Select(t => $"{t.Files.Count} file(s) changed in {Name(t.Repo)}"))}");
                if (repo == _repo || _link is not null) _ = RefreshAsync();
                if (_link is not null) _ = ReadOtherFilesAsync();
            }
            run.Stop.Token.ThrowIfCancellationRequested();
            if (!Mine()) return;
            _asks.Remove(id);
            var did = WorkStep.Keep(_steps.GetValueOrDefault(id), DateTimeOffset.Now);
            _steps.Remove(id);
            var turn = answer is not null ? new ChatTurn(ChatTurn.Claude, answer.Text, DateTimeOffset.Now, By: by, ReadOnly: answeredReadOnly) { Usage = answer.Usage, Fallback = answer.Fallback }
                : new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: error ?? "No answer.");
            turn = turn with { Agents = run.Agents.Kept(DateTimeOffset.Now), Steps = did, Touched = link is null && touched.Count > 0 ? touched : null };
            var cards = new List<ChatTurn>();
            if (answer?.Plan is { } plan && compare is { Count: > 0 }) cards.AddRange(CompareCards(repo, id, plan, request, compare)); // a card a model
            else if (answer?.Plan is { } single)
            {
                var card = NewCard(repo, id, single, request);
                cards.Add(new ChatTurn(ChangeRole, card.Id, DateTimeOffset.Now, Plan: [single.Message, ""]));
            }
            if (link is not null && touchedIn.Count > 0) cards.Add(TouchedTurn(touchedIn));
            var agents = answer?.Agents ?? [];
            var children = agents.Select(a => GitThread.New(a.Plan.From, DateTimeOffset.Now, parentId: id, task: a.Task, title: a.Title)).ToList();
            foreach (var child in children) cards.Add(new ChatTurn(AgentRole, child.Id, DateTimeOffset.Now));
            var working = cards.Any(c => c.Role != TouchedRole);
            if (!answeredReadOnly) cards.AddRange((answer?.Run ?? []).Select(c => RunTurn(c, link))); // shown with Run: nothing starts without the click
            Change(repo, id, t => t with
            {
                Turns = [.. t.Turns, turn, .. cards],
                State = answer is null ? GitThreadState.Failed : working ? GitThreadState.Working : answer.Text.TrimEnd().EndsWith('?') ? GitThreadState.Waiting : GitThreadState.Done,
                Status = answer is null ? (touched.Count > 0 ? $"Stopped · changed {Files(touched.Count)}" : "Couldn't answer") : working ? "Working"
                    : answer.Text.TrimEnd().EndsWith('?') ? "Waiting for you · a question" : touched.Count > 0 ? $"Changed {Files(touched.Count)}" : "Answered",
                Next = answer?.Next,
                Session = answer is null ? t.Session : answer.Session is { } ran ? ran with { Turns = t.Turns.Count + 1 } : null,
            });
            foreach (var change in cards.Where(c => c.Role == ChangeRole)) _ = RunChangeAsync(_cards[change.Text]); // Auto: it starts at once (a compare's all together)
            if (answer?.Open is { Count: > 0 } opens && repo == ChatRepo && away is null) OpenAll(repo, opens);
            for (var i = 0; i < children.Count; i++) StartAgent(repo, id, children[i], agents[i], request, away is null ? null : model);
        }
        catch (OperationCanceledException) when (run.Stop.IsCancellationRequested)
        {
            if (!ReferenceEquals(Writers.GetValueOrDefault(id), run)) return;
            _asks.Remove(id);
            run.Agents.End(DateTimeOffset.Now);
            // The next question goes on in the session it was stopped in: what it had read isn't read again.
            Change(repo, id, t => t with
            {
                Turns = [.. t.Turns, new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: "Stopped.") { Agents = run.Agents.Kept(DateTimeOffset.Now), Steps = WorkStep.Keep(_steps.GetValueOrDefault(id), DateTimeOffset.Now) }],
                State = GitThreadState.Stopped,
                Status = "Stopped",
                Session = run.Session is { } ran ? ran with { Turns = t.Turns.Count + 1 } : t.Session,
            });
        }
        catch (Exception ex)
        {
            Log.Error("git ask", ex);
            if (!ReferenceEquals(Writers.GetValueOrDefault(id), run)) return;
            _asks.Remove(id);
            Change(repo, id, t => t with { Turns = [.. t.Turns, new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: First(ex.Message))], State = GitThreadState.Failed, Status = "Couldn't answer" });
        }
        finally
        {
            if (_asks.TryGetValue(id, out var still) && ReferenceEquals(still, run)) _asks.Remove(id);
            if (!_asks.ContainsKey(id)) _steps.Remove(id); // stopped or failed: its steps go with it
            AgentsMoved();
            if (ReferenceEquals(Writers.GetValueOrDefault(id), run))
            {
                Writers.Remove(id);
                if (Thread(repo, id)?.Job is not null) Change(repo, id, t => t with { Job = null });
                Settle(repo, id);
            }
        }
    }

    /// <summary>
    /// Names the thread beside its answer, from its first question; also one from before that still has its first line. No
    /// name came: the first line, so the list doesn't fill with new threads. A name it got meanwhile stays.
    /// </summary>
    private async Task NameAsync(string repo, string id, string had)
    {
        if (Thread(repo, id)?.Turns.FirstOrDefault(t => t.IsUser)?.Text is not { } first) return;
        string? name = null;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            name = await Task.Run(() => ThreadTitles.AskAsync(_host.Relay, first, _host.Settings, limit.Token, _host.Health));
        }
        catch (Exception ex) { Log.Write("git ask: naming the thread: " + ex.GetType().Name); }
        if (Thread(repo, id) is not { } now || now.Title != had) return;
        Change(repo, id, t => t with { Title = name ?? GitThread.TitleOf(first) });
    }

    /// <summary>
    /// Shows Claude the designs it just made (<see cref="DesignShots"/>), once: it fixes what looks wrong, and its answer
    /// takes the first one's place. The first answer when Crew couldn't draw them or the second ask failed.
    /// </summary>
    private async Task<GitAnswer> LookAtDesignsAsync(string repo, string id, AskRun run, GitState state, List<(bool Mine, string Text)> history, string asked,
        GitAnswer first, List<string> designs, Action<string> written, Action<string> stepped, CrewSettings settings)
    {
        var folder = Path.Combine(Path.GetTempPath(), "crew-design-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            run.Writing = false;
            _activity[id] = _activity[id] with { Label = "Checking", Detail = "the design" };
            if (id == _threadId && repo == ChatRepo) ShowWorking();
            var (pictures, shows, broken) = (new List<string>(), new List<string>(), new List<string>());
            foreach (var design in designs)
            {
                if (await DesignShots.TakeAsync(Path.Combine(repo, design), Path.Combine(folder, pictures.Count.ToString()), run.Stop.Token) is not { } shots) continue;
                if (shots.Error is { } why) broken.Add($"{design}: {why}");
                foreach (var (path, what) in shots.Pictures)
                {
                    pictures.Add(path);
                    shows.Add($"{design} ({what})");
                }
            }
            if (pictures.Count == 0 && broken.Count == 0) return first;
            var (again, _, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, state, [.. history, (true, asked), (false, first.Text)],
                GitAssist.LookAtDesign(asked, shows, broken), settings, run.Stop.Token, _host.Health, repo, p => RelayAgents.ReadOnlyRunsGit(p), written, pictures, stepped, session: first.Session));
            if (again is null)
            {
                Log.Write("git ask: the look at the design failed: " + error);
                return first;
            }
            return again with
            {
                Agents = first.Agents, Run = again.Run is { Count: > 0 } ? again.Run : first.Run, Open = again.Open is { Count: > 0 } ? again.Open : first.Open,
                Next = again.Next is { Count: > 0 } ? again.Next : first.Next, Fallback = first.Fallback ?? again.Fallback,
                Usage = first.Usage is { } a && again.Usage is { } b ? $"{a} + {b}" : first.Usage ?? again.Usage,
            };
        }
        catch (Exception ex) when (!run.Stop.IsCancellationRequested)
        {
            Log.Error("git ask design", ex);
            return first;
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The working tree's changed files now (null when git can't say).</summary>
    private async Task<WorkSnapshot?> Snapshot(string repo)
    {
        try { return await Task.Run(async () => WorkSnapshot.Of(repo, await _git.ChangesAsync(repo, CancellationToken.None))); }
        catch (Exception ex) { Log.Error("git ask snapshot", ex); return null; }
    }

    private static string Files(int n) => n == 1 ? "1 file" : $"{n} files";

    /// <summary>
    /// An issue's Start plan: <paramref name="repo"/> on screen with <paramref name="branch"/> picked, then Ask AI asked
    /// <paramref name="question"/> in a new thread, read only whatever the box's mode (planning changes nothing). A branch
    /// that isn't a local one isn't picked (taking it from origin checks it out, which is the user's click): the toast
    /// says which branch the thread is on instead.
    /// </summary>
    public async Task PlanAsync(string repo, string branch, string question, string title, string? issueKey = null)
    {
        try
        {
            if (repo != _repo) await OpenRepoAsync(repo);
            else if (_branches.All(b => b.Name != branch)) await RefreshAsync(); // a branch made a moment ago, or still reading
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git plan " + Name(repo), ex);
            Toast(_root, $"Couldn't open {Name(repo)}: {First(ex.Message)}", error: true);
            return;
        }
        if (repo != _repo) return; // another repo was picked meanwhile
        ScopeChat(repo);
        var local = _branches.Any(b => b.Name == branch);
        if (local && branch != _selBranch) SelectBranch(branch);
        // The plan is about the task: a commit or file left picked on screen isn't part of it (their chips come off, as ×).
        if (_selCommit is { } c) _dropCommit = c.Hash;
        if (ViewedFile is { } f) _dropFile = f;
        ShowAskContext();
        Toast(_root, local ? "Crew AI plans read only: nothing changes." : $"{branch} isn't a local branch: Crew AI plans read only on {_selBranch ?? _current}.");
        Ask(question, readOnly: true, title: title, issueKey: issueKey);
    }

    /// <summary>A turn as Claude is sent it in the conversation so far: a change by what became of it, an agent by what it reported.</summary>
    private string ForClaude(ChatTurn t) => t.Role switch
    {
        ChangeRole => _cards.GetValueOrDefault(t.Text)?.Note ?? (t.Plan is [_, { Length: > 0 } note, ..] ? note : ""),
        AgentRole => Thread(t.Text) is { } child ? $"(You started an agent: {child.Title}. {child.Status})" : "",
        RunRole => $"(You offered to run: {t.Text})",
        ReportRole => $"(The agent \"{t.By}\" reported back: {t.Text})",
        TaskRole => "",
        TouchedRole => "",
        FailedRole => t.Plan is { Count: > 4 } failed ? $"({t.Text} failed: {string.Join(", ", failed.Skip(4))})" : "",
        TodoRole => $"(The open review comments on pull request #{t.Text}, as a list.)",
        ResolveRole => $"({t.Text}: its conflicts, resolved with AI one by one.)",
        _ => t.Text,
    };

    /// <summary>Whether anything still runs for the thread: its question, a change, or an agent it started.</summary>
    private bool Busy(string repo, string id) =>
        _asks.ContainsKey(id)
        || _cardThread.Any(c => c.Value == (repo, id) && _cards.TryGetValue(c.Key, out var card) && card.IsWorking)
        || _host.GitThreads.All(repo).Any(t => t.ParentId == id && t.IsWorking);

    /// <summary>
    /// After something for the thread ended: while anything still runs for it, it stays working (waiting for its agents,
    /// if that's all); else its state stays what the end set. The status line and box follow.
    /// </summary>
    private void Settle(string repo, string id)
    {
        var thread = Thread(repo, id);
        if (thread is null) return;
        var waiting = _host.GitThreads.All(repo).Where(t => t.ParentId == id && t.IsWorking).ToList();
        var ownWork = _asks.ContainsKey(id) || _cardThread.Any(c => c.Value == (repo, id) && _cards.TryGetValue(c.Key, out var card) && card.IsWorking);
        if (!ownWork && waiting.Count > 0)
        {
            _activity[id] = ("Waiting", $"for {waiting.Count} agent{(waiting.Count == 1 ? "" : "s")} · {string.Join(", ", waiting.Select(w => w.Title))}", waiting.Min(w => w.Created), null);
            if (!thread.IsWorking || thread.Status != "Waiting for agents")
                Change(repo, id, t => t with { State = GitThreadState.Working, Status = "Waiting for agents" });
        }
        else if (!ownWork)
        {
            _activity.Remove(id);
            if (thread.IsWorking) Change(repo, id, t => t with { State = GitThreadState.Done, Status = t.Status is "Working" or "Waiting for agents" or "Thinking" ? "Done" : t.Status });
            TodoSettled(repo, id);
            SendQueued(repo, id);
            if (thread.Link is { } its && !Busy(repo, id) && Links().FirstOrDefault(l => l.Id == its) is { } project && project.Repos[0] != repo) GatherThreads(project);
        }
        if (repo == ChatRepo && id == _threadId) ShowWorking();
    }

    // ---- Queued messages (design Q3-Q4) ------------------------------------------------------------------------------

    /// <summary>A message waiting in a thread; one with a <paramref name="Note"/> is a comment on lines, held until sent.</summary>
    /// <param name="Phone">From the phone: how it asks, and where to say that it went (or why it didn't).</param>
    private sealed record Queued(string Id, string Text, LineComment? Note = null, (AskAway Away, TaskCompletionSource<PhoneOutcome> Went)? Phone = null);

    /// <summary>Messages typed while Claude worked, by repo|thread, sent in order once it's done.</summary>
    private readonly Dictionary<string, List<Queued>> _queued = [];
    private readonly Border _queueView = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(10, 4, 10, 0) };
    private readonly StackPanel _queueRows = new() { Spacing = 2 };
    private readonly TextBlock _queueWhat = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold }, _queueCount = new() { FontSize = 12.5 };
    /// <summary>Comments on lines wait for this (they aren't sent when Claude finishes): all of them as one follow-up.</summary>
    private readonly Button _sendComments = CrewButton("\uE724", "Send", primary: true);
    /// <summary>One row per queued message, by its id, built once and kept.</summary>
    private readonly Dictionary<string, FrameworkElement> _queueRowViews = [];

    private Border QueueView()
    {
        var p = P;
        _queueWhat.Foreground = Theme.B(p.Text2);
        _queueCount.Foreground = Theme.B(p.Text3);
        var head = new Grid { Padding = new Thickness(10, 2, 6, 3) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_sendComments, 1);
        _sendComments.VerticalAlignment = VerticalAlignment.Center;
        _sendComments.Click += (_, _) => SendComments(ChatRepo, _threadId, QueueOf(ChatRepo, _threadId).Where(q => q.Note is not null).ToList());
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { _queueWhat, _queueCount } });
        head.Children.Add(_sendComments);
        _queueView.Child = new StackPanel { Children = { head, _queueRows } };
        return _queueView;
    }

    private List<Queued> QueueOf(string repo, string id) =>
        _queued.TryGetValue(repo + "|" + id, out var list) ? list : _queued[repo + "|" + id] = [];

    /// <summary>The box's Queue (Enter) or Send now (Ctrl+Enter) while Claude works: Send now goes first and stops the answer. With an empty box, Send now takes the next queued one.</summary>
    private void QueueAsk(bool now)
    {
        if (RunCrewCommand(_ask.Input.Text)) return;
        var text = _ask.Request().Trim();
        if (_repo.Length == 0) return;
        var (repo, id) = (ChatRepo, _threadId);
        var list = QueueOf(repo, id);
        if (text.Length == 0)
        {
            // Nothing typed: Ctrl+Enter sends the next message waiting (comments on lines stay held).
            if (now && list.FirstOrDefault(q => q.Note is null) is { } next) SendNow(repo, id, next);
            return;
        }
        var item = new Queued(Guid.NewGuid().ToString("N"), text);
        if (now) list.Insert(0, item); else list.Add(item);
        _ask.Clear();
        ShowQueue();
        if (now) SendNow(repo, id, item);
    }

    /// <summary>Stops what runs in the thread; once it's settled, the first queued message (this one) goes.</summary>
    private void SendNow(string repo, string id, Queued item)
    {
        if (item.Note is not null) { SendComments(repo, id, [item]); return; } // that comment alone
        var list = QueueOf(repo, id);
        list.Remove(item);
        list.Insert(0, item);
        ShowQueue();
        if (Busy(repo, id)) StopThread(repo, id);
        else SendQueued(repo, id);
    }

    /// <summary>The thread is done: its next queued message is asked there (once, on the page's next turn).</summary>
    private void SendQueued(string repo, string id)
    {
        if (Busy(repo, id) || !_queued.TryGetValue(repo + "|" + id, out var list)) return;
        // Comments on lines are held: they go with Send, not by themselves.
        if (list.FirstOrDefault(q => q.Note is null) is not { } next || repo != ChatRepo && next.Phone is null) return;
        list.Remove(next);
        ShowQueue();
        if (next.Phone is { } phone)
        {
            _root.DispatcherQueue.TryEnqueue(() =>
            {
                if (Thread(repo, id) is null) { phone.Went.TrySetResult(PhoneOutcome.Failed(PhoneNoThread)); return; }
                if (Busy(repo, id)) { list.Insert(0, next); ShowQueue(); return; } // something else was asked meanwhile: after that
                Ask(next.Text, followUp: true, into: id, away: phone.Away);
                phone.Went.TrySetResult(PhoneOutcome.Done(made: id));
            });
            return;
        }
        _root.DispatcherQueue.TryEnqueue(() => Ask(next.Text, followUp: true, into: id));
    }

    /// <summary>The thread on screen's queue over the box: kept rows re-arranged, new ones built, gone ones dropped.</summary>
    private void ShowQueue()
    {
        var list = _repo.Length > 0 && _queued.TryGetValue(ChatRepo + "|" + _threadId, out var l) ? l : [];
        var ids = list.Select(q => q.Id).ToHashSet();
        foreach (var gone in _queueRowViews.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            _queueRows.Children.Remove(_queueRowViews[gone]);
            _queueRowViews.Remove(gone);
        }
        for (var i = 0; i < list.Count; i++)
        {
            if (!_queueRowViews.TryGetValue(list[i].Id, out var view)) view = _queueRowViews[list[i].Id] = QueueRow(ChatRepo, _threadId, list[i]);
            var at = _queueRows.Children.IndexOf(view);
            if (at == i) continue;
            if (at >= 0) _queueRows.Children.RemoveAt(at);
            _queueRows.Children.Insert(i, view);
        }
        var held = list.Count(q => q.Note is not null);
        _queueWhat.Text = held > 0 && held == list.Count ? "Comments to send" : "Next";
        _queueCount.Text = list.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _sendComments.Visibility = held > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (held > 0) Relabel(_sendComments, "\uE724", held == 1 ? "Send comment" : $"Send {held} comments");
        _queueView.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowDrafts();
    }

    /// <summary>A queued message: its words (a click puts them back in the box), then Send now and × on hover.</summary>
    private FrameworkElement QueueRow(string repo, string id, Queued item)
    {
        var p = P;
        var shown = item.Note is { } note ? $"{note.Where} \u00B7 {note.Text}" : item.Text;
        var words = new TextBlock { Text = shown.ReplaceLineEndings(" "), FontSize = 13, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var now = SmallLink("Send now");
        now.Click += (_, _) => SendNow(repo, id, item);
        var drop = IconButton(new FontIcon { Glyph = "\uE711", FontSize = 11 }, "Remove from the queue");
        drop.Width = drop.Height = 28;
        drop.Click += (_, _) => { Taken(item); QueueOf(repo, id).Remove(item); ShowQueue(); };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Opacity = 0, Children = { now, drop } };
        var row = new Grid { ColumnSpacing = 8, MinHeight = 32, Padding = new Thickness(10, 2, 4, 2), CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card2, 0) };
        foreach (var w in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var edit = Pressable(new Border { Background = Theme.B(p.Card2, 0), Child = words }, () =>
        {
            // Back in the box to change it; what was typed there stays after it.
            Taken(item);
            QueueOf(repo, id).Remove(item);
            var back = item.Note is { } held ? LineComments.Prompt([held]) : item.Text; // a comment keeps its file, lines and code
            _ask.Input.Text = _ask.Input.Text.Trim().Length == 0 ? back : back + "\n" + _ask.Input.Text;
            _ask.Focus();
            ShowQueue();
        });
        Grid.SetColumn(actions, 1);
        row.Children.Add(edit);
        row.Children.Add(actions);
        Hover(row, () => { actions.Opacity = 1; row.Background = Theme.B(p.Card2); }, () => { actions.Opacity = 0; row.Background = Theme.B(p.Card2, 0); });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, (item.Note is null ? "Queued: " : "Comment to send: ") + shown);
        return row;
    }

    /// <summary>A queued message won't go as it is: the phone hears it.</summary>
    private static void Taken(Queued item) => item.Phone?.Went.TrySetResult(PhoneOutcome.Failed("It was taken out of the queue on your PC."));

    /// <summary>A small text button in the accent, for a row's own action.</summary>
    private static Button SmallLink(string words)
    {
        var p = P;
        var b = new Button { Content = new TextBlock { Text = words, FontSize = 12.5, FontWeight = FontWeights.SemiBold }, Padding = new Thickness(8, 4, 8, 5), MinHeight = 0, MinWidth = 0, CornerRadius = new CornerRadius(6) };
        Paint(b, Theme.B(p.Accent, 0), Theme.Soft(p.Accent), Theme.B(p.Accent, 0x44), Theme.B(p.AccentText), Theme.B(p.AccentText), Theme.B(p.Accent, 0), Theme.B(p.Accent, 0));
        return b;
    }

    private AgentsBlock AgentsOf(string repo) => new(_host.Relay, (who, changes, file) => _ = ShowAgentFileAsync(repo, who, changes, file));

    /// <summary>The status line and Stop for the thread on screen: what it's on while anything runs for it.</summary>
    private void ShowWorking()
    {
        var id = _threadId;
        if (_repo.Length > 0 && _activity.TryGetValue(id, out var a) && Busy(ChatRepo, id))
        {
            _status.Show(a.Label, a.Detail, a.Since, a.By, _steps.GetValueOrDefault(id) ?? NoSteps, named: _asks.GetValueOrDefault(id) is { } asked && (asked.Said is not null || asked.Block is not null));
            var repo = ChatRepo;
            _ask.SetStop(() => StopThread(repo, id));
        }
        else
        {
            _status.Hide();
            _ask.SetStop(null);
        }
        ShowBox();
    }

    private static readonly List<WorkStep> NoSteps = [];

    /// <summary>Stop: the question being answered, the changes being made, and the agents it started.</summary>
    private void StopThread(string repo, string id)
    {
        if (_asks.TryGetValue(id, out var run)) run.Stop.Cancel();
        foreach (var (cardId, at) in _cardThread.ToList())
            if (at == (repo, id) && _cards.TryGetValue(cardId, out var card) && _runs.TryGetValue(card, out var change)) change.Stop.Cancel();
        foreach (var child in _host.GitThreads.All(repo).Where(t => t.ParentId == id && t.IsWorking)) StopThread(repo, child.Id);
    }

    // ---- Follow-ups and starters -------------------------------------------------------------------------------------

    /// <summary>The follow-ups Claude offered after its last answer, under the conversation, while nothing runs.</summary>
    private void ShowNext(GitThread thread)
    {
        var list = thread.IsWorking || thread.IsAgent ? [] : thread.Next ?? [];
        foreach (var gone in _nextButtons.Keys.Where(k => !list.Contains(k)).ToList())
        {
            _next.Children.Remove(_nextButtons[gone]);
            _nextButtons.Remove(gone);
        }
        for (var i = 0; i < list.Count; i++)
        {
            var text = list[i];
            if (!_nextButtons.TryGetValue(text, out var button))
            {
                button = SentenceButton(text);
                button.Click += (_, _) => Ask(text, followUp: true);
                _nextButtons[text] = button;
            }
            if (_next.Children.IndexOf(button) != i)
            {
                _next.Children.Remove(button);
                _next.Children.Insert(i, button);
            }
        }
        _next.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A follow-up Claude offered: a round chip with Claude's mark, the words as a sentence (design L2).</summary>
    private static Button SentenceButton(string text) => ComposerKit.Chip(text, Spark(12));

    // ---- Do it: an answer given read only, carried out in Auto -------------------------------------------------------

    /// <summary>Do it under each answer given read only, by thread, with the answer's time: at most one a thread shows.</summary>
    private readonly Dictionary<(string Repo, string Id), List<(DateTimeOffset At, Button Button)>> _doIts = [];

    /// <summary>
    /// Do it, under an answer given read only (the box on Read only, or an ask that only reads, like Start plan): built
    /// once for each such answer, shown only while it's the thread's last turn and the model has an Auto mode. A newer
    /// turn (Do it's own question too) hides it in place.
    /// </summary>
    private Button? DoItButton(string repo, string id, ChatTurn answer)
    {
        if (answer.Role != ChatTurn.Claude || !answer.ReadOnly || answer.Error is not null || answer.Text.Length == 0) return null;
        // Auto's lightning in the accent, as the mode button shows it.
        var button = CrewButton(new FontIcon { Glyph = "\uE945", FontSize = 13, Foreground = Theme.B(P.AccentText) }, GitAssist.DoIt);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Do it: switch to Auto and make this change");
        Hint(button, "Switch to Auto and make this change");
        button.Click += (_, _) => DoIt(repo, id, answer);
        if (!_doIts.TryGetValue((repo, id), out var list)) list = _doIts[(repo, id)] = [];
        list.RemoveAll(x => x.At == answer.At); // the conversation drawn again: its new element takes the place
        list.Add((answer.At, button));
        button.Visibility = DoItShows(Thread(repo, id), answer.At) ? Visibility.Visible : Visibility.Collapsed;
        return button;
    }

    private bool DoItShows(GitThread? thread, DateTimeOffset at) =>
        thread is { IsAgent: false } && thread.Turns.LastOrDefault() is { Role: ChatTurn.Claude } last && last.At == at && GitAssist.CanAuto(_host.Settings);

    /// <summary>The thread's Do it buttons, in place: the one under its last turn shows, the others hide.</summary>
    private void ShowDoIt(string repo, string id, GitThread? thread)
    {
        if (!_doIts.TryGetValue((repo, id), out var list)) return;
        foreach (var (at, button) in list) button.Visibility = DoItShows(thread, at) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Every thread's Do it, when the model changed (one without Auto has none).</summary>
    private void ShowDoIts()
    {
        foreach (var (repo, id) in _doIts.Keys) ShowDoIt(repo, id, Thread(repo, id));
    }

    /// <summary>
    /// Do it: Ask AI goes to Auto (as picking it in the box does, kept for the next asks), then asks in the same thread
    /// for the answer to be carried out, sending it whole. The change runs as any in Auto: one commit on the branch on
    /// screen, never a push.
    /// </summary>
    private void DoIt(string repo, string id, ChatTurn answer)
    {
        if (repo != ChatRepo || Busy(repo, id) || Thread(repo, id) is not { } thread) return;
        if (!DoItShows(thread, answer.At)) return; // something came after it meanwhile
        if (!ToAuto()) { ShowDoIts(); return; }
        Ask(GitAssist.DoIt, followUp: true, into: id, carryOut: answer);
    }

    // An empty thread starts from what's picked (design L1): Claude's mark and the question, cards for Claude's work on
    // the picked commit or the branch (GitAssist.Starters), then the repo's git chores as small chips. One layer over
    // the conversation, shown while the thread on screen has no turns (never moved between conversations: an element
    // moved while it still has a parent throws). Cards are kept by kind and changed in place; chores by their text.
    private readonly ScrollViewer _starters = new() { Visibility = Visibility.Collapsed, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _startTitle = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
    private readonly TextBlock _startSub = new() { FontSize = 12.5, MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _startLabel = new() { FontSize = 10.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 60, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 26, 0, 0) };
    private readonly Grid _starterGrid = new() { ColumnSpacing = 10, RowSpacing = 10, Margin = new Thickness(0, 8, 0, 0) };
    private readonly PullRequestsPage.WrapRow _chores = new() { Spacing = 8, LineSpacing = 8, Margin = new Thickness(0, 14, 0, 0) };
    private readonly Dictionary<GitStarterKind, (Border Card, FontIcon Icon, TextBlock Title, TextBlock Sub)> _starterCards = [];
    private readonly Dictionary<GitStarterKind, GitStarter> _starterNow = [];
    private readonly Dictionary<string, Button> _choreChips = [];

    private ScrollViewer StartersView()
    {
        var p = P;
        _startTitle.Foreground = Theme.B(p.Text1);
        _startSub.Foreground = Theme.B(p.Text2);
        _startLabel.Foreground = Theme.B(p.Text2); // 10.5 pt: Text3 is under 4.5:1 on the page
        _starterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _starterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var badge = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(22),
            Background = Theme.Soft(p.Accent),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = Spark(22),
        };
        var column = new StackPanel
        {
            Padding = new Thickness(16, 20, 16, 16),
            MaxWidth = 560,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { badge, _startTitle, _startSub, _startLabel, _starterGrid, _chores },
        };
        // In the middle of the panel when it fits, scrolling when it doesn't.
        var holder = new Grid { Children = { column } };
        _starters.SizeChanged += (_, e) => holder.MinHeight = e.NewSize.Height;
        _starters.Content = holder;
        return _starters;
    }

    private static string StarterGlyph(GitStarterKind kind) => kind switch
    {
        GitStarterKind.Review or GitStarterKind.ReviewChanges => "\uEA18", // shield
        GitStarterKind.Explain => "\uEA80",                                // light bulb
        GitStarterKind.Describe => "\uE70F",                               // pencil
        GitStarterKind.Tests => "\uE9D5",                                  // checklist
        GitStarterKind.RunTests => "\uE768",                               // play
        _ => "\uE8B7",                                                     // folder: a tour
    };

    /// <summary>A starter card: its icon on a soft accent square, the title and the line under it; a click asks Claude.</summary>
    private (Border, FontIcon, TextBlock, TextBlock) StarterCard(GitStarterKind kind)
    {
        var p = P;
        var icon = new FontIcon { FontSize = 14, Foreground = Theme.B(p.AccentText) };
        var square = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Background = Theme.Soft(p.Accent), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8), Child = icon };
        var title = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        var sub = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
        var card = Pressable(new Border
        {
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 12, 12, 11),
            Child = new StackPanel { Spacing = 2, Children = { square, title, sub } },
        }, () => { if (_starterNow.TryGetValue(kind, out var s)) Ask(s.Prompt, whole: s.Whole); });
        return (card, icon, title, sub);
    }

    private static string ChoreGlyph(GitSuggestionKind kind) => kind switch
    {
        GitSuggestionKind.Pull or GitSuggestionKind.PullAll => "\uE896",
        GitSuggestionKind.Push => "\uE898",
        GitSuggestionKind.CreatePr => "\uE8AB",
        _ => "\uE7B8",
    };

    /// <summary>The starters, for an empty thread on screen.</summary>
    private void ShowStarters(bool empty)
    {
        _starters.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty) ShowSuggestions();
    }

    /// <summary>
    /// An empty thread's starters (design L1): the question about the branch, Claude's work on what's picked as cards
    /// (two a row), and the repo's chores (pull, push, a PR, old stashes) as small chips. Kept elements change in place.
    /// </summary>
    private void ShowSuggestions()
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: starters");
        var state = ChatState();
        var auto = GitAssist.Auto(_host.Settings);
        var branch = ChatBranch;
        _startTitle.Text = state.Linked is { } linked ? $"What should Crew AI do in {linked.Name}?" : branch.Length > 0 ? $"What should Crew AI do on {branch}?" : "What should Crew AI do?";
        _startSub.Text = state.Linked is { } all ? (auto ? $"It works across all {all.Parts.Count} repos." : $"It reads all {all.Parts.Count} repos and answers. Read only changes nothing.") : auto ? "It reads the repo. In Auto it commits each change for you to review." : "It reads the repo and answers. Read only changes nothing.";

        var starters = state is { Linked: { } its, SelectedCommit: null } ? GitAssist.LinkedStarters(its, auto) : _repo.Length > 0 ? GitAssist.Starters(state, MainBranch(), auto) : new GitStarters("", []);
        _startLabel.Text = starters.Label.ToUpperInvariant();
        _startLabel.Visibility = _starterGrid.Visibility = starters.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var kinds = starters.Items.Select(s => s.Kind).ToHashSet();
        foreach (var gone in _starterCards.Keys.Where(k => !kinds.Contains(k)).ToList())
        {
            _starterGrid.Children.Remove(_starterCards[gone].Card);
            _starterCards.Remove(gone);
            _starterNow.Remove(gone);
        }
        while (_starterGrid.RowDefinitions.Count < (starters.Items.Count + 1) / 2) _starterGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (_starterGrid.RowDefinitions.Count > (starters.Items.Count + 1) / 2) _starterGrid.RowDefinitions.RemoveAt(_starterGrid.RowDefinitions.Count - 1);
        for (var i = 0; i < starters.Items.Count; i++)
        {
            var s = starters.Items[i];
            if (!_starterCards.TryGetValue(s.Kind, out var view))
            {
                view = _starterCards[s.Kind] = StarterCard(s.Kind);
                _starterGrid.Children.Add(view.Card);
            }
            _starterNow[s.Kind] = s;
            view.Icon.Glyph = StarterGlyph(s.Kind);
            view.Title.Text = s.Title;
            view.Sub.Text = s.Sub;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(view.Card, $"{s.Title}: {s.Sub}");
            Grid.SetRow(view.Card, i / 2);
            Grid.SetColumn(view.Card, i % 2);
        }

        var chores = _repo.Length > 0 && ChatLink is null && ChatRepo == _repo ? GitAssist.Suggestions(state, MainBranch(), DateTimeOffset.Now, PrFeedbackNow()) : [];
        var texts = chores.Select(c => c.Text).ToHashSet();
        foreach (var gone in _choreChips.Keys.Where(k => !texts.Contains(k)).ToList())
        {
            _chores.Children.Remove(_choreChips[gone]);
            _choreChips.Remove(gone);
        }
        for (var i = 0; i < chores.Count; i++)
        {
            var c = chores[i];
            if (!_choreChips.TryGetValue(c.Text, out var chip))
            {
                // A question for Claude (why a branch was skipped) carries Claude's mark; a git action its own icon.
                chip = _choreChips[c.Text] = c.Kind is GitSuggestionKind.Ask or GitSuggestionKind.Comments or GitSuggestionKind.FixCi
                    ? ComposerKit.Chip(c.Text, Spark(12), small: true) : ComposerKit.Chip(c.Text, glyph: ChoreGlyph(c.Kind), small: true);
                chip.Click += async (_, _) => await RunSuggestionAsync(c);
            }
            if (_chores.Children.IndexOf(chip) == i) continue;
            _chores.Children.Remove(chip);
            _chores.Children.Insert(i, chip);
        }
        _chores.Visibility = chores.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunSuggestionAsync(GitSuggestion s)
    {
        switch (s.Kind)
        {
            case GitSuggestionKind.Pull: await PullAsync(); break;
            case GitSuggestionKind.PullAll: await PullAllAsync(); break;
            case GitSuggestionKind.Push: await PushAsync(); break;
            case GitSuggestionKind.CreatePr: CreatePr(_createPr.Visibility == Visibility.Visible ? _createPr : _root, _current); break;
            case GitSuggestionKind.Stashes: ShowStashMenu(); break;
            case GitSuggestionKind.Ask: Ask(s.Text); break;
            case GitSuggestionKind.Comments: OpenTodo(); break;
            case GitSuggestionKind.FixCi: await FixCiAsync(); break;
        }
    }

    // ---- @ in the box: files, branches, issues ------------------------------------------------------------------------

    /// <summary>What the chat is about, by name: the linked project, or the repository.</summary>
    private string ChatName => ChatLink?.Name ?? Name(ChatRepo);

    private void LoadChatFiles()
    {
        foreach (var repo in ChatLink?.Repos ?? [ChatRepo]) _ = LoadFilesAsync(repo);
    }

    private readonly Dictionary<string, IReadOnlyList<string>> _repoFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The repo's files (git ls-files), read once a repo, the first time the box is used.</summary>
    private async Task LoadFilesAsync(string repo)
    {
        if (repo.Length == 0 || _repoFiles.ContainsKey(repo)) return;
        _repoFiles[repo] = [];
        try
        {
            var text = await Task.Run(() => new ProcessGitRunner().RunAsync(repo, ["ls-files"], CancellationToken.None));
            _repoFiles[repo] = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"git: no file list for @: {First(ex.Message)}"); _repoFiles.Remove(repo); }
    }

    // ---- "/" commands (design S1) ----------------------------------------------------------------------------------------

    private (string Key, IReadOnlyList<SlashCommand> All)? _slash;

    /// <summary>
    /// Crew's commands and Claude's skills for this repo and model: the repo's .claude/skills, then the skills of the
    /// Claude profile its Relay provider runs with. Read once per repo and provider.
    /// </summary>
    private IReadOnlyList<SlashCommand> SlashAll()
    {
        var provider = GitAssist.Model(_host.Settings).Provider;
        var key = ChatRepo + "|" + provider;
        if (_slash is { } kept && kept.Key == key) return kept.All;
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: / commands");
        string? toml = null;
        if (provider is { Length: > 0 })
        {
            var file = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Relay", "providers", provider + ".toml");
            try { if (System.IO.File.Exists(file)) toml = System.IO.File.ReadAllText(file); }
            catch (System.IO.IOException) { }
        }
        var profile = ClaudeSkills.ConfigDir(toml, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var dirs = new List<string>();
        if (_repo.Length > 0) dirs.Add(System.IO.Path.Combine(ChatRepo, ".claude", "skills"));
        dirs.Add(System.IO.Path.Combine(profile, "skills"));
        var all = ClaudeSkills.All(ClaudeSkills.Read(dirs));
        _slash = (key, all);
        return all;
    }

    private IReadOnlyList<Crew.Core.Issues.MentionSuggestion> SlashCommands(string partial) =>
        ClaudeSkills.Matching(SlashAll(), partial).Select(c => new Crew.Core.Issues.MentionSuggestion(c.Name, c.Description, c.Crew,
            Glyph: c.Crew ? (c.Name switch { "threads" => "\uE700", "btw" => "\uE8BD", "model" => "\uE943", _ => "\uE710" }) : "\uE945")).ToList();

    /// <summary>Runs one of Crew's own commands typed or picked ("/new", "/clear", "/threads", "/model"); false for anything else.</summary>
    private bool RunCrewCommand(string text)
    {
        if (ClaudeSkills.Typed(text, ClaudeSkills.CrewCommands) is not { } typed) return false;
        if (typed.Command.Name == "btw") { AskAside(typed.Args); return true; }
        _ask.Clear();
        if (typed.Command.Name == "model") { _openModels(); return true; }
        if (typed.Command.Name == "threads") NextSide();
        else NewThread();
        return true;
    }

    /// <summary>A skill typed as "/name …" goes to Claude as a request to use that skill; anything else as it was typed.</summary>
    private string ForSkill(string question) =>
        ClaudeSkills.Typed(question, SlashAll()) is { Command.Crew: false } skill ? ClaudeSkills.Request(skill.Command, skill.Args) : question;

    /// <summary>What an @word may be: files and folders of the repo, its branches, and open issues Crew knows (no Jira call).</summary>
    private IReadOnlyList<Crew.Core.Issues.MentionSuggestion> Mentions(string partial)
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: @ suggestions");
        if (_repo.Length == 0) return [];
        var list = new List<Crew.Core.Issues.MentionSuggestion>();
        bool Has(string s) => s.Contains(partial, StringComparison.OrdinalIgnoreCase);
        int Rank(string s) => s.StartsWith(partial, StringComparison.OrdinalIgnoreCase) ? 0 : System.IO.Path.GetFileName(s.TrimEnd('/')).StartsWith(partial, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        var files = ChatLink is { } link ? link.Repos.SelectMany(r => (_repoFiles.GetValueOrDefault(r) ?? []).Select(f => Name(r) + "/" + f)).ToList() : _repoFiles.GetValueOrDefault(ChatRepo) ?? [];
        if (partial.Length > 0)
        {
            var folders = files.Select(f => f.LastIndexOf('/') is var at and > 0 ? f[..(at + 1)] : null).OfType<string>()
                .GroupBy(f => f).Where(g => Has(g.Key)).OrderBy(g => Rank(g.Key)).ThenBy(g => g.Key.Length).Take(2);
            list.AddRange(folders.Select(g => new Crew.Core.Issues.MentionSuggestion(g.Key, g.Key, false, "\uE8B7", $"folder · {g.Count()} files")));
            list.AddRange(files.Where(Has).OrderBy(Rank).ThenBy(f => f.Length).Take(5).Select(f => new Crew.Core.Issues.MentionSuggestion(f, f, false, "\uE8A5", "file")));
        }
        list.AddRange(_branches.Select(b => b.Name).Where(b => partial.Length == 0 || Has(b)).OrderBy(Rank).Take(3)
            .Select(b => new Crew.Core.Issues.MentionSuggestion(b, b, false, "\uE8AB", b == _current ? "branch · checked out" : "branch")));
        if (_host.OpenIssues.Kept is { } issues)
            list.AddRange(issues.Where(i => partial.Length > 0 && (i.Key.StartsWith(partial, StringComparison.OrdinalIgnoreCase) || i.Summary.Contains(partial, StringComparison.OrdinalIgnoreCase))).Take(3)
                .Select(i => new Crew.Core.Issues.MentionSuggestion(i.Key, i.Key, false, "\uE7C3", i.Summary.Length > 40 ? i.Summary[..39] + "…" : i.Summary)));
        return list.Take(10).ToList();
    }

    /// <summary>The picked commit's diff for the assistant, file by file, until it's over <paramref name="max"/> characters.</summary>
    private async Task<string> CommitDiffAsync(string repo, LogCommit c, IReadOnlyList<CommitFile> files, int max)
    {
        var text = new System.Text.StringBuilder();
        foreach (var f in files)
        {
            if (text.Length > max) break;
            try
            {
                var unified = await new ProcessGitRunner().RunAsync(repo, ["diff-tree", "-p", "-M", "--root", "-m", "--first-parent", "--unified=3", "--no-commit-id", c.Hash, "--", f.Path], CancellationToken.None);
                text.AppendLine(unified);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { text.AppendLine($"({f.Path}: {First(ex.Message)})"); }
        }
        return text.ToString();
    }
}
