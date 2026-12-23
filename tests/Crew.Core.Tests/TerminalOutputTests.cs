using Crew.Core.Terminal;

namespace Crew.Core.Tests;

public class TerminalOutputTests
{
    private static readonly TerminalInfo Backend = new("ab12", "Run schools_backend", true, null, "schools_backend");
    private static readonly TerminalInfo Web = new("cd34", "Run schools_web", false, 1, "schools_web");
    private static readonly TerminalInfo Shell = new("ef56", "PowerShell", true, null);

    [Fact]
    public void A_terminal_belongs_to_the_deepest_project_holding_its_folder()
    {
        string[] projects = [@"C:\code\schools", @"C:\code\schools\backend", "C:/code/web/"];
        Assert.Equal("backend", TerminalOutput.ProjectOf(@"C:\code\schools\backend\app", projects));
        Assert.Equal("schools", TerminalOutput.ProjectOf(@"C:\code\schools", projects));
        Assert.Equal("web", TerminalOutput.ProjectOf(@"c:\CODE\web\src", projects));
        Assert.Null(TerminalOutput.ProjectOf(@"C:\code\schoolsX", projects)); // a prefix of the name isn't its folder
        Assert.Null(TerminalOutput.ProjectOf(null, projects));
    }

    [Fact]
    public void Terminals_are_listed_by_project_and_found_by_project_and_name()
    {
        var all = new[] { Shell, Web, Backend };
        var list = TerminalOutput.List(all);
        Assert.True(list.IndexOf("schools_backend:") < list.IndexOf("No project:"));
        Assert.Contains("cd34  Run schools_web  [ended (1)]", list);
        Assert.Equal([Backend], TerminalOutput.OfProject(all, "SCHOOLS_BACKEND"));
        Assert.Equal(Backend, TerminalOutput.Only(TerminalOutput.OfProject(all, "backend")));
        Assert.Equal(Backend, TerminalOutput.Only([Backend, Web])); // the only one running
        Assert.Null(TerminalOutput.Only([Backend, Shell]));         // two running: listed, not guessed
        Assert.Equal(Web, TerminalOutput.Find(all, "cd34"));
        Assert.Equal(Backend, TerminalOutput.Find(all, "run backend"));
    }

    [Fact]
    public void Output_is_its_last_lines_or_those_holding_the_filter_numbered()
    {
        var output = "start\nGET / 200\nGET /v1/models 404\n\nERROR boom\n\n";
        Assert.Equal("Run schools_backend (ab12, running): the last 2 of 5 lines:\n4  \n5  ERROR boom", TerminalOutput.Read(Backend, output, lines: 2));
        Assert.Equal("Run schools_backend (ab12, running): 1 of 5 lines hold \"404\":\n3  GET /v1/models 404", TerminalOutput.Read(Backend, output, filter: " 404 "));
        Assert.Equal("Run schools_backend (ab12, running): 0 of 5 lines hold \"nope\".", TerminalOutput.Read(Backend, output, filter: "nope"));
    }
}
