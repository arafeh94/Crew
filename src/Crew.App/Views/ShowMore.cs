using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Show more / Show less under long content that is folded (an issue's description, Home's deadlines past six, a long
/// question in Ask Claude): a text button with a chevron, down while folded and up while open. The one fold for long
/// content everywhere.
/// It shows only while the content is long, which the content's own layout says (<see cref="Long"/>: text cut, a
/// height past the fold), so it comes and goes as the width changes. Folding is the owner's (<see cref="Toggled"/>);
/// the state is this button's, so a redraw of the words around it doesn't fold them again.
/// </summary>
internal sealed class ShowMore
{
    private readonly FrameworkElement _content;
    private readonly string _more;

    /// <param name="content">What folds: brought back into view when it folds (the user had scrolled down it).</param>
    /// <param name="more">The label while folded ("Show all" for a description or a list).</param>
    public ShowMore(FrameworkElement content, string more = "Show more")
    {
        _content = content;
        _more = more;
        Button = CrewButton("\uE70D", more, text: true);
        Button.HorizontalAlignment = HorizontalAlignment.Left;
        Button.Visibility = Visibility.Collapsed;
        Button.Click += (_, _) =>
        {
            Open = !Open;
            Label();
            Toggled?.Invoke(Open);
            if (!Open) _content.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
        };
        Label();
    }

    public Button Button { get; }

    /// <summary>The content shows whole.</summary>
    public bool Open { get; private set; }

    /// <summary>Clicked: whether the content shows whole now.</summary>
    public event Action<bool>? Toggled;

    /// <summary>
    /// The content is longer than the fold: the button shows. Set it from the content's layout in both states, folded
    /// (it was cut) and open (it is taller than the fold); the state stays as it is.
    /// </summary>
    public bool Long
    {
        get => Button.Visibility == Visibility.Visible;
        set => Button.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Folds it again without a click (other content took its place: the calendar's next meeting).</summary>
    public void Fold()
    {
        if (!Open) return;
        Open = false;
        Label();
        Toggled?.Invoke(false);
    }

    private void Label()
    {
        var label = Open ? "Show less" : _more;
        Relabel(Button, Open ? "\uE70E" : "\uE70D", label);
        AutomationProperties.SetName(Button, label);
    }
}
