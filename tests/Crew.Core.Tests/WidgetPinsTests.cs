using Crew.Core.Settings;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public class WidgetPinsTests
{
    [Fact]
    public void Without_a_setting_every_installed_widget_is_pinned_in_the_sidebars_order()
    {
        var pins = new WidgetPins(null, ["notes", "timer", "chat"]);
        Assert.Equal(["notes", "timer", "chat"], pins.Pinned);
        Assert.True(pins.IsPinned("timer"));
        Assert.True(pins.IsInstalled("chat"));
    }

    [Fact]
    public void A_saved_setting_keeps_its_order_and_drops_widgets_no_longer_installed()
    {
        var pins = new WidgetPins(["chat", "gone", "notes", "chat"], ["notes", "timer", "chat"]);
        Assert.Equal(["chat", "notes"], pins.Pinned);
        Assert.False(pins.IsPinned("timer")); // installed, unpinned: the launcher only
        Assert.True(pins.IsInstalled("timer"));
        Assert.False(pins.IsInstalled("gone"));
    }

    [Fact]
    public void An_empty_setting_means_nothing_is_pinned_not_no_setting()
    {
        var pins = new WidgetPins([], ["notes", "timer"]);
        Assert.Empty(pins.Pinned);
        Assert.True(pins.IsInstalled("notes"));
    }

    [Fact]
    public void A_new_install_is_pinned_last_but_an_update_or_resave_keeps_its_pin()
    {
        var pins = new WidgetPins(["notes"], ["notes", "timer"]);
        Assert.True(pins.Install("games"));
        Assert.Equal(["notes", "games"], pins.Pinned);

        Assert.False(pins.Install("timer")); // already installed and unpinned: stays in the launcher only
        Assert.False(pins.IsPinned("timer"));
        Assert.False(pins.Install("games"));
        Assert.Equal(["notes", "games"], pins.Pinned);
    }

    [Fact]
    public void Uninstall_drops_the_widget_from_pins_and_launcher()
    {
        var pins = new WidgetPins(null, ["notes", "timer"]);
        Assert.True(pins.Uninstall("notes"));
        Assert.Equal(["timer"], pins.Pinned);
        Assert.False(pins.IsInstalled("notes"));

        Assert.True(pins.Unpin("timer"));
        Assert.False(pins.Uninstall("timer")); // installed but unpinned: the pins don't change
        Assert.False(pins.IsInstalled("timer"));
        Assert.False(pins.Uninstall("never")); // a widget thrown away before its first save
    }

    [Fact]
    public void Pin_and_unpin_change_only_installed_widgets_once()
    {
        var pins = new WidgetPins([], ["notes", "timer"]);
        Assert.True(pins.Pin("timer"));
        Assert.False(pins.Pin("timer"));
        Assert.True(pins.Pin("notes"));
        Assert.Equal(["timer", "notes"], pins.Pinned);
        Assert.False(pins.Pin("unknown"));

        Assert.True(pins.Unpin("timer"));
        Assert.False(pins.Unpin("timer"));
        Assert.Equal(["notes"], pins.Pinned);
        Assert.True(pins.Pin("timer")); // pinned again: last
        Assert.Equal(["notes", "timer"], pins.Pinned);
    }

    [Fact]
    public void Order_follows_a_drag_and_keeps_pins_it_was_not_told_about()
    {
        var pins = new WidgetPins(null, ["a", "b", "c", "d"]);
        Assert.True(pins.Unpin("d"));
        Assert.True(pins.Order(["c", "d", "a"])); // d isn't pinned: ignored; b wasn't shown: after the others
        Assert.Equal(["c", "a", "b"], pins.Pinned);
        Assert.False(pins.Order(["c", "a", "b"]));
        Assert.False(pins.Order([]));
        Assert.Equal(["c", "a", "b"], pins.Pinned);
    }

    [Fact]
    public void ToSettings_is_a_copy_and_round_trips_through_settings()
    {
        var pins = new WidgetPins(null, ["a", "b"]);
        pins.Unpin("a");
        var s = new CrewSettings { PinnedWidgets = pins.ToSettings() };
        pins.Pin("a");
        Assert.Equal(["b"], s.PinnedWidgets);

        var path = Path.Combine(Path.GetTempPath(), $"crew-pins-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(path);
            store.Save(s);
            var again = new WidgetPins(store.Load().PinnedWidgets, ["a", "b"]);
            Assert.Equal(["b"], again.Pinned);
            Assert.Null(new SettingsStore(path + ".none").Load().PinnedWidgets); // never written: no setting
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Pins_stay_out_of_a_settings_export()
    {
        Assert.Contains(nameof(CrewSettings.PinnedWidgets), SettingsExport.Excluded);
    }
}
