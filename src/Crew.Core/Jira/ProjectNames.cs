using System.Collections.Concurrent;
using System.Text.Json;

namespace Crew.Core.Jira;

/// <summary>A Jira project ("space"): its key and its name.</summary>
public record JiraProject(string Key, string Name);

/// <summary>
/// Jira project names by key, read once each (GET /rest/api/3/project/{key}) and kept while Crew runs. A lookup that
/// fails gives the key as the name and is tried again next time.
/// </summary>
/// <param name="jira">The current Jira client (a new one comes after the login changes in Settings).</param>
public sealed class ProjectNames(Func<IJiraClient> jira)
{
    private readonly ConcurrentDictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The projects in the order of <paramref name="keys"/>, looked up together.</summary>
    public async Task<IReadOnlyList<JiraProject>> ForAsync(IReadOnlyList<string> keys, CancellationToken ct)
    {
        var names = await Task.WhenAll(keys.Select(k => NameAsync(k, ct)));
        return keys.Select((k, i) => new JiraProject(k, names[i])).ToList();
    }

    private async Task<string> NameAsync(string key, CancellationToken ct)
    {
        if (_names.TryGetValue(key, out var known)) return known;
        try
        {
            var (status, body) = await jira().RawAsync("GET", "/rest/api/3/project/" + Uri.EscapeDataString(key), null, ct);
            if (status is >= 200 and < 300)
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("name", out var n)
                    && n.ValueKind == JsonValueKind.String && n.GetString() is { Length: > 0 } name)
                    return _names[key] = name;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { }
        return key;
    }
}
