/*
 * Crew's menu for viewer pages (right-click, the menu key): one look and behaviour for every viewer (the SQL
 * viewer's tables, the Postman viewer's tree). Items are buttons with an icon, a label and a key; "-" is a line; an
 * action that loses work asks in the menu itself (confirm), never a dialog; a submenu takes the menu's place (show).
 * Arrow keys move, Escape closes, a click outside closes. Styles: .crew-menu in crew-handler.css.
 *
 *   CrewMenu.open(x, y, items, { label, head, pick(id, fmt), close() })
 *   item: { id, label, icon, key, danger, disabled, more (a submenu: ›), formats: ["csv", …] (small buttons) } or "-"
 *   CrewMenu.show(items, head)       another list in its place (a submenu, its Back an item of its own)
 *   CrewMenu.confirm({ text, note, button, danger }, run)
 *   CrewMenu.close()
 */
(function (root, factory) {
  const api = factory();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.CrewMenu = api;
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";
  const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
  let el = null, pick = null, onClose = null, run = null, at = { x: 0, y: 0 };

  /** The menu's HTML for a list of items. */
  function html(items, head) {
    return (head ? `<div class="mh">${esc(head)}</div>` : "") + items.map((it) => {
      if (it === "-") return `<div class="ml" role="separator"></div>`;
      const ico = `<span class="crew-ico" aria-hidden="true">${it.icon || ""}</span>`;
      if (it.formats) {
        return `<div class="mi fm" role="none">${ico}<span class="l">${esc(it.label)}</span><span class="fmts">`
          + it.formats.map((f) => `<button type="button" role="menuitem" data-id="${esc(it.id)}" data-fmt="${esc(f)}">${esc(String(f).toUpperCase())}</button>`).join("") + `</span></div>`;
      }
      const end = it.more ? `<span class="k crew-ico" aria-hidden="true">&#xE76C;</span>` : it.key ? `<span class="k">${esc(it.key)}</span>` : "";
      return `<button type="button" class="mi${it.danger ? " danger" : ""}${it.on ? " on" : ""}" role="menuitem" data-id="${esc(it.id)}"${it.disabled ? " disabled" : ""}`
        + `${it.indent ? ` style="padding-left:${10 + it.indent * 14}px"` : ""}>${ico}<span class="l">${esc(it.label)}</span>${end}</button>`;
    }).join("");
  }

  function ensure() {
    if (el) return el;
    el = document.createElement("div");
    el.className = "crew-menu";
    el.setAttribute("role", "menu");
    el.tabIndex = -1;
    el.hidden = true;
    document.body.appendChild(el);
    el.addEventListener("click", (e) => {
      const b = e.target.closest("button");
      if (!b || b.disabled) return;
      if (b.dataset.confirm) { const go = run; close(); if (go) go(); return; }
      if (b.dataset.keep !== undefined) { close(); return; }
      if (pick) pick(b.dataset.id, b.dataset.fmt);
    });
    el.addEventListener("keydown", (e) => {
      const items = [...el.querySelectorAll("button:not([disabled])")];
      const i = items.indexOf(document.activeElement);
      if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); close(); }
      else if (e.key === "ArrowDown" || e.key === "ArrowUp") {
        e.preventDefault();
        const n = items.length;
        if (n) items[(i + (e.key === "ArrowDown" ? 1 : n - 1) + n) % n].focus();
      }
    });
    document.addEventListener("pointerdown", (e) => { if (!el.hidden && !el.contains(e.target)) close(); }, true);
    window.addEventListener("blur", close);
    return el;
  }

  /** Puts the menu at a point, kept inside the page, its first item focused. */
  function place(x, y) {
    el.hidden = false;
    el.style.left = "0px";
    el.style.top = "0px";
    const r = el.getBoundingClientRect();
    el.style.left = Math.max(4, Math.min(x, innerWidth - r.width - 4)) + "px";
    el.style.top = Math.max(4, Math.min(y, innerHeight - r.height - 4)) + "px";
    at = { x, y };
    (el.querySelector("button:not([disabled])") || el).focus();
  }

  function open(x, y, items, opts) {
    ensure();
    if (!el.hidden) close();
    opts = opts || {};
    pick = opts.pick || null;
    onClose = opts.close || null;
    run = null;
    el.setAttribute("aria-label", opts.label || "Menu");
    el.innerHTML = html(items, opts.head);
    place(x, y);
  }

  function show(items, head) {
    if (!el || el.hidden) return;
    el.innerHTML = html(items, head);
    place(at.x, at.y);
  }

  /** The menu turned into its own confirm, where it was: the action's words, then it and Keep. */
  function confirm(c, go) {
    if (!el || el.hidden) return;
    el.innerHTML = `<div class="mc"><p>${esc(c.text)}</p>${c.note ? `<p class="note">${esc(c.note)}</p>` : ""}`
      + `<div class="btns"><button type="button" class="crew-btn ${c.danger ? "danger" : "primary"}" data-confirm="1">${esc(c.button)}</button>`
      + `<button type="button" class="crew-btn" data-keep>Keep</button></div></div>`;
    run = go;
    place(at.x, at.y);
    el.querySelector("[data-keep]").focus();
  }

  function close() {
    if (!el || el.hidden) return;
    el.hidden = true;
    el.innerHTML = "";
    run = null;
    const done = onClose;
    onClose = null;
    if (done) done();
  }

  return { open, show, confirm, close, html, get isOpen() { return !!el && !el.hidden; } };
});
