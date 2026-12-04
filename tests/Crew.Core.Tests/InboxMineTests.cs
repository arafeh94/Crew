using Crew.Core.Changes;

namespace Crew.Core.Tests;

public class InboxMineTests
{
    private const string Me = "Mohamad Arfah Dabberni";

    [Theory]
    [InlineData("Mohammad Ahmad moved Mohamad Arfah Dabberni's INSTRUCT-433: Refined → To Do")]
    [InlineData("Mohamad Arfah Dabberni moved INSTRUCT-12: New → In Progress")]
    [InlineData("Mohamad Arfah Dabberni started INSTRUCT-12")]
    [InlineData("INSTRUCT-12 assigned to Mohamad Arfah Dabberni")]
    [InlineData("Mohamad Arfah Dabberni unassigned from INSTRUCT-12")]
    [InlineData("Layla Hammoud replied on INSTRUCT-1126")]
    public void About_me_or_answering_me_is_mine(string title) => Assert.True(InboxMine.IsMine(title, Me));

    [Theory]
    [InlineData("Mohammad Ahmad moved Fouad Abdeen's INSTRUCT-433: Refined → To Do")]
    [InlineData("Mohammad Ahmad moved INSTRUCT-891: Under Refinement → New")]
    [InlineData("Mohamad Arfah Dabberni moved Fouad Abdeen's INSTRUCT-1: A → B")]
    [InlineData("INSTRUCT-12 assigned to Fouad Abdeen")]
    [InlineData("Fouad Abdeen commented on INSTRUCT-1119")]
    [InlineData("12 team updates")]
    public void Teammates_tasks_and_others_comments_are_not(string title) => Assert.False(InboxMine.IsMine(title, Me));

    [Fact]
    public void Without_my_name_only_replies_count()
    {
        Assert.True(InboxMine.IsMine("Layla Hammoud replied on X-1", null));
        Assert.False(InboxMine.IsMine("X-1 assigned to Someone", null));
    }

    [Fact]
    public void Crew_update_is_yours_even_without_a_name() =>
        Assert.True(InboxMine.IsMine(InboxTarget.UpdateTitle, null));

    [Fact]
    public void Settings_targets_name_their_section_and_nothing_else()
    {
        Assert.Equal("settings:General", InboxTarget.Settings("General"));
        Assert.Equal("General", InboxTarget.SettingsSection(InboxTarget.Settings("General")));
        Assert.Null(InboxTarget.SettingsSection("INSTRUCT-12"));
        Assert.Null(InboxTarget.SettingsSection("pr:C:/repos/web#12"));
        Assert.Null(InboxTarget.SettingsSection("settings:"));
        Assert.Null(InboxTarget.SettingsSection(null));
    }
}
