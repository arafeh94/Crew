using System.Text.Json;
using Crew.Core.Ai;

namespace Crew.Core.Widgets;

public record RoundResult(bool Ok, string? Error);

/// <summary>
/// One agent round on a widget: the first builds it (run_task), later ones change it in the same agent session
/// (continue_task, or a fresh task when Relay lost it). A good round is kept as a copy; a failed one is undone.
/// </summary>
/// <param name="builderSetting">Settings → Widget builder: "provider/model", a route name, or null for Relay's default route.</param>
public sealed class WidgetBuilder(WidgetStore store, IRelayTasks relay, Func<string?> builderSetting)
{
    public const string NoIndex = "the agent didn't write index.html";
    private const int WaitSeconds = 60;

    public async Task<RoundResult> RunRoundAsync(string id, string request, CancellationToken ct)
    {
        await File.WriteAllTextAsync(Path.Combine(store.Dir(id), "WIDGET.md"), WidgetPrompt.Reference(), ct);
        var info = store.Get(id);
        try
        {
            var taskId = info.TaskId;
            if (taskId is null) taskId = await RunAsync(id, WidgetPrompt.First(request), ct);
            else
            {
                try { await relay.ContinueTaskAsync(taskId, WidgetPrompt.Edit(request), ct); }
                catch (RelayTaskException) { taskId = await RunAsync(id, WidgetPrompt.Fresh(request), ct); }
            }
            store.Put(store.Get(id) with { TaskId = taskId });

            RelayTaskResult result;
            do result = await relay.TaskResultAsync(taskId, WaitSeconds, ct);
            while (result.State is not ("done" or "failed" or "cancelled"));

            if (result.State != "done") return Fail(id, result.Error ?? "the agent stopped (" + result.State + ")");
            if (!File.Exists(Path.Combine(store.CurrentDir(id), "index.html"))) return Fail(id, NoIndex);
        }
        catch (RelayTaskException ex)
        {
            return Fail(id, ex.Message);
        }

        var (name, icon) = ReadMeta(store.CurrentDir(id));
        var now = store.Get(id);
        store.Put(now with { Name = name ?? now.Name, Icon = icon ?? now.Icon });
        store.Snapshot(id);
        return new RoundResult(true, null);
    }

    private Task<string> RunAsync(string id, string prompt, CancellationToken ct)
    {
        var (route, provider, model) = Target(builderSetting());
        return relay.RunTaskAsync(new RelayTaskRequest(prompt, store.CurrentDir(id), route, provider, model), ct);
    }

    private RoundResult Fail(string id, string error)
    {
        store.Rollback(id);
        return new RoundResult(false, error);
    }

    private static (string? Route, string? Provider, string? Model) Target(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting)) return (null, null, null);
        var slash = setting.IndexOf('/');
        return slash < 0 ? (setting, null, null) : (null, setting[..slash], setting[(slash + 1)..]);
    }

    private static (string? Name, string? Icon) ReadMeta(string dir)
    {
        var path = Path.Combine(dir, "meta.json");
        if (!File.Exists(path)) return (null, null);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            string? Str(string n) => doc.RootElement.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
            var name = Str("name");
            return (name is { Length: > 24 } ? name[..24] : name, Str("icon"));
        }
        catch (JsonException) { return (null, null); }
    }
}
