using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A widget's tab. New: the builder (animation, input, hint). Each request is an agent round, with the animation
/// over the page while it runs. Editing: the widget full page with the input, Undo, Cancel (asks first) and Save
/// floating over it. The widget's own tab buttons, Refresh, Edit (Save while editing), Pin and Uninstall are one
/// menu on the tab: its ⋯ (<see cref="Actions"/>) and its right-click (<see cref="Menu"/>).
/// The widget runs from Crew's start, unless paused: Pause closes its page (no CPU or memory) and it stays closed,
/// across restarts, until Resume. A widget nobody has looked at for 10 minutes (its tab not picked) sleeps the same
/// way and wakes by itself when its tab is picked again; one paused by hand stays paused.
/// </summary>
public sealed partial class WidgetPage
{
    private enum Mode { Builder, Working, Editing, Saved, Loading, Paused, Asleep }

    private static readonly TimeSpan SleepAfter = TimeSpan.FromMinutes(10);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _idle;
    private bool _shown;

    private readonly WidgetHost _host = WidgetHost.Instance;
    private readonly Grid _root = new() { Background = Theme.B(Theme.Current.Page) };
    private WidgetView _view;
    private readonly Action<WidgetPage> _pinned, _removed;

    private readonly ScrollViewer _builder = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly WidgetComposer _composer;

    private readonly Grid _overlay;
    private readonly BuildingAnimation _overlayAnimation = new();
    private readonly AgentTimeline _timeline = new();

    // While editing: the widget faded behind, the edit input at the bottom centre.
    private readonly Grid _editBar = new() { Background = Theme.B(Theme.Current.Page, 0xB8) };
    private readonly TextBox _editInput = Input("Ask for a change");
    private readonly TextBlock _editError = ErrorText();
    private readonly Button _undo = CrewButton("\uE7A7", "Undo");
    private readonly Button _cancel = CrewButton("\uE711", "Cancel");
    private readonly Button _save = CrewButton("\uE74E", "Save", primary: true);
    private readonly Button _actions = IconButton("\uE712", "More");
    private readonly MenuFlyout _menu = new() { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };

    // Paused: what it means, and the way back.
    private readonly Grid _paused = new() { Background = Theme.B(Theme.Current.Page) };
    private readonly TextBlock _pausedText = new() { Foreground = Theme.B(Theme.Current.Text2), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 420 };

    private Mode _mode;
    private Mode _before;
    private bool _loaded;
    private bool _closed;
    private CancellationTokenSource? _round; // the agent round running, cancelled when the tab closes

    public UIElement Root => _root;
    /// <summary>The tab header's ⋯: opens <see cref="Menu"/>.</summary>
    public UIElement Actions => _actions;
    /// <summary>The widget's own tab buttons (crew.tabButtons), then Refresh, Edit/Save, Pin/Unpin and Uninstall.</summary>
    public MenuFlyout Menu => _menu;
    /// <summary>Whether its tab is pinned, and how to change that (set by the main window).</summary>
    public Func<bool>? IsPinned { get; set; }
    public Action<bool>? SetPinned { get; set; }
    public string Id { get; }
    public string Name { get; private set; }
    public string Icon { get; private set; }
    public bool Saved => _host.Store.Get(Id).SavedVersion is not null;
    public event Action? HeaderChanged;

