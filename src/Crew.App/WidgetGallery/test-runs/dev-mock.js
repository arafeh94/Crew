// Preview helper: only runs when the page is opened outside Crew (no window.crew). Crew ignores it.
// ?light for the light theme, ?empty for a first run, ?offline for services that fail.
(() => {
  if (window.crew) return;
  const q = new URLSearchParams(location.search);
  const vars = q.has("light")
    ? { strip: "#E9EBEF", page: "#F5F6F8", card: "#FFFFFF", card2: "#F2F4F7", border: "#DDE1E7", text1: "#1B2230", text2: "#4C5566", text3: "#7B8494", accent: "#C2410C", "accent-text": "#C2410C", "on-accent": "#FFFFFF", success: "#1E8E57", warning: "#A86A00", critical: "#C92A2A", info: "#2563EB", review: "#7C4DDB" }
    : { strip: "#141414", page: "#1A1A1A", card: "#222222", card2: "#2B2B2B", border: "#343434", text1: "#EDEDED", text2: "#A3A3A3", text3: "#6E6E6E", accent: "#C2410C", "accent-text": "#FF9A66", "on-accent": "#FFFFFF", success: "#3CC47C", warning: "#E8B931", critical: "#F05252", info: "#5EA2FF", review: "#A78BFA" };
  for (const [k, v] of Object.entries(vars)) document.documentElement.style.setProperty("--crew-" + k, v);
  const store = window.mockStore = {}, files = window.mockFiles = {}, props = window.mockProps = {}, later = () => new Promise(r => setTimeout(r, 60));
  const T = { "SCHOOLS-1042": ["Attendance export misses late arrivals", "In QA"], "SCHOOLS-1038": ["Bulk upload of student photos", "In QA"], "SCHOOLS-1051": ["Grade report shows the wrong term", "Ready for QA"], "SCHOOLS-1029": ["Sign in with a school account", "In QA"], "SCHOOLS-1024": ["Timetable prints on one page", "Done"], "SCHOOLS-1060": ["Dark mode for the parent app", "In Progress"] };
  const run = (id, key, env, who, marks, done, ago) => { props[key] = { v: 1, runs: [{ id, env, by: { id: who === "Sam Rida" ? "me" : who[0].toLowerCase(), name: who }, made: 1, at: Date.now() - ago * 6e4, done, steps: [...marks].map((r, i) => ({ t: ["Open Attendance and pick a class", "Mark one student late", "Mark one student absent", "Export the day to Excel", "The late student is in the file", "The late time matches the page", "Export a full month", "Export with the page in Arabic", "A teacher without access can't export"][i] || "Step " + (i + 1), r: +r, note: r === "2" ? "The file says 08:00 for a student marked late at 08:25.\nThe page shows the right time." : "", title: "", bug: "" })) }] }; };
  if (!q.has("empty")) { run("aaaaaaa1", "SCHOOLS-1042", "uat", "Sam Rida", "111112000", false, 1); run("aaaaaaa2", "SCHOOLS-1038", "uat", "Lina Matar", "111000000000", false, 3); run("aaaaaaa3", "SCHOOLS-1051", "dev", "Lina Matar", "0000000", false, 9); run("aaaaaaa4", "SCHOOLS-1029", "uat", "Nour Aziz", "1111111122", true, 60); run("aaaaaaa5", "SCHOOLS-1024", "uat", "Nour Aziz", "111111", true, 90); }
  const calls = window.mockCalls = [];
  window.crew = {
    storage: { get: async k => store[k] ?? null, set: async (k, v) => { store[k] = JSON.parse(JSON.stringify(v)); } },
    files: { get: async n => files[n] ? { name: n, url: files[n] } : null, save: async (n, d) => { files[n] = d; }, remove: async n => { delete files[n]; } },
    context: async () => ({ user: { accountId: "me", name: "Sam Rida" }, team: [{ accountId: "me", name: "Sam Rida" }, { accountId: "l", name: "Lina Matar" }, { accountId: "n", name: "Nour Aziz" }] }), jiraProjects: async () => [{ key: "SCHOOLS", name: "Schools" }],
    jira: async (m, p, body) => {
      calls.push([m, p]); await later(); if (q.has("offline")) return { status: 503, body: null };
      const x = /issue\/([^/]+)\/properties/.exec(p);
      if (x) { if (m === "PUT") { if (!T[x[1]]) return { status: 404, body: { errorMessages: ["Issue does not exist"] } }; props[x[1]] = body; return { status: 201, body: null }; } return props[x[1]] ? { status: 200, body: { value: props[x[1]] } } : { status: 404, body: {} }; }
      return { status: 200, body: { issues: (body ? body.issueIdsOrKeys : Object.keys(T)).filter(k => T[k]).map(k => ({ key: k, fields: { summary: T[k][0], status: { name: T[k][1], statusCategory: { key: T[k][1] === "Done" ? "done" : "indeterminate" } } }, properties: props[k] ? { "crew.testruns": props[k] } : {} })) } };
    },
    reportBug: async r => { window.mockBug = r; return { key: "SCHOOLS-1099", url: "" }; },
    on: () => {}, openIssue: k => { window.mockOpened = k; }, ready: () => { window.mockReady = true; },
  };
})();
