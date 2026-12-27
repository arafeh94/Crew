using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Crew.Core.Phone;

namespace Crew.Core.Tests;

public class PhoneDocumentTests
{
    private static byte[] Zip(params (string Name, string Text)[] parts)
    {
        var made = new MemoryStream();
        using (var zip = new ZipArchive(made, ZipArchiveMode.Create))
            foreach (var (name, text) in parts)
            {
                using var part = zip.CreateEntry(name).Open();
                part.Write(Encoding.UTF8.GetBytes(text));
            }
        return made.ToArray();
    }

    private static byte[] Ole(string stream) => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[500], .. Encoding.Unicode.GetBytes(stream)];

    [Fact]
    public void Only_what_shows_the_document_is_read()
    {
        var (clean, error) = PhoneDocument.Prepare(Zip(("[Content_Types].xml", "<Types/>"), ("xl/workbook.xml", "<workbook/>"), ("xl/vbaProject.bin", "macro"), ("xl/externalLinks/externalLink1.xml", "<x/>"),
            ("xl/embeddings/a.bin", "x"), ("xl/activeX/activeX1.bin", "x"), ("xl/media/image1.png", "picture")), "a.xlsm");
        Assert.Null(error);
        using var zip = new ZipArchive(new MemoryStream(clean!));
        Assert.Equal(["[Content_Types].xml", "xl/workbook.xml", "xl/media/image1.png"], zip.Entries.Select(e => e.FullName));
        using var text = new StreamReader(zip.GetEntry("xl/workbook.xml")!.Open());
        Assert.Equal("<workbook/>", text.ReadToEnd());
    }

    [Fact]
    public void A_file_that_cant_be_shown_says_why()
    {
        string? Why(byte[] data, string name) => PhoneDocument.Prepare(data, name).Error;
        Assert.Equal(PhoneDocument.Empty, Why([], "a.docx"));
        Assert.Equal(PhoneDocument.Broken, Why("hello"u8.ToArray(), "a.docx"));
        var whole = Zip(("word/document.xml", new string('a', 5000)), ("b", "c"));
        Assert.Equal(PhoneDocument.Broken, Why(whole[..(whole.Length / 2)], "a.docx"));
        Assert.Equal(PhoneDocument.Broken, Why(Zip(("a.xml", "1"), ("A.xml", "2")), "a.docx"));
        Assert.Equal(PhoneDocument.Broken, Why(Zip(("a.xml", "<!DOCTYPE x [<!ENTITY a \"aaaa\">]><x>&a;</x>")), "a.docx"));
        Assert.Equal(PhoneDocument.Locked, Why(Ole("EncryptedPackage"), "a.xlsx"));
        Assert.Equal(PhoneDocument.Locked, Why(Zip(("META-INF/manifest.xml", "<manifest:encryption-data/>")), "a.ods"));
        Assert.Equal(PhoneDocument.Broken, Why(Ole("WordDocument"), "a.docx"));
        Assert.Null(Why(Ole("Workbook"), "a.xls"));
        Assert.Equal(PhoneDocument.TooBig, Why(new byte[PhoneDocument.MostBytes + 1], "a.xlsx"));
    }

    [Fact]
    public void A_small_file_that_unpacks_to_a_huge_one_is_stopped()
    {
        var made = new MemoryStream();
        using (var zip = new ZipArchive(made, ZipArchiveMode.Create))
        {
            using var part = zip.CreateEntry("word/document.xml").Open();
            var some = new byte[1024 * 1024];
            for (var n = 0L; n <= PhoneDocument.MostUnpacked; n += some.Length) part.Write(some);
        }
        Assert.True(made.ToArray().Length < 1024 * 1024);
        Assert.Equal(PhoneDocument.TooBig, PhoneDocument.Prepare(made.ToArray(), "a.docx").Error);
    }

    [Fact]
    public void A_document_with_a_secret_is_known()
    {
        string[] secrets = ["Zx9-orchard-77", "abc"];
        Assert.False(PhoneDocument.HoldsSecret("abc: the orchard has 77 trees", secrets));
        Assert.True(PhoneDocument.HoldsSecret("The key is Zx9-orchard-77.", secrets));
        Assert.True(PhoneDocument.HoldsSecret("The key is Zx9-orch\nard-77.", secrets));
        Assert.True(PhoneDocument.HoldsSecret("postgres://me:hello@db/x", []));
        Assert.True(PhoneDocument.HoldsSecret("-----BEGIN PRIVATE KEY-----", []));
    }

    [Fact]
    public void A_sheets_last_rows_go_when_it_doesnt_fit()
    {
        var grid = new JsonObject
        {
            ["cols"] = new JsonArray(new JsonObject { ["name"] = "A", ["w"] = 60 }),
            ["rows"] = new JsonArray([.. Enumerable.Range(1, 200).Select(n => (JsonNode)new JsonObject { ["n"] = n, ["cells"] = new JsonArray(new JsonArray(0, "é " + n)) })]),
            ["rowCount"] = 200,
        };
        Assert.Same(grid, PhoneDocument.Fit(grid, 1_000_000));
        var less = PhoneDocument.Fit(grid, 2000)!;
        Assert.InRange(PhoneDocument.SizeOf(less), 1900, 2000);
        Assert.True((bool)less["cut"]!);
        Assert.Equal(1, (int)less["rows"]![0]!["n"]!);
        Assert.Equal(200, (int)less["rowCount"]!);
        Assert.Equal(200, grid["rows"]!.AsArray().Count);
        Assert.Null(PhoneDocument.Fit(grid, 80));
    }

    [Theory]
    [InlineData("a/Report.PDF", "pdf"), InlineData("a.docx", "word"), InlineData("a.xlsx", "sheet"), InlineData("a.xls", "sheet"), InlineData("a.ods", "sheet")]
    public void A_document_goes_as_pages(string path, string format)
    {
        var file = new PhoneTurnFile("r", "C:\\x", path, "", "made", 1, null, null, null, []);
        var said = PhoneFileList.Of(file, says: false);
        Assert.Equal(("design", format), ((string)said["kind"]!, (string)said["format"]!));
    }

    [Theory]
    [InlineData("a.csv", "code"), InlineData("a.doc", "other"), InlineData("a.figcraft", "design")]
    public void Other_files_have_no_format(string path, string kind) => Assert.Equal((kind, null), (PhoneFileList.KindOf(path), PhoneFileList.FormatOf(path)));
}
