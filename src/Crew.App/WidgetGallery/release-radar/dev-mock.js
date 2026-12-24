// Preview helper: only runs when the page is opened outside Crew (no window.crew). Crew ignores it.
// ?light for the light theme, ?empty for a first run, ?offline for services that fail.
(() => {
  if (window.crew) return;
  const q = new URLSearchParams(location.search);
  const vars = q.has("light")
    ? { strip: "#E9EBEF", page: "#F5F6F8", card: "#FFFFFF", card2: "#F2F4F7", border: "#DDE1E7", text1: "#1B2230", text2: "#4C5566", text3: "#7B8494", accent: "#C2410C", "accent-text": "#C2410C", "on-accent": "#FFFFFF", success: "#1E8E57", warning: "#A86A00", critical: "#C92A2A", info: "#2563EB", review: "#7C4DDB" }
    : { strip: "#141414", page: "#1A1A1A", card: "#222222", card2: "#2B2B2B", border: "#343434", text1: "#EDEDED", text2: "#A3A3A3", text3: "#6E6E6E", accent: "#C2410C", "accent-text": "#FF9A66", "on-accent": "#FFFFFF", success: "#3CC47C", warning: "#E8B931", critical: "#F05252", info: "#5EA2FF", review: "#A78BFA" };
  for (const [k, v] of Object.entries(vars)) document.documentElement.style.setProperty("--crew-" + k, v);
  const store = window.mockStore = {}, later = () => new Promise(r => setTimeout(r, 60)), at = h => new Date(Date.now() - h * 36e5).toISOString();
  const sha = n => (n * 2654435761 >>> 0).toString(16).padStart(8, "0").repeat(5);
  const c = (n, subject, h, parents, body = "") => ({ sha: sha(n), parents: (parents || [n + 1]).map(sha), at: at(h), author: ["Rami K", "Lina M", "Dana S"][n % 3], subject, body, applied: false });
  const log = [c(1, "Merge pull request #41 from team/fix/schools-1055-slow-search", 1, [3, 2]), c(2, "Use an index for the staff list", 2, [3]), c(3, "SCHOOLS-1047: parents can mute one class", 5), c(4, "SCHOOLS-1051: grade report term", 9), c(5, "Update the build image", 20), c(6, "SCHOOLS-1042: late arrivals in the export", 30), c(7, "SCHOOLS-1038: bulk upload", 40), c(8, "SCHOOLS-1029: school sign-in", 90), c(9, "SCHOOLS-1024: timetable prints on one page", 120, [])];
  const T = { "SCHOOLS-1055": ["Slow search in the staff list", "Ready for QA", "new", "Nour A"], "SCHOOLS-1047": ["Parents can mute one class", "Ready for QA", "new", "Rami K"], "SCHOOLS-1051": ["Grade report shows the wrong term", "Ready for QA", "new", "Dana S"], "SCHOOLS-1042": ["Attendance export misses late arrivals", "In QA", "indeterminate", "Rami K"], "SCHOOLS-1038": ["Bulk upload of student photos", "In QA", "indeterminate", "Lina M"], "SCHOOLS-1029": ["Sign in with a school account", "Done", "done", "Lina M"] };
  const calls = window.mockCalls = [], from = { uat: 5, app: 7, main: 7 };
  window.crew = {
    storage: { get: async k => store[k] ?? null, set: async (k, v) => { store[k] = JSON.parse(JSON.stringify(v)); } },
    context: async () => ({ repos: q.has("empty") ? [] : ["C:\\Work\\schools_backend", "C:\\Work\\file_store", "C:\\Work\\notes"] }), jiraProjects: async () => [{ key: "SCHOOLS", name: "Schools" }],
    git: {
      branches: async (r, o) => { calls.push(["branches", r, o]); await later(); if (q.has("offline")) throw new Error("fatal: not a git repository"); const b = (name, n, h) => ({ name, sha: sha(n), at: at(h), author: "Rami K", subject: "Work" }); return { fetched: true, branches: r.includes("notes") ? [b("main", 9, 200)] : r.includes("file_store") ? [b("dev", 1, 3), b("main", 1, 3)] : [b("dev", 1, 1), b("fix/x", 77, 2), b("uat", 6, 26), b("app", 8, 80), b("main", 8, 81)] }; },
      log: async (r, o) => { calls.push(["log", r, o]); await later(); if (!o.missingFrom) return log.slice(o.on === "dev" ? 0 : 7); return r.includes("file_store") ? [] : log.slice(0, from[o.missingFrom]); },
    },
    jira: async (m, p, body) => { calls.push([m, p]); await later(); return { status: 200, body: { issues: body.issueIdsOrKeys.filter(k => T[k]).map(k => ({ key: k, fields: { summary: T[k][0], status: { name: T[k][1], statusCategory: { key: T[k][2] } }, assignee: { displayName: T[k][3] } } })) } }; },
    on: () => {}, openIssue: k => { window.mockOpened = k; }, ready: () => { window.mockReady = true; },
  };
})();
