using System.Text.Json;
using Crew.Core.Board;

namespace Crew.App.Services;

/// <summary>
/// The AI's icon for each status name (<see cref="StatusIcons"/>), asked once per name and kept in LocalState
/// (status-icons.json). After a poll, the projects' statuses without a pick yet are asked about in one go; a status
/// added in Jira later gets its pick the same way. A failed ask is tried again after the next poll.
/// </summary>
internal static class StatusIconStore
{
    private static readonly object Gate = new();
    private static Dictionary<string, string>? _picks; // status name → icon id
    private static int _running;

    private static string FilePath => Path.Combine(Paths.LocalState, "status-icons.json");

    /// <summary>The AI's pick for the status, or null before it has one.</summary>
    public static string? Pick(string name)
    {
        lock (Gate) return Load().TryGetValue(name.Trim(), out var id) ? id : null;
    }

    private static Dictionary<string, string> Load()
    {
        if (_picks is not null) return _picks;
        _picks = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) is { } saved)
                foreach (var (k, v) in saved) _picks[k] = v;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { Log.Write("status icons: couldn't read the saved picks: " + ex.Message); }
        return _picks;
    }

    /// <summary>Asks the AI about the statuses that have no pick yet (one ask); nothing when every status has one.</summary>
    public static async Task FillAsync(AppHost host)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            var statuses = await host.StatusesAsync(CancellationToken.None);
            List<string> names;
            lock (Gate)
            {
                var picks = Load();
                names = statuses.Select(s => s.Name.Trim()).Where(n => n.Length > 0 && !picks.ContainsKey(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            if (names.Count == 0) return;
            var (found, error) = await StatusIcons.PickAsync(host.Relay, names, host.Settings, CancellationToken.None, host.Health);
            if (found is null) { Log.Write($"status icons: couldn't pick for {names.Count} statuses: {error}"); return; }
            lock (Gate)
            {
                var picks = Load();
                foreach (var (name, id) in found) picks[name] = id;
                File.WriteAllText(FilePath, JsonSerializer.Serialize(picks, new JsonSerializerOptions { WriteIndented = true }));
            }
            Log.Write("status icons: " + string.Join(", ", found.Select(f => $"{f.Key} → {f.Value}")));
        }
        catch (Exception ex) { Log.Write("status icons: " + ex.Message); }
        finally { Interlocked.Exchange(ref _running, 0); }
    }
}
