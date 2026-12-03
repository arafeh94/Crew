using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// Builds a list row from its item only when an <see cref="ItemsRepeater"/> needs it on screen, so a long list
/// (the activity feed) costs only the rows you can see, also when its tab is shown again.
/// With <paramref name="release"/>, a row that scrolls away is taken out of the list, so scrolling a long list (a diff)
/// doesn't keep every row built so far.
/// </summary>
internal sealed partial class RowFactory(Func<object, UIElement> build, bool release = false) : IElementFactory
{
    public UIElement GetElement(ElementFactoryGetArgs args) => build(args.Data);

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        if (release && args.Parent is Panel panel) panel.Children.Remove(args.Element);
    }
}
