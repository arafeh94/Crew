using System.Text.Json.Nodes;
using Crew.App.Views;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Phone;
using Crew.Core.Settings;

namespace Crew.App.Services;

/// <summary>
/// What a phone may ask for, each through the code Crew's own button uses. The values were checked (PhoneCommands); keys and
/// ids are looked up among what Crew has, and never become a path or a command line.
/// </summary>
internal sealed partial class PhoneWork
{
    /// <summary>An area to look at again: what was just done shows there.</summary>
    public Action<PhoneArea>? PublishAgain { get; set; }

    public async Task<PhoneOutcome> RunAsync(PhoneCommand command, PhonePublisher to, CancellationToken ct)
    {
        try
        {
            return command switch
            {
                PhoneCommand.Open c => await OpenAsync(c, to, ct),
                PhoneCommand.Refresh => await RefreshAsync(ct),
                PhoneCommand.CardDone c => DoneCard(c.Id),
                PhoneCommand.IssueComment c => await IssueAsync(c.Key, async () => { await Host.PostCommentAsync(c.Key, c.Text, ct); return PhoneOutcome.Done(); }),
                PhoneCommand.IssueMove c => await IssueAsync(c.Key, () => MoveAsync(c, ct)),
                PhoneCommand.IssueAssign c => await IssueAsync(c.Key, () => AssignAsync(c, ct)),
                PhoneCommand.IssueDraft c => await DraftAsync(c, to, ct),
                PhoneCommand.IssueCreate c => await CreateAsync(c, ct),
                PhoneCommand.AskSend c => await AskAsync(c, to),
                PhoneCommand.AskAnswer c => await AnswerAsync(c),
                PhoneCommand.AskStop c => await InThreadAsync(c.ThreadId, (page, repo, _) => Task.FromResult(page.PhoneStop(repo, c.ThreadId))),
                PhoneCommand.AskUndo c => await InThreadAsync(c.ThreadId, (page, repo, _) => page.PhoneUndoAsync(repo, c.ThreadId, c.Change)),
                PhoneCommand.PrMerge c => await MergeAsync(c, to, ct),
                PhoneCommand.PrHide c => await HideAsync(c, ct),
                PhoneCommand.PrClose c => await CloseAsync(c, to, ct),
                PhoneCommand.PrStop c => await StopMergeAsync(c),
                PhoneCommand.ProjectRun c => await RunProjectAsync(c, to),
                PhoneCommand.Clock c => await ClockAsync(c),
                PhoneCommand.ChatSend c => await ChatSendAsync(c, ct),
                PhoneCommand.ChatRead c => await ChatReadAsync(c.ChatId),
                PhoneCommand.MeetingAnswer c => await AnswerMeetingAsync(c, ct),
                _ => PhoneOutcome.Failed(PhoneCommands.UpdateCrew),
            };
        }
        // What Jira, git or gh said, in their words (made safe on the way out). A lost connection goes on: the runner knows if it may have been done.
        catch (Exception ex) when (ex is JiraException or GitException or InvalidOperationException) { return PhoneOutcome.Failed(PhoneText.Error(ex.Message)); }
    }

    private Task<PhoneOutcome> OpenAsync(PhoneCommand.Open c, PhonePublisher to, CancellationToken ct) => c.Type switch
    {
        "issueText" => IssueAsync(c.Key, () => OpenIssueAsync(c.Key, to, ct)),
        "picture" => OpenPictureAsync(c.Key, to, ct),
        "prText" => OpenPrAsync(c.Key, to, ct),
        "diff" => OpenDiffAsync(c.Key, to, ct),
        "output" => OpenOutputAsync(c.Key, to),
        "turn" => OpenTurnsAsync(c.Key, to, ct),
        "files" => OpenFilesAsync(c.Key, to, ct),
        "file" => OpenFileAsync(c, to, ct),
        "board" => OpenBoardAsync(c, to, ct),
        "message" => OpenMessagesAsync(c.Key, c.Before, to, ct),
        _ => Task.FromResult(PhoneOutcome.Failed(PhoneCommands.UpdateCrew)),
    };

    private async Task<PhoneOutcome> RefreshAsync(CancellationToken ct)
    {
        RefreshClock();
        if (ChatReady) _ = TeamsChat.Instance.RefreshAsync(CancellationToken.None);
        PublishAgain?.Invoke(PhoneArea.All);
        if (!Host.IsConfigured) return PhoneOutcome.Done();
        return await Host.RefreshAsync(ct) is { Ok: false, Error: { } error } ? PhoneOutcome.Failed(error) : PhoneOutcome.Done();
    }

    // ---- Jira -------------------------------------------------------------------------------------------------------

