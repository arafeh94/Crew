using System.Text.Json;
using Crew.App.Services;
using Crew.Core.Handlers;
using Crew.Core.Previews;

namespace Crew.App.Views;

/// <summary>
/// What the component viewer (meta.json "component": React component) asks through CrewHandler.component: its project's
/// Vite server, and the example with the component's states, which Claude writes the first time and on New state and Fix.
/// The examples and Vite's cache are in LocalState\previews: nothing is written in the repository.
/// </summary>
internal sealed partial class GitPage
{
    private static readonly PreviewExamples Examples = new(System.IO.Path.Combine(Crew.App.Services.Paths.LocalState, "previews"));

    /// <summary>One set for the app: two Git pages on a project share its server. Stopped when Crew quits.</summary>
    internal static readonly PreviewServers PreviewServers = new(Log.Write);

    /// <summary>Examples Claude is writing, by their file: asked again meanwhile (the tab left and opened again), the same ask answers.</summary>
    private static readonly Dictionary<string, Task<(string? State, string? Error)>> Writing = new(StringComparer.OrdinalIgnoreCase);

    private void ViewerComponentIn() => _fileCode.ViewerComponent += (req, key, op, args) => _ = ViewerComponentAsync(req, key, op, args);

    private async Task ViewerComponentAsync(int req, string key, string op, JsonElement args)
    {
        string S(string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        void No(string why) => _fileCode.ViewerData(req, false, null, why);
        try
        {
            if (ViewerTab(key) is not { Viewer: { Component: true } viewer } t) { No("That file isn't open any more."); return; }
            if (op == "status")
            {
                t.Preview = (S("text"), args.TryGetProperty("warn", out var w) && w.ValueKind == JsonValueKind.True);
                if (_activeTab == t) ShowFoot();
                _fileCode.ViewerData(req, true, null);
                return;
            }
            var (project, why) = await Task.Run(() => PreviewProject.Find(t.Repo, t.Path));
            if (project is null) { No(why!); return; }
            switch (op)
            {
                case "open":
                {
                    if (ClaudeLauncher.Resolve("node.exe") is not { Program: var node }) { No("Preview needs Node.js, and it isn't on this PC's PATH."); return; }
                    var url = await PreviewServers.UrlAsync(node, System.IO.Path.Combine(viewer.Dir, "server.mjs"), project.Root, Examples.StatesOf(project.Root), Examples.CacheOf(project.Root));
                    _fileCode.ViewerData(req, true, new
                    {
                        url, file = project.File, prefix = project.Prefix, root = project.Root.Replace('\\', '/'), component = project.Components[0],
                        example = System.IO.File.Exists(Examples.PathOf(project)),
                    });
                    return;
                }
                case "write" or "add" or "fix":
                {
                    var path = Examples.PathOf(project);
                    if (!Writing.TryGetValue(path, out var task))
                        Writing[path] = task = WriteExampleAsync(project, op, S("text"), S("state"), S("error"));
                    try
                    {
                        var (state, error) = await task;
                        if (error is not null) No(error);
                        else _fileCode.ViewerData(req, true, new { state });
                    }
                    finally { Writing.Remove(path); }
                    return;
                }
                case "read":
                    _fileCode.ViewerData(req, true, new { text = await Task.Run(() => Examples.Read(project)) ?? "" });
                    return;
                case "save":
                    if (!PreviewPrompt.IsExample(S("text"))) { No("The example needs \"export const states\"."); return; }
                    await Task.Run(() => Examples.Save(project, S("text")));
                    _fileCode.ViewerData(req, true, null);
                    return;
                default:
                    No($"\"{op}\" isn't something Crew does.");
                    return;
            }
        }
        catch (Exception ex)
        {
            Log.Error("viewer component " + op, ex);
            No(First(ex.Message));
        }
    }

    /// <summary>Asks Claude for the example (one ask, no tools) and saves it; the state to show: the one added, or null.</summary>
    private async Task<(string? State, string? Error)> WriteExampleAsync(PreviewProject project, string op, string add, string state, string error)
    {
        var settings = _host.Settings;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        return await Task.Run(async () =>
        {
            var now = Examples.Read(project);
            // Written meanwhile (another window): nothing to ask.
            if (op == "write" && now is not null) return ((string?)null, (string?)null);
            var prompt = PreviewPrompt.Build(project, now, op == "add" ? add : null, op == "fix" && now is not null ? (state, error) : null);
            var (code, failed) = await PreviewPrompt.AskAsync(_host.Relay, prompt, settings, CancellationToken.None, _host.Health);
            Log.Write($"timing: component example ({op}, {prompt.Length} characters): {watch.ElapsedMilliseconds} ms{(failed is null ? "" : ", failed")}");
            if (code is null) return (null, failed ?? "No answer.");
            Examples.Save(project, code);
            var before = now is null ? [] : PreviewPrompt.StatesOf(now);
            return (op == "add" ? PreviewPrompt.StatesOf(code).FirstOrDefault(s => !before.Contains(s)) : null, (string?)null);
        });
    }
}
