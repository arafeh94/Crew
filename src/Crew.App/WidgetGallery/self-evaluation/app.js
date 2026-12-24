// Self-evaluation widget: the form, filled in by the team member (their name from Crew), sent with Save as JSON to
// the two people in SelfEval.RECIPIENTS, each in a private one-to-one Teams chat. Nothing else keeps the answers:
// the draft is this PC's widget storage only, deleted once they're sent.
"use strict";
const SE = window.SelfEval;
const $ = id => document.getElementById(id);
function el(tag, props, ...kids) {
  const e = document.createElement(tag);
  for (const k in props || {}) {
    const v = props[k];
    if (k === "class") e.className = v;
    else if (k === "text") e.textContent = v;
    else if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
    else if (v === true) e.setAttribute(k, "");
    else if (v !== false && v != null) e.setAttribute(k, v);
  }
  for (const c of kids) if (c != null) e.append(c);
  return e;
}
const HUES = 6;
const toNames = SE.RECIPIENTS.map(r => r.name).join(" and ");

/* ---------- state: a draft on this PC only ---------- */
let state = { role: "", name: "", skills: {}, reflect: {}, sentTo: [] };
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
function renderSkills() {
  const box = $("skills");
  box.replaceChildren();
  const areas = SE.areas(state.role);
  const reduce = matchMedia("(prefers-reduced-motion:reduce)").matches;
  $("jump").replaceChildren(...areas.map(([title], ai) => el("button", { type: "button", class: "hue" + ai % HUES, text: title, onclick: () => $("area-" + ai).scrollIntoView({ behavior: reduce ? "auto" : "smooth" }) })));
  $("skills-note").textContent = state.role ? "Skills are grouped by area. When you tick one, a rating appears beside it. Technical skills also ask for a reason." : "Choose your role to see your skills.";
  if (!SE.FORMS[state.role]) {
    box.append(el("div", { class: "roles" }, ...SE.ROLES.map(([v, t], i) => el("button", {
      type: "button", class: "hue" + [0, 1, 3][i], text: t,
      onclick: () => { state.role = v; $("f-role").value = v; renderSkills(); touch(); const f = $("jump").firstElementChild; if (f) f.focus({ preventScroll: true }); },
    }))));
    return;
  }
  const technical = SE.FORMS[state.role].length;
  areas.forEach(([title, items], ai) => {
    if (ai === 0) box.append(el("h3", { class: "group", text: "Technical skills" }));
    if (ai === technical) box.append(el("h3", { class: "group", text: "Work and people skills" }));
    const list = el("ul", { class: "skills" });
    items.forEach(([key, txt]) => list.append(skillRow(key, txt)));
    box.append(el("div", { class: "area hue" + ai % HUES, id: "area-" + ai }, el("div", { class: "ahead" }, el("h3", { text: title }), el("span", { class: "count", id: "count-" + ai })), list));
  });
}

