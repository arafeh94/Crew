using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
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
    private readonly AgentBar _ask = new("Ask, or ask for a change…");

    /// <summary>Auto or Read only, in the ask box (kept between runs). A model without an auto mode has Read only alone.</summary>
    private readonly SearchPicker _mode = new("", "") { NoSearch = true };
    private readonly TextBlock _modelName = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200 };

    /// <summary>
    /// The model, beside the mode (design M1): opens Settings → Models → Git AI's list (Relay default, then every model
    /// under its provider, free / paid / local); a pick is saved there, for every thread's next ask.
    /// </summary>
    private readonly SearchPicker _modelPicker = new("\uE943", "Search models") { Placeholder = "Relay default", GroupFilters = true };
    private Button? _modelButton;
    private Dictionary<string, ModelRef> _modelRefs = [];

    /// <summary>What Claude is on now, over the box, for the thread on screen.</summary>
    private readonly AgentStatus _status = new();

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
    }

    private readonly Dictionary<string, AskRun> _asks = [];

    /// <summary>What each working thread is on, for the status line: label, detail, since when, by which model.</summary>
    private readonly Dictionary<string, (string Label, string Detail, DateTimeOffset Since, string? By)> _activity = [];

    // Header: the thread's title under its repo and branch; the threads list, a new thread, wider, fold.
    private readonly TextBlock _crumb = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private Button _listButton = null!, _backButton = null!, _newThread = null!;
    private Border _agentChip = null!;

    // Follow-ups Claude offered after its last answer, each a click away (kept by their text).
    private readonly StackPanel _next = new() { Spacing = 4, Visibility = Visibility.Collapsed };
    /// <summary>Under the thread's last message (design T1): what Claude is doing, then the follow-ups it offers.</summary>
    private readonly StackPanel _footer = new() { Spacing = 10 };
    private Border? _footerHolder;
    /// <summary>The steps of the ask running in each thread, as Relay reports them ("Reading src/app.rs").</summary>
    private readonly Dictionary<string, List<string>> _steps = [];
    private readonly Dictionary<string, Button> _nextButtons = [];

    /// <summary>The picked commit's diff for the assistant, and the open file it starts with (null: not read yet).</summary>
    private (string Commit, string? Open, bool Whole, string Text)? _commitDiffForAi;

    // Ask Claude folds to a strip on the right edge (kept between runs).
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

        var head = new Grid { ColumnSpacing = 6, Padding = new Thickness(12, 10, 12, 10), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 0, 1) };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto })
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        _listButton = IconButton("\uE700", "Threads");
        _listButton.Click += (_, _) => ShowList(true);
        _backButton = IconButton("\uE72B", "Back");
        // From the threads list: back to the conversation it was opened from. From an agent: to the thread that started it.
        _backButton.Click += (_, _) =>
        {
            if (_listView.Visibility == Visibility.Visible) ShowList(false);
            else if (Thread(_threadId)?.ParentId is { } parent) OpenThread(parent);
        };
        var lead = new Grid { Children = { _listButton, _backButton } };
        var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { _crumb, _title } };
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
        var wide = IconButton(_wideIcon, "Expand Ask Claude");
        wide.Click += (_, _) => WidenAssistant(!_aiWide);
        var fold = FoldButton(toLeft: false, "Fold Ask Claude", () => { FoldAssistant(true); AiFolded.Save(1); });
        var column = 0;
        foreach (var e in new FrameworkElement[] { lead, words, _agentChip, _newThread, wide, fold })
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
        _ask.AddTool(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { (FrameworkElement)_mode.Root, ModelButton() } });
        var mentioning = MentionPopup.Attach(_ask.Input, Mentions);
        var commanding = MentionPopup.Attach(_ask.Input, SlashCommands, '/', s => RunCrewCommand("/" + s.Handle));
        _ask.Holding = () => mentioning() || commanding();
        _ask.Input.GotFocus += (_, _) => _ = LoadFilesAsync(_repo);
        _mode.Changed += tag => { _host.SaveGitAskReadOnly(tag == ReadOnlyTag); ShowMode(); };
        ShowMode();
        _status.Root.Margin = new Thickness(2, 0, 0, 0);
        _next.Margin = new Thickness(0, 0, 0, 4);
        _footer.Children.Add(_status.Root);
        _footer.Children.Add(_next);

        var list = ThreadsList();
        var body = new Grid { Children = { _convHolder, StartersView(), list } };
        var panel = new Grid { Background = Theme.B(p.Card), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Margin = new Thickness(8, 12, 12, 12) };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(body, 1);
        Grid.SetRow(QueueView(), 3);
        Grid.SetRow(_ask.Root, 4);
        panel.Children.Add(head);
        panel.Children.Add(body);
        panel.Children.Add(_queueView);
        panel.Children.Add(_ask.Root);
        // Files dragged anywhere over the panel attach to the box.
        _ask.AcceptDropsOn(panel);
        _aiPanel = panel;

        // Folded: a strip with the panel's mark; a click opens it again.
        _aiStrip = FoldedStrip("\uE8A0", new Viewbox { Width = 16, Height = 16, Child = ClaudeIcon() }, "Open Ask Claude", new Thickness(0, 12, 12, 12), () => { FoldAssistant(false); AiFolded.Save(0); });
        ShowList(false);
        return new Grid { Children = { panel, _aiStrip } };
    }

    /// <summary>A side panel folded (Ask Claude, the branches): an arrow and the panel's icon, and either opens it again.</summary>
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

    /// <summary>Folds Ask Claude to its strip (the middle takes the room) or opens it at its kept width.</summary>
    private void FoldAssistant(bool fold)
    {
        if (fold && _aiWide) WidenAssistant(false);
        _aiFolded = fold;
        _aiPanel.Visibility = fold ? Visibility.Collapsed : Visibility.Visible;
        _aiStrip.Visibility = fold ? Visibility.Visible : Visibility.Collapsed;
        if (_aiGrip is not null) _aiGrip.Visibility = _aiPanel.Visibility;
        _aiColumn.Width = fold ? GridLength.Auto : ResizeGrip.ColumnWidth(AiWidth, 440, 280, 760);
    }

    /// <summary>Ask Claude across the middle too (the branch's graph and commit step aside), or back beside them.</summary>
    private void WidenAssistant(bool wide)
    {
        _aiWide = wide;
        _middle.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(_aiHolder, wide ? 1 : 2);
        Grid.SetColumnSpan(_aiHolder, wide ? 2 : 1);
        if (_aiGrip is not null) _aiGrip.Visibility = wide || _aiFolded ? Visibility.Collapsed : Visibility.Visible;
        _wideIcon.Glyph = wide ? "\uE73F" : "\uE740";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName((UIElement)_wideIcon.Parent ?? _wideIcon, wide ? "Back beside the graph" : "Expand Ask Claude");
    }

    /// <summary>The header's "repo · branch" over the thread's title (the branch Claude is looking at for a new one).</summary>
    private void ShowAskWhere()
    {
        ShowMode(); // Settings may have another model now
        ShowHeader();
    }

    private Button ModelButton()
    {
        var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 9, Foreground = Theme.B(P.Text3), VerticalAlignment = VerticalAlignment.Center };
        var button = _modelButton = CrewButton("", "", text: true);
        button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _modelName, chevron } };
        button.Padding = new Thickness(8, 4, 8, 4);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Model");
        button.Click += async (_, _) =>
        {
            var s = _host.Settings;
            var models = (await BuilderAgents.ModelsAsync()).Where(m => !m.IsAuto).ToList();
            _modelRefs = models.ToDictionary(m => new ModelRef(m.Provider, m.Model).Id, m => new ModelRef(m.Provider, m.Model));
            var saved = s.JobModel(AiJob.Git);
            var first = s.EffectiveChain().FirstOrDefault();
            var choices = new List<SearchPicker.Choice> { new("", "Relay default", null, first is null ? "the models in Settings → Relay" : $"{first.Model ?? first.Provider} first") };
            if (saved is not null && !_modelRefs.ContainsKey(saved.Id)) { choices.Add(new(saved.Id, saved.Model ?? saved.Id, saved.Provider, null)); _modelRefs[saved.Id] = saved; }
            choices.AddRange(models.Select(m => BuilderAgents.Model(m, s)));
            _modelPicker.Set(choices, saved?.Id ?? "");
            _modelPicker.OpenAt(button);
        };
        _modelPicker.Changed += tag =>
        {
            var picked = tag.Length > 0 && _modelRefs.TryGetValue(tag, out var m) ? m : null;
            MergeDialog.Remember(s => s.SetJobModel(AiJob.Git, picked));
            ShowMode();
        };
        return button;
    }

    private void ShowMode()
    {
        var model = GitAssist.Model(_host.Settings);
        var can = GitAssist.ModeFor(model, readOnly: false) == "auto";
        static Func<IconElement> Glyph(string glyph) => () => new FontIcon { Glyph = glyph, FontSize = 13 };
        var readOnly = new SearchPicker.Choice(ReadOnlyTag, "Read only", Sub: can ? "Answers questions, changes nothing" : $"{model.Provider ?? "Relay's default route"} has no Auto", Icon: Glyph("\uE890"));
        var auto = GitAssist.Auto(_host.Settings);
        _mode.Set(can ? [new(AutoTag, "Auto", Sub: "Edits the code and commits on this branch", Icon: Glyph("\uE945")), readOnly] : [readOnly], auto ? AutoTag : ReadOnlyTag);
        _modelName.Text = model.Model ?? model.Provider ?? "";
        ShowBox();
    }

    // ---- Threads: which is on screen, its conversation, saving it ----------------------------------------------------

    /// <summary>A repo was opened: its threads (any left working when Crew closed say they stopped), the newest on screen.</summary>
    private void ResetAssistant()
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: repo's threads");
        if (_repo.Length == 0) return;
        if (_threadsChecked.Add(_repo)) _host.GitThreads.Interrupted(_repo);
        ForgetThreadRows();
        _draft = null; // the empty thread on screen was the other repo's
        var newest = _host.GitThreads.All(_repo).FirstOrDefault(t => !t.IsAgent);
        if (newest is not null && DateTimeOffset.Now - newest.Updated < TimeSpan.FromHours(12)) OpenThread(newest.Id);
        else NewThread();
        _ = LoadFilesAsync(_repo);
    }

    private readonly HashSet<string> _threadsChecked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The thread with this id in the repo on screen (the draft included).</summary>
    private GitThread? Thread(string id) => _draft is { } d && d.Id == id ? d : _repo.Length == 0 ? null : _host.GitThreads.Get(_repo, id);

    private GitThread? Thread(string repo, string id) => repo == _repo ? Thread(id) : _host.GitThreads.Get(repo, id);

    /// <summary>A new, empty thread on screen (about the branch picked, else the one checked out).</summary>
    private void NewThread()
    {
        if (_draft is { } d && _threadId == d.Id && _listView.Visibility != Visibility.Visible) { _ask.Focus(); return; }
        _draft = GitThread.New(_selBranch ?? _current, DateTimeOffset.Now);
        OpenThread(_draft.Id);
        _ask.Focus();
    }

    /// <summary>Shows the thread: its conversation (kept, or built the first time), its header, status and box.</summary>
    private void OpenThread(string id)
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: open thread");
        if (Thread(id) is not { } thread) return;
        _threadId = id;
        var conv = Conversation(_repo, id);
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
        ShowList(false);
        ShowHeader();
        ShowWorking();
        ShowNext(thread);
        ShowQueue();
        ShowBox();
        SendQueued(_repo, id); // left waiting while another repo was on screen
    }

    private AgentConversation Conversation(string repo, string id)
    {
        var key = repo + "|" + id;
        if (_convs.TryGetValue(key, out var conv)) return conv;
        conv = new AgentConversation("") { OwnStatus = true }; // an empty thread shows the starters over it
        conv.Root.Padding = new Thickness(14, 8, 14, 0);
        conv.Custom = turn => OwnTurn(repo, id, turn);
        return _convs[key] = conv;
    }

    /// <summary>The thread changed (a turn, its state): saved, and shown where it shows (its conversation, its row, its card).</summary>
    private GitThread? Change(string repo, string id, Func<GitThread, GitThread> change)
    {
        GitThread? changed;
        if (repo == _repo && _draft is { } d && d.Id == id)
        {
            changed = change(d) with { Updated = DateTimeOffset.Now };
            if (changed.Turns.Count > 0) { _draft = null; _host.GitThreads.Put(repo, changed); }
            else _draft = changed;
        }
        else changed = _host.GitThreads.Change(repo, id, t => change(t) with { Updated = DateTimeOffset.Now });
        if (changed is null) return null;
        if (_convs.TryGetValue(repo + "|" + id, out var conv))
            conv.Show(changed.Turns, thinking: _asks.ContainsKey(id));
        if (repo != _repo) return changed;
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
        var thread = Thread(_threadId);
        var list = _listView.Visibility == Visibility.Visible;
        var agent = !list && thread?.IsAgent == true;
        _listButton.Visibility = !agent && !list ? Visibility.Visible : Visibility.Collapsed;
        _backButton.Visibility = agent || list ? Visibility.Visible : Visibility.Collapsed;
        _agentChip.Visibility = agent ? Visibility.Visible : Visibility.Collapsed;
        // One plain + for a new thread, in a conversation and on the threads list alike.
        _newThread.Visibility = !agent ? Visibility.Visible : Visibility.Collapsed;
        var p = P;
        if (list)
        {
            _crumb.Text = _repo.Length > 0 ? Name(_repo) : "";
            _title.Text = "Threads";
            _crumb.Foreground = Theme.B(p.Text3);
            return;
        }
        if (agent && Thread(thread!.ParentId!) is { } parent)
        {
            _crumb.Text = parent.Title;
            _crumb.Foreground = Theme.B(p.AccentText);
        }
        else
        {
            var branch = thread is { Turns.Count: > 0 } ? thread.Branch : _selBranch ?? _current;
            _crumb.Text = _repo.Length == 0 ? "" : branch is { Length: > 0 } ? $"{Name(_repo)} · {branch}" : Name(_repo);
            _crumb.Foreground = Theme.B(p.Text3);
        }
        _title.Text = thread is { Turns.Count: > 0 } ? thread.Title : "Ask Claude";
    }

    /// <summary>The box for the thread on screen: an agent takes its work from Claude, so its box only stops it.</summary>
    private void ShowBox()
    {
        var thread = Thread(_threadId);
        var agent = thread?.IsAgent == true;
        var list = _listView.Visibility == Visibility.Visible;
        _ask.Input.IsReadOnly = agent && !list;
        _ask.Input.PlaceholderText = list ? "Ask in a new thread…"
            : agent ? "Agents take their work from Claude"
            : _ask.Working ? "Claude is working: Stop, or start a new thread"
            : GitAssist.Auto(_host.Settings) ? "Ask, or ask for a change…  (@ for files, branches, issues)" : "Ask about this repo…";
    }

    // ---- Asking -----------------------------------------------------------------------------------------------------

    /// <summary>What the assistant sees: the repo's state and what's picked on screen.</summary>
    private GitState State() => new(Name(_repo), _current, _dirty, _branches, _stashes, _lastPullAll, _selBranch, _selCommit,
        _selCommit is null ? null : _commitFiles);

    /// <summary>
    /// Asks the assistant (the box, a follow-up, a toast's Ask AI, a starter, Explain). The box and a follow-up carry on
    /// the thread on screen; anything else is a topic of its own, so a new thread asks (an empty one is used as it is).
    /// One that's working, or an agent's, is left be too.
    /// </summary>
    /// <param name="whole">About the commit itself: its whole diff goes, not only the open file's.</param>
    /// <param name="into">A queued message's thread: it asks there, whatever is on screen.</param>
    private async void Ask(string question, bool whole = false, bool fromBox = false, bool followUp = false, string? into = null)
    {
        question = question.Trim();
        if (question.Length == 0 || _repo.Length == 0) return;
        if (_aiFolded) { FoldAssistant(false); AiFolded.Save(0); }
        // From the list, a thread that's working, or an agent's: a new thread asks.
        if (into is null && (_listView.Visibility == Visibility.Visible || Thread(_threadId) is not { } current || Busy(_repo, current.Id) || current.IsAgent
            || (!fromBox && !followUp && current.Turns.Count > 0))) NewThread();
        var (repo, id) = (_repo, into ?? _threadId);
        if (Thread(id) is null) return;
        var thread = Thread(id)!;
        var history = thread.Turns.Select(t => (Mine: t.Role == ChatTurn.User, Text: ForClaude(t))).Where(t => t.Text.Length > 0).ToList();
        var run = _asks[id] = new AskRun();
        var model = GitAssist.Model(_host.Settings);
        _activity[id] = ("Thinking", "", DateTimeOffset.Now, model.Model ?? model.Provider);
        _steps[id] = [];
        Change(repo, id, t => t with
        {
            Title = t.Turns.Count == 0 ? GitThread.TitleOf(question) : t.Title,
            Branch = t.Turns.Count == 0 ? _selBranch ?? _current : t.Branch,
            Turns = [.. t.Turns, new ChatTurn(ChatTurn.User, question, DateTimeOffset.Now)],
            State = GitThreadState.Working,
            Status = "Thinking",
            Next = null,
        });
        if (fromBox) _ask.Clear();
        ShowWorking();
        var ui = _root.DispatcherQueue;
        try
        {
            // What's on screen when the question is sent: picking something else while its diff is read doesn't change it.
            var state = State();
            var (commit, open) = (_selCommit, _openFile);
            // Asked now: files may have changed in an editor since the page was read, and a new file counts.
            state = state with { Dirty = await Task.Run(() => _git.DirtyAsync(repo, CancellationToken.None, newFiles: true)) };
            state = state with { OpenFile = commit is null ? null : open, WholeCommit = whole && commit is not null };
            // Read only for a model that can't run git: one in Auto looks the commit up itself.
            if (commit is { } c && GitAssist.NeedsDiff(_host.Settings, _host.Settings.GitAskReadOnly))
            {
                if (_commitDiffForAi is not { } kept || kept.Commit != c.Hash || kept.Open != open || kept.Whole != whole)
                {
                    var files = await _git.FilesAsync(repo, c.Hash, CancellationToken.None); // remembered: the list may still be loading
                    kept = (c.Hash, open, whole, await CommitDiffAsync(repo, c, GitAssist.DiffFiles(files, open, whole), whole ? GitAssist.MaxDiff : GitAssist.ShortDiff));
                    state = state with { CommitFiles = files };
                    _commitDiffForAi = kept;
                }
                state = state with { CommitDiff = kept.Text };
            }
            var images = AgentAttachments.ForModel(AgentAttachments.Paths(question)).Where(AgentAttachments.IsImage).ToList();
            void Written(string soFar) => ui.TryEnqueue(() =>
            {
                if (!_asks.TryGetValue(id, out var now) || !ReferenceEquals(now, run)) return;
                if (!run.Writing)
                {
                    run.Writing = true;
                    _activity[id] = _activity[id] with { Label = "Writing", Detail = "the answer" };
                    if (id == _threadId && repo == _repo) ShowWorking();
                }
                if (_convs.TryGetValue(repo + "|" + id, out var conv)) conv.Write(soFar);
            });
            void Stepped(string step) => ui.TryEnqueue(() =>
            {
                if (!_asks.TryGetValue(id, out var now) || !ReferenceEquals(now, run) || !_steps.TryGetValue(id, out var steps)) return;
                steps.Add(step);
                if (id == _threadId && repo == _repo) ShowWorking();
            });
            var (answer, by, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, state, history, ForSkill(question), _host.Settings, run.Stop.Token, _host.Health, repo,
                p => RelayAgents.ReadOnlyRunsGit(p), Written, images, Stepped));
            run.Stop.Token.ThrowIfCancellationRequested();
            _asks.Remove(id);
            _steps.Remove(id);
            var turn = answer is not null ? new ChatTurn(ChatTurn.Claude, answer.Text, DateTimeOffset.Now, By: by) : new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: error ?? "No answer.");
            var cards = new List<ChatTurn>();
            if (answer?.Plan is { } plan)
            {
                var card = NewCard(repo, id, plan, question);
                cards.Add(new ChatTurn(ChangeRole, card.Id, DateTimeOffset.Now, Plan: [plan.Message, ""]));
            }
            var agents = answer?.Agents ?? [];
            var children = agents.Select(a => GitThread.New(a.Plan.From, DateTimeOffset.Now, parentId: id, task: a.Task, title: a.Title)).ToList();
            foreach (var child in children) cards.Add(new ChatTurn(AgentRole, child.Id, DateTimeOffset.Now));
            var working = cards.Count > 0;
            Change(repo, id, t => t with
            {
                Turns = [.. t.Turns, turn, .. cards],
                State = answer is null ? GitThreadState.Failed : working ? GitThreadState.Working : answer.Text.TrimEnd().EndsWith('?') ? GitThreadState.Waiting : GitThreadState.Done,
                Status = answer is null ? "Couldn't answer" : working ? "Working" : answer.Text.TrimEnd().EndsWith('?') ? "Waiting for you · a question" : "Answered",
                Next = answer?.Next,
            });
            if (cards.FirstOrDefault(c => c.Role == ChangeRole) is { } first) _ = RunChangeAsync(_cards[first.Text]); // Auto: it starts at once
            for (var i = 0; i < children.Count; i++) StartAgent(repo, id, children[i], agents[i], question);
        }
        catch (OperationCanceledException) when (run.Stop.IsCancellationRequested)
        {
            _asks.Remove(id);
            Change(repo, id, t => t with { Turns = [.. t.Turns, new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: "Stopped.")], State = GitThreadState.Stopped, Status = "Stopped" });
        }
        catch (Exception ex)
        {
            Log.Error("git ask", ex);
            _asks.Remove(id);
            Change(repo, id, t => t with { Turns = [.. t.Turns, new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: First(ex.Message))], State = GitThreadState.Failed, Status = "Couldn't answer" });
        }
        finally
        {
            if (_asks.TryGetValue(id, out var still) && ReferenceEquals(still, run)) _asks.Remove(id);
            if (!_asks.ContainsKey(id)) _steps.Remove(id); // stopped or failed: its steps go with it
            Settle(repo, id);
        }
    }

    /// <summary>A turn as Claude is sent it in the conversation so far: a change by what became of it, an agent by what it reported.</summary>
    private string ForClaude(ChatTurn t) => t.Role switch
    {
        ChangeRole => _cards.GetValueOrDefault(t.Text)?.Note ?? (t.Plan is [_, { Length: > 0 } note, ..] ? note : ""),
        AgentRole => Thread(t.Text) is { } child ? $"(You started an agent: {child.Title}. {child.Status})" : "",
        ReportRole => $"(The agent \"{t.By}\" reported back: {t.Text})",
        TaskRole => "",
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
            SendQueued(repo, id);
        }
        if (repo == _repo && id == _threadId) ShowWorking();
    }

    // ---- Queued messages (design Q3-Q4) ------------------------------------------------------------------------------

    private sealed record Queued(string Id, string Text);

    /// <summary>Messages typed while Claude worked, by repo|thread, sent in order once it's done.</summary>
    private readonly Dictionary<string, List<Queued>> _queued = [];
    private readonly Border _queueView = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(10, 4, 10, 0) };
    private readonly StackPanel _queueRows = new() { Spacing = 2 };
    private readonly TextBlock _queueCount = new() { FontSize = 10, FontWeight = FontWeights.SemiBold, CharacterSpacing = 100 };
    /// <summary>One row per queued message, by its id, built once and kept; and the number on it.</summary>
    private readonly Dictionary<string, (FrameworkElement Row, TextBlock Number)> _queueRowViews = [];

    private Border QueueView()
    {
        var p = P;
        _queueCount.Foreground = Theme.B(p.Text3);
        var head = new Grid { Padding = new Thickness(6, 2, 6, 4) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var when = new TextBlock { Text = "sent in order when Claude finishes", FontSize = 11, Foreground = Theme.B(p.Text3) };
        Grid.SetColumn(when, 1);
        head.Children.Add(_queueCount);
        head.Children.Add(when);
        _queueView.Background = Theme.B(p.Card2);
        _queueView.BorderBrush = Theme.B(p.Border);
        _queueView.BorderThickness = new Thickness(1);
        _queueView.CornerRadius = new CornerRadius(10);
        _queueView.Padding = new Thickness(6, 8, 6, 6);
        _queueView.Child = new StackPanel { Children = { head, _queueRows } };
        return _queueView;
    }

    private List<Queued> QueueOf(string repo, string id) =>
        _queued.TryGetValue(repo + "|" + id, out var list) ? list : _queued[repo + "|" + id] = [];

    /// <summary>The box's Queue (Enter) or Send now (Ctrl+Enter) while Claude works: Send now goes first and stops the answer.</summary>
    private void QueueAsk(bool now)
    {
        if (RunCrewCommand(_ask.Input.Text)) return;
        var text = _ask.Request().Trim();
        if (text.Length == 0 || _repo.Length == 0) return;
        var (repo, id) = (_repo, _threadId);
        var list = QueueOf(repo, id);
        var item = new Queued(Guid.NewGuid().ToString("N"), text);
        if (now) list.Insert(0, item); else list.Add(item);
        _ask.Clear();
        ShowQueue();
        if (now) SendNow(repo, id, item);
    }

    /// <summary>Stops what runs in the thread; once it's settled, the first queued message (this one) goes.</summary>
    private void SendNow(string repo, string id, Queued item)
    {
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
        if (repo != _repo || Busy(repo, id) || !_queued.TryGetValue(repo + "|" + id, out var list) || list.Count == 0) return;
        var next = list[0];
        list.RemoveAt(0);
        ShowQueue();
        _root.DispatcherQueue.TryEnqueue(() => Ask(next.Text, followUp: true, into: id));
    }

    /// <summary>The thread on screen's queue over the box: kept rows re-arranged, new ones built, gone ones dropped.</summary>
    private void ShowQueue()
    {
        var list = _repo.Length > 0 && _listView.Visibility != Visibility.Visible && _queued.TryGetValue(_repo + "|" + _threadId, out var l) ? l : [];
        var ids = list.Select(q => q.Id).ToHashSet();
        foreach (var gone in _queueRowViews.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            _queueRows.Children.Remove(_queueRowViews[gone].Row);
            _queueRowViews.Remove(gone);
        }
        for (var i = 0; i < list.Count; i++)
        {
            if (!_queueRowViews.TryGetValue(list[i].Id, out var view)) view = _queueRowViews[list[i].Id] = QueueRow(_repo, _threadId, list[i]);
            view.Number.Text = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var at = _queueRows.Children.IndexOf(view.Row);
            if (at == i) continue;
            if (at >= 0) _queueRows.Children.RemoveAt(at);
            _queueRows.Children.Insert(i, view.Row);
        }
        _queueCount.Text = $"QUEUED \u00B7 {list.Count}";
        _queueView.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A queued message: its number and words (a click puts them back in the box), then Send now and × on hover.</summary>
    private (FrameworkElement, TextBlock) QueueRow(string repo, string id, Queued item)
    {
        var p = P;
        var number = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var words = new TextBlock { Text = item.Text.ReplaceLineEndings(" "), FontSize = 13, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var now = CrewButton("\uE724", "Send now", text: true);
        now.Click += (_, _) => SendNow(repo, id, item);
        var drop = IconButton("\uE711", "Remove from the queue");
        drop.Click += (_, _) => { QueueOf(repo, id).Remove(item); ShowQueue(); };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Opacity = 0, Children = { now, drop } };
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 2, 4, 2), CornerRadius = new CornerRadius(6), Background = Theme.B(p.Card2, 0) };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var edit = Pressable(new Border { Background = Theme.B(p.Card2, 0), Child = words }, () =>
        {
            // Back in the box to change it; what was typed there stays after it.
            QueueOf(repo, id).Remove(item);
            _ask.Input.Text = _ask.Input.Text.Trim().Length == 0 ? item.Text : item.Text + "\n" + _ask.Input.Text;
            _ask.Focus();
            ShowQueue();
        });
        Grid.SetColumn(edit, 1);
        Grid.SetColumn(actions, 2);
        row.Children.Add(number);
        row.Children.Add(edit);
        row.Children.Add(actions);
        Hover(row, () => { actions.Opacity = 1; row.Background = Theme.Soft(p.Text3); }, () => { actions.Opacity = 0; row.Background = Theme.B(p.Card2, 0); });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, "Queued: " + item.Text);
        return (row, number);
    }

    /// <summary>The status line and Stop for the thread on screen: what it's on while anything runs for it.</summary>
    private void ShowWorking()
    {
        var id = _threadId;
        var list = _listView.Visibility == Visibility.Visible;
        if (!list && _repo.Length > 0 && _activity.TryGetValue(id, out var a) && Busy(_repo, id))
        {
            _status.Show(a.Label, a.Detail, a.Since, a.By, _steps.GetValueOrDefault(id) ?? NoSteps);
            _ask.SetStop(() => StopThread(_repo, id));
        }
        else
        {
            _status.Hide();
            _ask.SetStop(null);
        }
        ShowBox();
    }

    private static readonly List<string> NoSteps = [];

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

    /// <summary>A suggestion as a button that reads as a sentence: Claude's mark, then the words (not a label in capitals).</summary>
    private static Button SentenceButton(string text)
    {
        var button = CrewButton(ClaudeIcon(), text, text: true);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        if (button.Content is StackPanel { Children: [_, TextBlock label] }) { label.Text = text; label.CharacterSpacing = 0; label.FontWeight = FontWeights.Normal; }
        return button;
    }

    // An empty thread starts from the repo's suggestions: one layer over the conversation, shown while the thread on
    // screen has no turns (never moved between conversations: an element moved while it still has a parent throws).
    private readonly ScrollViewer _starters = new() { Visibility = Visibility.Collapsed, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly StackPanel _starterList = new() { Spacing = 8 };
    private readonly Dictionary<string, Border> _starterCards = [];

    private ScrollViewer StartersView()
    {
        var p = P;
        _starters.Content = new StackPanel
        {
            Spacing = 6,
            Padding = new Thickness(22, 40, 22, 12),
            Children =
            {
                new Viewbox { Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Center, Child = ClaudeIcon() },
                new TextBlock { Text = "What should Claude do on this branch?", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "It reads the repo, and in Auto commits each change for you to review.", FontSize = 12.5, Foreground = Theme.B(p.Text3), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) },
                _starterList,
            },
        };
        return _starters;
    }

    /// <summary>The starters, for an empty thread on screen (not over the threads list).</summary>
    private void ShowStarters(bool empty)
    {
        var show = empty && _listView.Visibility != Visibility.Visible;
        _starters.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) ShowSuggestions();
    }

    /// <summary>The repo's suggestions as an empty thread's starters, kept by their text; a click runs it.</summary>
    private void ShowSuggestions()
    {
        using var _ui = Crew.App.Services.UiWatch.Doing("git ask: starters");
        var list = GitAssist.Suggestions(State(), MainBranch(), DateTimeOffset.Now).ToList();
        if (_repo.Length > 0 && GitAssist.Auto(_host.Settings)) list.Add(new GitSuggestion(GitSuggestionKind.Ask, "Run the tests and fix what fails"));
        var texts = list.Select(s => s.Text).ToHashSet();
        foreach (var gone in _starterCards.Keys.Where(k => !texts.Contains(k)).ToList())
        {
            _starterList.Children.Remove(_starterCards[gone]);
            _starterCards.Remove(gone);
        }
        for (var i = 0; i < list.Count; i++)
        {
            var s = list[i];
            if (!_starterCards.TryGetValue(s.Text, out var card))
            {
                var p = P;
                var glyph = s.Kind switch
                {
                    GitSuggestionKind.Pull or GitSuggestionKind.PullAll => "\uE896",
                    GitSuggestionKind.Push => "\uE898",
                    GitSuggestionKind.CreatePr => "\uE8AB",
                    GitSuggestionKind.Stashes => "\uE7B8",
                    _ => "\uE945",
                };
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children =
                    {
                        new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = s.Text, FontSize = 13, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center },
                    },
                };
                card = Pressable(new Border
                {
                    Background = Theme.B(p.Card),
                    BorderBrush = Theme.B(p.Border),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 10, 14, 10),
                    Child = row,
                }, async () => await RunSuggestionAsync(s));
                _starterCards[s.Text] = card;
            }
            if (_starterList.Children.IndexOf(card) != i)
            {
                _starterList.Children.Remove(card);
                _starterList.Children.Insert(i, card);
            }
        }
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
        }
    }

    // ---- @ in the box: files, branches, issues ------------------------------------------------------------------------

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
        var key = _repo + "|" + provider;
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
        if (_repo.Length > 0) dirs.Add(System.IO.Path.Combine(_repo, ".claude", "skills"));
        dirs.Add(System.IO.Path.Combine(profile, "skills"));
        var all = ClaudeSkills.All(ClaudeSkills.Read(dirs));
        _slash = (key, all);
        return all;
    }

    private IReadOnlyList<Crew.Core.Issues.MentionSuggestion> SlashCommands(string partial) =>
        ClaudeSkills.Matching(SlashAll(), partial).Select(c => new Crew.Core.Issues.MentionSuggestion(c.Name, c.Description, c.Crew,
            Glyph: c.Crew ? (c.Name == "threads" ? "\uE700" : "\uE710") : "\uE945")).ToList();

    /// <summary>Runs one of Crew's own commands typed or picked ("/new", "/clear", "/threads"); false for anything else.</summary>
    private bool RunCrewCommand(string text)
    {
        if (ClaudeSkills.Typed(text, ClaudeSkills.CrewCommands) is not { } typed) return false;
        _ask.Clear();
        if (typed.Command.Name == "threads") ShowList(true);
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
        var files = _repoFiles.GetValueOrDefault(_repo) ?? [];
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
