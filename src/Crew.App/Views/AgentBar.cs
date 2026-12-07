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
    private readonly FrameworkElement _inputRow;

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
        Input = new TextBox { PlaceholderText = placeholder, AcceptsReturn = false, Width = 460 };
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
        _inputRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _attach, Input, _send } };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _inputRow } };
        foreach (var b in buttons) row.Children.Add(b);
        Root = new Border
        {
            Background = Theme.B(Theme.Current.Card),
            BorderBrush = Theme.B(Theme.Current.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8),
            MaxWidth = 820,
            Margin = new Thickness(12, 12, 12, 24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new StackPanel { Spacing = 6, Children = { row, Files.Root, Error } },
        };
        ActionControls.AcceptImageDrops(Root, files => Files.Add(files), ShowError, anyFile: true);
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
        if (placeholder is not null) Input.PlaceholderText = placeholder;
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
