// Release Radar without the page: which task each commit belongs to, and which tasks every branch still misses.
// Loaded by index.html (window.Radar) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.Radar = make();
})(typeof self !== "undefined" ? self : this, function () {
  /** The branches a release usually passes, the newest work first. One of each group is taken. */
  const USUAL = [["dev", "develop", "development"], ["test", "qa"], ["uat", "staging", "stage"], ["app", "prod", "production"], ["main", "master"]];
  const ABOUT = { dev: "Newest work", develop: "Newest work", development: "Newest work", test: "Being tested", qa: "Being tested", uat: "QA tests here", staging: "QA tests here", stage: "QA tests here", app: "Customers", prod: "Customers", production: "Customers", main: "Release record", master: "Release record" };

  /** The branches to show, in order: the user's own choice (those that exist), else the usual ones the project has. */
  function chain(names, chosen) {
    const has = new Set(names), own = (chosen || []).filter(n => has.has(n));
    return own.length ? own : USUAL.map(g => g.find(n => has.has(n))).filter(Boolean);
  }

  /** The task keys in a text. With the Jira projects known, any case counts ("feat/ab-12-x"); without, only AB-12. */
  function keysIn(text, projects) {
    const known = projects && projects.length ? new Set(projects.map(p => p.toUpperCase())) : null, out = [];
    // GitHub's squash titles turn a branch's "ab-12-x" into "Ab 12 x", so a known project takes a space too.
    for (const m of String(text || "").matchAll(known ? /(?<![A-Za-z0-9])([A-Za-z][A-Za-z0-9]{1,19})[-_ ](\d{1,7})(?![0-9])/g : /(?<![A-Za-z0-9])([A-Za-z][A-Za-z0-9_]{1,19})-(\d{1,7})(?![0-9])/g)) {
      if (known ? !known.has(m[1].toUpperCase()) : m[1] !== m[1].toUpperCase()) continue;
      const k = m[1].toUpperCase() + "-" + Number(m[2]);
      if (!out.includes(k)) out.push(k);
    }
    return out;
  }

  /** The branch a merge commit brought in, or null. Never the one it went into: that one names someone else's task. */
  function source(subject) {
    let m = /^Merge pull request #\d+ from [^/\s]+\/(\S+)/.exec(subject);
    if (m) return m[1];
    m = /^Merge (?:remote-tracking )?branch(?:es)? '([^']+)'/.exec(subject);
    return m ? m[1].replace(/^origin\//, "") : null;
  }

  /**
   * Each commit's tasks: sha → [key]. A commit's own message comes first; one that names no task takes the task of
   * the merge that brought it in (the branch's name, or the pull request's title).
   */
  function assign(commits, projects) {
    const by = new Map(commits.map(c => [c.sha, c])), out = new Map();
    for (const c of commits) if (c.parents.length < 2) { const k = keysIn(c.subject + "\n" + c.body, projects); if (k.length) out.set(c.sha, k); }
    const reach = start => { const seen = new Set(), todo = [start]; while (todo.length) { const s = todo.pop(); if (seen.has(s) || !by.has(s)) continue; seen.add(s); todo.push(...by.get(s).parents); } return seen; };
    for (const m of commits.slice().reverse()) {        // the oldest merge first: the one closest to the work names it
      if (m.parents.length < 2) continue;
      const from = source(m.subject), keys = keysIn(from, projects), named = keys.length ? keys : /^Merge pull request/.test(m.subject) ? keysIn(m.body, projects) : [];
      if (!named.length) continue;
      const before = reach(m.parents[0]);
      for (const s of reach(m.parents[1])) if (!before.has(s) && !out.has(s) && by.get(s).parents.length < 2) out.set(s, named);
    }
    return out;
  }

  const real = commits => commits.filter(c => c.parents.length < 2 && !c.applied);

  /**
   * What waits where. chain: the branches in order; missing: {branch: the commits on chain[0] it doesn't have}.
   * → {tasks: [{key, at, commits, on: {branch: bool}}] (the newest first), loose: commits of no task, behind: {branch:
   * {tasks, commits}}, shas: {branch: the commits it misses}}
   */
  function waiting(order, missing, projects) {
    const tasks = new Map(), loose = new Map(), behind = {}, shas = {};
    const later = order.slice(1);
    for (const b of later) {
      const list = missing[b] || [], keys = assign(list, projects), left = real(list), names = new Set();
      shas[b] = new Set(left.map(c => c.sha));
      for (const c of left) {
        const ks = keys.get(c.sha);
        if (!ks) { const l = loose.get(c.sha) || { ...c, on: Object.fromEntries(order.map(x => [x, true])) }; l.on[b] = false; loose.set(c.sha, l); continue; }
        for (const k of ks) {
          names.add(k);
          const t = tasks.get(k) || { key: k, at: c.at, commits: new Map(), on: Object.fromEntries(order.map(x => [x, true])) };
          t.on[b] = false; t.commits.set(c.sha, c); if (Date.parse(c.at) > Date.parse(t.at)) t.at = c.at;
          tasks.set(k, t);
        }
      }
      behind[b] = { tasks: names.size, commits: left.length };
    }
    const newest = (a, b) => Date.parse(b.at) - Date.parse(a.at);
    return { tasks: [...tasks.values()].map(t => ({ ...t, commits: [...t.commits.values()].sort(newest) })).sort(newest), loose: [...loose.values()].sort(newest), behind, shas };
  }

  /** The tasks already on the last branch, from its newest commits; one that still has work waiting isn't there yet. */
  function released(commits, projects, stillWaiting) {
    const not = new Set((stillWaiting || []).map(t => t.key)), keys = assign(commits, projects), out = new Map();
    for (const c of real(commits)) for (const k of keys.get(c.sha) || []) {
      if (not.has(k)) continue;
      const t = out.get(k) || { key: k, at: c.at, commits: [] };
      t.commits.push(c); if (Date.parse(c.at) > Date.parse(t.at)) t.at = c.at;
      out.set(k, t);
    }
    return [...out.values()].sort((a, b) => Date.parse(b.at) - Date.parse(a.at));
  }

  /** The next steps: [{to, tasks}] for each branch, the tasks on everything before it that it doesn't have. */
  function steps(order, tasks) {
    return order.slice(1).map((to, i) => ({ to, tasks: tasks.filter(t => !t.on[to] && order.slice(0, i + 1).every(b => t.on[b])) })).filter(s => s.tasks.length);
  }

  const plural = (n, one) => `${n} ${one}${n === 1 ? "" : "s"}`;
  /** Release notes as text: one list per step. title: key → the task's title, or "". */
  function notes(project, next, title) {
    return next.map(s => `${project}, ready for ${s.to}\n` + s.tasks.map(t => `- ${t.key}${title(t.key) ? " " + title(t.key) : ""}`).join("\n")).join("\n\n");
  }

  return { ABOUT, chain, keysIn, source, assign, waiting, released, steps, notes, plural };
});
