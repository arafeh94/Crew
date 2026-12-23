using System.Text.Json;
using Crew.App.Services;
using Crew.Core.Handlers;

namespace Crew.App.Views;

/// <summary>
/// An HTTP viewer's requests (meta.json "http": true, the Postman viewer): Crew sends them (ViewerHttp), as Postman's
/// app does, and finds the environments its collection can use. Only for a file open in such a viewer.
/// </summary>
internal sealed partial class GitPage
{
    private void ViewerHttpIn() => _fileCode.ViewerHttp += (req, key, op, args) => _ = ViewerHttpAsync(req, key, op, args);

    private async Task ViewerHttpAsync(int req, string key, string op, JsonElement args)
    {
        try
        {
            if (ViewerTab(key) is not { Viewer.Http: true } t) { _fileCode.ViewerData(req, false, null, "That file isn't open any more."); return; }
            switch (op)
            {
                case "send":
                {
                    if (ViewerHttp.Parse(args, out var why) is not { } call) { _fileCode.ViewerData(req, false, null, why); return; }
                    var o = await Task.Run(() => ViewerHttp.SendAsync(call, CancellationToken.None));
                    Log.Write($"http: {call.Method} {Host(call.Url)} → {(o.Error is null ? o.Status.ToString() : "failed")} in {o.Ms} ms");
                    _fileCode.ViewerData(req, true, new
                    {
                        status = o.Status, reason = o.Reason, headers = o.Headers.Select(h => new { key = h.Key, value = h.Value }), body64 = o.Body64,
                        size = o.Size, ms = o.Ms, url = o.Url, truncated = o.Truncated, error = o.Error,
                    });
                    return;
                }
                case "environments":
                {
                    var found = await Task.Run(() => ViewerHttp.Environments(t.Repo, t.Path));
                    _fileCode.ViewerData(req, true, found.Select(f => new { path = f.Path, text = f.Text }));
                    return;
                }
                default:
                    _fileCode.ViewerData(req, false, null, $"\"{op}\" isn't something Crew does.");
                    return;
            }
        }
        catch (Exception ex)
        {
            Log.Error("viewer http " + op, ex);
            _fileCode.ViewerData(req, false, null, ex.Message);
        }
    }

    /// <summary>A request's host for the log (never its path or query: they can hold tokens).</summary>
    private static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?";
}