    private static async Task<PhoneOutcome> IssueAsync(string key, Func<Task<PhoneOutcome>> work) =>
        !Host.IsConfigured ? PhoneOutcome.Failed("Connect Jira in Crew on your PC first.")
        : !KnownProject(key) ? PhoneOutcome.Failed("Crew doesn't follow this issue's project.")
        : await work();

    private static PhoneOutcome DoneCard(string id)
    {
        if (Cards().FirstOrDefault(c => TargetOf(c) == id) is not { } card) return PhoneOutcome.Done("This card was gone already.");
        Host.MarkActionDone(id, card.Action);
        return PhoneOutcome.Done();
    }

    private static async Task<PhoneOutcome> MoveAsync(PhoneCommand.IssueMove c, CancellationToken ct)
    {
        var now = await Host.Jira.TransitionsAsync(c.Key, ct);
        if (now.FirstOrDefault(t => t.Id == c.Move) is not { } move) return PhoneOutcome.Failed("This issue can't move there from where it is now.");
        await Host.TransitionAsync(c.Key, move.Name, ct, [move]);
        return PhoneOutcome.Done();
    }

    private static async Task<PhoneOutcome> AssignAsync(PhoneCommand.IssueAssign c, CancellationToken ct)
    {
        if (c.PersonId is null) { await Host.UnassignAsync(c.Key, ct); return PhoneOutcome.Done(); }
        if (Member(c.PersonId) is not { } member) return PhoneOutcome.Failed("This person isn't in your team in Crew.");
        await Host.AssignAsync(c.Key, member, ct);
        return PhoneOutcome.Done();
    }

    private static TeamMember? Member(string id) => S.Team.FirstOrDefault(m => m.AccountId == id) ?? (S.MyAccountId == id ? S.Me() ?? new TeamMember(id, S.MyName() ?? "Me") : null);

    private static async Task<PhoneOutcome> DraftAsync(PhoneCommand.IssueDraft c, PhonePublisher to, CancellationToken ct)
    {
        if (!Host.IsConfigured) return PhoneOutcome.Failed("Connect Jira in Crew on your PC first.");
        if (c.Text.Length == 0) return PhoneOutcome.Failed("Write a few words about it too.");
        var (draft, error) = await Host.DraftIssueAsync(c.Text, ct);
        if (draft is null) return PhoneOutcome.Failed(error ?? "The draft couldn't be written. Try again.");
        var type = draft.Type;
        try { type = (await Host.IssueTypeNamesAsync(draft.ProjectKey, ct)).FirstOrDefault(t => t.Equals(type, StringComparison.OrdinalIgnoreCase)) ?? type; } // as Jira writes it
        catch (Exception ex) when (ex is JiraException or HttpRequestException) { }
        to.Open(PhoneRecord.Of("draft", c.RequestId, ("title", draft.Summary), ("text", draft.Description), ("type", type), ("project", draft.ProjectKey), ("personId", draft.Assignee?.AccountId)));
        return PhoneOutcome.Done(made: c.RequestId);
    }

    private static async Task<PhoneOutcome> CreateAsync(PhoneCommand.IssueCreate c, CancellationToken ct)
    {
        if (!Host.IsConfigured) return PhoneOutcome.Failed("Connect Jira in Crew on your PC first.");
        if (!KnownProject(c.Project + "-1")) return PhoneOutcome.Failed("Crew doesn't follow this project.");
        if ((await Host.IssueTypeNamesAsync(c.Project, ct)).FirstOrDefault(t => t.Equals(c.Type, StringComparison.OrdinalIgnoreCase)) is not { } type) return PhoneOutcome.Failed("This project doesn't have this type of issue.");
        TeamMember? member = null;
        if (c.PersonId is { } id && (member = Member(id)) is null) return PhoneOutcome.Failed("This person isn't in your team in Crew.");
        string? priority = null;
        if (c.Priority is { } p && (priority = (await Host.PrioritiesAsync(ct)).FirstOrDefault(x => x.Equals(p, StringComparison.OrdinalIgnoreCase))) is null) return PhoneOutcome.Failed("Jira doesn't have this priority.");
        IReadOnlyList<UploadFile>? pictures = c.Picture is { } picture ? [new("photo.jpg", picture.Data, PhonePicture.Mime)] : null;
        var made = await Host.CreateIssueAsync(new IssueDraft(c.Project, type, member, c.Title, c.Text ?? "", c.Text ?? c.Title, null), ct, images: pictures);
        if (priority is not null)
            try { await Host.SetPriorityAsync(made.Key, priority, ct); }
            catch (Exception ex) when (ex is JiraException or HttpRequestException or OperationCanceledException) { return PhoneOutcome.Done($"{made.Key} was made, but without its priority.", made.Key); }
        return PhoneOutcome.Done(made: made.Key);
    }

