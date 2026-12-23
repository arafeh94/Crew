using System.Text;

namespace Crew.Core.Browser;

/// <summary>A page of Crew's browser as the agent's tabs list shows it.</summary>
/// <param name="Id">t1, t2 …: what the agent's tab field takes.</param>
/// <param name="Place">Where it shows: "Browser tab", or "Git files · repo" for a project's run.</param>
/// <param name="Project">The project folder it was opened for (▶ Run), if any.</param>
/// <param name="Opener">The tab whose page opened it (a popup, target=_blank).</param>
public sealed record BrowserTabInfo(string Id, string Url, string Title, bool Front, string Place, string? Project = null, int Errors = 0,
    string? Opener = null, string? Dialog = null);

/// <summary>A JavaScript dialog (alert, confirm, prompt, beforeunload) a page opened and that is waiting for an answer.</summary>
public sealed record BrowserDialog(string Type, string Message, string? DefaultPrompt, DateTimeOffset At)
{
    public string Describe() => $"{Type} \"{(Message.Length > 300 ? Message[..300] + "…" : Message)}\"{(Type == "prompt" && DefaultPrompt is { Length: > 0 } d ? $" (default \"{d}\")" : "")}";
}

/// <summary>A file the browser downloaded (or is downloading).</summary>
public sealed record BrowserDownload(string Path, string Url, string State, long Bytes, long Total, DateTimeOffset At, string? Tab, string? Why = null);

/// <summary>Replies about tabs, dialogs and downloads, and what the Browser tab hands Ask Claude.</summary>
public static class BrowserText
{
    public static string Tabs(IReadOnlyList<BrowserTabInfo> tabs)
    {
        if (tabs.Count == 0) return "No tabs open. open (url) starts one.";
        var b = new StringBuilder($"{tabs.Count} tab{(tabs.Count == 1 ? "" : "s")} (tab: the id, to act on one that isn't in front):\n");
        foreach (var t in tabs)
        {
            var facts = new List<string> { t.Place };
            if (t.Project is { } p) facts.Add("project " + System.IO.Path.GetFileName(p.TrimEnd('\\', '/')));
            if (t.Opener is { } o) facts.Add("opened by " + o);
            if (t.Errors > 0) facts.Add($"{t.Errors} error{(t.Errors == 1 ? "" : "s")}");
            if (t.Dialog is { } d) facts.Add("dialog open: " + d);
            b.AppendLine($"{(t.Front ? "*" : "-")} {t.Id} {t.Url}{(t.Title.Length > 0 ? " · " + t.Title : "")}  ({string.Join(", ", facts)})");
        }
        return b.Append("* is the tab actions go to by default.").ToString();
    }

    public static string Downloads(IReadOnlyList<BrowserDownload> downloads)
    {
        if (downloads.Count == 0) return "No downloads yet.";
        var b = new StringBuilder();
        foreach (var d in downloads.TakeLast(30))
        {
            var size = d.Total > 0 && d.Bytes < d.Total ? $"{BrowserLog.Bytes(d.Bytes)} of {BrowserLog.Bytes(d.Total)}" : BrowserLog.Bytes(Math.Max(d.Bytes, d.Total));
            b.AppendLine($"- {d.State} {d.Path} ({size}) from {d.Url}{(d.Tab is { } t ? " in " + t : "")}{(d.Why is { } w ? " · " + w : "")}");
        }
        return b.ToString().TrimEnd();
    }

    /// <summary>
    /// What the Browser tab's Ask Claude puts in the Git tab's box (not sent): the page, what's wrong on it (the last
    /// errors, the failed requests), and that the browser tool reaches it.
    /// </summary>
    public static string Ask(string tab, string url, string title, IReadOnlyList<BrowserConsoleEntry> console, IReadOnlyList<BrowserRequest> requests)
    {
        var b = new StringBuilder();
        b.AppendLine($"About the page in Crew's browser, tab {tab}: {url}{(title.Length > 0 ? $" (\"{title}\")" : "")}.");
        var errors = console.Where(e => e.Level == "error").TakeLast(5).ToList();
        if (errors.Count > 0)
        {
            b.AppendLine("Console errors:");
            foreach (var e in errors) b.AppendLine($"- {Cut(e.Text, 300)}{(e.Where is { } w ? $" ({w})" : "")}");
        }
        var failed = requests.Where(r => r.Failed is not null && r.Failed != "canceled" || r.Status >= 400).TakeLast(5).ToList();
        if (failed.Count > 0)
        {
            b.AppendLine("Failed requests:");
            foreach (var r in failed) b.AppendLine($"- {r.Method} {Cut(r.Url, 200)} → {(r.Failed ?? r.Status.ToString(System.Globalization.CultureInfo.InvariantCulture))} [{r.Id}]");
        }
        b.Append($"Use Crew's browser tool (tab {tab}) to look at it: snapshot, console, network, request, inspect, screenshot. ");
        return b.ToString().TrimEnd();
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] + "…" : s;
}
