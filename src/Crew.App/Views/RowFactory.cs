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

/// <summary>
/// A list row factory for rows that are built once and kept by their page (by the item's id). An
/// <see cref="ItemsRepeater"/> never lets go of an element it was given, so it gets light holders, which are used again;
/// the kept row goes into one while it's on screen and out of it after. Showing a list again costs no building.
/// </summary>
internal sealed partial class KeptRowFactory(Func<object, UIElement> row) : IElementFactory
{
    private readonly Stack<Border> _free = new();

    public UIElement GetElement(ElementFactoryGetArgs args)
    {
        var kept = row(args.Data);
        // Still in the holder of the list it was in a moment ago: an element can be in one place only.
        if (kept is FrameworkElement { Parent: Border old }) old.Child = null;
        var holder = _free.Count > 0 ? _free.Pop() : new Border();
        holder.Child = kept;
        return holder;
    }

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        if (args.Element is not Border holder) return;
        holder.Child = null;
        _free.Push(holder);
    }
}