    public WidgetPage(string id, bool isNew, Action<WidgetPage> pinned, Action<WidgetPage> removed)
    {
        Id = id;
        _pinned = pinned;
        _removed = removed;
        var info = _host.Store.Get(id);
        Name = info.Name;
        Icon = info.Icon;
        _view = NewView();

        // The builder: "What should your next widget do?" and its prompt, then the ready-made widgets. Installing one
        // from this still-empty tab closes it, since the widget opens in its own tab.
        _composer = new WidgetComposer(GalleryCards.Build(
            installed: id => { if (id != Id && _mode == Mode.Builder && !Saved) _ = CancelAsync(); },
            heading: "Or pick a ready-made one"));
        _composer.Submit += () => _ = BuildAsync();
        _builder.Content = _composer.Root;

        _overlay = new Grid { Background = Theme.B(Theme.Current.Page, 0xEE), Children = { _overlayAnimation, _timeline } };

        _editInput.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; _ = SendAsync(_editInput); } };
        _undo.Click += (_, _) => Undo();
        _cancel.Click += (_, _) => _ = ConfirmCancelAsync();
        _save.Click += (_, _) => Save();
        _menu.Opening += (_, _) => FillMenu();
        _actions.Flyout = _menu;
        var editPanel = new Border
        {
            Background = Theme.B(Theme.Current.Card),
            BorderBrush = Theme.B(Theme.Current.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8),
            MaxWidth = 760,
            Margin = new Thickness(12, 12, 12, 24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Sized(_editInput, 460), _undo, _cancel, _save } },
                    _editError,
                },
            },
        };
        _actions.Width = _actions.Height = 22;
        if (_actions.Content is FontIcon more) more.FontSize = 10;
        _actions.VerticalAlignment = VerticalAlignment.Center;
        _editBar.Children.Add(editPanel);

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

        _root.Children.Add(_view);
        _root.Children.Add(_builder);
        _root.Children.Add(_overlay);
        _root.Children.Add(_editBar);
        _root.Children.Add(_paused);

        if (isNew) Show(Mode.Builder);
        else if (info.Paused) Show(Mode.Paused);
        else
        {
            Show(Mode.Loading);
            _ = LoadAsync();
            StartIdle(); // a restored tab nobody picks sleeps after a while
        }
    }

    /// <summary>Its tab was picked: a sleeping widget wakes (a paused one stays paused).</summary>
    public void Shown()
    {
        _shown = true;
        _idle?.Stop();
        if (_mode == Mode.Asleep) Wake();
    }

    /// <summary>Its tab was left: unseen for <see cref="SleepAfter"/>, it sleeps.</summary>
    public void Hidden()
    {
        _shown = false;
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
        var running = _mode == Mode.Saved; // asleep: its page is closed already
        _host.Store.SetPaused(Id, true);
        Show(Mode.Paused);
        if (running) await StopViewAsync();
        Log.Write($"widget {Id}: paused");
    }

    /// <summary>Closes the page (its browser process ends); a fresh, unloaded view waits for the next load.</summary>
    private async Task StopViewAsync()
    {
        var old = _view;
        _view = NewView();
        _root.Children[_root.Children.IndexOf(old)] = _view;
        _loaded = false;
        old.SetButtons([]); // its buttons on Crew's components go with it
        await old.ShutdownAsync(clearData: false);
    }

    private void Resume()
    {
        if (_mode != Mode.Paused) return;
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
        void Item(IconElement icon, string label, Action click)
        {
            var item = new MenuFlyoutItem { Text = label, Icon = icon };
            item.Click += (_, _) => click();
            _menu.Items.Add(item);
        }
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
        foreach (var (view, button) in own) Item(WidgetButtonRow.MenuIconOf(button), button.Label, () => view.ClickButton(button, new { }));
        if (own.Count > 0) _menu.Items.Add(new MenuFlyoutSeparator());
        Item(new FontIcon { Glyph = "\uE72C" }, "Refresh", _view.Reload);
        if (_mode == Mode.Saved) Item(new FontIcon { Glyph = "\uE769" }, "Pause", () => _ = PauseAsync());
        if (_mode == Mode.Editing) Item(new FontIcon { Glyph = "\uE74E" }, "Save", Save);
        else Item(new FontIcon { Glyph = "\uE70F" }, "Edit", () => Show(Mode.Editing));
        if (Saved && IsPinned is { } pinned && SetPinned is { } set)
        {
            var on = pinned();
            Item(new FontIcon { Glyph = on ? "\uE77A" : "\uE718" }, on ? "Unpin" : "Pin", () => set(!on));
        }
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
        if (discard) _host.Store.Delete(Id);
    }

    private async Task LoadAsync()
    {
        if (_loaded) return;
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
        var busy = mode is Mode.Working or Mode.Loading;
        _overlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        // Loading a page shows the logo; an agent at work shows what it is doing.
        _overlayAnimation.Visibility = mode == Mode.Loading ? Visibility.Visible : Visibility.Collapsed;
        _timeline.Visibility = mode == Mode.Working ? Visibility.Visible : Visibility.Collapsed;
        if (mode == Mode.Loading) _overlayAnimation.Start(); else _overlayAnimation.Stop();
        if (mode != Mode.Working) _timeline.Stop();
        _editBar.Visibility = mode == Mode.Editing ? Visibility.Visible : Visibility.Collapsed;
        _actions.Visibility = mode is Mode.Editing or Mode.Saved or Mode.Paused ? Visibility.Visible : Visibility.Collapsed;
        _paused.Visibility = mode == Mode.Paused ? Visibility.Visible : Visibility.Collapsed;
        if (mode == Mode.Paused) _pausedText.Text = $"{info.Name} isn't running, so it uses no CPU or memory. What it saved is kept.";
        _undo.Visibility = info.Round > Math.Max(1, info.SavedVersion ?? 1) ? Visibility.Visible : Visibility.Collapsed;
        if (mode == Mode.Editing) _editInput.Focus(FocusState.Programmatic);
        if (mode == Mode.Builder) _composer.Focus();
    }

    /// <summary>The builder's Build it: the box's request with its chips' context (a folder is given to the widget now).</summary>
    private Task BuildAsync()
    {
        if (_composer.Mode is { } kind) return ChangeCrewAsync(kind);
        if (_mode == Mode.Working || _composer.Input.Text.Trim().Length == 0) return Task.CompletedTask;
        var request = _composer.Request(path => { var f = _host.Store.AddFolder(Id, path); _view.MapFolders(); return f; });
        return SendAsync(request, _composer.Clear);
    }

    /// <summary>
    /// Self heal or Idea!: the change runs in its own tab (<see cref="AppChanges"/>), and this still-empty builder tab
    /// closes. One change runs at a time: with one still open, that one's tab comes up instead.
    /// </summary>
    private async Task ChangeCrewAsync(Crew.Core.AppChanges.AppChangeKind kind)
    {
        if (AppChanges.Unavailable is { } why) { Toast(_root, why, error: true); return; }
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

    private Task SendAsync(TextBox input) => SendAsync(input.Text.Trim(), () => input.Text = "");

    private async Task SendAsync(string request, Action sent)
    {
        if (request.Length == 0 || _mode == Mode.Working) return;
        _before = _mode;
        _composer.Error.Visibility = _editError.Visibility = Visibility.Collapsed;
        Show(Mode.Working);
        _timeline.Start(request);
        var timeline = _timeline;
        var ui = _root.DispatcherQueue;
        RoundResult result;
        var round = new CancellationTokenSource();
        _round = round;
        var token = round.Token;
        try
        {
            var builder = _host.Builder();
            result = await Task.Run(() => builder.RunRoundAsync(Id, request, token, step => ui.TryEnqueue(() => timeline.Push(step))));
        }
        catch (Exception ex) { result = new RoundResult(false, ex.Message); }
        finally
        {
            // CloseAsync took (and disposed) it if the tab closed meanwhile.
            if (ReferenceEquals(_round, round)) { _round = null; round.Dispose(); }
        }

        if (_closed) return;
        if (!result.Ok)
        {
            Notify($"{Name}: the agent stopped", result.Error ?? "It couldn't build the widget.");
            Show(_before);
            var error = _before == Mode.Builder ? _composer.Error : _editError;
            error.Text = result.Error ?? "the agent couldn't build it";
            error.Visibility = Visibility.Visible;
            return;
        }
        sent();
        UpdateHeader();
        Notify($"{Name} is ready", _before == Mode.Builder ? "The agent finished building your widget." : "The agent finished your change.");
        _view.ExpectReady();
        if (_loaded) _view.Reload(); else await LoadAsync();
        Show(Mode.Editing);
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

    /// <summary>Asks first, then deletes the widget and what it saved, and closes its tab. True when it went.</summary>
    public async Task<bool> UninstallAsync(XamlRoot? ask = null)
    {
        if (!await ConfirmAsync(ask ?? _root.XamlRoot, $"Uninstall {Name}?", "The widget and everything it saved are deleted.", "Uninstall", "Keep")) return false;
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

    private void UpdateHeader()
    {
        var info = _host.Store.Get(Id);
        if (info.Name == Name && info.Icon == Icon) return;
        Name = info.Name;
        Icon = info.Icon;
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

    private static TextBox Input(string placeholder) => new() { PlaceholderText = placeholder, AcceptsReturn = false };

    private static TextBlock ErrorText() => new()
    {
        Foreground = Theme.B(Theme.Current.Critical),
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 520,
        HorizontalAlignment = HorizontalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };

    private static FrameworkElement Spaced(FrameworkElement e, double top)
    {
        e.Margin = new Thickness(0, top, 0, 0);
        return e;
    }

    private static FrameworkElement Sized(FrameworkElement e, double width)
    {
        e.Width = width;
        return e;
    }

    public void Post(string json) => _view.Post(json);

    /// <summary>Keyboard to the widget's page, unless the editor or builder is open.</summary>
    public void FocusPage()
    {
        if (_mode == Mode.Saved) _view.FocusPage();
    }
}