function skillRow(key, txt) {
  const cur = state.skills[key];
  const work = SE.isWork(key); // work and people skills: rating only, 1 to 5
  const teachT = el("textarea", { id: "teach-" + key, rows: "2", maxlength: "1200" });
  if (cur && cur.teach) teachT.value = cur.teach;
  const teachF = el("div", { class: "field teach", hidden: true },
    el("label", { for: "teach-" + key, text: "You rated this \"Could teach it\". What have you already taught or documented on it, and to whom? Type @ to tag them." }),
    el("div", { class: "mwrap" }, teachT));
  const rng = el("input", { type: "range", id: "conf-" + key, min: "1", max: work ? "5" : "6", step: "1", value: cur && cur.c ? cur.c : "1", "aria-describedby": "confv-" + key });
  const out = el("span", { class: "confv", id: "confv-" + key });
  const show = () => {
    const c = state.skills[key] ? state.skills[key].c : "";
    out.textContent = !c ? "Not rated yet" : c === "6" ? "6 · Could teach it" : c + " of 5";
    out.className = "confv" + (c === "6" ? " hot" : "");
    rng.className = c === "6" ? "hot" : "";
    teachF.hidden = c !== "6";
  };
  const setc = () => { if (state.skills[key] && state.skills[key].c !== rng.value) { state.skills[key].c = rng.value; show(); touch(); } };
  ["input", "click", "keyup"].forEach(t => rng.addEventListener(t, setc));
  show();
  const ta = el("textarea", { id: "why-" + key, rows: "2", maxlength: "1200" });
  if (cur) ta.value = cur.why || "";
  const tagLine = el("span", { class: "tagged" });
  const sync = () => {
    const tags = people.filter(n => (ta.value + " " + teachT.value).includes("@" + n));
    if (state.skills[key]) { state.skills[key].why = ta.value; state.skills[key].tags = tags; }
    tagLine.textContent = tags.length ? "Tagged: " + tags.join(", ") : "";
  };
  const wrap = el("div", { class: "mwrap" }, ta);
  mentions(ta, wrap, () => { sync(); touch(); });
  ta.addEventListener("input", () => { sync(); touch(); });
  const tsync = () => { if (state.skills[key]) state.skills[key].teach = teachT.value; sync(); touch(); };
  mentions(teachT, teachT.parentElement, tsync);
  teachT.addEventListener("input", tsync);
  sync();
  const more = el("div", { class: "more", hidden: !cur },
    el("div", { class: "conf" },
      el("div", { class: "confh" }, el("label", { for: "conf-" + key, text: "How confident are you in this?" }), out),
      rng,
      el("div", { class: "scale", "aria-hidden": "true" }, ...(work ? ["1", "2", "3", "4", "5"] : ["1", "2", "3", "4", "5", "6"]).map(t => el("span", { text: t }))),
      work ? null : el("div", { class: "teachkey", "aria-hidden": "true", text: "Could teach it" })),
    work ? null : teachF,
    work ? null : el("div", { class: "field" }, el("label", { for: "why-" + key, text: "Your reason, with one real example. Type @ to tag a colleague." }), wrap, tagLine));
  const exP = el("p", { class: "ex", id: "ex-" + key, hidden: true, text: "Example: " + (SE.EX[key] || "") });
  const exB = el("button", {
    class: "exb", type: "button", "aria-expanded": "false", "aria-controls": "ex-" + key, text: "Show example",
    onclick: () => { exP.hidden = !exP.hidden; exB.textContent = exP.hidden ? "Show example" : "Hide example"; exB.setAttribute("aria-expanded", String(!exP.hidden)); },
  });
  return el("li", { class: "skill" },
    el("div", { class: "left" },
      el("input", {
        type: "checkbox", id: "sk-" + key, checked: !!cur, onchange: e => {
          if (e.target.checked) { state.skills[key] = { c: "", why: ta.value, teach: teachT.value, tags: [] }; sync(); more.hidden = false; }
          else { delete state.skills[key]; more.hidden = true; rng.value = "1"; }
          show(); touch();
        },
      }),
      el("div", null, el("label", { for: "sk-" + key, text: txt }), " ", exB, exP)),
    more);
}

function buildReflection() {
  $("reflect").replaceChildren(...SE.QUESTIONS.map(([id, label, hint], qi) => {
    const t = el("textarea", { id: "r-" + id, rows: id === "other" ? "2" : "3", maxlength: "3000", oninput: e => { state.reflect[id] = e.target.value; touch(); } });
    t.value = state.reflect[id] || "";
    return el("div", { class: "q hue" + qi % HUES }, el("label", { for: "r-" + id, text: label }), hint ? el("span", { class: "hint", text: hint }) : null, t);
  }));
}

/* ---------- live counts ---------- */
function refresh() {
  SE.areas(state.role).forEach(([, items], ai) => {
    const n = items.filter(([key]) => state.skills[key]).length;
    const c = $("count-" + ai);
    if (c) c.textContent = n + " ticked";
  });
  const ticked = SE.tickedCount(state), missing = SE.missing(state);
  const st = $("status");
  st.className = missing ? "warn" : "";
  st.textContent = !state.role ? "Choose your role to start."
    : !ticked ? "No skills ticked yet."
    : ticked + (ticked === 1 ? " skill" : " skills") + " ticked" + (missing ? " · " + missing + " still need a confidence rating or a reason" : "");
}

