using System.Text;
using System.Text.Json.Nodes;
using Crew.Core.Phone;

namespace Crew.App.Services;

/// <summary>PDFs, Word documents and workbooks: one page's picture when the phone asks for it, with a sheet's cells.</summary>
internal sealed partial class PhoneWork
{
    /// <summary>The documents read last, so that turning a page doesn't read the whole file again. Only in memory, and not for long.</summary>
    private readonly List<(string Key, long Changed, DocumentShots.Document Made)> _documents = [];
    private readonly SemaphoreSlim _reading = new(1, 1);
    private const int Kept = 3;
    private const long KeptBytes = 64 * 1024 * 1024;
    private static readonly TimeSpan KeptFor = TimeSpan.FromMinutes(10);

    private async Task<(DocumentShots.Document? Made, string? Error)> DocumentAsync(PhoneTurnFile f, byte[] data, long changed, CancellationToken ct)
    {
        await _reading.WaitAsync(ct);
        try
        {
            lock (_documents) if (_documents.Find(d => d.Key == f.Ref && d.Changed == changed) is { Made: { } had }) return (had, null);
            var (made, error) = await Task.Run(() => DocumentShots.MakeAsync(f.Name, f.Format!, data, PagesMost, ct), ct);
            if (made is null) return (null, error);
            var one = (f.Ref, changed, made);
            lock (_documents)
            {
                _documents.RemoveAll(d => d.Key == f.Ref);
                _documents.Add(one);
                while (_documents.Count > Kept || _documents.Count > 1 && _documents.Sum(d => (long)d.Made.Pdf.Length) > KeptBytes) _documents.RemoveAt(0);
            }
            _ = Task.Delay(KeptFor, CancellationToken.None).ContinueWith(_ => { lock (_documents) _documents.RemoveAll(d => ReferenceEquals(d.Made, made)); }, TaskScheduler.Default);
            return (made, null);
        }
        finally { _reading.Release(); }
    }

    private async Task<PhoneOutcome> ShowDocumentAsync(string key, PhoneTurnFile f, byte[] data, long changed, int page, (string, object?)[] about, PhonePublisher to, CancellationToken ct)
    {
        var (doc, error) = await DocumentAsync(f, data, changed, ct);
        if (doc is null) return PhoneOutcome.Failed(error!);
        var secrets = await SecretsAsync(f.Repo);
        // Words that can't be read can't be checked either.
        if (doc.Text is not { } text || await Task.Run(() => PhoneDocument.HoldsSecret(text, secrets), ct)) return PhoneOutcome.Failed(PhoneFileAccess.Secret);
        if (page < 1 || page > doc.Pages.Count) return PhoneOutcome.Failed("The file doesn't have this page any more.");
        if (await Task.Run(() => doc.DrawAsync(page, Side, ct), ct) is not { } png) return PhoneOutcome.Failed(NotDrawn);
        return await Task.Run(async () =>
        {
            var pages = new JsonArray([.. doc.Pages.Select(p => PhoneRecord.Object(("name", p.Name), ("w", p.Width), ("h", p.Height), ("of", p.Of)))]);
            var room = to.MaxItemBytes - 2000 - PhoneDocument.SizeOf(pages);
            // The picture is for every phone, the cells for one that knows them: they never take more than half.
            var grid = page <= doc.Grids.Count ? doc.Grids[page - 1] : null;
            var most = (room - Math.Min(room / 2, grid is null ? 0 : PhoneDocument.SizeOf(grid))) / 4 * 3;
            var (mime, made) = await ChatPictures.AsPngAsync(png, Side, most) is { } small ? ("image/png", small) : (PhonePicture.Mime, await ChatPictures.SmallAsync(png, Side, most));
            if (made is not { } picture) return PhoneOutcome.Failed(NotDrawn);
            var drawn = Convert.ToBase64String(picture.Data);
            grid = grid is null ? null : PhoneDocument.Fit(grid, room - Encoding.UTF8.GetByteCount(drawn));
            return to.Open(PhoneRecord.Of("file", key, [.. about, ("mime", mime), ("w", picture.Width), ("h", picture.Height), ("data", drawn), ("page", page), ("pages", pages),
                ("morePages", doc.Count is null || doc.Count > doc.Pages.Count ? true : null), ("grid", grid?.DeepClone())]))
                ? PhoneOutcome.Done() : PhoneOutcome.Failed(TooBig);
        }, ct);
    }
}
