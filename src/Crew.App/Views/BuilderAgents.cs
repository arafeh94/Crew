using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Settings;

namespace Crew.App.Views;

/// <summary>
/// The widget builder's agent (Settings' WidgetBuilder: "" for Relay's default route, a route name, or
/// "provider/model"), chosen the same way everywhere: Settings → Widget builder, and the ⌄ beside the widget
/// launcher's Build button. One searchable list: Relay default, Relay's routes on this PC (with their chain), then
/// every model under its provider, marked free, paid or local.
/// </summary>
internal static class BuilderAgents
{
    /// <summary>A new picker for the builder agent; fill it with <see cref="Choices"/>.</summary>
    public static SearchPicker Picker() => new("\uE943", "Search agents: route, provider or model") { Placeholder = "Relay default", GroupFilters = true };

    /// <summary>
    /// The ⌄ beside a builder button (the launcher's Plan, the widget bar's Build): opens the agent list with the saved
    /// choice marked, and remembers the pick as Settings → Widget builder; <paramref name="changed"/> runs after a pick.
    /// </summary>
    public static SearchPicker Arrow(Microsoft.UI.Xaml.Controls.Button arrow, Action? changed = null)
    {
        var picker = Picker();
        picker.Changed += tag =>
        {
            MergeDialog.Remember(s => s.WidgetBuilder = tag.Length > 0 ? tag : null);
            changed?.Invoke();
        };
        arrow.Click += async (_, _) =>
        {
            var host = AppHost.Instance;
            var saved = host.Settings.WidgetBuilder ?? "";
            var models = await ModelsAsync();
            picker.Set(Choices(models.Select(m => Model(m, host.Settings)), saved), saved);
            picker.OpenAt(arrow);
        };
        return picker;
    }

    /// <summary>One model as a choice: its model name under its provider, with free / paid / local on the right.</summary>
    public static SearchPicker.Choice Model(ModelChoice c, CrewSettings s) =>
        new(new ModelRef(c.Provider, c.Model).Id, c.IsAuto ? c.Label : c.Model ?? "", c.IsAuto ? null : c.Provider, c.IsAuto ? null : Kind(c, s));

    public static string Kind(ModelChoice c, CrewSettings s)
    {
        var local = s.LocalProviders.Contains(c.Provider!, StringComparer.OrdinalIgnoreCase);
        return (c.Decision ? "decision" : local ? "local" : c.Selectable ? "free" : "paid") + (c.Offline ? " · offline" : "");
    }

    /// <summary>
    /// Relay default, Relay's routes, then <paramref name="models"/>. The <paramref name="saved"/> pick shows even when
    /// it isn't listed (models not loaded yet, or Relay no longer has it).
    /// </summary>
    public static List<SearchPicker.Choice> Choices(IEnumerable<SearchPicker.Choice> models, string saved)
    {
        var list = new List<SearchPicker.Choice> { new("", "Relay default") };
        list.AddRange(RelayRoutes.Read(RelayRoutes.DefaultDir).Select(r => new SearchPicker.Choice(r.Name, r.Name, "Routes", string.Join(" → ", r.Chain))));
        list.AddRange(models.Where(m => m.Tag != "auto"));
        if (saved.Length > 0 && list.All(c => c.Tag != saved)) list.Insert(1, new SearchPicker.Choice(saved, Name(saved) ?? saved));
        return list;
    }

    /// <summary>What the Build button names: a route's name, a model's name without its provider; null for Relay default.</summary>
    public static string? Name(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting)) return null;
        var (route, _, model) = AgentTask.Target(setting);
        return route ?? model;
    }

    /// <summary>
    /// The agent named in full (the widget launcher's line under its title): "model · provider", a route's name, or
    /// "Relay default".
    /// </summary>
    public static string Label(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting)) return "Relay default";
        var (route, provider, model) = AgentTask.Target(setting);
        return route ?? (provider is null ? model ?? setting : $"{model} · {provider}");
    }

    private static Task<IReadOnlyList<ModelChoice>>? _models;

    /// <summary>
    /// Relay's models for the pickers, asked once while Crew runs, then again when a list of them is opened to pick from
    /// (<see cref="RefreshAsync"/>; Settings asks on its own). Empty when Relay can't be reached: the picker still offers
    /// Relay default and the routes.
    /// </summary>
    public static Task<IReadOnlyList<ModelChoice>> ModelsAsync() => _models ??= LoadAsync();

    private static async Task<IReadOnlyList<ModelChoice>> LoadAsync()
    {
        try { return await AskAsync(refresh: false); }
        catch (Exception ex)
        {
            Log.Write("builder agents: models: " + ex.Message);
            _models = null; // ask again next time
            return [];
        }
    }

    private static async Task<IReadOnlyList<ModelChoice>> AskAsync(bool refresh)
    {
        var host = AppHost.Instance;
        var list = await Task.Run(() => refresh ? host.Relay.RefreshModelsAsync(CancellationToken.None) : host.Relay.ModelsAsync(CancellationToken.None));
        return ModelCatalog.Build(list, host.Settings.LocalProviders);
    }

    private static Task<IReadOnlyList<ModelChoice>?>? _refreshing;

    /// <summary>
    /// The models as they are now, for every picker after it too: those of a tool installed meanwhile come, an uninstalled
    /// one's go. Null when Relay couldn't say: the list stays as it was.
    /// </summary>
    public static Task<IReadOnlyList<ModelChoice>?> RefreshAsync()
    {
        return _refreshing ??= Run();
        static async Task<IReadOnlyList<ModelChoice>?> Run()
        {
            await Task.Yield(); // so the field is set before it's cleared
            try
            {
                var now = await AskAsync(refresh: true);
                _models = Task.FromResult(now);
                return now;
            }
            catch (Exception ex)
            {
                Log.Write("builder agents: models again: " + ex.Message);
                return null;
            }
            finally { _refreshing = null; }
        }
    }
}
