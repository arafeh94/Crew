using Crew.Core.Teams;
using Xunit;

namespace Crew.Core.Tests;

public class MeetingInviteTests
{
    [Fact]
    public void A_teams_invite_keeps_only_what_the_sender_wrote()
    {
        var body = "Let's go over the release plan.\r\n\r\n________________________________________________________________________________\r\n"
            + "Microsoft Teams meeting\r\nJoin: https://teams.microsoft.com/meet/32841412345?p=abc\r\nMeeting ID: 328 414 123 45\r\nPasscode: ab12cd\r\n"
            + "________________________________\r\nNeed help? | System reference\r\nFor organizers: Meeting options | Reset dial-in PIN";
        Assert.Equal("Let's go over the release plan.", MeetingInvite.Strip(body));
    }

    [Fact]
    public void A_teams_invite_with_nothing_else_leaves_nothing()
    {
        // As Graph's bodyPreview gives it: one line, the rule and the block run together.
        var body = "________________________________________________________________________________ Microsoft Teams meeting Join: https://teams.microsoft.com/meet/328414 Meeting ID: 328 414 Passcode: x";
        Assert.Equal("", MeetingInvite.Strip(body));
        Assert.Equal("", MeetingInvite.Strip("Microsoft Teams meeting Join on your computer, mobile app or room device Click here to join the meeting"));
    }

    [Fact]
    public void A_zoom_invite_is_cut_where_zoom_starts()
    {
        var body = "Agenda: QA sign-off\n\nMouhamad Arafeh is inviting you to a scheduled Zoom meeting.\n\nJoin Zoom Meeting\nhttps://us02web.zoom.us/j/81234567890?pwd=abc\n\nMeeting ID: 812 3456 7890\nOne tap mobile";
        Assert.Equal("Agenda: QA sign-off", MeetingInvite.Strip(body));
        Assert.Equal("Bring the numbers", MeetingInvite.Strip("Bring the numbers\nhttps://zoom.us/j/81234567890"));
    }

    [Fact]
    public void A_google_meet_invite_is_cut_where_meet_starts()
    {
        var body = "Weekly sync\n-::~:~::~:~:~:~:~:~::~:~::-\nJoin with Google Meet: https://meet.google.com/abc-defg-hij\nJoin by phone\n(US) +1 555-0100";
        Assert.Equal("Weekly sync", MeetingInvite.Strip(body));
    }

    [Fact]
    public void Plain_text_and_nothing_stay_as_they_are()
    {
        Assert.Equal("Room 4, bring laptops", MeetingInvite.Strip("  Room 4, bring laptops \n"));
        Assert.Equal("", MeetingInvite.Strip(null));
        Assert.Equal("", MeetingInvite.Strip("   "));
        Assert.Equal("Join us for cake", MeetingInvite.Strip("Join us for cake")); // "Join" alone isn't the block
    }
}
