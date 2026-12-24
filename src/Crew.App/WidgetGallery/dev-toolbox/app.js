"use strict";
/* Dev Toolbox's page. The tools themselves are in tools.js. Only the last tool's name is remembered: what is typed or
   pasted lives in this page and is gone with it. */
(() => {
  const crew = window.crew, T = window.DevTools, $ = id => document.getElementById(id);
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const TOOLS = [["jwt", "JWT", "\uE72E", "token bearer"], ["json", "JSON diff", "\uE8AB", "compare format"], ["regex", "Regex", "\uE721", "pattern match"], ["time", "Time", "\uE823", "timestamp epoch unix date"],
    ["base64", "Base64", "\uE943", "encode decode"], ["uuid", "UUID", "\uE8EC", "guid id"], ["hash", "Hash", "\uE928", "md5 sha checksum"], ["colour", "Colour", "\uE790", "color hex rgb hsl contrast"]];

  let toastT = 0;
  function toast(text, error) { const t = $("toast"); t.textContent = text; t.classList.toggle("error", !!error); t.hidden = false; clearTimeout(toastT); toastT = setTimeout(() => { t.hidden = true; }, 2400); }
  async function copy(text) { if (!text) return toast("Nothing to copy yet"); try { await navigator.clipboard.writeText(text); toast("Copied"); } catch { toast("Couldn't copy to the clipboard", true); } }
  /** The clipboard's text into a box, as if typed. */
  async function paste(box) {
    try { box.value = await navigator.clipboard.readText(); box.dispatchEvent(new Event("input")); } catch { box.focus(); toast("Press Ctrl+V to paste"); }
  }
  const tag = (text, c) => { const t = el("span", "tag", text); t.style.setProperty("--c", `var(--${c})`); return t; };
  /** Lines of name, value, and a note or a copy button. rows: [[name, value, {note, cls, copy}]] */
  function kv(dl, rows) {
    dl.replaceChildren(...rows.map(([k, v, o = {}]) => {
      const d = el("div"), last = o.copy ? el("button", "icon g", "\uE8C8") : el("small", "", o.note || "");
      if (o.copy) { last.type = "button"; last.setAttribute("aria-label", "Copy " + k); last.onclick = () => copy(v); }
      d.append(el("dt", o.mono ? "mono" : "", k), el("dd", o.cls || "", v), last);
      return d;
    }));
  }
  const when = ms => new Date(ms).toLocaleString("en-GB", { day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" });
  document.addEventListener("click", e => {
    const b = e.target.closest("button"); if (!b) return;
    if (b.dataset.paste) paste($(b.dataset.paste));
    if (b.dataset.copy) copy($(b.dataset.copy).value);
    if (b.dataset.clear) { const x = $(b.dataset.clear); x.value = ""; x.dispatchEvent(new Event("input")); x.focus(); }
  });

  // ---------- the list of tools
  const nav = TOOLS.map(([id, name, icon, words]) => {
    const b = el("button"); b.type = "button"; b.append(el("i", "g", icon), name); b.firstChild.setAttribute("aria-hidden", "true");
    b.onclick = () => open(id); $("nav").append(b);
    return { id, b, words: (name + " " + words).toLowerCase() };
  });
  function open(id) {
    for (const n of nav) { if (n.id === id) n.b.setAttribute("aria-current", "page"); else n.b.removeAttribute("aria-current"); $("t-" + n.id).hidden = n.id !== id; }
    Promise.resolve(crew.storage.set("tool", id)).catch(() => {});
  }
  $("find").oninput = () => { const q = $("find").value.trim().toLowerCase(); for (const n of nav) n.b.hidden = !n.words.includes(q); };
  $("find").onkeydown = e => { if (e.key === "Enter") { const n = nav.find(x => !x.b.hidden); if (n) n.b.click(); } };

  // ---------- JWT
  let token = null, jwtRun = 0;
  $("jwtIn").onscroll = () => { $("jwtShow").scrollTop = $("jwtIn").scrollTop; };
  $("jwtIn").oninput = () => {
    const text = $("jwtIn").value, at = /^\s*(authorization:\s*)?bearer\s+/i.exec(text), lead = at ? at[0].length : 0;
    let n = 0; const spans = [el("span", "p0", text.slice(0, lead))];
    for (const s of text.slice(lead).split(/(\.)/)) { if (s === ".") { spans.push("."); n++; } else spans.push(el("span", "p" + Math.min(n, 2), s)); }
    $("jwtShow").replaceChildren(...spans, "\n"); $("jwtShow").scrollTop = $("jwtIn").scrollTop;
    jwtRun++; $("jwtResult").hidden = true; token = null;
    let problem = "Paste a token to see what is in it.";
    if (text.trim()) try { token = T.jwt(text); } catch (e) { problem = e.message; }
    $("jwtEmpty").hidden = !!token; $("jwtEmpty").textContent = problem;
    for (const id of ["jwtHead", "jwtBody", "jwtSign", "jwtState"]) $(id).hidden = !token;
    if (!token) return;
    const show = o => Object.entries(o).map(([k, v]) => {
      const t = v instanceof T.Num ? v.raw : typeof v === "object" && v !== null ? T.lines(v).join("\n") : JSON.stringify(v);
      return [k, t, { mono: true, cls: typeof v === "string" ? "str" : typeof v === "number" ? "num" : "", note: /^(exp|iat|nbf|auth_time)$/.test(k) && typeof v === "number" ? when(v * 1000) : "" }];
    });
    kv($("jwtHead").querySelector("dl"), show(token.header)); kv($("jwtBody").querySelector("dl"), show(token.payload));
    const needs = T.jwtNeeds(token.header.alg);
    $("jwtForm").hidden = !needs; $("jwtSecret").hidden = needs !== "secret"; $("jwtKey").hidden = needs !== "key";
    $("jwtHow").textContent = !needs ? `Tokens signed with ${token.header.alg || "nothing"} can't be checked here.` : needs === "secret" ? "Enter the secret to check who signed it. It is never saved." : "Paste the public key to check who signed it.";
    drawState();
  };
  function drawState() {
    if (!token) return;
    const s = T.jwtState(token.payload, Date.now()), box = $("jwtState");
    box.style.setProperty("--c", `var(--${s.ok ? "ok" : s.ok === null ? "warn" : "bad"})`);
    box.querySelector("i").textContent = s.ok ? "\uE73E" : s.ok === null ? "\uE7BA" : "\uE711";
    box.querySelector("b").textContent = s.text; box.querySelector("span").textContent = s.at === null ? "It has no expiry time." : (s.text.startsWith("Not") ? "Starts " : s.ok ? "Expires " : "Expired ") + when(s.at);
  }
  setInterval(drawState, 15000);
  $("jwtHead").querySelector("button").onclick = () => copy(T.lines(token.header).join("\n"));
  $("jwtBody").querySelector("button").onclick = () => copy(T.lines(token.payload).join("\n"));
  $("jwtSecret").oninput = $("jwtKey").oninput = () => { jwtRun++; $("jwtResult").hidden = true; };
  $("jwtForm").onsubmit = async e => {
    e.preventDefault();
    const run = ++jwtRun, r = $("jwtResult");
    try {
      const ok = await T.jwtVerify($("jwtIn").value, $("jwtKey").hidden ? $("jwtSecret").value : $("jwtKey").value);
      if (run !== jwtRun) return;
      r.textContent = ok ? "Signature matches" : "Signature doesn't match"; r.style.setProperty("--c", ok ? "var(--ok)" : "var(--bad)"); r.hidden = false;
    } catch (x) { if (run === jwtRun) toast(x.message, true); }
  };

  // ---------- JSON diff
  const MOST = 4000; // lines drawn: more would make the page crawl
  let comparing = false;
  const sides = [["Before", "l"], ["After", "r"]].map(([title, k]) => {
    const pane = el("div", "card pane"), head = el("header"), h = el("h2", "", title), p = el("button", "btn", "Paste"), text = el("textarea"), diff = el("div", "diff"), bad = el("div", "problem");
    p.type = "button"; text.spellcheck = false; text.setAttribute("aria-label", title); text.placeholder = "Paste JSON"; diff.hidden = bad.hidden = true; diff.tabIndex = 0; diff.setAttribute("aria-label", title + ", compared"); bad.setAttribute("role", "status");
    head.append(h, p); pane.append(head, text, diff, bad); $("jsonCols").append(pane);
    const side = { k, title, text, diff, bad };
    p.onclick = async () => { edit(); await paste(text); if (sides.every(s => s.text.value.trim())) compare(); };
    text.oninput = () => { bad.hidden = true; };
    return side;
  });
  sides.forEach((s, i) => { s.diff.onscroll = () => { const o = sides[1 - i].diff; if (o.scrollTop !== s.diff.scrollTop) o.scrollTop = s.diff.scrollTop; if (o.scrollLeft !== s.diff.scrollLeft) o.scrollLeft = s.diff.scrollLeft; }; });
  function view() { for (const s of sides) { s.text.hidden = comparing; s.diff.hidden = !comparing; } $("jsonGo").textContent = comparing ? "Edit" : "Compare"; if (!comparing) $("jsonSum").textContent = "Paste a JSON text on each side"; }
  function edit() { comparing = false; view(); }
  /** Whether a side is JSON; what is wrong shows under it. */
  function good(s) {
    try { T.parseJson(s.text.value); s.bad.hidden = true; return true; }
    catch (e) { s.bad.textContent = s.text.value.trim() ? (e.line ? `Line ${e.line}, column ${e.col}: ${e.message}` : e.message) : "Paste JSON here first."; s.bad.hidden = false; return false; }
  }
  function compare() {
    if (sides.map(good).includes(false)) return edit();
    const d = T.diff(sides[0].text.value, sides[1].text.value);
    for (const s of sides) {
      let n = 0; const table = el("table");
      for (const r of d.rows.slice(0, MOST)) { const tr = el("tr", r[s.k] === null ? "none" : ""); if (r[s.k] !== null) tr.dataset.k = r.k; tr.append(el("td", "", r[s.k] === null ? "" : String(++n)), el("td", "", r[s.k] ?? "")); table.append(tr); }
      s.diff.replaceChildren(table);
    }
    comparing = true; view();
    const sum = [["changed", "warn"], ["added", "ok"], ["removed", "bad"]].filter(([k]) => d[k]).map(([k, c]) => tag(`${d[k]} ${k}`, c));
    $("jsonSum").replaceChildren(...(sum.length ? sum : [tag("The same", "ok")]), el("span", "", d.rows.length > MOST ? `Showing the first ${MOST.toLocaleString("en-US")} lines` : "Key order ignored"));
  }
  $("jsonGo").onclick = () => comparing ? edit() : compare();
  $("jsonSwap").onclick = () => { const [a, b] = sides; [a.text.value, b.text.value] = [b.text.value, a.text.value]; if (comparing) compare(); else for (const s of sides) s.bad.hidden = true; };
  $("jsonFormat").onclick = () => { for (const s of sides) if (s.text.value.trim() && good(s)) s.text.value = T.format(s.text.value); edit(); };

  // ---------- regex: in a worker, so a pattern that never finishes can be stopped
  let worker = null, reRun = 0, reT = 0, reStop = 0;
  const reShow = (sum, bad) => { $("reSum").textContent = sum; $("reSum").style.color = bad ? "var(--red)" : ""; };
  function regex() {
    const pattern = $("rePattern").value, flags = $("reFlags").value.trim(), text = $("reText").value, id = ++reRun;
    clearTimeout(reStop);
    if (worker && worker.busy) { worker.terminate(); worker = null; }
    if (!pattern) { reShow(""); $("reHits").textContent = text; $("reList").replaceChildren(); return; }
    if (!worker) worker = new Worker("regex-worker.js");
    worker.onmessage = e => { if (e.data.id !== reRun) return; clearTimeout(reStop); worker.busy = false; drawMatches(e.data, text); };
    worker.busy = true; worker.postMessage({ id, pattern, flags, text });
    reStop = setTimeout(() => { worker.terminate(); worker = null; $("reHits").textContent = text; $("reList").replaceChildren(); reShow("Stopped: this pattern takes too long on this text", true); }, 1500);
  }
  function drawMatches(r, text) {
    if (r.error) { reShow(r.error, true); $("reHits").textContent = text; $("reList").replaceChildren(); return; }
    const n = r.matches.length, out = []; let at = 0;
    reShow(r.more ? `First ${n.toLocaleString("en-US")} matches` : n === 1 ? "1 match" : `${n} matches`);
    for (const m of r.matches) { out.push(text.slice(at, m.at), el("mark", "", text.slice(m.at, m.end))); at = m.end; }
    $("reHits").replaceChildren(...out, text.slice(at));
    $("reList").replaceChildren(...r.matches.filter(m => m.groups.length).slice(0, 200).map(m => { const li = el("li"); li.append(el("div", "", text.slice(m.at, m.end) || "(empty)")); for (const [k, v] of m.groups) { const d = el("div"); d.append(el("small", "", k), v === null ? "not matched" : v); li.append(d); } return li; }));
    $("reList").hidden = !$("reList").children.length;
  }
  for (const id of ["rePattern", "reFlags", "reText"]) $(id).oninput = () => { clearTimeout(reT); reT = setTimeout(regex, 150); };
  $("reList").hidden = true;

  // ---------- times
  const ZONES = [["UTC", "UTC"], ["Amman", "Asia/Amman"], ["London", "Europe/London"], ["New York", "America/New_York"]];
  const inZone = (ms, timeZone) => new Date(ms).toLocaleString("en-GB", { timeZone, weekday: "short", day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit", second: "2-digit" });
  $("timeIn").oninput = () => {
    const s = $("timeIn").value, t = T.parseTime(s), dl = $("timeOut").querySelector("dl");
    $("timeUnit").textContent = t ? (t.unit === "date" ? "Read as a date" : `Read as ${t.unit}`) : s.trim() ? "This isn't a time or a date" : "";
    $("timeOut").hidden = !t; if (!t) return;
    const ago = t.ms - Date.now(), c = { copy: true };
    kv(dl, [["From now", Math.abs(ago) < 1000 ? "Now" : ago > 0 ? `In ${T.span(ago)}` : `${T.span(ago)} ago`], ["Here", inZone(t.ms), c], ...ZONES.map(([n, z]) => [n, inZone(t.ms, z), c]), ["ISO 8601", new Date(t.ms).toISOString(), c], ["Seconds", String(Math.floor(t.ms / 1000)), c], ["Milliseconds", String(t.ms), c]]);
  };
  $("timeNow").onclick = () => { $("timeIn").value = String(Math.floor(Date.now() / 1000)); $("timeIn").oninput(); };

  // ---------- Base64
  const b64Bad = text => { $("b64Bad").textContent = text; $("b64Bad").hidden = !text; };
  $("b64Text").oninput = () => { $("b64Code").value = T.encodeText($("b64Text").value, $("b64Url").checked); b64Bad(""); };
  $("b64Code").oninput = () => {
    try { const d = T.decodeText($("b64Code").value); $("b64Text").value = d.text ?? ""; b64Bad(d.text === null ? `This is ${d.size.toLocaleString("en-US")} bytes, but not text.` : ""); }
    catch (e) { $("b64Text").value = ""; b64Bad(e.message); }
  };
  $("b64Url").onchange = () => { if ($("b64Text").value) $("b64Text").oninput(); };

  // ---------- UUIDs
  let version = 4;
  const create = () => { const n = Math.min(500, Math.max(1, Math.floor(Number($("uuidN").value)) || 1)); $("uuidN").value = n; $("uuidOut").value = Array.from({ length: n }, () => T.uuid(version)).join("\n"); };
  for (const b of $("uuidVer").children) b.onclick = () => { version = Number(b.dataset.v); for (const x of $("uuidVer").children) x.setAttribute("aria-pressed", x === b); create(); };
  $("uuidGo").onclick = create;
  $("uuidIn").oninput = () => {
    const s = $("uuidIn").value, u = T.uuidInfo(s), KIND = { 0: "Empty (all zeros)", 1: "1, from time and PC", 3: "3, from a name (MD5)", 4: "4, random", 5: "5, from a name (SHA-1)", 7: "7, by time" };
    kv($("uuidInfo"), !s.trim() ? [] : !u ? [["", "This isn't a UUID"]] : [["Version", u.version === null ? "Not a standard one" : KIND[u.version] || String(u.version)], ...(u.ms === null ? [] : [["Created", when(u.ms)]]), ["Written", u.id, { copy: true }]]);
  };

  // ---------- hashes
  let hashRun = 0;
  async function hash(bytes) { const id = ++hashRun, list = await T.hashes(bytes); if (id === hashRun) kv($("hashOut"), list.map(([k, v]) => [k, v, { copy: true }])); }
  $("hashIn").oninput = () => { $("hashName").textContent = "Text"; hash(new TextEncoder().encode($("hashIn").value)); };
  $("hashFile").onclick = () => $("hashPick").click();
  $("hashPick").onchange = async () => {
    const f = $("hashPick").files[0]; $("hashPick").value = ""; if (!f) return;
    if (f.size > 200 * 1048576) return toast("Files up to 200 MB, please", true);
    try { const b = new Uint8Array(await f.arrayBuffer()); $("hashIn").value = ""; $("hashName").textContent = f.name; await hash(b); } catch { toast("Couldn't read that file", true); }
  };

  // ---------- colours
  function colours() {
    const a = T.parseColour($("colIn").value), b = T.parseColour($("colIn2").value);
    $("colIn").classList.toggle("wrong", !a); $("colIn2").classList.toggle("wrong", !b);
    if (a) { const t = T.colourText(a); $("colPick").value = t.hex.slice(0, 7).toLowerCase(); kv($("colOut").querySelector("dl"), [["Hex", t.hex, { copy: true }], ["RGB", t.rgb, { copy: true }], ["HSL", t.hsl, { copy: true }]]); }
    if (b) $("colPick2").value = T.colourText(b).hex.slice(0, 7).toLowerCase();
    if (!a || !b) return;
    // What the eye gets: the background as solid, the colour mixed over it when it is see-through.
    const over = { r: a.r * a.a + b.r * (1 - a.a), g: a.g * a.a + b.g * (1 - a.a), b: a.b * a.a + b.b * (1 - a.a) }, c = Math.floor(T.contrast(over, b) * 100) / 100;
    $("colShow").style.background = `rgb(${b.r} ${b.g} ${b.b})`; $("colShow").style.color = T.colourText(a).rgb;
    $("colTags").replaceChildren(el("b", "", `${c} : 1`), tag(c >= 4.5 ? "Good for text" : c >= 3 ? "Large text only" : "Too low", c >= 4.5 ? "ok" : c >= 3 ? "warn" : "bad"));
  }
  $("colIn").oninput = $("colIn2").oninput = colours;
  $("colPick").oninput = () => { $("colIn").value = $("colPick").value.toUpperCase(); colours(); };
  $("colPick2").oninput = () => { $("colIn2").value = $("colPick2").value.toUpperCase(); colours(); };

  // ---------- start
  $("jwtIn").oninput(); view(); $("timeNow").onclick(); create(); $("hashIn").oninput(); colours();
  (async () => {
    let id = null; try { id = await crew.storage.get("tool"); } catch { /* the first one */ }
    open(TOOLS.some(t => t[0] === id) ? id : "jwt");
    crew.ready();
  })();
  fetch("meta.json").then(r => r.json()).then(m => { if (/^\d+(\.\d+)*$/.test(m.version || "")) { $("crewVer").textContent = m.version; $("crewVer").hidden = false; } }).catch(() => {});
})();
