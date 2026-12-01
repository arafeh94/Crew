using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Changes;
using Crew.Core.Polling;
using Crew.Core.State;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>Board (left); new issue, action cards and activity feed (right).</summary>
public sealed class MainWindow : Window
{
    private const string Everyone = "";
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _members = new() { Spacing = 12 };
    private readonly StackPanel _feed = new() { Spacing = 4 };
    private readonly ComboBox _filter = new() { MinWidth = 180 };
    private readonly TextBlock _status = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly QuickIssuePanel _quick = new();
    private readonly ActionsPanel _actions = new();
    private readonly Button _refresh = IconButton("\uE72C", "Refresh now");
    private bool _allowClose;

    public MainWindow()
    {
        Setup(this, "Crew", 1180, 780);
        AppWindow.Closing += (w, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            w.Hide();
        };
        _actions.NewTaskFor = _quick.Prefill;
        _actions.RevealTask = RevealTask;
        Content = Tabs(Layout());
        if (Content is FrameworkElement root) root.RequestedTheme = Theme.ElementTheme;
        // Caption buttons (min/max/close) in the theme's colours.
        var tb = AppWindow.TitleBar;
        tb.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonForegroundColor = Theme.Parse(Theme.Current.Text2);
        tb.ButtonHoverBackgroundColor = Theme.Parse(Theme.Current.Card);
        tb.ButtonHoverForegroundColor = Theme.Parse(Theme.Current.Text1);
        tb.ButtonPressedBackgroundColor = Theme.Parse(Theme.Current.Card);
        tb.ButtonPressedForegroundColor = Theme.Parse(Theme.Current.Text1);
        tb.ButtonInactiveForegroundColor = Theme.Parse(Theme.Current.Text3);
        tb.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall; // as tall as the tab strip
        _host.Polled += OnPolled;
        Closed += (_, _) => _host.Polled -= OnPolled;
        Render();
    }

    public void BringToFront()
    {
        Render();
        WindowHelpers.BringToFront(this);
    }

    private readonly TabView _tabs = new()
    {
        IsAddTabButtonVisible = false,
        CanReorderTabs = true,
        TabWidthMode = TabViewWidthMode.Equal,
    };

