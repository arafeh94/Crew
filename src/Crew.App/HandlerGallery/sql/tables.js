// The SQL package's table list: several tables picked at once (Ctrl+click, Shift+click) and the right-click menu's
// choices for them (copy, export, duplicate, rename, truncate, drop), with the words of their confirms. Crew runs the
// changes (Crew.Core SqlTables) only after the page's confirm. Plain logic, no DOM: tested with `node --test tests/handlers`.
(function (root, make) {
  const api = make();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.CrewSqlTables = api;
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  /**
   * The tables picked after a click on `key`: alone (a plain click), added or taken away (Ctrl), or every one from the
   * last plain or Ctrl click to it (Shift; Ctrl+Shift adds them). `order`: the keys as the list shows them now.
   */
  function pick(was, key, mods, order) {
    const m = mods || {};
    const keys = new Set(was && was.keys);
    const anchor = was && was.anchor;
    if (m.shift && anchor && order.includes(anchor) && order.includes(key)) {
      const [a, b] = [order.indexOf(anchor), order.indexOf(key)].sort((x, y) => x - y);
      const range = order.slice(a, b + 1);
      return { keys: new Set(m.ctrl ? [...keys, ...range] : range), anchor };
    }
    if (m.ctrl) {
      if (keys.has(key)) keys.delete(key);
      else keys.add(key);
      return { keys, anchor: key };
    }
    return { keys: new Set([key]), anchor: key };
  }

  /** A name the database doesn't have yet: users_copy, users_copy_2 … (`taken`: its tables' names). */
  function freeName(taken, name, suffix = "_copy") {
    const has = new Set([...taken].map((n) => String(n).toLowerCase()));
    let next = name + suffix;
    for (let n = 2; has.has(next.toLowerCase()); n++) next = `${name}${suffix}_${n}`;
    return next;
  }

  /** A name as the engine writes it: bare when it's plain lower case, else quoted. */
  function quote(engine, n) {
    if (/^[a-z_][a-z0-9_$]*$/.test(n)) return n;
    if (engine === "MySql") return "`" + n.replace(/`/g, "``") + "`";
    if (engine === "SqlServer") return "[" + n.replace(/]/g, "]]") + "]";
    return '"' + n.replace(/"/g, '""') + '"';
  }

  /** A table's name with its schema where the engine needs it (not MySQL's, not SQLite's main). */
  function fullName(engine, t) {
    const own = t.schema && engine !== "MySql" && !(engine === "Sqlite" && t.schema === "main") && !(engine === "PostgreSql" && t.schema === "public");
    return (own ? quote(engine, t.schema) + "." : "") + quote(engine, t.name);
  }

  /** A first look at a table, to paste into the file. */
  function selectSql(engine, t, limit = 100) {
    return engine === "SqlServer" ? `SELECT TOP ${limit} * FROM ${fullName(engine, t)};` : `SELECT * FROM ${fullName(engine, t)} LIMIT ${limit};`;
  }

  /**
   * The menu for the tables picked: its items in order ("-" a line between groups). A change is off on a read-only
   * database; a view can't be copied or emptied. `info`: {readOnly}.
   */
  function menu(picked, info) {
    const one = picked.length === 1;
    const views = picked.some((t) => t.view);
    const ro = !!(info && info.readOnly);
    const items = [];
    if (one) items.push({ id: "data", label: "Data", icon: "\uE7C3" }, { id: "structure", label: "Structure", icon: "\uE8FD" }, "-");
    items.push({ id: "copyName", label: one ? "Copy name" : "Copy names", icon: "\uE8C8" });
    if (one) items.push({ id: "copySelect", label: "Copy SELECT", icon: "\uE943" });
    items.push({ id: "export", label: "Export", icon: "\uEDE1", formats: ["csv", "json", "sql"] }, "-");
    items.push({ id: "duplicate", label: "Duplicate", icon: "\uE710", disabled: ro || views });
    items.push({ id: "duplicate-empty", label: "Duplicate empty", icon: "\uE710", disabled: ro || views });
    if (one) items.push({ id: "rename", label: "Rename", icon: "\uE8AC", disabled: ro });
    items.push("-");
    items.push({ id: "truncate", label: "Truncate", icon: "\uE894", danger: true, disabled: ro || views });
    items.push({ id: "drop", label: "Drop", icon: "\uE74D", danger: true, disabled: ro });
    return items;
  }

  const what = (picked) => (picked.length === 1 ? picked[0].name : picked.every((t) => t.view) ? `${picked.length} views` : `${picked.length} tables`);

  /**
   * The words of an action's confirm, or null when it needs none: truncate and drop always ask; on Prod every change
   * does. `info`: {prod, name}.
   */
  function confirmOf(action, picked, info) {
    const prod = !!(info && info.prod);
    const note = prod ? `Runs on Prod · ${info.name}` : "";
    const w = what(picked);
    if (action === "truncate") return { text: `Empty ${w}? Every row goes.`, button: "Truncate", danger: true, note };
    if (action === "drop") return { text: `Drop ${w}? It can't be undone.`, button: "Drop", danger: true, note };
    if (!prod) return null;
    if (action === "rename") return { text: `Rename ${w}?`, button: "Rename", danger: true, note };
    if (action === "duplicate" || action === "duplicate-empty") return { text: `Duplicate ${w}?`, button: "Duplicate", danger: true, note };
    return null;
  }

  /** The toast after an action: what was done, and the first failure. */
  function summary(action, picked, r) {
    const done = r.done || 0;
    const failed = r.failed || [];
    const verb = { duplicate: "Duplicated", "duplicate-empty": "Duplicated", rename: "Renamed", truncate: "Emptied", drop: "Dropped" }[action] || "Done";
    const n = done === 1 ? (picked.length === 1 ? picked[0].name : "1 table") : `${done} tables`;
    if (!failed.length) return { text: action === "rename" ? `Renamed to ${picked[0].to}.` : `${verb} ${n}.`, error: false };
    const first = `${failed[0].table ? failed[0].table + ": " : ""}${failed[0].error}`;
    return { text: done ? `${verb} ${n}; ${failed.length} failed. ${first}` : first, error: true };
  }

  return { pick, freeName, quote, fullName, selectSql, menu, confirmOf, summary };
});
