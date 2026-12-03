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
/// floating over it. Edit (Save while editing) and Uninstall sit on the tab itself, at its end (<see cref="Actions"/>).
/// The widget runs from Crew's start.
/// </summary>
public sealed partial class WidgetPage
{
    private enum Mode { Builder, Working, Editing, Saved, Loading }

    private readonly WidgetHost _host = WidgetHost.Instance;
    private readonly Grid _root = new() { Background = Theme.B(Theme.Current.Page) };
    private readonly WidgetView _view;
    private readonly Action<WidgetPage> _pinned, _removed;

    private readonly Grid _builder = new();
    private readonly BuildingAnimation _builderAnimation = new();
    private readonly TextBox _builderInput = Input("Describe the widget you want");
    private readonly TextBlock _builderError = ErrorText();

    private readonly Grid _overlay;
    private readonly BuildingAnimation _overlayAnimation = new();
    private readonly AgentTimeline _timeline = new();

    // While editing: the widget faded behind, the edit input at the bottom centre.
    private readonly Grid _editBar = new() { Background = Theme.B(Theme.Current.Page, 0xB8) };
    private readonly TextBox _editInput = Input("Ask for a change");
    private readonly TextBlock _editError = ErrorText();
    private readonly Button _undo = CrewButton("", "Undo");
    private readonly Button _cancel = CrewButton("", "Cancel");
    private readonly Button _save = CrewButton("", "Save", primary: true);
    private readonly Button _editOrSave =IconButton("", "Edit");
    private readonly Button _uninstall = IconButton("", "Uninstall");
    private readonly Button _refresh = IconButton("", "Refresh");
    private readonly StackPanel _actions;
    private readonly StackPanel _widgetButtons = new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };

    private Mode _mode;
    private Mode _before;
    private bool _loaded;
    private bool _closed;

    public UIElement Root => _root;
    /// <summary>The widget's own buttons (crew.tabButtons), then Refresh, Edit/Save and Uninstall, for the tab header.</summary>
    public UIElement Actions => _actions;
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
        _view = new WidgetView(id);
        _view.Ready += () => { if (_mode == Mode.Loading) Show(Mode.Saved); };

        var hint = new TextBlock
        {
            Text = "Build any app widget with your agents",
            Foreground = Theme.B(Theme.Current.Text3),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _builderInput.Width = 520;
        _builderInput.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; _ = SendAsync(_builderInput); } };
        // The builder: describe a widget in the middle, or start from a ready-made one at the bottom.
        // Installing one from this still-empty tab closes it, since the widget opens in its own tab.
        _builder.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _builder.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _builder.Children.Add(new StackPanel
        {
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _builderAnimation, Spaced(_builderInput, 28), hint, _builderError },
        });
        var gallery = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 980,
            Margin = new Thickness(24, 0, 24, 24),
            Children =
            {
                Text("Or start from a ready-made widget", "BodyStrongTextBlockStyle"),
                GalleryCards.Build(installed: id => { if (id != Id && _mode == Mode.Builder && !Saved) _ = CancelAsync(); }),
            },
        };
        var galleryScroll = new ScrollViewer { Content = gallery, MaxHeight = 360, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(galleryScroll, 1);
        _builder.Children.Add(galleryScroll);

        _overlay = new Grid { Background = Theme.B(Theme.Current.Page, 0xEE), Children = { _overlayAnimation, _timeline } };

        _editInput.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; _ = SendAsync(_editInput); } };
        _undo.Click += (_, _) => Undo();
        _cancel.Click += (_, _) => _ = ConfirmCancelAsync();
        _save.Click += (_, _) => Save();
        _editOrSave.Click += (_, _) => { if (_mode == Mode.Editing) Save(); else Show(Mode.Editing); };
        _uninstall.Click += (_, _) => _ = UninstallAsync();
        _refresh.Click += (_, _) => _view.Reload();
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
        foreach (var b in new[] { _refresh, _editOrSave, _uninstall }) { b.Width = b.Height = 22; if (b.Content is FontIcon f) f.FontSize = 10; b.VerticalAlignment = VerticalAlignment.Center; }
        _actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _widgetButtons, _refresh, _editOrSave, _uninstall } };
        _view.TabButtonsChanged += ShowTabButtons;
        _editBar.Children.Add(editPanel);

        _root.Children.Add(_view);
        _root.Children.Add(_builder);
        _root.Children.Add(_overlay);
        _root.Children.Add(_editBar);

        if (isNew) Show(Mode.Builder);
        else
        {
            Show(Mode.Loading);
            _ = LoadAsync();
        }
    }

    /// <summary>Redraws the widget's own tab buttons; a click goes back to the page as the tabButton event.</summary>
    private void ShowTabButtons()
    {
        _widgetButtons.Children.Clear();
        foreach (var t in _view.TabButtons)
        {
            var b = IconButton(new FontIcon { Glyph = t.Icon, FontSize = 10 }, t.Label);
            b.Width = b.Height = 22;
            b.VerticalAlignment = VerticalAlignment.Center;
            var id = t.Id;
            b.Click += (_, _) => _view.ClickTabButton(id);
            _widgetButtons.Children.Add(b);
        }
    }

    /// <summary>
    /// Before its tab closes: while the agent is building, asks first, since closing throws its work away.
    /// True when the tab may close.
    /// </summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (_mode != Mode.Working || _root.XamlRoot is null) return true;
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            RequestedTheme = Theme.ElementTheme,
            Title = "Are you sure?",
            Content = Saved
                ? "The agent is still working on this widget. Closing stops waiting for it and its changes aren't shown."
                : "The agent is still building this widget. Closing the tab throws it away.",
            PrimaryButtonText = "Close",
            CloseButtonText = "Keep building",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Stops the widget when its tab goes away without a save (or the window closes).</summary>
    public async Task CloseAsync(bool discard)
    {
        _closed = true;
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
        if (mode == Mode.Builder) _builderAnimation.Start(); else _builderAnimation.Stop();
        var busy = mode is Mode.Working or Mode.Loading;
        _overlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        // Loading a page shows the logo; an agent at work shows what it is doing.
        _overlayAnimation.Visibility = mode == Mode.Loading ? Visibility.Visible : Visibility.Collapsed;
        _timeline.Visibility = mode == Mode.Working ? Visibility.Visible : Visibility.Collapsed;
        if (mode == Mode.Loading) _overlayAnimation.Start(); else _overlayAnimation.Stop();
        if (mode != Mode.Working) _timeline.Stop();
        _editBar.Visibility = mode == Mode.Editing ? Visibility.Visible : Visibility.Collapsed;
        _actions.Visibility = mode is Mode.Editing or Mode.Saved ? Visibility.Visible : Visibility.Collapsed;
        _undo.Visibility = info.Round > Math.Max(1, info.SavedVersion ?? 1) ? Visibility.Visible : Visibility.Collapsed;
        _editOrSave.Content = new FontIcon { Glyph = mode == Mode.Editing ? "" : "", FontSize = 10 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_editOrSave, mode == Mode.Editing ? "Save" : "Edit");
        if (mode == Mode.Editing) _editInput.Focus(FocusState.Programmatic);
        if (mode == Mode.Builder) _builderInput.Focus(FocusState.Programmatic);
    }

    private async Task SendAsync(TextBox input)
    {
        var request = input.Text.Trim();
        if (request.Length == 0 || _mode == Mode.Working) return;
        _before = _mode;
        _builderError.Visibility = _editError.Visibility = Visibility.Collapsed;
        Show(Mode.Working);
        _timeline.Start(request);
        var timeline = _timeline;
        var ui = _root.DispatcherQueue;
        RoundResult result;
        try
        {
            var builder = _host.Builder();
            result = await Task.Run(() => builder.RunRoundAsync(Id, request, CancellationToken.None, step => ui.TryEnqueue(() => timeline.Push(step))));
        }
        catch (Exception ex) { result = new RoundResult(false, ex.Message); }

        if (_closed) return;
        if (!result.Ok)
        {
            Notify($"{Name}: the agent stopped", result.Error ?? "It couldn't build the widget.");
            Show(_before);
            var error = _before == Mode.Builder ? _builderError : _editError;
            error.Text = result.Error ?? "the agent couldn't build it";
            error.Visibility = Visibility.Visible;
            return;
        }
        input.Text = "";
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
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            RequestedTheme = Theme.ElementTheme,
            Title = "Are you sure?",
            Content = Saved
                ? "Your changes are discarded and the widget goes back to how it was when you last saved it."
                : "This widget isn't saved yet, so it is deleted.",
            PrimaryButtonText = "Discard",
            CloseButtonText = "Keep editing",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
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

    private async Task UninstallAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            RequestedTheme = Theme.ElementTheme,
            Title = $"Uninstall {Name}?",
            Content = "The widget and everything it saved are deleted.",
            PrimaryButtonText = "Uninstall",
            CloseButtonText = "Keep",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await CloseAsync(discard: true);
        _removed(this);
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

    private static partial class Foreground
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
}
