using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public sealed class WidgetDrawingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crew-drawing-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Line = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6">""";
    private static string Gallery([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Crew.App", "WidgetGallery"));

    [Fact]
    public void Shapes_take_the_fill_and_line_they_inherit_whatever_colour_they_name()
    {
        var icon = WidgetDrawing.Clean(Line + """<path d="M2 3h4"/><g stroke="none"><circle cx="5" cy="5" r="2" fill="#ff0000"/></g></svg>""")!;
        Assert.True(WidgetDrawing.Is(icon));
        Assert.DoesNotContain("ff0000", icon);
        var shapes = WidgetDrawing.Shapes(icon);
        Assert.Equal(new IconShape("M 2 3 h 4", false, 1.6), shapes[0]);
        Assert.Equal(new IconShape("M 3 5 A 2 2 0 1 1 7 5 A 2 2 0 1 1 3 5 Z", true, 0), shapes[1]);
        Assert.Contains("#123456", WidgetDrawing.Colored(icon, "#123456"));
    }

    [Fact]
    public void Path_data_run_together_is_written_out()
    {
        var icon = WidgetDrawing.Clean(Line + """<path d="M1.5.5 3-4a2 2 0 012 2z"/></svg>""")!;
        Assert.Equal("M 1.5 0.5 L 3 -4 a 2 2 0 0 1 2 2 z", WidgetDrawing.Shapes(icon).Single().Data);
    }

    [Theory]
    [InlineData("""<path d="M2 2h4" transform="scale(2)"/>""")]
    [InlineData("""<path d="M2 2h4" style="fill:red"/>""")]
    [InlineData("""<script>alert(1)</script>""")]
    [InlineData("""<image href="https://example.com/a.png"/>""")]
    [InlineData("""<path d="M2 2 nonsense"/>""")]
    [InlineData("""<path d="L2 2"/>""")]
    [InlineData("")]
    public void A_drawing_crew_cannot_draw_as_it_is_is_refused(string inside) => Assert.Null(WidgetDrawing.Clean(Line + inside + "</svg>"));

    [Fact]
    public void Another_box_or_broken_xml_is_refused()
    {
        Assert.Null(WidgetDrawing.Clean("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 48 48"><path d="M2 2h4v4z"/></svg>"""));
        Assert.Null(WidgetDrawing.Clean("<svg"));
        Assert.Null(WidgetDrawing.Clean("""<!DOCTYPE svg [<!ENTITY a "b">]>""" + Line + """<path d="M2 2h4"/></svg>"""));
    }

    [Fact]
    public void A_widgets_icon_is_its_drawing_and_its_glyph_when_that_cannot_be_drawn()
    {
        var clock = Directory.CreateDirectory(Path.Combine(_dir, "clock")).FullName;
        string Icon() => Crew.Core.Widgets.Gallery.List(_dir).Single().Icon;
        File.WriteAllText(Path.Combine(clock, "index.html"), "v1");
        File.WriteAllText(Path.Combine(clock, "meta.json"), """{"name":"Clock","icon":"\uE916"}""");
        Assert.Equal("\uE916", Icon());
        File.WriteAllText(Path.Combine(clock, WidgetDrawing.FileName), Line + """<path d="M2 3h4"/></svg>""");
        Assert.True(WidgetDrawing.Is(Icon()));
        File.WriteAllText(Path.Combine(clock, WidgetDrawing.FileName), "not a drawing");
        Assert.Equal("\uE916", Icon());
    }

    [Fact]
    public void Every_gallery_widget_has_a_drawing_of_its_own()
    {
        var items = Crew.Core.Widgets.Gallery.List(Gallery());
        Assert.NotEmpty(items);
        Assert.All(items, i => Assert.True(WidgetDrawing.Is(i.Icon), i.Slug));
        Assert.Equal(items.Count, items.Select(i => i.Icon).Distinct().Count());
    }

    [Fact]
    public void An_installed_widget_nobody_changed_takes_the_gallerys_new_drawing()
    {
        var gallery = Path.Combine(_dir, "gallery");
        var clock = Directory.CreateDirectory(Path.Combine(gallery, "clock")).FullName;
        File.WriteAllText(Path.Combine(clock, "index.html"), "v1");
        File.WriteAllText(Path.Combine(clock, "meta.json"), """{"name":"Clock","icon":"\uE916"}""");
        var store = new WidgetStore(Path.Combine(_dir, "store"));
        var id = store.Install(clock).Id;
        Assert.Equal("\uE916", store.Get(id).Icon);
        File.WriteAllText(Path.Combine(clock, WidgetDrawing.FileName), Line + """<path d="M2 3h4"/></svg>""");
        store.UpdateFromGallery(Crew.Core.Widgets.Gallery.List(gallery));
        Assert.True(WidgetDrawing.Is(store.Get(id).Icon));
        var pack = Path.Combine(_dir, "clock.crewwidget");
        store.Pack(id, pack);
        Assert.Equal(store.Get(id).Icon, store.Unpack(pack).Icon);
    }

    [Fact]
    public void The_builder_is_told_to_design_an_icon_and_the_example_it_gets_can_be_drawn()
    {
        Assert.Contains("icon.svg", WidgetPrompt.First("a clock"));
        Assert.Contains("icon.svg", WidgetPrompt.Edit("bigger"));
        var reference = WidgetPrompt.Reference();
        var from = reference.IndexOf("<svg xmlns", StringComparison.Ordinal);
        Assert.NotNull(WidgetDrawing.Clean(reference[from..(reference.IndexOf("</svg>", from, StringComparison.Ordinal) + 6)]));
    }
}
