using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.App.Services;

/// <summary>
/// This user's status menus (<see cref="CrewSettings.StatusMenus"/>): saved at once on each change, without Settings'
/// Save (the Inbox rules work the same way), and the project's workflow read from Jira at most once a day.
/// </summary>
internal static class StatusMenuStore
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, DateTimeOffset> Refused = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Changes the live settings and writes the status menus and status icons to disk.</summary>
    public static void Change(Action<CrewSettings> change)
    {
        var host = AppHost.Instance;
        lock (Gate)
        {
            change(host.Settings);
            var onDisk = host.SettingsStore.Load();
            onDisk.StatusMenus = host.Settings.StatusMenus;
            onDisk.StatusIconPicks = host.Settings.StatusIconPicks;
            onDisk.StatusSections = host.Settings.StatusSections;
            host.SettingsStore.Save(onDisk);
        }
        Changed?.Invoke();
    }

    /// <summary>A status menu was changed and saved.</summary>
    public static event Action? Changed;

    /// <summary>Remembers the moves Jira listed for a status (for Settings' list when there's no workflow copy).</summary>
    public static void See(string key, string status, IReadOnlyList<Transition> moves)
    {
        var project = StatusMenus.ProjectOf(key);
        if (moves.Count == 0 || AppHost.Instance.Settings.For(project)?.Seen.Any(p => p.Key.Equals(status, StringComparison.OrdinalIgnoreCase) && p.Value.SequenceEqual(moves)) == true) return;
        try { Change(s => s.See(project, status, moves)); }
        catch (Exception ex) { Log.Write($"status menu: couldn't save the moves seen from {status}: {ex.Message}"); }
    }

    /// <summary>
    /// The project's workflow: the copy in settings when it's under a day old (unless <paramref name="force"/>), else
    /// read from Jira and kept. Reading it needs a Jira admin: for anyone else the old copy (or null) comes back, with
    /// only a line in the log.
    /// </summary>
    public static async Task<ProjectWorkflow?> WorkflowAsync(string project, bool force, CancellationToken ct)
    {
        var host = AppHost.Instance;
        var had = host.Settings.For(project)?.Workflow;
        // A copy from an older Crew (a work type's old workflow, statuses not named as Jira shows them): read it again.
        if (!force && had is not null && had.Version >= ProjectWorkflow.CurrentVersion && DateTimeOffset.UtcNow - had.ReadAt < TimeSpan.FromDays(1)) return had;
        lock (Gate)
        {
            // Refused (not a Jira admin) or failed: try again tomorrow, not at every Settings open.
            if (!force && Refused.TryGetValue(project, out var at) && DateTimeOffset.UtcNow - at < TimeSpan.FromDays(1)) return had;
            Refused[project] = DateTimeOffset.UtcNow;
        }
        try
        {
            var (status, body) = await host.Jira.RawAsync("GET", "/rest/api/3/project/" + Uri.EscapeDataString(project), null, ct);
            if (status != 200) { Log.Write($"status menu: {project}: project read answered {status}"); return had; }
            string? id;
            using (var p = System.Text.Json.JsonDocument.Parse(body))
                id = p.RootElement.TryGetProperty("id", out var i) ? i.GetString() : null;
            if (id is null) return had;
            // The workflow each work type uses; the one most types use is the project's (an old one may serve one type).
            var used = new Dictionary<string, (int Types, string Body)>();
            foreach (var type in await host.Jira.IssueTypesAsync(project, ct))
            {
                (status, body) = await host.Jira.RawAsync("POST", ProjectWorkflow.ForTypePath, ProjectWorkflow.ForTypeBody(id, type.Id), ct);
                if (status != 200) { Log.Write($"status menu: {project}: workflow read answered {status} (needs a Jira admin); using the last copy"); return had; }
                using var one = System.Text.Json.JsonDocument.Parse(body);
                if (ProjectWorkflow.FirstId(one.RootElement) is not { } wid) continue;
                used[wid] = (used.TryGetValue(wid, out var u) ? u.Types + 1 : 1, body);
            }
            if (used.Count == 0) { Log.Write($"status menu: {project}: no workflow for its work types"); return had; }
            var (mostId, most) = used.MaxBy(p => p.Value.Types);
            using var doc = System.Text.Json.JsonDocument.Parse(most.Body);
            var read = ProjectWorkflow.Parse(doc.RootElement, id, mostId, DateTimeOffset.UtcNow);
            if (read is null) { Log.Write($"status menu: {project}: no team-managed workflow for project {id}"); return had; }
            // Statuses named as Jira shows them to this user (the moves' and issues' names), by ID.
            IReadOnlyList<JiraStatus> shown = [];
            try { shown = await host.Jira.StatusesAsync(project, ct); }
            catch (Exception ex) { Log.Write($"status menu: {project}: couldn't read the status names: {ex.Message}"); }
            var (workflow, renamed) = read.Localized(shown);
            lock (Gate) Refused.Remove(project);
            Change(s =>
            {
                foreach (var (from, to) in renamed) s.RenameStatus(from, to);
                s.Make(project).Workflow = workflow;
            });
            foreach (var (from, to) in renamed) Log.Write($"status menu: {project}: status {from} is shown as {to}");
            Log.Write($"status menu: {project}: workflow read, {workflow.Statuses.Count} statuses, {workflow.Moves.Count} moves, used by {most.Types} of {used.Values.Sum(v => v.Types)} work types");
            return workflow;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"status menu: {project}: couldn't read the workflow: {ex.Message}");
            return had;
        }
    }
}
