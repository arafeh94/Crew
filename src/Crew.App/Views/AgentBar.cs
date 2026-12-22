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
/// The bar at the bottom of an agent's page (a widget being tried, a Self heal or Idea! change, Ask Claude): one
/// rounded box, the look of every box you ask an agent in (<see cref="ComposerKit"/>). In it, top to bottom: what the
/// agent works with, as chips (the page sets them: Ask Claude's branch, commit and file), attached files, the prompt
/// (as many lines as it takes: Enter sends, Shift+Enter starts a new line; pasted or dropped screenshots and files
/// attach), then a row with the paperclip, the page's own tools (Ask Claude's mode and model), the page's buttons for
/// that step (Build; Restart, Drop…) and the round Send (Stop while the agent works). The page makes its buttons once
/// and shows or hides them; the bar only lays them out.
/// </summary>
internal sealed class AgentBar
{
    /// <summary>A chip over the prompt: what the agent works with. <paramref name="Remove"/> null: it can't be taken off.</summary>
    public sealed record ContextItem(string Key, string Glyph, string Label, Action? Remove);

    private readonly Button _attach = IconButton("\uE723", "Attach files");
    private readonly Button _send = RoundButton("\uE74A", "Send");
    private readonly Button _stopButton = RoundButton("\uE71A", "Stop");
    private readonly StackPanel _tools = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly PullRequestsPage.WrapRow _context = new() { Spacing = 6, LineSpacing = 6, Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, Button> _contextChips = [];
    private readonly Dictionary<string, Action?> _removers = [];
    private readonly Border _drop;
    private Action? _stop;
    private bool _inputShown = true;

    /// <summary>The bar: the rounded box and the ring it takes while the prompt has focus (place this one).</summary>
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

    /// <summary>
    /// Compare, beside Send, on a page that handles it (Ask Claude): the request on several models at once. The page
    /// opens its list of models at the button it's given.
    /// </summary>
    public event Action<FrameworkElement>? Compare
    {
        add { _onCompare += value; ShowSend(); }
        remove { _onCompare -= value; ShowSend(); }
    }

    private Action<FrameworkElement>? _onCompare;

    private readonly Button _compare = IconButton("\uE8A9", "Compare models");
    private readonly Button _queue = CrewButton("", "Queue", primary: true);
    private readonly Button _now = CrewButton("", "Send now");
    private readonly StackPanel _sendHolder = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

    public AgentBar(string placeholder, params FrameworkElement[] buttons)
    {
        var p = Theme.Current;
        Input = ComposerKit.Prompt(placeholder, 14, 20, 1, 7);
        Input.MinWidth = 160;
        Error = new TextBlock
        {
            Foreground = Theme.B(p.Critical),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 0, 4, 0),
            Visibility = Visibility.Collapsed,
        };
        Files = new AttachedFiles(ShowError);
        Files.AcceptPaste(Input);
        _attach.Width = _attach.Height = 32;
        _attach.CornerRadius = new CornerRadius(16);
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

        // Send: accent once there's something to send. Stop: a soft accent while the agent works. Two buttons, each
        // painted once (a button's colours can't be set twice).
        Paint(_send, Theme.B(p.Accent), Theme.B(p.AccentHover), Theme.B(p.AccentPressed), Theme.B(p.OnAccent), Theme.B(p.OnAccent),
            Theme.B(p.Accent, 0), Theme.B(p.Accent, 0), bgDisabled: Theme.B(p.Card), fgDisabled: Theme.B(p.Text3));
        Paint(_stopButton, Theme.Soft(p.Accent), Theme.B(p.Accent, 0x55), Theme.B(p.Accent, 0x77), Theme.B(p.AccentText), Theme.B(p.AccentText),
            Theme.B(p.Accent, 0), Theme.B(p.Accent, 0));
        _send.Click += (_, _) => { if (HasRequest && !Working) Send?.Invoke(); };
        _stopButton.Click += (_, _) => _stop?.Invoke();
        _send.IsEnabled = false;
        _stopButton.Visibility = Visibility.Collapsed;
        _queue.Click += (_, _) => Queue?.Invoke();
        _now.Click += (_, _) => SendNow?.Invoke();
        _queue.Visibility = _now.Visibility = Visibility.Collapsed;
        _compare.Width = _compare.Height = 32;
        _compare.CornerRadius = new CornerRadius(16);
        _compare.Visibility = Visibility.Collapsed;
        _compare.Click += (_, _) => { if (HasRequest && !Working) _onCompare?.Invoke(_compare); };
        foreach (var b in new[] { _now, _queue, _compare, _send, _stopButton }) _sendHolder.Children.Add(b);
        Input.TextChanged += (_, _) => ShowSend();
        Files.Changed += ShowSend;

        foreach (var b in buttons) { b.VerticalAlignment = VerticalAlignment.Center; _buttons.Children.Add(b); }
        // The row under the prompt: the paperclip and the page's tools at the left; its buttons and Send at the right.
        var toolbar = new Grid { ColumnSpacing = 6 };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        foreach (var (e, column) in new (FrameworkElement, int)[] { (_attach, 0), (_tools, 1), (_buttons, 3), (_sendHolder, 4) })
        {
            e.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(e, column);
            toolbar.Children.Add(e);
        }
        _drop = DropZone();
        var content = new Grid { Children = { new StackPanel { Spacing = 8, Children = { _context, Files.Root, Input, toolbar, Error } }, _drop } };
        (Root, _) = ComposerKit.Frame(content, Input, p.Card2, 12, new Thickness(10, 10, 8, 8), 3);
        Root.MaxWidth = 820;
        Root.Margin = new Thickness(12, 12, 12, 24);
        Root.HorizontalAlignment = HorizontalAlignment.Stretch;
        Root.VerticalAlignment = VerticalAlignment.Bottom;
        AcceptDropsOn(Root);
    }

