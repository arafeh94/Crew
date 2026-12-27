using System.Collections.Concurrent;
using Crew.Core.Jira;
using Crew.Core.Teams;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Crew.App.Services;

/// <summary>
/// The pictures in Teams chats, as Crew's other pictures (<see cref="Images.DownloadAsync"/>, the picture viewer): each
/// a <see cref="JiraAttachment"/> whose id says it is a chat's, its bytes from Teams, or from memory for one being sent.
/// And getting pictures ready to send.
/// </summary>
internal static class ChatPictures
{
    private const string Prefix = "chat-";
    private static readonly ConcurrentDictionary<string, string> Urls = new();
    private static readonly ConcurrentDictionary<string, byte[]> Here = new();

    /// <summary>The picture for <see cref="Images"/> and the viewer.</summary>
    public static JiraAttachment Of(ChatPicture picture)
    {
        Urls[Prefix + picture.Key] = picture.Url;
        return new JiraAttachment(Prefix + picture.Key, "Picture.png", null, 0);
    }

    public static bool Is(JiraAttachment a) => a.Id.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>A picture whose bytes are here already (being sent, or just sent): no download.</summary>
    public static void Put(ChatPicture picture, byte[] data) => Here[Prefix + picture.Key] = data;

    /// <summary>The bytes, to be written to its file (kept there from then on).</summary>
    public static async Task<byte[]> ReadAsync(JiraAttachment a)
    {
        if (Here.TryRemove(a.Id, out var data)) return data;
        return Urls.TryGetValue(a.Id, out var url) ? await TeamsChat.Instance.PictureAsync(url) : throw new IOException("The picture is gone.");
    }

    /// <summary>Deletes the pictures read from chats (Microsoft disconnected).</summary>
    public static void Forget()
    {
        Urls.Clear();
        Here.Clear();
        try
        {
            if (!Directory.Exists(Images.AttachmentsRoot)) return;
            foreach (var dir in Directory.GetDirectories(Images.AttachmentsRoot, "jira-" + Prefix + "*")) Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("chat pictures: not all deleted: " + ex.Message); }
    }

