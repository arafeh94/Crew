// Self-evaluation widget: the form, filled in by the team member (their name from Crew), sent with Save as JSON to
// the two people in SelfEval.RECIPIENTS, each in a private one-to-one Teams chat: the filled-in form as a file, then its answers as text. Nothing else keeps the answers:
// the draft is this PC's widget storage only, deleted once they're sent.
"use strict";
const SE = window.SelfEval;
const $ = id => document.getElementById(id);
function el(tag, props, ...kids) {
  const e = document.createElement(tag);
  for (const k in props || {}) {
    const v = props[k];
    if (k === "class") e.className = v || "";
    else if (k === "text") e.textContent = v;
    else if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
    else if (v === true) e.setAttribute(k, "");
    else if (v !== false && v != null) e.setAttribute(k, v);
  }
  for (const c of kids) if (c != null) e.append(c);
  return e;
}
const HUES = 6;
const TO = "management"; // who the answers go to, in the form's words: it names nobody

/* ---------- state: a draft on this PC only ---------- */
let state = SE.blank();
let people = []; // names for @mentions: the Jira team
let saveTimer = 0;
function touch() {
  clearTimeout(saveTimer);
  saveTimer = setTimeout(() => crew.storage.set("draft", state).catch(() => {}), 500);
  refresh();
}

function toast(text, error) {
  const t = $("toast");
  t.textContent = text;
  t.className = "toast" + (error ? " error" : "");
  t.hidden = false;
  clearTimeout(toast.timer);
  toast.timer = setTimeout(() => (t.hidden = true), error ? 7000 : 4000);
}