/* ---------- Save: confirm in place, then send ---------- */
function confirming(on) {
  $("acts").hidden = on;
  $("confirm").hidden = !on;
  if (on) $("send-btn").focus();
}

function askToSend() {
  if (!state.role) { toast("Choose your role first", true); return; }
  if (!SE.tickedCount(state)) { toast("Tick the skills you show in your work first", true); return; }
  const missing = SE.missing(state);
  if (missing) { toast(missing + (missing === 1 ? " ticked skill still needs" : " ticked skills still need") + " a rating or a reason", true); return; }
  $("ask").textContent = "Send your answers to " + toNames + "?";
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

async function send() {
  const btn = $("send-btn");
  btn.disabled = $("cancel-btn").disabled = true;
  btn.lastChild.textContent = "Sending…";
  try {
    const me = await graph("GET", "/v1.0/me?$select=id,displayName");
    const data = SE.payload(state, new Date());
    const parts = SE.messages(data);
    const skipped = [];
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
        for (const content of parts)
          await graph("POST", `/v1.0/chats/${encodeURIComponent(chat.id)}/messages`, { body: { contentType: "html", content } }, "chat");
        state.sentTo.push(person.id); // a retry after a failure doesn't send them a second copy
        reached++;
      }
      if (!reached) throw failed;
      if (failed) skipped.push(spec.name);
    }
    // Sent: the answers leave this PC's storage; only when it was sent stays.
    await crew.storage.remove("draft");
    await crew.storage.set("sent", { at: new Date().toISOString(), to: SE.RECIPIENTS.map(r => r.name) });
    showSent(new Date());
    toast("Sent to " + toNames + (skipped.length ? `. Another account named ${skipped.join(" and ")} can't get chats` : ""));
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
  $("sent-text").textContent = "Your self-evaluation went to " + toNames + " on " + at.toLocaleString([], { dateStyle: "medium", timeStyle: "short" }) + ". Your answers aren't kept on this PC.";
}

function startOver() {
  state = { role: "", name: state.name, skills: {}, reflect: {}, sentTo: [] };
  $("f-role").value = "";
  renderSkills();
  buildReflection();
  refresh();
  $("sent").hidden = true;
  $("form").hidden = false;
  $("bar").hidden = false;
  window.scrollTo(0, 0);
}

/* ---------- start ---------- */
(async function start() {
  $("to-names").textContent = toNames;
  $("to-names2").textContent = toNames;
  let ctx = null;
  try { ctx = await crew.context(); } catch { }
  people = ((ctx && ctx.team) || []).map(m => m.name).filter(Boolean).sort((a, b) => a.localeCompare(b));
  const draft = await crew.storage.get("draft").catch(() => null);
  if (draft && typeof draft === "object") {
    const str = v => (typeof v === "string" ? v : "");
    state.role = SE.FORMS[draft.role] ? draft.role : "";
    state.sentTo = Array.isArray(draft.sentTo) ? draft.sentTo.filter(x => typeof x === "string") : [];
    if (draft.skills && typeof draft.skills === "object")
      for (const k in draft.skills) {
        const s = draft.skills[k];
        if (s && typeof s === "object")
          state.skills[k] = { c: /^[1-6]$/.test(str(s.c)) ? s.c : "", why: str(s.why), teach: str(s.teach), tags: Array.isArray(s.tags) ? s.tags.filter(t => typeof t === "string") : [] };
      }
    if (draft.reflect && typeof draft.reflect === "object") for (const k in draft.reflect) state.reflect[k] = str(draft.reflect[k]);
  }
  state.name = (ctx && ctx.user && ctx.user.name) || "";
  $("f-name").value = state.name;
  $("f-role").value = state.role;
  $("f-role").addEventListener("change", e => { state.role = e.target.value; renderSkills(); touch(); });
  renderSkills();
  buildReflection();
  $("save-btn").addEventListener("click", askToSend);
  $("send-btn").addEventListener("click", send);
  $("cancel-btn").addEventListener("click", () => confirming(false));
  $("again").addEventListener("click", startOver);
  refresh();
  crew.ready();
})();
