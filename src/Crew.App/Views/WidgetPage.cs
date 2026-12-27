using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A widget's tab. New: the launcher (<see cref="WidgetComposer"/>); its Plan starts a conversation with the builder
/// agent (<see cref="WidgetChat"/>), and the tab becomes that chat, full page. The user always chats (answers never
/// change the widget); Build turns the chat into a plan and builds it as an agent round, with the agent's steps and
/// Stop over the widget while it runs (<see cref="AgentOverlay"/>). Editing: the widget at full brightness with the bar
/// (<see cref="AgentBar"/>: the box and Build) floating at the bottom; clicking the box opens the conversation in a card
/// over it with the rest faded, and a click outside closes it. Undo, Cancel (which asks first) and Save sit at the right
/// of the steps. The conversation is kept with the widget, so it is there
/// again the next time it is edited. Until it is saved, the steps (Plan, Build, Try it, Save) show over the page, the
/// same as on a Self heal or Idea! tab. The widget's own tab buttons, Refresh, Edit (Save while editing), Pin and Uninstall are one
/// menu on the tab: its ⋯ (<see cref="Actions"/>) and its right-click (<see cref="Menu"/>).
/// The widget runs from Crew's start, unless paused: Pause closes its page (no CPU or memory) and it stays closed,
/// across restarts, until Resume. A widget nobody has looked at for 10 minutes (its tab not picked) sleeps the same
/// way and wakes by itself when its tab is picked again; one paused by hand stays paused.
/// </summary>
public sealed partial class WidgetPage
{
    // Chat: the conversation full page, before anything is built. Working: a build round (the agent's steps over the
    // widget's side, the conversation beside it).
    private enum Mode { Builder, Chat, Working, Editing, Saved, Loading, Paused, Asleep }

    private static readonly TimeSpan SleepAfter = TimeSpan.FromMinutes(10);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _idle;
    private bool _shown;
    private bool _opened; // shown since its page last loaded: a game may be going on in it, its tab left for a moment

    private readonly WidgetHost _host = WidgetHost.Instance;
    private readonly Grid _root = new() { Background = Theme.B(Theme.Current.Page) };
    private WidgetView _view;
    private readonly Action<WidgetPage> _pinned, _removed;

    private readonly ScrollViewer _builder = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly WidgetComposer _composer;

    private readonly AgentOverlay _overlay = new();
    private readonly StepsBar _steps = new("Plan", "Build", "Try it", "Save");

    // The conversation: full page in Chat (over the bar), else in a card over the bar (Designs/crew-widget-chat, frames 6-7).
    private readonly AgentConversation _conversation = new("Ask anything about this widget, or describe a change and press Build.");
    private readonly Grid _chatPage = new() { Background = Theme.B(Theme.Current.Page) };
    private readonly Border _chatHost = new(), _chatBarHost = new();
    private readonly Button _build = CrewButton("\uE945", "Build", primary: true);
    private bool _asking; // an answer is on its way

