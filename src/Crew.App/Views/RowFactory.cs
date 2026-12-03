using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// Builds a list row from its item only when an <see cref="ItemsRepeater"/> needs it on screen, so a long list
/// (the activity feed) costs only the rows you can see, also when its tab is shown again.
/// </summary>
internal sealed partial class RowFactory(Func<object, UIElement> build) : IElementFactory
{
    public UIElement GetElement(ElementFactoryGetArgs args) => build(args.Data);

    public void RecycleElement(ElementFactoryRecycleArgs args) { }
}
