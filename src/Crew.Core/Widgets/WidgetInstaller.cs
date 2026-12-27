namespace Crew.Core.Widgets;

/// <summary>
/// Gets a gallery widget ready to put in: its asset pack downloaded, checked and unpacked (or taken from the installed
/// copy when that has the same one), before anything installed is touched. Offline or damaged, it throws
/// <see cref="AssetPackException"/> and nothing has changed.
/// </summary>
public sealed class WidgetInstaller(WidgetStore store, AssetPacks packs)
{
    /// <param name="installed">The widget it will replace, if any.</param>
    /// <param name="percent">Hears the download's 0 to 100, on any thread; nothing when there's nothing to download.</param>
    public async Task<StagedWidget> PrepareAsync(GalleryItem item, string? installed = null, IProgress<int>? percent = null, CancellationToken ct = default)
    {
        if (Meta.Assets(Path.Combine(item.Dir, "meta.json")) is not { } pack) return await Task.Run(() => store.Stage(item.Dir), ct).ConfigureAwait(false);
        if (installed is not null && await Task.Run(() => store.OwnAssets(installed, pack), ct).ConfigureAwait(false) is { } own)
            return await Task.Run(() => store.Stage(item.Dir, assetsFrom: own), ct).ConfigureAwait(false);
        using var lease = await packs.GetAsync(pack, percent, ct).ConfigureAwait(false);
        try { return await Task.Run(() => store.Stage(item.Dir, pack: lease.Path), ct).ConfigureAwait(false); }
        catch (InvalidDataException ex) { throw new AssetPackException(ex.Message, ex); }
    }

    /// <summary>Deletes the downloaded packs no installed widget needs. Any thread.</summary>
    public void Prune(IReadOnlyList<GalleryItem> items) => packs.Prune(store.NeededPacks(items));
}
