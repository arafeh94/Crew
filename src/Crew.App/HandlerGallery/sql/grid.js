// The SQL package's table edits: a page of a table's rows, and what was changed in it before Apply (cells, new rows,
// rows to delete). Nothing reaches the database until Apply: then Crew runs the changes in one transaction, each update
// and delete on exactly one row found by its primary key (Crew.Core SqlBrowse). Plain logic, no DOM: tested with
// `node --test tests/handlers`.
(function (root, make) {
  const api = make();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.CrewSqlGrid = api;
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  /**
   * A page's pending changes. `columns`: the page's column names; `rows`: its rows (arrays of text or null);
   * `key`: the primary key's columns (none: the table can't be edited, only added to).
   */
  function create(columns, rows, key) {
    const cols = columns.slice();
    const keyIdx = (key || []).map((k) => cols.indexOf(k)).filter((i) => i >= 0);
    const changed = new Map(); // row index → Map(column index → new value)
    const deleted = new Set(); // row indexes
    const added = []; // { id, values: (text|null|undefined)[] }: undefined is the column's default
    let nextId = 1;

    const editable = keyIdx.length > 0 && keyIdx.length === (key || []).length;
    const original = (r, c) => (rows[r] ? rows[r][c] : undefined);

    return {
      editable,
      /** A cell's value now: its change, else what was read. */
      value(r, c) {
        const m = changed.get(r);
        return m && m.has(c) ? m.get(c) : original(r, c);
      },
      isChanged(r, c) { return !!changed.get(r)?.has(c); },
      isDeleted(r) { return deleted.has(r); },
      /** Changes a read row's cell (back to what was read: no longer a change). False when the row can't be changed. */
      set(r, c, v) {
        if (!editable || deleted.has(r) || !rows[r] || c < 0 || c >= cols.length) return false;
        const m = changed.get(r) || new Map();
        if (v === original(r, c)) m.delete(c);
        else m.set(c, v);
        if (m.size) changed.set(r, m);
        else changed.delete(r);
        return true;
      },
      /** Marks a read row to delete, or keeps it again. */
      toggleDelete(r) {
        if (!editable || !rows[r]) return false;
        if (deleted.has(r)) deleted.delete(r);
        else { deleted.add(r); changed.delete(r); }
        return true;
      },
      /** A new row (every column its default until set): its id. */
      add() {
        const row = { id: nextId++, values: cols.map(() => undefined) };
        added.push(row);
        return row.id;
      },
      added() { return added.map((a) => ({ id: a.id, values: a.values.slice() })); },
      setNew(id, c, v) {
        const a = added.find((x) => x.id === id);
        if (!a || c < 0 || c >= cols.length) return false;
        a.values[c] = v;
        return true;
      },
      removeNew(id) {
        const i = added.findIndex((x) => x.id === id);
        if (i >= 0) added.splice(i, 1);
        return i >= 0;
      },
      /** How many changes there are: each changed row, row to delete and new row counts once. */
      count() { return changed.size + deleted.size + added.length; },
      clear() { changed.clear(); deleted.clear(); added.length = 0; },
      /**
       * The changes as Crew applies them: deletes, then updates, then inserts, in the rows' order. Each
       * {kind, key: {column: value}, values: {column: value}}: an update's values are only its changed cells; an
       * insert's only the cells given (the rest take their defaults).
       */
      list() {
        const keyOf = (r) => Object.fromEntries(keyIdx.map((c) => [cols[c], original(r, c) ?? null]));
        const out = [];
        for (const r of [...deleted].sort((a, b) => a - b)) out.push({ kind: "delete", key: keyOf(r), values: {} });
        for (const r of [...changed.keys()].sort((a, b) => a - b)) {
          const values = {};
          for (const [c, v] of changed.get(r)) values[cols[c]] = v;
          out.push({ kind: "update", key: keyOf(r), values });
        }
        for (const a of added) {
          const values = {};
          a.values.forEach((v, c) => { if (v !== undefined) values[cols[c]] = v; });
          out.push({ kind: "insert", key: {}, values });
        }
        return out;
      },
    };
  }

  /**
   * A WHERE that finds rows whose column equals a value (a foreign key's link to the rows it points at): the column
   * quoted for the engine, the value as a string literal (every engine compares it with a number or a date).
   */
  function whereEquals(engine, column, value) {
    const e = String(engine || "").toLowerCase();
    const q = e.startsWith("mysql") ? "`" + column.replace(/`/g, "``") + "`"
      : e.startsWith("sqlserver") ? "[" + column.replace(/]/g, "]]") + "]"
      : '"' + column.replace(/"/g, '""') + '"';
    return value === null || value === undefined ? `${q} IS NULL` : `${q} = '${String(value).replace(/'/g, "''")}'`;
  }

  /** The kind of value a column holds, from its type: number, bool, date, json or text (how a cell lines up and edits). */
  function kindOf(type) {
    const t = String(type || "").toLowerCase();
    if (/^(tiny|small|medium|big)?int|^integer|^serial|^bigserial|^smallserial|^numeric|^decimal|^real|^double|^float|^money|^number/.test(t)) return "number";
    if (/^bool|^bit$/.test(t)) return "bool";
    if (/date|time/.test(t)) return "date";
    if (/json/.test(t)) return "json";
    return "text";
  }

  return { create, whereEquals, kindOf };
});
