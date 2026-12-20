using System.Text.Json;
using Crew.Core.Settings;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>The project's Run command: the one ▶ in the Git tab's Files runs.</summary>
public class ProjectRunTests
{
    [Fact]
    public void The_project_s_own_run_command_wins()
    {
        var commands = new List<ProjectCommand>
        {
            new() { Project = ProjectCommand.CurrentProject, Title = "Any", Command = "make run", Run = true },
            new() { Project = @"C:\Repo\", Title = "Tests", Command = "pytest" },
            new() { Project = @"c:/repo", Title = "Serve", Command = "python manage.py runserver", Run = true },
        };

        Assert.Equal("Serve", ProjectCommand.RunFor(commands, @"C:\Repo")?.Title);
    }

    [Fact]
    public void Another_project_takes_the_one_marked_for_any_project()
    {
        var commands = new List<ProjectCommand>
        {
            new() { Project = @"C:\Repo", Title = "Serve", Command = "python manage.py runserver", Run = true },
            new() { Project = ProjectCommand.CurrentProject, Title = "Any", Command = "make run", Run = true },
        };

        Assert.Equal("Any", ProjectCommand.RunFor(commands, @"C:\Other")?.Title);
    }

    [Fact]
    public void None_marked_or_empty_is_no_run_command()
    {
        var commands = new List<ProjectCommand>
        {
            new() { Project = @"C:\Repo", Title = "Tests", Command = "pytest" },
            new() { Project = @"C:\Repo", Title = "Empty", Command = "", Run = true }, // a shell with no command isn't runnable
        };

        Assert.Null(ProjectCommand.RunFor(commands, @"C:\Repo"));
        Assert.Null(ProjectCommand.RunFor([], @"C:\Repo"));
    }

    [Fact]
    public void Run_is_saved_and_kept_when_the_command_moves_to_a_project()
    {
        var c = new ProjectCommand { Project = ProjectCommand.CurrentProject, Title = "Serve", Command = "npm start", Run = true };

        var back = JsonSerializer.Deserialize<ProjectCommand>(JsonSerializer.Serialize(c))!;
        var moved = c.In(@"C:\Repo");

        Assert.True(back.Run);
        Assert.True(moved.Run);
        Assert.Equal(@"C:\Repo", moved.Project);
    }
}
