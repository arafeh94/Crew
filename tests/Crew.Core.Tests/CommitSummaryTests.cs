using Crew.Core.Git;
using Xunit;

namespace Crew.Core.Tests;

public class CommitSummaryTests
{
    [Fact]
    public void Names_the_files_by_what_happened_to_them()
    {
        Assert.Equal("Update 2026-12-21_04-42-44.sql and marwa.psu, add dev.sql", CommitSummary.Default(
        [
            new("db/2026-12-21_04-42-44.sql", "M"),
            new("dev.sql", "A"),
            new("notes/marwa.psu", "M"),
        ]));
        Assert.Equal("Add plan.psu", CommitSummary.Default([new("plan.psu", "?", Untracked: true)]));
        Assert.Equal("Rename a.cs to b.cs, delete old.txt", CommitSummary.Default([new("old.txt", "D"), new("src/b.cs", "R", From: "src/a.cs")]));
        Assert.Equal("", CommitSummary.Default([]));
    }

    [Fact]
    public void Counts_when_the_names_run_long()
    {
        Assert.Equal("Update 4 files", CommitSummary.Default([new("a", "M"), new("b", "M"), new("c", "M"), new("d", "M")]));
        var longNames = Enumerable.Range(0, 3).Select(i => new WorkChange($"a_very_long_file_name_number_{i}.cs", "M")).Append(new WorkChange("new.cs", "A")).ToList();
        var summary = CommitSummary.Default(longNames);
        Assert.Equal("Update 3 files, add 1 file", summary);
        Assert.True(summary.Length <= CommitSummary.MaxLength);
    }
}