    /// <summary>Tab title as an element: TabView auto-adds a hover hint for plain-string headers, which we don't want.</summary>
    private static TextBlock TabTitle(string text) => new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };

    /// <summary>Tab pages sit on the solid page colour so the selected tab joins its page.</summary>
    private static UIElement Page(UIElement content) => new Grid
    {
        Background = Brush("CrewPageBackground"),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        Children = { content },
    };
    private TabViewItem _home = null!;

    /// <summary>Explorer-style tabs in the title bar: the board is the fixed first tab; issues open as tabs.</summary>
    private UIElement Tabs(UIElement board)
    {
        _home = new TabViewItem
        {
            Header = TabTitle("Crew"),
            IsClosable = false,
            IconSource = new SymbolIconSource { Symbol = Symbol.Home },
            Content = Page(board),
        };
        _tabs.Background = Brush("CrewStripBackground");
        _tabs.TabItems.Add(_home);
        _tabs.SelectedItem = _home;
        // No shortcut hints ("Ctrl+F4") on tabs: they can get stuck on screen. The shortcuts still work.
        _tabs.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        _tabs.TabItemsChanged += (_, _) =>
        {
            foreach (var t in _tabs.TabItems.OfType<TabViewItem>()) t.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        };
        _home.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        _tabs.TabCloseRequested += (_, e) => _tabs.TabItems.Remove(e.Tab);

        // Empty space right of the tabs drags the window; keep clear of the caption buttons.
        var drag = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), MinWidth = 230 };
        drag.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        drag.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Widget mode sits in the title bar, just left of the minimize button.
        _widgetButton.Click += (_, _) => App.EnterWidgetMode();
        _widgetButton.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_widgetButton, 1);
        drag.Children.Add(_widgetButton);
        _widgetButton.LayoutUpdated += (_, _) => UpdateTitleBarButton();
        _tabs.TabStripFooter = drag;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(drag);
        // Solid page colour behind the tab content, so short pages don't show the window backdrop below them.
        return new Grid { Background = Brush("CrewPageBackground"), Children = { _tabs } };
    }

    private readonly Button _widgetButton = CaptionButton(EnterCompactIcon, "Widget mode (keep on top)");
    private Windows.Graphics.RectInt32 _passthrough;

    /// <summary>
    /// Keeps the widget button clear of the caption buttons and clickable: the title bar is a drag region,
    /// so its area is registered as pass-through for pointer input.
    /// </summary>
    private void UpdateTitleBarButton()
    {
        if (_widgetButton.XamlRoot is null || _widgetButton.ActualWidth == 0) return;
        var scale = _widgetButton.XamlRoot.RasterizationScale;
        // Flush against minimize, and exactly as tall as the caption buttons.
        var right = AppWindow.TitleBar.RightInset / scale;
        var height = AppWindow.TitleBar.Height / scale;
        if (Math.Abs(_widgetButton.Margin.Right - right) > 0.5 || (height > 0 && Math.Abs(_widgetButton.Height - height) > 0.5))
        {
            _widgetButton.Margin = new Thickness(0, 0, right, 0);
            if (height > 0) _widgetButton.Height = height;
            return; // layout runs again with the new size
        }
        var b = _widgetButton.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, _widgetButton.ActualWidth, _widgetButton.ActualHeight));
        var rect = new Windows.Graphics.RectInt32((int)(b.X * scale), (int)(b.Y * scale), (int)(b.Width * scale), (int)(b.Height * scale));
        if (rect.Equals(_passthrough)) return;
        _passthrough = rect;
        Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
            .SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, [rect]);
    }

    private TabViewItem? _settingsTab;
    private TabViewItem? _notificationsTab;
    private readonly InfoBadge _badge = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 2, 2, 0),
        IsHitTestVisible = false,
        Background = Theme.B(Theme.Current.Critical),
    };

    private void UpdateBadge()
    {
        var n = _host.Notifications().Count;
        _badge.Value = n;
        _badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Opens the Notifications tab (model errors) or switches to it.</summary>
    public void OpenNotificationsTab()
    {
        if (_notificationsTab is null || !_tabs.TabItems.Contains(_notificationsTab))
        {
            _notificationsTab = new TabViewItem
            {
                Header = TabTitle("Notifications"),
                IconSource = new SymbolIconSource { Symbol = Symbol.Important },
                Content = Page(new NotificationsPage().Root),
            };
            _tabs.TabItems.Add(_notificationsTab);
        }
        _tabs.SelectedItem = _notificationsTab;
    }

    /// <summary>Opens Settings in a tab (or switches to it). Save/Cancel close the tab.</summary>
    public void OpenSettingsTab()
    {
        if (_settingsTab is null || !_tabs.TabItems.Contains(_settingsTab))
        {
            // Show the tab at once with a skeleton; build the (large) form on the next UI turn.
            // TabView shows a tab's content as it was when selected, so swap the child of a fixed holder.
            var holder = new Grid { Background = Brush("CrewPageBackground"), Children = { SkeletonForm() } };
            var item = new TabViewItem
            {
                Header = TabTitle("Settings"),
                IconSource = new SymbolIconSource { Symbol = Symbol.Setting },
                Content = holder,
            };
            _settingsTab = item;
            _tabs.TabItems.Add(item);
            _tabs.SelectedItem = item;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var page = new SettingsPage();
                page.CloseRequested += () =>
                {
                    _tabs.TabItems.Remove(item);
                    _tabs.SelectedItem = _home;
                    Render();
                };
                holder.Children.Clear();
                holder.Children.Add(page.Root);
                Log.Write($"timing: settings form built in {sw.ElapsedMilliseconds} ms");
            });
            return;
        }
        _tabs.SelectedItem = _settingsTab;
    }

    /// <summary>Opens the issue in a tab, or switches to it if it is already open.</summary>
    /// <param name="select">False = open in the background (middle click); the AI analysis starts either way.</param>
    public void OpenIssueTab(string issueKey, bool select = true)
    {
        var key = issueKey.ToUpperInvariant();
        var existing = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => t.Tag as string == key);
        if (existing is null)
        {
            var page = new IssuePage(key, () => _tabs.SelectedItem = _home);
            existing = new TabViewItem
            {
                Header = TabTitle(key),
                Tag = key,
                IconSource = new SymbolIconSource { Symbol = Symbol.Document },
                Content = Page(page.Root),
            };
            var item = existing;
            page.TitleChanged += summary =>
            {
                item.Header = TabTitle(summary.Length > 26 ? $"{key} · {summary[..25].TrimEnd()}…" : $"{key} · {summary}");
            };
            _tabs.TabItems.Add(existing);
        }
        if (select) _tabs.SelectedItem = existing;
    }

    public void CloseForQuit()
    {
        _allowClose = true;
        Close();
    }

    private void OnPolled(PollResult _) => App.RunOnUi(Render);

    private UIElement Layout()
    {
        var settings = IconButton("\uE713", "Settings");
        var bell = IconButton("\uEA8F", "Notifications");
        bell.Click += (_, _) => OpenNotificationsTab();
        var bellHolder = new Grid { Children = { bell, _badge } };
        _host.NotificationsChanged += () => App.RunOnUi(UpdateBadge);
        UpdateBadge();
        settings.Click += (_, _) => App.ShowSettings();
        _refresh.Click += async (_, _) =>
        {
            _refresh.IsEnabled = false;
            try { await App.RefreshNowAsync(); }
            finally { _refresh.IsEnabled = true; Render(); }
        };
        _filter.SelectionChanged += (_, _) => RenderFeed();

        var header = new Grid { Padding = new Thickness(24, 16, 24, 8), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = Text("Crew", "TitleTextBlockStyle");
        var statusBox = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _status } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { bellHolder, _refresh, settings } };
        Grid.SetColumn(statusBox, 1);
        Grid.SetColumn(buttons, 2);
        header.Children.Add(title);
        header.Children.Add(statusBox);
        header.Children.Add(buttons);

        var left = _boardScroll = new ScrollViewer { Content = _members, Padding = new Thickness(24, 8, 12, 24) };


        var feedHeader = new Grid { ColumnSpacing = 8 };
        feedHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        feedHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        feedHeader.Children.Add(Text("Activity", "SubtitleTextBlockStyle"));
        Grid.SetColumn(_filter, 1);
        feedHeader.Children.Add(_filter);

        var right = new ScrollViewer
        {
            Padding = new Thickness(12, 8, 24, 24),
            Content = new StackPanel { Spacing = 16, Children = { _quick.Root, _actions.Root, feedHeader, _feed } },
        };

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        body.Children.Add(left);
        body.Children.Add(right);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        root.Children.Add(header);
        root.Children.Add(body);
        return root;
    }

    private void Render()
    {
        RenderStatus();
        RenderBoard();
        RenderFilter();
        RenderFeed();
    }

    private void RenderStatus()
    {
        var last = _host.Last;
        if (!_host.IsConfigured) { _status.Text = "Not connected to Jira — open Settings"; return; }
        if (last is null) { _status.Text = "Waiting for the first poll…"; return; }
        _status.Text = last.Ok ? $"Last poll {last.At.ToLocalTime():HH:mm:ss}" : $"Last poll failed at {last.At.ToLocalTime():HH:mm}: {last.Error}";
        _status.Foreground = Brush(last.Ok ? "TextFillColorSecondaryBrush" : "SystemFillColorCautionBrush");
    }

    /// <summary>Board rows by issue key, rebuilt on every render.</summary>
    private readonly Dictionary<string, FrameworkElement> _taskViews = new(StringComparer.OrdinalIgnoreCase);

    private ScrollViewer _boardScroll = null!;

    /// <summary>Scrolls the board to the issue and flashes it; opens the issue tab if it isn't on the board.</summary>
    public void RevealTask(string issueKey)
    {
        if (!_taskViews.TryGetValue(issueKey, out var view))
        {
            Log.Write($"reveal {issueKey}: not on the board, opening its tab");
            OpenIssueTab(issueKey);
            return;
        }
        _tabs.SelectedItem = _home;
        if (view.IsLoaded && view.ActualHeight > 0)
        {
            Log.Write($"reveal {issueKey}: flash");
            ScrollTo(view);
            Flash(issueKey, view);
            return;
        }

        // The home tab was hidden: wait until the row is laid out again.
        Log.Write($"reveal {issueKey}: waiting for the board to lay out");
        void Ready(object? _, object __)
        {
            if (view.ActualHeight == 0) return;
            view.LayoutUpdated -= Ready;
            ScrollTo(view);
            Flash(issueKey, view);
        }
        view.LayoutUpdated += Ready;
    }

    /// <summary>Scrolls so the row sits about a third of the way down the board.</summary>
    private void ScrollTo(FrameworkElement view)
    {
        var y = view.TransformToVisual(_members).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        var target = Math.Max(0, y - _boardScroll.ViewportHeight * 0.3);
        _boardScroll.ChangeView(null, target, null, disableAnimation: false);
    }

    // The flash in progress. Each board row has its own highlight layer (TaskView). Its opacity is animated on the
    // compositor thread, so the fade stays smooth while the UI thread scrolls or re-renders the board.
    private const double FlashIn = 0.25, FlashHold = 1.0, FlashTotal = 3.0;
    private string? _flashKey;
    private Border? _flashLayer;
    private DateTime _flashStarted;
    private int _flashRun; // which animation is current; a stopped one's Completed must not touch a newer one

    private static Microsoft.UI.Composition.Visual VisualOf(UIElement e) =>
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(e);

    private void EndFlash()
    {
        _flashRun++;
        if (_flashLayer is not null)
        {
            var v = VisualOf(_flashLayer);
            v.StopAnimation("Opacity");
            v.Opacity = 0;
        }
        _flashKey = null;
        _flashLayer = null;
    }

    /// <summary>A soft accent glow behind the row: quick to appear, then a slow fade back to normal.</summary>
    private void Flash(string issueKey, FrameworkElement view)
    {
        if (!_flashLayers.TryGetValue(issueKey, out var layer)) return;
        EndFlash(); // a new click replaces a flash still running
        var v = VisualOf(layer);
        var c = v.Compositor;
        var anim = c.CreateScalarKeyFrameAnimation();
        anim.Duration = TimeSpan.FromSeconds(FlashTotal);
        anim.InsertKeyFrame(0f, 0f);
        anim.InsertKeyFrame((float)(FlashIn / FlashTotal), 1f, EaseOut(c));
        anim.InsertKeyFrame((float)(FlashHold / FlashTotal), 1f); // hold while the scroll lands
        anim.InsertKeyFrame(1f, 0f, EaseInOut(c));
        Run(issueKey, layer, anim, DateTime.UtcNow);
    }

    private void Run(string issueKey, Border layer, Microsoft.UI.Composition.ScalarKeyFrameAnimation anim, DateTime started)
    {
        var v = VisualOf(layer);
        var run = ++_flashRun;
        var batch = v.Compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
        v.StartAnimation("Opacity", anim);
        batch.End();
        batch.Completed += (_, _) =>
        {
            if (run != _flashRun) return;
            v.Opacity = 0;
            _flashKey = null;
            _flashLayer = null;
        };
        _flashKey = issueKey;
        _flashLayer = layer;
        _flashStarted = started;
    }

    private static Microsoft.UI.Composition.CompositionEasingFunction EaseOut(Microsoft.UI.Composition.Compositor c) =>
        c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.25f, 0.1f), new System.Numerics.Vector2(0.25f, 1f));

    private static Microsoft.UI.Composition.CompositionEasingFunction EaseInOut(Microsoft.UI.Composition.Compositor c) =>
        c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.37f, 0f), new System.Numerics.Vector2(0.63f, 1f));

    /// <summary>After a re-render, the new row for the same issue picks up the glow and finishes the fade.</summary>
    private void CarryFlash()
    {
        if (_flashKey is not { } key || _flashLayer is null) return;
        var elapsed = (DateTime.UtcNow - _flashStarted).TotalSeconds;
        _flashLayer = null; // the old row is gone
        _flashRun++;
        if (elapsed >= FlashTotal || !_flashLayers.TryGetValue(key, out var layer)) { _flashKey = null; return; }

        var c = VisualOf(layer).Compositor;
        var anim = c.CreateScalarKeyFrameAnimation();
        var remaining = FlashTotal - elapsed;
        anim.Duration = TimeSpan.FromSeconds(remaining);
        if (elapsed < FlashHold)
        {
            anim.InsertKeyFrame(0f, 1f);
            anim.InsertKeyFrame((float)((FlashHold - elapsed) / remaining), 1f);
        }
        else
        {
            // Roughly where the fade was: ease-in-out is near linear in the middle.
            anim.InsertKeyFrame(0f, (float)(1 - (elapsed - FlashHold) / (FlashTotal - FlashHold)));
        }
        anim.InsertKeyFrame(1f, 0f, EaseInOut(c));
        Run(key, layer, anim, _flashStarted);
    }

    /// <summary>Highlight layers by issue key, rebuilt on every render.</summary>
    private readonly Dictionary<string, Border> _flashLayers = new(StringComparer.OrdinalIgnoreCase);

    private void RenderBoard()
    {
        _members.Children.Clear();
        _taskViews.Clear();
        _flashLayers.Clear();
        var s = _host.Settings;
        if (s.Team.Count == 0)
        {
            _members.Children.Add(Card(Text("No team yet. Open Settings → Team → Load team from Jira.")));
            return;
        }
        foreach (var row in BoardView.Build(_host.State.LoadBoard(), s, DateTimeOffset.UtcNow))
        {
            var panel = new StackPanel { Spacing = 6 };
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = Text(row.Member.DisplayName, "BodyStrongTextBlockStyle");
            name.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(name);
            panel.Children.Add(head);
            if (row.Tasks.Count == 0)
            {
                panel.Children.Add(Text("Nothing in progress", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
                var first = row.Member.DisplayName.Split(' ', '.', '_')[0];
                var member = row.Member;
                var picker = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
                var give = new HyperlinkButton
                {
                    Padding = new Thickness(0),
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children = { new FontIcon { Glyph = "\uE710", FontSize = 12 }, new TextBlock { Text = $"Give {first} a task" } },
                    },
                };
                // The picker stays hidden until asked for; click again to close it.
                give.Click += (_, _) => picker.Content = picker.Content is null
                    ? ActionControls.Build(
                        new ActionSpec(Crew.Core.Issues.SupportedActions.AssignWork, $"Give {first} a task", null, null, null, null),
                        null, member, msg => { _status.Text = msg; picker.Content = null; }, _quick.Prefill, primary: true)
                    : null;
                panel.Children.Add(give);
                panel.Children.Add(picker);
            }
            foreach (var t in row.Tasks) panel.Children.Add(TaskView(t));
            _members.Children.Add(Card(panel));
        }
        CarryFlash();
    }

    private UIElement TaskView(TaskRow t)
    {
        var line1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var (glyph, brush) = PriorityGlyph(t.Priority);
        if (glyph != null)
            line1.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12, Foreground = Brush(brush), VerticalAlignment = VerticalAlignment.Center });
        line1.Children.Add(new TextBlock { Text = t.Key, FontWeight = FontWeights.SemiBold });
        line1.Children.Add(new TextBlock { Text = t.Summary, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 460 });

        var meta = new List<string> { t.Status, BoardView.FormatDuration(t.InStatus) + " in status" };
        if (t.SubtasksTotal > 0) meta.Add($"subtasks {t.SubtasksDone}/{t.SubtasksTotal}");
        var line2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line2.Children.Add(Text(string.Join(" · ", meta), "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
        if (t.Stale)
            line2.Children.Add(new Border
            {
                Background = Brush("SystemFillColorCautionBackgroundBrush"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 0, 6, 1),
                Child = Text("stale", "CaptionTextBlockStyle", "SystemFillColorCautionBrush"),
            });

        var link = new HyperlinkButton
        {
            Padding = new Thickness(6, 4, 6, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Foreground = Brush("TextFillColorPrimaryBrush"),
            Content = new StackPanel { Spacing = 2, Children = { line1, line2 } },
        };
        link.Click += (_, _) => OpenIssueTab(t.Key);
        // Middle click: open in a background tab (the AI starts working on it right away).
        link.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (!e.GetCurrentPoint(link).Properties.IsMiddleButtonPressed) return;
            OpenIssueTab(t.Key, select: false);
            e.Handled = true;
        }), handledEventsToo: true);
        // Highlight layer behind the row, invisible until RevealTask flashes it.
        var accent = Theme.Parse(Theme.Current.Accent);
        var layer = new Border
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb((byte)(Theme.Current.Dark ? 0x40 : 0x30), accent.R, accent.G, accent.B)),
            CornerRadius = new CornerRadius(4),
            IsHitTestVisible = false,
        };
        VisualOf(layer).Opacity = 0; // shown only by Flash, on the compositor
        var row = new Grid { Children = { layer, link } };
        _taskViews[t.Key] = row;
        _flashLayers[t.Key] = layer;
        return row;
    }

    private static (string? Glyph, string Brush) PriorityGlyph(string? p) => p?.ToLowerInvariant() switch
    {
        "highest" or "blocker" or "critical" => ("", "SystemFillColorCriticalBrush"), // up
        "high" or "major" => ("", "SystemFillColorCautionBrush"),
        "low" or "minor" => ("", "SystemFillColorAttentionBrush"), // down
        "lowest" or "trivial" => ("", "TextFillColorTertiaryBrush"),
        "medium" => ("", "TextFillColorSecondaryBrush"), // dash
        _ => (null, ""),
    };

    private void RenderFilter()
    {
        var selected = (_filter.SelectedItem as ComboBoxItem)?.Tag as string ?? Everyone;
        _filter.Items.Clear();
        _filter.Items.Add(new ComboBoxItem { Content = "Everyone", Tag = Everyone });
        foreach (var m in _host.Settings.Team)
            _filter.Items.Add(new ComboBoxItem { Content = m.DisplayName, Tag = m.AccountId });
        _filter.SelectedItem = _filter.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == selected) ?? _filter.Items[0];
    }

    private void RenderFeed()
    {
        _feed.Children.Clear();
        var who = (_filter.SelectedItem as ComboBoxItem)?.Tag as string ?? Everyone;
        var now = DateTimeOffset.UtcNow;
        var events = _host.State.RecentEvents(StateStore.FeedLimit)
            .Where(e => who == Everyone || e.Member.AccountId == who || e.Kind == EventKind.Notice)
            .ToList();
        if (events.Count == 0)
        {
            _feed.Children.Add(Text("No activity yet.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            return;
        }
        foreach (var e in events)
        {
            var (title, body) = EventText.For(e);
            var item = new StackPanel { Spacing = 2, Padding = new Thickness(0, 6, 0, 6) };
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(Text(title, "BodyStrongTextBlockStyle"));
            var ago = Text(BoardView.Ago(e.At, now), "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
            Grid.SetColumn(ago, 1);
            top.Children.Add(ago);
            item.Children.Add(top);
            item.Children.Add(Text(e.ByMe ? body + " · you" : body, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
            if (e.Kind != EventKind.Notice)
            {
                var url = _host.Settings.IssueUrl(e.IssueKey);
                _feed.Children.Add(new HyperlinkButton
                {
                    NavigateUri = new Uri(url),
                    Padding = new Thickness(6, 0, 6, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Foreground = Brush("TextFillColorPrimaryBrush"),
                    Content = item,
                });
            }
            else _feed.Children.Add(item);
        }
    }
}
