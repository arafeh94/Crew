using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Phone;

/// <summary>
/// A PDF, Word document or workbook on its way to the phone: what is checked before anything reads it, and before any of
/// it is sent.
/// </summary>
public static class PhoneDocument
{
    public const string Locked = "This file is locked with a password. Open it on your PC.", Empty = "This file is empty.",
        Broken = "This file can't be read. It may be damaged.", TooBig = "This file is too big for the phone. Open it on your PC.",
        Slow = "This file took too long to read. Try again, or open it on your PC.";

    /// <summary>The most a Word document or a workbook may be, as it is, unpacked and in parts.</summary>
    public const long MostBytes = 20 * 1024 * 1024, MostUnpacked = 120 * 1024 * 1024;
    private const int MostParts = 5000;

    /// <summary>What is in a file for Office itself and never for showing it: macros, controls, other files inside it, other workbooks.</summary>
    private static readonly string[] Left = ["vbaproject", "/activex/", "/embeddings/", "/externallinks/", "/ctrlprops/", "/printersettings/"];

    /// <summary>
    /// A Word document or a workbook ready to be read: packed again with only what shows it. It's unpacked here first, up to
    /// a limit, so a small file that unpacks to gigabytes stops here. An old .xls isn't a package and stays as it is.
    /// </summary>
    public static (byte[]? Clean, string? Error) Prepare(byte[] data, string name)
    {
        if (data.Length == 0) return (null, Empty);
        if (data.Length > MostBytes) return (null, TooBig);
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0]))
            return data.AsSpan().IndexOf(Encoding.Unicode.GetBytes("EncryptedPackage")) >= 0 ? (null, Locked) : name.EndsWith(".xls", StringComparison.OrdinalIgnoreCase) ? (data, null) : (null, Broken);
        if (!data.AsSpan().StartsWith("PK"u8)) return (null, Broken);
        try
        {
            using var from = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            if (from.Entries.Count > MostParts) return (null, TooBig);
            var made = new MemoryStream();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var left = MostUnpacked;
            using (var to = new ZipArchive(made, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var e in from.Entries)
                {
                    var path = "/" + e.FullName.Replace('\\', '/').TrimStart('/');
                    if (path.EndsWith('/')) continue;
                    if (!names.Add(path)) return (null, Broken); // two parts of one name: which one is read depends on the reader
                    if (Left.Any(l => path.Contains(l, StringComparison.OrdinalIgnoreCase))) continue;
                    using var part = e.Open();
                    if (Read(part, left) is not { } bytes) return (null, TooBig);
                    left -= bytes.Length;
                    if (path.EndsWith("/manifest.xml", StringComparison.OrdinalIgnoreCase) && bytes.AsSpan().IndexOf("encryption-data"u8) >= 0) return (null, Locked); // OpenDocument's lock
                    if (bytes.AsSpan().IndexOf("<!ENTITY"u8) >= 0) return (null, Broken); // no Office program writes one
                    using var copy = to.CreateEntry(path[1..], CompressionLevel.Fastest).Open();
                    copy.Write(bytes);
                }
            return (made.ToArray(), null);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or ArgumentException) { return (null, Broken); }
    }

    /// <summary>A part's bytes; null when there are more than <paramref name="most"/>, whatever the file says of itself.</summary>
    private static byte[]? Read(Stream part, long most)
    {
        var all = new MemoryStream();
        var some = new byte[81920];
        while (part.Read(some) is > 0 and var n)
        {
            if (all.Length + n > most) return null;
            all.Write(some, 0, n);
        }
        return all.ToArray();
    }

    /// <summary>
    /// Whether what a document says has one of the project's secrets, or what is one by its looks. A picture of it can't be
    /// hidden in part, so the whole document stays on the PC. A line's end inside a secret doesn't hide it.
    /// </summary>
    public static bool HoldsSecret(string text, IReadOnlyList<string> secrets)
    {
        if (text.Contains("PRIVATE KEY-----", StringComparison.Ordinal) || PhoneText.Code(text, secrets) != text) return true;
        var close = Squeeze(text);
        return secrets.Any(s => s.Length >= 6 && Squeeze(s) is { Length: >= 6 } c && close.Contains(c, StringComparison.Ordinal));
    }

    private static string Squeeze(string text)
    {
        var s = new StringBuilder(text.Length);
        foreach (var c in text) if (!char.IsWhiteSpace(c) && c is not ('\u00AD' or '\u200B')) s.Append(c);
        return s.ToString();
    }

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int SizeOf(JsonNode node) => Encoding.UTF8.GetByteCount(node.ToJsonString(Json));

    /// <summary>A sheet's cells in at most <paramref name="most"/> bytes: its last rows go first, and cut says so. Null when not one row fits.</summary>
    public static JsonObject? Fit(JsonObject grid, int most)
    {
        if (SizeOf(grid) <= most) return grid;
        var made = (JsonObject)grid.DeepClone();
        made["cut"] = true;
        if (made["rows"] is not JsonArray rows) return null;
        var sizes = rows.Select(r => SizeOf(r!) + 1).ToList();
        made["rows"] = new JsonArray();
        var left = most - SizeOf(made);
        var keep = 0;
        while (keep < sizes.Count && left >= sizes[keep]) left -= sizes[keep++];
        while (rows.Count > keep) rows.RemoveAt(rows.Count - 1);
        made["rows"] = rows;
        return keep > 0 ? made : null;
    }
}