    // While editing: the widget at full brightness, the bar floating at the bottom centre. Clicking the box opens the
    // conversation in a card over it, everything else faded behind (the focus is the chat); a click on the faded part,
    // or Esc, closes it. Undo, Cancel and Save sit at the right of the steps.
    private readonly Grid _editBar = new();
    private readonly Border _fade = new() { Background = Theme.B(Theme.Current.Page, 0xB0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _dock = new() { MaxWidth = 784, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Border _card = new()
    {
        Background = Theme.B(Theme.Current.Card),
        BorderBrush = Theme.B(Theme.Current.Border),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(18, 14, 18, 4),
        Margin = new Thickness(12, 0, 12, 0),
        Visibility = Visibility.Collapsed,
    };
    private readonly Border _cardHost = new();
    private readonly StackPanel _editActions = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 4, 24, 0),
    };
    private bool _savePrimary;
    private readonly AgentBar _bar;
    private readonly Button _undo = CrewButton("\uE7A7", "Undo");
    private readonly Button _cancel = CrewButton("\uE711", "Cancel");
    private readonly Button _save = CrewButton("\uE74E", "Save");
    private readonly Button _actions = IconButton("\uE712", "More");
    private readonly MenuFlyout _menu = new() { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };

    // Paused: what it means, and the way back.
    private readonly Grid _paused = new() { Background = Theme.B(Theme.Current.Page) };
    private readonly TextBlock _pausedText = new() { Foreground = Theme.B(Theme.Current.Text2), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 420 };

    private Mode _mode;
    private Mode _before;
    private bool _loaded;
    private bool _closed;
    private CancellationTokenSource? _round; // the agent round running, cancelled when the tab closes or on Stop
    private bool _stopped; // Stop was clicked in this round

    public UIElement Root => _root;
    /// <summary>The tab header's ⋯: opens <see cref="Menu"/>.</summary>
    public UIElement Actions => _actions;
    /// <summary>The widget's own tab buttons (crew.tabButtons), then Refresh, Edit/Save and Uninstall.</summary>
    public MenuFlyout Menu => _menu;

    /// <summary>What the menu was last opened at: the tab's ⋯, the tab, or the widget's button in the sidebar.</summary>
    private FrameworkElement? _menuAt;
    public string Id { get; }
    public string Name { get; private set; }
    public string Icon { get; private set; }
    /// <summary>Its icon's colour role (WidgetColors: meta.json's, else one from its id).</summary>
    public string Color { get; private set; }
    /// <summary>Saved (installed). False once its folder is gone: the tab strip asks this of every tab, even mid-uninstall.</summary>
    public bool Saved => _host.Store.Find(Id)?.SavedVersion is not null;
    public event Action? HeaderChanged;

    public WidgetPage(string id, bool isNew, Action<WidgetPage> pinned, Action<WidgetPage> removed)
    {
        Id = id;
        _pinned = pinned;
        _removed = removed;
        var info = _host.Store.Get(id);
        Name = info.Name;
        Icon = info.Icon;
        Color = WidgetColors.Of(id, info.Color);
        _view = NewView();

        // The builder: "What should your next widget do?" and its prompt, then the ready-made widgets. Installing one
        // from this still-empty tab closes it, since the widget opens in its own tab (not over words typed while it downloaded).
        bool Typed() => _composer?.Input.Text.Trim().Length > 0;
        _composer = new WidgetComposer(GalleryCards.Build(
            installed: id => { if (id != Id && _mode == Mode.Builder && !Saved && !Typed()) _ = CancelAsync(); },
            heading: "Or pick a ready-made one"));
        _composer.Submit += () => _ = PlanAsync();
        _builder.Content = _composer.Root;

        _overlay.Stop += StopRound;

        // Build, with the ⌄ for the builder agent (the same list as the launcher's Plan and Settings).
        var (buildRow, agentArrow) = SplitButton(_build, "Builder agent", primary: true);
        BuilderAgents.Arrow(agentArrow);
        _build.Click += (_, _) => _ = BuildAsync();
        _bar = new AgentBar("Ask Claude…", buildRow);
        _bar.Send += () => _ = AskAsync(_bar.Request(), fromBar: true);
        _bar.Input.TextChanged += (_, _) => UpdateBuild();
        _bar.Files.Changed += UpdateBuild;
        _bar.Input.GotFocus += (_, _) => OpenChat();
        // A click on the box it already has the focus of (after a click on the faded part) opens it again.
        _bar.Input.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => OpenChat()), handledEventsToo: true);
        _bar.Input.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape || _card.Visibility != Visibility.Visible) return;
            e.Handled = true;
            CloseChat();
        };

        // Chat: the conversation in a centred column, the bar under it.
        var chatColumn = new Grid { MaxWidth = 820, Padding = new Thickness(24, 8, 24, 0) };
        chatColumn.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        chatColumn.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_chatBarHost, 1);
        chatColumn.Children.Add(_chatHost);
        chatColumn.Children.Add(_chatBarHost);
        _chatPage.Children.Add(chatColumn);
        // The card: its heading, then the conversation (as tall as it is, up to what the tab leaves, then it scrolls).
        var cardGrid = new Grid { RowSpacing = 10 };
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        cardGrid.Children.Add(new TextBlock
        {
            Text = "CONVERSATION",
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            CharacterSpacing = 120,
            Foreground = Theme.B(Theme.Current.Text3),
        });
        Grid.SetRow(_cardHost, 1);
        cardGrid.Children.Add(_cardHost);
        _card.Child = cardGrid;
        _root.SizeChanged += (_, e) => _card.MaxHeight = Math.Max(160, e.NewSize.Height - 220);
        _fade.PointerPressed += (_, e) => { e.Handled = true; CloseChat(); };
        _dock.Children.Add(_card);
        _dock.Children.Add(_bar.Root);
        _editBar.Children.Add(_fade);
        _editBar.Children.Add(_dock);
        _editActions.Children.Add(_undo);
        _editActions.Children.Add(_cancel);
        _editActions.Children.Add(_save);
        _undo.Click += (_, _) => Undo();
        _cancel.Click += (_, _) => _ = ConfirmCancelAsync();
        _save.Click += (_, _) => Save();
        _menu.Opening += (_, _) =>
        {
            _menuAt = _menu.Target;
            FillMenu();
        };
        _actions.Flyout = _menu;
        _actions.Width = _actions.Height = 22;
        if (_actions.Content is FontIcon more) more.FontSize = 10;
        _actions.VerticalAlignment = VerticalAlignment.Center;

        var resume = CrewButton("\uE768", "Resume", primary: true);
        resume.HorizontalAlignment = HorizontalAlignment.Center;
        resume.Click += (_, _) => Resume();
        _paused.Children.Add(new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uE769", FontSize = 28, Foreground = Theme.B(Theme.Current.Text3) },
                new TextBlock { Text = "Paused", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Foreground = Theme.B(Theme.Current.Text1), HorizontalAlignment = HorizontalAlignment.Center },
                _pausedText,
                Spaced(resume, 4),
            },
        });

        // The steps on top (until saved), with Undo, Cancel and Save at their right while editing; the page, and what
        // covers it, under them. The edit layer covers the steps too, so the fade does.
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(new Grid { Children = { _steps.Root, _editActions } });
        foreach (var layer in new FrameworkElement[] { _view, _builder, _chatPage, _overlay.Root, _editBar, _paused })
        {
            Grid.SetRow(layer, 1);
            _root.Children.Add(layer);
        }
        Grid.SetRow(_editBar, 0);
        Grid.SetRowSpan(_editBar, 2);
        if (!isNew) _host.Chat().Interrupted(id); // a build Crew was closed during: stopped

        if (isNew) Show(Mode.Builder);
        else if (info.Paused) Show(Mode.Paused);
        else
        {
            Show(Mode.Loading);
            _host.LoadLater(LoadAsync); // at once when its tab is picked (Shown)
            StartIdle(); // a restored tab nobody picks sleeps after a while
        }
    }

    /// <summary>Its tab was picked: a sleeping widget wakes (a paused one stays paused).</summary>
    public void Shown()
    {
        _shown = _opened = true;
        _idle?.Stop();
        if (_mode == Mode.Asleep) Wake();
        else if (_mode == Mode.Loading) _ = LoadAsync(); // still waiting its turn at Crew's start
    }

    /// <summary>Its tab was left: unseen for <see cref="SleepAfter"/>, it sleeps.</summary>
    public void Hidden()
    {
        _shown = false;
        _ = _view.LeaveFullScreenAsync();
        StartIdle();
    }

    private void StartIdle()
    {
        if (_idle is null)
        {
            _idle = _root.DispatcherQueue.CreateTimer();
            _idle.Interval = SleepAfter;
            _idle.IsRepeating = false;
            _idle.Tick += (_, _) => { if (!_shown && _mode == Mode.Saved) _ = SleepAsync(); };
        }
        _idle.Stop();
        _idle.Start();
    }

    /// <summary>Unseen for a while: its page closes like a pause, but not remembered; picking its tab wakes it.</summary>
    private async Task SleepAsync()
    {
        _opened = false;
        Show(Mode.Asleep);
        await StopViewAsync();
        Log.Write($"widget {Id}: asleep (unseen for {SleepAfter.TotalMinutes:0} minutes)");
    }

    private void Wake()
    {
        Show(Mode.Loading);
        _ = LoadAsync();
        Log.Write($"widget {Id}: awake");
    }

    private WidgetView NewView()
    {
        var view = new WidgetView(Id);
        view.Ready += () => { if (_mode == Mode.Loading && ReferenceEquals(view, _view)) Show(Mode.Saved); };
        return view;
    }

    /// <summary>
    /// Closes the page (its browser process ends: no CPU or memory) and remembers it, so it stays paused after Crew
    /// restarts. What the widget saved is kept. A fresh, unloaded view waits behind the Paused screen for Resume.
    /// </summary>
    private async Task PauseAsync()
    {
        if (_mode is not (Mode.Saved or Mode.Asleep)) return;
        _opened = false;
        var running = _mode == Mode.Saved; // asleep: its page is closed already
        _host.Store.SetPaused(Id, true);
        _host.DropKeptButtons(Id); // a paused widget's buttons leave Crew until it resumes
        Show(Mode.Paused);
        if (running) await StopViewAsync();
        Log.Write($"widget {Id}: paused");
    }

    /// <summary>Closes the page (its browser process ends); a fresh, unloaded view waits for the next load.</summary>
    private async Task StopViewAsync()
    {
        var old = _view;
        _view = NewView();
        Grid.SetRow(_view, 1);
        _root.Children[_root.Children.IndexOf(old)] = _view;
        _loaded = false;
        old.SetButtons([]); // its buttons on Crew's components go with it
        await old.ShutdownAsync(clearData: false);
    }

    private void Resume()
    {
        if (_mode != Mode.Paused) return;
        _opened = _shown;
        _host.Store.SetPaused(Id, false);
        Show(Mode.Loading);
        _ = LoadAsync();
        if (!_shown) StartIdle();
        Log.Write($"widget {Id}: resumed");
    }

    /// <summary>The tab's menu, built as it opens: the widget's own tab buttons (place "tab"), then Crew's actions.</summary>
    private void FillMenu()
    {
        _menu.Items.Clear();
        void Item(IconElement icon, string label, Action click) => _menu.Items.Add(MenuItem(label, icon, click));
        if (_mode == Mode.Paused)
        {
            Item(new FontIcon { Glyph = "\uE768" }, "Resume", Resume);
            _menu.Items.Add(new MenuFlyoutSeparator());
            Item(new FontIcon { Glyph = "\uE74D" }, "Uninstall", () => _ = UninstallAsync());
            return;
        }
        if (_mode == Mode.Asleep)
        {
            Item(new FontIcon { Glyph = "\uE769" }, "Pause", () => _ = PauseAsync());
            _menu.Items.Add(new MenuFlyoutSeparator());
            Item(new FontIcon { Glyph = "\uE74D" }, "Uninstall", () => _ = UninstallAsync());
            return;
        }
        if (_mode is not (Mode.Editing or Mode.Saved)) return;
        var own = WidgetHost.Instance.Buttons(ButtonPlaces.Tab, _view).ToList();
        foreach (var placed in own) Item(WidgetButtonRow.MenuIconOf(placed.Button), placed.Button.Label, () => placed.Click(new { }));
        if (own.Count > 0) _menu.Items.Add(new MenuFlyoutSeparator());
        Item(new FontIcon { Glyph = "\uE72C" }, "Refresh", _view.Reload);
        if (_mode == Mode.Saved) Item(new FontIcon { Glyph = "\uE769" }, "Pause", () => _ = PauseAsync());
        if (_mode == Mode.Editing) Item(new FontIcon { Glyph = "\uE74E" }, "Save", Save);
        else Item(new FontIcon { Glyph = "\uE70F" }, "Edit", () => Show(Mode.Editing));
        _menu.Items.Add(new MenuFlyoutSeparator());
        Item(new FontIcon { Glyph = "\uE74D" }, "Uninstall", () => _ = UninstallAsync());
    }

    /// <summary>
    /// Before its tab closes: while the agent is building, asks first, since closing throws its work away.
    /// True when the tab may close.
    /// </summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (_mode != Mode.Working || _root.XamlRoot is null) return true;
        return await ConfirmAsync(_root.XamlRoot, "Are you sure?", Saved ? "The agent is still working on this widget. Closing stops waiting for it and its changes aren't shown." : "The agent is still building this widget. Closing the tab throws it away.", "Close", "Keep building");
    }

    /// <summary>Stops the widget when its tab goes away without a save (or the window closes).</summary>
    public async Task CloseAsync(bool discard)
    {
        _closed = true;
        // An agent still at work is stopped first, so it doesn't write into a folder about to go.
        var round = _round;
        _round = null;
        if (round is not null)
        {
            round.Cancel();
            round.Dispose();
        }
        await _view.ShutdownAsync(clearData: discard);
        if (discard)
        {
            _host.DropKeptButtons(Id);
            _host.Store.Delete(Id);
        }
    }

    private async Task LoadAsync()
    {
        if (_loaded || _closed) return;
        _loaded = true;
        try { await _view.LoadAsync(); }
        catch (Exception ex)
        {
            Log.Write($"widget {Id}: load: {ex.Message}");
            _view.MarkReady();
        }
    }

    private void Show(Mode mode)
    {
        _mode = mode;
        var info = _host.Store.Get(Id);
        _builder.Visibility = mode == Mode.Builder ? Visibility.Visible : Visibility.Collapsed;
        // Loading a page shows the logo; an agent at work shows what it is doing (BuildAsync starts it).
        if (mode == Mode.Loading) _overlay.ShowLoading();
        else if (mode != Mode.Working) _overlay.Hide();
        // Plan, Build, Try it, Save: shown until the widget is saved (and while a saved one is edited).
        _steps.Root.Visibility = mode is Mode.Builder or Mode.Chat or Mode.Working or Mode.Editing ? Visibility.Visible : Visibility.Collapsed;
        _steps.Set(mode switch { Mode.Working => 1, Mode.Editing => 2, _ => 0 });
        _editBar.Visibility = mode == Mode.Editing ? Visibility.Visible : Visibility.Collapsed;
        // The conversation: full page with the bar under it (Chat), or in the card over the bar (Editing).
        var talking = mode is Mode.Chat or Mode.Working or Mode.Editing;
        _chatPage.Visibility = mode == Mode.Chat ? Visibility.Visible : Visibility.Collapsed;
        _editActions.Visibility = mode == Mode.Editing ? Visibility.Visible : Visibility.Collapsed;
        if (mode != Mode.Editing) CloseChat();
        Place(mode == Mode.Chat);
        if (talking) Refresh();
        _actions.Visibility = mode is Mode.Editing or Mode.Saved or Mode.Paused ? Visibility.Visible : Visibility.Collapsed;
        _paused.Visibility = mode == Mode.Paused ? Visibility.Visible : Visibility.Collapsed;
        if (mode == Mode.Paused) _pausedText.Text = $"{info.Name} isn't running, so it uses no CPU or memory. What it saved is kept.";
        _undo.Visibility = info.Round > Math.Max(1, info.SavedVersion ?? 1) ? Visibility.Visible : Visibility.Collapsed;
        if (mode is Mode.Editing or Mode.Chat) _bar.Focus();
        if (mode == Mode.Builder) _composer.Focus();
    }

    /// <summary>
    /// Puts the conversation and the bar on the chat page (<paramref name="chat"/>) or over the widget (the card, and
    /// the bar under it). Each is in one of its two hosts, asked by the host: an element's Parent comes back as another
    /// wrapper than the host's, so comparing them said "elsewhere" and added it twice, which WinUI refuses.
    /// </summary>
    private void Place(bool chat)
    {
        var (to, from) = chat ? (_chatHost, _cardHost) : (_cardHost, _chatHost);
        if (to.Child is null)
        {
            from.Child = null;
            to.Child = _conversation.Root;
        }
        var barOnChat = _chatBarHost.Child is not null;
        if (chat && !barOnChat)
        {
            _dock.Children.Remove(_bar.Root);
            _chatBarHost.Child = _bar.Root;
        }
        else if (!chat && barOnChat)
        {
            _chatBarHost.Child = null;
            _dock.Children.Add(_bar.Root);
        }
    }

    /// <summary>The box was clicked while editing: the conversation over it, the rest faded (once there is one).</summary>
    private void OpenChat()
    {
        if (_mode != Mode.Editing || _host.Store.Chat(Id).Count == 0 && !_asking) return;
        _card.Visibility = _fade.Visibility = Visibility.Visible;
    }

    /// <summary>A click on the faded part, or Esc: the conversation goes, the widget is in front again.</summary>
    private void CloseChat() => _card.Visibility = _fade.Visibility = Visibility.Collapsed;

    /// <summary>The conversation as kept, changed in place; Build follows it.</summary>
    private void Refresh()
    {
        var turns = _host.Store.Chat(Id);
        _conversation.Show(turns, _asking);
        UpdateBuild(turns);
    }

    /// <summary>Build can run with something said since the last build, or words in the box (they go with it).</summary>
    private void UpdateBuild() => UpdateBuild(_host.Store.Chat(Id));

    private void UpdateBuild(IReadOnlyList<ChatTurn> turns)
    {
        var toBuild = _bar.HasRequest || WidgetChat.HasUnbuilt(turns);
        _build.IsEnabled = _mode != Mode.Working && !_asking && toBuild;
        // One accent button: Build while there is something to build, else Save.
        if (_savePrimary == !toBuild) return;
        _savePrimary = !toBuild;
        Style(_save, _savePrimary ? ButtonKind.Contained : ButtonKind.Outlined);
    }

    /// <summary>
    /// The launcher's Plan: the box's request with its chips' context (a folder is given to the widget now) is the
    /// conversation's first message, and the tab becomes the chat.
    /// </summary>
    private Task PlanAsync()
    {
        if (_composer.Mode is { } kind) return ChangeCrewAsync(kind);
        if (_composer.Input.Text.Trim().Length == 0 && _composer.Files.Count == 0) return Task.CompletedTask;
        var request = _composer.Request(path => { var f = _host.Store.AddFolder(Id, path); _view.MapFolders(); return f; });
        _composer.Clear();
        Show(Mode.Chat);
        return AskAsync(request);
    }

    /// <summary>
    /// A message to the agent (Enter or Send): kept at once, then the agent's answer under it. It only talks: it can
    /// read the widget, never change it.
    /// </summary>
    /// <param name="fromBar">The text came from the bar's box, which empties once it is sent.</param>
    private async Task AskAsync(string text, bool fromBar = false)
    {
        if (text.Length == 0) return;
        if (_asking) { Toast(_root, "Claude is still answering."); return; }
        if (_mode == Mode.Working) { Toast(_root, "Wait for the build to finish."); return; }
        var chat = _host.Chat();
        if (fromBar) _bar.Clear();
        chat.Say(Id, text);
        _asking = true;
        Refresh();
        OpenChat();
        var writing = true;
        var ui = _root.DispatcherQueue;
        try
        {
            // While it is being tried, the agent sees the widget as the user does: a screenshot and its text.
            var screen = _mode == Mode.Editing && _loaded ? await _view.ScreenAsync() : null;
            await chat.AnswerAsync(Id, CancellationToken.None, screen,
                soFar => ui.TryEnqueue(() => { if (writing && !_closed) _conversation.Write(soFar); }));
        }
        catch (Exception ex) { Log.Write($"widget {Id}: answer: {ex.Message}"); }
        finally { writing = _asking = false; }
        if (_closed) return;
        Refresh();
    }

    /// <summary>
    /// Build: what is in the box joins the chat, a plan is made from the chat (shown in the conversation), and an
    /// agent round builds it. A good round shows the widget with the conversation beside it; a failed one goes back to
    /// where it was, the conversation saying why.
    /// </summary>
    private async Task BuildAsync()
    {
        if (_mode == Mode.Working || _asking) return;
        var chat = _host.Chat();
        var extra = _bar.Request();
        if (extra.Length > 0) { chat.Say(Id, extra); _bar.Clear(); }
        if (!WidgetChat.HasUnbuilt(_host.Store.Chat(Id))) return;

        _before = _mode is Mode.Chat or Mode.Editing ? _mode : Mode.Editing;
        _stopped = false;
        chat.BeginBuild(Id);
        Show(Mode.Working);
        _overlay.ShowWorking(Asked());
        var overlay = _overlay;
        var ui = _root.DispatcherQueue;
        RoundResult result;
        var round = new CancellationTokenSource();
        _round = round;
        var token = round.Token;
        try
        {
            var plan = await chat.PlanAsync(Id, token);
            token.ThrowIfCancellationRequested();
            chat.SetPlan(Id, plan);
            Refresh();
            var request = chat.BuildRequest(Id);
            var builder = _host.Builder();
            result = await Task.Run(() => builder.RunRoundAsync(Id, request, token, step => ui.TryEnqueue(() => overlay.Push(step))));
        }
        catch (OperationCanceledException) when (_stopped && !_closed)
        {
            chat.EndBuild(Id, null, WidgetChat.StoppedText);
            Show(_before);
            Toast(_root, "Stopped.");
            return;
        }
        catch (Exception ex) { result = new RoundResult(false, ex.Message); }
        finally
        {
            // CloseAsync took (and disposed) it if the tab closed meanwhile.
            if (ReferenceEquals(_round, round)) { _round = null; round.Dispose(); }
        }

        if (_closed) return;
        chat.EndBuild(Id, result.Ok ? result.Answer : null, result.Ok ? null : result.Error ?? "the agent couldn't build it");
        if (!result.Ok)
        {
            Notify($"{Name}: the agent stopped", result.Error ?? "It couldn't build the widget.");
            Show(_before);
            Toast(_root, "The agent stopped: " + (result.Error ?? "it couldn't build the widget"), error: true);
            return;
        }
        UpdateHeader();
        Notify($"{Name} is ready", _before == Mode.Chat ? "The agent finished building your widget." : "The agent finished your change.");
        _view.ExpectReady();
        if (_loaded) _view.Reload(); else await LoadAsync();
        Show(Mode.Editing);
    }

    /// <summary>The line under the agent's steps: the last thing the user asked.</summary>
    private string Asked()
    {
        var last = _host.Store.Chat(Id).LastOrDefault(t => t.IsUser);
        var (words, files) = AttachedFiles.Split(last?.Text ?? "");
        var line = words.Trim().Split('\n')[0].Trim();
        return line.Length > 0 ? line : files.Count > 0 ? "Building from the chat and the attached files" : "Building from the chat";
    }

    /// <summary>
    /// Self heal or Idea!: the change runs in its own tab (<see cref="AppChanges"/>), and this still-empty builder tab
    /// closes. One change runs at a time: with one still open, that one's tab comes up instead.
    /// </summary>
    private async Task ChangeCrewAsync(Crew.Core.AppChanges.AppChangeKind kind)
    {
        var change = AppChanges.New(kind, _composer.ChangeRequest(), out var started);
        if (!started)
        {
            Toast(_root, "Finish or drop the open one first.", error: true);
            App.OpenChange(change.Id);
            return;
        }
        _composer.Clear();
        App.OpenChange(change.Id);
        if (!Saved) await CancelAsync();
    }

    /// <summary>Stop over the agent's steps: the round is cancelled, which stops the agent; the page goes back to where it was.</summary>
    private void StopRound()
    {
        if (_round is not { } round) return;
        _stopped = true;
        _overlay.Stopping();
        round.Cancel();
    }

    private void Undo()
    {
        if (!_host.Store.Undo(Id)) return;
        UpdateHeader();
        _view.Reload();
        Show(Mode.Editing);
    }

    /// <summary>Cancel from the edit bar: asks first, since it throws the agent's work away.</summary>
    private async Task ConfirmCancelAsync()
    {
        if (!await ConfirmAsync(_root.XamlRoot, "Are you sure?", Saved ? "Your changes are discarded and the widget goes back to how it was when you last saved it." : "This widget isn't saved yet, so it is deleted.", "Discard", "Keep editing")) return;
        await CancelAsync();
    }

    private async Task CancelAsync()
    {
        if (!Saved)
        {
            await CloseAsync(discard: true);
            _removed(this);
            return;
        }
        _host.Store.Cancel(Id);
        UpdateHeader();
        _view.Reload();
        Show(Mode.Saved);
    }

    private void Save()
    {
        _host.Store.Save(Id);
        Show(Mode.Saved);
        _pinned(this);
    }

    /// <summary>
    /// Asks first (at <paramref name="at"/>, the gallery's Remove; else where its menu was opened: ⋯, the tab, the sidebar), then
    /// deletes the widget and what it saved, and closes its tab. True when it went.
    /// </summary>
    public async Task<bool> UninstallAsync(FrameworkElement? at = null)
    {
        var anchor = at ?? new[] { _menuAt, _actions }.FirstOrDefault(e => e is { IsLoaded: true, ActualWidth: > 0 });
        // The page itself fills the window: asked at its top corner, since under it there is no room (the question was cut off above it).
        Windows.Foundation.Point? where = anchor is null ? new Windows.Foundation.Point(16, 8) : null;
        if (!await InlineConfirm.AtAsync(anchor ?? _root, $"Uninstall {Name}?", "Uninstall", "The widget and everything it saved are deleted.", where: where)) return false;
        await CloseAsync(discard: true);
        _removed(this);
        return true;
    }

    /// <summary>Its files were replaced from the gallery: show the new name and load the new page.</summary>
    public void Reinstalled()
    {
        UpdateHeader();
        _view.Reload();
    }

    /// <summary>On screen, opened since it loaded, or being built or edited: a background update waits for the next start.</summary>
    public bool InUse => _shown || _opened || _mode is not (Mode.Saved or Mode.Loading or Mode.Asleep or Mode.Paused);

    /// <summary>A background update replaced its files. Not loaded (asleep, paused, waiting its turn): it reads them when it is.</summary>
    public void Updated()
    {
        UpdateHeader();
        if (_loaded) _view.Reload();
    }

    private void UpdateHeader()
    {
        var info = _host.Store.Get(Id);
        var color = WidgetColors.Of(Id, info.Color);
        if (info.Name == Name && info.Icon == Icon && color == Color) return;
        Name = info.Name;
        Icon = info.Icon;
        Color = color;
        HeaderChanged?.Invoke();
    }

    /// <summary>
    /// Tells the user an agent round ended, unless they are already looking at this tab with Crew in front:
    /// a build takes minutes, and they usually go do something else meanwhile.
    /// </summary>
    private void Notify(string title, string body)
    {
        if (_root.IsLoaded && Foreground.IsOurs()) return;
        Toasts.ShowWidget(title, body, Id);
    }

    /// <summary>Whether Crew's window is the one in front (also asked by the Fix tab).</summary>
    internal static partial class Foreground
    {
        public static bool IsOurs()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            return pid == (uint)Environment.ProcessId;
        }

        [System.Runtime.InteropServices.LibraryImport("user32.dll")]
        private static partial IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.LibraryImport("user32.dll")]
        private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    }

    private static FrameworkElement Spaced(FrameworkElement e, double top)
    {
        e.Margin = new Thickness(0, top, 0, 0);
        return e;
    }

    public void Post(string json) => _view.Post(json);

    /// <summary>Keyboard to the widget's page, unless the editor or builder is open.</summary>
    public void FocusPage()
    {
        if (_mode == Mode.Saved) _view.FocusPage();
    }
}
