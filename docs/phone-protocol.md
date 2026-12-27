# Crew on the phone: what Crew for Windows and Crew for Android say to each other

Both sign in with My Apps and use its SDK (`Cloud`: save, delete, changed). The PC does all the work with its own logins; the phone shows
records and sends requests. Nothing goes directly between them. The design is `Designs/crew-android/Crew Android.figcraft`.
Package `com.arafeh.crew` on both. There are no push notifications and there is no pairing step.

## Records
Every item is `{"v":1,"t":<type>,"k":<key>,"d":{...}}`, UTF-8 JSON. Times are milliseconds since 1970, UTC.
- **Item ids are not encrypted on the server**, so they say nothing: the PC uses `p_` + 32 hex of HMAC-SHA256(local random secret, `t|k`), the
  phone `r_` + a random UUID without dashes. Find records by `t` and `k`, never by item id.
- One owner per record: the PC writes every type except `phone` and `request`. Each side ignores types, fields and versions it does not know.
- A person id is the Jira account id; someone only in Teams is `teams:` + their Teams id. A day (`due`) is its 00:00 UTC: show it without a time zone.
- A field that has no value is left out, and so is an empty text or list. The PC writes a record only when its content changed. The phone keeps everything in its own database.
- An item is at most 4 MB. Until My Apps' server and SDK have that limit it is 512 KB: ask the SDK for its limit, never write the number down.
- No tokens, keys, passwords, `.env` values or local paths in any record or error message.

