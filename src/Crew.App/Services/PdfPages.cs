using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace Crew.App.Services;

/// <summary>A PDF's pages as pictures and its text, by what Windows has built in: nothing in the PDF runs, and nothing is fetched for it.</summary>
internal static class PdfPages
{
    /// <summary>The PDF is locked with a password.</summary>
    public sealed class LockedException : Exception;

    private const int WrongPassword = unchecked((int)0x8007052B);
    /// <summary>No page is drawn at more than this many times its own size: a stamp doesn't become a poster.</summary>
    private const double Largest = 4;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    /// <summary>The first <paramref name="most"/> pages' sizes, and how many there are. Throws <see cref="LockedException"/>, or what Windows says of a damaged one.</summary>
    public static async Task<(IReadOnlyList<(int Width, int Height)> Pages, int Count)> SizesAsync(byte[] pdf, int most, CancellationToken ct)
    {
        using var stream = await StreamAsync(pdf);
        var doc = await OpenAsync(stream, pdf, ct);
        var sizes = new List<(int, int)>();
        for (uint i = 0; i < doc.PageCount && sizes.Count < most; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var page = doc.GetPage(i);
            sizes.Add((Math.Max(1, (int)Math.Round(page.Size.Width)), Math.Max(1, (int)Math.Round(page.Size.Height))));
        }
        return (sizes, (int)doc.PageCount);
    }

    /// <summary>Page <paramref name="n"/> (from 1) as a PNG with its longest side <paramref name="side"/> at most; null when there is no such page.</summary>
    /// <param name="part">Only this much of it, from its top left corner.</param>
    public static async Task<byte[]?> DrawAsync(byte[] pdf, int n, int side, (int Width, int Height)? part, CancellationToken ct)
    {
        using var stream = await StreamAsync(pdf);
        var doc = await OpenAsync(stream, pdf, ct);
        if (n < 1 || n > doc.PageCount) return null;
        using var page = doc.GetPage((uint)n - 1);
        var (width, height) = part is { } p ? (Math.Min(p.Width, page.Size.Width), Math.Min(p.Height, page.Size.Height)) : (page.Size.Width, page.Size.Height);
        var scale = Math.Min(Largest, side / Math.Max(1, Math.Max(width, height)));
        var wanted = Math.Max(width, height) * scale;
        var png = await RenderAsync(page, width, height, scale / _screen, part is not null, ct);
        // Windows makes it larger by the screen's scale (150 % and such): asked again without it, once in Crew's life.
        var made = Math.Max(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        if (Math.Abs(made - wanted) <= Math.Max(3, wanted * 0.02)) return png;
        _screen *= made / wanted;
        return await RenderAsync(page, width, height, scale / _screen, part is not null, ct);
    }

    private static double _screen = 1;

    private static async Task<byte[]> RenderAsync(PdfPage page, double width, double height, double scale, bool part, CancellationToken ct)
    {
        var how = new PdfPageRenderOptions { DestinationWidth = (uint)Math.Max(1, Math.Floor(width * scale)), DestinationHeight = (uint)Math.Max(1, Math.Floor(height * scale)) };
        if (part) how.SourceRect = new(0, 0, width, height);
        using var png = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(png, how).AsTask(ct).WaitAsync(Limit, ct);
        var data = new byte[png.Size];
        await png.AsStreamForRead().ReadExactlyAsync(data, ct);
        return data;
    }

    private static async Task<InMemoryRandomAccessStream> StreamAsync(byte[] data)
    {
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(data));
        stream.Seek(0);
        return stream;
    }

    private static async Task<PdfDocument> OpenAsync(InMemoryRandomAccessStream stream, byte[] pdf, CancellationToken ct)
    {
        try { return await PdfDocument.LoadFromStreamAsync(stream).AsTask(ct).WaitAsync(Limit, ct); }
        // The newest kind of lock (AES-256 of PDF 2.0) isn't known to Windows: it only says that it can't read the file.
        catch (Exception ex) when (ex.HResult == WrongPassword || ex is COMException && pdf.AsSpan().IndexOf("/Encrypt"u8) >= 0) { throw new LockedException(); }
    }

    /// <summary>The PDF's words, as Windows Search reads them ("" for scanned pages); null when they can't be read, or not in time.</summary>
    public static async Task<string?> TextAsync(byte[] pdf, CancellationToken ct)
    {
        using var late = CancellationTokenSource.CreateLinkedTokenSource(ct);
        late.CancelAfter(Limit);
        try { return await Task.Run(() => Text(pdf, late.Token), ct).WaitAsync(Limit + TimeSpan.FromSeconds(2), ct); }
        catch (Exception ex) when (ex is COMException or TimeoutException or InvalidCastException or OutOfMemoryException || ex is OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    private const int EndOfChunks = unchecked((int)0x80041700), Skipped1 = unchecked((int)0x80041707), Skipped2 = unchecked((int)0x80041708), LastText = 0x00041709;
    private const int TextMost = 50_000_000;

    private static string Text(byte[] pdf, CancellationToken ct)
    {
        // Windows' own reader (Windows.Data.Pdf.dll), by its name: another program's may be the one for .pdf.
        var made = Activator.CreateInstance(Type.GetTypeFromCLSID(new("6C337B26-3E38-4F98-813B-FBA18BAB64F5"), throwOnError: true)!)!;
        var stream = SHCreateMemStream(pdf, (uint)pdf.Length);
        try
        {
            ((IInitializeWithStream)made).Initialize(stream, 0);
            var filter = (IFilter)made;
            Marshal.ThrowExceptionForHR(filter.Init(0x3F, 0, 0, out _)); // the text with its breaks, in the order it's read
            var text = new StringBuilder();
            var letters = new char[16384];
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var chunk = filter.GetChunk(out var stat);
                if (chunk == EndOfChunks) return text.ToString();
                if (chunk is Skipped1 or Skipped2) continue;
                Marshal.ThrowExceptionForHR(chunk);
                if (stat.BreakType != 0) text.Append('\n');
                if ((stat.Flags & 1) == 0) continue; // not text: the title and such
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var n = (uint)letters.Length;
                    var got = filter.GetText(ref n, letters);
                    if (got < 0) break; // no more in this chunk
                    text.Append(letters, 0, (int)Math.Min(n, letters.Length));
                    if (text.Length > TextMost) throw new OutOfMemoryException();
                    if (got == LastText || n == 0) break;
                }
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(made);
            Marshal.FinalReleaseComObject(stream);
        }
    }

    [DllImport("shlwapi.dll", ExactSpelling = true)]
    private static extern IStream SHCreateMemStream(byte[] data, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Chunk
    {
        public uint Id, BreakType, Flags, Locale;
        public Guid Set;
        public uint Kind;
        public nint Property;
        public uint Source, Start, Length;
    }

    [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithStream
    {
        void Initialize(IStream stream, uint mode);
    }

    [ComImport, Guid("89BCB740-6119-101A-BCB7-00DD010655AF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFilter
    {
        [PreserveSig] int Init(uint flags, uint count, nint attributes, out uint found);
        [PreserveSig] int GetChunk(out Chunk chunk);
        [PreserveSig] int GetText(ref uint size, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] char[] text);
        [PreserveSig] int GetValue(out nint value);
        [PreserveSig] int BindRegion(nint origin, ref Guid id, out nint region);
    }
}