    /// <summary>A round icon button for Send and Stop, painted by the bar.</summary>
    private static Button RoundButton(string glyph, string name)
    {
        var b = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        return b;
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
            Background = Theme.B(p.Card2),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(-4),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = new Grid { Children = { outline, words } },
        };
    }

    /// <summary>
    /// What the agent works with, as accent chips over the prompt, in this order. Each is kept by its key and changed
    /// in place; a click on one that can be taken off (×) runs its Remove.
    /// </summary>
    public void SetContext(IReadOnlyList<ContextItem> items)
    {
        var keys = items.Select(i => i.Key).ToHashSet();
        foreach (var gone in _contextChips.Keys.Where(k => !keys.Contains(k)).ToList())
        {
            _context.Children.Remove(_contextChips[gone]);
            _contextChips.Remove(gone);
            _removers.Remove(gone);
        }
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var text = item.Remove is null ? item.Label : item.Label + "  ×";
            if (!_contextChips.TryGetValue(item.Key, out var chip))
            {
                var key = item.Key;
                chip = _contextChips[key] = ComposerKit.Chip(text, accent: true, glyph: item.Glyph, small: true);
                chip.Click += (_, _) => { if (_removers.GetValueOrDefault(key) is { } remove) remove(); };
            }
            else ComposerKit.SetChip(chip, item.Glyph, text);
            _removers[item.Key] = item.Remove;
            // One that can't be taken off is only a label: no hover, no click, no tab stop.
            chip.IsHitTestVisible = chip.IsTabStop = item.Remove is not null;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, item.Remove is null ? item.Label : "Take off " + item.Label);
            var at = _context.Children.IndexOf(chip);
            if (at == i) continue;
            if (at >= 0) _context.Children.RemoveAt(at);
            _context.Children.Insert(i, chip);
        }
        ShowContext();
    }

    private void ShowContext() =>
        _context.Visibility = _inputShown && _contextChips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// The agent works (<paramref name="stop"/> stops it): Send turns into Stop, and Enter sends nothing. Null when it's
    /// done: Send again.
    /// </summary>
    public void SetStop(Action? stop)
    {
        _stop = stop;
        ShowSend();
    }

    /// <summary>Send, or Stop while it works; Queue and Send now instead while it works and something is typed (a page that queues).</summary>
    private void ShowSend()
    {
        var queueing = Working && HasRequest && Queue is not null;
        _queue.Visibility = _now.Visibility = queueing ? Visibility.Visible : Visibility.Collapsed;
        _send.Visibility = !Working ? Visibility.Visible : Visibility.Collapsed;
        _compare.Visibility = !Working && _onCompare is not null ? Visibility.Visible : Visibility.Collapsed;
        _stopButton.Visibility = Working && !queueing ? Visibility.Visible : Visibility.Collapsed;
        _send.IsEnabled = _compare.IsEnabled = HasRequest;
    }

    /// <summary>A control of the page's own beside the paperclip (Ask Claude's mode and model).</summary>
    public void AddTool(FrameworkElement tool)
    {
        tool.VerticalAlignment = VerticalAlignment.Center;
        _tools.Children.Add(tool);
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

    /// <summary>Shows the box (with this hint) or hides it, for a step with nothing to ask (Installing, Done): the page's buttons alone, centred.</summary>
    public void ShowInput(string? placeholder)
    {
        _inputShown = placeholder is not null;
        var shown = _inputShown ? Visibility.Visible : Visibility.Collapsed;
        Input.Visibility = _attach.Visibility = _tools.Visibility = _sendHolder.Visibility = shown;
        ShowContext();
        Root.HorizontalAlignment = _inputShown ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        if (placeholder is not null) Input.PlaceholderText = placeholder;
    }

    public void Focus()
    {
        if (Input.Visibility == Visibility.Visible) Input.Focus(FocusState.Programmatic);
    }

    public void ShowError(string message)
    {
        Error.Text = message;
        Error.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
