using Crew.Core.State;
using Microsoft.Data.Sqlite;

namespace Crew.Core.Tests;

public class InboxStoreTests
{
    [Fact]
    public void A_kept_notification_returns_its_id_and_that_id_marks_only_it_read()
    {
        var cs = $"Data Source=inbox-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        using var keep = new SqliteConnection(cs);
        keep.Open();
        using var st = new StateStore(cs);
        var at = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
        var a = st.AddToast("Layla replied on X-1", "Hi", "X-1", at);
        var b = st.AddToast("Fouad moved X-2", "", "X-2", at.AddMinutes(1));
        Assert.NotEqual(a, b);

        st.MarkToastRead(a);
        var all = st.Toasts();
        Assert.True(all.Single(t => t.Id == a).Read);
        Assert.False(all.Single(t => t.Id == b).Read);
    }
}