    // ---- Ask Claude and the projects --------------------------------------------------------------------------------

    private const string NoGit = "Turn on the Git tab in Crew on your PC first.";

    private static async Task<PhoneOutcome> InThreadAsync(string id, Func<GitPage, string, GitThread, Task<PhoneOutcome>> work)
    {
        if (FindThread(id) is not { } at) return PhoneOutcome.Failed("This thread isn't on your PC any more.");
        return await PhoneService.OnUi(() => App.GitForPhone() is { } page ? work(page, at.Repo, at.Thread) : Task.FromResult(PhoneOutcome.Failed(NoGit)));
    }

    private async Task<PhoneOutcome> AskAsync(PhoneCommand.AskSend c, PhonePublisher to)
    {
        ModelRef? model = null;
        if (c.Model is { } id)
        {
            model = (await BuilderAgents.ModelsAsync()).Where(m => !m.IsAuto && !m.Decision).Select(m => new ModelRef(m.Provider, m.Model)).FirstOrDefault(m => m.Id == id);
            if (model is null && GitAssist.Model(S).Id != id) return PhoneOutcome.Failed("This model isn't on your PC any more. Choose another one.");
        }
        string? about = null;
        if (c.File is { } file)
        {
            if (await FindFileAsync(file, to, CancellationToken.None) is not { } at || c.ThreadId is { } its && at.Thread.Id != its) return PhoneOutcome.Failed(PhoneFileAccess.Gone);
            var (open, error) = PhoneFileAccess.Open(at.File.Repo, at.File.Path);
            if (open is null) return PhoneOutcome.Failed(error!);
            open.Dispose();
            about = RepoFileOps.Full(at.File.Repo, at.File.Path);
        }
        var text = Words(c.Text, c.Picture, about);
        if (c.ThreadId is { } thread) return await InThreadAsync(thread, (page, repo, _) => page.PhoneAskAsync(repo, thread, text, c.Mode, model));
        // A linked project's threads are kept with its first repository.
        var link = LinkOf(c.ProjectId);
        if ((link?.Repos[0] ?? RepoOf(to, c.ProjectId!)) is not { } project) return PhoneOutcome.Failed("This project isn't in Crew any more.");
        return await PhoneService.OnUi(() => App.GitForPhone() is { } page ? page.PhoneAskAsync(project, null, text, c.Mode, model, link?.Id) : Task.FromResult(PhoneOutcome.Failed(NoGit)));
    }

    /// <summary>
    /// The message as the box sends it: with a picture, its list of attached files. Such a list in the phone's own words is
    /// only words, so a phone can't have a file of this PC read by naming it.
    /// </summary>
    /// <param name="about">The project's file the message is about: found and checked on this PC.</param>
    private static string Words(string text, PhonePicture? picture, string? about = null)
    {
        text = text.Replace(AgentAttachments.Heading, "Attached files:", StringComparison.OrdinalIgnoreCase);
        if (picture is null) return about is null ? text : text + "\n\n" + AgentAttachments.Heading + "\n- " + about;
        var folder = Path.Combine(Paths.LocalState, "phone", "pictures");
        Directory.CreateDirectory(folder);
        foreach (var old in new DirectoryInfo(folder).EnumerateFiles("*.jpg").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30)).ToList())
            try { old.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".jpg");
        File.WriteAllBytes(path, picture.Data);
        return (text.Length > 0 ? text : "Look at the attached picture.") + "\n\n" + AgentAttachments.Heading + "\n- " + path + (about is null ? "" : "\n- " + about);
    }

    private static Task<PhoneOutcome> AnswerAsync(PhoneCommand.AskAnswer c) => InThreadAsync(c.ThreadId, (page, repo, thread) =>
        PhoneMap.AnswerTo(thread, c.AskId, c.Option, c.Text) is { } answer ? page.PhoneAskAsync(repo, c.ThreadId, Words(answer, null), null, null)
            : Task.FromResult(PhoneOutcome.Failed(page.PhoneWaits().ContainsKey(c.ThreadId) ? "This is a permission. Answer it in Crew on your PC." : "This question was answered already.")));

    private static async Task<PhoneOutcome> RunProjectAsync(PhoneCommand.ProjectRun c, PhonePublisher to)
    {
        if (RepoOf(to, c.Id) is not { } repo) return PhoneOutcome.Failed("This project isn't in Crew any more.");
        return await PhoneService.OnUi(() => App.GitForPhone() is not { } page ? Task.FromResult(PhoneOutcome.Failed(NoGit)) : c.Start ? page.PhoneStartAsync(repo) : page.PhoneStopRunAsync(repo));
    }
}
