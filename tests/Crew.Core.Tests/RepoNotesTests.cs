using Crew.Core.Git;
using Xunit;

namespace Crew.Core.Tests;

public class RepoNotesTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "crew-notes-" + Guid.NewGuid().ToString("N")[..8], "repo-notes.json");

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_file)!, true); } catch (IOException) { }
    }

    [Fact]
    public void Notes_are_kept_per_repo_and_survive_a_restart()
    {
        var notes = new RepoNotes(_file);
        Assert.True(notes.Add(@"C:\code\shop\", "Use  IssueHub\n for issue changes."));
        Assert.False(notes.Add(@"c:\code\shop", "use issuehub for issue changes.")); // there already
        Assert.False(notes.Add(@"C:\code\shop", "   "));
        notes.Add(@"C:\code\shop", "Tests in xUnit.");
        notes.Add(@"C:\code\other", "Other repo.");

        var again = new RepoNotes(_file);
        Assert.Equal(["Use IssueHub for issue changes.", "Tests in xUnit."], again.All(@"C:\code\shop"));
        again.Remove(@"C:\code\shop", "Tests in xUnit.");
        Assert.Equal(["Use IssueHub for issue changes."], new RepoNotes(_file).All(@"C:\code\shop"));
        Assert.Empty(again.All(@"C:\code\none"));
    }

    [Fact]
    public void Remember_offers_the_answers_first_sentence()
    {
        Assert.Equal("Use IssueHub for every issue change.", RepoNotes.Suggest("## Use **IssueHub** for every issue change. It keeps views linked.\nMore."));
        Assert.Equal("Tests go in xUnit", RepoNotes.Suggest("\n- `Tests` go in xUnit\n"));
    }

    [Fact]
    public void Notes_go_with_every_question()
    {
        var state = new GitState("C:/repo", "main", false, [], [], Notes: ["Use IssueHub."]);
        var prompt = GitAssist.Prompt(state, [], "hi", DateTimeOffset.Now);
        Assert.Contains("The developer's notes for this repo (follow them):\n- Use IssueHub.", prompt.Replace("\r\n", "\n"));
    }
}
