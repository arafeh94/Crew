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
/// A list row factory for rows filled again with other items (<see cref="FileTreeView{T}"/>): <paramref name="fill"/>
/// gives a row for an item coming on screen (a free one filled, or a new one), <paramref name="free"/> takes back one
/// gone off screen. The list keeps the elements it was given as its children, so a freed row is handed back to it.
/// </summary>
internal sealed partial class RecyclingRowFactory(Func<object, UIElement> fill, Action<UIElement> free) : IElementFactory
{
    public UIElement GetElement(ElementFactoryGetArgs args) => fill(args.Data);

    public void RecycleElement(ElementFactoryRecycleArgs args) => free(args.Element);
}

/// <summary>
/// A list's items changed in place, several at once (one change for a folder's hundreds of lines, not one each):
/// <see cref="FileTreeView{T}"/>'s lines. <see cref="Quietly"/> swaps an item for one that looks the same, untold.
/// </summary>
internal sealed class RowList : System.Collections.ObjectModel.ObservableCollection<object>
{
    /// <summary>Takes out <paramref name="count"/> items at <paramref name="at"/> and puts <paramref name="items"/> there.</summary>
    public void Replace(int at, int count, IEnumerable<object> items)
    {
        CheckReentrancy();
        var gone = new List<object>(count);
        for (var i = 0; i < count; i++) { gone.Add(Items[at]); Items.RemoveAt(at); }
        var come = items.ToList();
        for (var i = 0; i < come.Count; i++) Items.Insert(at + i, come[i]);
        if (count > 0) OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Remove, gone, at));
        if (come.Count > 0) OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Add, come, at));
        if (count != come.Count) OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
    }

    /// <summary>The item at <paramref name="at"/> is now <paramref name="item"/>, without telling the list.</summary>
    public void Quietly(int at, object item) => Items[at] = item;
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
