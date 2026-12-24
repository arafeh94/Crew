// Self-evaluation: the form's content (from the Self-evaluation form) and its pure logic: the answers as JSON, the
// two people they go to, and the Teams messages that carry them. index.html loads it; so does
// node --test tests/widgets/self-evaluation.test.js.
(function (root, factory) {
  const m = factory();
  if (typeof module === "object" && module.exports) module.exports = m; else root.SelfEval = m;
})(this, function () {
"use strict";

const FORMS = {
  dev: [
    ["Delivering work", [
      ["q08", "Completes small, well-defined tasks with guidance"],
      ["q39", "Delivers tasks and bug fixes with light guidance"],
      ["q17", "Delivers small features end to end from a clear spec"],
      ["q31", "Delivers features independently from a clear requirement and design"],
      ["q44", "Owns a component, including its quality"],
      ["q03", "Supports own features after release: fixes bugs and follow-ups"],
      ["q26", "Owns a project end to end: design, delivery, quality"],
      ["q12", "Leads delivery of a feature that needs more than one engineer"],
      ["q50", "Owns a system across several projects"],
    ]],
    ["Planning and estimating", [
      ["q35", "Estimates reliably and flags delays early"],
      ["q06", "Breaks own work into tasks and gives rough estimates"],
      ["q19", "Turns unclear problems into clear tasks"],
    ]],
    ["Code quality and reviews", [
      ["q01", "Follows the team's coding standards and Git workflow"],
      ["q23", "Writes basic tests for own code"],
      ["q10", "Acts on review feedback and rarely repeats a mistake"],
      ["q28", "Covers own changes with meaningful tests"],
      ["q41", "Gives useful code reviews to peers"],
      ["q14", "Work passes review with little rework"],
      ["q52", "Sets the engineering rules and makes sure they are followed"],
      ["q33", "Is a trusted reviewer of others' code"],
      ["q46", "Raises the team's engineering practices"],
    ]],
    ["Debugging and production", [
      ["q37", "Debugs common issues without help"],
      ["q29", "Finds their way around their part of the code alone"],
      ["q05", "Resolves production issues in own area"],
      ["q16", "Improves the reliability, performance or cost of own system"],
      ["q49", "Solves the team's hardest technical problems"],
    ]],
    ["Design and architecture", [
      ["q24", "Proposes the technical design for own features"],
      ["q42", "Compares technical options and explains why one is better"],
      ["q09", "Documents design decisions"],
      ["q36", "Sets the technical direction for a team"],
      ["q18", "Contributes to project-level design decisions"],
      ["q51", "Owns architecture across the product"],
      ["q02", "Others rely on their judgment in design reviews"],
      ["q30", "Leads build, buy and platform decisions"],
    ]],
    ["Communication and collaboration", [
      ["q07", "Asks for help early instead of staying blocked"],
      ["q20", "Knows when to ask for help with design or with other systems"],
      ["q38", "Reports status and risks to stakeholders directly"],
      ["q27", "Handles work that touches other systems or teams"],
      ["q15", "Influences decisions in other teams"],
      ["q34", "Represents engineering to clients and partners"],
    ]],
    ["Mentoring and leadership", [
      ["q22", "Onboards new engineers to their area"],
      ["q40", "Mentors mid-level engineers"],
      ["q11", "Guides junior engineers day to day"],
      ["q32", "Can act as Tech Lead: task breakdown, code quality, delivery"],
    ]],
    ["Security, data, and AI", [
      ["q53", "Handles student data safely and follows access and privacy rules"],
      ["q54", "Finds and fixes common security flaws in own code"],
      ["q55", "Tests AI features for accuracy, safety, and age-appropriate answers before release"],
    ]],
  ],
  qa: [
    ["Testing", [
      ["r04", "Executes test cases accurately"],
      ["r07", "Retests existing features before each release to make sure they still work"],
      ["r02", "Writes clear, reproducible bug reports"],
      ["r11", "Owns testing of a feature independently"],
      ["r16", "Tests unusual and wrong inputs, not only the normal case"],
      ["r13", "Tests APIs directly, not only through the UI"],
    ]],
    ["Planning and strategy", [
      ["r09", "Writes test plans and flags requirement gaps before development"],
      ["r18", "Owns the test strategy for a project"],
      ["r05", "Plans performance and security testing"],
      ["r14", "Decides if own area is ready to release"],
    ]],
    ["Automation and tooling", [
      ["r01", "Writes and maintains automated tests"],
      ["r12", "Decides what to automate and adds it to the CI pipeline"],
      ["r08", "Owns test architecture and tooling across the product"],
    ]],
    ["Communication and leadership", [
      ["r15", "Reports quality status and risks to stakeholders"],
      ["r03", "Sets the quality practices for a team"],
      ["r17", "Mentors testers and can act as QA Lead"],
      ["r06", "Sets quality rules and what must pass before a release"],
    ]],
    ["Security, data, and AI", [
      ["r19", "Checks that each role sees only the data it should, and that student data stays private"],
      ["r20", "Tests AI features for accuracy, safety, and age-appropriate answers against agreed criteria"],
    ]],
  ],
  ops: [
    ["Pipelines and infrastructure", [
      ["v15", "Handles routine requests by following written steps"],
      ["v11", "Fixes common pipeline failures"],
      ["v07", "Builds a CI/CD pipeline for a service independently"],
      ["v02", "Makes changes through infrastructure as code, not by hand"],
      ["v18", "Owns a platform component, including its reliability"],
      ["v05", "Owns an infrastructure project end to end"],
    ]],
    ["Incidents and reliability", [
      ["v09", "Reads logs and dashboards to describe a problem"],
      ["v13", "Takes turns being available for urgent problems"],
      ["v01", "Resolves incidents in own area and sets up useful alerts"],
      ["v16", "Leads the response to major incidents and the review afterward"],
    ]],
    ["Design and architecture", [
      ["v04", "Plans own changes, including how to undo them if they fail"],
      ["v12", "Makes and explains trade-offs between cost, reliability and speed"],
      ["v17", "Owns platform and cloud architecture across the product"],
      ["v08", "Sets security, reliability and cost standards"],
    ]],
    ["Collaboration and leadership", [
      ["v10", "Improves how development teams build and deploy"],
      ["v03", "Sets the platform direction for a team"],
      ["v14", "Mentors engineers and can act as DevOps Lead"],
    ]],
    ["Security, data, and AI", [
      ["v19", "Manages secrets and access so people and services get only what they need"],
      ["v20", "Sets up backups and proves they work with restore tests"],
      ["v21", "Keeps AI services running within agreed speed and cost limits"],
    ]],
  ],
  pm: [
    ["Planning and tracking", [
      ["p01", "Keeps tasks, notes, and deadlines up to date"],
      ["p03", "Follows up on open tasks until they are closed"],
      ["p05", "Builds a realistic plan with the team and tracks it"],
      ["p06", "Raises delays and risks early"],
      ["p10", "Sets priorities when everything seems urgent"],
      ["p14", "Manages several projects and shares people fairly between them"],
    ]],
    ["Requirements and delivery", [
      ["p04", "Turns client needs into clear, written requirements"],
      ["p08", "Makes sure student data and privacy rules are part of the plan"],
      ["p09", "Owns a project from requirements to delivery"],
      ["p11", "Handles changes in scope and explains their effect on time and cost"],
      ["p13", "Checks that the client is ready to go live: accounts, training, and support"],
      ["p16", "Manages project budgets, contracts, and acceptance"],
      ["p21", "Improves delivery using lessons from past projects"],
    ]],
    ["Meetings and clients", [
      ["p02", "Writes clear meeting notes with owners and dates"],
      ["p07", "Runs meetings that end with clear decisions"],
      ["p22", "Writes and speaks to clients professionally, even in difficult moments"],
      ["p12", "Is the client's main contact and keeps them informed"],
      ["p15", "Solves conflicts between client needs and team capacity"],
      ["p20", "Handles the most important clients and difficult situations"],
    ]],
    ["Leading projects", [
      ["p17", "Guides junior project managers"],
      ["p18", "Sets how the company plans, tracks, and reports projects"],
      ["p19", "Plans the project roadmap with leadership"],
    ]],
  ],
  cs: [
    ["Supporting clients", [
      ["c01", "Answers client questions clearly and on time"],
      ["c02", "Records client issues so the team can act on them"],
      ["c03", "Follows up until the client's problem is solved"],
      ["c10", "Handles complaints calmly and finds a solution"],
      ["c11", "Brings client feedback to the product team in a useful form"],
    ]],
    ["Onboarding and training", [
      ["c04", "Sets up new clients: accounts, classes, and student lists"],
      ["c05", "Trains teachers and staff to use the platform"],
      ["c06", "Knows the platform well and explains it in simple words"],
      ["c07", "Protects student data when helping clients"],
    ]],
    ["Client relationships", [
      ["c08", "Owns the relationship with a group of clients"],
      ["c09", "Tracks how clients use the platform and acts when use drops"],
      ["c12", "Builds a success plan with each key client"],
      ["c13", "Leads renewals and finds new ways the client can benefit"],
      ["c14", "Brings back clients who are at risk of leaving"],
      ["c17", "Looks after the most important clients, including their leadership"],
    ]],
    ["Leading customer success", [
      ["c15", "Guides junior team members"],
      ["c16", "Sets how the company supports clients after the sale"],
      ["c18", "Measures client satisfaction and renewals, and improves them"],
      ["c19", "Plans client growth with sales, product, and leadership"],
    ]],
  ],
};
/** Shared by every role: rated 1 to 5, no reason asked. */
const WORK = [
    ["Working with others", [
      ["w01", "Explains technical topics clearly to non-technical people"],
      ["w02", "Listens and asks questions before disagreeing"],
      ["w03", "Gives feedback that is specific and respectful"],
      ["w04", "Takes feedback without getting defensive"],
      ["w05", "Helps teammates when they are stuck"],
      ["w24", "Communicates professionally in messages, emails, and meetings"],
      ["w06", "Raises disagreements directly with the person involved"],
    ]],
    ["Punctuality and meetings", [
      ["w07", "Starts work on time and is reachable during working hours"],
      ["w08", "Joins meetings on time"],
      ["w09", "Gives early notice of absence or lateness"],
      ["w10", "Comes to meetings prepared"],
      ["w11", "Contributes in meetings and stays on topic"],
      ["w12", "Follows up on action items after meetings"],
    ]],
    ["Reliability and work habits", [
      ["w13", "Keeps commitments"],
      ["w15", "Manages own time and priorities"],
      ["w16", "Checks own work for mistakes before handing it over"],
      ["w17", "Keeps tickets and status up to date"],
      ["w18", "Replies to messages in a reasonable time"],
      ["w19", "Stays effective under deadline pressure"],
    ]],
    ["Learning and growth", [
      ["w20", "Picks up a new tool or technology quickly"],
      ["w21", "Asks for feedback on own work"],
      ["w22", "Shares what they learn with the team"],
      ["w23", "Admits mistakes and learns from them"],
    ]],
];
/** One example per skill. */
const EX = {
  "q08": "You were given a ticket to add a \"last login\" column to the users table, asked a teammate two questions, and delivered it the same week.",
  "q39": "A ticket said the date filter ignored time zones. You found the cause and fixed it with one short check-in with your lead.",
  "q17": "You built a \"forgot password\" flow from the written spec: the API, the screen, the tests and the release.",
  "q31": "Given the spec and the agreed design for a CSV export, you built, tested and released it without anyone guiding the steps.",
  "q44": "The notifications module is yours: you fix its bugs, keep its tests passing, and people come to you before changing it.",
  "q03": "A week after your report page went live, users found a rounding error. You picked it up and shipped the fix yourself.",
  "q26": "You led a new payments integration from the first design document to go-live, including the test plan and the release.",
  "q12": "You split a bulk-import feature into tasks for yourself and two teammates, tracked progress, and merged it on time.",
  "q50": "The reporting service has been yours through three projects. You decide how it evolves and keep it healthy.",
  "q35": "You estimated five days for a task, saw on day two that an API was missing, and told your lead that day instead of at the deadline.",
  "q06": "Given \"add file upload\", you listed the API, storage, screen and tests as separate tasks with a rough number of days for each.",
  "q19": "Asked to \"make the dashboard faster\", you measured it, found the three slowest queries, and turned them into scoped tickets.",
  "q01": "Your branches follow the naming rule, your commits are small, and your pull requests pass the automated checks the first time.",
  "q23": "When you added a discount calculation, you tested the normal case and a zero value.",
  "q10": "A reviewer asked you to handle empty lists. Since then you check for them without being reminded.",
  "q28": "Your tests for a login change covered a wrong password, a locked account and an expired session, not only the successful login.",
  "q41": "In a review you spotted a missing permission check and suggested a simpler query, with a clear explanation.",
  "q14": "Your last few pull requests were approved with only minor comments.",
  "q52": "You wrote the team's API guidelines and made the automated checks enforce them.",
  "q33": "Teammates ask for your review on risky changes, and your approval is enough to merge.",
  "q46": "You introduced automated tests in the build pipeline and got the whole team to adopt them.",
  "q37": "A page returned an error. You read the logs, found an empty value that the code did not expect, and fixed it yourself.",
  "q29": "Asked where enrollment emails are sent from, you can find the code and explain the flow without asking anyone.",
  "q05": "Users could not upload files. You traced it to an expired storage key, fixed it, and wrote down what happened.",
  "q16": "You added caching to the search service and cut its response time in half.",
  "q49": "A data mismatch had gone unexplained for months. You found the timing bug behind it and fixed it.",
  "q24": "Before building notifications, you wrote a short design covering the data model, the API and the options you rejected.",
  "q42": "You chose a simple scheduled job over a message queue and explained why the extra complexity was not worth it yet.",
  "q09": "You recorded why the team chose the database's built-in search over a separate search engine, so the next person understands.",
  "q36": "You decided the team would split the large application into modules over two quarters and laid out the order.",
  "q18": "In the design review for a new billing project, your suggestion on how to model invoices was adopted.",
  "q51": "You define how the services communicate with each other and approve any change to that.",
  "q02": "Other teams ask you to join their design reviews because your questions catch problems early.",
  "q30": "You compared building video hosting in-house with buying a service, and your recommendation was the one followed.",
  "q07": "After an hour stuck on a failing build, you asked a teammate instead of losing the whole day.",
  "q20": "Your feature needed a change to a shared table, so you raised it with the team that owns it before touching it.",
  "q38": "Each week you tell the product manager what is done, what is at risk, and what you need from them.",
  "q27": "Your feature needed a new field from another team's API. You agreed on it with them and coordinated the release.",
  "q15": "You convinced the mobile team to reuse your way of paging through API results instead of creating their own.",
  "q34": "You joined a client's technical evaluation call and answered their security and integration questions.",
  "q22": "A new hire joined. You walked them through the module, helped set up their environment, and gave them a first task.",
  "q40": "You meet a mid-level engineer regularly and helped them deliver their first design on their own.",
  "q11": "A junior teammate comes to you with questions, and you review their work and explain the reasons behind your comments.",
  "q32": "While the lead was away, you ran the sprint: split the work, reviewed the code, and shipped on time.",
  "q53": "You needed real records to reproduce a bug. You used test data instead, and kept student names out of the logs and the ticket.",
  "q54": "Before opening a pull request, you noticed a student could open another student's report by changing the ID in the link, and you added the missing permission check.",
  "q55": "Before changing the AI tutor's prompt, you ran it against a fixed set of student questions and caught two wrong answers and one unsuitable for young students.",
  "r04": "You ran the 40 checkout test cases exactly as written and recorded each result.",
  "r07": "Before each release you run the full regression set and finish it on schedule.",
  "r02": "Your bug report had the exact steps, the expected and actual result, and a screenshot. The developer reproduced it on the first try.",
  "r11": "You were given a new messaging feature and planned, ran and reported its testing without supervision.",
  "r16": "For a sign-up form, you tested an empty email, a very long name and a duplicate account, not only a valid sign-up.",
  "r13": "You called the enrollment API directly with invalid data and found an error the screen never showed.",
  "r09": "Reading the spec for grade exports, you noticed it did not say what happens with missing grades and raised it before coding started.",
  "r18": "For a mobile app project you decided what to test, on which devices, and when testing counts as done.",
  "r05": "You planned a load test for 5,000 users at the same time ahead of the busiest week of the year.",
  "r14": "You reviewed the open bugs and test results for the reports area and confirmed it was ready to release.",
  "r01": "You wrote automated tests for login and keep them working as the screens change.",
  "r12": "You chose the 20 most critical checks, automated them, and made them run on every build.",
  "r08": "You selected the automation framework and set how every team structures its tests.",
  "r15": "Before a release you told the product manager which areas were solid and which carried risk.",
  "r03": "You introduced a rule that every story needs acceptance criteria before development starts.",
  "r17": "You assigned the testing work for a release, reviewed a junior tester's cases, and gave the sign-off.",
  "r06": "You defined that no release goes out with an open critical bug or a failing automated test run.",
  "r19": "You signed in as a teacher from one school and tried to open another school's class list by changing the link, to make sure it was blocked.",
  "r20": "You ran the AI tutor through a fixed set of student questions, scored each answer against a checklist, and reported two wrong answers and one unsuitable for young students.",
  "v15": "A developer needed access to the staging database. You followed the documented steps and granted it.",
  "v11": "The build failed because of an expired token. You renewed it and reran the pipeline.",
  "v07": "You set up build, test and deployment for a new service from scratch.",
  "v02": "You added a new storage bucket by changing the infrastructure code and going through review, not by clicking in the cloud console.",
  "v18": "The monitoring setup is yours: you upgrade it, fix it, and make sure it stays up.",
  "v05": "You led a migration to a new cloud region from the plan to the final switch-over.",
  "v09": "You saw the error rate climbing on the dashboard, found the matching errors in the logs, and described the problem clearly to the team.",
  "v13": "You are on call one week a month and respond to alerts.",
  "v01": "A server's disk filled up. You fixed it and added an alert at 80 percent so it is caught earlier next time.",
  "v16": "During an outage, you coordinated the fix and kept everyone informed. Afterward, you wrote a short review: what happened, why, and how to stop it from happening again.",
  "v04": "Before upgrading the database, you wrote down the steps and how to go back if it failed.",
  "v12": "You recommended two smaller servers instead of one large one and explained the difference in cost and reliability.",
  "v17": "You define how environments, networks and clusters are laid out for the whole product.",
  "v08": "You set the rule that all data is encrypted and every service has a backup and a budget alert.",
  "v10": "You cut the build time from 20 minutes to 6, so developers release more often.",
  "v03": "You decided the team would move to containers this year and planned the steps.",
  "v14": "You set the team's priorities for the quarter and coach a junior engineer on handling on-call.",
  "v19": "You moved a database password out of the code into a secrets manager and removed access for two people who no longer needed it.",
  "v20": "You restored last night's backup to a test environment, checked that the data was complete, and wrote down how long it took.",
  "v21": "AI replies slowed down during exam week. You added a usage limit and an alert, and brought response times and the monthly cost back in line.",
  "p01": "Before the Monday meeting, you updated every task, so nobody had to ask what was still open.",
  "p03": "A task waited three days for an answer from the client. You called them, got the answer, and the task was closed the same day.",
  "p05": "You asked each person how long their part would take, added time for testing, and checked the plan every week.",
  "p06": "Two weeks before a deadline, you saw that the content would be late. You told your manager that day and suggested releasing it in two parts.",
  "p10": "Two schools asked for changes in the same week. You compared the effect of each, chose one to do first, and explained the reason to both.",
  "p14": "Two projects needed the same developer. You moved one task by a week, and both projects finished on time.",
  "p04": "A school asked for \"better reports.\" You asked what they needed to see, and wrote down five clear points that the team could build.",
  "p08": "Before a new school started, you added a step to agree on who can see student data, and got it approved in time.",
  "p09": "You ran a school's full setup, from the first meeting to the day that teachers started using the platform.",
  "p11": "The client asked for a new feature in the middle of the project. You explained that it would add two weeks, and they chose to do it in the next phase.",
  "p13": "A week before a school started, you checked that every teacher had an account, had been trained, and knew who to contact.",
  "p16": "You compared the delivered work with the contract, got the client's signature, and kept the costs within the budget.",
  "p21": "Two projects were late because of missing student lists. You now ask for the lists in the first week of every project.",
  "p02": "After a client call, you sent notes the same day with three actions, a name on each one, and a date.",
  "p07": "A 30-minute meeting had one question to settle. You kept it on topic, and it ended with a decision and an owner.",
  "p22": "A client sent an angry email about a delay. You called them, listened, and then sent a short and polite summary with the next steps.",
  "p12": "You send the client a short update every week, and they call you first when they have a question.",
  "p15": "The client wanted everything in one month, and the team needed two. You agreed on the most important half first.",
  "p20": "A large client was unhappy after an outage. You met them, explained what had changed, and they stayed with us.",
  "p17": "You meet a junior project manager every week, review their plan together, and help them prepare for client calls.",
  "p18": "You created one simple weekly report that every project now uses.",
  "p19": "You worked with leadership to decide which projects start this year, in what order, and with which people.",
  "c01": "A teacher could not find her class. You answered within the hour with three short steps and a picture.",
  "c02": "A school said \"the report is wrong.\" You wrote down which report, which class, and what was expected, so the developers could start right away.",
  "c03": "A fix took four days. You updated the school every day, then called to check that everything worked.",
  "c10": "A school leader called, upset about an outage during an exam. You listened, explained what happened, and agreed on a new exam time.",
  "c11": "Five schools asked for the same report. You explained who needs it, why, and how often, and it was added to the plan.",
  "c04": "A new school sent its student lists. You found the missing data, got it corrected, and had all classes ready before the first day.",
  "c05": "You trained 20 teachers in one hour, let them practice with their own class, and shared a one-page guide.",
  "c06": "A teacher asked how the AI tutor works. You explained it in two sentences and showed one example from her subject.",
  "c07": "A parent asked for another student's result. You politely explained why you could not share it, and sent them to the school.",
  "c08": "You look after 12 schools. You know the main contact in each one, and they call you first.",
  "c09": "You saw that one school had stopped using the platform. You called, learned that new teachers had joined, and trained them.",
  "c12": "At the start of the year, you agreed with a school on two goals: all grade 6 classes active, and weekly reports for teachers.",
  "c13": "Three months before the contract ended, you showed a school its results. They renewed and added two more grades.",
  "c14": "A school wanted to cancel. You met the principal, fixed the two main problems in a month, and they stayed.",
  "c17": "Twice a year, you meet the leaders of a large school group to review results and agree on what comes next.",
  "c15": "You listen to a junior colleague's calls every week, and share one thing that went well and one to improve.",
  "c16": "You wrote a simple plan for each new client: what happens in week one, month one, and month three. The whole team uses it.",
  "c18": "You asked all clients for a score, found that slow replies were the main problem, and cut the waiting time in half.",
  "c19": "You showed leadership which schools were ready for more grades, and agreed with sales and product on who does what.",
  "w01": "A school coordinator asked why reports were delayed. You explained it in two sentences without technical terms.",
  "w02": "You thought a teammate's approach was wrong, asked why they chose it, and learned about a limit you had not known.",
  "w03": "Instead of \"this is messy\", you told a teammate which part was hard to follow and suggested how to split it.",
  "w04": "Your work was sent back with many comments. You asked about two of them, fixed the rest, and thanked the reviewer.",
  "w05": "A teammate was blocked on their setup. You spent 20 minutes with them until it worked.",
  "w24": "A message in the team chat sounded rude. You answered calmly, kept to the facts, and moved the topic to a short call.",
  "w06": "You were unhappy with how a task was handed to you, so you spoke to that person privately instead of complaining to others.",
  "w07": "Teammates know when you are online and can reach you without chasing you.",
  "w08": "You are in the daily standup when it starts, so nobody has to wait or repeat things for you.",
  "w09": "You had an appointment on Tuesday and told the team on Monday, including who would cover your urgent task.",
  "w10": "Before a planning meeting you read the tickets and came with your questions ready.",
  "w11": "You gave a short, clear update and suggested moving a long side discussion to a separate call.",
  "w12": "You agreed in a meeting to check a problem with the vendor, and you shared the answer the next day without a reminder.",
  "w13": "You said the fix would be ready on Thursday, and it was.",
  "w15": "Two urgent requests arrived together. You checked which mattered more, did it first, and told the other person when to expect theirs.",
  "w16": "Before passing on a task, you went through it once more and caught a wrong label and a broken link.",
  "w17": "Anyone opening your ticket can see where it stands without messaging you.",
  "w18": "You were busy when a question came in, so you replied \"I will check this after lunch\" and then did.",
  "w19": "In the last week before a launch you stayed calm, focused on what was essential, and kept the quality up.",
  "w20": "The team moved to a tool you had never used, and within two weeks you were working in it comfortably.",
  "w21": "After finishing a task, you asked a colleague what you could have done better.",
  "w22": "You found a faster way to do a common task and showed it to the team in ten minutes.",
  "w23": "You broke something in a release, said so right away, and added a step to stop it from happening again.",
};
/** What each point (1 to 6, or 1 to 5) means, written for each skill. */
const LEVELS = {
  "q08": ["I have not done tasks like this yet.","I can finish a small task when someone guides me through each step.","I finish most small tasks, but I still need help at some points.","I finish small tasks after asking only a few questions.","I finish small tasks correctly and on time, almost every time.","I can sit with a new teammate and guide them through their first tasks."],
  "q39": ["I have not worked on tasks or bugs this way yet.","I can fix a bug or finish a task when someone checks in with me often.","I finish common tasks and bugs, but new ones slow me down until I get help.","I finish most tasks and bugs with one or two short check-ins.","I take almost any task or bug in my area and close it with very little help.","I can show others how to approach a bug or task when they do not know where to start."],
  "q17": ["I have not built a small feature from start to finish yet.","I can build parts of a small feature, and someone else completes the rest.","I can build a whole small feature, with help on some parts like testing or release.","I build small features from the spec to the release, with few corrections.","I deliver small features completely, tested and released, and they rarely come back.","I can walk a teammate through building a feature from the spec to the release."],
  "q31": ["I have not delivered a full feature on my own yet.","I can work on a feature when someone leads the work and splits it for me.","I deliver a feature mostly alone, but I need help when something unexpected comes up.","I deliver features on my own when the requirement and design are clear.","I deliver features on my own, solve surprises on the way, and keep people informed.","I can coach others to plan and deliver a feature without someone leading them."],
  "q44": ["I do not own a component yet.","I fix things in a component, but someone else is responsible for it.","I am responsible for a component, with support on bigger changes or problems.","I look after my component: its bugs, its tests, and its changes.","I keep my component healthy, plan its improvements, and people come to me before changing it.","I can teach others how to take over a component and keep its quality high."],
  "q03": ["I have not supported a feature after release yet.","I help with problems after release when someone asks me and shows me where to look.","I fix most problems in my features, but I sometimes need a reminder or help.","I follow my features after release and fix their problems myself.","I check my features after release, often find problems before users do, and close every follow-up.","I can show others how to watch a feature after release and handle its problems."],
  "q26": ["I have not owned a full project yet.","I have led a part of a project, with someone else responsible for the whole.","I have run a project with regular support from a more experienced person.","I run a project from design to release and handle most problems myself.","I run projects from start to finish, manage the risks, and deliver what was agreed.","I can guide someone through running their first project."],
  "q12": ["I have not led a feature with other engineers yet.","I help to organize shared work, but someone else leads it.","I have led a shared feature, with help on splitting the work or keeping it on track.","I split the work, follow the progress, and deliver the feature with the team.","I lead shared features well, remove what blocks people, and we deliver on time.","I can teach others how to split work and lead a team feature."],
  "q50": ["I do not own a system yet.","I know parts of a system and help the person who owns it.","I share responsibility for a system and need support on big decisions.","I am responsible for a system and keep it working while several projects use it.","I decide how my system grows, keep it healthy, and plan for what the next projects need.","I can prepare someone else to own a system and make good decisions about it."],
  "q35": ["I have not estimated my own work yet.","I can guess how long a task takes, but I am often far from the real time.","My estimates are right for simple tasks, but I sometimes report a delay late.","My estimates are usually close, and I tell the team when something will be late.","My estimates are reliable even for complex work, and I warn early with a new date.","I can teach others how to estimate and when to raise a delay."],
  "q06": ["I have not split my own work into tasks yet.","I can follow a task list that someone else made for me.","I split simple work into tasks, but I miss some steps or need a review.","I split my work into clear tasks and give a rough time for each one.","I split even large work into small clear tasks, and few steps are missed.","I can show others how to split a big piece of work and estimate it."],
  "q19": ["I have not worked on unclear problems yet.","I need someone to make the problem clear before I can start.","I ask good questions, but I need help to turn the answers into tasks.","I turn most unclear problems into tasks that the team can start on.","I take very unclear problems, find what matters, and give the team a clear path.","I can teach others how to break down a problem that nobody understands yet."],
  "q01": ["I do not know the team's coding rules and Git steps yet.","I follow the rules when someone reminds me or fixes my mistakes.","I follow most rules, but reviewers still find things I missed.","I follow the rules in my daily work, with only small corrections.","I follow the rules every time, and my code and commits are easy for others to read.","I can teach new teammates our coding rules and Git steps."],
  "q23": ["I have not written tests for my code yet.","I can write a simple test when someone shows me an example.","I write tests for the main case, but I forget some of them.","I write basic tests for almost all the code I add.","I always add basic tests, and they catch mistakes before the review.","I can show others how to write their first useful tests."],
  "q10": ["I have not had many reviews of my work yet.","I fix what the reviewer says, but I need help to understand why.","I fix the comments, but some of the same ones come back later.","I fix the comments, understand them, and rarely get the same one twice.","I use each comment to improve all my later work, without reminders.","I can help others learn from review comments and improve faster."],
  "q28": ["I have not tested my own changes this fully yet.","I test the simple case, and someone tells me what else to cover.","I cover the main cases, but I miss some errors or unusual ones.","My tests cover the normal cases and the most likely errors.","My tests cover errors and unusual cases, and they stop real bugs from being released.","I can teach others how to choose what is worth testing."],
  "q41": ["I have not reviewed other people's code yet.","I read others' code to learn, and I leave a few simple comments.","I find small problems in reviews, but I can miss bigger ones.","My reviews find real problems, and my comments are clear and polite.","My reviews improve the code and help the writer learn something.","I can teach others how to do a good code review."],
  "q14": ["My work has not gone through enough reviews to tell yet.","My work often comes back with many changes.","My work passes after one or two rounds of changes.","My work usually passes with only small comments.","My work almost always passes the first time, even on bigger changes.","I can show others how to prepare work so that it passes review easily."],
  "q52": ["I have not helped to set engineering rules yet.","I follow the rules and sometimes suggest a small change to one.","I have written or improved a rule, with help to get it accepted.","I set rules for my team and check that people follow them.","I set clear rules that many people use, and I keep them up to date.","I can guide others to write good rules and get a team to use them."],
  "q33": ["I do not review important changes yet.","I review small, safe changes, and someone checks after me.","I review most changes, but I ask for a second opinion on risky ones.","People ask me to review their work, and they trust what I say.","People come to me for the riskiest changes, and I find problems others miss.","I can train others to become reviewers the team can trust."],
  "q46": ["I have not tried to change how the team works yet.","I support improvements that others suggest.","I have suggested an improvement, and the team tried it with help.","I brought in a better way of working, and the team still uses it.","I have improved how the team works several times, with results we can see.","I can guide others to suggest an improvement and get the team to use it."],
  "q37": ["I have not fixed bugs by myself yet.","I can find a simple bug when someone tells me where to look.","I solve common bugs, but I ask for help when I do not find the cause quickly.","I find and fix common bugs by myself.","I find the real cause quickly, even when the error is not clear.","I can teach others how to find the cause of a bug step by step."],
  "q29": ["I do not know my part of the code yet.","I find the right file when someone points me to it.","I know the parts I use often, but I get lost in the rest.","I find what I need in my part of the code without asking.","I know my part of the code very well and can explain how it all connects.","I can guide a new teammate through our part of the code."],
  "q05": ["I have not worked on a live problem with users affected yet.","I help with live problems by following what someone tells me to do.","I can fix common live problems, but I need help with new ones.","I find and fix most live problems in my area by myself.","I stay calm, fix live problems fast, and make sure they do not come back.","I can train others to handle live problems in our area."],
  "q16": ["I have not improved a system's speed, stability, or cost yet.","I make small improvements when someone shows me what to change.","I have improved something, with help to find or measure the problem.","I find what is slow, unstable, or expensive, and I improve it.","I measure my system, improve it often, and can show the difference in numbers.","I can teach others how to measure a system and improve it."],
  "q49": ["I have not worked on the team's hardest problems yet.","I help on hard problems by doing smaller parts of them.","I solve some hard problems together with a more experienced person.","I solve most of the hard problems that the team gives me.","The team brings me the problems nobody else could solve, and I solve them.","I can teach others how I approach a problem that looks impossible."],
  "q24": ["I have not suggested a design for a feature yet.","I can explain a simple idea, and someone turns it into a design.","I write a design for simple features, and it needs several changes.","I write clear designs for my features, and most are accepted with small changes.","My designs are simple and complete, and they consider what could go wrong.","I can teach others how to design a feature before they build it."],
  "q42": ["I have not had to choose between technical options yet.","I can list the options, and someone helps me see the differences.","I compare simple options, but I need help with the bigger choices.","I compare the options and explain my choice clearly.","I compare options by cost, time, and risk, and people agree with my reasons.","I can teach others how to compare options and defend a choice."],
  "q09": ["I have not written down a design decision yet.","I write a few notes when someone asks me to.","I write down big decisions, but I sometimes leave out the reasons.","I write down what we decided and why, for most of my designs.","I always write clear decisions, and others use them later without asking me.","I can show others how to write a decision that people understand a year later."],
  "q36": ["I have not set a technical direction for a team yet.","I share my opinion when others discuss the direction.","I have helped to plan the direction together with the person leading it.","I set the direction for my team, and people understand it.","I set a clear direction, adjust it when needed, and the team delivers on it.","I can guide someone else to set the direction for their own team."],
  "q18": ["I have not joined design discussions for a full project yet.","I join the discussions mostly to listen and learn.","I give ideas on the parts I know, and some of them are used.","I give useful ideas on project designs, and they often change the result.","People expect me in project design discussions because my ideas make them better.","I can help others learn how to add value in design discussions."],
  "q51": ["I am not responsible for the product's architecture yet.","I understand how the main parts of the product connect.","I have designed how some parts connect, with support from others.","I decide how the parts of the product fit together, and I review changes to that.","I keep the whole architecture clear and healthy while the product grows.","I can prepare others to make good architecture decisions."],
  "q02": ["People do not ask for my opinion in design reviews yet.","I join reviews and ask questions to understand.","My comments help sometimes, usually on the parts I know best.","People ask for my opinion and often change their design because of it.","Teams want me in their review before they decide, because I find problems early.","I can teach others what to look for in a design review."],
  "q30": ["I have not helped with a decision to build or buy something yet.","I collect information that others use to decide.","I have compared options and suggested one, with help on cost or risk.","I lead the comparison, and my suggestion is usually followed.","I lead big platform decisions, and they still look right a year later.","I can teach others how to decide between building and buying."],
  "q07": ["I usually keep trying alone and do not ask yet.","I ask for help, but often after I have lost a lot of time.","I ask for help in good time on some problems, and too late on others.","I try first, then ask before I lose too much time.","I ask at the right time, with a clear question and what I already tried.","I can help others feel comfortable asking for help early."],
  "q20": ["I am not sure when to ask others about design or other systems yet.","I ask when someone tells me that I should.","I ask about big questions, but I sometimes decide alone when I should not.","I know when a decision needs other people, and I ask them in time.","I involve the right people early, with the facts they need to decide.","I can teach others when to decide alone and when to ask."],
  "q38": ["I have not reported to people outside my team yet.","I give my status to someone who then reports it.","I report progress, but I sometimes leave out risks or too much detail goes in.","I report progress and risks clearly and on time.","People trust my reports because I share bad news early and suggest what to do.","I can teach others how to report clearly to clients and managers."],
  "q27": ["My work has not touched other systems or teams yet.","I work on these tasks when someone else talks to the other team.","I work with another team on simple changes, and need help on bigger ones.","I agree on changes with other teams and finish my part without problems.","I lead work across teams and keep everyone clear on who does what.","I can show others how to work well with other teams."],
  "q15": ["I do not take part in other teams' decisions yet.","I share my view with another team when they ask me.","Another team has used my idea, with someone supporting it.","I explain my ideas well, and other teams often use them.","Other teams ask for my view before they make important decisions.","I can teach others how to get support for an idea outside their team."],
  "q34": ["I have not spoken to clients or partners about our work yet.","I join client calls to listen or answer one small question.","I answer technical questions in client calls, with someone beside me.","I speak for engineering in client meetings and answer most questions.","Clients trust me, and I can explain hard topics or problems with confidence.","I can prepare others to speak for engineering in front of clients."],
  "q22": ["I have not helped a new engineer start yet.","I answer a new engineer's questions when they ask.","I help with parts of their start, like setup or a first task.","I guide new engineers through their first weeks in my area.","New engineers I guide become useful quickly, because I prepare a clear plan.","I can teach others how to bring in new engineers well."],
  "q40": ["I have not mentored an experienced engineer yet.","I share advice when someone asks, without a regular plan.","I have mentored someone for a time, and I am still learning how to do it well.","I meet someone regularly and help them grow in a clear direction.","People I mentor take on bigger work, and they say that it helped them.","I can teach others how to be a good mentor."],
  "q11": ["I have not guided a junior engineer yet.","I answer their questions when I can.","I help juniors with tasks, but I sometimes do the work for them.","I guide juniors every day and let them find the answer themselves.","Juniors I guide improve quickly and soon need less help.","I can teach others how to guide juniors with patience."],
  "q32": ["I have not led a team's technical work yet.","I help the lead with small parts, like splitting tasks.","I have led for a short time, with support from the usual lead.","I can lead the team: split the work, check quality, and deliver.","I lead the team well for a long time, and the work stays on track.","I can prepare someone else to become a Tech Lead."],
  "q53": ["I have not worked with student data or learned the rules yet.","I follow the rules when someone tells me what is allowed.","I know the main rules, but I still check with others in some cases.","I handle student data by the rules in all my daily work.","I notice privacy risks early, even in other people's work, and I speak up.","I can teach the team how to handle student data safely."],
  "q54": ["I have not looked for security problems in my code yet.","I fix a security problem when someone finds it and explains it.","I find some common problems, but I miss others.","I check my code for common security problems before the review.","I prevent security problems from the start, and few are found later.","I can teach others how to find and fix common security problems."],
  "q55": ["I have not tested an AI feature yet.","I try a few questions and check if the answers look right.","I test with a list of questions, but I need help to judge safety or age level.","I test AI answers for accuracy, safety, and age before each release.","I keep a full test set, run it after every change, and catch bad answers early.","I can teach others how to test AI features properly."],
  "r04": ["I have not run test cases yet.","I run test cases when someone guides me through them.","I run test cases by myself, but I sometimes miss a step or a result.","I run test cases correctly and record clear results.","I run test cases without mistakes, and I notice problems the case did not mention.","I can train others to run test cases carefully."],
  "r07": ["I have not retested old features before a release yet.","I retest what someone tells me to retest.","I retest the main features, but I need help to choose what else to check.","I retest existing features before each release, and I rarely miss a problem.","I know what each change can break, and I retest the right things in time.","I can teach others how to choose what to retest."],
  "r02": ["I have not reported many bugs yet.","I report bugs, but developers often need to ask me for more details.","My reports are clear for simple bugs, but some steps are missing on others.","Developers can repeat the bug from my report without asking me.","My reports show the exact steps, the effect, and often the likely cause.","I can teach others how to write a bug report that gets fixed fast."],
  "r11": ["I have not tested a full feature by myself yet.","I test parts of a feature that someone gives me.","I test a full feature, with help on what to cover.","I plan, run, and report the testing of a feature by myself.","I test complex features by myself, and few bugs are found after me.","I can teach others how to test a feature from start to finish."],
  "r16": ["I test only the normal case for now.","I test wrong inputs when someone gives me a list.","I think of some unusual cases, but I miss others.","I test unusual and wrong inputs for every feature.","I find cases that nobody thought about, and they often show real bugs.","I can teach others how to think of unusual cases."],
  "r13": ["I have not tested an API directly yet.","I can send a ready request and read the answer with help.","I test simple API calls, but I need help with complex ones.","I test APIs directly, including wrong data and missing permissions.","I find problems in the API early, before the screens are even ready.","I can teach others how to test an API."],
  "r09": ["I have not written a test plan yet.","I can fill in a test plan that someone else started.","I write simple test plans, but I find missing requirements late.","I write clear test plans and ask about missing requirements before the work starts.","My plans find gaps that nobody saw, and they save the team from rework.","I can teach others how to plan tests and question requirements."],
  "r18": ["I have not planned the testing of a full project yet.","I follow the test plan of a project and give small ideas.","I have planned part of a project's testing, with support.","I decide what to test in a project, how, and when it is enough.","My plans fit the project's real risks, and there are few surprises at the end.","I can teach others how to plan testing for a full project."],
  "r05": ["I have not planned speed or security tests yet.","I help to run these tests when someone else plans them.","I have planned a simple one, with help on tools or limits.","I plan speed and security tests, and I explain the results.","I plan these tests for the biggest risks, before they become a problem.","I can teach others how to plan speed and security tests."],
  "r14": ["I have not decided if something is ready to release yet.","I share my test results, and someone else decides.","I give my opinion on a release, and I check it with someone.","I decide if my area is ready, based on clear results.","People trust my decision, and I say no when the risk is too high.","I can teach others how to decide if a release is ready."],
  "r01": ["I have not written automated tests yet.","I can run automated tests and make small changes to them.","I write simple automated tests, with help on harder ones.","I write automated tests for my area and fix them when they break.","My automated tests are stable, cover what matters, and find real bugs.","I can teach others how to write automated tests that last."],
  "r12": ["I have not chosen what to automate yet.","I suggest a test to automate, and someone else decides.","I choose some good tests to automate, with help to run them on each build.","I choose what to automate and make it run on every build.","My choices save the team real time, and the results are trusted.","I can teach others how to decide what is worth automating."],
  "r08": ["I am not responsible for our test tools and setup yet.","I use the test tools and understand how they are organized.","I have set up or improved a part of our test tools, with support.","I choose our test tools and decide how our tests are organized.","Our test setup is simple, trusted, and used across the product.","I can prepare others to take over our test tools and setup."],
  "r15": ["I have not reported on quality to managers or clients yet.","I give my results to someone who reports them.","I report results, but I need help to explain what they mean.","I explain the quality and the risks clearly and on time.","My reports help people make good decisions, even when the news is bad.","I can teach others how to explain quality and risk."],
  "r03": ["I have not set testing habits for a team yet.","I follow the team's testing habits and share small ideas.","I have improved one part of how we test, with support.","I decide how my team tests, and people follow it.","My team's testing is clear and steady, and fewer bugs reach users.","I can guide others to set good testing habits in their team."],
  "r17": ["I have not guided other testers or led QA work yet.","I answer other testers' questions when they ask.","I guide one tester, or lead QA for a short time with support.","I guide testers regularly and can lead the QA work.","Testers grow with my help, and QA runs well when I lead it.","I can prepare someone else to become a QA Lead."],
  "r06": ["I have not set release rules yet.","I check a release against rules that others wrote.","I have helped to write some rules, with support.","I set what must pass before a release, and the team follows it.","My rules stop bad releases without slowing the team down.","I can teach others how to set release rules that people respect."],
  "r19": ["I have not tested who can see which data yet.","I check permissions when someone tells me what each role should see.","I check the main roles, but I need help with less obvious cases.","I check that each role sees only its own data, in every feature.","I actively look for ways that student data could leak, and I find them early.","I can teach others how to test permissions and privacy."],
  "r20": ["I have not tested an AI feature yet.","I ask the AI some questions and note strange answers.","I test against a checklist, but I need help to judge some answers.","I test AI answers against clear criteria and report the results.","I build the question sets and criteria, and I catch problems after every change.","I can teach others how to test AI answers fairly and safely."],
  "v15": ["I have not handled routine requests yet.","I follow the written steps with someone beside me.","I follow the steps by myself, but I get stuck when something is different.","I handle routine requests correctly by following the steps.","I handle them fast and without mistakes, and I improve the steps.","I can train others to handle routine requests."],
  "v11": ["I have not fixed a pipeline yet.","I can restart a failed pipeline and ask what went wrong.","I fix the failures I have seen before, and I ask about new ones.","I fix common pipeline failures by myself.","I fix the real cause, so the same failure does not come back.","I can teach others how to fix a failed pipeline."],
  "v07": ["I have not built a pipeline yet.","I can change a small part of an existing pipeline with help.","I build a simple pipeline by copying one we already have.","I build a full pipeline for a service by myself.","My pipelines are fast and stable, and developers can trust them.","I can teach others how to build a pipeline from zero."],
  "v02": ["I have not changed infrastructure through code yet.","I make small changes in code when someone shows me where.","I use code for most changes, but I still do some by hand.","I make all my changes through code and review.","My infrastructure code is clean, and we can rebuild everything from it.","I can teach others how to manage infrastructure through code."],
  "v18": ["I am not responsible for a platform component yet.","I help to look after a component that someone else owns.","I look after a component, with help on bigger problems.","I am responsible for a component and keep it working.","My component is stable, up to date, and rarely causes problems.","I can teach others how to take over a component."],
  "v05": ["I have not owned an infrastructure project yet.","I do parts of a project that someone else owns.","I have run a project with regular support.","I run an infrastructure project from the plan to the final switch.","I run big projects with little disruption, and I manage the risks well.","I can guide someone through their first infrastructure project."],
  "v09": ["I have not used logs and dashboards much yet.","I open the right dashboard when someone tells me which one.","I read the common ones, but I need help to understand some results.","I use logs and dashboards to explain what is wrong.","I find the important sign quickly and describe the problem clearly.","I can teach others how to read logs and dashboards."],
  "v13": ["I have not taken a turn being available for urgent problems yet.","I join as a second person and learn from the first one.","I take my turn, and I call for help on most serious problems.","I take my turn and solve most urgent problems by myself.","People feel safe when it is my turn, and I improve the steps afterward.","I can prepare others for their first turn."],
  "v01": ["I have not solved an incident in my area yet.","I help with incidents by following instructions.","I solve common incidents, and I am still learning which alerts are useful.","I solve incidents in my area and add alerts that catch them earlier.","My alerts find most problems before users do, and I solve them quickly.","I can teach others how to solve incidents and set good alerts."],
  "v16": ["I have not led the response to a big incident yet.","I help during a big incident and take notes for the review.","I have led part of the response, with someone experienced beside me.","I lead the response, keep people informed, and write the review afterward.","I lead calmly under pressure, and our reviews lead to real changes.","I can train others to lead a big incident and its review."],
  "v04": ["I have not planned my own changes this way yet.","I follow a change plan that someone else wrote.","I plan simple changes, but I need help with how to undo them.","I plan my changes and always know how to undo them.","I test the plan and the undo steps first, so changes rarely cause problems.","I can teach others how to plan a safe change."],
  "v12": ["I have not compared cost, stability, and speed yet.","I understand the differences when someone explains them.","I compare simple options, but I need help with bigger ones.","I compare the options and explain my choice clearly.","My choices balance all three well, and I can show the numbers.","I can teach others how to compare options and explain a choice."],
  "v17": ["I am not responsible for our platform's architecture yet.","I understand how our environments and services connect.","I have designed a part of the platform, with support.","I decide how our platform and cloud are organized.","Our platform stays simple, safe, and ready to grow because of how I organize it.","I can prepare others to make good platform decisions."],
  "v08": ["I have not set security, stability, or cost rules yet.","I follow the rules and report when something does not match.","I have written some rules, with support to get them accepted.","I set the rules and check that our systems follow them.","My rules are clear and practical, and they prevent real problems.","I can teach others how to set rules that keep systems safe and affordable."],
  "v10": ["I have not improved how developers build or release yet.","I fix small build problems when developers ask me.","I have made one part faster or easier, with help.","I make building and releasing easier, and developers notice it.","I measure the results, and developers release faster and safer because of my work.","I can teach others how to find and fix what slows developers down."],
  "v03": ["I have not set a platform direction for a team yet.","I share my opinion when others plan the platform.","I have helped to plan the platform with the person leading it.","I set where our platform is going, and the team understands it.","I set a clear direction, explain the reasons, and the team delivers on it.","I can guide someone else to set a platform direction."],
  "v14": ["I have not guided engineers or led DevOps work yet.","I answer other engineers' questions when they ask.","I guide one engineer, or lead for a short time with support.","I guide engineers regularly and can lead the DevOps work.","Engineers grow with my help, and the work runs well when I lead it.","I can prepare someone else to become a DevOps Lead."],
  "v19": ["I have not managed passwords, keys, or access yet.","I give or remove access when someone tells me exactly what to do.","I manage access for simple cases, and I check the others with someone.","I keep passwords and keys safe, and people get only the access they need.","I review access often and remove risks before anyone notices them.","I can teach others how to manage access safely."],
  "v20": ["I have not set up or tested a backup yet.","I can check that a backup ran.","I set up backups, but I have not tested restoring all of them.","I set up backups and test that they can be restored.","I test restores regularly, and I know how long a full recovery takes.","I can teach others how to set up backups and prove that they work."],
  "v21": ["I have not worked on running AI services yet.","I watch the speed and cost when someone shows me where.","I fix simple speed or cost problems, with help on bigger ones.","I keep our AI services within the agreed speed and cost.","I plan for busy times and lower the cost without hurting quality.","I can teach others how to run AI services well."],
  "p01": ["I have not kept a project's tasks and dates up to date yet.","I update tasks and notes when someone reminds me.","I keep most things up to date, but some fall behind in busy weeks.","My tasks, notes, and deadlines are up to date every week.","Anyone can open my project at any time and know exactly where it stands.","I can teach others how to keep a project organized."],
  "p03": ["I have not followed up on other people's tasks yet.","I follow up when someone tells me what is still open.","I follow up on most tasks, but some are forgotten.","I follow up on open tasks until they are closed.","Nothing stays open for long, and people do not feel chased.","I can teach others how to follow up well and stay polite."],
  "p05": ["I have not built a project plan yet.","I update a plan that someone else built.","I build simple plans, but the dates often change.","I build a realistic plan with the team and check it every week.","My plans stay true even on complex projects, because I plan for risks.","I can teach others how to plan a project with their team."],
  "p06": ["I have not had to raise a delay or risk yet.","I mention a problem when someone asks me about it.","I raise big problems, but sometimes later than I should.","I raise delays and risks early, with the facts.","I see risks before they happen, and I bring a solution with them.","I can teach others how to see risks early and speak about them."],
  "p10": ["I have not had to set priorities for a team yet.","I ask someone else what should come first.","I set priorities for simple cases, but I need help when people disagree.","I decide what comes first and explain the reason.","I set clear priorities under pressure, and people accept them.","I can teach others how to choose what matters most."],
  "p14": ["I have not managed more than one project at a time yet.","I help on several projects that others manage.","I manage two projects, but one of them sometimes falls behind.","I manage several projects and share people fairly between them.","All my projects move well, and nobody carries too much work.","I can teach others how to manage several projects at once."],
  "p04": ["I have not written requirements yet.","I write down what the client says, and someone turns it into requirements.","I write simple requirements, but the team often has questions.","I write clear requirements that the team can start from.","I find what the client really needs, and there are few surprises later.","I can teach others how to collect and write requirements."],
  "p08": ["I have not planned for student data and privacy rules yet.","I add privacy tasks when someone tells me which ones.","I include the main rules, but I need help to know if something is missing.","I include privacy rules in the plan from the first day.","I find privacy risks early and get the right people to approve in time.","I can teach others how to plan for student data and privacy."],
  "p09": ["I have not owned a full project yet.","I manage a part of a project that someone else owns.","I have run a full project with regular support.","I run a project from the requirements to the delivery.","I deliver complex projects as agreed, and the client wants to work with us again.","I can guide someone through running their first full project."],
  "p11": ["I have not handled a change in scope yet.","I pass change requests to someone else.","I handle small changes, but I need help to explain time and cost.","I explain what each change does to the time and cost before we accept it.","I protect the plan and the relationship, even when the client pushes hard.","I can teach others how to handle changes in scope."],
  "p13": ["I have not prepared a client to go live yet.","I help with one part, like accounts or training dates.","I prepare most parts, but some things are found at the last minute.","I check the accounts, training, and support before the client goes live.","My clients go live without surprises, and they know who to call.","I can teach others how to prepare a client to go live."],
  "p16": ["I have not managed a budget or a contract yet.","I collect the numbers or documents for someone else.","I manage a small budget or simple approval, with help.","I manage the budget, the contract terms, and the client's final approval.","I keep projects within budget, and the client approves the work without problems.","I can teach others how to manage budgets, contracts, and approvals."],
  "p21": ["I have not used lessons from past projects yet.","I share what went wrong when someone asks.","I write down some lessons, but they do not always change what we do next.","I collect lessons after each project and use them in the next one.","Our projects run better each time because of changes I made.","I can teach others how to learn from a project and use the lessons."],
  "p02": ["I have not written meeting notes for a project yet.","I write notes, but people ask me later what was decided.","My notes cover the main points, but some owners or dates are missing.","My notes show the decisions, who does what, and by when.","My notes go out the same day, and people work directly from them.","I can teach others how to write notes that people really use."],
  "p07": ["I have not run a project meeting yet.","I run a meeting with someone supporting me.","I run simple meetings, but some end without a clear decision.","My meetings have a clear goal and end with clear decisions.","I lead difficult meetings on time, and everyone leaves knowing what to do.","I can teach others how to run a useful meeting."],
  "p22": ["I have not written or spoken to clients directly yet.","I write to clients, and someone checks my message before I send it.","I write well for daily topics, but I need help when the client is unhappy.","My messages and calls with clients are clear, polite, and well prepared.","I stay calm and professional with any client, and it often improves the situation.","I can teach others how to write and speak to clients professionally."],
  "p12": ["I have not been a client's main contact yet.","I join client calls and send simple updates.","I answer the client on daily topics, and someone helps with harder ones.","I am the client's main contact, and they always know where we stand.","The client trusts me and calls me first, even when there is a problem.","I can teach others how to build trust with a client."],
  "p15": ["I have not handled this kind of conflict yet.","I tell someone else when the client wants more than we can do.","I solve small conflicts, and I need support on bigger ones.","I find a solution that both the client and the team can accept.","I solve hard conflicts early, and both sides feel respected.","I can teach others how to negotiate between a client and a team."],
  "p20": ["I have not worked with our most important clients yet.","I support someone who handles these clients.","I handle some of these clients, with support in difficult moments.","I handle important clients and most difficult situations by myself.","I turn difficult situations around, and the client stays with us.","I can teach others how to stay calm and solve difficult client situations."],
  "p17": ["I have not guided a junior project manager yet.","I answer their questions when they ask.","I help them with some tasks, but not in a regular way.","I guide junior project managers regularly and review their work with them.","People I guide soon run their own projects well.","I can teach others how to guide junior project managers."],
  "p18": ["I have not set how projects are managed yet.","I follow our way of working and share small ideas.","I have improved one template or step, with support.","I set how we plan, track, and report, and people use it.","Our way of working is simple, and it helps every project across the company.","I can prepare others to improve how we run projects."],
  "p19": ["I have not planned a roadmap with leadership yet.","I give information that leadership uses to plan.","I have joined the planning and suggested some of the dates or order.","I plan the project roadmap together with leadership.","Leadership relies on my plan to decide what we can promise.","I can teach others how to build a roadmap with leadership."],
  "c01": ["I have not answered client questions yet.","I answer simple questions, and someone checks my answer first.","I answer common questions by myself, but some replies are late or not clear enough.","I answer most questions clearly and on time.","Clients rarely need to ask twice, because my answers are fast, clear, and complete.","I can teach others how to answer clients well."],
  "c02": ["I have not recorded client issues yet.","I write down the issue, but the team often needs to ask for more details.","I record most issues well, but some details are missing.","The team can act on my notes without asking me again.","My notes show the problem, who is affected, and how urgent it is, and they help us see repeated issues.","I can teach others how to record client issues well."],
  "c03": ["I have not followed a client's problem to the end yet.","I pass the problem to the team and wait for the client to ask again.","I follow up on most problems, but some clients have to remind me.","I follow each problem and tell the client when it is solved.","Clients always know what is happening, even when the answer takes time.","I can teach others how to follow up until the client is satisfied."],
  "c10": ["I have not handled a complaint yet.","I listen to the complaint and pass it to someone else.","I handle small complaints, but I need support when the client is very upset.","I stay calm, understand the problem, and find a solution the client accepts.","I turn upset clients into satisfied ones, and they trust us more afterward.","I can teach others how to handle complaints calmly."],
  "c11": ["I have not shared client feedback with the product team yet.","I pass on what clients say, without much detail.","I explain the feedback, but I need help to show why it matters.","I explain what clients need, why, and how many of them asked for it.","My feedback often changes what we build, because it shows a clear need.","I can teach others how to turn client feedback into useful input."],
  "c04": ["I have not set up a new client yet.","I help with one part of the setup, with clear steps to follow.","I set up small clients, and I ask for help when the data has problems.","I set up new clients completely and check that everything works.","I set up even large clients on time, and I find data problems before they cause trouble.","I can teach others how to set up a new client."],
  "c05": ["I have not trained clients yet.","I help in a session that someone else leads.","I lead simple sessions, but I find it hard to answer some questions.","I lead clear sessions, and people can use the platform afterward.","I adapt each session to the people in the room, and they start using the platform right away.","I can prepare others to train clients."],
  "c06": ["I am still discovering the platform.","I know the main screens, but I need help to explain them.","I know the parts I use often, but I am less sure about the rest.","I know the platform well and explain it simply.","I know it in depth and can show each client what is most useful for them.","I can teach new team members the whole platform."],
  "c07": ["I have not handled student data with clients yet.","I follow the rules when someone tells me what I can share.","I know the main rules, but I still check with others in some cases.","I check who is asking and share only what they are allowed to see.","I notice risky requests quickly and help clients to protect their data too.","I can teach the team how to protect student data when helping clients."],
  "c08": ["I do not look after my own clients yet.","I help someone who looks after a group of clients.","I look after a few clients, with support when something is difficult.","I look after my group of clients, and I speak to them regularly.","My clients trust me, stay with us, and recommend us to others.","I can teach others how to build strong client relationships."],
  "c09": ["I have not looked at how clients use the platform yet.","I look at the numbers when someone asks me to.","I notice big changes, but I need help to understand the reason.","I check the use regularly and contact clients when it drops.","I see early signs that others miss, and use goes up again after I act.","I can teach others how to read the numbers and act on them."],
  "c12": ["I have not built a plan with a client yet.","I add information to a plan that someone else leads.","I have built a simple plan, with help to set clear goals.","I agree on clear goals with each key client and check them regularly.","My clients reach their goals, and we can show the results together.","I can teach others how to build a success plan with a client."],
  "c13": ["I have not worked on a renewal yet.","I prepare information for a renewal that someone else leads.","I handle simple renewals, with help on price or difficult questions.","I start renewals early and lead them to the end.","My clients renew with confidence, and many choose to do more with us.","I can teach others how to prepare and lead a renewal."],
  "c14": ["I have not worked with a client who wants to leave yet.","I tell someone when a client seems unhappy.","I help to keep the client, while someone else leads.","I find the real reason and agree on a plan that often keeps the client.","I see the risk early and win back even very unhappy clients.","I can teach others how to win back a client's trust."],
  "c17": ["I have not worked with our most important clients yet.","I support someone who looks after these clients.","I look after some of these clients, with support in leadership meetings.","I look after important clients and speak to their leaders with confidence.","Their leaders see us as a partner and ask for our advice.","I can prepare others to work with important clients and their leaders."],
  "c15": ["I have not guided a junior colleague yet.","I answer their questions when they ask.","I help them with some clients, but not in a regular way.","I guide junior colleagues regularly and help them improve.","People I guide soon look after their own clients well.","I can teach others how to guide junior team members."],
  "c16": ["I have not set how we support clients yet.","I follow our way of working and share small ideas.","I have improved one step, with support.","I set how we support clients, and the team follows it.","Our way of working is clear, and every client gets the same good service.","I can prepare others to improve how we support clients."],
  "c18": ["I have not measured client satisfaction yet.","I collect answers or numbers for someone else.","I follow the numbers, but I need help to decide what to change.","I measure satisfaction and renewals, and I act on the results.","The numbers improve year after year because of changes I made.","I can teach others how to measure and improve client satisfaction."],
  "c19": ["I have not joined this kind of planning yet.","I give information about my clients when someone asks.","I have joined the planning and suggested ideas for some clients.","I plan client growth together with sales, product, and leadership.","Leadership relies on my view of clients to decide where we grow.","I can teach others how to plan client growth with other teams."],
  "w01": ["I still find it hard to explain technical topics simply.","I sometimes explain it well, but people often have more questions.","I often explain things clearly, except for the most complex topics.","Most people understand me the first time.","I explain even hard topics so that anyone can understand them."],
  "w02": ["I often disagree before I hear everything.","I listen first when the topic is calm.","I often ask questions first, but not when I feel strongly.","I usually listen and ask before I disagree.","I always try to understand first, even in difficult discussions."],
  "w03": ["I do not give feedback to others yet.","I give feedback sometimes, but it can be too general.","I often give clear feedback, but I avoid the difficult topics.","My feedback is usually clear, useful, and kind.","I give honest and respectful feedback, even when it is difficult to say."],
  "w04": ["I still find feedback hard to hear.","I accept feedback when I already agree with it.","I often accept feedback well, but I sometimes explain too much.","I usually listen, say thank you, and use the feedback.","I welcome feedback of any kind and act on it."],
  "w05": ["I focus on my own work and rarely help others.","I help when someone asks me directly.","I often help, when I have time.","I usually notice when someone is stuck, and I offer to help.","People know they can count on me, and I help without taking over."],
  "w24": ["I still find it hard to stay professional when I write or speak at work.","I am professional in formal emails, but less careful in chats or calls.","I am often professional, but my tone changes when I am stressed or upset.","My messages are usually clear, polite, and right for the person I am talking to.","I stay clear, calm, and respectful with everyone, even in difficult moments."],
  "w06": ["I usually keep a disagreement to myself or tell someone else.","I speak to the person sometimes, but often too late.","I often speak to the person directly about small things.","I usually speak to the person directly and in private.","I always raise it directly, early, and with respect."],
  "w07": ["I am still working on starting on time and being easy to reach.","I am on time on some days, but people sometimes cannot reach me.","I am often on time and easy to reach, with some exceptions.","I am on time and easy to reach on almost all days.","People can always count on me to be there during working hours."],
  "w08": ["I am often late to meetings.","I am on time for some meetings, mostly the important ones.","I am often on time, but I am late now and then.","I am on time for almost all meetings.","I am always there when the meeting starts, ready to begin."],
  "w09": ["I usually tell people after I am already late or absent.","I sometimes tell people before, but at the last minute.","I often tell people early, but I forget to say who covers my work.","I usually tell people early and plan who covers urgent work.","I always tell people as early as I can, with a clear plan for my work."],
  "w10": ["I usually join meetings without preparing.","I prepare for the most important meetings.","I often prepare, when I have time before the meeting.","I usually read what is needed and bring my questions.","I am always prepared, and it makes the meeting shorter and better."],
  "w11": ["I rarely speak in meetings.","I speak when someone asks me a question.","I often share useful points, but I sometimes go off topic.","I usually give clear, short points that help the discussion.","I always add something useful and help the group stay on topic."],
  "w12": ["I often forget what I agreed to do in a meeting.","I follow up when someone reminds me.","I often follow up, but some points take too long.","I usually finish my actions before the next meeting.","I always finish my actions on time and tell people when they are done."],
  "w13": ["I still find it hard to do things by the date I promised.","I keep my promises sometimes, when nothing else comes up.","I often do what I promised, but some dates are missed.","I usually do what I promised, and I say early if I cannot.","People never need to check on me, because I do what I say."],
  "w15": ["I need others to tell me what to do first.","I manage my time well on quiet days.","I often manage my priorities well, but busy weeks are hard.","I usually choose the right order and finish on time.","I manage my time well even in very busy weeks, and I help others see what matters."],
  "w16": ["I usually hand over my work without checking it again.","I check my work when it is important.","I often check my work, but small mistakes still get through.","I usually check my work, and few mistakes are found later.","I always check my work carefully, and people trust it as it is."],
  "w17": ["I often forget to update my tickets.","I update them when someone asks me.","I often update them, but not always on the same day.","My tickets usually show the real status.","My tickets are always up to date, and nobody needs to ask me."],
  "w18": ["People often wait a long time for my reply.","I reply quickly to some people or urgent topics.","I often reply on the same day, but I miss some messages.","I usually reply in good time, or say when I will.","People always know they will hear from me in good time."],
  "w19": ["I still find it hard to work well close to a deadline.","I manage small deadlines, but bigger ones affect my work.","I often stay focused, but my quality can drop.","I usually stay calm and keep the quality good.","I stay calm, focus on what matters, and help the team stay calm too."],
  "w20": ["New tools take me a long time to learn.","I learn a new tool when someone shows me step by step.","I often learn new tools by myself, but I need some time.","I usually learn a new tool quickly and use it in my work.","I learn new tools fast, and I am often the one others ask about them."],
  "w21": ["I do not ask for feedback yet.","I ask for feedback when I am unsure about something.","I often ask, mostly on bigger work.","I usually ask for feedback and use it to improve.","I ask for feedback regularly, even when I think the work is good."],
  "w22": ["I usually keep what I learn to myself.","I share something when a teammate asks me.","I often share useful things, mostly in private chats.","I usually share what I learn with the whole team.","I share regularly, and the team works better because of it."],
  "w23": ["I still find it hard to say that I made a mistake.","I admit a mistake when someone asks me about it.","I often admit my mistakes, but some of them happen again.","I usually say it early and fix what caused it.","I always say it right away, and I make sure that it does not happen again."],
};
/** The points' short names, by number: technical and own skills, then work and people skills. */
const POINT = ["","Not yet","Learning","Getting there","Good at this","Strong","Could teach it"];
const WPOINT = ["","Not yet","Sometimes","Often","Usually","Almost always"];
/** What each point means for a skill the person adds themselves. */
const OWN = [
  "",
  "",
  "I am learning this and need a lot of help.",
  "I can do this with some help.",
  "I do this well and rarely need help.",
  "I do this very well, and others count on me for it.",
  "I can teach others how to do this."
];
/** The work style, 1 (responsive) to 5 (proactive). */
const STYLE = [
  "",
  "I do my best work with clear tasks, and I focus on finishing them.",
  "I mostly follow the plan, and sometimes suggest something new.",
  "I follow the plan and start new things about equally.",
  "I often suggest or start things, and still follow the plan.",
  "I do my best work when I look for what is needed and start it myself."
];
const QUESTIONS = [
  ["challenge","The most challenging task you handled this year","What made it hard, and how did you get through it?"],
  ["proud","The work you are most proud of this year","What was your part in it, and what was the result?"],
  ["lesson","Something that did not go well","What happened, and what would you do differently?"],
  ["grew","The skill you improved the most this year","What can you do now that you could not do a year ago?"],
  ["gap","The skill you most want to improve next","Why this one?"],
  ["targets","Your targets for next year","Up to three, one per line. Make each one something that can be checked."],
  ["support","Support you need","Training, mentoring, tools, or a type of work that would help you reach those targets."],
  ["other","Anything else your manager should know",""],
];
/** Drawings (inside a 32x32 svg) for the areas, the reflection questions and the section headings. */
const ICONS = {
  "headset": "<path d=\"M5 18v-3a11 11 0 0 1 22 0v3\"/><rect class=\"f\" x=\"3\" y=\"17\" width=\"7\" height=\"10\" rx=\"3\"/><rect class=\"f\" x=\"22\" y=\"17\" width=\"7\" height=\"10\" rx=\"3\"/><path d=\"M26 27c0 2-3 3-7 3\"/>",
  "medal": "<path class=\"f\" d=\"M9 3h14l-4 9h-6z\"/><circle class=\"f\" cx=\"16\" cy=\"20\" r=\"9\"/><path d=\"M16 15l1.500 3.200 3.500.4-2.600 2.300.7 3.500-3.100-1.800-3.100 1.800.7-3.500-2.600-2.300 3.500-.4z\"/>",
  "plus": "<circle class=\"f\" cx=\"16\" cy=\"16\" r=\"13\"/><path d=\"M16 10v12M10 16h12\"/>",
  "balance": "<path class=\"f\" d=\"M2 19l5-10 5 10a5 5 0 0 1-10 0zM20 19l5-10 5 10a5 5 0 0 1-10 0z\"/><path d=\"M16 4v24M10 28h12M5 9h22\"/>",
  "rocket": "<path class=\"f\" d=\"M16 3c6 4 8 10 6 18H10C8 13 10 7 16 3z\"/><circle cx=\"16\" cy=\"12\" r=\"2.500\"/><path d=\"M10 15l-5 5v5l5-4M22 15l5 5v5l-5-4M14 25v3M18 25v3\"/>",
  "box": "<path class=\"f\" d=\"M4 10l12-6 12 6v13l-12 6-12-6z\"/><path d=\"M4 10l12 6 12-6M16 16v13M10 7l12 6v5\"/>",
  "cal": "<rect class=\"f\" x=\"4\" y=\"6\" width=\"24\" height=\"22\" rx=\"4\"/><path d=\"M4 13h24M11 3v6M21 3v6M10 19h3M19 19h3M10 24h3\"/>",
  "code": "<rect class=\"f\" x=\"3\" y=\"5\" width=\"26\" height=\"22\" rx=\"4\"/><path d=\"M11 12l-4 4 4 4M15 21l3-10M21 18l2 2 4-5\"/>",
  "bug": "<path class=\"f\" d=\"M9 15a7 7 0 0 1 14 0v5a7 7 0 0 1-14 0z\"/><path d=\"M12 9a4 4 0 0 1 8 0M16 9v18M9 14l-5-3M23 14l5-3M9 19H3M23 19h6M10 24l-5 3M22 24l5 3\"/>",
  "arch": "<rect class=\"f\" x=\"11\" y=\"3\" width=\"10\" height=\"8\" rx=\"2\"/><rect class=\"f\" x=\"3\" y=\"21\" width=\"10\" height=\"8\" rx=\"2\"/><rect class=\"f\" x=\"19\" y=\"21\" width=\"10\" height=\"8\" rx=\"2\"/><path d=\"M16 11v5M8 21v-5h16v5\"/>",
  "chat": "<path class=\"f\" d=\"M3 7a3 3 0 0 1 3-3h13a3 3 0 0 1 3 3v7a3 3 0 0 1-3 3h-8l-5 4v-4a3 3 0 0 1-3-3z\"/><path d=\"M26 11a3 3 0 0 1 3 3v7a3 3 0 0 1-3 3v4l-5-4h-6a3 3 0 0 1-2-1M8 9h9M8 13h5\"/>",
  "cap": "<path class=\"f\" d=\"M2 12l14-7 14 7-14 7z\"/><path class=\"f\" d=\"M8 15v7c4 4 12 4 16 0v-7\"/><path d=\"M8 15v7c4 4 12 4 16 0v-7M29 12v9\"/>",
  "shield": "<path class=\"f\" d=\"M16 3l11 4v8c0 7-5 12-11 14C10 27 5 22 5 15V7z\"/><rect x=\"11\" y=\"14\" width=\"10\" height=\"8\" rx=\"2\"/><path d=\"M13 14v-2a3 3 0 0 1 6 0v2\"/>",
  "flask": "<path class=\"f\" d=\"M9 19h14l4 7a2 2 0 0 1-2 3H7a2 2 0 0 1-2-3z\"/><path d=\"M13 3v9L5 26a2 2 0 0 0 2 3h18a2 2 0 0 0 2-3l-8-14V3M10 3h12M9 19h14M13 24h.1M19 23h.1\"/>",
  "target": "<circle class=\"f\" cx=\"15\" cy=\"17\" r=\"12\"/><circle cx=\"15\" cy=\"17\" r=\"7\"/><circle cx=\"15\" cy=\"17\" r=\"2\"/><path d=\"M15 17L26 6M26 6V2M26 6h4\"/>",
  "gear": "<circle class=\"f\" cx=\"16\" cy=\"16\" r=\"9\"/><circle cx=\"16\" cy=\"16\" r=\"4\"/><path d=\"M16 3v4M16 25v4M3 16h4M25 16h4M7 7l3 3M22 22l3 3M25 7l-3 3M10 22l-3 3\"/>",
  "horn": "<path class=\"f\" d=\"M4 13h6l13-8v22l-13-8H4z\"/><path d=\"M8 19l2 9h4l-2-8M27 12a5 5 0 0 1 0 8\"/>",
  "server": "<rect class=\"f\" x=\"4\" y=\"4\" width=\"24\" height=\"10\" rx=\"3\"/><rect class=\"f\" x=\"4\" y=\"18\" width=\"24\" height=\"10\" rx=\"3\"/><path d=\"M9 9h.1M9 23h.1M15 9h8M15 23h8M16 14v4\"/>",
  "bell": "<path class=\"f\" d=\"M7 21V14a9 9 0 0 1 18 0v7l3 4H4z\"/><path d=\"M13 28a3 3 0 0 0 6 0M16 5V3M3 9a9 9 0 0 1 2-4M29 9a9 9 0 0 0-2-4\"/>",
  "flag": "<path class=\"f\" d=\"M7 5c6-4 11 4 18 0v13c-7 4-12-4-18 0z\"/><path d=\"M7 3v26M4 29h6\"/>",
  "people": "<circle class=\"f\" cx=\"11\" cy=\"10\" r=\"5\"/><path class=\"f\" d=\"M2 27c0-6 4-9 9-9s9 3 9 9z\"/><path d=\"M20 5a5 5 0 0 1 0 10M23 18c4 1 7 4 7 9h-5\"/>",
  "clock": "<circle class=\"f\" cx=\"16\" cy=\"17\" r=\"12\"/><path d=\"M16 10v7l5 3M6 4L3 7M26 4l3 3\"/>",
  "list": "<rect class=\"f\" x=\"5\" y=\"5\" width=\"22\" height=\"24\" rx=\"4\"/><rect x=\"11\" y=\"2\" width=\"10\" height=\"6\" rx=\"2\"/><path d=\"M10 15l2 2 3-4M18 15h5M10 22l2 2 3-4M18 23h5\"/>",
  "sprout": "<path class=\"f\" d=\"M16 16C16 9 11 6 4 6c0 7 4 11 12 10z\"/><path class=\"f\" d=\"M16 20c0-6 4-9 12-9 0 7-5 10-12 9z\"/><path d=\"M16 29V14M9 29h14\"/>",
  "laptop": "<rect class=\"f\" x=\"6\" y=\"5\" width=\"20\" height=\"15\" rx=\"3\"/><path d=\"M2 25h28M13 10l-3 3 3 3M19 10l3 3-3 3\"/>",
  "smile": "<circle class=\"f\" cx=\"16\" cy=\"16\" r=\"13\"/><path d=\"M10 19c2 5 10 5 12 0M11 12v1M21 12v1\"/>",
  "id": "<rect class=\"f\" x=\"3\" y=\"6\" width=\"26\" height=\"20\" rx=\"4\"/><circle cx=\"11\" cy=\"14\" r=\"3\"/><path d=\"M6 22c1-5 9-5 10 0M20 13h5M20 18h5\"/>",
  "star": "<path class=\"f\" d=\"M16 3l4 8 9 1-7 6 2 9-8-4-8 4 2-9-7-6 9-1z\"/>",
  "bars": "<rect class=\"f\" x=\"4\" y=\"19\" width=\"6\" height=\"9\" rx=\"1.5\"/><rect class=\"f\" x=\"13\" y=\"13\" width=\"6\" height=\"15\" rx=\"1.5\"/><rect class=\"f\" x=\"22\" y=\"6\" width=\"6\" height=\"22\" rx=\"1.5\"/><path d=\"M4 11l6-5M10 6H6M10 6v4\"/>",
  "bulb": "<path class=\"f\" d=\"M10 21a9 9 0 1 1 12 0v3H10z\"/><path d=\"M12 28h8M16 24v-7M13 14l3 3 3-3\"/>",
  "mount": "<path class=\"f\" d=\"M2 27L12 9l6 10 3-4 9 12z\"/><path d=\"M12 9V2l6 2.500-6 2.500M9 15l3 2 3-2\"/>",
  "cup": "<path class=\"f\" d=\"M9 4h14v8a7 7 0 0 1-14 0z\"/><path d=\"M9 7H4c0 5 2 7 5 7M23 7h5c0 5-2 7-5 7M16 19v5M10 28h12M12 28c0-3 2-4 4-4s4 1 4 4\"/>",
  "rain": "<path class=\"f\" d=\"M9 19a6 6 0 0 1 0-12 8 8 0 0 1 15 2 5 5 0 0 1 0 10z\"/><path d=\"M10 23l-1 4M16 23l-1 4M22 23l-1 4\"/>",
  "up": "<path class=\"f\" d=\"M4 27V21l8-7 6 5L28 8v19z\"/><path d=\"M4 21l8-7 6 5L28 7M28 7h-6M28 7v6\"/>",
  "stairs": "<path class=\"f\" d=\"M3 28v-6h7v-6h7v-6h7V28z\"/><path d=\"M3 22h7v-6h7v-6h7V4M24 4l-4 4M24 4l4 4\"/>",
  "buoy": "<circle class=\"f\" cx=\"16\" cy=\"16\" r=\"13\"/><circle cx=\"16\" cy=\"16\" r=\"5\"/><path d=\"M7 7l5 5M25 7l-5 5M7 25l5-5M25 25l-5-5\"/>",
  "note": "<path class=\"f\" d=\"M5 6a3 3 0 0 1 3-3h11l8 8v15a3 3 0 0 1-3 3H8a3 3 0 0 1-3-3z\"/><path d=\"M19 3v8h8M10 17h12M10 23h8\"/>",
};
const AREA_ICON = {
  "Supporting clients": "headset",
  "Onboarding and training": "cap",
  "Client relationships": "people",
  "Leading customer success": "flag",
  "Planning and tracking": "cal",
  "Requirements and delivery": "box",
  "Meetings and clients": "chat",
  "Leading projects": "flag",
  "Delivering work": "box",
  "Planning and estimating": "cal",
  "Code quality and reviews": "code",
  "Debugging and production": "bug",
  "Design and architecture": "arch",
  "Communication and collaboration": "chat",
  "Mentoring and leadership": "cap",
  "Security, data, and AI": "shield",
  "Testing": "flask",
  "Planning and strategy": "target",
  "Automation and tooling": "gear",
  "Communication and leadership": "horn",
  "Pipelines and infrastructure": "server",
  "Incidents and reliability": "bell",
  "Collaboration and leadership": "flag",
  "Working with others": "people",
  "Punctuality and meetings": "clock",
  "Reliability and work habits": "list",
  "Learning and growth": "sprout",
};
const Q_ICON = {
  "challenge": "mount",
  "proud": "cup",
  "lesson": "rain",
  "grew": "up",
  "gap": "stairs",
  "targets": "target",
  "support": "buoy",
  "other": "note",
};

const ROLES = [["dev", "Developer"], ["qa", "QA"], ["ops", "DevOps"], ["pm", "Project Manager"], ["cs", "Customer Success Manager"]];
/** The questions about tasks: [field, hue, question, hint, [value, label]...]. */
const TASKS = [
  ["now", 3, "How complex are the tasks you are usually given?", "Rate them compared with what you can do today.", [["1", "Very easy"], ["2", "Easy"], ["3", "Right for me"], ["4", "Hard"], ["5", "Very hard"]]],
  ["want", 0, "What would you like your next tasks to be?", "There is no wrong answer.", [["easier", "Easier"], ["same", "About the same"], ["harder", "Harder"]]],
];
const MAX_OWN = 20;

/** Who reads the answers: only these two, each in a private 1:1 Teams chat. Found in the organisation by name. */
const RECIPIENTS = [
  { name: "Mohamad Arafeh", first: ["mohamad", "mohammad", "muhammad", "mohammed", "mohamed"], last: "arafeh" },
  { name: "Ahmad Hammoud", first: ["ahmad", "ahmed"], last: "hammoud" },
];

const areas = role => (FORMS[role] ? FORMS[role].concat(WORK) : []);
const isWork = key => key[0] === "w";
const roleLabel = role => (ROLES.find(r => r[0] === role) || [, ""])[1];
const text = v => (typeof v === "string" ? v : "");
const trim = v => text(v).trim();
const obj = v => (v && typeof v === "object" && !Array.isArray(v) ? v : {});

/**
 * The form's answers. skills: rated 2 or more, {c, why, teach, tags}. one: the skills rated 1. na: the ones that aren't
 * part of the person's work. kept: the words of a skill that has no rating now, so moving the slider back restores them.
 */
const blank = (name = "") => ({
  role: "", name, skills: {}, one: {}, na: {}, kept: {}, extra: [], top: [0, 1, 2].map(() => ({ s: "", why: "" })),
  work: { now: "", want: "", why: "" }, style: { v: "", why: "" }, reflect: {}, sentTo: [],
});

/** A stored draft as answers, whatever it holds: also one from the first form (a tick, then a rating from 1). */
function load(draft, name = "") {
  const d = obj(draft), s = blank(name);
  const strings = v => (Array.isArray(v) ? v.filter(x => typeof x === "string") : []);
  s.role = Object.hasOwn(FORMS, text(d.role)) ? d.role : "";
  s.sentTo = strings(d.sentTo);
  for (const [k, v] of Object.entries(obj(d.skills))) {
    if (!LEVELS[k]) continue;
    const words = { why: text(obj(v).why), teach: text(obj(v).teach) }, c = text(obj(v).c);
    if ((isWork(k) ? /^[2-5]$/ : /^[2-6]$/).test(c)) s.skills[k] = { c, ...words, tags: strings(v.tags) };
    else {
      if (c === "1") s.one[k] = true;
      if (words.why || words.teach) s.kept[k] = words;
    }
  }
  for (const k of Object.keys(obj(d.one))) if (LEVELS[k] && !s.skills[k]) s.one[k] = true;
  for (const k of Object.keys(obj(d.na))) if (LEVELS[k] && !s.skills[k] && !s.one[k]) s.na[k] = true;
  for (const [k, v] of Object.entries(obj(d.kept))) if (LEVELS[k] && !s.skills[k]) s.kept[k] = { why: text(obj(v).why), teach: text(obj(v).teach) };
  if (Array.isArray(d.extra))
    s.extra = d.extra.slice(0, MAX_OWN).map(obj).map(x => ({ name: text(x.name), c: /^[2-6]$/.test(text(x.c)) ? x.c : "", why: text(x.why), tags: strings(x.tags) }));
  if (Array.isArray(d.top)) s.top = [0, 1, 2].map(i => ({ s: text(obj(d.top[i]).s), why: text(obj(d.top[i]).why) }));
  for (const [field, , , , options] of TASKS) if (options.some(([v]) => v === obj(d.work)[field])) s.work[field] = d.work[field];
  s.work.why = text(obj(d.work).why);
  s.style = { v: /^[1-5]$/.test(text(obj(d.style).v)) ? d.style.v : "", why: text(obj(d.style).why) };
  for (const [k, v] of Object.entries(obj(d.reflect))) s.reflect[k] = text(v);
  return s;
}

/** A reason is asked from 3 up: below that, the rating says enough. */
const asksWhy = c => Number(c) >= 3;

/** Whether a rated skill still needs something: a reason from 3 up, a tag for a 5 or 6 (when there is anyone to tag), what was taught for a 6. */
function skillNeeds(key, s, canTag = true) {
  if (!s || isWork(key) || !asksWhy(s.c)) return false;
  return !trim(s.why) || (canTag && Number(s.c) >= 5 && !(s.tags || []).length) || (s.c === "6" && !trim(s.teach));
}

/** An added skill nobody wrote anything in: it isn't an answer. */
const ownEmpty = x => !trim(x.name) && !x.c && !trim(x.why);
const ownNeeds = (x, canTag = true) => !ownEmpty(x) && (!trim(x.name) || !x.c || (asksWhy(x.c) && !trim(x.why)) || (canTag && Number(x.c) >= 5 && !(x.tags || []).length));

/** The skills still needing something, in the form's order: their ids, then the added ones as their places in the list. */
function unfinished(state, canTag = true) {
  const keys = areas(state.role).flatMap(([, items]) => items.map(([key]) => key)).filter(key => skillNeeds(key, state.skills[key], canTag));
  state.extra.forEach((x, i) => { if (ownNeeds(x, canTag)) keys.push(i); });
  return keys;
}

function ratedCount(state) {
  let n = state.extra.filter(x => !ownEmpty(x)).length;
  for (const [, items] of areas(state.role)) for (const [key] of items) if (state.skills[key] || state.one[key]) n++;
  return n;
}

/** The parts after the skills that aren't answered yet. They don't stop the form from being sent. */
function openParts(state) {
  const parts = [];
  if (!state.top.every(t => trim(t.s))) parts.push("top 3 skills");
  if (!TASKS.every(([field]) => state.work[field])) parts.push("task questions");
  if (!state.style.v) parts.push("work style");
  return parts;
}

/** The answers as they're sent: every rated skill with its words, then the rest of the form in its order. */
function payload(state, at) {
  const skills = [], notApplicable = [];
  areas(state.role).forEach(([area, items]) => items.forEach(([key, skill]) => {
    if (state.na[key]) { notApplicable.push({ id: key, area, skill }); return; }
    const s = state.skills[key] || (state.one[key] ? { c: "1" } : null);
    if (!s) return;
    const work = isWork(key);
    const row = { id: key, area, kind: work ? "work" : "technical", skill, confidence: Number(s.c), level: (work ? WPOINT : POINT)[s.c], means: LEVELS[key][s.c - 1] };
    if (!work) {
      row.couldTeach = s.c === "6";
      if (asksWhy(s.c)) row.reason = trim(s.why); // words left from a higher rating stay out of what is sent
      if (s.c === "6") row.taught = trim(s.teach);
      if (asksWhy(s.c) && s.tags && s.tags.length) row.tagged = s.tags.slice();
    }
    skills.push(row);
  }));
  const label = field => (TASKS.find(t => t[0] === field)[4].find(([v]) => v === state.work[field]) || [, ""])[1];
  return {
    form: "Self-evaluation",
    name: state.name,
    role: roleLabel(state.role),
    submittedAt: at.toISOString(),
    skills,
    notApplicable,
    otherSkills: state.extra.filter(x => !ownEmpty(x)).map(x => ({
      skill: trim(x.name), confidence: x.c ? Number(x.c) : null, level: x.c ? POINT[x.c] : "", means: x.c ? OWN[x.c] : "",
      ...(asksWhy(x.c) ? { reason: trim(x.why) } : {}), ...(asksWhy(x.c) && x.tags && x.tags.length ? { tagged: x.tags.slice() } : {}),
    })),
    topSkills: state.top.filter(t => trim(t.s) || trim(t.why)).map(t => ({ skill: trim(t.s), why: trim(t.why) })),
    tasks: { complexity: label("now"), next: label("want"), why: trim(state.work.why) },
    workStyle: { point: state.style.v ? Number(state.style.v) : null, scale: "1 responsive, 3 balanced, 5 proactive", means: state.style.v ? STYLE[state.style.v] : "", example: trim(state.style.why) },
    reflection: QUESTIONS.map(([id, question]) => ({ id, question, answer: trim(state.reflect[id]) })),
  };
}

/** A name's words, lower-case, without "Dr." and punctuation. */
const words = s => String(s || "").toLowerCase().replace(/[^\p{L}\p{N}\s-]/gu, " ").split(/\s+/).filter(w => w && w !== "dr");

/** Whether a directory person ({displayName, givenName, surname}) is the recipient: first and last name both theirs. */
function matches(spec, p) {
  const d = words(p.displayName);
  const first = words(p.givenName)[0] || d[0];
  const lasts = words(p.surname).concat(d.slice(1));
  return spec.first.includes(first) && lasts.includes(spec.last);
}

/**
 * The accounts in the list that are the recipient: {people}, or {error} when nobody is. The exact name wins over a
 * longer one; several accounts with the same name are all returned, and each gets the answers.
 */
function pick(spec, people) {
  const seen = new Set();
  const found = people.filter(p => p && p.id && !seen.has(p.id) && seen.add(p.id) && matches(spec, p));
  if (!found.length) return { error: "Management isn't in your organisation's Teams" };
  const exact = found.filter(p => { const d = words(p.displayName); return d.length === 2 && spec.first.includes(d[0]) && d[1] === spec.last; });
  return { people: exact.length ? exact : found };
}

const esc = s => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");

const whose = data => `<p><b>Self-evaluation</b> · ${esc(data.name || "")}${data.role ? " · " + esc(data.role) : ""}</p>`;

/**
 * The Teams messages carrying the answers: a line saying whose they are, then the JSON in a code block (Teams and
 * Crew's chat show it with a Copy button). Long answers are split on line ends into parts that each fit a message.
 */
function messages(data, max = 20000) {
  const lines = JSON.stringify(data, null, 2).split("\n");
  const parts = [];
  let cur = [];
  let size = 0;
  for (const line of lines) {
    const len = esc(line).length + 1;
    if (cur.length && size + len > max) { parts.push(cur.join("\n")); cur = []; size = 0; }
    cur.push(line);
    size += len;
  }
  if (cur.length) parts.push(cur.join("\n"));
  const who = whose(data);
  return parts.map((text, i) =>
    (parts.length > 1 ? who.replace("</p>", ` · part ${i + 1} of ${parts.length}</p>`) : who) +
    `<codeblock class="Json"><code>${esc(text)}</code></codeblock>`);
}

/** The file's name: whose evaluation it is. */
const copyName = state => {
  const who = trim(state.name).replace(/[^\p{L}\p{N} ._-]/gu, "").trim().slice(0, 60);
  return "Self-evaluation" + (who ? " - " + who : "") + ".html";
};

/**
 * The form as one page of its own with the answers inside (form-copy.html, the form people filled in before Crew):
 * whoever opens it in a browser sees the same answers. {people} are the colleagues it can tag. Throws when the
 * page has no place for the answers.
 */
function copy(page, state, people, at) {
  const mark = 'id="saved-answers">', from = page.indexOf(mark), to = from < 0 ? -1 : page.indexOf("</script>", from);
  if (to < 0) throw new Error("The form's page has no place for the answers");
  const skills = {};
  for (const [, items] of areas(state.role)) for (const [key] of items) {
    const s = state.skills[key];
    if (s) skills[key] = asksWhy(s.c) && !isWork(key) ? s : { c: s.c, why: "", teach: "", tags: [] }; // as payload: words left from a higher rating stay out
  }
  const tagged = Object.values(skills).concat(state.extra).flatMap(s => s.tags || []);
  const saved = {
    v: 3, role: state.role, name: state.name, savedAt: at.toISOString(), people: [...new Set([...people, ...tagged])],
    skills, one: state.one, na: state.na, top: state.top, work: state.work, style: state.style, reflect: state.reflect,
    extra: state.extra.filter(x => !ownEmpty(x)).map(x => (asksWhy(x.c) ? x : { ...x, why: "", tags: [] })),
  };
  return page.slice(0, from + mark.length) + JSON.stringify(saved).replace(/</g, "\\u003c") + page.slice(to);
}

/** The Teams message carrying the filled-in form ({id, url, name}: the file in the sender's OneDrive). */
const fileMessage = (data, file) => ({
  body: { contentType: "html", content: whose(data) + `<attachment id="${esc(file.id)}"></attachment>` },
  attachments: [{ id: file.id, contentType: "reference", contentUrl: file.url, name: file.name }],
});

return {
  FORMS, WORK, EX, LEVELS, POINT, WPOINT, OWN, STYLE, QUESTIONS, ICONS, AREA_ICON, Q_ICON, ROLES, TASKS, MAX_OWN, RECIPIENTS,
  areas, isWork, roleLabel, blank, load, skillNeeds, ownEmpty, ownNeeds, unfinished, asksWhy, ratedCount, openParts, payload, words, matches, pick, messages, copy, copyName, fileMessage,
};
});
