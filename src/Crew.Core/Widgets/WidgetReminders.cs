using System.Text.Json;

namespace Crew.Core.Widgets;

/// <summary>
/// A widget's reminder: Crew shows <see cref="Title"/> and <see cref="Text"/> as a notification at <see cref="At"/>.
/// From <see cref="Until"/> on it's too late to show; with <see cref="Stay"/> it stays on screen until dismissed.
/// </summary>
public sealed record WidgetReminder(string Widget, string Id, DateTimeOffset At, string Title, string Text, DateTimeOffset? Until = null, bool Stay = false);

/// <summary>
/// crew.reminders: notifications widgets ask Crew to show at a time. Crew keeps them (reminders.json beside the widgets),
/// so they fire while the widget's page sleeps and after a restart; one missed while Crew was closed fires when it starts,
/// unless its Until has passed.
/// Each widget has its own ids; setting an id again moves that reminder.
/// </summary>
public sealed class WidgetReminders(string path)
{
    /// <summary>At most this many reminders per widget.</summary>
    public const int MaxPerWidget = 500;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _lock = new();
    private List<WidgetReminder>? _all;

    private List<WidgetReminder> All()
    {
        if (_all is not null) return _all;
        try { _all = File.Exists(path) ? JsonSerializer.Deserialize<List<WidgetReminder>>(File.ReadAllText(path), Json) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or JsonException) { _all = []; }
        return _all;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_all, Json));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Adds the reminder, or moves the widget's reminder with that id. Throws on a missing id or title, or an until not after its time.</summary>
    public WidgetReminder Set(string widget, string id, DateTimeOffset at, string title, string? text, DateTimeOffset? until = null, bool stay = false)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("a reminder needs an id");
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("a reminder needs a title");
        if (until <= at) throw new ArgumentException("a reminder's until is after its at");
        var r = new WidgetReminder(widget, id.Trim(), at, Cut(title.Trim(), 120), Cut((text ?? "").Trim(), 400), until, stay);
        lock (_lock)
        {
            var all = All();
            all.RemoveAll(x => x.Widget == widget && x.Id == r.Id);
            if (all.Count(x => x.Widget == widget) >= MaxPerWidget) throw new InvalidOperationException($"at most {MaxPerWidget} reminders per widget");
            all.Add(r);
            Save();
        }
        return r;
    }

    /// <summary>Takes the reminder away. False: there was none.</summary>
    public bool Remove(string widget, string id)
    {
        lock (_lock)
        {
            if (All().RemoveAll(x => x.Widget == widget && x.Id == id) == 0) return false;
            Save();
            return true;
        }
    }

    /// <summary>The widget's reminders still to come, soonest first.</summary>
    public IReadOnlyList<WidgetReminder> List(string widget)
    {
        lock (_lock) return [.. All().Where(x => x.Widget == widget).OrderBy(x => x.At)];
    }

    /// <summary>Every widget's reminders whose time has come: taken out, soonest first, to be shown once. Those past their Until are only taken out.</summary>
    public IReadOnlyList<WidgetReminder> TakeDue(DateTimeOffset now)
    {
        lock (_lock)
        {
            var due = All().Where(x => x.At <= now).OrderBy(x => x.At).ToList();
            if (due.Count == 0) return [];
            All().RemoveAll(x => x.At <= now);
            Save();
            return [.. due.Where(x => x.Until is not { } until || until > now)];
        }
    }

    /// <summary>An uninstalled widget's reminders go with it.</summary>
    public void Forget(string widget)
    {
        lock (_lock)
        {
            if (All().RemoveAll(x => x.Widget == widget) > 0) Save();
        }
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
