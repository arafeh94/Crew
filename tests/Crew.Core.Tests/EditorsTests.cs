using Crew.Core.Settings;

namespace Crew.Core.Tests;

public sealed class EditorsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-editors-" + Guid.NewGuid().ToString("N")[..8]);
    private Editors.Roots Roots => new(Path.Combine(_root, "local"), Path.Combine(_root, "pf"), Path.Combine(_root, "pf86"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void Vs_code_comes_first_then_intellij_and_vs_code_is_the_default()
    {
        Assert.Equal(["vscode", "idea"], Editors.All.Take(2).Select(e => e.Id));
        Assert.Equal("VS Code", Editors.Get(Editors.Default)?.Name);
        Assert.Equal(Editors.All.Count, Editors.All.Select(e => e.Id).Distinct().Count());
    }

    [Fact]
    public void Finds_each_install_where_it_is_and_nothing_that_isnt()
    {
        var code = Touch("local", "Programs", "Microsoft VS Code", "Code.exe");
        Touch("pf", "JetBrains", "PyCharm 2024.3", "bin", "pycharm64.exe");
        var pycharm = Touch("pf", "JetBrains", "PyCharm 2025.2", "bin", "pycharm64.exe"); // the newest wins
        var idea = Touch("local", "JetBrains", "Toolbox", "scripts", "idea.cmd"); // Toolbox only
        var vs = Touch("pf", "Microsoft Visual Studio", "2022", "Community", "Common7", "IDE", "devenv.exe");

        Assert.Equal(code, Editors.Find("vscode", Roots));
        Assert.Equal(pycharm, Editors.Find("pycharm", Roots));
        Assert.Equal(idea, Editors.Find("idea", Roots));
        Assert.Equal(vs, Editors.Find("visualstudio", Roots));
        Assert.Null(Editors.Find("cursor", Roots));
        Assert.Null(Editors.Find("rider", Roots));
        Assert.Null(Editors.Find("nope", Roots));
    }
}
