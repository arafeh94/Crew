namespace Crew.Core.Handlers;

/// <summary>
/// A Marketplace viewer offered on a file it could show: the bar above the code (Install · Not now) for a file whose
/// viewer isn't installed. Each viewer is offered until its bar is answered once, either way; the answered ones are
/// kept in a file, one slug a line.
/// </summary>
public sealed class ViewerOffers(string file)
{
    private readonly object _gate = new();
    private HashSet<string>? _answered;

    private HashSet<string> Answered
    {
        get
        {
            if (_answered is not null) return _answered;
            try { _answered = File.Exists(file) ? [.. File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0)] : []; }
            catch (IOException) { _answered = []; }
            return _answered;
        }
    }

    /// <summary>The viewer to offer for <paramref name="fileName"/>: the gallery's, when none is installed for it and its bar wasn't answered.</summary>
    public FileHandler? For(string fileName, IEnumerable<FileHandler> gallery, IReadOnlyCollection<FileHandler> installed)
    {
        if (HandlerGallery.For(installed, fileName, HandlerKinds.Viewer) is not null) return null;
        if (HandlerGallery.For(gallery, fileName, HandlerKinds.Viewer) is not { } offer) return null;
        if (installed.Any(h => h.Slug == offer.Slug)) return null;
        lock (_gate) return Answered.Contains(offer.Slug) ? null : offer;
    }

    /// <summary>Installed or Not now: that viewer isn't offered again.</summary>
    public void Answer(string slug)
    {
        lock (_gate)
        {
            if (!Answered.Add(slug)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.AppendAllLines(file, [slug]);
            }
            catch (IOException) { } // kept for this run
        }
    }
}
