using System.Text.Json;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public sealed class WidgetCommandTests : IDisposable
{
    private const string Home = @"C:\Users\sam";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-widget-commands-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static WidgetCommand Read(params object[] args) => WidgetCommand.Read(JsonSerializer.SerializeToElement(args), Home);

    [Fact]
    public void Reads_the_command_and_its_options()
    {
        Assert.Equal(new WidgetCommand("serve.bat --quiet", Home, null, null, false), Read("  serve.bat --quiet "));
        Assert.Equal(new WidgetCommand("serve", @"C:\tools", "Helper", "ab12cd34", true),
            Read("serve", new { folder = @"C:\tools", title = "Helper", id = "ab12cd34", show = true }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    [InlineData("a\u202Eb")] // right-to-left override: would show the command in another order
    [InlineData("a\u200Bb")] // zero-width space
    public void Refuses_what_the_prompt_could_not_show(string command) => Assert.Throws<ArgumentException>(() => Read(command));

    [Fact]
    public void Refuses_a_long_command_and_a_relative_folder()
    {
        Assert.Throws<ArgumentException>(() => Read(new string('a', WidgetCommand.MostChars + 1)));
        Assert.Throws<ArgumentException>(() => Read("serve", new { folder = "tools" }));
        Assert.Throws<ArgumentException>(() => Read("serve", new { folder = "C:\\a\nb" }));
    }

    [Fact]
    public void A_yes_is_for_that_command_in_that_folder_of_that_widget()
    {
        var store = new WidgetStore(_root);
        var (id, other) = (store.Create().Id, store.Create().Id);
        var serve = Read("serve --port 1");
        Assert.False(store.CommandAllowed(id, serve));
        store.AllowCommand(id, serve);
        store.AllowCommand(id, serve);
        Assert.Single(store.Get(id).Commands!);
        Assert.True(new WidgetStore(_root).CommandAllowed(id, Read("serve --port 1", new { title = "Other name" })));
        Assert.False(store.CommandAllowed(id, Read("serve --port 2")));
        Assert.False(store.CommandAllowed(id, Read("serve --port 1", new { folder = @"C:\tools" })));
        Assert.False(store.CommandAllowed(other, serve));
    }

    [Fact]
    public void A_pack_does_not_carry_the_permission()
    {
        var store = new WidgetStore(_root);
        var id = store.Create().Id;
        File.WriteAllText(Path.Combine(store.CurrentDir(id), "index.html"), "hi");
        store.Snapshot(id);
        store.Save(id);
        store.AllowCommand(id, Read("serve"));
        var pack = Path.Combine(_root, "x.crewwidget");
        store.Pack(id, pack);
        Assert.False(store.CommandAllowed(store.Unpack(pack).Id, Read("serve")));
    }
}