    /// <summary>
    /// Sent inside the message, as a picture; else as a file: what isn't a picture, and an animation too large for a
    /// message (made smaller it would stop moving).
    /// </summary>
    public static bool InMessage(UploadFile f) => Images.IsImage(f.FileName)
        && !(f.FileName.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) && f.Data.Length > ChatLimits.PictureBytes / 2);

    /// <summary>
    /// Pictures as a message carries them: PNG, JPEG or GIF, all within <see cref="ChatLimits.PictureBytes"/>. One over its
    /// share becomes a JPEG, smaller until it fits.
    /// </summary>
    public static async Task<List<OutgoingPicture>> PrepareAsync(IReadOnlyList<UploadFile> files)
    {
        var ready = new List<OutgoingPicture>();
        var left = ChatLimits.PictureBytes;
        // The smallest first: what they don't use goes to the larger ones.
        var bySize = files.OrderBy(f => f.Data.Length).ToList();
        var done = new Dictionary<UploadFile, OutgoingPicture>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < bySize.Count; i++)
        {
            var made = await OneAsync(bySize[i], left / (bySize.Count - i));
            left -= made.Data.Length;
            done[bySize[i]] = made;
        }
        foreach (var f in files) ready.Add(done[f]);
        return ready;
    }

    /// <summary>A picture's size, as it shows; 0 when it can't be read (sending it then says so).</summary>
    public static async Task<(int Width, int Height)> SizeAsync(UploadFile file)
    {
        try
        {
            using var source = new InMemoryRandomAccessStream();
            await source.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(file.Data));
            source.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(source);
            return ((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight);
        }
        catch (Exception) { return (0, 0); }
    }

    /// <summary>The longest side a model sees a picture at: a larger one is made smaller on its side anyway.</summary>
    private const int ModelSide = 1568;

    /// <summary>
    /// A screenshot as a JPEG a model sees whole, its longest side <see cref="ModelSide"/> at most. Null when it can't be
    /// read, or is so long that its text would be too small.
    /// </summary>
    public static async Task<byte[]?> ForModelAsync(byte[] png)
    {
        try
        {
            using var source = new InMemoryRandomAccessStream();
            await source.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(png));
            source.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(source);
            var scale = Math.Min(1.0, (double)ModelSide / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            return scale < 0.4 ? null : await JpegAsync(decoder, scale);
        }
        catch (Exception ex) { Log.Error("picture for the model", ex); return null; }
    }

    /// <summary>
    /// A picture as a JPEG with its longest side <paramref name="side"/> at most, and within <paramref name="most"/> bytes.
    /// Null when it can't be read.
    /// </summary>
    public static async Task<(byte[] Data, int Width, int Height)?> SmallAsync(byte[] picture, int side, int most)
    {
        try
        {
            using var source = new InMemoryRandomAccessStream();
            await source.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(picture));
            source.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(source);
            for (var scale = Math.Min(1.0, (double)side / Math.Max(decoder.PixelWidth, decoder.PixelHeight)); scale * side > 40; scale *= 0.75)
                if (await JpegAsync(decoder, scale) is var data && data.Length <= most)
                    return (data, Math.Max(1, (int)(decoder.OrientedPixelWidth * scale)), Math.Max(1, (int)(decoder.OrientedPixelHeight * scale)));
        }
        catch (Exception ex) { Log.Write("phone: a picture can't be read: " + ex.GetType().Name); }
        return null;
    }

    /// <summary>A PNG as it is, with its see-through parts, when it is one and small enough; null: make it smaller (<see cref="SmallAsync"/>).</summary>
    public static async Task<(byte[] Data, int Width, int Height)?> AsPngAsync(byte[] picture, int side, int most)
    {
        if (picture.Length > most || !picture.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G'])) return null;
        try
        {
            using var source = new InMemoryRandomAccessStream();
            await source.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(picture));
            source.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(source);
            return Math.Max(decoder.PixelWidth, decoder.PixelHeight) <= side ? (picture, (int)decoder.PixelWidth, (int)decoder.PixelHeight) : null;
        }
        catch (Exception ex) { Log.Write("phone: a picture can't be read: " + ex.GetType().Name); return null; }
    }

    private static async Task<OutgoingPicture> OneAsync(UploadFile file, int most)
    {
        using var source = new InMemoryRandomAccessStream();
        await source.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(file.Data));
        source.Seek(0);
        BitmapDecoder decoder;
        try { decoder = await BitmapDecoder.CreateAsync(source); }
        catch (Exception ex) { throw new IOException($"Couldn't read {file.FileName}: {ex.Message}"); }
        double w = decoder.OrientedPixelWidth, h = decoder.OrientedPixelHeight;
        // The size it shows at in Teams; the picture itself keeps its pixels.
        var shown = Math.Min(1, 800 / Math.Max(w, h));
        OutgoingPicture Made(string type, byte[] data) => new(file.FileName, type, data, Math.Max(1, (int)(w * shown)), Math.Max(1, (int)(h * shown)));
        var kind = decoder.DecoderInformation.CodecId;
        var type = kind == BitmapDecoder.PngDecoderId ? "image/png" : kind == BitmapDecoder.JpegDecoderId ? "image/jpeg" : kind == BitmapDecoder.GifDecoderId ? "image/gif" : null;
        if (type is not null && file.Data.Length <= most) return Made(type, file.Data);
        for (var scale = Math.Min(1, 3000 / Math.Max(w, h)); ; scale *= 0.75)
        {
            var data = await JpegAsync(decoder, scale);
            if (data.Length <= most) return Made("image/jpeg", data);
            if (scale * Math.Max(w, h) < 200) throw new IOException($"{file.FileName} is too large to send as a picture.");
        }
    }

    private static async Task<byte[]> JpegAsync(BitmapDecoder decoder, double scale)
    {
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale),
            ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var read = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        // JPEG has no see-through: on white, as the picture looks on a page.
        var pixels = new byte[4 * read.PixelWidth * read.PixelHeight];
        read.CopyToBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(pixels));
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var gap = 255 - pixels[i + 3];
            if (gap == 0) continue;
            for (var c = 0; c < 3; c++) pixels[i + c] = (byte)Math.Min(255, pixels[i + c] + gap);
            pixels[i + 3] = 255;
        }
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output,
            new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.86, Windows.Foundation.PropertyType.Single) });
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)read.PixelWidth, (uint)read.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)output.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
