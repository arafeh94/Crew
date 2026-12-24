using Crew.Core.Jira;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Crew.App.Services;

/// <summary>Images for comments: reading them from the clipboard, drops and files, and opening them in the OS viewer.</summary>
public static class Images
{
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".bmp"] = "image/bmp",
        [".webp"] = "image/webp",
    };

    public static IEnumerable<string> Extensions => Types.Keys;

    public static bool IsImage(string fileName) => Types.ContainsKey(Path.GetExtension(fileName));

    /// <summary>
    /// What a paste should do: attach images, or insert text. Images win when the clipboard holds image files,
    /// a bitmap with no text (a screenshot), or text that is just the path of an image file (clipboard managers
    /// such as ClipVault or Win+V history put the saved image's path there). Otherwise the text is pasted
    /// (Word, for example, adds a picture of copied text).
    /// </summary>
    /// <param name="anyFile">Files copied in Explorer attach whatever they are (comments), not only images.</param>
    public static async Task<(IReadOnlyList<UploadFile> Images, string? Text)> ReadPasteAsync(DataPackageView view, bool anyFile = false, long most = 0)
    {
        var text = view.Contains(StandardDataFormats.Text) ? await view.GetTextAsync() : null;
        if (text is not null && ImagePath(text) is { } path)
            return ([await FromItemsAsync([await StorageFile.GetFileFromPathAsync(path)]) is { Count: > 0 } f ? f[0] : throw new IOException("Couldn't read " + path)], null);
        if (view.Contains(StandardDataFormats.StorageItems))
        {
            var files = await FromItemsAsync(await view.GetStorageItemsAsync(), anyFile, most);
            if (files.Count > 0) return (files, null);
        }
        if (view.Contains(StandardDataFormats.Bitmap) && string.IsNullOrWhiteSpace(text))
            return ([new UploadFile($"screenshot-{DateTime.Now:HHmmss}.png", await ToPngAsync(await view.GetBitmapAsync()), "image/png")], null);
        return ([], text);
    }

    /// <summary>The text as an existing image file's path ("C:\…\x.png", quotes allowed), or null.</summary>
    private static string? ImagePath(string text)
    {
        var t = text.Trim().Trim('"');
        if (t.Length == 0 || t.Contains('\n') || !Path.IsPathRooted(t) || !IsImage(t)) return null;
        try { return File.Exists(t) ? t : null; }
        catch (Exception) { return null; }
    }

    /// <param name="anyFile">False: only images are taken. True: every file (non-images upload as plain attachments).</param>
    /// <param name="most">The largest file taken, in bytes (0: any): a larger one is refused before it is read.</param>
    public static async Task<IReadOnlyList<UploadFile>> FromItemsAsync(IEnumerable<IStorageItem> items, bool anyFile = false, long most = 0)
    {
        items = items.ToList();
        if (most > 0)
            foreach (var f in items.OfType<StorageFile>())
                if ((await f.GetBasicPropertiesAsync()).Size > (ulong)most) throw new IOException($"{f.Name} is over {most / 1048576} MB.");
        var result = new List<UploadFile>();
        foreach (var f in items.OfType<StorageFile>().Where(f => anyFile || IsImage(f.Name)))
            result.Add(new UploadFile(f.Name, await ReadAsync(f),
                Types.TryGetValue(Path.GetExtension(f.Name), out var type) ? type : string.IsNullOrEmpty(f.ContentType) ? "application/octet-stream" : f.ContentType));
        return result;
    }

    private static async Task<byte[]> ReadAsync(StorageFile f)
    {
        var buffer = await FileIO.ReadBufferAsync(f);
        var bytes = new byte[buffer.Length];
        using var reader = DataReader.FromBuffer(buffer);
        reader.ReadBytes(bytes);
        return bytes;
    }

    /// <summary>Clipboard bitmaps come in various formats (often BMP/DIB); Jira gets PNG.</summary>
    private static async Task<byte[]> ToPngAsync(RandomAccessStreamReference reference)
    {
        using var source = await reference.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(source);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)output.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }

    /// <summary>Writes the image to Crew's temp folder and opens it with the default image viewer.</summary>
    public static async Task OpenAsync(string fileName, byte[] data)
    {
        var dir = Path.Combine(TempRoot(), Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Path.GetFileName(fileName));
        await File.WriteAllBytesAsync(path, data);
        var file = await StorageFile.GetFileFromPathAsync(path);
        await Windows.System.Launcher.LaunchFileAsync(file);
    }

    /// <summary>Downloads a Jira attachment (once per run) and opens it.</summary>
    public static async Task OpenAttachmentAsync(JiraAttachment a) =>
        await Windows.System.Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(await DownloadAsync(a, CancellationToken.None)));

    /// <summary>Downloads a Jira attachment to Crew's temp folder (once per run) and returns its path.</summary>
    public static async Task<string> DownloadAsync(JiraAttachment a, CancellationToken ct)
    {
        var dir = AttachmentFolder(a);
        var path = Path.Combine(dir, Path.GetFileName(a.FileName));
        if (File.Exists(path)) return path;
        // One download per file at a time, shared by everyone asking: a caller that gives up (its token) stops
        // waiting, the download itself carries on for the others.
        var run = InFlight.GetOrAdd(path, _ => new Lazy<Task<string>>(() => FetchAsync(a, dir, path)));
        return await run.Value.WaitAsync(ct);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<string>>> InFlight = new();

    /// <summary>Writes to a temp file next to the final one and moves it into place, so a cut-off write is never taken for the file.</summary>
    private static async Task<string> FetchAsync(JiraAttachment a, string dir, string path)
    {
        try
        {
            if (File.Exists(path)) return path;
            var data = ChatPictures.Is(a) ? await ChatPictures.ReadAsync(a) : await AppHost.Instance.Jira.DownloadAttachmentAsync(a.Id, CancellationToken.None);
            Directory.CreateDirectory(dir);
            var part = path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
            try
            {
                await File.WriteAllBytesAsync(part, data);
                File.Move(part, path, overwrite: true);
            }
            finally { try { File.Delete(part); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } } // gone after the move
            return path;
        }
        finally { InFlight.TryRemove(path, out _); }
    }

    /// <summary>Where <see cref="DownloadAsync"/> puts attachments: one folder per attachment under this root.</summary>
    public static string AttachmentsRoot => TempRoot();

    private static string AttachmentFolder(JiraAttachment a) => Path.Combine(TempRoot(), "jira-" + a.Id);

    private static string TempRoot()
    {
        try { return Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "images"); }
        catch (InvalidOperationException) { return Path.Combine(Path.GetTempPath(), "Crew", "images"); } // unpackaged
    }
}
