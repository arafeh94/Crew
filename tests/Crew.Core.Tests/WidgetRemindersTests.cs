using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public class WidgetRemindersTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crew-reminders-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "widget-reminders.json");
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Fact]
    public void Set_keeps_it_and_setting_the_same_id_moves_it()
    {
        var r = new WidgetReminders(FilePath);
        r.Set("w1", "n1", T0.AddMinutes(10), "Call the vendor", "INSTRUCT-1011");
        r.Set("w1", "n1", T0.AddMinutes(30), "Call the vendor", null);
        var only = Assert.Single(r.List("w1"));
        Assert.Equal(T0.AddMinutes(30), only.At);
        Assert.Equal("", only.Text);
    }

    [Fact]
    public void Each_widget_has_its_own_ids()
    {
        var r = new WidgetReminders(FilePath);
        r.Set("w1", "a", T0, "one", null);
        r.Set("w2", "a", T0, "two", null);
        Assert.Equal("one", Assert.Single(r.List("w1")).Title);
        Assert.True(r.Remove("w2", "a"));
        Assert.False(r.Remove("w2", "a"));
        Assert.Single(r.List("w1"));
    }

    [Fact]
    public void Due_ones_are_taken_once_soonest_first_and_the_rest_wait()
    {
        var r = new WidgetReminders(FilePath);
        r.Set("w", "later", T0.AddHours(1), "later", null);
        r.Set("w", "b", T0.AddMinutes(-1), "b", null);
        r.Set("w", "a", T0.AddMinutes(-5), "a", null);
        Assert.Equal(["a", "b"], r.TakeDue(T0).Select(x => x.Id));
        Assert.Empty(r.TakeDue(T0));
        Assert.Equal("later", Assert.Single(r.List("w")).Id);
    }

    [Fact]
    public void They_survive_a_restart()
    {
        new WidgetReminders(FilePath).Set("w", "n", T0, "kept", "text");
        var again = Assert.Single(new WidgetReminders(FilePath).List("w"));
        Assert.Equal(("n", "kept", "text", T0), (again.Id, again.Title, again.Text, again.At));
    }

    [Fact]
    public void A_reminder_needs_an_id_and_a_title_and_long_text_is_cut()
    {
        var r = new WidgetReminders(FilePath);
        Assert.Throws<ArgumentException>(() => r.Set("w", " ", T0, "t", null));
        Assert.Throws<ArgumentException>(() => r.Set("w", "id", T0, "", null));
        Assert.Equal(400, r.Set("w", "id", T0, "t", new string('x', 1000)).Text.Length);
    }

    [Fact]
    public void A_broken_file_starts_empty()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{not json");
        Assert.Empty(new WidgetReminders(FilePath).List("w"));
    }

    [Fact]
    public void Reminders_are_a_bridge_api_and_documented()
    {
        foreach (var m in new[] { "remindersSet", "remindersRemove", "remindersList" }) Assert.Contains(m, Bridge.Methods);
        foreach (var s in new[] { "crew.reminders.set(", "crew.reminders.remove(", "crew.reminders.list(" }) Assert.Contains(s, WidgetPrompt.Reference());
        Assert.Contains("reminders: Object.freeze(", Bridge.Script);
    }
}
