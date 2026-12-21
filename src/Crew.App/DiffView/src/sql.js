// A .sql file's suggestions from its run configuration's database (Crew reads the tables, their columns and foreign
// keys: Crew.Core SqlSchema): tables after FROM / JOIN / UPDATE / INTO, a table's columns after its name or alias and
// a dot, a whole join from a foreign key after JOIN ("orders o ON o.user_id = u.id"), the condition after ON, and
// the columns of the statement's tables anywhere else. Plain logic; main.js asks Crew and shows the list.
// Tested with `node --test tests/diffview`.

/** Words that end a table's alias: `FROM users WHERE` has no alias. */
const NOT_ALIAS = new Set(['where', 'join', 'inner', 'left', 'right', 'full', 'outer', 'cross', 'natural', 'on', 'using',
  'group', 'order', 'having', 'limit', 'offset', 'union', 'except', 'intersect', 'set', 'values', 'select', 'as', 'and',
  'or', 'not', 'returning', 'window', 'fetch', 'for', 'lateral', 'straight_join', 'into', 'default', 'with']);

/** Short aliases that are SQL words: never given to a table. */
const RESERVED = new Set(['as', 'at', 'by', 'do', 'go', 'if', 'in', 'is', 'no', 'of', 'on', 'or', 'to', 'all', 'and',
  'any', 'asc', 'end', 'for', 'key', 'not', 'set', 'top', 'use', 'desc', 'from', 'full', 'into', 'join', 'left', 'like',
  'null', 'over', 'then', 'user', 'view', 'when', 'with']);

const NAME = String.raw`(?:"[^"]+"|\x60[^\x60]+\x60|\[[^\]]+\]|[A-Za-z_][\w$]*)`;
const QUALIFIED = String.raw`${NAME}(?:\s*\.\s*${NAME})*`;

/** A name without its quotes (`"Users"`, `[dbo]`, backticks). */
export function bare(name) {
  const n = name.trim();
  if (/^".*"$|^`.*`$|^\[.*\]$/.test(n)) return n.slice(1, -1);
  return n;
}

/** The statement the caret is in: from the `;` before it to the `;` after it (quotes and comments are not looked at). */
export function statementAt(text, offset) {
  const start = text.lastIndexOf(';', offset - 1) + 1;
  const end = text.indexOf(';', offset);
  return { text: text.slice(start, end < 0 ? text.length : end), offset: offset - start };
}

/** The tables a statement reads or writes, each with its alias (`FROM users u`, `JOIN public.orders AS o`). */
export function tablesIn(statement) {
  const found = [];
  const re = new RegExp(String.raw`\b(?:from|join|update|into)\s+(${QUALIFIED})(?:\s+(?:as\s+)?(${NAME}))?`, 'gi');
  let m;
  while ((m = re.exec(statement))) {
    const parts = m[1].split('.').map(bare);
    const table = parts[parts.length - 1];
    const schema = parts.length > 1 ? parts[parts.length - 2] : '';
    const word = m[2] ? bare(m[2]) : '';
    const alias = word && !NOT_ALIAS.has(word.toLowerCase()) ? word : '';
    found.push({ table, schema, alias, at: m.index });
    // FROM a, b: the tables after commas too.
    const rest = statement.slice(re.lastIndex);
    const list = new RegExp(String.raw`^\s*,\s*(${QUALIFIED})(?:\s+(?:as\s+)?(${NAME}))?`, 'i');
    let tail = rest;
    let more;
    while (m[0].toLowerCase().startsWith('from') && (more = list.exec(tail))) {
      const p = more[1].split('.').map(bare);
      const w = more[2] ? bare(more[2]) : '';
      found.push({ table: p[p.length - 1], schema: p.length > 1 ? p[p.length - 2] : '', alias: w && !NOT_ALIAS.has(w.toLowerCase()) ? w : '', at: statement.length - tail.length + more.index });
      tail = tail.slice(more[0].length);
    }
  }
  return found;
}

/** What the caret follows: a table's place (after FROM, JOIN …), a join's ON, `name.` (a member), or anywhere else. */
export function placeBefore(before) {
  const member = new RegExp(String.raw`(${NAME})\s*\.\s*([\w$]*)$`).exec(before);
  if (member) return { kind: 'member', object: bare(member[1]), typed: member[2] };
  const word = /([\w$]*)$/.exec(before)[1];
  const head = before.slice(0, before.length - word.length);
  const last = /([A-Za-z_]+)\s*$/.exec(head)?.[1]?.toLowerCase();
  if (last === 'join') return { kind: 'join', typed: word };
  if (last === 'from' || last === 'update' || last === 'into' || last === 'table') return { kind: 'table', typed: word };
  if (/,\s*$/.test(head) && /\bfrom\s+[^;]*$/i.test(head) && !/\b(?:where|join|on|group|order|having|limit)\b[^;]*$/i.test(head.slice(head.search(/\bfrom\b[^;]*$/i)))) return { kind: 'table', typed: word };
  if (last === 'on' || ((last === 'and' || last === 'or') && /\bon\b[^;]*$/i.test(head) && !/\bwhere\b[^;]*$/i.test(head))) return { kind: 'on', typed: word };
  // Right after a joined table (and its alias): the ON that links it, before "on" is typed.
  const joined = new RegExp(String.raw`\bjoin\s+(${QUALIFIED})(?:\s+(?:as\s+)?(${NAME}))?\s+$`, 'i').exec(head);
  if (joined && !(joined[2] && NOT_ALIAS.has(bare(joined[2]).toLowerCase())) && 'on'.startsWith(word.toLowerCase())) return { kind: 'joined', typed: word };
  return { kind: 'any', typed: word };
}

