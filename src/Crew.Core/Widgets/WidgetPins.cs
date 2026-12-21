namespace Crew.Core.Widgets;

/// <summary>
/// Which installed widgets the sidebar shows (pinned), in the sidebar's order; the others open from the widget launcher
/// only. Kept in <see cref="Settings.CrewSettings.PinnedWidgets"/>.
/// <para>
/// No setting yet (Crew before the launcher): every installed widget is pinned, in the order given, as the sidebar
/// showed them. A widget installed later (the Marketplace, an unpacked pack, one built and saved the first time) is
/// pinned last, so it shows up as it always did; one already installed (an update, a re-save after an edit) keeps the
/// pin it has. An uninstalled widget leaves the pins.
/// </para>
/// </summary>
public sealed class WidgetPins
{
    private readonly List<string> _pinned;
    private readonly HashSet<string> _installed;

    /// <param name="saved">The saved pins, in order; null when the setting was never written.</param>
    /// <param name="installed">The installed (saved) widgets, in the order the sidebar showed them.</param>
    public WidgetPins(IReadOnlyList<string>? saved, IEnumerable<string> installed)
    {
        var all = installed.Distinct(StringComparer.Ordinal).ToList();
        _installed = new HashSet<string>(all, StringComparer.Ordinal);
        _pinned = saved is null ? all : saved.Distinct(StringComparer.Ordinal).Where(_installed.Contains).ToList();
    }

    /// <summary>The pinned widgets, in the sidebar's order.</summary>
    public IReadOnlyList<string> Pinned => _pinned;

    public bool IsPinned(string id) => _pinned.Contains(id, StringComparer.Ordinal);

    /// <summary>Installed (saved): it has a tile in the launcher.</summary>
    public bool IsInstalled(string id) => _installed.Contains(id);

    /// <summary>A widget just installed: pinned last. False (nothing changed) when it was installed already.</summary>
    public bool Install(string id)
    {
        if (!_installed.Add(id)) return false;
        _pinned.Add(id);
        return true;
    }

    /// <summary>A widget uninstalled: it leaves the launcher and the pins. True when the pins changed.</summary>
    public bool Uninstall(string id)
    {
        _installed.Remove(id);
        return _pinned.Remove(id);
    }

    /// <summary>Pins an installed widget, last. False when it was pinned already or isn't installed.</summary>
    public bool Pin(string id)
    {
        if (!_installed.Contains(id) || IsPinned(id)) return false;
        _pinned.Add(id);
        return true;
    }

    /// <summary>Unpins a widget: the launcher only. False when it wasn't pinned.</summary>
    public bool Unpin(string id) => _pinned.Remove(id);

    /// <summary>
    /// The pins in the order the sidebar shows them now (after a drag): the pinned ones listed come first in that order,
    /// any pinned one not listed after them as it was. Ids that aren't pinned are ignored. True when the order changed.
    /// </summary>
    public bool Order(IEnumerable<string> shown)
    {
        var first = shown.Where(IsPinned).Distinct(StringComparer.Ordinal).ToList();
        var next = first.Concat(_pinned.Where(id => !first.Contains(id, StringComparer.Ordinal))).ToList();
        if (next.SequenceEqual(_pinned, StringComparer.Ordinal)) return false;
        _pinned.Clear();
        _pinned.AddRange(next);
        return true;
    }

    /// <summary>What Settings keeps: the pinned ids, in order.</summary>
    public List<string> ToSettings() => [.. _pinned];
}
