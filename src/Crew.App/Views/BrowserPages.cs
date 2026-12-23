using Crew.Core.Browser;

namespace Crew.App.Views;

/// <summary>
/// Where a page of Crew's browser shows: Crew's own tabs (MainWindow) or the Git tab's file tabs (a project's run).
/// The host brings the page's tab to the front, takes in the pages it opens (a popup, target=_blank) beside it, and
/// closes its tab when the page asks (window.close()) or an agent does.
/// </summary>
internal interface IBrowserHost
{
    /// <summary>Where it is, as the agent's tabs list says it ("Browser tab", "Git files · shop").</summary>
    string Place(BrowserPage page);

    /// <summary>Its tab in front, so the developer sees what's done there.</summary>
    void Show(BrowserPage page);

    /// <summary>A page <paramref name="opener"/> opened: a tab beside it, in front, in the visual tree at once (its browser starts there).</summary>
    void Adopt(BrowserPage page, BrowserPage opener);

    /// <summary>Its tab goes and the page closes.</summary>
    void Close(BrowserPage page);
}

/// <summary>
/// Every open page of Crew's browser, wherever it shows, each with its id for the agent (t1, t2 …), the one in front
/// (the last the developer or an agent used), and the files the browser downloaded.
/// </summary>
internal static class BrowserPages
{
    private static readonly List<BrowserPage> _all = [];
    private static readonly List<BrowserDownload> _downloads = [];
    private static int _next;

    public static IReadOnlyList<BrowserPage> All => _all;

    /// <summary>The page actions go to when no tab is named.</summary>
    public static BrowserPage? Front { get; private set; }

    public static IReadOnlyList<BrowserDownload> Downloads { get { lock (_downloads) return [.. _downloads]; } }

    public static string NextId() => "t" + ++_next;

    public static void Add(BrowserPage page)
    {
        _all.Add(page);
        Front ??= page;
    }

    public static void Remove(BrowserPage page)
    {
        _all.Remove(page);
        if (Front == page) Front = _all.LastOrDefault();
    }

    public static void Use(BrowserPage page)
    {
        if (_all.Contains(page)) Front = page;
    }

    public static BrowserPage? Find(string id) => _all.FirstOrDefault(p => p.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The pages opened for a project (its run), newest first.</summary>
    public static IReadOnlyList<BrowserPage> Of(string project) =>
        _all.Where(p => p.Project is { } f && string.Equals(f.TrimEnd('\\', '/'), project.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)).Reverse().ToList();

    public static BrowserTabInfo Info(BrowserPage p) =>
        new(p.Id, p.Core?.Source ?? p.Start ?? "", p.Core?.DocumentTitle ?? "", p == Front, p.Host?.Place(p) ?? "not shown", p.Project, p.Log.Errors,
            p.Opener, p.Dialog?.Describe());

    public static IReadOnlyList<BrowserTabInfo> Infos() => _all.Select(Info).ToList();

    /// <summary>A download started or moved on: kept (the last 50) for the agent's downloads.</summary>
    public static void Downloaded(BrowserDownload d)
    {
        lock (_downloads)
        {
            var at = _downloads.FindIndex(x => x.Path == d.Path && x.At == d.At);
            if (at >= 0) _downloads[at] = d;
            else _downloads.Add(d);
            if (_downloads.Count > 50) _downloads.RemoveRange(0, _downloads.Count - 50);
        }
    }

    /// <summary>The window goes (a theme change makes a new one): its pages close with it.</summary>
    public static void CloseAll()
    {
        foreach (var p in _all.ToList()) p.Close();
        _all.Clear();
        Front = null;
    }
}
