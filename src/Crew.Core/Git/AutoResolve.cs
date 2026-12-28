namespace Crew.Core.Git;

/// <summary>A pull request whose conflicts with its base an agent resolves: where it is and what conflicts.</summary>
public sealed record AutoResolveJob(string Repo, int Number, string Title, string Head, string Base, IReadOnlyList<string> Files)
{
    public string Branch => AutoResolve.Branch(Number);
    public string Folder => AutoResolve.Folder(Repo, Number);
}

/// <summary>
/// Auto resolve (the conflicts menu of a pull request): an agent in a terminal makes crew/resolve-&lt;n&gt; from the pull
/// request's branch in a folder of its own, merges the base into it, resolves what doesn't need the author and asks
/// on the pull request about the rest (comments marked as Claude's, severity "conflict"). Resume continues on that
/// branch with the answers; once nothing is left it commits, pushes the result to the pull request's branch on
/// origin and removes the branch and its folder. While the branch exists, the menu offers Resume.
/// </summary>
public static class AutoResolve
{
    /// <summary>The severity of the questions it asks on the pull request (shown as "Question").</summary>
    public const string Severity = "conflict";

    public static string Branch(int pr) => $"crew/resolve-{pr}";

    /// <summary>Next to the repo: "C:\src\schools_backend-resolve-142", so the user's checkout is never touched.</summary>
    public static string Folder(string repo, int pr)
    {
        var dir = repo.TrimEnd('\\', '/');
        return Path.Combine(Path.GetDirectoryName(dir) ?? dir, Path.GetFileName(dir) + "-resolve-" + pr);
    }

    /// <summary>Questions it asked that someone answered and it hasn't acted on yet: the thread's last word isn't Claude's.</summary>
    public static int Waiting(IEnumerable<ReviewThread> threads) =>
        threads.Count(t => !t.Resolved && t.Notes.Count > 1 && t.Notes[0].Claude && t.Notes[0].Severity == Severity && !t.Notes[^1].Claude);

    /// <summary>Questions it asked that are still open (answered or not).</summary>
    public static int Asked(IEnumerable<ReviewThread> threads) =>
        threads.Count(t => !t.Resolved && t.Notes.Count > 0 && t.Notes[0].Claude && t.Notes[0].Severity == Severity);

    public static string Title(int pr) => $"Auto resolve #{pr}";

    /// <summary>The first message of a new run: make the branch, merge, resolve, ask, and finish if nothing is left.</summary>
    public static string StartPrompt(AutoResolveJob j) => $$"""
        Resolve the merge conflicts of pull request #{{j.Number}} ("{{j.Title}}") in {{j.Repo}}: GitHub can't merge {{j.Head}} into {{j.Base}}.
        Conflicting files: {{string.Join(", ", j.Files)}}.

        Steps (print one short line per step, as below):
        1. git fetch origin, then make a folder of your own on a new branch: git worktree add "{{j.Folder}}" -b {{j.Branch}} origin/{{j.Head}}
           Work only in "{{j.Folder}}" from now on. Never change "{{j.Repo}}" or the branch checked out there.
        2. In it: git -c merge.conflictStyle=zdiff3 merge --no-ff --no-commit origin/{{j.Base}}
           (zdiff3: each conflict also shows the lines as they were when the branch left {{j.Base}}, between ||||||| and =======,
           so you can see what each side changed: a line only one side has may be its addition or the other side's deletion)
        {{Resolving(j)}}
        """;

    /// <summary>The first message of Resume: read the answers on the pull request, act on them, and finish if nothing is left.</summary>
    public static string ResumePrompt(AutoResolveJob j) => $$"""
        Continue resolving the merge conflicts of pull request #{{j.Number}} ("{{j.Title}}"): {{j.Base}} merged into {{j.Head}} on the branch {{j.Branch}}, in "{{j.Folder}}".

        Steps (print one short line per step, as below):
        1. If "{{j.Folder}}" doesn't exist: git worktree add "{{j.Folder}}" {{j.Branch}}. Work only there. Never change "{{j.Repo}}" or the branch checked out there.
        2. If no merge is in progress there and origin/{{j.Base}} isn't merged yet: git fetch origin, then git -c merge.conflictStyle=zdiff3 merge --no-ff --no-commit origin/{{j.Base}}.
           Read your questions on the pull request and their replies: gh api "repos/{owner}/{repo}/pulls/{{j.Number}}/comments" --paginate
           (yours hold "crew-review severity={{Severity}}"; replies have in_reply_to_id). For each answered one, resolve that conflict as the
           answer says, git add the file, and reply in the thread with what you did (body as in step 4, severity=answer, no line):
           gh api "repos/{owner}/{repo}/pulls/{{j.Number}}/comments/<comment id>/replies" -F body=@<file>. Print: ✓ <file>: <what you did>
           If an answer is unclear, ask again in that thread and leave the file conflicting.
        {{Resolving(j)}}
        """;

    private static string Resolving(AutoResolveJob j) => $$"""
        3. For each file still conflicting (git diff --name-only --diff-filter=U): when the right result is clear without the author
           (both sides' changes can be kept, imports, formatting, a rename on one side and an edit on the other, one side plainly replacing
           the other), resolve it, check the file still reads correctly, and git add it. Print: ✓ <file>: <what you did>
        4. When a conflict needs the author's decision (both sides changed the same behaviour in different ways), don't guess. Ask on the
           pull request, at the conflicting lines of {{j.Head}}'s side, with this body written to a temporary file (UTF-8):
               **Crew AI** · Question

               Conflict with {{j.Base}} in <file>, lines <a>–<b>: <what {{j.Base}} does> ; <what {{j.Head}} does>. <the question, with the options>
               Reply here, then pick Resume in Crew.

               <!-- crew-review severity={{Severity}} line=<a> -->
           Post it with: gh api "repos/{owner}/{repo}/pulls/{{j.Number}}/comments" -F body=@<file> -f commit_id=<gh pr view {{j.Number}} --json headRefOid -q .headRefOid> -f path=<file> -F line=<a> -f side=RIGHT
           If GitHub refuses the line (it isn't in the pull request's diff), post it on the file instead: the same call with -f subject_type=file and without line and side.
           Don't ask again about a conflict you already asked about. Print: ? <file>: <why>. Asked you on #{{j.Number}}.
        5. If any file is still conflicting: leave the merge in progress (no commit), then print
           ● <resolved> of <total> resolved and staged on {{j.Branch}}. Waiting on <n> answer(s): reply on the PR, then Resume in Crew.
           and stop.
        6. When nothing is conflicting: git commit --no-edit, then git push origin {{j.Branch}}:{{j.Head}}
           (if that's refused because {{j.Head}} moved: git fetch origin, git merge origin/{{j.Head}}, resolve the same way, push again).
           Then bring the local branch along without touching anyone's work: if {{j.Head}} is checked out in "{{j.Repo}}" and that folder has
           no changes, git -C "{{j.Repo}}" merge --ff-only origin/{{j.Head}}; if it isn't checked out anywhere, git -C "{{j.Repo}}" fetch origin {{j.Head}}:{{j.Head}}.
           Finally clean up from "{{j.Repo}}": git worktree remove "{{j.Folder}}" and git branch -D {{j.Branch}}, and print
           ✓ {{j.Base}} merged into {{j.Head}} and pushed to origin.
        """;
}
