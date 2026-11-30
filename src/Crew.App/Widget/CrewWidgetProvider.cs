using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Polling;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;

namespace Crew.App.Widget;

/// <summary>The "Crew" card on the Windows 11 Widgets board. One instance per process.</summary>
[ComVisible(true)]
[Guid("CE1AB5DD-9A96-428B-919E-338FD9F9B3C9")]
public sealed partial class CrewWidgetProvider : IWidgetProvider
{
    private static readonly Lazy<CrewWidgetProvider> _instance = new(() => new CrewWidgetProvider());
    public static CrewWidgetProvider Instance => _instance.Value;

    private const string OpenVerb = "open";
    private readonly ConcurrentDictionary<string, bool> _widgets = new(); // id → large
    private readonly string _mediumTemplate = ReadTemplate("crew.medium.json");
    private readonly string _largeTemplate = ReadTemplate("crew.large.json");

    private CrewWidgetProvider()
    {
        // Widgets created before a restart are still pinned on the board.
        try
        {
            foreach (var info in WidgetManager.GetDefault().GetWidgetInfos() ?? [])
                _widgets[info.WidgetContext.Id] = info.WidgetContext.Size == WidgetSize.Large;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("widget recovery failed: " + ex.Message); }

        AppHost.Instance.Polled += OnPolled;
        UpdateAll();
    }

    public void CreateWidget(WidgetContext ctx)
    {
        _widgets[ctx.Id] = ctx.Size == WidgetSize.Large;
        Push(ctx.Id);
    }

    public void DeleteWidget(string widgetId, string customState) => _widgets.TryRemove(widgetId, out _);

    public void OnActionInvoked(WidgetActionInvokedArgs args)
    {
        if (args.Verb == OpenVerb) App.RunOnUi(App.ShowMain);
    }

    public void OnWidgetContextChanged(WidgetContextChangedArgs args)
    {
        var ctx = args.WidgetContext;
        _widgets[ctx.Id] = ctx.Size == WidgetSize.Large;
        Push(ctx.Id);
    }

    public void Activate(WidgetContext ctx)
    {
        _widgets[ctx.Id] = ctx.Size == WidgetSize.Large;
        Push(ctx.Id);
    }

    public void Deactivate(string widgetId) { }

    private void OnPolled(PollResult _) => UpdateAll();

    private void UpdateAll()
    {
        foreach (var id in _widgets.Keys) Push(id);
    }

    private void Push(string id)
    {
        try
        {
            var large = _widgets.TryGetValue(id, out var l) && l;
            var host = AppHost.Instance;
            var now = DateTimeOffset.UtcNow;
            var rows = BoardView.Build(host.State.LoadBoard(), host.Settings, now);
            var data = WidgetData.Build(rows, host.State.RecentEvents(3), large, now);
            WidgetManager.GetDefault().UpdateWidget(new WidgetUpdateRequestOptions(id)
            {
                Template = large ? _largeTemplate : _mediumTemplate,
                Data = data,
            });
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("widget update failed: " + ex.Message); }
    }

    private static string ReadTemplate(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Widget", "Templates", name));
}
