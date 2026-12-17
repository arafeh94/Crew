using Crew.App.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The bar floating at the bottom of an agent's page once a round is done (a widget being tried, a Self heal or
/// Idea! change, Ask Claude): a box to ask the agent for more, as many lines as it takes (Enter sends, Shift+Enter
/// starts a new line; pasted or dropped screenshots and files attach, shown as thumbnails), Send (Stop while the agent
/// works), and the page's buttons for that step (Undo, Cancel, Save; Restart; Fixed; Drop…). The page makes its
/// buttons once and shows or hides them; the bar only lays them out.
/// </summary>
internal sealed class AgentBar
{
    private readonly Button _attach = IconButton("\uE723", "Attach files");
    private readonly Button _send = IconButton("\uE724", "Send");
    private readonly Grid _inputRow, _row;
    private readonly FontIcon _sendIcon;
    private readonly Border _drop;
    private Action? _stop;

    public Border Root { get; }
    public TextBox Input { get; }
    public TextBlock Error { get; }
    public AttachedFiles Files { get; }
    /// <summary>Enter in the box, with text or files in it.</summary>
    public event Action? Send;

    /// <summary>Something to send: text in the box or a file attached.</summary>
    public bool HasRequest => Input.Text.Trim().Length > 0 || Files.Count > 0;

    /// <summary>Something open over the box that Enter is for (the suggestions popup): Enter doesn't send then.</summary>
    public Func<bool>? Holding { get; set; }

    /// <summary>The agent works: Send is Stop, and Enter sends nothing (or queues, for a page that handles <see cref="Queue"/>).</summary>
    public bool Working => _stop is not null;

    /// <summary>
    /// A page that queues (Ask Claude, design Q3): while the agent works and something is typed, Queue and Send now take
    /// Stop's place; Enter queues, Ctrl+Enter sends now. A page that doesn't handle it keeps Stop alone.
    /// </summary>
    public event Action? Queue;

    /// <summary>Send now (Ctrl+Enter) while the agent works: the page stops it and sends this at once.</summary>
    public event Action? SendNow;

    private readonly Button _queue = CrewButton("", "Queue", primary: true);
    private readonly Button _now = CrewButton("", "Send now");
    private readonly StackPanel _sendHolder = new() { Orientation = Orientation.Horizontal, Spacing = 6 };