/** A table's short alias: its words' first letters (order_items → oi), not one already used nor an SQL word. */
export function aliasFor(table, used) {
  const words = table.replace(/([a-z0-9])([A-Z])/g, '$1_$2').split(/[_\s-]+/).filter(Boolean);
  let base = words.map((w) => w[0]).join('').toLowerCase() || 't';
  if (!/^[a-z_]/.test(base)) base = 't' + base;
  const taken = (a) => used.has(a.toLowerCase()) || RESERVED.has(a);
  if (!taken(base)) return base;
  if (words.length === 1 && words[0].length > 1 && !taken(words[0].slice(0, 2).toLowerCase())) return words[0].slice(0, 2).toLowerCase();
  for (let i = 2; ; i++) if (!taken(base + i)) return base + i;
}

const same = (a, b) => a.toLowerCase() === b.toLowerCase();

/** The schema's table named `name` (any case; `schema` when given). */
function tableOf(schema, name, inSchema = '') {
  return schema.tables.find((t) => same(t.name, name) && (!inSchema || same(t.schema, inSchema)))
    ?? schema.tables.find((t) => same(t.name, name));
}

/** How a statement's table is written in a condition: its alias, else its name. */
const refOf = (t) => t.alias || t.table;

/**
 * The suggestions at `offset` in `text` from `schema` ({tables: [{name, schema, columns}], keys: [{table, column,
 * refTable, refColumn}]}): items of {label, kind, detail, insertText, filterText, group} (group 0 first), and what
 * is typed before the caret.
 */
export function suggestSql(text, offset, schema) {
  if (!schema?.tables?.length) return { items: [], typed: '', kind: '' };
  const st = statementAt(text, offset);
  const before = st.text.slice(0, st.offset);
  const place = placeBefore(before);
  const used = tablesIn(st.text);
  const items = [];
  const columnsOf = (t, ref, group) => {
    for (const c of t.columns) items.push({ label: c, kind: 'field', detail: ref && !same(ref, t.name) ? `${t.name} (${ref})` : t.name, group });
  };
  const keys = schema.keys ?? [];

  if (place.kind === 'member') {
    const hit = used.find((u) => u.alias && same(u.alias, place.object)) ?? used.find((u) => same(u.table, place.object));
    const t = hit ? tableOf(schema, hit.table, hit.schema) : tableOf(schema, place.object);
    if (t) columnsOf(t, hit?.alias, 0);
    else for (const s of schema.tables.filter((x) => same(x.schema, place.object))) items.push({ label: s.name, kind: 'class', detail: s.schema, group: 0 });
    return { items, typed: place.typed, kind: place.kind };
  }

  const earlier = used.filter((u) => u.at < st.offset - place.typed.length);
  const tables = () => {
    for (const t of schema.tables) items.push({ label: t.name, kind: 'class', detail: `${t.columns.length} columns${t.schema ? ' · ' + t.schema : ''}`, group: 1 });
  };

  if (place.kind === 'join') {
    // A whole join for each foreign key between a table already in the statement and another one.
    const aliases = new Set(used.map((u) => (u.alias || u.table).toLowerCase()));
    const seen = new Set();
    for (const u of earlier) {
      for (const k of keys) {
        const out = same(k.table, u.table);
        const into = same(k.refTable, u.table);
        if (!out && !into) continue;
        const other = out ? k.refTable : k.table;
        const alias = aliasFor(other, aliases);
        const cond = out ? `${alias}.${k.refColumn} = ${refOf(u)}.${k.column}` : `${alias}.${k.column} = ${refOf(u)}.${k.refColumn}`;
        const label = `${other} ${alias} ON ${cond}`;
        if (seen.has(label)) continue;
        seen.add(label);
        items.push({ label, kind: 'snippet', detail: out ? `${u.table}.${k.column} → ${other}` : `${other}.${k.column} → ${u.table}`, filterText: other, insertText: label, group: 0 });
      }
    }
    tables();
    return { items, typed: place.typed, kind: place.kind };
  }

  if (place.kind === 'table') {
    tables();
    return { items, typed: place.typed, kind: place.kind };
  }

  // The table just joined, with each earlier one it has a foreign key with: the conditions that link them.
  const conditions = () => {
    const joined = earlier[earlier.length - 1];
    const found = [];
    if (!joined) return found;
    for (const u of earlier.slice(0, -1)) {
      for (const k of keys) {
        let cond = null;
        if (same(k.table, joined.table) && same(k.refTable, u.table)) cond = `${refOf(joined)}.${k.column} = ${refOf(u)}.${k.refColumn}`;
        else if (same(k.refTable, joined.table) && same(k.table, u.table)) cond = `${refOf(joined)}.${k.refColumn} = ${refOf(u)}.${k.column}`;
        if (cond && !found.includes(cond)) found.push(cond);
      }
    }
    return found;
  };

  if (place.kind === 'joined') {
    // `JOIN content ` → `ON content.user_id = user.id`.
    for (const cond of conditions()) items.push({ label: `ON ${cond}`, kind: 'snippet', detail: 'foreign key', filterText: 'on', insertText: `ON ${cond}`, group: 0 });
    return { items, typed: place.typed, kind: place.kind };
  }

  if (place.kind === 'on') {
    for (const cond of conditions()) items.push({ label: cond, kind: 'snippet', detail: 'foreign key', filterText: cond, insertText: cond, group: 0 });
  }

  // Anywhere else: the statement's tables' columns (by alias when there's one), then the aliases and tables.
  for (const u of used) {
    const t = tableOf(schema, u.table, u.schema);
    if (t) columnsOf(t, u.alias, 1);
    if (u.alias) items.push({ label: u.alias, kind: 'variable', detail: u.table, group: 1 });
  }
  if (place.typed) tables();
  return { items, typed: place.typed, kind: place.kind };
}
