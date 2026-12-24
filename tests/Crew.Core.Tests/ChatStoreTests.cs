using System.Text;
using Crew.Core.Teams;

namespace Crew.Core.Tests;

public sealed class ChatStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crew-chat-" + Guid.NewGuid().ToString("N"));
    private ChatStore Store() => new(_dir, b => Task.FromResult(b.Select(x => (byte)(x ^ 0x5A)).ToArray()), b => Task.FromResult(b.Select(x => (byte)(x ^ 0x5A)).ToArray()));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static ChatPost Post(int n, string text = "secret", int? modified = null, bool deleted = false) =>
        new($"m{n}", "c", "u", "Layla", T0.AddMinutes(n), text, false, T0.AddMinutes(modified ?? n), [new ChatFile("a.pdf", "https://x/a.pdf")], [], Deleted: deleted,
            Markup: "**secret**", Pictures: [new ChatPicture("https://graph.microsoft.com/v1.0/hostedContents/1", 3, 4)]);

    private static MessagePage First(int from, int to, DateTimeOffset? earlier) =>
        new(Enumerable.Range(from, to - from + 1).Reverse().Select(n => Post(n)).ToList(), earlier, [], [new ChatEvent("e", T0.AddMinutes(to), "Omar joined")]);

    [Fact]
    public async Task A_chat_comes_back_after_a_restart_with_nothing_readable_on_disk()
    {
        var store = Store();
        var chat = await store.OpenAsync("c");
        Assert.Null(chat.Latest(30));
        chat.Replace(First(1, 5, T0), T0);
        await store.SaveAsync(chat);
        Assert.All(Directory.GetFiles(_dir), f => Assert.DoesNotContain("secret", Encoding.UTF8.GetString(File.ReadAllBytes(f))));

        var again = await Store().OpenAsync("c");
        var page = again.Latest(30)!;
        Assert.Equal(["m5", "m4", "m3", "m2", "m1"], page.Messages.Select(m => m.Id));
        Assert.Equal("**secret**", page.Messages[0].Body);
        Assert.Equal(4, page.Messages[0].Pictures![0].Height);
        Assert.Equal("a.pdf", page.Messages[0].Files[0].Name);
        Assert.Equal(T0, page.Earlier);
        Assert.Equal(T0.AddMinutes(5), again.Since);
        Assert.Single(page.Events!);
    }

    [Fact]
    public void Changes_add_edit_and_remove_in_place()
    {
        var chat = new ChatKept("c");
        chat.Replace(First(1, 5, T0), T0);
        chat.Merge(new ChatChanges([Post(6), Post(3, "edited", 7), Post(2, modified: 8, deleted: true), Post(-5, modified: 9)], T0.AddMinutes(9), []), asked: true);
        var page = chat.Latest(30)!;
        Assert.Equal(["m6", "m5", "m4", "m3", "m1"], page.Messages.Select(m => m.Id)); // m-5 is older than the ones kept
        Assert.Equal("edited", page.Messages[3].Text);
        Assert.Equal(T0.AddMinutes(9), chat.Since);

        chat.Merge(new ChatChanges([Post(12)], T0.AddMinutes(12), []), asked: false); // heard, maybe with a gap before it
        Assert.Equal(T0.AddMinutes(9), chat.Since);
    }

    [Fact]
    public void Earlier_ones_come_from_here_first_then_from_teams()
    {
        var chat = new ChatKept("c");
        chat.Replace(First(1, 40, T0), T0);
        var page = chat.Latest(30)!;
        Assert.Equal((30, T0.AddMinutes(11)), (page.Messages.Count, page.Earlier!.Value));
        Assert.Equal(35, chat.Latest(30, from: T0.AddMinutes(6))!.Messages.Count); // back to what the view shows

        var before = chat.Earlier(page.Earlier.Value, 30)!;
        Assert.Equal((10, T0), (before.Messages.Count, before.Earlier!.Value));
        Assert.Null(chat.Earlier(before.Earlier.Value, 30)); // Teams has them
    }

    [Fact]
    public async Task Clearing_leaves_nothing_and_a_damaged_file_reads_as_none()
    {
        var store = Store();
        var chat = await store.OpenAsync("c");
        chat.Replace(First(1, 2, null), T0);
        await store.SaveAsync(chat);
        File.WriteAllText(Directory.GetFiles(_dir)[0], "junk");
        Assert.Null((await Store().OpenAsync("c")).Since);
        await store.ClearAsync();
        Assert.False(Directory.Exists(_dir));
        chat.Merge(new ChatChanges([Post(9)], T0.AddMinutes(9), []), asked: true);
        await store.SaveAsync(chat); // from before the clear: not written
        Assert.False(Directory.Exists(_dir));
    }

    [Fact]
    public async Task The_list_comes_back_and_is_not_news()
    {
        var thread = new ChatThread("c", ChatKind.OneOnOne, null, [new ChatPerson("u", "Layla", "l@x")], Post(1), true, T0, T0);
        await Store().SaveListAsync([thread]);
        var kept = await Store().ListAsync();
        Assert.Equal("Layla", kept[0].Title);
        var inbox = new ChatInbox();
        Assert.True(inbox.Show(kept));
        Assert.Equal(1, inbox.Unread);
        Assert.Empty(inbox.Update([thread with { Last = Post(5), Updated = T0.AddMinutes(5) }]));
        Assert.False(inbox.Show(kept));
    }
}
