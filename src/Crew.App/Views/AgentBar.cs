using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The bar floating at the bottom of an agent's page once a round is done (a widget being tried, a Self heal or
/// Idea! change): a box to ask the agent for more (Enter sends; pasted or dropped screenshots and files attach), and
/// Send (or Enter) for it, and the page's buttons for that step (Undo, Cancel, Save; Restart; Fixed; Drop…). The page makes its buttons once and
/// shows or hides them; the bar only lays them out.
/// </summary>
internal sealed class AgentBar
{
    private readonly Button _attach = IconButton("\uE723", "Attach files");
    private readonly Button _send = IconButton("\uE724", "Send");
    private readonly Grid _inputRow, _row;

    public Border Root { get; }
    public TextBox Input { get; }
    public TextBlock Error { get; }
    public AttachedFiles Files { get; }
    /// <summary>Enter in the box, with text or files in it.</summary>
    public event Action? Send;

    /// <summary>Something to send: text in the box or a file attached.</summary>
    public bool HasRequest => Input.Text.Trim().Length > 0 || Files.Count > 0;

    public AgentBar(string placeholder, params FrameworkElement[] buttons)
    {
        Input = new TextBox { PlaceholderText = placeholder, AcceptsReturn = false, MinWidth = 160 };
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
        Input.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || !HasRequest) return;
            e.Handled = true;
            Send?.Invoke();
        };

        _send.Click += (_, _) => { if (HasRequest) Send?.Invoke(); };
        _send.IsEnabled = false;
        Input.TextChanged += (_, _) => _send.IsEnabled = HasRequest;
        Files.Changed += () => _send.IsEnabled = HasRequest;
        // The box takes the width the buttons leave (the bar is as wide as its place allows, up to 820), so the
        // buttons are never pushed off its edge: a fixed-width box pushed them out of a narrow tab.
        _inputRow = Columns(4, _attach, Input, _send);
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
            Child = new StackPanel { Spacing = 6, Children = { _row, Files.Root, Error } },
        };
        ActionControls.AcceptImageDrops(Root, files => Files.Add(files), ShowError, anyFile: true);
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
        Grid.SetColumn(_send, 3);
        foreach (var item in new[] { _attach, tool, _send }) Grid.SetRow(item, 1);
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