    public AgentBar(string placeholder, params FrameworkElement[] buttons)
    {
        Input = new TextBox { PlaceholderText = placeholder, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinWidth = 160, MaxHeight = 170 };
        ScrollViewer.SetVerticalScrollBarVisibility(Input, ScrollBarVisibility.Auto);
        Error = new TextBlock
        {
            Foreground = Theme.B(Theme.Current.Critical),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        Files = new AttachedFiles(ShowError);
        Files.AcceptPaste(Input);
        _attach.Click += async (_, _) => await Files.PickAsync();
        // Enter sends, Shift+Enter is a new line. Before the box sees it (it would add the line), and not while the
        // suggestions popup has Enter for a pick.
        Input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || e.Handled || Holding?.Invoke() == true) return;
            if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            if (HasRequest && !Working) Send?.Invoke();
            else if (HasRequest && Queue is not null)
            {
                if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down)) SendNow?.Invoke();
                else Queue.Invoke();
            }
        };

        _sendIcon = (FontIcon)_send.Content;
        _send.Click += (_, _) =>
        {
            if (_stop is { } stop) stop();
            else if (HasRequest) Send?.Invoke();
        };
        _send.IsEnabled = false;
        _queue.Click += (_, _) => Queue?.Invoke();
        _now.Click += (_, _) => SendNow?.Invoke();
        _queue.Visibility = _now.Visibility = Visibility.Collapsed;
        _sendHolder.Children.Add(_now);
        _sendHolder.Children.Add(_queue);
        _sendHolder.Children.Add(_send);
        Input.TextChanged += (_, _) => ShowSend();
        Files.Changed += ShowSend;
        // The box takes the width the buttons leave (the bar is as wide as its place allows, up to 820), so the
        // buttons are never pushed off its edge: a fixed-width box pushed them out of a narrow tab.
        _inputRow = Columns(4, _attach, Input, _sendHolder);
        _inputRow.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
        _row = Columns(8, [_inputRow, .. buttons]);
        _row.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        Root = new Border
        {
            Background = Theme.B(Theme.Current.Card),
            BorderBrush = Theme.B(Theme.Current.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8),
            MaxWidth = 820,
            Margin = new Thickness(12, 12, 12, 24),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        _drop = DropZone();
        Root.Child = new Grid { Children = { new StackPanel { Spacing = 6, Children = { Files.Root, _row, Error } }, _drop } };
        AcceptDropsOn(Root);
    }

    /// <summary>
    /// Files dropped anywhere on <paramref name="area"/> attach here (the bar itself, or the whole panel it's in); while
    /// they're dragged over it, the bar says where they'll go.
    /// </summary>
    public void AcceptDropsOn(UIElement area)
    {
        ActionControls.AcceptImageDrops(area, files => { _drop.Visibility = Visibility.Collapsed; Files.Add(files); }, ShowError, anyFile: true);
        area.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems)) _drop.Visibility = Visibility.Visible;
        }), handledEventsToo: true);
        // A leave bubbles up from each child crossed: only one past the area's edge ends the drag here.
        area.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler((_, e) =>
        {
            if (area is not FrameworkElement f) return;
            var at = e.GetPosition(f);
            if (at.X <= 0 || at.Y <= 0 || at.X >= f.ActualWidth || at.Y >= f.ActualHeight) _drop.Visibility = Visibility.Collapsed;
        }), handledEventsToo: true);
        area.AddHandler(UIElement.DropEvent, new DragEventHandler((_, _) => _drop.Visibility = Visibility.Collapsed), handledEventsToo: true);
    }

    /// <summary>Over the bar while files are dragged: a dashed outline, and what a drop does.</summary>
    private static Border DropZone()
    {
        var p = Theme.Current;
        var outline = new Rectangle
        {
            Stroke = Theme.B(p.AccentText),
            StrokeThickness = 1.5,
            StrokeDashArray = [5, 4],
            RadiusX = 10,
            RadiusY = 10,
        };
        var words = new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uEB9F", FontSize = 20, Foreground = Theme.B(p.AccentText) },
                new TextBlock { Text = "Drop to attach", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Images and files", FontSize = 12, Foreground = Theme.B(p.Text2), HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
        return new Border
        {
            Background = Theme.B(p.Card),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(-4),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = new Grid { Children = { outline, words } },
        };
    }

    /// <summary>
    /// The agent works (<paramref name="stop"/> stops it): Send turns into Stop, and Enter sends nothing. Null when it's
    /// done: Send again.
    /// </summary>
    public void SetStop(Action? stop)
    {
        _stop = stop;
        _sendIcon.Glyph = stop is null ? "\uE724" : "\uE71A";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_send, stop is null ? "Send" : "Stop");
        ShowSend();
    }

    /// <summary>Send, or Stop while it works; Queue and Send now instead while it works and something is typed (a page that queues).</summary>
    private void ShowSend()
    {
        _send.IsEnabled = HasRequest || Working;
        var queueing = Working && HasRequest && Queue is not null;
        _queue.Visibility = _now.Visibility = queueing ? Visibility.Visible : Visibility.Collapsed;
        _send.Visibility = queueing ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// A control of the page's own beside the paperclip (Ask Claude's mode): the box takes the first line whole, and the
    /// buttons sit under it.
    /// </summary>
    public void AddTool(FrameworkElement tool)
    {
        _inputRow.ColumnDefinitions.Clear();
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            _inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        _inputRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _inputRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _inputRow.RowSpacing = 4;
        tool.VerticalAlignment = VerticalAlignment.Center;
        _inputRow.Children.Add(tool);
        Grid.SetColumn(Input, 0);
        Grid.SetColumnSpan(Input, 4);
        Grid.SetColumn(tool, 1);
        Grid.SetColumn(_sendHolder, 3);
        foreach (var item in new FrameworkElement[] { _attach, tool, _sendHolder }) Grid.SetRow(item, 1);
    }

    /// <summary>What to send the agent: the box's text, with the attached files saved and listed after it.</summary>
    public string Request() => AttachedFiles.ForAgent(Input.Text.Trim(), Files.Files);

    /// <summary>After a round that used the request: the box and the files empty.</summary>
    public void Clear()
    {
        Input.Text = "";
        Files.Clear();
        Error.Visibility = Visibility.Collapsed;
    }

    /// <summary>Shows the box (with this hint) or hides it, for a step with nothing to ask (Installing, Done).</summary>
    public void ShowInput(string? placeholder)
    {
        _inputRow.Visibility = placeholder is null ? Visibility.Collapsed : Visibility.Visible;
        // Buttons alone: the bar hugs them, centred.
        _row.ColumnDefinitions[0].Width = placeholder is null ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        Root.HorizontalAlignment = placeholder is null ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        if (placeholder is not null) Input.PlaceholderText = placeholder;
    }

    /// <summary>The elements side by side, each in its own column (sized to it), centred on the row's line.</summary>
    private static Grid Columns(double spacing, params FrameworkElement[] items)
    {
        var grid = new Grid { ColumnSpacing = spacing };
        foreach (var item in items)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(item, grid.Children.Count);
            item.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(item);
        }
        return grid;
    }

    public void Focus()
    {
        if (_inputRow.Visibility == Visibility.Visible) Input.Focus(FocusState.Programmatic);
    }

    public void ShowError(string message)
    {
        Error.Text = message;
        Error.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
