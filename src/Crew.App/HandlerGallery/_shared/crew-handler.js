// Crew's file-handler helper. Every viewer page in the handler gallery loads it first (../_shared/crew-handler.js).
// It speaks Crew's protocol with the code view around the page:
//   in:  crew:file {file, doc, view, readOnly, theme, fontSize} · crew:text {text} · crew:theme {theme} · crew:font {px}
//   out: crew:ready · crew:open {path, line} · crew:link {href} · crew:edit {doc, text} · crew:toast {text, error}
//        · crew:key {key, code, ctrlKey, shiftKey, altKey, metaKey} · crew:ask {text} · crew:timing {text}
//   asked, answered with crew:reply {id, ok, error, code, saved, name, data}:
//        crew:saveBytes {id, doc, bytes, base} · crew:sidecar {id, doc, suffix, text, base} · crew:saveAs {id, name, bytes}
//        · crew:sql / crew:http / crew:component {id, doc, op, args}
//   in, later: crew:command {id} (a command of meta.json "commands" picked in a menu, after the file it's for)
// view is "preview" (the handler's index.html) or "editor" (the page meta.json's "editor" names, which may be index.html
// itself). An editor sends the file's whole new text (edit); Crew puts it in the same document the Code view edits, so it
// is unsaved until Ctrl+S or auto-save, and Code's Undo takes it back. readOnly: the file can't be edited (edit does
// nothing). crew:text is the document's text when it changed under the page (an undo).
// A binary viewer that keeps something in its file (FigCraft's comments) sends the file's whole new bytes (saveBytes);
// one that keeps it beside the file (a .fig's comments) writes "<file><suffix>" (writeSidecar). Each only for a viewer
// whose meta.json declares it ("writes": "self" for saveBytes, "sidecar" for writeSidecar; Crew refuses the other), and
// crew:file then says write: true. saveAs saves bytes where the user picks (an export); ask puts text in Ask Claude's
// box (not sent) when crew:file says ask: true; timing puts a "timing:" line in crew.log. crew:file's user is the Crew
// user's name. A database viewer (meta.json "database": true) asks its file's database through sql(op, args): info,
// schema, rows, preview, apply, choose (Crew holds the connection and its password; the page only sees results).
// onCommand(fn) hears its commands.
// It applies the theme (--crew-* from theme.css, --syntax-* from theme.syntax), follows links (#id in the page, http(s)
// and mailto in the browser, anything else as a repo file in a Crew tab), shows a message when a file can't be shown,
// passes Crew's keys on (Ctrl+S, Ctrl+W, Ctrl+Tab … pressed in the page) and shows [data-hint] after a long hover.
// Loaded by the viewer pages (window.CrewHandler) and by the node tests (module.exports: the pure helpers only).
(function (root, make) {
  const api = make(typeof window !== "undefined" && typeof document !== "undefined" ? window : null);
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.CrewHandler = api;
})(typeof self !== "undefined" ? self : this, function (win) {
  "use strict";

  // ---------------------------------------------------------------- pure helpers (tested in node)

  /** An href's path, query and hash (without their "?" and "#"). */
  function split(href) {
    const s = String(href == null ? "" : href);
    const h = s.indexOf("#");
    const hash = h >= 0 ? s.slice(h + 1) : "";
    const rest = h >= 0 ? s.slice(0, h) : s;
    const q = rest.indexOf("?");
    return { path: q >= 0 ? rest.slice(0, q) : rest, query: q >= 0 ? rest.slice(q + 1) : "", hash };
  }

  const SCHEME = /^[a-z][a-z0-9+.-]*:/i;
  const decode = (s) => { try { return decodeURIComponent(s); } catch { return s; } };

  /** True for links Crew opens in the browser: http, https and mailto. */
  function isExternal(href) {
    return /^(?:https?:|mailto:)/i.test(String(href == null ? "" : href).trim());
  }

  /**
   * A relative href → the repo path it points at, read from the folder of the file at `from` (a repo path).
   * "./" and "../" are followed, the query and hash dropped, %-escapes decoded, backslashes read as "/".
   * A leading "/" starts at the repo's top, as GitHub reads it. Null when the href is absolute or external (it has a
   * scheme, or starts with "//"), is only a hash or query, or climbs above the repo's top.
   */
  function resolvePath(from, href) {
    if (href == null) return null;
    const raw = split(String(href).trim()).path;
    if (!raw || SCHEME.test(raw) || raw.startsWith("//") || raw.startsWith("\\\\")) return null;
    const path = decode(raw).replace(/\\/g, "/");
    const parts = path.startsWith("/") ? [] : String(from || "").replace(/\\/g, "/").split("/").slice(0, -1).filter(Boolean);
    for (const seg of path.split("/")) {
      if (seg === "" || seg === ".") continue;
      if (seg === "..") {
        if (!parts.length) return null;
        parts.pop();
      } else parts.push(seg);
    }
    return parts.length ? parts.join("/") : null;
  }

  /** The line a "#L12" / "#L12-L20" / "#L12C3" hash points at; null for any other hash. */
  function lineOf(hash) {
    const m = /^L(\d+)/i.exec(String(hash || "").replace(/^#/, ""));
    return m && +m[1] > 0 ? +m[1] : null;
  }

  /** Text made safe to put in HTML. */
  function esc(s) {
    return String(s == null ? "" : s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
  }

  /** A byte count for people: 512 bytes, 2.4 KB, 13 MB, 1.1 GB. */
  function size(n) {
    if (!Number.isFinite(n) || n < 0) return "";
    if (n < 1024) return n === 1 ? "1 byte" : `${n} bytes`;
    const units = ["KB", "MB", "GB", "TB"];
    let v = n, i = -1;
    do { v /= 1024; i++; } while (v >= 1024 && i < units.length - 1);
    return `${v < 10 ? v.toFixed(1).replace(/\.0$/, "") : Math.round(v)} ${units[i]}`;
  }

  /** A file name's last extension, lower case, with its dot (".md"); "" when it has none. */
  function extOf(name) {
    const base = String(name || "").split(/[\\/]/).pop();
    const dot = base.lastIndexOf(".");
    return dot > 0 ? base.slice(dot).toLowerCase() : "";
  }

  /**
   * The middle button's drag: the scroll position after the pointer moved from `from` to `to`, starting at `start`
   * (the content follows the pointer). The code view has its own (DiffView/src/pan.js: a separate bundle).
   */
  function panned(start, from, to) {
    return { left: Math.max(0, start.left - (to.x - from.x)), top: Math.max(0, start.top - (to.y - from.y)) };
  }

  /** Whether a box scrolls along an axis: its overflow lets it and its content is longer than it. */
  function scrolls(overflow, content, box) {
    return /(auto|scroll|overlay)/.test(overflow || "") && content > box + 1;
  }

  const api = { split, resolvePath, lineOf, isExternal, esc, size, extOf, panned, scrolls };
  if (!win) return api;

  // ---------------------------------------------------------------- the page side

  const doc = win.document;
  const parent = win.parent;
  const embedded = !!parent && parent !== win;
  const SYNTAX = ["plain", "keyword", "str", "number", "comment", "constant", "builtin", "self", "decorator", "tag", "function", "doc"];
  const fns = { file: [], text: [], theme: [], font: [], command: [] };
  let file = null;
  let view = "preview";
  let theme = null;
  let fontSize = 13;
  let failEl = null;
  let user = "";
  let canWrite = false;
  let canAsk = false;

  // Crew's page is the only parent, and nothing posted here is secret: "*" keeps the helper working whatever origin
  // Crew serves the code view from.
  const post = (m) => { if (embedded) parent.postMessage(m, "*"); };

  function report(err) {
    if (err) console.error(err);
    fail("This file can't be shown here.", err && err.message ? err.message : "");
  }

  /** Runs a viewer's callback; a throw or a rejected promise shows the failure message instead of a blank page. */
  function call(fn, ...args) {
    try {
      const r = fn(...args);
      if (r && typeof r.then === "function") r.then(null, report);
    } catch (err) {
      report(err);
    }
  }

  function applyTheme(t) {
    if (!t || typeof t !== "object") return;
    theme = t;
    let el = doc.getElementById("crew-theme");
    if (!el) {
      el = doc.createElement("style");
      el.id = "crew-theme";
      doc.head.appendChild(el);
    }
    el.textContent = typeof t.css === "string" ? t.css : "";
    const html = doc.documentElement;
    html.classList.toggle("dark", !!t.dark);
    html.classList.toggle("light", !t.dark);
    const s = t.syntax && typeof t.syntax === "object" ? t.syntax : {};
    for (const k of SYNTAX) {
      if (typeof s[k] === "string" && /^#[0-9a-f]{3,8}$/i.test(s[k])) html.style.setProperty(`--syntax-${k}`, s[k]);
      else html.style.removeProperty(`--syntax-${k}`);
    }
  }

  function applyFont(px) {
    const n = Number(px);
    if (!Number.isFinite(n) || n < 6 || n > 72) return false;
    fontSize = n;
    doc.documentElement.style.setProperty("--crew-code-size", `${n}px`);
    return true;
  }

  /** Relative src/href in rendered HTML (a README's images) resolve against the file's folder. */
  function applyBase(href) {
    let base = doc.querySelector("base");
    if (!/^https?:\/\//i.test(href || "")) {
      if (base) base.remove();
      return;
    }
    if (!base) {
      base = doc.createElement("base");
      doc.head.insertBefore(base, doc.head.firstChild);
    }
    base.href = href;
  }

  const str = (v) => (typeof v === "string" ? v : "");

  function receiveFile(m) {
    const f = m.file;
    if (!f || typeof f !== "object") return;
    const prev = file;
    const path = str(f.path).replace(/\\/g, "/");
    const name = str(f.name) || path.split("/").pop() || "";
    file = {
      path,
      name,
      ext: (str(f.ext) || extOf(name)).toLowerCase(),
      url: str(f.url),
      base: str(f.base),
      text: typeof f.text === "string" ? f.text : null,
      size: Number.isFinite(f.size) ? f.size : null,
      // Crew's own name for the open file (two repos can both have a .env): edits go back to it.
      doc: str(m.doc) || path,
      // Not editable: a read-only file, one Crew has no text for, or a Crew that takes no edits (no "readOnly" sent).
      readOnly: m.readOnly !== false || typeof f.text !== "string",
    };
    const was = view;
    view = m.view === "editor" ? "editor" : "preview";
    user = str(m.user);
    canWrite = m.write === true;
    canAsk = m.ask === true;
    if (m.theme) applyTheme(m.theme);
    if (m.fontSize != null) applyFont(m.fontSize);
    applyBase(file.base);
    clearFail();
    const same = !!prev && prev.doc === file.doc;
    if (!same) win.scrollTo(0, 0);
    for (const fn of fns.file) call(fn, file, { same, view, viewChanged: view !== was, readOnly: file.readOnly });
  }

  function receiveText(text) {
    if (!file || typeof text !== "string") return;
    file.text = text;
    if (fns.text.length) for (const fn of fns.text) call(fn, text, file);
    else for (const fn of fns.file) call(fn, file, { same: true, edited: true });
  }

  win.addEventListener("message", (e) => {
    if (!embedded || e.source !== parent) return;
    const m = e.data;
    if (!m || typeof m !== "object" || typeof m.type !== "string") return;
    if (m.type === "crew:file") receiveFile(m);
    else if (m.type === "crew:text") receiveText(m.text);
    else if (m.type === "crew:theme") {
      applyTheme(m.theme);
      for (const fn of fns.theme) call(fn, theme);
    } else if (m.type === "crew:font") {
      if (applyFont(m.px)) for (const fn of fns.font) call(fn, fontSize);
    } else if (m.type === "crew:reply") receiveReply(m);
    else if (m.type === "crew:command" && typeof m.id === "string") for (const fn of fns.command) call(fn, m.id);
  });

  // ---------------------------------------------------------------- what Crew is asked and answers (crew:reply)

  const waiting = new Map(); // id → { resolve, reject, timer }
  let nextId = 1;
  const ASK_MS = 120000;

  function request(m, waitMs) {
    if (!embedded) return Promise.reject(new Error("Crew isn't around this page."));
    const id = nextId++;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        waiting.delete(id);
        reject(new Error("Crew didn't answer."));
      }, waitMs || ASK_MS);
      waiting.set(id, { resolve, reject, timer });
      parent.postMessage({ ...m, id }, "*");
    });
  }

  function receiveReply(m) {
    const w = waiting.get(m.id);
    if (!w) return;
    waiting.delete(m.id);
    clearTimeout(w.timer);
    if (m.ok === true) w.resolve(m);
    else w.reject(Object.assign(new Error(str(m.error) || "That didn't work."), { code: str(m.code) }));
  }

  /** The most bytes one message to Crew carries (ViewerWrites.MaxBytes): more is refused before it's sent. */
  const MAX_BYTES = 256 * 1024 * 1024;
  const tooBig = () => Promise.reject(Object.assign(new Error("That's too big to save here."), { code: "tooBig" }));

  /** The fingerprint for a file that wasn't there (ViewerWrites.NoFile): Crew then only makes it, while there's none. */
  const NO_FILE = "none";

  /** The fingerprint Crew checks before replacing a file (ViewerWrites.Fingerprint): SHA-256 as lower-case hex. */
  async function fingerprint(data) {
    const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", asBytes(data)));
    return Array.from(digest, (x) => x.toString(16).padStart(2, "0")).join("");
  }

  const asBytes = (data) => (data instanceof Uint8Array ? data : data instanceof ArrayBuffer ? new Uint8Array(data)
    : ArrayBuffer.isView(data) ? new Uint8Array(data.buffer, data.byteOffset, data.byteLength) : null);

  // ---------------------------------------------------------------- links

  function scrollToId(id) {
    if (!id) {
      win.scrollTo(0, 0);
      return;
    }
    let el = doc.getElementById(id) || doc.getElementById(`user-content-${id}`);
    if (!el) for (const a of doc.getElementsByName(id)) { el = a; break; }
    if (!el) el = doc.getElementById(id.toLowerCase());
    if (el) el.scrollIntoView({ block: "start" });
  }

  /** Follows an href the way a click on a link in the page does. */
  function follow(href) {
    const h = String(href == null ? "" : href).trim();
    if (!h) return;
    if (h.startsWith("#")) scrollToId(decode(h.slice(1)));
    else if (isExternal(h)) link(h);
    else {
      const p = resolve(h);
      if (p) open(p, lineOf(split(h).hash));
    }
  }

  function linkClick(e) {
    if (e.defaultPrevented || (e.type === "click" && e.button !== 0) || (e.type === "auxclick" && e.button !== 1)) return;
    const a = e.target && e.target.closest ? e.target.closest("a[href]") : null;
    if (!a || a.closest("[data-crew-links=off]")) return;
    e.preventDefault();
    follow(a.getAttribute("href"));
  }
  doc.addEventListener("click", linkClick);
  doc.addEventListener("auxclick", linkClick);

  // ---------------------------------------------------------------- failure message

  function fail(message, detail) {
    if (!doc.body) return;
    if (!failEl) {
      failEl = doc.createElement("div");
      failEl.className = "crew-empty crew-fail";
      failEl.setAttribute("role", "alert");
    }
    failEl.innerHTML = `<span class="crew-ico crew-empty-icon" aria-hidden="true">\uE783</span>`
      + `<p class="crew-empty-title">${esc(message || "This file can't be shown here.")}</p>`
      + (detail ? `<p class="crew-empty-detail">${esc(detail)}</p>` : "");
    doc.body.appendChild(failEl);
  }

  function clearFail() {
    if (failEl) failEl.remove();
  }

  // ---------------------------------------------------------------- Crew's keys

  // A key pressed in the page that the page doesn't use itself goes on to Crew, so its file keys work here as in the
  // code: Ctrl+S saves, Ctrl+W closes the tab, Ctrl+Tab changes tab, Ctrl+Shift+F searches; in an editor Ctrl+Z / Ctrl+Y
  // undo and redo the file. Typing in a box keeps the box's own editing keys (its Ctrl+Z is its own).
  // On the window, as the event bubbles out last: after every handler of the page's own.
  const TYPING_KEYS_OUT = /^(?:s|w|tab|pageup|pagedown)$/i;
  win.addEventListener("keydown", (e) => {
    if (!embedded || e.defaultPrevented || e.isComposing || /^(?:Control|Shift|Alt|Meta|AltGraph)$/.test(e.key)) return;
    if (!e.ctrlKey && !e.altKey && !e.metaKey) return; // a bare key (F11 marks a line in the code) stays the page's
    const t = e.target;
    const typing = !!t && (t.isContentEditable || /^(?:INPUT|TEXTAREA|SELECT)$/.test(t.tagName || ""));
    if (typing && !(e.ctrlKey && !e.altKey && TYPING_KEYS_OUT.test(e.key))) return;
    post({ type: "crew:key", key: e.key, code: e.code, ctrlKey: e.ctrlKey, shiftKey: e.shiftKey, altKey: e.altKey, metaKey: e.metaKey });
  });

  // ---------------------------------------------------------------- hints

  // An element with data-hint shows it after a long hover, in a small card under it (over it near the page's foot), as
  // Crew's own hints do: a few words, never left on the page. Moving away, a click, a key, the wheel or a scroll hides it.
  const HINT_MS = 600;
  let hintEl = null, hintFor = null, hintTimer = 0;

  function hideHint() {
    clearTimeout(hintTimer);
    hintTimer = 0;
    hintFor = null;
    if (hintEl) hintEl.hidden = true;
  }

  function showHint(t) {
    const words = t.getAttribute("data-hint");
    if (!words || !t.isConnected || !t.getClientRects().length) return; // gone, or hidden meanwhile
    if (!hintEl) {
      hintEl = doc.createElement("div");
      hintEl.className = "crew-hint";
      hintEl.setAttribute("role", "tooltip");
      doc.body.appendChild(hintEl);
    }
    hintEl.textContent = words;
    hintEl.hidden = false;
    const r = t.getBoundingClientRect();
    const w = hintEl.offsetWidth, h = hintEl.offsetHeight;
    const below = r.bottom + 6 + h <= win.innerHeight - 4;
    hintEl.style.left = `${Math.max(4, Math.min(win.innerWidth - w - 4, r.left + r.width / 2 - w / 2))}px`;
    hintEl.style.top = `${below ? r.bottom + 6 : Math.max(4, r.top - h - 6)}px`;
  }

  doc.addEventListener("pointerover", (e) => {
    const t = e.target && e.target.closest ? e.target.closest("[data-hint]") : null;
    if (t === hintFor) return;
    hideHint();
    if (!t) return;
    hintFor = t;
    hintTimer = setTimeout(() => showHint(t), HINT_MS);
  });
  doc.addEventListener("pointerout", (e) => {
    if (hintFor && !(e.relatedTarget && hintFor.contains(e.relatedTarget))) hideHint();
  });
  for (const type of ["pointerdown", "keydown", "wheel"]) doc.addEventListener(type, hideHint, true);
  win.addEventListener("scroll", hideHint, true);
  win.addEventListener("blur", hideHint);

  // ---------------------------------------------------------------- API

  function onFile(fn) {
    fns.file.push(fn);
    if (file) call(fn, file, { same: false });
  }
  function onText(fn) { fns.text.push(fn); }
  function onTheme(fn) {
    fns.theme.push(fn);
    if (theme) call(fn, theme);
  }
  function onFont(fn) { fns.font.push(fn); }

  function open(path, line) {
    if (typeof path !== "string" || !path) return;
    const m = { type: "crew:open", path };
    if (Number.isInteger(line) && line > 0) m.line = line;
    post(m);
  }

  function link(href) {
    if (isExternal(href)) post({ type: "crew:link", href: String(href).trim() });
  }

  function resolve(href) {
    return resolvePath(file ? file.path : "", href);
  }

  /**
   * An editor's new text for the file, all of it: Crew puts it in the file's document as Code's typing goes (unsaved
   * until Ctrl+S or auto-save; Code's Undo takes it back). `of` is the file it was made for (default: the one shown), so
   * an edit finished after another file arrived still goes to its own. False when that file can't be edited.
   */
  function edit(text, of) {
    const f = of || file;
    if (!f || f.readOnly || typeof text !== "string") return false;
    f.text = text;
    post({ type: "crew:edit", doc: f.doc, text });
    return true;
  }

  /** A short message in Crew's toast (error: in the failure colour). Nothing is left on the page. */
  function toast(message, error) {
    if (message) post({ type: "crew:toast", text: String(message), error: !!error });
  }

  /** The file's bytes (fetched from file.url); { fresh: true } reads the folder's copy now, never a cached one. */
  async function bytes(opts) {
    if (!file || !file.url) throw new Error("No file to read.");
    const r = await fetch(file.url, opts && opts.fresh ? { cache: "no-store" } : undefined);
    if (!r.ok) throw new Error(`The file couldn't be read (${r.status}).`);
    return r.arrayBuffer();
  }

  /** The file's text: what Crew sent (unsaved edits included), else read from file.url. */
  async function text() {
    if (!file) throw new Error("No file to read.");
    if (typeof file.text === "string") return file.text;
    const r = await fetch(file.url);
    if (!r.ok) throw new Error(`The file couldn't be read (${r.status}).`);
    const t = await r.text();
    file.text = t;
    return t;
  }

  /** Runs fn (sync or async) and puts the scroll position of `el` (default: the page) back afterwards. */
  async function keepScroll(fn, el) {
    const box = el || doc.scrollingElement || doc.documentElement;
    const top = box.scrollTop, left = box.scrollLeft;
    await fn();
    box.scrollTop = top;
    box.scrollLeft = left;
  }

  /**
   * Puts `html` in `container`, keeping the children that didn't change (same markup) and replacing only the run
   * between the unchanged start and end. A live edit re-renders one block, and images elsewhere don't reload or jump.
   */
  function morph(container, html) {
    const t = doc.createElement("template");
    t.innerHTML = html;
    const next = Array.from(t.content.childNodes);
    const old = Array.from(container.childNodes);
    let a = 0;
    while (a < old.length && a < next.length && old[a].isEqualNode(next[a])) a++;
    let b = 0;
    while (b < old.length - a && b < next.length - a && old[old.length - 1 - b].isEqualNode(next[next.length - 1 - b])) b++;
    const anchor = old[old.length - b] || null;
    for (let i = a; i < old.length - b; i++) old[i].remove();
    for (let i = a; i < next.length - b; i++) container.insertBefore(next[i], anchor);
  }

  /**
   * A binary viewer's change to its file (FigCraft's comments, kept in the .figcraft): the file's whole new bytes, and
   * opts.base the bytes they were made from. Crew writes them (all or nothing) only while the file is still that copy;
   * when another app saved it meanwhile the promise rejects with code "changed" (read the file again and redo the
   * change), else with why not. `of` is the file they're for (default: the one shown). Only when canWrite.
   */
  async function saveBytes(data, of, opts) {
    const f = of || file;
    const b = asBytes(data);
    const base = opts && asBytes(opts.base);
    if (!f || !canWrite) throw new Error("This file can't be changed here.");
    if (!b) throw new Error("Nothing to save.");
    if (!base) throw new Error("Crew can't tell which copy of the file this changes.");
    if (b.length > MAX_BYTES) return tooBig();
    await request({ type: "crew:saveBytes", doc: f.doc, bytes: b, base: await fingerprint(base) });
    return true;
  }

  /**
   * Writes a file beside the shown one, named after it: the file's name and `suffix` (".comments.json" writes
   * "plan.fig.comments.json"). For what a viewer keeps that the format has no room for (a .fig's comments). opts.base:
   * the bytes of that file the text was made from, or null when there was none. As for saveBytes, Crew writes only
   * while the file is still that copy; else the promise rejects with code "changed" (read it again and redo).
   */
  async function writeSidecar(suffix, text, of, opts) {
    const f = of || file;
    if (!f || !canWrite) throw new Error("This file can't be changed here.");
    if (!/^(?:\.[a-z0-9][a-z0-9_-]*)+$/.test(String(suffix || "")) || String(suffix).length > 40) throw new Error("Not a file name.");
    if (typeof text !== "string") throw new Error("Nothing to save.");
    if (!opts || opts.base === undefined) throw new Error("Crew can't tell which copy of the file this changes.");
    const base = opts.base === null ? NO_FILE : await fingerprint(asBytes(opts.base) || new Uint8Array(0));
    await request({ type: "crew:sidecar", doc: f.doc, suffix: String(suffix), text, base });
    return true;
  }

  /** Saves bytes where the user picks (an export), `name` suggested: { saved, name } (saved false: they cancelled). */
  function saveAs(name, data) {
    const b = asBytes(data);
    if (!b) return Promise.reject(new Error("Nothing to save."));
    if (b.length > MAX_BYTES) return tooBig();
    return request({ type: "crew:saveAs", name: String(name || "export"), bytes: b }).then((r) => ({ saved: r.saved === true, name: str(r.name) }));
  }

  /** Puts text in Ask Claude's box (not sent: the user reads it and sends). False when Crew has no Ask Claude here. */
  function ask(text) {
    if (!canAsk || !text) return false;
    post({ type: "crew:ask", text: String(text) });
    return true;
  }

  /**
   * Asks Crew about the file's database (a viewer whose meta.json says "database": true): resolves with the answer's
   * data, rejects with why not. `op`: info, schema ({refresh}), rows ({schema, table, order, desc, where, limit,
   * offset}), preview / apply ({schema, table, edits, prod}), choose (the file's run configurations open).
   */
  function sql(op, args) {
    if (!file) return Promise.reject(new Error("No file yet."));
    return request({ type: "crew:sql", doc: file.doc, op: String(op), args: args || {} }).then((r) => r.data);
  }

  /**
   * Asks Crew to send HTTP for the page (a viewer whose meta.json says "http": true, the Postman viewer): resolves with
   * the answer's data, rejects with why not. `op`: send ({method, url, headers: [{key, value}], body or body64,
   * timeout, redirects, ssl} → {status, reason, headers, body64, size, ms, url, truncated, error}), environments (the
   * Postman environments beside the file and above it → [{path, text}]).
   */
  function http(op, args) {
    if (!file) return Promise.reject(new Error("No file yet."));
    const timeout = args && Number.isFinite(args.timeout) ? args.timeout : 30000;
    return request({ type: "crew:http", doc: file.doc, op: String(op), args: args || {} }, Math.min(timeout, 300000) + 15000).then((r) => r.data);
  }

  /**
   * Asks Crew about the file's component (a viewer whose meta.json says "component": true): resolves with the answer's
   * data, rejects with why not. `op`: open (its project's server, started → {url, file, prefix, root, component,
   * example}), write / add ({text}) / fix ({state, error}) (Claude writes the example), read → {text}, save ({text}),
   * status ({text, warn}: the file view's foot).
   */
  function component(op, args, timeout) {
    if (!file) return Promise.reject(new Error("No file yet."));
    return request({ type: "crew:component", doc: file.doc, op: String(op), args: args || {} }, timeout || 30000).then((r) => r.data);
  }

  /** A command of the viewer's (meta.json "commands") picked in Crew's menus: fn(id). */
  function onCommand(fn) { fns.command.push(fn); }

  /** A "timing:" line in crew.log (how long the viewer took to open or draw something heavy). */
  function timing(text) {
    if (text) post({ type: "crew:timing", text: String(text).slice(0, 300) });
  }

  // ---------------------------------------------------------------- the middle button pans

  // As the designer's canvas: hold the middle button and drag, a closed hand shows and the page (or the scrolling box
  // under the pointer) follows it, up, down and sideways. Viewers that pan by themselves (the picture and design
  // viewers) keep theirs: their stages are skipped.
  const OWN_PAN = ".cz-stage, .dv, [data-crew-pan='own']";
  function scroller(el) {
    for (let e = el; e && e !== doc.body && e !== doc.documentElement; e = e.parentElement) {
      const st = win.getComputedStyle(e);
      if (scrolls(st.overflowY, e.scrollHeight, e.clientHeight) || scrolls(st.overflowX, e.scrollWidth, e.clientWidth)) return e;
    }
    return doc.scrollingElement || doc.documentElement;
  }
  let pan = null;
  const endPan = () => {
    if (!pan) return;
    if (doc.documentElement.hasPointerCapture && doc.documentElement.hasPointerCapture(pan.id)) doc.documentElement.releasePointerCapture(pan.id);
    pan = null;
    doc.documentElement.classList.remove("crew-panning");
  };
  // Pointer events, caught first (a viewer's own pointer handlers never see the middle button's press).
  doc.addEventListener("pointerdown", (e) => {
    if (e.button !== 1 || !(e.target instanceof win.Element) || e.target.closest(OWN_PAN)) return;
    e.preventDefault(); // no autoscroll circle
    e.stopPropagation();
    const box = scroller(e.target);
    pan = { id: e.pointerId, box, from: { x: e.clientX, y: e.clientY }, start: { left: box.scrollLeft, top: box.scrollTop } };
    doc.documentElement.setPointerCapture(e.pointerId); // keeps following outside the page
    doc.documentElement.classList.add("crew-panning");
  }, true);
  doc.addEventListener("pointermove", (e) => {
    if (!pan || e.pointerId !== pan.id) return;
    if (!(e.buttons & 4)) { endPan(); return; } // released where we didn't hear it
    e.preventDefault();
    const p = panned(pan.start, pan.from, { x: e.clientX, y: e.clientY });
    pan.box.scrollLeft = p.left;
    pan.box.scrollTop = p.top;
  }, true);
  doc.addEventListener("pointerup", (e) => { if (pan && e.button === 1) { e.preventDefault(); e.stopPropagation(); endPan(); } }, true);
  doc.addEventListener("pointercancel", endPan, true);
  for (const type of ["mousedown", "mouseup", "auxclick"])
    doc.addEventListener(type, (e) => { if (e.button === 1 && (pan || type !== "mousedown" || !(e.target instanceof win.Element) || !e.target.closest(OWN_PAN))) e.preventDefault(); }, true);
  win.addEventListener("blur", endPan);

  function ready() { post({ type: "crew:ready" }); }
  // After the page's own scripts (they register onFile) have run.
  if (doc.readyState === "loading") doc.addEventListener("DOMContentLoaded", ready, { once: true });
  else setTimeout(ready, 0);

  Object.assign(api, { onFile, onText, onTheme, onFont, open, link, resolve, follow, bytes, text, edit, toast, fail, clearFail, keepScroll, morph, hideHint,
    saveBytes, writeSidecar, saveAs, ask, timing, sql, http, component, onCommand });
  // Live getters: Object.assign would copy today's values (null) instead.
  return Object.defineProperties(api, {
    file: { get: () => file, enumerable: true },
    view: { get: () => view, enumerable: true },
    readOnly: { get: () => !file || file.readOnly, enumerable: true },
    theme: { get: () => theme, enumerable: true },
    fontSize: { get: () => fontSize, enumerable: true },
    user: { get: () => user, enumerable: true },
    canWrite: { get: () => !!file && canWrite, enumerable: true },
    canAsk: { get: () => !!file && canAsk, enumerable: true },
  });
});
