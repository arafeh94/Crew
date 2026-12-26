using System.Globalization;
using System.Text.Json;

namespace Crew.Core.Teams;

/// <summary>A message the user saved: enough to list it and to open its chat again.</summary>
public sealed record SavedMessage(string ChatId, string MessageId, string From, string Text, DateTimeOffset At);

/// <summary>The words and times of the message menu (<c>ChatMessageMenu</c>).</summary>
public static class ChatMessages
{
    private const int QuoteChars = 300;

    /// <summary>A message as a quote in Markup: "&gt; **Layla**", then its words, cut when long.</summary>
    public static string Quote(string from, string text)
    {
        var words = text.Trim();
        if (words.Length > QuoteChars) words = words[..QuoteChars].TrimEnd() + "…";
        var lines = words.Split('\n').Select(l => "> " + l.TrimEnd('\r')).ToList();
        if (from.Length > 0) lines.Insert(0, $"> **{from}**");
        return string.Join("\n", lines);
    }

    /// <summary>A reply as it shows: the quote over its own words.</summary>
    public static string WithQuote(string quote, string text) => text.Trim().Length == 0 ? quote : quote + "\n\n" + text;

    /// <summary>The whole message as a quote for somewhere else (another chat, an issue): never cut.</summary>
    public static string Carried(ChatPost post) =>
        $"{post.FromName} in Teams:\n\n" + string.Join("\n", post.Text.Trim().Split('\n').Select(l => "> " + l.TrimEnd('\r')));

    /// <summary>The message's address in Teams (Copy link, Open in Teams).</summary>
    public static string Link(string chatId, string messageId) =>
        $"https://teams.microsoft.com/l/message/{Uri.EscapeDataString(chatId)}/{Uri.EscapeDataString(messageId)}?context={Uri.EscapeDataString("{\"contextType\":\"chat\"}")}";

    /// <summary>Remind me's times from now (local): soon ones, tomorrow at 9:00 and next Monday at 9:00.</summary>
    public static IReadOnlyList<(string Label, DateTimeOffset At)> Times(DateTimeOffset now)
    {
        DateTimeOffset Nine(int days)
        {
            var day = now.Date.AddDays(days).AddHours(9);
            return new DateTimeOffset(day, TimeZoneInfo.Local.GetUtcOffset(day));
        }
        var monday = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7;
        return
        [
            ("In 20 minutes", now.AddMinutes(20)),
            ("In 1 hour", now.AddHours(1)),
            ("In 3 hours", now.AddHours(3)),
            ("Tomorrow, 9:00", Nine(1)),
            ("Next week", Nine(monday == 0 ? 7 : monday)),
        ];
    }

    /// <summary>When a reminder fires, in words: "15:20", "tomorrow 09:00", "Mon 29 Dec 09:00".</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now) =>
        at.Date == now.Date ? at.ToString("HH:mm", CultureInfo.InvariantCulture)
        : at.Date == now.Date.AddDays(1) ? "tomorrow " + at.ToString("HH:mm", CultureInfo.InvariantCulture)
        : at.ToString("ddd d MMM HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>
/// The messages the user saved, newest saved first, in a file of Crew's own (Graph has no way into Teams' Saved).
/// Save and take away write it at once.
/// </summary>
public sealed class SavedMessages(string path)
{
    public const int Most = 200;
    private readonly object _gate = new();
    private List<SavedMessage>? _all;

    public IReadOnlyList<SavedMessage> All
    {
        get { lock (_gate) return [.. Load()]; }
    }

    public bool Has(string chatId, string messageId)
    {
        lock (_gate) return Load().Exists(m => m.ChatId == chatId && m.MessageId == messageId);
    }

    /// <summary>Saves the message, or takes it away when it's saved. Whether it's saved now.</summary>
    public bool Toggle(SavedMessage message)
    {
        lock (_gate)
        {
            var all = Load();
            var on = all.RemoveAll(m => m.ChatId == message.ChatId && m.MessageId == message.MessageId) == 0;
            if (on) all.Insert(0, message);
            if (all.Count > Most) all.RemoveRange(Most, all.Count - Most);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all));
            File.Move(tmp, path, overwrite: true);
            return on;
        }
    }

    private List<SavedMessage> Load()
    {
        if (_all is not null) return _all;
        try { _all = File.Exists(path) ? JsonSerializer.Deserialize<List<SavedMessage>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { _all = []; }
        return _all;
    }
}
