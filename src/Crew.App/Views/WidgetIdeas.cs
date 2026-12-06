namespace Crew.App.Views;

/// <summary>
/// Ideas for the widget builder's rolling example chips: a few words on the chip, and the request a click puts in the
/// box. Each request says what to build with what a widget has (crew.context, crew.jira, crew.ask, crew.storage,
/// crew.buttons, the + AWS logs and + Local folder chips), so the builder can make it without asking.
/// </summary>
internal static class WidgetIdeas
{
    /// <param name="Label">On the chip: a few words.</param>
    /// <param name="Prompt">In the box after a click: what to build, from which data, and how it behaves.</param>
    public sealed record Idea(string Label, string Prompt)
    {
        /// <summary>Works on AWS logs: its request names the + AWS logs chip, which a click on it turns on.</summary>
        public bool NeedsAws => Prompt.Contains("+ AWS logs", StringComparison.Ordinal);
        /// <summary>Works on a folder: its request names the + Local folder chip, which a click on it asks for.</summary>
        public bool NeedsFolder => Prompt.Contains("+ Local folder", StringComparison.Ordinal);
    }

    public static readonly IReadOnlyList<Idea> All =
    [
        // Team rituals
        new("Stand-up timer for the team",
            "A stand-up timer that goes through my team (crew.context().team) one person at a time, in a shuffled order. " +
            "Show the speaker's name, a 2-minute countdown ring and their in-progress issues; clicking an issue opens it with crew.openIssue. " +
            "Next, Skip and Pause buttons, a gentle colour change in the last 15 seconds, and a total time at the end. " +
            "Remember the time per person and the last order with crew.storage."),
        new("Planning poker on an issue",
            "Planning poker for one Jira issue: I pick an issue from the board (crew.context().board.issues) or type a key. " +
            "Each teammate clicks a Fibonacci card (1, 2, 3, 5, 8, 13, ?) and the widget posts the vote as a comment with crew.comment, prefixed \"[poker]\". " +
            "It reads the issue's comments with crew.jira, hides votes until everyone on crew.context().team has voted or I press Reveal, " +
            "then shows the spread and the median, and offers to set Story Points on the issue with crew.jira after I confirm."),
        new("Sprint retro board",
            "A retro board with three columns: Went well, To improve, Try next. " +
            "Seed it with the issues completed in the active sprint (crew.jira JQL: sprint in openSprints() AND statusCategory = Done) as small chips I can drag into a column. " +
            "Notes are kept with crew.storage. When we're done, Post summary writes the board as a comment on an issue I pick, with crew.comment, after a confirm."),
        new("Who's on what right now",
            "A team overview: one card per person in crew.context().team with their in-progress issues. " +
            "For each issue show how long it has been in its current status (from the issue changelog via crew.jira, GET /rest/api/3/issue/{key}?expand=changelog), " +
            "and flag anything stuck for more than 3 days. Clicking an issue opens it with crew.openIssue. Refresh when the widget is shown."),
        new("Sprint demo checklist",
            "A demo prep checklist for the active sprint: list the done stories (crew.jira JQL: sprint in openSprints() AND statusCategory = Done AND type = Story), " +
            "each with a checkbox for \"demo ready\", an owner from crew.context().team and a demo order I can drag. " +
            "Keep it with crew.storage per sprint, and show a progress bar for how many are ready."),
        new("Release day countdown",
            "A countdown to the next release: pick a Jira fix version (crew.jira GET /rest/api/3/project/{key}/versions for a project from crew.jiraProjects()). " +
            "Show days left until its release date, the share of its issues that are done, and the open ones grouped by status, blockers first. " +
            "Clicking an issue opens it with crew.openIssue."),

        // Jira views
        new("Blocked issues radar",
            "List every blocked or flagged issue in my Crew projects (crew.jira JQL: project in (...from crew.jiraProjects()) AND (status = Blocked OR flagged = Impediment) AND statusCategory != Done), oldest first. " +
            "Show key, summary, assignee and how many days it has been blocked. Clicking a row opens it with crew.openIssue. " +
            "Refresh when the board changes (the boardChanged event), and send a crew.notify when an issue newly becomes blocked."),
        new("Unassigned bug triage",
            "A triage queue of unassigned bugs in my projects (crew.jira JQL: type = Bug AND assignee is EMPTY AND statusCategory != Done ORDER BY priority DESC, created ASC). " +
            "Each row shows priority, age and summary, with a person picker built from crew.context().team. " +
            "Picking a person assigns the bug through crew.jira (PUT /rest/api/3/issue/{key}/assignee) after a confirm, and the row leaves the list."),
        new("QA queue, oldest first",
            "The issues waiting for QA: use the status filters from crew.context().statusFilters (one named like QA or Testing), or let me pick statuses once and keep them with crew.storage. " +
            "Sort by how long each issue has waited in that status, show who moved it there, and add a Take it button that assigns it to me (crew.context().user.accountId) through crew.jira. " +
            "Clicking a row opens the issue in Crew."),
        new("Stale tickets sweeper",
            "Find issues in my projects not updated for 14 days or more and still open (crew.jira JQL: updated <= -14d AND statusCategory != Done). " +
            "Group them by assignee, newest staleness last. Each has Nudge, which posts a short friendly comment with crew.comment after a confirm, " +
            "and Open, which opens it in Crew. Let me change the 14 days and keep it with crew.storage."),
        new("Bug heatmap by component",
            "A heatmap of bugs created in the last 30 days in my projects (crew.jira JQL: type = Bug AND created >= -30d): rows are components, columns are priorities, " +
            "and each cell's shade shows the count, using the theme's CSS colours. Clicking a cell lists its bugs underneath, and clicking a bug opens it with crew.openIssue."),
        new("Reopened bugs tracker",
            "Track bugs that came back: crew.jira JQL type = Bug AND status CHANGED FROM Done DURING (-30d, now()). " +
            "Show each with how many times it was reopened (from its changelog), the person who reopened it and the current assignee. " +
            "A small trend line of reopens per week at the top. Rows open the issue in Crew."),
        new("Mentions I haven't answered",
            "Collect comments that mention me: read crew.context().notifications for comment notifications, then check each issue's comments with crew.jira " +
            "to see whether I replied after the mention. List the unanswered ones, newest first, with the comment text and the issue key. " +
            "Reply opens a box that posts my answer with crew.comment; Open opens the issue. Put a Mentions button in the title bar with crew.buttons."),
        new("Subtask progress on cards",
            "Add a button on each issue row of Home's board (crew.buttons, place \"card\") that opens this widget on that issue. " +
            "The widget shows the issue's subtasks (crew.jira GET /rest/api/3/issue/{key}) as a checklist with their status and assignee, a progress bar, " +
            "and a quick Move to done for a subtask after a confirm."),

        // Reports
        new("What I shipped this week",
            "A weekly report of what I finished: crew.jira JQL assignee = currentUser() AND resolved >= startOfWeek(), grouped by epic. " +
            "Summarise it with crew.ask into three to five plain bullet points I could paste into a status update, with a Copy button. " +
            "Let me pick last week too. Keep the last summary with crew.storage."),
        new("Sprint report in one click",
            "A sprint report for the active sprint of a board I pick (crew.jira /rest/agile/1.0/board, then /board/{id}/sprint?state=active and its issues): " +
            "done, not done, and added after the sprint started, with story points for each group. " +
            "A Summarise button asks crew.ask for a short paragraph, and Post sends the report as a comment on an issue I choose, after a confirm."),
        new("Sprint burndown chart",
            "A burndown chart for the active sprint of a board I pick (crew.jira Agile API: /rest/agile/1.0/board/{id}/sprint?state=active and /sprint/{id}/issue). " +
            "Draw remaining story points per day as an SVG line with the ideal line dashed, using the theme's CSS colours. " +
            "Hovering a day shows what was completed that day. Remember the board with crew.storage."),
        new("Team workload balance",
            "Show how the open work is spread across my team: for each person in crew.context().team, count their open issues and sum the story points " +
            "(crew.jira JQL: assignee = {accountId} AND statusCategory != Done). Draw horizontal bars, highlight anyone well above the team average, " +
            "and clicking a bar lists that person's issues."),
        new("Bugs found vs fixed",
            "A chart of bugs created versus bugs resolved per week for the last 8 weeks in my projects (crew.jira JQL with created and resolved date ranges). " +
            "Two lines in the theme's colours, the net change per week underneath, and a one-line verdict: is the backlog growing or shrinking."),
        new("Cycle time by issue type",
            "Measure cycle time: for the last 50 issues resolved in my projects, read each changelog with crew.jira and compute the time from first In Progress to Done. " +
            "Show the median and 85th percentile per issue type, and a small histogram. Cache the results with crew.storage so it opens fast."),

        // AWS and devops
        new("Show failed ECS deploys",
            "Watch the CloudWatch log group I add with + AWS logs for failed ECS deployments: stopped tasks, failed health checks and rollbacks. " +
            "List each failure with time, service, task and the reason line, newest first, and poll every minute while the widget is shown. " +
            "Report bug opens crew.reportBug with the log lines in a code block. Send a crew.notify when a new failure appears."),
        new("Error spikes in my logs",
            "Chart errors in the log group I add with + AWS logs: count lines containing ERROR or Exception per 5 minutes over the last 6 hours and draw a sparkline. " +
            "Mark spikes above twice the hour's average and send a crew.notify for a new spike. Clicking a bar shows the matching log lines."),
        new("Top errors this morning",
            "Group today's errors from the log group I add with + AWS logs by message pattern (numbers, ids and timestamps replaced), " +
            "and list the patterns by count with first seen, last seen and one sample line. " +
            "Report bug opens crew.reportBug with the pattern, the count and three sample lines."),
        new("Trace a request ID",
            "Paste a request or correlation ID and search the log group I add with + AWS logs for it (FilterLogEvents over the last 24 hours). " +
            "Show every matching line as a timeline with timestamps, highlight errors, and let me copy the whole trace or open any line in full."),
        new("Test results from a folder",
            "Read test results from the folder I add with + Local folder: list its JUnit XML and .trx files with crew.listFiles and load them with fetch. " +
            "Show passed, failed and skipped counts for the newest run, the failing tests with their messages, and the tests that started failing since the run before. " +
            "Report bug opens crew.reportBug for a failing test with its message and stack trace."),

        // Personal focus
        new("Pomodoro linked to my ticket",
            "A Pomodoro timer tied to the issue I'm focused on (crew.context().focusedIssue, or one I pick from my open issues): 25 minutes of work, 5 of break. " +
            "Count sessions per issue with crew.storage, pause when I start a break or clock out (the break and clockOut events), and send a crew.notify when a session ends. " +
            "After a session, offer to log the time to the issue as a Jira worklog with crew.jira."),
        new("My top three for today",
            "Let me pick three of my open issues (crew.jira JQL: assignee = currentUser() AND statusCategory != Done) as today's focus, shown as big cards with a checkbox. " +
            "Unfinished ones carry over to tomorrow, kept with crew.storage. When I clock in (the clockIn event) and haven't picked yet, remind me with crew.notify."),
        new("End-of-day wrap-up",
            "When I clock out (the clockOut event), or when I press Wrap up, list the issues I worked on today (crew.jira JQL: assignee = currentUser() AND updated >= startOfDay()) " +
            "and my clocked hours from crew.context().clock. Ask crew.ask for a short end-of-day note: done, in progress, blocked. Copy button; keep the last 10 notes with crew.storage."),
        new("Log time from any issue",
            "Put a Log time button on every issue header with crew.buttons (place \"issue\"). Clicking it opens this widget on that issue with quick picks " +
            "(15m, 30m, 1h, 2h) and a note, and adds a Jira worklog with crew.jira (POST /rest/api/3/issue/{key}/worklog). " +
            "Show today's logged total per issue underneath."),

        // A few fun ones
        new("Days without a blocker",
            "A big \"days without a blocker\" counter for my projects: find the most recent issue created with priority Highest or Blocker (crew.jira JQL) " +
            "and count the days since. Show the record streak, kept with crew.storage, and a small confetti burst on each new 7-day milestone."),
        new("Guess who fixed it",
            "A quick team game: show the summary of a random issue resolved in the last 60 days in my projects, and four names from crew.context().team. " +
            "I guess who resolved it; reveal the answer with the issue key (clickable, opens in Crew). Keep my score and best streak with crew.storage."),
        new("A haiku for my ticket",
            "Write a haiku about the issue I'm focused on (crew.context().focusedIssue, or my most recently updated issue) with crew.ask, " +
            "shown in large, calm type with the issue key underneath. New haiku and Copy buttons, and a fresh one each time the focused issue changes."),
    ];
}
