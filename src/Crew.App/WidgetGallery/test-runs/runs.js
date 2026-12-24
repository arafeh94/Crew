// Test Runs without the page: what a run is, how it is kept on its Jira task, and the bug a failed step becomes.
// A task's runs are one Jira issue property on that task (it notifies nobody and doesn't show in Jira), so everyone
// who can see the task sees its runs. Screenshots stay on the tester's PC until they send a bug.
// Loaded by index.html (window.Runs) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.Runs = make();
})(typeof self !== "undefined" ? self : this, function () {
  const PROPERTY = "crew.testruns", STEPS = 60, KEEP = 10, ROOM = 30000; // Jira takes 32,768 characters in a property
  const TODO = 0, PASS = 1, FAIL = 2;
  const KEY = /^[A-Z][A-Z0-9_]*-\d+$/;
  const TEMPLATES = [
    { name: "Smoke test", about: "after each release", steps: ["The page opens without errors", "Sign in works", "Sign out works", "The main list loads and shows data", "Create one item", "Edit it and reload: the change is there", "Delete it", "Nothing red in the browser console"] },
    { name: "Forms", about: "empty, long, wrong and Arabic input", steps: ["Submit it empty: each required field says so", "Only spaces count as empty", "Very long text is refused or fits", "Letters in a number field are refused", "A wrong email or phone is refused", "Arabic text is saved and shown right to left", "Emoji and quotes are saved as typed", "Pressing Submit twice makes one item", "Cancel keeps nothing", "An error keeps what was typed", "Saved values show after a reload"] },
    { name: "Permissions", about: "each role, and signed out", steps: ["An admin can open it", "An admin can change it", "A teacher sees only their own", "A teacher can't open another's by its address", "A student can't open it", "A parent can't open it", "Signed out goes to sign in", "Hidden buttons are refused by the server too", "A role change applies at the next sign-in"] },
    { name: "Export", about: "PDF, Excel and print", steps: ["PDF downloads and opens", "Excel downloads and opens", "Every row on the page is in the file", "Dates and numbers match the page", "Arabic names are readable", "Print fits the page"] },
  ];

  const str = (v, n) => typeof v === "string" ? v.slice(0, n) : "";
  const isObj = v => v !== null && typeof v === "object" && !Array.isArray(v);
  /** One step per line: list marks and empty lines dropped. */
  const steps = text => String(text || "").split(/\r?\n/).map(l => l.replace(/^\s*(?:[-*•]|\d+[.)])\s+/, "").trim()).filter(Boolean).slice(0, STEPS).map(s => s.slice(0, 200));

  function create({ key, env, by, list, now, id }) {
    return { id: id || Math.random().toString(36).slice(2, 10).padEnd(8, "0"), key, env: str(env, 24).trim() || "dev", by: { id: by.id, name: by.name }, made: now, at: now, done: false, steps: list.map(t => ({ t, r: TODO, note: "", title: "", bug: "" })) };
  }

  /** A run read back from Jira, checked, or null. */
  function readRun(v, key) {
    if (!isObj(v) || typeof v.id !== "string" || !/^[a-z0-9]{8}$/.test(v.id) || !isObj(v.by) || !str(v.by.id, 128) || !Array.isArray(v.steps) || !v.steps.length) return null;
    const list = v.steps.slice(0, STEPS).filter(isObj).map(s => ({ t: str(s.t, 200) || "Step", r: s.r === PASS || s.r === FAIL ? s.r : TODO, note: str(s.note, 1000), title: str(s.title, 120), bug: KEY.test(s.bug || "") ? s.bug : "" }));
    return { id: v.id, key, env: str(v.env, 24) || "dev", by: { id: str(v.by.id, 128), name: str(v.by.name, 80) || "Someone" }, made: Number(v.made) || 0, at: Number(v.at) || 0, done: !!v.done, steps: list };
  }
  const read = (value, key) => (isObj(value) && value.v === 1 && Array.isArray(value.runs) ? value.runs : []).map(r => readRun(r, key)).filter(Boolean);

  /** The property to write: what is on the task now with this run in it (or out of it), the newest first, within Jira's limit. */
  function put(value, run, remove) {
    const list = read(value, run.key).filter(r => r.id !== run.id);
    if (!remove) list.push(run);
    list.sort((a, b) => b.at - a.at);
    const out = [];
    let size = 40;
    for (const { key, ...r } of list.slice(0, KEEP)) {
      const n = JSON.stringify(r).length + 1;
      if (size + n > ROOM && r.id !== run.id) continue; // an old, long run makes way; the one just written never does
      out.push(r); size += n;
    }
    return { v: 1, runs: out };
  }

  const count = run => ({ pass: run.steps.filter(s => s.r === PASS).length, fail: run.steps.filter(s => s.r === FAIL).length, all: run.steps.length });
  /** "new", "running", "passed" or "failed". */
  function state(run) {
    const c = count(run);
    return run.done ? (c.fail ? "failed" : "passed") : c.pass + c.fail ? "running" : "new";
  }
  /** Finish needs an answer: every step marked, or one that failed. */
  const canFinish = run => { const c = count(run); return !run.done && (c.fail > 0 || c.pass === c.all); };

  /** Running first, then not started, then done; the latest first in each. */
  const ORDER = { running: 0, new: 1, failed: 2, passed: 2 };
  const sort = list => list.slice().sort((a, b) => ORDER[state(a)] - ORDER[state(b)] || b.at - a.at);

  /** The bug for a failed step, for crew.reportBug: the steps up to it, what happened, where, and the task. */
  function bug(run, i, about) {
    const s = run.steps[i], done = run.steps.slice(0, i + 1);
    return {
      project: run.key.replace(/-\d+$/, ""),
      summary: (s.title.trim() || `${s.t}: fails on ${run.env}`).slice(0, 120),
      description: [`Found while testing ${run.key}${about ? " (" + about + ")" : ""} on ${run.env}.`, "Steps:\n" + done.map(x => "- " + x.t).join("\n"), "What happened:", s.note.trim() || `"${s.t}" failed.`].join("\n\n"),
    };
  }

  return { PROPERTY, STEPS, TODO, PASS, FAIL, KEY, TEMPLATES, steps, create, read, put, count, state, canFinish, sort, bug };
});