/* ---------- @mentions inside a reason box ---------- */
function mentions(ta, wrap, onpick) {
  const pop = el("ul", { class: "mpop", role: "listbox", hidden: true });
  wrap.append(pop);
  let items = [], idx = 0, start = -1;
  const close = () => { pop.hidden = true; items = []; };
  const pick = n => {
    const v = ta.value, end = ta.selectionStart;
    ta.value = v.slice(0, start) + "@" + n + " " + v.slice(end);
    const pos = start + n.length + 2;
    ta.setSelectionRange(pos, pos);
    close(); onpick(); ta.focus();
  };
  const draw = () => {
    pop.replaceChildren(...items.map((n, i) => el("li", { role: "option", "aria-selected": String(i === idx), class: i === idx ? "on" : "", text: n, onmousedown: e => { e.preventDefault(); pick(n); } })));
    pop.hidden = !items.length;
    const on = pop.querySelector(".on");
    if (on && on.scrollIntoView) on.scrollIntoView({ block: "nearest" });
  };
  const scan = () => {
    const before = ta.value.slice(0, ta.selectionStart);
    const m = /(^|[\s(])@([\p{L}.]*(?: [\p{L}.]*){0,3})$/u.exec(before);
    if (!m) { close(); return; }
    const q = m[2].trim().toLowerCase();
    start = before.length - m[2].length - 1;
    if (q && people.some(n => n.toLowerCase() === q)) { close(); return; }
    items = people.filter(n => { const l = n.toLowerCase(), p = l.replace(/^dr\. /, ""); return !q || l.startsWith(q) || p.startsWith(q) || p.split(" ").some(w => w.startsWith(q)); });
    idx = 0;
    draw();
  };
  ta.addEventListener("input", scan);
  ta.addEventListener("click", scan);
  ta.addEventListener("keydown", e => {
    if (pop.hidden) return;
    if (e.key === "ArrowDown") { e.preventDefault(); idx = (idx + 1) % items.length; draw(); }
    else if (e.key === "ArrowUp") { e.preventDefault(); idx = (idx - 1 + items.length) % items.length; draw(); }
    else if (e.key === "Enter" || e.key === "Tab") { e.preventDefault(); pick(items[idx]); }
    else if (e.key === "Escape") { e.preventDefault(); close(); }
  });
  ta.addEventListener("blur", () => setTimeout(close, 150));
}

/* ---------- build ---------- */
const smooth = () => (matchMedia("(prefers-reduced-motion:reduce)").matches ? "auto" : "smooth");
const hue = i => "hue" + i % HUES;

function icon(name, size) {
  const e = el("span", { class: "ic " + size, "aria-hidden": "true" });
  e.innerHTML = '<svg viewBox="0 0 32 32">' + (SE.ICONS[name] || "") + "</svg>"; // our own drawings, from form.js
  return e;
}

/** A slider whose sentence says what the chosen point means. Nothing is chosen until it's moved, clicked or Enter is pressed. */
function rater({ id, min, max, value, label, points, means, onpick }) {
  const rng = el("input", { type: "range", id, min, max, step: "1", value: value || min, ...label });
  const out = el("span", { class: "confv" });
  const mean = el("p", { class: "mean" });
  let chosen = value;
  const draw = () => {
    const hot = chosen === "6", name = chosen ? chosen + " · " + points[chosen] : "Not rated";
    out.textContent = name;
    mean.textContent = chosen ? means(chosen) : `Move the slider to choose your point. For ${min}, click the ${min}.`;
    rng.style.setProperty("--at", chosen ? (chosen - min) / (max - min) : 0);
    rng.setAttribute("aria-valuetext", chosen ? name + ": " + means(chosen) : name);
    out.className = "confv" + (hot ? " hot" : chosen ? "" : " off");
    rng.className = hot ? "hot" : chosen ? "" : "off";
    mean.classList.toggle("off", !chosen);
  };
  const set = () => { if (chosen === rng.value) return; chosen = rng.value; draw(); onpick(chosen); };
  rng.addEventListener("input", set);
  rng.addEventListener("click", set);
  rng.addEventListener("keydown", e => { if (e.key === " " || e.key === "Enter") { e.preventDefault(); set(); } });
  const scale = [];
  for (let n = +min; n <= +max; n++) scale.push(el("button", { type: "button", tabindex: "-1", class: n === 6 ? "six" : null, text: String(n), onclick: () => { rng.value = n; set(); } }));
  draw();
  return {
    box: el("div", { class: "rater" }, el("div", { class: "conf" }, rng, out, el("div", { class: "scale", "aria-hidden": "true" }, ...scale)), mean),
    show: c => { chosen = c; rng.value = c || min; draw(); },
  };
}

/** The reason box under a rating: its text, who is tagged in it, and the ask for a tag on a 5 or 6. */
function reasonBox(id, value, onchange) {
  const ta = el("textarea", { id, rows: "2", maxlength: "1200" });
  ta.value = value;
  const line = el("span", { class: "tagged" });
  const wrap = el("div", { class: "mwrap" }, ta);
  mentions(ta, wrap, onchange);
  ta.addEventListener("input", onchange);
  return {
    ta,
    box: el("div", { class: "field" }, el("label", { for: id, text: "Your reason, with one real example. Type @ to tag a colleague." }), wrap, line),
    draw: (c, tags) => {
      const need = people.length > 0 && Number(c) >= 5 && !tags.length;
      line.textContent = tags.length ? "Tagged: " + tags.join(", ") : need ? "For a 5 or 6, tag a colleague who can confirm this. Type @ and choose a name." : "";
      line.classList.toggle("need", need);
      ta.classList.toggle("needtag", need);
    },
  };
}
const tagsIn = words => people.filter(n => words.includes("@" + n));

/** A group of areas, closed at first. */
function group(id, hueClass, ic, title, hint, ...inner) {
  const box = el("details", { class: "grp " + hueClass, id: "grp-" + id },
    el("summary", null, icon(ic, "big"), el("span", { class: "gt" }, el("b", { text: title }), el("span", { class: "gh", text: hint })), el("span", { class: "gc", id: "gc-" + id })),
    el("div", { class: "ginner" }, ...inner));
  $("skills").append(box);
}

function renderSkills() {
  $("skills").replaceChildren();
  if (!state.role) return;
  const areas = SE.areas(state.role), technical = SE.FORMS[state.role].length;
  const jump = (from, to) => el("div", { class: "jump" }, ...areas.slice(from, to).map(([title], k) =>
    el("button", { type: "button", class: hue(from + k), onclick: () => $("area-" + (from + k)).scrollIntoView({ behavior: smooth() }) }, icon(SE.AREA_ICON[title], "sm"), title)));
  const section = (from, to) => areas.slice(from, to).map(([title, items], k) =>
    el("div", { class: "area " + hue(from + k), id: "area-" + (from + k) },
      el("div", { class: "ahead" }, icon(SE.AREA_ICON[title], "big"), el("h3", { text: title }), el("span", { class: "count", id: "count-" + (from + k) })),
      el("ul", { class: "skills" }, ...items.map(([key, txt]) => skillRow(key, txt)))));
  const [ic, title] = { pm: ["list", "Project management skills"], cs: ["headset", "Customer success skills"] }[state.role] || ["laptop", "Technical skills"];
  group("tech", "hue0", ic, title, "Move each slider until the sentence fits you. From 3 up, give your reason. For 5 or 6, also tag a colleague.", jump(0, technical), ...section(0, technical));
  group("work", "hue1", "smile", "Non-technical skills", "Move each slider until the sentence fits you. No reason needed.", jump(technical, areas.length), ...section(technical, areas.length));
  ownSkills();
}

function skillRow(key, txt) {
  const work = SE.isWork(key); // work and people skills: rating only, 1 to 5
  const words = state.skills[key] || state.kept[key] || {};
  const teachT = el("textarea", { id: "teach-" + key, rows: "2", maxlength: "1200" });
  teachT.value = words.teach || "";
  const teachF = el("div", { class: "field teach" },
    el("label", { for: "teach-" + key, text: "You rated this \"Could teach it\". What have you already taught or documented on it, and to whom? Type @ to tag them." }),
    el("div", { class: "mwrap" }, teachT));
  const sync = () => {
    const s = state.skills[key];
    if (s) { s.why = reason.ta.value; s.teach = teachT.value; s.tags = tagsIn(s.why + " " + s.teach); }
    reason.draw(s && s.c, s ? s.tags : []);
  };
  const typed = () => { sync(); touch(); };
  const reason = reasonBox("why-" + key, words.why || "", typed);
  mentions(teachT, teachT.parentElement, typed);
  teachT.addEventListener("input", typed);

  // A rating below 3 has no reason; the words already typed are kept for when it goes back up.
  const put = c => {
    delete state.one[key]; delete state.skills[key]; delete state.kept[key];
    if (Number(c) >= 2) state.skills[key] = { c, why: "", teach: "", tags: [] };
    else {
      if (c) state.one[key] = true;
      if (reason.ta.value || teachT.value) state.kept[key] = { why: reason.ta.value, teach: teachT.value };
    }
  };
  const rating = () => (state.skills[key] ? state.skills[key].c : state.one[key] ? "1" : "");
  const rate = rater({
    id: "conf-" + key, min: "1", max: work ? "5" : "6", value: rating(), label: { "aria-labelledby": "t-" + key },
    points: work ? SE.WPOINT : SE.POINT, means: c => SE.LEVELS[key][c - 1], onpick: c => { put(c); draw(); touch(); },
  });
  const more = work ? null : el("div", { class: "more" }, teachF, reason.box);
  const right = el("div", { class: "right" }, rate.box, more);
  const naP = el("p", { class: "nap", text: "Not applicable to me" });

  const exP = el("p", { class: "ex", id: "ex-" + key, hidden: true, text: "Example: " + SE.EX[key] });
  const exB = el("button", {
    class: "sb", type: "button", "aria-expanded": "false", "aria-controls": "ex-" + key, text: "Show example",
    onclick: () => { exP.hidden = !exP.hidden; exB.textContent = exP.hidden ? "Show example" : "Hide example"; exB.setAttribute("aria-expanded", String(!exP.hidden)); },
  });
  let before = ""; // the rating Undo brings back
  const naB = el("button", {
    class: "sb na", type: "button", "aria-describedby": "t-" + key,
    onclick: () => {
      if (state.na[key]) { delete state.na[key]; put(before); }
      else { before = rating(); put(""); state.na[key] = true; }
      rate.show(rating()); draw(); touch();
    },
  });
  const row = el("li", { class: "skill", id: "sk-" + key },
    el("div", { class: "left" }, el("span", { class: "st", id: "t-" + key, text: txt }), el("div", { class: "sbtns" }, exB, naB), exP), naP, right);
  const draw = () => {
    const c = rating(), na = !!state.na[key];
    row.classList.toggle("on", Number(c) >= 2);
    right.hidden = na;
    naP.hidden = !na;
    naB.textContent = na ? "Undo" : "Not applicable to me";
    if (more) more.hidden = !SE.asksWhy(c);
    teachF.hidden = c !== "6";
    sync();
  };
  draw();
  return row;
}

/* ---------- skills the person adds because they aren't on the list ---------- */
const ownRows = new WeakMap(); // the added skill -> its row
let ownId = 0;
function ownSkills() {
  const list = el("ul", { class: "skills" });
  const add = el("button", {
    type: "button", class: "addown", text: "+ Add a skill",
    onclick: () => { const x = { name: "", c: "", why: "", tags: [] }; state.extra.push(x); const row = ownRow(x); list.append(row); full(); touch(); row.querySelector("input").focus(); },
  });
  const full = () => { add.disabled = state.extra.length >= SE.MAX_OWN; };
  const ownRow = x => {
    const id = "own-" + ownId++;
    const name = el("input", { type: "text", id, maxlength: "120", placeholder: "e.g. Video editing", oninput: () => { x.name = name.value; touch(); } });
    name.value = x.name;
    const sync = () => { x.why = reason.ta.value; x.tags = tagsIn(x.why); reason.draw(x.c, x.tags); reason.box.hidden = !SE.asksWhy(x.c); row.classList.toggle("on", !!x.c); };
    const reason = reasonBox(id + "-why", x.why, () => { sync(); touch(); });
    const rate = rater({ id: id + "-c", min: "2", max: "6", value: x.c, label: { "aria-label": "How well you do this skill" }, points: SE.POINT, means: c => SE.OWN[c], onpick: c => { x.c = c; sync(); touch(); } });
    const row = el("li", { class: "skill own" },
      el("div", { class: "left field" }, el("label", { for: id, text: "Name of the skill" }), name,
        el("div", { class: "sbtns" }, el("button", { type: "button", class: "sb", text: "Remove", onclick: () => { state.extra = state.extra.filter(y => y !== x); row.remove(); full(); touch(); add.focus(); } }))),
      el("div", { class: "right" }, rate.box, reason.box));
    ownRows.set(x, row);
    sync();
    return row;
  };
  list.append(...state.extra.map(ownRow));
  full();
  group("own", "hue5", "plus", "Other skills I have", "Add any skill that is not listed above, technical or not. This part is optional.", list, add);
}

/* ---------- top 3, tasks, work style, reflection ---------- */
function buildTop() {
  const suggest = () => {
    const taken = state.top.map(t => t.s.trim());
    const all = state.extra.map(x => x.name.trim()).filter(Boolean).concat(SE.areas(state.role).flatMap(([, items]) => items.map(([, t]) => t)));
    $("top-list").replaceChildren(...all.filter(t => !taken.includes(t)).map(t => el("option", { value: t })));
  };
  $("top3").replaceChildren(...state.top.map((t, i) => {
    const a = el("input", { type: "text", id: "top-" + i, maxlength: "160", list: "top-list", autocomplete: "off", placeholder: "Skill", oninput: () => { t.s = a.value; touch(); }, onfocus: suggest });
    const b = el("textarea", { id: "topw-" + i, rows: "2", maxlength: "600", oninput: () => { t.why = b.value; touch(); } });
    a.value = t.s;
    b.value = t.why;
    return el("div", { class: "tcard " + hue([4, 0, 1][i]) }, el("span", { class: "tn", "aria-hidden": "true", text: String(i + 1) }),
      el("div", { class: "field" }, el("label", { for: "top-" + i, text: "Skill " + (i + 1) }), a),
      el("div", { class: "field" }, el("label", { for: "topw-" + i, text: "Why are you proud of it?" }), b));
  }));
}

function buildWork() {
  const why = el("textarea", { id: "work-why", rows: "2", maxlength: "1500", oninput: () => { state.work.why = why.value; touch(); } });
  why.value = state.work.why;
  $("work").replaceChildren(
    ...SE.TASKS.map(([field, h, question, hint, options]) => el("fieldset", { class: "q pickq " + hue(h) }, el("legend", { text: question }), el("span", { class: "hint", text: hint }),
      picks("work-" + field, options, state.work[field], v => { state.work[field] = v; touch(); }))),
    el("div", { class: "q hue1" }, el("label", { for: "work-why", text: "Why? (optional)" }), el("span", { class: "hint", text: "Name a recent task that was too easy, too hard, or just right, or the kind of task you want more of." }), why));
}

/** One choice out of a few, as big buttons. */
function picks(name, options, value, onpick, hues) {
  return el("div", { class: "picks" }, ...options.map(([v, t], i) => el("label", { class: hues ? hue(hues[i]) : null },
    el("input", { type: "radio", name, value: v, checked: v === value, onchange: () => onpick(v) }), el("span", { text: t }))));
}

function drawStyle() {
  const n = Number(state.style.v), sv = $("style-v");
  $("style-text").textContent = n ? SE.STYLE[n] : "Move the slider to where you are. If the middle is right, click it.";
  sv.setAttribute("aria-valuetext", n ? SE.STYLE[n] : "Not answered");
  sv.className = n ? "" : "off";
  $("beam").style.transform = `rotate(${n ? (n - 3) * 4.5 : 0}deg)`;
  $("seesaw").classList.toggle("none", !n);
}
function buildStyle() {
  $("style-v").value = state.style.v || "3";
  $("style-why").value = state.style.why;
  drawStyle();
}

function buildReflection() {
  $("reflect").replaceChildren(...SE.QUESTIONS.map(([id, label, hint], qi) => {
    const t = el("textarea", { id: "r-" + id, rows: id === "other" ? "2" : "3", maxlength: "3000", oninput: () => { state.reflect[id] = t.value; touch(); } });
    t.value = state.reflect[id] || "";
    return el("div", { class: "q " + hue(qi) }, el("label", { for: "r-" + id, class: "ql" }, icon(SE.Q_ICON[id], "mid"), label), hint ? el("span", { class: "hint", text: hint }) : null, t);
  }));
}

/** Everything drawn from the answers: at start, and for a new form. */
function build() {
  $("f-name").value = state.name;
  $("roles").replaceChildren(picks("role", SE.ROLES, state.role, v => { state.role = v; renderSkills(); gate(); touch(); }, [0, 1, 5, 4, 2]));
  renderSkills();
  buildTop();
  buildWork();
  buildStyle();
  buildReflection();
  gate();
  refresh();
}

/** The rest of the form opens once there is a name and a role, then stays open. */
function gate() {
  const name = !!state.name.trim(), role = !!state.role;
  if (name && role) $("rest").hidden = $("bar").hidden = false;
  const open = !$("rest").hidden;
  $("start-note").textContent = open ? (name ? "Your form is open below." : "Please write your name before you save.")
    : name ? "Choose your role. Your form will open below."
    : role ? "Now write your name. Your form will open below."
    : "Your form will open below once you have done both.";
}

/* ---------- live counts ---------- */
function refresh() {
  const canTag = people.length > 0, technical = state.role ? SE.FORMS[state.role].length : 0;
  const sums = { tech: [0, 0, 0], work: [0, 0, 0] }; // rated, not applicable, to finish
  const words = ([rated, na, open]) => rated + " rated" + (na ? " · " + na + " not applicable" : "") + (open ? " · " + open + " to finish" : "");
  SE.areas(state.role).forEach(([, items], ai) => {
    const keys = items.map(([key]) => key);
    const n = [keys.filter(k => state.skills[k] || state.one[k]).length, keys.filter(k => state.na[k]).length, keys.filter(k => SE.skillNeeds(k, state.skills[k], canTag)).length];
    n.forEach((v, i) => (sums[ai < technical ? "tech" : "work"][i] += v));
    $("count-" + ai).textContent = words([n[0], n[1], 0]);
  });
  if (state.role) {
    $("gc-tech").textContent = words(sums.tech);
    $("gc-work").textContent = words(sums.work);
    const own = state.extra.filter(x => SE.ownNeeds(x, canTag)).length;
    $("gc-own").textContent = state.extra.filter(x => x.name.trim()).length + " added" + (own ? " · " + own + " to finish" : "");
  }
  const rated = SE.ratedCount(state), missing = SE.unfinished(state, canTag).length;
  const st = $("status");
  st.className = missing ? "warn" : "";
  st.textContent = !rated ? "No skills rated yet."
    : [rated + (rated === 1 ? " skill" : " skills") + " rated", missing ? missing + (missing === 1 ? " still needs" : " still need") + " something" : "", ...SE.openParts(state).map(p => p + " not answered")].filter(Boolean).join(" · ");
}

/* ---------- Save: confirm in place, then send ---------- */
function confirming(on) {
  $("acts").hidden = on;
  $("confirm").hidden = !on;
  if (on) $("send-btn").focus();
}

/** Opens the group of a skill that still needs something, and goes to it. */
function goTo(key) {
  const row = typeof key === "number" ? ownRows.get(state.extra[key]) : $("sk-" + key);
  row.closest("details").open = true;
  row.scrollIntoView({ behavior: smooth(), block: "center" });
}

function askToSend() {
  if (!state.name.trim()) { toast("Write your name first", true); $("f-name").focus(); return; }
  if (!SE.ratedCount(state)) { toast("Rate your skills first", true); return; }
  const missing = SE.unfinished(state, people.length > 0);
  if (missing.length) {
    toast(missing.length + (missing.length === 1 ? " skill isn't" : " skills aren't") + " finished yet", true);
    goTo(missing[0]);
    return;
  }
  const open = SE.openParts(state);
  $("ask").textContent = (open.length ? "Not answered: " + open.join(", ") + ". " : "") + "Send your answers to " + TO + "?";
  confirming(true);
}

/** Graph's answer, or an error with Graph's words. */
async function graph(method, path, body, scope) {
  const r = await crew.microsoft(method, path, body ?? null, scope ? { scope } : undefined);
  if (r.status >= 400) throw new Error((r.body && r.body.error && r.body.error.message) || "Microsoft answered " + r.status);
  return r.body;
}

/** The recipient's directory entries (several when accounts share the name): looked for by surname, then by first name. */
async function findPeople(spec) {
  const select = "&$select=id,displayName,givenName,surname,mail&$top=100";
  const lookups = [`startswith(surname,'${spec.last}')`, ...spec.first.map(f => `startswith(displayName,'${f}')`), ...spec.first.map(f => `startswith(displayName,'Dr. ${f}')`)];
  const found = [];
  for (const filter of lookups) {
    const body = await graph("GET", "/v1.0/users?$filter=" + encodeURIComponent(filter) + select);
    found.push(...((body && body.value) || []));
    const got = SE.pick(spec, found);
    if (got.people) return got.people;
  }
  throw new Error(SE.pick(spec, found).error);
}

/** The filled-in form as a file those people can open ({id, url, name}), or null: without it the answers still go as text. */
async function shareForm(ids) {
  try {
    const page = await fetch("form-copy.html");
    if (!page.ok) throw new Error("form-copy.html: " + page.status);
    return await crew.shareFile(SE.copyName(state), SE.copy(await page.text(), state, people, new Date()), ids);
  } catch (e) {
    console.warn("self-evaluation: the form's file wasn't sent", e);
    return null;
  }
}

async function send() {
  const btn = $("send-btn");
  btn.disabled = $("cancel-btn").disabled = true;
  btn.lastChild.textContent = "Sending…";
  try {
    const me = await graph("GET", "/v1.0/me?$select=id,displayName");
    const data = SE.payload(state, new Date());
    const parts = SE.messages(data);
    const skipped = [];
    const to = []; // {id, chat}: every chat is open before anything is sent
    for (const spec of SE.RECIPIENTS) {
      const people = await findPeople(spec);
      const member = id => ({ "@odata.type": "#microsoft.graph.aadUserConversationMember", roles: ["owner"], "user@odata.bind": `https://graph.microsoft.com/v1.0/users('${id}')` });
      let reached = 0;
      let failed = null;
      for (const person of people) {
        if (person.id === me.id || state.sentTo.includes(person.id)) { reached++; continue; } // the sender is one of them, or already sent
        let chat;
        // One of several accounts with the name may not take chats (an old or guest one): the others still get it.
        try { chat = await graph("POST", "/v1.0/chats", { chatType: "oneOnOne", members: [member(me.id), member(person.id)] }, "chat"); }
        catch (e) { failed = e; continue; }
        to.push({ id: person.id, chat: chat.id });
        reached++;
      }
      if (!reached) throw failed;
      if (failed) skipped.push(spec.name);
    }
    const file = to.length ? await shareForm(to.map(t => t.id)) : null;
    const noFile = to.length > 0 && !file;
    let fileFailed = false;
    for (const t of to) {
      const post = body => graph("POST", `/v1.0/chats/${encodeURIComponent(t.chat)}/messages`, body, "chat");
      if (file) await post(SE.fileMessage(data, file)).catch(e => { fileFailed = true; console.warn("self-evaluation: file message", e); });
      for (const content of parts) await post({ body: { contentType: "html", content } });
      state.sentTo.push(t.id); // a retry after a failure doesn't send them a second copy
    }
    // Sent: the answers leave this PC's storage; only when it was sent stays.
    await crew.storage.remove("draft");
    await crew.storage.set("sent", { at: new Date().toISOString(), to: SE.RECIPIENTS.map(r => r.name) });
    showSent(new Date());
    toast("Sent to " + TO + (noFile || fileFailed ? " as text, without the form's file" : "") + (skipped.length ? ". Another account with the same name can't get chats" : ""));
  } catch (e) {
    await crew.storage.set("draft", state).catch(() => {});
    toast("Couldn't send: " + (e && e.message ? e.message : e), true);
  } finally {
    btn.disabled = $("cancel-btn").disabled = false;
    btn.lastChild.textContent = "Send";
    confirming(false);
  }
}

function showSent(at) {
  $("form").hidden = true;
  $("bar").hidden = true;
  $("sent").hidden = false;
  $("sent-text").textContent = "Your self-evaluation went to " + TO + " on " + at.toLocaleString([], { dateStyle: "medium", timeStyle: "short" }) + ". Your answers aren't kept on this PC.";
}

function startOver() {
  state = SE.blank(state.name);
  $("sent").hidden = true;
  $("form").hidden = false;
  $("rest").hidden = $("bar").hidden = true;
  build();
  window.scrollTo(0, 0);
}

/* ---------- start ---------- */
(async function start() {
  document.querySelectorAll("[data-ic]").forEach(h => h.prepend(icon(h.dataset.ic, "big")));
  let ctx = null;
  try { ctx = await crew.context(); } catch { }
  const me = (ctx && ctx.user && ctx.user.name) || "";
  people = ((ctx && ctx.team) || []).map(m => m.name).filter(n => n && n !== me).sort((a, b) => a.localeCompare(b));
  const draft = await crew.storage.get("draft").catch(() => null);
  state = SE.load(draft, me || (draft && typeof draft.name === "string" ? draft.name : ""));
  $("f-name").readOnly = !!me; // Crew knows who it is; without an account the person writes it
  $("f-name").addEventListener("input", e => { state.name = e.target.value; gate(); touch(); });
  const setStyle = () => { if (state.style.v === $("style-v").value) return; state.style.v = $("style-v").value; drawStyle(); touch(); };
  $("style-v").addEventListener("input", setStyle);
  $("style-v").addEventListener("click", setStyle);
  $("style-v").addEventListener("keydown", e => { if (e.key === " " || e.key === "Enter") { e.preventDefault(); setStyle(); } });
  $("style-why").addEventListener("input", e => { state.style.why = e.target.value; touch(); });
  build();
  $("save-btn").addEventListener("click", askToSend);
  $("send-btn").addEventListener("click", send);
  $("cancel-btn").addEventListener("click", () => confirming(false));
  $("again").addEventListener("click", startOver);
  crew.ready();
})();
