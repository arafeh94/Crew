namespace Crew.Core.Ai;

/// <param name="Decision">A decision function (a Relay decision provider such as Jeff), not a chat model.</param>
public record ModelChoice(string Label, string? Provider, string? Model, bool Selectable, bool Offline, string Group, bool Decision = false)
{
    public bool IsAuto => Provider is null;
}

public static class ModelCatalog
{
    public const string AutoLabel = "Auto (free → laptop Ollama)";

    public static IReadOnlyList<ModelChoice> Build(IReadOnlyList<RelayProviderModels> list, IReadOnlyList<string> localProviders)
    {
        var result = new List<ModelChoice> { new(AutoLabel, null, null, true, false, "") };
        var groups = list.Select(p =>
        {
            var local = localProviders.Contains(p.Provider, StringComparer.OrdinalIgnoreCase);
            var models = p.Models
                .OrderByDescending(m => m.Free).ThenBy(m => m.Model, StringComparer.OrdinalIgnoreCase)
                .Select(m => new ModelChoice(m.Model, p.Provider, m.Model, m.Free || local, p.Error != null, p.Provider, p.IsDecision))
                .ToList();
            return (p.Provider, Models: models);
        });
        foreach (var g in groups.OrderByDescending(g => g.Models.Any(m => m.Selectable)))
            result.AddRange(g.Models);
        return result;
    }

    /// <summary>The settings-side guard: never call a model that is neither free nor local.</summary>
    public static bool IsAllowed(string provider, string model, IReadOnlyList<RelayProviderModels> list, IReadOnlyList<string> localProviders) =>
        localProviders.Contains(provider, StringComparer.OrdinalIgnoreCase)
        || list.Any(p => p.Provider == provider && p.Models.Any(m => m.Model == model && m.Free));
}
