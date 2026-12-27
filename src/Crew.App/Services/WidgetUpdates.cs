using System.Net.Http;
using Crew.App.Views;
using Crew.Core.Widgets;

namespace Crew.App.Services;

/// <summary>
/// The gallery's widgets with assets on the server (<see cref="AssetPack"/>): the downloaded packs, and the updates the
/// start couldn't finish without the network. Those download in the background, one after the other; a widget the user
/// has opened keeps its page and takes the update at the next start, its pack ready. Offline, the next start tries again.
/// </summary>
internal static class WidgetUpdates
{
    /// <summary>No limit on the whole download (<see cref="AssetPacks"/> ends one that stops moving).</summary>
    private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };

    public static AssetPacks Packs { get; } = new(Path.Combine(Paths.LocalState, "WidgetAssets"), Http);
    public static WidgetInstaller Installer { get; } = new(WidgetHost.Instance.Store, Packs);
    private static bool _cleaned, _running;

    /// <summary>The gallery shipped with this Crew.</summary>
    public static IReadOnlyList<GalleryItem> Gallery() => Core.Widgets.Gallery.List(Path.Combine(AppContext.BaseDirectory, "WidgetGallery"));

    /// <summary>What an install cut off by Crew closing left goes: once, before the start's updates.</summary>
    public static void Clean()
    {
        if (_cleaned) return; // a new window (theme change) starts the widgets again, maybe during an install
        _cleaned = true;
        try { WidgetHost.Instance.Store.CleanStaging(); }
        catch (Exception ex) { Log.Write("widgets: clean up: " + ex.Message); }
    }

    /// <summary>The updates and preinstalled widgets waiting for a download, in the background. From the UI thread.</summary>
    public static async void Start(IReadOnlyList<(string Id, GalleryItem Item)> updates, IReadOnlyList<GalleryItem> preinstalled)
    {
        if (_running) return;
        _running = true;
        try
        {
            await Task.Yield(); // the window is being made: after it
            foreach (var item in preinstalled) await Try(item, () => PreinstallAsync(item));
            foreach (var (id, item) in updates) await Try(item, () => UpdateAsync(id, item));
            Prune();
        }
        finally { _running = false; }
    }

    private static async Task Try(GalleryItem item, Func<Task> run)
    {
        try { await run(); }
        catch (Exception ex) { Log.Write($"widgets: {item.Slug}: not updated, tried again at the next start: {ex.Message}"); }
    }

    private static async Task UpdateAsync(string id, GalleryItem item)
    {
        var store = WidgetHost.Instance.Store;
        if (store.Find(id) is not { } was || !await Task.Run(() => store.UpdateDue(was, item))) return;
        using var staged = await Installer.PrepareAsync(item, was);
        if (App.WidgetInUse(id))
        {
            Log.Write($"widgets: {item.Slug}: update downloaded, put in at the next start (it's open)");
            return;
        }
        if (!store.Update(was, staged)) return;
        Log.Write($"widgets: updated from the gallery: {id}");
        App.WidgetUpdated(id);
        GalleryCards.Raise(item.Slug);
    }

    private static async Task PreinstallAsync(GalleryItem item)
    {
        var store = WidgetHost.Instance.Store;
        using (await Installer.PrepareAsync(item)) { } // its pack is here from now on
        foreach (var id in store.InstallPreinstalled([item], Packs))
        {
            Log.Write($"widgets: preinstalled: {id}");
            App.AddWidget(id, select: false);
        }
        GalleryCards.Raise(item.Slug);
    }

    /// <summary>The packs no installed widget needs any more go. From the UI thread (it reads what's installed).</summary>
    public static void Prune()
    {
        try
        {
            var needed = WidgetHost.Instance.Store.NeededPacks(Gallery());
            _ = Task.Run(() =>
            {
                try { Packs.Prune(needed); }
                catch (Exception ex) { Log.Write("widgets: old packs: " + ex.Message); }
            });
        }
        catch (Exception ex) { Log.Write("widgets: old packs: " + ex.Message); }
    }
}
