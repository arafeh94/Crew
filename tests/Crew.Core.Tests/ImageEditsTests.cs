using System.Text.Json;
using Crew.Core.Ai;

namespace Crew.Core.Tests;

public class ImageEditsTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Parse_ReadsEveryKind_AndTheNote()
    {
        var plan = ImageEdits.Parse(J("""
            {"edits":[
              {"op":"fill","x":10,"y":20,"w":30,"h":40,"color":"#ffffff"},
              {"op":"text","x":12,"y":22,"text":">","size":18,"color":"333","bold":true},
              {"op":"copy","x":0,"y":0,"w":50,"h":50,"toX":100,"toY":5}
            ],"note":"Filled the box with >."}
            """), 200, 100);
        Assert.Equal(3, plan.Edits.Count);
        Assert.Equal(new ImageEdit("fill", 10, 20, 30, 40, Color: "#FFFFFF"), plan.Edits[0]);
        Assert.Equal(new ImageEdit("text", 12, 22, Text: ">", Size: 18, Color: "#333333", Bold: true), plan.Edits[1]);
        Assert.Equal(new ImageEdit("copy", 0, 0, 50, 50, ToX: 100, ToY: 5), plan.Edits[2]);
        Assert.Equal("Filled the box with >.", plan.Note);
    }

    [Fact]
    public void Parse_KeepsBoxesInsideThePicture_AndDropsWhatCantBeDrawn()
    {
        var plan = ImageEdits.Parse(J("""
            {"edits":[
              {"op":"fill","x":-5,"y":90,"w":500,"h":50},
              {"op":"fill","x":10,"y":10,"w":0,"h":5},
              {"op":"text","x":1,"y":1,"text":"  "},
              {"op":"blur","x":1,"y":1,"w":5,"h":5},
              {"op":"text","x":1,"y":1,"text":"ok"}
            ],"note":""}
            """), 200, 100);
        Assert.Equal(2, plan.Edits.Count);
        Assert.Equal(new ImageEdit("fill", 0, 90, 200, 10), plan.Edits[0]); // no colour: Crew uses the one around it
        Assert.Equal(new ImageEdit("text", 1, 1, Text: "ok", Size: 16, Color: "#000000"), plan.Edits[1]);
        Assert.Null(plan.Note);
    }

    [Fact]
    public void Parser_TakesStructuredJson_OrAFencedAnswer_AndRefusesNoEdits()
    {
        var parse = ImageEdits.Parser(100, 100);
        Assert.True(parse(new AskResult(null, J("""{"edits":[{"op":"fill","x":1,"y":1,"w":5,"h":5}],"note":"n"}"""), "p", "m", null, 1), out var a));
        Assert.Single(a!.Edits);
        Assert.True(parse(new AskResult("```json\n{\"edits\":[{\"op\":\"text\",\"x\":1,\"y\":1,\"text\":\"x\"}],\"note\":\"n\"}\n```", null, "p", "m", null, 1), out var b));
        Assert.Equal("x", b!.Edits[0].Text);
        Assert.False(parse(new AskResult(null, J("""{"edits":[],"note":"nothing"}"""), "p", "m", null, 1), out _));
        Assert.False(parse(new AskResult("I saved the picture.", null, "p", "m", null, 1), out _));
    }

    [Fact]
    public void Scaled_MovesEveryCoordinateAndSize()
    {
        var e = new ImageEdit("copy", 10, 20, 30, 40, Size: 8, ToX: 50, ToY: 60).Scaled(2);
        Assert.Equal(new ImageEdit("copy", 20, 40, 60, 80, Size: 16, ToX: 100, ToY: 120), e);
    }

    [Theory]
    [InlineData(1000, 800, 1.0)]
    [InlineData(3136, 1000, 0.5)]
    [InlineData(1000, 3136, 0.5)]
    public void SendScale_BringsTheLongSideDownToTheMax(int w, int h, double expected) =>
        Assert.Equal(expected, ImageEdits.SendScale(w, h), 6);

    [Theory]
    [InlineData("#abcdef", "#ABCDEF")]
    [InlineData("abcdef", "#ABCDEF")]
    [InlineData("#fff", "#FFFFFF")]
    [InlineData("#11223344", "#112233")]
    [InlineData("red", null)]
    [InlineData(null, null)]
    public void Hex_NormalisesColours(string? input, string? expected) => Assert.Equal(expected, ImageEdits.Hex(input));

    [Fact]
    public void MostCommon_PicksTheColourSeenMost()
    {
        Assert.Equal(7u, ImageEdits.MostCommon(new uint[] { 1, 7, 7, 3, 7, 1 }));
        Assert.Null(ImageEdits.MostCommon(Array.Empty<uint>()));
    }

    [Fact]
    public void Describe_ANote_ALoop_AndALine_InSentPixels()
    {
        Assert.Equal("a note \"4 at the end\" at x 50, y 25", ImageEdits.Describe(new ImageMark([(100, 50)], " 4 at the end "), 0.5));
        var loop = Enumerable.Range(0, 24).Select(i => (100 + 40 * Math.Cos(i * Math.PI / 12), 100 + 20 * Math.Sin(i * Math.PI / 12))).ToList();
        Assert.Equal("a loop around x 60-140, y 80-120", ImageEdits.Describe(new ImageMark(loop), 1));
        Assert.Equal("a line from x 10, y 10 to x 200, y 40", ImageEdits.Describe(new ImageMark([(10, 10), (100, 25), (200, 40)]), 1));
    }

    [Fact]
    public void Prompt_GivesTheSize_TheMarks_AndTheEditKinds_AndAsksForNoFile()
    {
        var p = ImageEdits.Prompt(800, 600, [new ImageMark([(10, 10)], ">")], 1);
        Assert.Contains("800x600 pixels", p);
        Assert.Contains("a note \">\" at x 10, y 10", p);
        Assert.Contains("\"op\":\"fill\"", p);
        Assert.Contains("\"op\":\"copy\"", p);
        Assert.Contains("Answer as JSON", p);
        Assert.DoesNotContain("PNG", p);
        Assert.DoesNotContain("Save", p);
    }

    [Fact]
    public void Prompt_StaysSmall() => Assert.True(ImageEdits.Prompt(1568, 900, [new ImageMark([(1, 1)], "x")], 1).Length < 2500);
}