| t | k | d |
|---|---|---|
| `pc` | PC id | `name, version, since, seenAt, on` (`on:false` is written when Crew closes) |
| `me` | `me` | `personId, name, email, places[], place, clock:{state,since,place}, clockReady, models:[{id,name}], model, mode` (`model`, `mode`: what a new thread uses when the phone names none) |
| `person` | person id | `name, state: in/break/out, since, place, canChat` |
| `jira` | project key | `name, types:[{id,name}]` |
| `card` | card id | `title, why, issueKey, personId, reply` (`reply`: a ready comment) |
| `activity` | entry id | `issueKey, title, personId, who, text, at` (newest 200) |
| `issue` | issue key | `title, type, typeKind: bug/story/task/other, status, statusKind: todo/doing/review/blocked/done, personId, priority, due, updated, project` |
| `issueText` | issue key | `text` (Markdown; `[image: name]` or `[image]` stands where a picture is), `moves:[{id,name,to,kind}], pictures:[{ref,name,w,h}]` |
| `comment` | issue key + `/` + id | `issueKey, personId, who, at, text, pictures[]` |
| `picture` | ref, or ref + `/full` | `mime, w, h, data` (base64). Small: JPEG, longest side 480. Full: longest side 2000 |
| `draft` | request id | `title, text, type, project, personId, priority` |
| `project` | project id | `name, branch, state: running/stopped/failed, since, error, canRun` |
| `output` | project id | `lines[]` (last 200, colour codes removed), `at` |
| `thread` | thread id | `projectId, project, branch, title, state: working/asks/done/failed, status, since, updated, mode: auto/readonly, model` (`since`: when it was last asked something; `asks` without an open `ask` in its turns: it waits for a permission, which is answered on the PC only, and `status` is the sentence that says so. `ask.stop` still works) |
| `turn` | thread id + `/` + n | `threadId, n` (grows, but numbers can be missing)`, by: me/claude, text, at, steps[], seconds, changes:[{id,title,files:[{ref,name,folder,added,removed}],added,removed,undone}]` (`files` is only their number when the list doesn't fit)`, ask:{id,text,options:[{id,title,why}],answered}, done, error` |
| `pr` | repo + `#` + number | `repo, number, title, from, into, head` (the newest commit)`, personId, who, draft, state: open/merged/closed, checks: passed/failed/running/none, conflicts, reviews:[{who,state: waiting/commented/changes/approved/again}], added, removed, updated, forMe, mine, merges[]` |
| `prText` | pr key | `summary, files:[{ref,name,folder,added,removed}]` |
| `diff` | ref (of a pull request's file or a change's) | `name, hunks:[{head,lines:[[kind,old,new,text]]}], cut` (kind ` `, `+`, `-`; `cut:true` when only the start fits) |
| `chat` | chat id | `name, group, personIds[], last, lastWho, at, unread` |
| `message` | chat id + `/` + id | `chatId, personId, who, mine, at, text, pictures[], files:[{name}], issueKeys[], requestId` |
| `meeting` | event id | `title, from, to, allDay, by, people, place, text, join, answer: none/accepted/maybe/declined/organizer, cancelled` (7 days back, 30 ahead) |
| `result` | request id | `state: working/done/failed/late/unsure, text, at, ref` (`ref`: what was made, such as an issue key or a thread id) |
| `phone` | phone id | `name, version, seenAt, looking:{t,k}` |
| `request` | request id | `do, args, phoneId, madeAt, until` |

**What is there without asking:** pc, me, person, jira, card, activity, issue, project, thread, pr (open, plus merged in the last 7 days), chat, meeting; issueText
and comments of the person's own open issues; turns of the 30 threads changed last; the newest 30 messages of the 30 chats changed last.
Everything else comes after `open`. What came after `open` leaves 7 days after it was last opened (results after 1 day); `open` brings it back.

## Is the PC there?
The phone writes its `phone` record when it comes to the screen, when `looking` changes and every 60 seconds while it is on the screen. The PC answers each one by
writing `pc`. So the PC writes no heartbeat while nobody looks. The phone calls the PC off when `on` is false, or 20 seconds after its own
`phone` record was sent without a newer `pc`. Then people's marks are replaced by "as of 9:52". Live parts (a turn being written, output) are
sent at most once a second, and only while a phone looks at them (`looking`: `thread` + thread id, `output` + project id); otherwise only when they are finished.

## Requests
1. The phone saves `request` and shows it as waiting. Cancel = delete it, while there is no `result`.
2. The PC checks `until` against its own clock (late: `result.state = late`), then writes the request id to its **own disk before doing anything**.
   An id that is already on disk is never done again. If Crew stopped in the middle, the result is `unsure` with a text that says what to check.
3. It writes `result` (`working` when it takes over 2 seconds, then `done` or `failed` with a sentence for the person), then deletes the request.
   `ask.send` in a thread that works is not refused: it is next in that thread, `working` with a text that says so, and `done` once Claude got it. Other requests go on meanwhile.
4. The changed records follow by themselves. The phone may show the change at once and takes it back when the result is not `done`.

| do | args | until |
|---|---|---|
| `open` | `t, k`: issueText (with its comments), picture (`ref` or `ref/full`), prText, diff (`ref`), output (project id), turn (thread id: all its turns), message (chat id; with `before`, a time: the 30 messages before it) | 2 min |
| `refresh` | | 2 min |
| `card.done` | `id` | 60 min |
| `issue.comment` | `key, text` (`@name` as on the PC) | 60 min |
| `issue.move` | `key, move` | 60 min |
| `issue.assign` | `key, personId` (none: unassigned) | 60 min |
| `issue.draft` | `text, picture` (request-side JPEG in base64, longest side 1600) | 10 min |
| `issue.create` | `title, text, type, project, personId, priority, picture` | 60 min |
| `ask.send` | `threadId` (none: new), `projectId, text, mode, model, picture` | 10 min |
| `ask.answer` | `threadId, askId, option` or `text` | 60 min |
| `ask.stop` | `threadId` | 2 min |
| `ask.undo` | `threadId, change` | 2 min |
| `pr.merge` | `key, way: merge/squash/rebase, head` (the commit the phone showed; another one: refused) | 1 min |
| `project.start`, `project.stop` | `id` (only the run that is set up on the PC; the phone never sends a command line) | 1 min |
| `clock.in` | `place` | 30 s |
| `clock.break`, `clock.back`, `clock.out` | | 30 s |
| `chat.send` | `chatId` or `personId, text, picture` | 10 min |
| `chat.read` | `chatId` | 60 min |
| `meeting.answer` | `id, answer: accept/maybe/decline` | 60 min |

`clock.*`, `pr.merge` and `project.*` are **not sent at all** while the PC is off: the button says so, and for the clock the phone offers Teams.
A `do` the PC does not know gives `failed`: "Update Crew on your PC."

## Turning it on
My Apps is optional: Crew for Windows installs, starts and works fully without it, never asks for it, and while this is off makes nothing for it (no SDK, files, network).

Crew on the PC: Settings, **Phone**, off until the person signs in with My Apps there. One PC serves the phone: the one turned on last (`pc` with the newest
`since`); the other says so in its settings and stops. When a new `phone` appears, Crew shows "Crew was opened on <name>"
with a button to the account in My Apps, where a device is signed out for real.
