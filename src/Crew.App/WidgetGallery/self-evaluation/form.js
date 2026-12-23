// Self-evaluation: the form's content (from the Self-evaluation form) and its pure logic: the answers as JSON, the
// two people they go to, and the Teams messages that carry them. index.html loads it; so does
// node --test tests/widgets/self-evaluation.test.js.
(function (root, factory) {
  const m = factory();
  if (typeof module === "object" && module.exports) module.exports = m; else root.SelfEval = m;
})(this, function () {
"use strict";

const FORMS={
dev:[
 ["Delivering work",[
  ["q08","Completes small, well-defined tasks with guidance"],
  ["q39","Delivers tasks and bug fixes with light guidance"],
  ["q31","Delivers features independently from a clear requirement and design"],
  ["q44","Owns a component, including its quality"],
  ["q17","Delivers small features end to end from a clear spec"],
  ["q03","Supports own features after release: fixes bugs and follow-ups"],
  ["q26","Owns a project end to end: design, delivery, quality"],
  ["q12","Leads delivery of a feature that needs more than one engineer"],
  ["q50","Owns a system across several projects"],
  ["q21","Owns a small service or several related components"]]],
 ["Planning and estimating",[
  ["q35","Estimates reliably and flags delays early"],
  ["q06","Breaks own work into tasks and gives rough estimates"],
  ["q47","Anticipates scaling and technical risks a year ahead"],
  ["q19","Breaks ambiguous problems into deliverable work"]]],
 ["Code quality and reviews",[
  ["q01","Follows the team's coding standards and Git workflow"],
  ["q23","Writes basic tests for own code"],
  ["q10","Acts on review feedback and rarely repeats a mistake"],
  ["q28","Covers own changes with meaningful tests"],
  ["q41","Gives useful code reviews to peers"],
  ["q14","Work passes review with little rework"],
  ["q52","Sets and upholds engineering standards"],
  ["q33","Is a trusted reviewer of others' code"],
  ["q46","Raises the team's engineering practices"]]],
 ["Debugging and production",[
  ["q37","Debugs common issues without help"],
  ["q29","Navigates their area of the codebase alone"],
  ["q05","Resolves production issues in own area"],
  ["q16","Improves the reliability, performance or cost of own system"],
  ["q49","Solves the domain's hardest problems"]]],
 ["Design and architecture",[
  ["q24","Proposes the technical design for own features"],
  ["q42","Makes and explains sound technical trade-offs"],
  ["q09","Documents design decisions"],
  ["q36","Sets the technical direction for a team"],
  ["q18","Contributes to project-level design decisions"],
  ["q51","Owns architecture across the product"],
  ["q02","Others rely on their judgment in design reviews"],
  ["q30","Leads build, buy and platform decisions"],
  ["q13","Sets technical direction for a domain across teams"],
  ["q45","Shapes company technical strategy"]]],
 ["Communication and collaboration",[
  ["q07","Asks for help early instead of staying blocked"],
  ["q20","Knows when to escalate design or cross-system questions"],
  ["q38","Reports status and risks to stakeholders directly"],
  ["q27","Handles work that touches other systems or teams"],
  ["q48","Plans directly with product and leadership"],
  ["q15","Influences decisions in other teams"],
  ["q34","Represents engineering to clients and partners"],
  ["q04","Aligns several teams on a shared design"],
  ["q43","Acts as the CTO's technical partner"]]],
 ["Mentoring and leadership",[
  ["q22","Onboards new engineers to their area"],
  ["q40","Mentors mid-level engineers"],
  ["q11","Guides junior engineers day to day"],
  ["q32","Can act as Tech Lead: task breakdown, code quality, delivery"],
  ["q25","Mentors senior engineers"]]]
],
qa:[
 ["Testing",[
  ["r04","Executes test cases accurately"],
  ["r07","Runs regression cycles reliably"],
  ["r02","Writes clear, reproducible bug reports"],
  ["r11","Owns testing of a feature independently"],
  ["r16","Covers edge and negative cases, not only the happy path"],
  ["r13","Tests APIs directly, not only through the UI"]]],
 ["Planning and strategy",[
  ["r09","Writes test plans and flags requirement gaps before development"],
  ["r18","Owns the test strategy for a project"],
  ["r05","Plans performance and security testing"],
  ["r14","Gives release sign-off for own area"]]],
 ["Automation and tooling",[
  ["r01","Writes and maintains automated tests"],
  ["r12","Decides what to automate and adds it to the CI pipeline"],
  ["r08","Owns test architecture and tooling across the product"]]],
 ["Communication and leadership",[
  ["r15","Reports quality status and risks to stakeholders"],
  ["r03","Sets the quality practices for a team"],
  ["r17","Mentors testers and can act as QA Lead"],
  ["r06","Sets quality standards and release gates"],
  ["r10","Plans directly with product and leadership"]]]
],
ops:[
 ["Pipelines and infrastructure",[
  ["v15","Handles routine requests by following runbooks"],
  ["v11","Fixes common pipeline failures"],
  ["v07","Builds a CI/CD pipeline for a service independently"],
  ["v02","Makes changes through infrastructure as code, not by hand"],
  ["v18","Owns a platform component, including its reliability"],
  ["v05","Owns an infrastructure project end to end"]]],
 ["Incidents and reliability",[
  ["v09","Reads logs and dashboards to describe a problem"],
  ["v13","Takes part in the on-call rotation"],
  ["v01","Resolves incidents in own area and sets up useful alerts"],
  ["v16","Leads the response to major incidents and the postmortem"]]],
 ["Design and architecture",[
  ["v04","Designs own changes with a rollback plan"],
  ["v12","Makes and explains trade-offs between cost, reliability and speed"],
  ["v17","Owns platform and cloud architecture across the product"],
  ["v08","Sets security, reliability and cost standards"]]],
 ["Collaboration and leadership",[
  ["v10","Improves how development teams build and deploy"],
  ["v03","Sets the platform direction for a team"],
  ["v14","Mentors engineers and can act as DevOps Lead"],
  ["v06","Plans directly with product and leadership"]]]
]
};
/* Shared by every role */
const WORK=[
 ["Working with others",[
  ["w01", "Explains technical topics clearly to non-technical people"],
  ["w02", "Listens and asks questions before disagreeing"],
  ["w03", "Gives feedback that is specific and respectful"],
  ["w04", "Takes feedback without getting defensive"],
  ["w05", "Helps teammates when they are stuck"],
  ["w06", "Raises disagreements directly with the person involved"]]],
 ["Punctuality and meetings",[
  ["w07", "Starts work on time and is reachable during working hours"],
  ["w08", "Joins meetings on time"],
  ["w09", "Gives early notice of absence or lateness"],
  ["w10", "Comes to meetings prepared"],
  ["w11", "Contributes in meetings and stays on topic"],
  ["w12", "Follows up on action items after meetings"]]],
 ["Reliability and work habits",[
  ["w13", "Keeps commitments"],
  ["w14", "Takes initiative without being asked"],
  ["w15", "Manages own time and priorities"],
  ["w16", "Checks own work for mistakes before handing it over"],
  ["w17", "Keeps tickets and status up to date"],
  ["w18", "Replies to messages in a reasonable time"],
  ["w19", "Stays effective under deadline pressure"]]],
 ["Learning and growth",[
  ["w20", "Picks up a new tool or technology quickly"],
  ["w21", "Asks for feedback on own work"],
  ["w22", "Shares what they learn with the team"],
  ["w23", "Admits mistakes and learns from them"]]]
];
const EX={"q08": "You were given a ticket to add a \"last login\" column to the users table, asked a teammate two questions, and delivered it the same week.", "q39": "A ticket said the date filter ignored time zones. You found the cause and fixed it with one short check-in with your lead.", "q31": "Given the spec and the agreed design for a CSV export, you built, tested and released it without anyone guiding the steps.", "q44": "The notifications module is yours: you fix its bugs, keep its tests passing, and people come to you before changing it.", "q17": "You built a \"forgot password\" flow from the written spec: the API, the screen, the tests and the release.", "q03": "A week after your report page went live, users found a rounding error. You picked it up and shipped the fix yourself.", "q26": "You led a new payments integration from the first design document to go-live, including the test plan and the release.", "q12": "You split a bulk-import feature into tasks for yourself and two teammates, tracked progress, and merged it on time.", "q50": "The reporting service has been yours through three projects. You decide how it evolves and keep it healthy.", "q21": "You look after the email service together with the templates and the scheduler that depend on it.", "q35": "You estimated five days for a task, saw on day two that an API was missing, and told your lead that day instead of at the deadline.", "q06": "Given \"add file upload\", you listed the API, storage, screen and tests as separate tasks with a rough number of days for each.", "q47": "You warned that the database would not cope with next year's expected user growth and proposed a plan before it became urgent.", "q19": "Asked to \"make the dashboard faster\", you measured it, found the three slowest queries, and turned them into scoped tickets.", "q01": "Your branches follow the naming rule, your commits are small, and your pull requests pass the automated checks the first time.", "q23": "When you added a discount calculation, you added unit tests for the normal case and for a zero value.", "q10": "A reviewer asked you to handle empty lists. Since then you check for them without being reminded.", "q28": "Your tests for a login change covered a wrong password, a locked account and an expired session, not only the successful login.", "q41": "In a review you spotted a missing permission check and suggested a simpler query, with a clear explanation.", "q14": "Your last few pull requests were approved with only minor comments.", "q52": "You wrote the team's API guidelines and made the automated checks enforce them.", "q33": "Teammates ask for your review on risky changes, and your approval is enough to merge.", "q46": "You introduced automated tests in the build pipeline and got the whole team to adopt them.", "q37": "A page returned an error. You read the logs, found an empty value that the code did not expect, and fixed it yourself.", "q29": "Asked where enrollment emails are sent from, you can find the code and explain the flow without asking anyone.", "q05": "Users could not upload files. You traced it to an expired storage key, fixed it, and wrote down what happened.", "q16": "You added caching to the search service and cut its response time in half.", "q49": "A data mismatch had gone unexplained for months. You found the timing bug behind it and fixed it.", "q24": "Before building notifications, you wrote a short design covering the data model, the API and the options you rejected.", "q42": "You chose a simple scheduled job over a message queue and explained why the extra complexity was not worth it yet.", "q09": "You recorded why the team chose the database's built-in search over a separate search engine, so the next person understands.", "q36": "You decided the team would split the large application into modules over two quarters and laid out the order.", "q18": "In the design review for a new billing project, your suggestion on how to model invoices was adopted.", "q51": "You define how the services communicate with each other and approve any change to that.", "q02": "Other teams ask you to join their design reviews because your questions catch problems early.", "q30": "You compared building video hosting in-house with buying a service, and your recommendation was the one followed.", "q13": "You defined how all teams handle sign-in and permissions and guided them through adopting it.", "q45": "You proposed the multi-year platform plan that leadership now uses for hiring and budgeting.", "q07": "After an hour stuck on a failing build, you asked a teammate instead of losing the whole day.", "q20": "Your feature needed a change to a shared table, so you raised it with the team that owns it before touching it.", "q38": "Each week you tell the product manager what is done, what is at risk, and what you need from them.", "q27": "Your feature needed a new field from another team's API. You agreed on it with them and coordinated the release.", "q48": "You take part in quarterly planning and help decide what engineering can commit to.", "q15": "You convinced the mobile team to reuse your way of paging through API results instead of creating their own.", "q34": "You joined a client's technical evaluation call and answered their security and integration questions.", "q04": "Three teams logged errors in different ways. You got them to agree on one format.", "q43": "The CTO asks for your view before major technical decisions and relies on you to work out the details.", "q22": "A new hire joined. You walked them through the module, helped set up their environment, and gave them a first task.", "q40": "You meet a mid-level engineer regularly and helped them deliver their first design on their own.", "q11": "A junior teammate comes to you with questions, and you review their work and explain the reasons behind your comments.", "q32": "While the lead was away, you ran the sprint: split the work, reviewed the code, and shipped on time.", "q25": "You coach a senior engineer on leading cross-team work and give feedback on their design documents.", "r04": "You ran the 40 checkout test cases exactly as written and recorded each result.", "r07": "Before each release you run the full regression set and finish it on schedule.", "r02": "Your bug report had the exact steps, the expected and actual result, and a screenshot. The developer reproduced it on the first try.", "r11": "You were given a new messaging feature and planned, ran and reported its testing without supervision.", "r16": "For a sign-up form, you tested an empty email, a very long name and a duplicate account, not only a valid sign-up.", "r13": "You called the enrollment API directly with invalid data and found an error the screen never showed.", "r09": "Reading the spec for grade exports, you noticed it did not say what happens with missing grades and raised it before coding started.", "r18": "For a mobile app project you decided what to test, on which devices, and when testing counts as done.", "r05": "You planned a load test for 5,000 users at the same time ahead of the busiest week of the year.", "r14": "You reviewed the open bugs and test results for the reports area and confirmed it was ready to release.", "r01": "You wrote automated tests for login and keep them working as the screens change.", "r12": "You chose the 20 most critical checks, automated them, and made them run on every build.", "r08": "You selected the automation framework and set how every team structures its tests.", "r15": "Before a release you told the product manager which areas were solid and which carried risk.", "r03": "You introduced a rule that every story needs acceptance criteria before development starts.", "r17": "You assigned the testing work for a release, reviewed a junior tester's cases, and gave the sign-off.", "r06": "You defined that no release goes out with an open critical bug or a failing automated test run.", "r10": "You take part in release planning and say how much testing time each feature needs.", "v15": "A developer needed access to the staging database. You followed the documented steps and granted it.", "v11": "The build failed because of an expired token. You renewed it and reran the pipeline.", "v07": "You set up build, test and deployment for a new service from scratch.", "v02": "You added a new storage bucket by changing the infrastructure code and going through review, not by clicking in the cloud console.", "v18": "The monitoring setup is yours: you upgrade it, fix it, and make sure it stays up.", "v05": "You led a migration to a new cloud region from the plan to the final switch-over.", "v09": "You saw the error rate climbing on the dashboard, found the matching errors in the logs, and described the problem clearly to the team.", "v13": "You are on call one week a month and respond to alerts.", "v01": "A server's disk filled up. You fixed it and added an alert at 80 percent so it is caught earlier next time.", "v16": "During an outage you coordinated the fix, kept everyone informed, and wrote the postmortem afterward.", "v04": "Before upgrading the database, you wrote down the steps and how to go back if it failed.", "v12": "You recommended two smaller servers instead of one large one and explained the difference in cost and reliability.", "v17": "You define how environments, networks and clusters are laid out for the whole product.", "v08": "You set the rule that all data is encrypted and every service has a backup and a budget alert.", "v10": "You cut the build time from 20 minutes to 6, so developers release more often.", "v03": "You decided the team would move to containers this year and planned the steps.", "v14": "You set the team's priorities for the quarter and coach a junior engineer on handling on-call.", "v06": "You join planning to say what infrastructure a new feature needs and what it will cost."};
Object.assign(EX,{"w01": "A school coordinator asked why reports were delayed. You explained it in two sentences without technical terms.", "w02": "You thought a teammate's approach was wrong, asked why they chose it, and learned about a limit you had not known.", "w03": "Instead of \"this is messy\", you told a teammate which part was hard to follow and suggested how to split it.", "w04": "Your work was sent back with many comments. You asked about two of them, fixed the rest, and thanked the reviewer.", "w05": "A teammate was blocked on their setup. You spent 20 minutes with them until it worked.", "w06": "You were unhappy with how a task was handed to you, so you spoke to that person privately instead of complaining to others.", "w07": "Teammates know when you are online and can reach you without chasing you.", "w08": "You are in the daily standup when it starts, so nobody has to wait or repeat things for you.", "w09": "You had an appointment on Tuesday and told the team on Monday, including who would cover your urgent task.", "w10": "Before a planning meeting you read the tickets and came with your questions ready.", "w11": "You gave a short, clear update and suggested moving a long side discussion to a separate call.", "w12": "You agreed in a meeting to check a problem with the vendor, and you shared the answer the next day without a reminder.", "w13": "You said the fix would be ready on Thursday, and it was.", "w14": "You noticed the setup guide was out of date and corrected it before anyone complained.", "w15": "Two urgent requests arrived together. You checked which mattered more, did it first, and told the other person when to expect theirs.", "w16": "Before passing on a task, you went through it once more and caught a wrong label and a broken link.", "w17": "Anyone opening your ticket can see where it stands without messaging you.", "w18": "You were busy when a question came in, so you replied \"I will check this after lunch\" and then did.", "w19": "In the last week before a launch you stayed calm, focused on what was essential, and kept the quality up.", "w20": "The team moved to a tool you had never used, and within two weeks you were working in it comfortably.", "w21": "After finishing a task, you asked a colleague what you could have done better.", "w22": "You found a faster way to do a common task and showed it to the team in ten minutes.", "w23": "You broke something in a release, said so right away, and added a step to stop it from happening again."});
const QUESTIONS=[
 ["challenge","The most challenging task you handled this year","What made it hard, and how did you get through it?"],
 ["proud","The work you are most proud of this year","What was your part in it, and what was the result?"],
 ["lesson","Something that did not go well","What happened, and what would you do differently?"],
 ["grew","The skill you improved the most this year","What can you do now that you could not do a year ago?"],
 ["gap","The skill you most want to improve next","Why this one?"],
 ["targets","Your targets for next year","Up to three, one per line. Make each one something that can be checked."],
 ["support","Support you need","Training, mentoring, tools, or a type of work that would help you reach those targets."],
 ["other","Anything else your manager should know",""]
];

const ROLES = [["dev", "Developer"], ["qa", "QA"], ["ops", "DevOps"]];

/** Who reads the answers: only these two, each in a private 1:1 Teams chat. Found in the organisation by name. */
const RECIPIENTS = [
  { name: "Mohamad Arafeh", first: ["mohamad", "mohammad", "muhammad", "mohammed", "mohamed"], last: "arafeh" },
  { name: "Ahmad Hammoud", first: ["ahmad", "ahmed"], last: "hammoud" },
];

const areas = role => (FORMS[role] ? FORMS[role].concat(WORK) : []);
const isWork = key => key[0] === "w";
const roleLabel = role => (ROLES.find(r => r[0] === role) || [, ""])[1];

/** Ticked skills still needing a rating, a reason (technical) or what was taught (rated 6). */
function missing(state) {
  let n = 0;
  for (const [, items] of areas(state.role))
    for (const [key] of items) {
      const s = state.skills[key];
      if (!s) continue;
      if (!s.c) n++;
      else if (!isWork(key) && (!(s.why || "").trim() || (s.c === "6" && !(s.teach || "").trim()))) n++;
    }
  return n;
}

function tickedCount(state) {
  let n = 0;
  for (const [, items] of areas(state.role)) for (const [key] of items) if (state.skills[key]) n++;
  return n;
}

/** The answers as they're sent: every ticked skill with its words, then every reflection question. */
function payload(state, at) {
  const skills = [];
  areas(state.role).forEach(([area, items]) => items.forEach(([key, text]) => {
    const s = state.skills[key];
    if (!s) return;
    const work = isWork(key);
    const row = { id: key, area, kind: work ? "work" : "technical", skill: text, confidence: s.c ? Number(s.c) : null };
    if (!work) {
      row.couldTeach = s.c === "6";
      row.reason = (s.why || "").trim();
      if (s.c === "6") row.taught = (s.teach || "").trim();
      if (s.tags && s.tags.length) row.tagged = s.tags.slice();
    }
    skills.push(row);
  }));
  return {
    form: "Self-evaluation",
    name: state.name,
    role: roleLabel(state.role),
    submittedAt: at.toISOString(),
    skills,
    reflection: QUESTIONS.map(([id, question]) => ({ id, question, answer: (state.reflect[id] || "").trim() })),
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

/** The one person in the list who is the recipient: {person}, or {error} when nobody or several are. */
function pick(spec, people) {
  const seen = new Set();
  const found = people.filter(p => p && p.id && !seen.has(p.id) && seen.add(p.id) && matches(spec, p));
  if (found.length === 1) return { person: found[0] };
  if (!found.length) return { error: `${spec.name} isn't in your organisation's Teams` };
  const exact = found.filter(p => { const d = words(p.displayName); return d.length === 2 && spec.first.includes(d[0]) && d[1] === spec.last; });
  if (exact.length === 1) return { person: exact[0] };
  return { error: `More than one ${spec.name} in Teams: ${found.map(p => p.displayName).join(", ")}` };
}

const esc = s => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");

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
  const who = `<p><b>Self-evaluation</b> · ${esc(data.name || "")}${data.role ? " · " + esc(data.role) : ""}</p>`;
  return parts.map((text, i) =>
    (parts.length > 1 ? who.replace("</p>", ` · part ${i + 1} of ${parts.length}</p>`) : who) +
    `<codeblock class="Json"><code>${esc(text)}</code></codeblock>`);
}

return { FORMS, WORK, EX, QUESTIONS, ROLES, RECIPIENTS, areas, isWork, roleLabel, missing, tickedCount, payload, words, matches, pick, messages };
});
