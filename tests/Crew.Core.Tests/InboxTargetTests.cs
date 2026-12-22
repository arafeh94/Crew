using Crew.Core.Changes;
using Xunit;

namespace Crew.Core.Tests;

public class InboxTargetTests
{
    [Fact]
    public void A_thread_target_round_trips_with_a_windows_repo_path()
    {
        var target = InboxTarget.Thread(@"C:\code\shop", "t-42");
        Assert.Equal(@"thread:t-42|C:\code\shop", target);
        Assert.Equal((@"C:\code\shop", "t-42"), InboxTarget.ParseThread(target));
        Assert.Null(InboxTarget.ParseThread("SHOP-12"));
        Assert.Null(InboxTarget.ParseThread("thread:|C:\\x"));
        Assert.Null(InboxTarget.ParseThread("thread:t-1|"));
        Assert.Null(InboxTarget.SettingsSection(target));
    }
}
