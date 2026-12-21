// The SQL package's suggestions, hovers and checks for .sql files in Crew's code view. Crew loads this file into the
// code page (meta.json "completion") and hands it the file's text, the caret and the file's database (its SQL run
// configuration's tables, columns with their types and keys, and foreign keys; Crew.Core SqlSchema). Tables a script
// makes itself (CREATE TABLE / CREATE VIEW / ALTER TABLE … ADD) count too, so a file with no database still helps.
//
// It reads SQL as SQL: a tokenizer (strings, quoted names, comments, $$ bodies), statements, query blocks (each
// subquery its own, WITH tables and derived tables with the columns they give), and the clause the caret is in. From
// that it suggests what fits there: tables and whole joins (from foreign keys, else guessed from *_id names), the ON
// that links a join, columns qualified only when needed, the columns of an INSERT and their VALUES, SET's columns,
// functions of the engine, data types, the keywords that can follow; in the file's own keyword case.
// Plain logic, no DOM: tested with `node --test tests/handlers`.
(function (root, make) {
  const api = make();
  if (typeof module === "object" && module.exports) module.exports = api;
  else {
    root.CrewSqlComplete = api;
    // Crew's code page loads this file for the sql language and waits for it here (by this script's own URL).
    const me = typeof document !== "undefined" ? document.currentScript : null;
    if (me && typeof root.crewCompletion === "function") root.crewCompletion(me.src, api);
  }
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  // ---------------------------------------------------------------- words

  const CLAUSES = new Set(["select", "from", "where", "group", "having", "order", "limit", "offset", "fetch", "join", "on", "using",
    "set", "values", "into", "update", "delete", "insert", "returning", "union", "except", "intersect", "window", "qualify", "top"]);
  /** Words that are never a table's alias (`FROM users WHERE`). */
  const NOT_ALIAS = new Set(["where", "join", "inner", "left", "right", "full", "outer", "cross", "natural", "on", "using", "group", "order",
    "having", "limit", "offset", "union", "except", "intersect", "set", "values", "select", "as", "and", "or", "not", "returning", "window",
    "fetch", "for", "lateral", "straight_join", "into", "default", "with", "when", "then", "else", "end", "qualify", "tablesample", "partition",
    "pivot", "unpivot", "go", "lock", "nolock", "force", "ignore", "use", "only"]);
  /** Short words never given as an alias. */
  const RESERVED = new Set(["as", "at", "by", "do", "go", "if", "in", "is", "no", "of", "on", "or", "to", "all", "and", "any", "asc", "end",
    "for", "key", "not", "set", "top", "use", "desc", "from", "full", "into", "join", "left", "like", "null", "over", "then", "user", "view",
    "when", "with", "case", "else", "cast", "table", "order", "group", "limit"]);
  const AGGREGATES = new Set(["count", "sum", "avg", "min", "max", "string_agg", "array_agg", "group_concat", "json_agg", "jsonb_agg",
    "json_object_agg", "bool_and", "bool_or", "every", "stddev", "variance", "listagg", "median", "percentile_cont", "percentile_disc"]);

  const COMMON_FUNCS = [
    ["count", "count(*) · rows; count(x) · non-NULL x"], ["sum", "sum(x)"], ["avg", "avg(x)"], ["min", "min(x)"], ["max", "max(x)"],
    ["coalesce", "coalesce(a, b, …) · the first non-NULL"], ["nullif", "nullif(a, b) · NULL when a = b"], ["cast", "cast(x AS type)"],
    ["lower", "lower(text)"], ["upper", "upper(text)"], ["length", "length(text)"], ["trim", "trim(text)"], ["ltrim", "ltrim(text)"],
    ["rtrim", "rtrim(text)"], ["substring", "substring(text, from, for)"], ["replace", "replace(text, from, to)"], ["round", "round(x, digits)"],
    ["abs", "abs(x)"], ["ceil", "ceil(x)"], ["floor", "floor(x)"], ["concat", "concat(a, b, …)"], ["row_number", "row_number() over (…)"],
    ["rank", "rank() over (…)"], ["dense_rank", "dense_rank() over (…)"], ["lag", "lag(x, n) over (…)"], ["lead", "lead(x, n) over (…)"],
    ["first_value", "first_value(x) over (…)"], ["last_value", "last_value(x) over (…)"], ["ntile", "ntile(n) over (…)"],
  ];
  const ENGINE_FUNCS = {
    postgresql: [["now", "now() · timestamptz"], ["date_trunc", "date_trunc('day', ts)"], ["extract", "extract(field FROM ts)"],
      ["to_char", "to_char(x, format)"], ["to_date", "to_date(text, format)"], ["age", "age(ts1, ts2)"], ["string_agg", "string_agg(x, ',')"],
      ["array_agg", "array_agg(x)"], ["json_agg", "json_agg(x)"], ["jsonb_build_object", "jsonb_build_object(k, v, …)"],
      ["json_build_object", "json_build_object(k, v, …)"], ["generate_series", "generate_series(from, to, step)"], ["greatest", "greatest(a, b, …)"],
      ["least", "least(a, b, …)"], ["regexp_replace", "regexp_replace(text, pattern, with)"], ["split_part", "split_part(text, sep, n)"],
      ["unnest", "unnest(array)"], ["gen_random_uuid", "gen_random_uuid()"], ["current_date", "current_date"], ["current_timestamp", "current_timestamp"]],
    mysql: [["now", "now()"], ["ifnull", "ifnull(a, b)"], ["if", "if(cond, a, b)"], ["group_concat", "group_concat(x SEPARATOR ',')"],
      ["date_format", "date_format(d, '%Y-%m-%d')"], ["datediff", "datediff(a, b)"], ["date_add", "date_add(d, INTERVAL n DAY)"],
      ["date_sub", "date_sub(d, INTERVAL n DAY)"], ["str_to_date", "str_to_date(text, format)"], ["json_extract", "json_extract(doc, '$.path')"],
      ["json_object", "json_object(k, v, …)"], ["last_insert_id", "last_insert_id()"], ["uuid", "uuid()"], ["curdate", "curdate()"],
      ["greatest", "greatest(a, b, …)"], ["least", "least(a, b, …)"], ["find_in_set", "find_in_set(x, list)"]],
    sqlserver: [["getdate", "getdate()"], ["sysdatetime", "sysdatetime()"], ["isnull", "isnull(a, b)"], ["dateadd", "dateadd(day, n, d)"],
      ["datediff", "datediff(day, a, b)"], ["datepart", "datepart(part, d)"], ["format", "format(x, format)"], ["len", "len(text)"],
      ["charindex", "charindex(find, text)"], ["string_agg", "string_agg(x, ',')"], ["newid", "newid()"], ["convert", "convert(type, x)"],
      ["try_cast", "try_cast(x AS type)"], ["iif", "iif(cond, a, b)"], ["json_value", "json_value(doc, '$.path')"], ["eomonth", "eomonth(d)"]],
    sqlite: [["ifnull", "ifnull(a, b)"], ["strftime", "strftime('%Y-%m-%d', d)"], ["date", "date(d)"], ["datetime", "datetime(d)"],
      ["julianday", "julianday(d)"], ["group_concat", "group_concat(x, ',')"], ["printf", "printf(format, …)"], ["instr", "instr(text, find)"],
      ["json_extract", "json_extract(doc, '$.path')"], ["random", "random()"], ["total", "total(x)"], ["iif", "iif(cond, a, b)"]],
  };
  const TYPES = {
    postgresql: ["integer", "bigint", "smallint", "serial", "bigserial", "numeric", "real", "double precision", "boolean", "text", "varchar",
      "char", "uuid", "date", "time", "timestamp", "timestamptz", "interval", "json", "jsonb", "bytea", "inet", "text[]"],
    mysql: ["int", "bigint", "smallint", "tinyint", "decimal", "float", "double", "boolean", "varchar(255)", "char", "text", "mediumtext",
      "longtext", "date", "datetime", "timestamp", "time", "json", "blob", "enum"],
    sqlserver: ["int", "bigint", "smallint", "tinyint", "bit", "decimal", "numeric", "float", "real", "money", "nvarchar(255)", "varchar(255)",
      "nvarchar(max)", "char", "date", "datetime2", "datetimeoffset", "time", "uniqueidentifier", "varbinary(max)"],
    sqlite: ["INTEGER", "REAL", "TEXT", "BLOB", "NUMERIC"],
  };
  const STARTS = ["SELECT", "INSERT INTO", "UPDATE", "DELETE FROM", "WITH", "CREATE TABLE", "CREATE INDEX", "CREATE VIEW", "ALTER TABLE",
    "DROP TABLE", "TRUNCATE TABLE", "EXPLAIN", "BEGIN", "COMMIT", "ROLLBACK"];

  /** The engine's name as Crew sends it (PostgreSql, MySql, SqlServer, Sqlite) in the lower case used here. */
  function engineOf(e) {
    const s = String(e || "").toLowerCase();
    if (s.startsWith("postgres")) return "postgresql";
    if (s.startsWith("mysql") || s.startsWith("maria")) return "mysql";
    if (s.startsWith("sqlserver") || s === "mssql") return "sqlserver";
    if (s.startsWith("sqlite")) return "sqlite";
    return "postgresql";
  }

  /** In a file longer than twice this, suggestions read only this many characters each side of the caret. */
  const WINDOW = 60000;

  // ---------------------------------------------------------------- tokens

  /**
   * The text as tokens {t, s, e, v}: t is word, ident (a quoted name; v without its quotes), string, number, comment,
   * var (@x, :x, $1), punct ( ( ) , ; . ) or op; s and e are offsets. A string or comment not closed has open: true.
   */
  function tokenize(text, engine) {
    const eng = engineOf(engine);
    const out = [];
    const n = text.length;
    let i = 0;
    const isWord = (c) => /[A-Za-z_\u00C0-\uFFFF]/.test(c);
    while (i < n) {
      const c = text[i];
      if (c === " " || c === "\t" || c === "\n" || c === "\r" || c === "\f") { i++; continue; }
      const d = text[i + 1];
      if ((c === "-" && d === "-") || (c === "#" && eng === "mysql")) {
        const nl = text.indexOf("\n", i);
        const e = nl < 0 ? n : nl;
        out.push({ t: "comment", s: i, e, line: true });
        i = e;
        continue;
      }
      if (c === "/" && d === "*") {
        const close = text.indexOf("*/", i + 2);
        const e = close < 0 ? n : close + 2;
        out.push({ t: "comment", s: i, e, open: close < 0 });
        i = e;
        continue;
      }
      if (c === "'" || (c === '"' && eng === "mysql") || ((c === "E" || c === "e" || c === "N" || c === "n") && d === "'" && !isWord(text[i - 1] || " "))) {
        const q = c === '"' ? '"' : "'";
        let j = c === q ? i + 1 : i + 2;
        let open = true;
        while (j < n) {
          if (text[j] === "\\" && (eng === "mysql" || c === "E" || c === "e")) { j += 2; continue; }
          if (text[j] === q) {
            if (text[j + 1] === q) { j += 2; continue; }
            open = false;
            j++;
            break;
          }
          j++;
        }
        out.push({ t: "string", s: i, e: Math.min(j, n), open });
        i = Math.min(j, n);
        continue;
      }
      if (c === "$" && eng === "postgresql") {
        const m = /^\$([A-Za-z_][\w]*)?\$/.exec(text.slice(i, i + 64));
        if (m) {
          const close = text.indexOf(m[0], i + m[0].length);
          const e = close < 0 ? n : close + m[0].length;
          out.push({ t: "string", s: i, e, open: close < 0, dollar: true });
          i = e;
          continue;
        }
        const p = /^\$\d+/.exec(text.slice(i, i + 12));
        if (p) { out.push({ t: "var", s: i, e: i + p[0].length, v: p[0] }); i += p[0].length; continue; }
      }
      if (c === '"' || c === "`" || (c === "[" && eng === "sqlserver")) {
        const q = c === "[" ? "]" : c;
        let j = i + 1;
        let open = true;
        while (j < n) {
          if (text[j] === q) {
            if (text[j + 1] === q) { j += 2; continue; }
            open = false;
            j++;
            break;
          }
          j++;
        }
        const raw = text.slice(i + 1, open ? j : j - 1);
        out.push({ t: "ident", s: i, e: j, v: raw.split(q + q).join(q), open });
        i = j;
        continue;
      }
      if (/[0-9]/.test(c) || (c === "." && /[0-9]/.test(d || ""))) {
        const m = /^(?:0x[0-9a-f]+|\d*\.?\d+(?:e[+-]?\d+)?)/i.exec(text.slice(i, i + 64));
        const len = m ? m[0].length : 1;
        out.push({ t: "number", s: i, e: i + len });
        i += len;
        continue;
      }
      if (isWord(c)) {
        let j = i + 1;
        while (j < n && /[\w$\u00C0-\uFFFF]/.test(text[j])) j++;
        out.push({ t: "word", s: i, e: j, v: text.slice(i, j) });
        i = j;
        continue;
      }
      if ((c === "@" || c === ":") && isWord(d || "") && !(c === ":" && text[i - 1] === ":")) {
        let j = i + 1;
        while (j < n && /[\w$@]/.test(text[j])) j++;
        out.push({ t: "var", s: i, e: j, v: text.slice(i, j) });
        i = j;
        continue;
      }
      if ("(),;.".includes(c)) { out.push({ t: "punct", s: i, e: i + 1, v: c }); i++; continue; }
      const op = /^(?:::|<=|>=|<>|!=|\|\||->>|->|#>>|#>|@>|<@|&&|[-+*/%=<>!|&^~?#@:])/.exec(text.slice(i, i + 3));
      const len = op ? op[0].length : 1;
      out.push({ t: "op", s: i, e: i + len, v: text.slice(i, i + len) });
      i += len;
    }
    return out;
  }

  const low = (tok) => (tok && tok.t === "word" ? tok.v.toLowerCase() : "");
  const isName = (tok) => tok && (tok.t === "word" || tok.t === "ident");
  const nameOf = (tok) => (tok ? tok.v : "");
  const same = (a, b) => String(a).toLowerCase() === String(b).toLowerCase();

  // ---------------------------------------------------------------- statements and query blocks

  /** The tokens of the statement at `offset` (between the `;` before and after), and its start and end offsets. */
  function statementAt(tokens, offset, textLength) {
    let from = 0;
    let to = tokens.length;
    for (let i = 0; i < tokens.length; i++) {
      const t = tokens[i];
      if (t.t === "punct" && t.v === ";") {
        if (t.e <= offset) from = i + 1;
        else { to = i; break; }
      }
    }
    const list = tokens.slice(from, to).filter((t) => t.t !== "comment");
    return { tokens: list, start: from > 0 ? tokens[from - 1].e : 0, end: to < tokens.length ? tokens[to].s : textLength };
  }

  /**
   * The statement's query blocks: the statement itself is block 0; each "(" that opens a SELECT, WITH or VALUES is a
   * block inside the one around it. Each token gets its block and its paren depth inside that block.
   */
  function blocksOf(tokens) {
    const blocks = [{ id: 0, parent: -1, from: 0, to: tokens.length, refs: [], ctes: [], items: [], paren: -1 }];
    const stack = [{ block: 0, depth: 0 }];
    const at = new Array(tokens.length);
    for (let i = 0; i < tokens.length; i++) {
      const t = tokens[i];
      const top = stack[stack.length - 1];
      if (t.t === "punct" && t.v === "(") {
        const next = low(tokens[i + 1]);
        at[i] = { block: top.block, depth: top.depth };
        if (next === "select" || next === "with" || (next === "values" && low(tokens[i - 1]) !== "")) {
          const b = { id: blocks.length, parent: top.block, from: i + 1, to: tokens.length, refs: [], ctes: [], items: [], paren: i };
          blocks.push(b);
          stack.push({ block: b.id, depth: 0, opened: i });
        } else {
          top.depth++;
        }
        continue;
      }
      if (t.t === "punct" && t.v === ")") {
        if (top.depth === 0 && stack.length > 1) {
          blocks[top.block].to = i;
          stack.pop();
          const outer = stack[stack.length - 1];
          at[i] = { block: outer.block, depth: outer.depth };
          continue;
        }
        if (top.depth > 0) top.depth--;
        at[i] = { block: top.block, depth: top.depth };
        continue;
      }
      at[i] = { block: top.block, depth: top.depth };
    }
    return { blocks, at };
  }

  /** The index after a qualified name starting at i (a.b.c), and its parts; null when i isn't a name. */
  function qualifiedAt(tokens, i) {
    if (!isName(tokens[i])) return null;
    const parts = [nameOf(tokens[i])];
    let j = i + 1;
    while (tokens[j] && tokens[j].t === "punct" && tokens[j].v === "." && isName(tokens[j + 1])) {
      parts.push(nameOf(tokens[j + 1]));
      j += 2;
    }
    return { parts, next: j };
  }

  /** The alias after a table (AS x, or a bare name that isn't a clause word), and the index after it. */
  function aliasAt(tokens, j) {
    let k = j;
    if (low(tokens[k]) === "as") k++;
    const t = tokens[k];
    if (t && (t.t === "ident" || (t.t === "word" && !NOT_ALIAS.has(t.v.toLowerCase()) && !CLAUSES.has(t.v.toLowerCase())))) {
      return { alias: nameOf(t), next: k + 1, tok: t };
    }
    return { alias: "", next: j };
  }

  /** Each block's tables (FROM, JOIN, UPDATE, INTO, comma lists, derived tables), WITH tables and select items. */
  function readBlocks(tokens) {
    const { blocks, at } = blocksOf(tokens);
    const level = (i, b) => at[i] && at[i].block === b.id && at[i].depth === 0;
    for (const b of blocks) {
      let clause = "";
      for (let i = b.from; i < b.to; i++) {
        if (!level(i, b)) continue;
        const w = low(tokens[i]);
        if (w === "with" && clause === "") {
          i = readWith(tokens, i + 1, b, blocks, at) - 1;
          continue;
        }
        if (w === "select") { clause = "select"; readItems(tokens, i + 1, b, at); continue; }
        if (w === "from" || w === "join" || w === "update" || w === "into" || (w === "table" && /^(create|alter|drop|truncate|lock)$/.test(low(tokens[i - 1]) || low(tokens[i - 2]) || ""))) {
          clause = w === "join" ? "join" : w === "from" ? "from" : w;
          let j = i + 1;
          if (w === "table" || w === "into") while (/^(if|not|exists|only|temporary|temp)$/.test(low(tokens[j]))) j++;
          i = readRef(tokens, j, b, blocks, at, w) - 1;
          continue;
        }
        if (tokens[i].t === "punct" && tokens[i].v === "," && clause === "from") {
          i = readRef(tokens, i + 1, b, blocks, at, "from") - 1;
          continue;
        }
        if (w && CLAUSES.has(w) && w !== "join") clause = w;
      }
    }
    return { blocks, at };
  }

  function readRef(tokens, i, b, blocks, at, how) {
    while (low(tokens[i]) === "lateral" || low(tokens[i]) === "only") i++;
    const t = tokens[i];
    if (t && t.t === "punct" && t.v === "(") {
      const inner = blocks.find((x) => x.paren === i);
      const close = inner ? inner.to : i;
      const a = aliasAt(tokens, close + 1);
      if (inner) b.refs.push({ table: a.alias || "(subquery)", schema: "", alias: a.alias, derived: inner.id, at: t.s, tok: t, how });
      return a.next;
    }
    const q = qualifiedAt(tokens, i);
    if (!q) return i + 1;
    // A function in FROM (generate_series(…) g): its alias is the name to use.
    if (tokens[q.next] && tokens[q.next].t === "punct" && tokens[q.next].v === "(") {
      let depth = 0;
      let j = q.next;
      for (; j < tokens.length; j++) {
        if (tokens[j].t === "punct" && tokens[j].v === "(") depth++;
        else if (tokens[j].t === "punct" && tokens[j].v === ")" && --depth === 0) break;
      }
      const a = aliasAt(tokens, j + 1);
      b.refs.push({ table: a.alias || q.parts[q.parts.length - 1], schema: "", alias: a.alias, func: true, at: tokens[i].s, tok: tokens[i], how });
      return a.next;
    }
    const a = how === "table" || how === "into" ? { alias: "", next: q.next } : aliasAt(tokens, q.next);
    b.refs.push({
      table: q.parts[q.parts.length - 1], schema: q.parts.length > 1 ? q.parts[q.parts.length - 2] : "", alias: a.alias, at: tokens[i].s,
      tok: tokens[i], end: tokens[q.next - 1].e, how, aliasTok: a.tok,
    });
    return a.next;
  }

  function readWith(tokens, i, b, blocks, at) {
    if (low(tokens[i]) === "recursive") i++;
    for (;;) {
      if (!isName(tokens[i])) return i;
      const name = nameOf(tokens[i]);
      let j = i + 1;
      const cols = [];
      if (tokens[j] && tokens[j].t === "punct" && tokens[j].v === "(") {
        j++;
        while (tokens[j] && !(tokens[j].t === "punct" && tokens[j].v === ")")) {
          if (isName(tokens[j])) cols.push(nameOf(tokens[j]));
          j++;
        }
        j++;
      }
      if (low(tokens[j]) !== "as") return j;
      j++;
      while (/^(not|materialized)$/.test(low(tokens[j]))) j++;
      const inner = blocks.find((x) => x.paren === j);
      b.ctes.push({ name, cols, block: inner ? inner.id : -1, tok: tokens[i] });
      j = inner ? inner.to + 1 : j + 1;
      if (tokens[j] && tokens[j].t === "punct" && tokens[j].v === ",") { i = j + 1; continue; }
      return j;
    }
  }

  /** A SELECT's items until FROM (or the block's end): each one's name (its alias, else its column), and whether it aggregates. */
  function readItems(tokens, i, b, at) {
    while (/^(distinct|all)$/.test(low(tokens[i]))) i++;
    if (low(tokens[i]) === "top") i += tokens[i + 1] && tokens[i + 1].t === "punct" ? 4 : 2;
    let start = i;
    const items = [];
    const finish = (endIdx) => {
      const part = tokens.slice(start, endIdx).filter((_, k) => at[start + k] && at[start + k].block === b.id);
      if (!part.length) return;
      const top = part.filter((_, k) => at[start + k].depth === 0);
      const last = part[part.length - 1];
      const prev = part[part.length - 2];
      let name = "";
      let star = null;
      if (last.t === "op" && last.v === "*") star = prev && prev.t === "punct" && prev.v === "." ? nameOf(part[part.length - 3]) : "*";
      else if (isName(last) && part.length >= 2 && (low(prev) === "as" || (isName(prev) && !(prev.t === "punct")) || (prev.t === "punct" && prev.v === ")"))
        && !(prev.t === "punct" && prev.v === ".")) name = nameOf(last);
      else if (isName(last)) name = nameOf(last);
      const aggregate = part.some((t, k) => t.t === "word" && AGGREGATES.has(t.v.toLowerCase()) && part[k + 1] && part[k + 1].v === "(")
        && !part.some((t) => low(t) === "over");
      const expr = (low(prev) === "as" ? part.slice(0, -2) : name && part.length >= 2 && isName(prev) && top.length > 1 && !(part.length === 3 && part[1].v === ".") ? part.slice(0, -1) : part);
      items.push({ name, star, aggregate, from: part[0].s, to: (expr[expr.length - 1] || last).e });
    };
    for (; i < b.to; i++) {
      if (!(at[i] && at[i].block === b.id)) continue;
      if (at[i].depth !== 0) continue;
      const t = tokens[i];
      if (t.t === "punct" && t.v === ",") { finish(i); start = i + 1; continue; }
      const w = low(t);
      if (w === "from" || w === "into" || w === "where" || w === "group" || w === "order" || w === "having" || w === "limit"
        || w === "union" || w === "except" || w === "intersect" || w === "window") { finish(i); b.itemsEnd = t.s; b.items = items; return; }
    }
    finish(b.to);
    b.itemsEnd = tokens[b.to - 1] ? tokens[b.to - 1].e : 0;
    b.items = items;
  }

  // ---------------------------------------------------------------- the schema, with the script's own tables

  const indexes = new WeakMap();

  /**
   * The database's schema ({engine, tables: [{name, schema, columns, detail?, view?}], keys: [{table, column, refTable,
   * refColumn}]}) with the tables the text makes itself, indexed by name. Kept per schema object and text.
   */
  function indexOf(schema, text, engine) {
    const base = schema && Array.isArray(schema.tables) ? schema : { tables: [], keys: [] };
    let cache = indexes.get(base);
    if (cache && cache.text === text) return cache.index;
    const own = ownTables(text, engine || base.engine);
    const tables = [];
    const byName = new Map();
    const add = (t, mine) => {
      const detail = Array.isArray(t.detail) && t.detail.length ? t.detail : (t.columns || []).map((c) => ({ name: c, type: "", nullable: true, key: false }));
      const entry = { name: t.name, schema: t.schema || "", columns: detail.map((c) => c.name), detail, view: !!t.view, mine: !!mine };
      const k = entry.name.toLowerCase();
      if (mine && byName.has(k)) return; // the database's own wins
      tables.push(entry);
      if (!byName.has(k)) byName.set(k, []);
      byName.get(k).push(entry);
    };
    for (const t of base.tables) add(t, false);
    for (const t of own.tables) add(t, true);
    const keys = [...(base.keys || []), ...own.keys];
    const keysOf = new Map();
    for (const k of keys) {
      for (const n of [k.table, k.refTable]) {
        const l = String(n).toLowerCase();
        if (!keysOf.has(l)) keysOf.set(l, []);
        keysOf.get(l).push(k);
      }
    }
    const schemas = [...new Set(tables.map((t) => t.schema).filter(Boolean))];
    const index = { tables, byName, keys, keysOf, schemas, engine: engineOf(engine || base.engine), loaded: base.tables.length > 0 };
    indexes.set(base, { text, index });
    return index;
  }

  /** CREATE TABLE / CREATE VIEW / ALTER TABLE … ADD in the text: their tables, columns, keys and foreign keys. */
  function ownTables(text, engine) {
    const tables = [];
    const keys = [];
    if (!/\bcreate\b|\balter\b/i.test(text)) return { tables, keys };
    const tokens = tokenize(text, engine).filter((t) => t.t !== "comment");
    for (let i = 0; i < tokens.length; i++) {
      const w = low(tokens[i]);
      if (w !== "create" && w !== "alter") continue;
      let j = i + 1;
      while (/^(or|replace|temporary|temp|unlogged|global|local|materialized|if|not|exists)$/.test(low(tokens[j]))) j++;
      const kind = low(tokens[j]);
      if (kind !== "table" && kind !== "view") continue;
      j++;
      while (/^(if|not|exists|only)$/.test(low(tokens[j]))) j++;
      const q = qualifiedAt(tokens, j);
      if (!q) continue;
      const name = q.parts[q.parts.length - 1];
      const schema = q.parts.length > 1 ? q.parts[q.parts.length - 2] : "";
      j = q.next;
      if (w === "alter") {
        // ALTER TABLE t ADD [COLUMN] c type
        while (j < tokens.length && !(tokens[j].t === "punct" && tokens[j].v === ";")) {
          if (low(tokens[j]) === "add") {
            let k = j + 1;
            if (low(tokens[k]) === "column") k++;
            if (isName(tokens[k]) && !/^(constraint|primary|foreign|unique|check|index|key)$/.test(low(tokens[k]))) {
              const t = tables.find((x) => same(x.name, name)) || (tables.push({ name, schema, detail: [], alter: true }), tables[tables.length - 1]);
              t.detail.push({ name: nameOf(tokens[k]), type: typeText(tokens, k + 1), nullable: true, key: false });
            }
          }
          j++;
        }
        i = j;
        continue;
      }
      if (kind === "view") {
        while (j < tokens.length && low(tokens[j]) !== "as") j++;
        if (low(tokens[j + 1]) !== "select") continue;
        const sub = tokens.slice(j + 1);
        let end = sub.findIndex((t) => t.t === "punct" && t.v === ";");
        const st = end < 0 ? sub : sub.slice(0, end);
        const { blocks } = readBlocks(st);
        const cols = blocks[0].items.map((it) => it.name).filter(Boolean);
        tables.push({ name, schema, view: true, detail: cols.map((c) => ({ name: c, type: "", nullable: true, key: false })) });
        continue;
      }
      if (!(tokens[j] && tokens[j].t === "punct" && tokens[j].v === "(")) continue;
      const detail = [];
      const pk = new Set();
      let depth = 0;
      let item = [];
      const flush = () => {
        if (!item.length) return;
        const first = low(item[0]);
        if (/^(constraint|primary|foreign|unique|check|index|key|exclude|fulltext|spatial)$/.test(first)) {
          const words = item.map(low);
          const p = words.indexOf("primary");
          if (p >= 0) for (const t of item.slice(p)) if (isName(t) && !/^(primary|key|constraint)$/.test(low(t))) pk.add(nameOf(t).toLowerCase());
          const f = words.indexOf("foreign");
          const r = words.indexOf("references");
          if (f >= 0 && r > f) {
            const from = item.slice(f + 2, r).filter(isName).map(nameOf);
            const q2 = qualifiedAt(item, r + 1);
            const to = q2 ? item.slice(q2.next).filter(isName).map(nameOf).filter((n) => !/^(on|delete|update|cascade|set|null|restrict|no|action|match|full|deferrable|initially)$/i.test(n)) : [];
            if (q2) from.forEach((c, k) => keys.push({ table: name, column: c, refTable: q2.parts[q2.parts.length - 1], refColumn: to[k] || "id" }));
          }
        } else if (isName(item[0])) {
          const col = nameOf(item[0]);
          const words = item.map(low);
          const key = words.includes("primary");
          if (key) pk.add(col.toLowerCase());
          detail.push({ name: col, type: typeText(item, 1), nullable: !words.includes("not") || !words.includes("null") ? !(words.includes("not") && words.includes("null")) && !key : false, key: false });
          const r = words.indexOf("references");
          if (r >= 0) {
            const q2 = qualifiedAt(item, r + 1);
            if (q2) {
              const to = item[q2.next] && item[q2.next].v === "(" && isName(item[q2.next + 1]) ? nameOf(item[q2.next + 1]) : "id";
              keys.push({ table: name, column: col, refTable: q2.parts[q2.parts.length - 1], refColumn: to });
            }
          }
        }
        item = [];
      };
      for (j = j + 1; j < tokens.length; j++) {
        const t = tokens[j];
        if (t.t === "punct" && t.v === "(") { depth++; item.push(t); continue; }
        if (t.t === "punct" && t.v === ")") {
          if (depth === 0) { flush(); break; }
          depth--;
          item.push(t);
          continue;
        }
        if (t.t === "punct" && t.v === "," && depth === 0) { flush(); continue; }
        item.push(t);
      }
      for (const c of detail) if (pk.has(c.name.toLowerCase())) { c.key = true; c.nullable = false; }
      tables.push({ name, schema, detail });
      i = j;
    }
    return { tables: tables.filter((t) => t.detail.length || !t.alter), keys };
  }

  /** A column definition's type words (varchar(255), double precision, int[]), up to its constraints. */
  function typeText(tokens, i) {
    const out = [];
    let depth = 0;
    for (let j = i; j < tokens.length; j++) {
      const t = tokens[j];
      const w = low(t);
      if (depth === 0 && (/^(not|null|default|primary|references|unique|check|constraint|collate|generated|auto_increment|autoincrement|identity|comment|on)$/.test(w)
        || (t.t === "punct" && (t.v === "," || t.v === ";")))) break;
      if (t.t === "punct" && t.v === "(") depth++;
      if (t.t === "punct" && t.v === ")") { if (depth === 0) break; depth--; }
      out.push(t.v ?? (t.t === "number" ? "n" : ""));
      if (out.length > 8) break;
    }
    return out.join(" ").replace(/ \( /g, "(").replace(/ \)/g, ")").replace(/ , /g, ",").replace(/\( /g, "(");
  }

  /** The schema's table for a ref (by name, in its schema when given). */
  function tableOf(index, name, schema) {
    const list = index.byName.get(String(name).toLowerCase());
    if (!list) return null;
    return (schema && list.find((t) => same(t.schema, schema))) || list[0];
  }

  // ---------------------------------------------------------------- what the caret is in

  /** The block a token index is in, the innermost; block 0 when outside every subquery. */
  function blockAt(blocks, idx) {
    let best = blocks[0];
    for (const b of blocks) if (b.paren >= 0 && idx > b.paren && idx <= b.to && b.from >= best.from) best = b;
    return best;
  }

  /** The blocks whose tables the caret's block sees: itself, then each one around it (correlated subqueries). */
  function chain(blocks, b) {
    const out = [];
    for (let x = b; x; x = x.parent >= 0 ? blocks[x.parent] : null) out.push(x);
    return out;
  }

  /** WITH tables visible from a block: its own and those of the blocks around it. */
  function ctesVisible(blocks, b) {
    return chain(blocks, b).flatMap((x) => x.ctes);
  }

  /** A ref's columns: its table's, a WITH table's or a derived table's (its select's names, * spread). */
  function columnsOfRef(index, blocks, ref, b, seen = new Set()) {
    if (ref.derived !== undefined) return blockColumns(index, blocks, blocks[ref.derived], seen);
    const cte = ctesVisible(blocks, b).find((c) => same(c.name, ref.table));
    if (cte && !ref.schema) {
      if (cte.cols.length) return cte.cols.map((c) => ({ name: c, type: "", key: false, nullable: true }));
      if (cte.block >= 0 && !seen.has(cte.block)) { seen.add(cte.block); return blockColumns(index, blocks, blocks[cte.block], seen); }
      return [];
    }
    const t = tableOf(index, ref.table, ref.schema);
    return t ? t.detail : [];
  }

  function blockColumns(index, blocks, b, seen) {
    const out = [];
    for (const it of b.items) {
      if (it.star === "*") for (const r of b.refs) out.push(...columnsOfRef(index, blocks, r, b, seen));
      else if (it.star) {
        const r = b.refs.find((x) => same(x.alias || x.table, it.star));
        if (r) out.push(...columnsOfRef(index, blocks, r, b, seen));
      } else if (it.name) out.push({ name: it.name, type: "", key: false, nullable: true });
    }
    return out;
  }

  /**
   * Where the caret is: the statement, its blocks, the caret's block, the tokens before it in that block at its level,
   * the word being typed (and where it starts), and the place: member (after `x.`), table, join, joined, on, select,
   * expression, groupBy, orderBy, set, insertColumns, afterInsert, values, afterFrom, type, references, start, none.
   */
  function analyze(text, offset, engine) {
    const tokens = tokenize(text, engine);
    // Inside a string or a comment: nothing to suggest.
    for (const t of tokens) {
      if (t.s >= offset) break;
      if ((t.t === "string" || t.t === "comment" || (t.t === "ident" && t.open)) && offset > t.s && (offset < t.e || (offset === t.e && (t.open || t.line)))) {
        if (t.t === "ident" && t.open) break;
        return { place: { kind: "none" }, typed: "" };
      }
    }
    const st = statementAt(tokens, offset, text.length);
    const all = st.tokens;
    // The word being typed (a word or an open quoted name touching the caret) isn't part of what's before it.
    let typedTok = null;
    let cut = all.length;
    for (let i = 0; i < all.length; i++) {
      const t = all[i];
      if (t.s >= offset) { cut = i; break; }
      if (t.e >= offset && (t.t === "word" || (t.t === "ident" && t.open) || t.t === "var")) { typedTok = t; cut = i; break; }
      cut = i + 1;
    }
    const typed = typedTok ? text.slice(typedTok.s + (typedTok.t === "ident" ? 1 : 0), offset) : "";
    const from = typedTok ? typedTok.s : offset;
    const { blocks, at } = readBlocks(all);
    const b = blockAt(blocks, cut);
    const before = [];
    for (let i = b.from; i < cut; i++) if (at[i] && at[i].block === b.id) before.push({ tok: all[i], i, depth: at[i].depth });
    const ctx = { text, offset, engine: engineOf(engine), tokens: all, blocks, at, block: b, before, typed, from, statement: st, cut };
    ctx.place = placeOf(ctx);
    return ctx;
  }

  function placeOf(ctx) {
    const { before, tokens, cut, block } = ctx;
    const prev = tokens[cut - 1];
    const prev2 = tokens[cut - 2];
    if (prev && prev.t === "punct" && prev.v === "." && isName(prev2)) {
      const q = [];
      let k = cut - 2;
      while (isName(tokens[k]) && tokens[k - 1] && tokens[k - 1].t === "punct" && tokens[k - 1].v === ".") { q.unshift(nameOf(tokens[k])); k -= 2; }
      q.unshift(nameOf(tokens[k]));
      return { kind: "member", object: q[q.length - 1], schema: q.length > 1 ? q[q.length - 2] : "" };
    }
    if (prev && prev.t === "op" && prev.v === "::") return { kind: "type" };
    if (!before.length) return { kind: block.id === 0 ? "start" : "select" };
    // The block's level only: what's inside a function's or IN's parentheses is an expression of its clause.
    const level = before.filter((x) => x.depth === 0);
    const lastLevel = level[level.length - 1];
    // The depth at the caret: a "(" just typed (not one opening a subquery, whose caret is in that block) opens one more.
    const last = before[before.length - 1];
    const innerDepth = last.depth + (last.tok.t === "punct" && last.tok.v === "(" ? 1 : 0);
    const wordsBack = (n) => level.slice(-n).map((x) => low(x.tok));

    // CAST(x AS |): a type.
    if (low(prev) === "as" && innerDepth > 0) {
      const open = lastOpen(tokens, cut);
      if (open >= 1 && /^(cast|try_cast|convert)$/.test(low(tokens[open - 1]))) return { kind: "type" };
    }
    if (low(prev) === "references") return { kind: "references" };
    if (prev && prev.t === "punct" && prev.v === "(" && low(tokens[cut - 3]) === "references") return { kind: "member", object: nameOf(prev2), schema: "" };

    // Which clause the caret is in, from the last clause word at the block's level.
    let clause = "";
    let clauseAt = -1;
    for (let k = level.length - 1; k >= 0; k--) {
      const w = low(level[k].tok);
      if (CLAUSES.has(w) || w === "by" || w === "table" || w === "create" || w === "alter" || w === "with") {
        clause = w === "by" ? (low(level[k - 1] && level[k - 1].tok) === "group" ? "group" : low(level[k - 1] && level[k - 1].tok) === "order" ? "order" : "by") : w;
        clauseAt = k;
        break;
      }
    }
    const lastWord = low(prev);
    const afterComma = prev && prev.t === "punct" && prev.v === ",";

    // CREATE TABLE t ( col | type ): inside its parentheses, a column's type after its name.
    const createAt = level.findIndex((x) => low(x.tok) === "create");
    if (createAt >= 0 && level.some((x) => low(x.tok) === "table") && innerDepth >= 1) {
      if (isName(prev) && (low(tokens[cut - 2] && tokens[cut - 2]) === "" || (tokens[cut - 2].t === "punct" && (tokens[cut - 2].v === "(" || tokens[cut - 2].v === ","))))
        return { kind: "type" };
      return { kind: "columnDef" };
    }

    if (lastWord === "join" || (lastWord === "outer" && low(prev2) === "left")) return { kind: "join" };
    if (lastWord === "from" || lastWord === "update" || lastWord === "into" || (lastWord === "table" && innerDepth === 0)
      || ((lastWord === "exists" || lastWord === "only") && /^(table|from)$/.test(low(tokens[cut - 3]) || low(prev2))))
      return { kind: "table", writes: lastWord === "update" || lastWord === "into" };
    if (afterComma && clause === "from" && innerDepth === 0) return { kind: "table" };

    // INSERT INTO t ( | ): its columns; INSERT INTO t | : the column list and VALUES; VALUES ( | : one value per column.
    const into = level.findIndex((x) => low(x.tok) === "into");
    if (into >= 0 && (clause === "into" || clause === "insert")) {
      const ref = block.refs.find((r) => r.how === "into");
      if (ref && innerDepth >= 1 && prev && (prev.t === "punct" && (prev.v === "(" || prev.v === ","))) return { kind: "insertColumns", ref };
      if (ref && innerDepth === 0 && ref.end !== undefined && prev && prev.e <= ctx.offset && (prev.e === ref.end || (prev.t === "punct" && prev.v === ")"))) return { kind: "afterInsert", ref };
    }
    if (clause === "values") {
      const ref = block.refs.find((r) => r.how === "into");
      if (prev && prev.t === "punct" && prev.v === "(" && innerDepth === 1) return { kind: "values", ref };
      if (lastWord === "values") return { kind: "valuesStart", ref };
    }
    if (clause === "set") {
      const ref = block.refs.find((r) => r.how === "update");
      if (lastWord === "set" || (afterComma && innerDepth === 0)) return { kind: "set", ref };
    }
    if (clause === "join" || clause === "from") {
      // Right after a table (and its alias): the ON of a join, or what can follow a FROM.
      const lastRef = block.refs.filter((r) => r.at < (prev ? prev.e : 0)).pop();
      // A word being typed where an alias could go (`FROM user inn|`) is as likely the next keyword (INNER JOIN, WHERE).
      const typingAlias = lastRef && lastRef.aliasTok && lastRef.aliasTok.s < ctx.offset && ctx.offset <= lastRef.aliasTok.e;
      const endOfRef = lastRef && (lastRef.aliasTok && !typingAlias ? lastRef.aliasTok.e : lastRef.end);
      if (lastRef && prev && prev.e === endOfRef && innerDepth === 0) return { kind: clause === "join" ? "joined" : "afterFrom", ref: lastRef };
    }
    if (clause === "on" || ((lastWord === "and" || lastWord === "or") && clause === "on")) return { kind: "on" };
    if (clause === "select") return { kind: "select", fresh: lastWord === "select" || lastWord === "distinct" || afterComma };
    if (clause === "group" || clause === "partition") return { kind: "groupBy" };
    if (clause === "order") {
      if (prev && !afterComma && lastWord !== "by" && (isName(prev) || prev.t === "number" || (prev.t === "punct" && prev.v === ")"))) return { kind: "orderNext" };
      return { kind: "orderBy" };
    }
    if (clause === "where" || clause === "having" || clause === "on" || clause === "returning" || clause === "using" || clause === "set") return { kind: "expression", clause };
    if (clause === "limit" || clause === "offset") return { kind: "none" };
    if (clause === "into" || clause === "update" || clause === "table") return { kind: "afterTable", clause };
    if (wordsBack(1)[0] && !clause) return { kind: "start", partial: true };
    return { kind: "expression", clause };
  }

  /** The "(" still open before index i. */
  function lastOpen(tokens, i) {
    let depth = 0;
    for (let k = i - 1; k >= 0; k--) {
      const t = tokens[k];
      if (t.t === "punct" && t.v === ")") depth++;
      else if (t.t === "punct" && t.v === "(") { if (depth === 0) return k; depth--; }
    }
    return -1;
  }

  // ---------------------------------------------------------------- suggestions

  /** The file's keyword case: lower when most keywords written so far are lower case, else upper. */
  function caseOf(text) {
    let lower = 0;
    let upper = 0;
    const re = /\b(select|from|where|join|insert|update|delete|create|order|group|values|and|or)\b/gi;
    let m;
    let n = 0;
    while ((m = re.exec(text)) && n++ < 200) {
      if (m[0] === m[0].toLowerCase()) lower++;
      else if (m[0] === m[0].toUpperCase()) upper++;
    }
    return lower > upper ? (s) => s.toLowerCase() : (s) => s.toUpperCase();
  }

  /** A table's short alias: its words' first letters (order_items → oi), not one used nor an SQL word. */
  function aliasFor(table, used) {
    const words = String(table).replace(/([a-z0-9])([A-Z])/g, "$1_$2").split(/[_\s-]+/).filter(Boolean);
    let base = words.map((w) => w[0]).join("").toLowerCase() || "t";
    if (!/^[a-z_]/.test(base)) base = "t" + base;
    const taken = (a) => used.has(a.toLowerCase()) || RESERVED.has(a);
    if (!taken(base)) return base;
    if (words.length === 1 && words[0].length > 1 && !taken(words[0].slice(0, 2).toLowerCase())) return words[0].slice(0, 2).toLowerCase();
    for (let i = 2; ; i++) if (!taken(base + i)) return base + i;
  }

  /** Words every engine reserves: a table or column of that name is written quoted. */
  const QUOTED = new Set(["all", "and", "any", "as", "asc", "between", "by", "case", "check", "column", "constraint", "create", "cross", "default",
    "delete", "desc", "distinct", "drop", "else", "end", "except", "exists", "fetch", "for", "foreign", "from", "full", "grant", "group", "having",
    "in", "inner", "insert", "intersect", "into", "is", "join", "left", "like", "limit", "natural", "not", "null", "offset", "on", "or", "order",
    "outer", "primary", "references", "right", "select", "set", "table", "then", "to", "union", "unique", "update", "using", "values", "when",
    "where", "window", "with"]);
  const QUOTED_BY = { postgresql: new Set(["user", "current_user", "session_user", "analyse", "analyze", "array", "authorization", "collate", "only"]),
    sqlserver: new Set(["user", "key", "file", "index", "plan", "public", "rule", "schema", "top", "view"]), mysql: new Set(["key", "keys", "index", "rank", "range", "read", "usage"]),
    sqlite: new Set(["index", "key"]) };

  /** A name as SQL needs it written: quoted when it's a reserved word, has other characters, or (PostgreSQL) capitals. */
  function ident(name, engine) {
    const l = String(name).toLowerCase();
    if (/^[A-Za-z_][\w$]*$/.test(name) && !QUOTED.has(l) && !(QUOTED_BY[engine] || QUOTED_BY.postgresql).has(l)
      && !(engine === "postgresql" && name !== l)) return name;
    if (engine === "mysql") return "`" + name.replace(/`/g, "``") + "`";
    if (engine === "sqlserver") return "[" + name.replace(/]/g, "]]") + "]";
    return '"' + name.replace(/"/g, '""') + '"';
  }

  const singular = (s) => s.replace(/ies$/i, "y").replace(/(ss|x|ch|sh)es$/i, "$1").replace(/s$/i, "");

  /**
   * How two tables link: their foreign keys both ways, else by name (orders.user_id → users.id when there's no key).
   * Each link: {from: table with the key column, column, to, refColumn, guessed}.
   */
  function linksBetween(index, a, b) {
    const out = [];
    for (const k of index.keysOf.get(a.toLowerCase()) || []) {
      if (same(k.table, a) && same(k.refTable, b)) out.push({ from: a, column: k.column, to: b, refColumn: k.refColumn, guessed: false });
      else if (same(k.table, b) && same(k.refTable, a)) out.push({ from: b, column: k.column, to: a, refColumn: k.refColumn, guessed: false });
    }
    if (out.length) return out;
    const ta = tableOf(index, a);
    const tb = tableOf(index, b);
    if (!ta || !tb) return out;
    const guess = (x, y) => {
      const id = y.detail.find((c) => c.key) || y.detail.find((c) => same(c.name, "id"));
      if (!id) return;
      const names = [`${singular(y.name)}_${id.name}`, `${y.name}_${id.name}`, `${singular(y.name)}${id.name[0].toUpperCase()}${id.name.slice(1)}`];
      const col = x.detail.find((c) => names.some((n) => same(n, c.name)));
      if (col) out.push({ from: x.name, column: col.name, to: y.name, refColumn: id.name, guessed: true });
    };
    guess(ta, tb);
    guess(tb, ta);
    return out;
  }

  // A keyword, a table, a join takes a space after it when picked at the end of a line (Crew's page adds it: `space`).
  const kw = (word, up, group = 6, detail = "") => ({ label: up(word), kind: "keyword", insertText: up(word), group, detail, space: true, distance: usage(word) });

  // How often SQL is written with each keyword, most used first (counted over public query logs and code): within one
  // group the list shows the common word first (WHERE before WHEN), unless this file uses the other more (`fileUse`).
  const FREQUENT = ["select", "from", "where", "and", "as", "on", "join", "by", "order by", "group by", "in", "not", "null", "is null",
    "is not null", "left join", "or", "insert into", "values", "update", "set", "desc", "limit", "case", "when", "then", "else", "end",
    "distinct", "inner join", "count", "having", "like", "between", "exists", "union", "union all", "all", "asc", "delete from", "into",
    "create table", "primary key", "not null", "default", "with", "offset", "is", "true", "false", "outer join", "right join", "using",
    "returning", "full join", "cross join", "alter table", "drop table", "references", "foreign key", "unique", "index", "view",
    "intersect", "except", "lateral", "over", "partition by", "nulls first", "nulls last", "fetch", "top"];
  const FREQ_RANK = new Map(FREQUENT.map((w, i) => [w, i]));
  let fileUse = new Map();
  /** A keyword's place in the list: the common ones first, the file's own habits counting more. */
  function usage(word) {
    const w = word.toLowerCase();
    const base = FREQ_RANK.has(w) ? FREQ_RANK.get(w) : FREQUENT.length + 10;
    const own = fileUse.get(w.split(" ")[0]) || 0;
    return base / (1 + Math.min(own, 20) / 4);
  }

  // The word a word always takes next (INNER → JOIN, GROUP → BY): the SQL grammar's follow set for these words.
  const FOLLOW = {
    inner: ["JOIN"], left: ["JOIN", "OUTER JOIN"], right: ["JOIN", "OUTER JOIN"], full: ["JOIN", "OUTER JOIN"], outer: ["JOIN"], cross: ["JOIN", "APPLY"],
    natural: ["JOIN", "LEFT JOIN"], group: ["BY"], order: ["BY"], partition: ["BY"], union: ["ALL", "SELECT"], intersect: ["SELECT"], except: ["SELECT"],
    insert: ["INTO"], delete: ["FROM"], create: ["TABLE", "VIEW", "INDEX", "UNIQUE INDEX", "OR REPLACE VIEW", "SCHEMA", "TRIGGER", "FUNCTION", "PROCEDURE"],
    alter: ["TABLE", "VIEW", "INDEX"], drop: ["TABLE", "VIEW", "INDEX", "SCHEMA", "TABLE IF EXISTS"], truncate: ["TABLE"], not: ["NULL", "IN", "EXISTS", "LIKE", "BETWEEN"],
    is: ["NULL", "NOT NULL", "TRUE", "FALSE", "DISTINCT FROM"], primary: ["KEY"], foreign: ["KEY"], nulls: ["FIRST", "LAST"], if: ["EXISTS", "NOT EXISTS"],
    distinct: [], case: ["WHEN"], add: ["COLUMN", "CONSTRAINT", "PRIMARY KEY", "FOREIGN KEY", "INDEX", "UNIQUE"], rename: ["TO", "COLUMN"],
  };
  // The clauses of each statement, in the order SQL takes them: after one, the ones that may follow.
  const CLAUSE_ORDER = {
    select: ["from", "where", "group by", "having", "window", "order by", "limit", "offset", "fetch"],
    update: ["set", "from", "where", "returning", "order by", "limit"],
    delete: ["from", "using", "where", "returning", "order by", "limit"],
    insert: ["values", "select", "on conflict", "on duplicate key update", "returning"],
  };
  // Words that need something after them: after any other word a value is whole (`user`, `id`, `null`, `end`).
  const WANTS_MORE = new Set(["select", "from", "where", "and", "or", "not", "in", "is", "like", "ilike", "between", "on", "by", "as", "set", "values",
    "distinct", "case", "when", "then", "else", "join", "inner", "left", "right", "full", "outer", "cross", "union", "all", "intersect", "except",
    "group", "order", "having", "limit", "offset", "into", "update", "delete", "insert", "with", "exists", "any", "some", "using", "over", "partition",
    "table", "create", "alter", "drop", "add", "column", "primary", "foreign", "references", "default", "returning", "top", "lateral", "escape", "nulls"]);
  const JOINS = ["JOIN", "LEFT JOIN", "INNER JOIN", "RIGHT JOIN", "FULL JOIN", "CROSS JOIN"];

  /**
   * The suggestions at `offset` in `text`, from `schema` (above) on `engine`: {items, typed, from, place}. Each item:
   * {label, kind, detail, description, insertText, snippet, filterText, group, documentation, edits: [{from, to, text}]}.
   * Group 0 first; `from` is where the typed word starts (what an item replaces).
   */
  function suggest(text, offset, schema, engine) {
    // A very big file (a dump): only the part around the caret is read.
    if (text.length <= WINDOW * 3) return suggestIn(text, offset, schema, engine);
    let base = Math.max(0, offset - WINDOW);
    const nl = text.lastIndexOf("\n", base);
    if (nl >= 0 && base - nl < 2000) base = nl + 1;
    const r = suggestIn(text.slice(base, Math.min(text.length, offset + WINDOW)), offset - base, schema, engine);
    return { ...r, from: r.from + base, items: r.items.map((i) => (i.edits ? { ...i, edits: i.edits.map((e) => ({ ...e, from: e.from + base, to: e.to + base })) } : i)) };
  }

  function suggestIn(text, offset, schema, engine) {
    const eng = engineOf(engine || (schema && schema.engine));
    const ctx = analyze(text, offset, eng);
    const place = ctx.place;
    if (!place || place.kind === "none") return { items: [], typed: ctx.typed || "", from: offset, place: "none", opens: false };
    const index = indexOf(schema, text, eng);
    const up = caseOf(text);
    fileUse = useOf(text);
    const items = [];
    const { blocks, block } = ctx;
    const visible = chain(blocks, block).flatMap((b) => b.refs.map((r) => ({ ref: r, block: b })));
    const usedNames = new Set(visible.map((v) => (v.ref.alias || v.ref.table).toLowerCase()));
    const ctes = ctesVisible(blocks, block);
    const writeName = (t) => (t.schema && index.tables.filter((x) => same(x.name, t.name)).length > 1 ? ident(t.schema, eng) + "." : "") + ident(t.name, eng);
    const docOf = (t) => tableDoc(t, index);

    const tables = (group = 2, withAlias = false) => {
      for (const c of ctes) items.push({ label: c.name, kind: "cte", detail: "WITH", insertText: ident(c.name, eng), group: group - 1, space: true });
      for (const t of index.tables) {
        const alias = withAlias ? " " + aliasFor(t.name, usedNames) : "";
        items.push({
          label: t.name, kind: t.view ? "view" : "table", description: t.schema || "", detail: `${t.view ? "view" : "table"} · ${t.columns.length} columns`,
          insertText: writeName(t) + alias, filterText: t.name, group, documentation: docOf(t), space: true,
        });
      }
      for (const s of index.schemas) items.push({ label: s, kind: "schema", detail: "schema", insertText: ident(s, eng) + ".", group: group + 2, retrigger: true });
    };
    const columnsFor = (refs, group, { qualify, setForm, exclude, space } = {}) => {
      const counts = new Map();
      const lists = refs.map((v) => ({ v, cols: columnsOfRef(index, blocks, v.ref, v.block) }));
      for (const { cols } of lists) for (const c of cols) counts.set(c.name.toLowerCase(), (counts.get(c.name.toLowerCase()) || 0) + 1);
      for (const { v, cols } of lists) {
        const ref = v.ref.alias || v.ref.table;
        for (const c of cols) {
          if (exclude && exclude.has(c.name.toLowerCase())) continue;
          const q = qualify === true || (qualify !== false && (refs.length > 1 && (counts.get(c.name.toLowerCase()) > 1 || qualify === "always")));
          const written = (q ? ident(ref, eng) + "." : "") + ident(c.name, eng);
          items.push({
            label: q ? `${ref}.${c.name}` : c.name, kind: "column", filterText: c.name, description: (v.ref.alias ? `${v.ref.alias} · ` : "") + v.ref.table,
            detail: [c.type, c.key ? "PK" : "", c.nullable === false && !c.key ? "NOT NULL" : ""].filter(Boolean).join(" · "),
            insertText: setForm ? `${written} = ` : written, group, keyCol: !!c.key, space: !!space,
          });
        }
      }
    };
    const functions = (group = 4) => {
      for (const [name, sig] of [...COMMON_FUNCS, ...(ENGINE_FUNCS[eng] || [])]) {
        const bare = /^(current_date|current_timestamp)$/.test(name);
        const windowed = /over \(/.test(sig);
        items.push({
          label: name, kind: "function", detail: sig, group,
          insertText: bare ? up(name) : windowed ? `${name}() OVER (\${1:ORDER BY })` : name === "count" ? "count(${1:*})" : `${name}(\${1})`,
          snippet: !bare,
        });
      }
    };
    const aliases = (group = 5) => {
      for (const v of visible) {
        const n = v.ref.alias || v.ref.table;
        items.push({ label: n, kind: "alias", detail: v.ref.alias ? v.ref.table : "table", insertText: ident(n, eng), group });
      }
    };
    const keywords = (list, group = 6) => { for (const w of list) items.push(kw(w, up, group)); };
    const expressionKeywords = ["AND", "OR", "NOT", "IN", "EXISTS", "BETWEEN", "LIKE", "IS NULL", "IS NOT NULL", "CASE", "WHEN", "THEN", "ELSE", "END",
      ...(eng === "postgresql" ? ["ILIKE"] : []), "NULL", "TRUE", "FALSE"];

    switch (place.kind) {
      case "member": {
        const v = visible.find((x) => x.ref.alias && same(x.ref.alias, place.object))
          || visible.find((x) => same(x.ref.table, place.object) && (!place.schema || same(x.ref.schema, place.schema)));
        // `schema.` right after FROM reads as a table named like the schema: the schema's tables, then.
        const schemaName = index.schemas.find((x) => same(x, place.object));
        if (v && schemaName && !columnsOfRef(index, blocks, v.ref, v.block).length) {
          for (const t of index.tables.filter((x) => same(x.schema, schemaName))) {
            items.push({ label: t.name, kind: t.view ? "view" : "table", detail: `${t.view ? "view" : "table"} · ${t.columns.length} columns`, insertText: ident(t.name, eng), group: 0, documentation: docOf(t) });
          }
        } else if (v) {
          columnsFor([v], 0, { qualify: false });
          if (/select/.test(clauseNameBefore(ctx))) items.push({ label: "*", kind: "column", detail: "every column", insertText: "*", group: 1 });
        } else if (tableOf(index, place.object, place.schema)) {
          columnsFor([{ ref: { table: place.object, schema: place.schema, alias: "" }, block }], 0, { qualify: false });
        } else if (ctes.some((c) => same(c.name, place.object))) {
          columnsFor([{ ref: { table: place.object, schema: "", alias: "" }, block }], 0, { qualify: false });
        } else {
          for (const t of index.tables.filter((x) => same(x.schema, place.object))) {
            items.push({ label: t.name, kind: t.view ? "view" : "table", detail: `${t.view ? "view" : "table"} · ${t.columns.length} columns`, insertText: ident(t.name, eng), group: 0, documentation: docOf(t) });
          }
        }
        break;
      }
      case "table":
        tables(1, false);
        if (!place.writes) keywords(["LATERAL"], 8);
        break;
      case "references":
        tables(1, false);
        break;
      case "join": {
        // A whole join for each link between a table in the statement and another one.
        const aliased = visible.some((x) => x.ref.alias);
        const seen = new Set();
        for (const v of block.refs.filter((r) => r.at < ctx.from)) {
          const ref = v.alias || v.table;
          for (const other of index.tables) {
            if (same(other.name, v.table) && !v.derived) continue;
            for (const l of linksBetween(index, v.table, other.name)) {
              const alias = aliased || true ? aliasFor(other.name, usedNames) : "";
              const as = alias ? " " + alias : "";
              const otherRef = alias || other.name;
              const cond = same(l.from, other.name)
                ? `${ident(otherRef, eng)}.${ident(l.column, eng)} = ${ident(ref, eng)}.${ident(l.refColumn, eng)}`
                : `${ident(otherRef, eng)}.${ident(l.refColumn, eng)} = ${ident(ref, eng)}.${ident(l.column, eng)}`;
              const insert = `${writeName(other)}${as} ${up("on")} ${cond}`;
              if (seen.has(insert)) continue;
              seen.add(insert);
              items.push({
                label: `${other.name}${as} ON ${cond}`, kind: "join", filterText: other.name, insertText: insert, group: l.guessed ? 1 : 0, space: true,
                detail: l.guessed ? "by name" : "foreign key", description: `${l.from}.${l.column} → ${l.to}`, documentation: docOf(other),
              });
            }
          }
        }
        tables(2, true);
        break;
      }
      case "joined": {
        const joined = place.ref;
        const jref = joined.alias || joined.table;
        for (const v of block.refs.filter((r) => r !== joined && r.at < joined.at)) {
          const ref = v.alias || v.table;
          for (const l of linksBetween(index, v.table, joined.table)) {
            const cond = same(l.from, joined.table)
              ? `${ident(jref, eng)}.${ident(l.column, eng)} = ${ident(ref, eng)}.${ident(l.refColumn, eng)}`
              : `${ident(jref, eng)}.${ident(l.refColumn, eng)} = ${ident(ref, eng)}.${ident(l.column, eng)}`;
            items.push({ label: `ON ${cond}`, kind: "join", filterText: "on", insertText: `${up("on")} ${cond}`, group: l.guessed ? 1 : 0, detail: l.guessed ? "by name" : "foreign key", space: true });
          }
          // USING (col) when both have a column of that name.
          const a = columnsOfRef(index, blocks, v, block).map((c) => c.name.toLowerCase());
          for (const c of columnsOfRef(index, blocks, joined, block)) {
            if (a.includes(c.name.toLowerCase()) && !same(c.name, "id")) items.push({ label: `USING (${c.name})`, kind: "join", filterText: "using", insertText: `${up("using")} (${ident(c.name, eng)})`, group: 2, detail: "same column" });
          }
        }
        keywords(["ON", "USING"], 3);
        if (!joined.alias) keywords(["AS"], 4);
        break;
      }
      case "on": {
        // The conditions linking the table just joined with the earlier ones, then columns.
        const refs = block.refs.filter((r) => r.at < ctx.from);
        const joined = refs[refs.length - 1];
        if (joined) {
          const jref = joined.alias || joined.table;
          for (const v of refs.slice(0, -1)) {
            const ref = v.alias || v.table;
            for (const l of linksBetween(index, v.table, joined.table)) {
              const cond = same(l.from, joined.table)
                ? `${ident(jref, eng)}.${ident(l.column, eng)} = ${ident(ref, eng)}.${ident(l.refColumn, eng)}`
                : `${ident(jref, eng)}.${ident(l.refColumn, eng)} = ${ident(ref, eng)}.${ident(l.column, eng)}`;
              items.push({ label: cond, kind: "join", insertText: cond, group: 0, detail: l.guessed ? "by name" : "foreign key", space: true });
            }
          }
        }
        columnsFor(visible, 2, { qualify: "always", space: true });
        aliases();
        keywords(expressionKeywords, 7);
        break;
      }
      case "select": {
        if (visible.length) {
          columnsFor(visible, 1);
          if (place.fresh) {
            for (const v of visible) {
              const cols = columnsOfRef(index, blocks, v.ref, v.block);
              if (!cols.length) continue;
              const q = visible.length > 1 ? ident(v.ref.alias || v.ref.table, eng) + "." : "";
              items.push({ label: `${v.ref.alias || v.ref.table}: every column`, kind: "snippet", filterText: "*", insertText: cols.map((c) => q + ident(c.name, eng)).join(", "), group: 3, detail: `${cols.length} columns` });
            }
            items.push({ label: "*", kind: "column", detail: "every column", insertText: "*", group: 3 });
          }
        } else if (index.tables.length) {
          // No FROM yet: every table's columns; picking one writes its FROM.
          const hasFrom = ctx.tokens.slice(ctx.block.from, ctx.block.to).some((t, k) => low(t) === "from" && ctx.at[ctx.block.from + k] && ctx.at[ctx.block.from + k].block === ctx.block.id);
          const end = ctx.block.id === 0 ? ctx.statement.end : (ctx.tokens[ctx.block.to] ? ctx.tokens[ctx.block.to].s : ctx.statement.end);
          let count = 0;
          for (const t of index.tables) {
            for (const c of t.detail) {
              if (++count > 3000) break;
              items.push({
                label: `${t.name}.${c.name}`, kind: "column", filterText: c.name, description: t.name, detail: [c.type, c.key ? "PK" : ""].filter(Boolean).join(" · "),
                insertText: ident(c.name, eng), group: 2,
                edits: hasFrom ? undefined : [{ from: trimEnd(ctx.text, end), to: trimEnd(ctx.text, end), text: `\n${up("from")} ${writeName(t)}` }],
              });
            }
          }
        }
        functions(4);
        aliases(5);
        keywords(["DISTINCT", "CASE", "FROM", "AS"], 6);
        break;
      }
      case "groupBy":
      case "orderBy": {
        // The select's own items first (by alias), then columns.
        const items0 = blocks[block.id].items.filter((x) => x.name && !x.star);
        for (const it of items0) items.push({ label: it.name, kind: "alias", detail: it.aggregate ? "aggregate" : "select item", insertText: ident(it.name, eng), group: 0 });
        if (place.kind === "groupBy") {
          const plain = blocks[block.id].items.filter((x) => !x.aggregate && !x.star);
          if (plain.length > 1 && blocks[block.id].items.some((x) => x.aggregate)) {
            const list = plain.map((x) => ctx.text.slice(x.from, x.to)).join(", ");
            items.push({ label: list, kind: "snippet", filterText: plain.map((x) => x.name).join(" "), insertText: list, group: 0, detail: "every item that isn't an aggregate" });
          }
        }
        columnsFor(visible, 1);
        aliases(2);
        functions(4);
        break;
      }
      case "orderNext":
        keywords(["ASC", "DESC", "NULLS FIRST", "NULLS LAST", "LIMIT"], 0);
        break;
      case "set": {
        const v = visible.find((x) => x.ref === place.ref);
        if (v) {
          const done = new Set();
          const lvl = ctx.before.filter((x) => x.depth === 0);
          for (let k = 0; k < lvl.length - 1; k++) if (isName(lvl[k].tok) && lvl[k + 1].tok.t === "op" && lvl[k + 1].tok.v === "=") done.add(nameOf(lvl[k].tok).toLowerCase());
          columnsFor([v], 0, { qualify: false, setForm: true, exclude: done });
        }
        break;
      }
      case "insertColumns": {
        const v = visible.find((x) => x.ref === place.ref) || { ref: place.ref, block };
        const done = new Set(ctx.before.filter((x) => x.depth === 1 && isName(x.tok)).map((x) => nameOf(x.tok).toLowerCase()));
        const cols = columnsOfRef(index, blocks, v.ref, v.block);
        const rest = cols.filter((c) => !done.has(c.name.toLowerCase()));
        if (rest.length > 1 && !done.size) {
          const auto = rest.filter((c) => !(c.key && /serial|identity|auto|int/i.test(c.type || "int")));
          const pick = auto.length ? auto : rest;
          items.push({ label: pick.map((c) => c.name).join(", "), kind: "snippet", filterText: pick.map((c) => c.name).join(" "), insertText: pick.map((c) => ident(c.name, eng)).join(", "), group: 0, detail: "every column but the generated key" });
        }
        columnsFor([v], 1, { qualify: false, exclude: done });
        break;
      }
      case "afterInsert": {
        const v = visible.find((x) => x.ref === place.ref) || { ref: place.ref, block };
        const cols = columnsOfRef(index, blocks, v.ref, v.block);
        const pick = cols.filter((c) => !(c.key && /serial|identity|auto/i.test(c.type || ""))).filter((c) => !(c.key && cols.length > 1 && /^int/i.test(c.type || "")));
        const list = pick.length ? pick : cols;
        if (list.length) {
          const values = list.map((c, i) => `\${${i + 1}:${c.name}}`).join(", ");
          items.push({
            label: `(${list.map((c) => c.name).join(", ")}) VALUES (…)`, kind: "snippet", filterText: "values", group: 0, snippet: true, detail: `${list.length} columns`,
            insertText: `(${list.map((c) => ident(c.name, eng)).join(", ")}) ${up("values")} (${values})`,
          });
        }
        keywords(["VALUES", "SELECT", "DEFAULT VALUES"], 2);
        break;
      }
      case "valuesStart":
      case "values": {
        const ref = place.ref;
        if (ref) {
          const v = visible.find((x) => x.ref === ref) || { ref, block };
          const cols = columnsOfRef(index, blocks, v.ref, v.block);
          // The INSERT's own column list when it has one.
          const listed = [];
          const intoAt = ctx.tokens.indexOf(ref.tok);
          if (intoAt >= 0) {
            let k = intoAt + 1;
            while (ctx.tokens[k] && ctx.tokens[k].t === "punct" && ctx.tokens[k].v === ".") k += 2;
            if (ctx.tokens[k] && ctx.tokens[k].v === "(") for (k++; ctx.tokens[k] && ctx.tokens[k].v !== ")"; k++) if (isName(ctx.tokens[k])) listed.push(nameOf(ctx.tokens[k]));
          }
          const names = listed.length ? listed : cols.map((c) => c.name);
          if (names.length) {
            const typeOf = (n) => (cols.find((c) => same(c.name, n)) || {}).type || "";
            const body = names.map((n, i) => `\${${i + 1}:${n}${typeOf(n) ? " " + typeOf(n).replace(/[$}\\]/g, "") : ""}}`).join(", ");
            items.push({ label: `(${names.join(", ")})`, kind: "snippet", filterText: names.join(" "), insertText: place.kind === "valuesStart" ? `(${body})` : body, snippet: true, group: 0, detail: "one value per column" });
          }
        }
        functions(4);
        keywords(["NULL", "DEFAULT"], 5);
        break;
      }
      case "afterFrom":
        keywords(["WHERE", "JOIN", "LEFT JOIN", "INNER JOIN", "RIGHT JOIN", "FULL JOIN", "CROSS JOIN", "GROUP BY", "ORDER BY", "LIMIT", "AS"], 0);
        break;
      case "type":
        for (const t of TYPES[eng] || TYPES.postgresql) items.push({ label: t, kind: "type", insertText: t, group: 0 });
        break;
      case "columnDef":
        keywords(["PRIMARY KEY", "NOT NULL", "NULL", "DEFAULT", "UNIQUE", "REFERENCES", "CHECK", "CONSTRAINT", "FOREIGN KEY"], 1);
        for (const t of TYPES[eng] || TYPES.postgresql) items.push({ label: t, kind: "type", insertText: t, group: 2 });
        break;
      case "afterTable":
        if (place.clause === "update") keywords(["SET"], 0);
        else if (low(ctx.tokens[0]) === "alter") keywords(["ADD COLUMN", "DROP COLUMN", "RENAME TO", "ALTER COLUMN", "ADD CONSTRAINT"], 0);
        break;
      case "start": {
        const snippets = [
          ["SELECT", "SELECT ${1:*}\nFROM ${2:table}${0};", "select"],
          ["SELECT … JOIN", "SELECT ${1:*}\nFROM ${2:table} ${3:a}\n         JOIN ${4:other} ${5:b} ON ${5:b}.${6:id} = ${3:a}.${7:id}${0};", "sej"],
          ["INSERT INTO", "INSERT INTO ${1:table} (${2:columns})\nVALUES (${3});", "ins"],
          ["UPDATE", "UPDATE ${1:table}\nSET ${2:column} = ${3:value}\nWHERE ${4:condition};", "upd"],
          ["DELETE FROM", "DELETE\nFROM ${1:table}\nWHERE ${2:condition};", "del"],
          ["WITH", "WITH ${1:name} AS (\n    SELECT ${2:*}\n    FROM ${3:table}\n)\nSELECT *\nFROM ${1:name};", "cte"],
          ["CREATE TABLE", "CREATE TABLE ${1:name}\n(\n    id ${2:INTEGER} PRIMARY KEY,\n    ${3:column} ${4:TEXT}\n);", "ct"],
        ];
        for (const [label, body, short] of snippets) {
          items.push({ label: up(label), kind: "snippet", filterText: `${label} ${short}`, snippet: true, group: 0, detail: "statement", insertText: casedSnippet(body, up) });
        }
        keywords(STARTS, 1);
        break;
      }
      default: {
        // An expression (WHERE, HAVING, ON, RETURNING …): columns, aliases, functions, keywords.
        columnsFor(visible, 1, { space: place.clause === "where" || place.clause === "having" });
        aliases(3);
        functions(4);
        keywords(expressionKeywords, 6);
        const clauseWords = { where: ["GROUP BY", "ORDER BY", "LIMIT"], having: ["ORDER BY", "LIMIT"] };
        keywords(clauseWords[place.clause] || [], 7);
        break;
      }
    }
    if (place.kind !== "member") following(ctx, place, items, up, eng);
    return { items, typed: ctx.typed, from: ctx.from, place: place.kind, opens: opensOnSpace(ctx, place) };
  }

  /** How often the file uses each word (keywords; its habits weigh in the order). */
  function useOf(text) {
    const m = new Map();
    for (const t of tokenize(text.length > 200000 ? text.slice(0, 200000) : text, "")) if (t.t === "word") { const w = t.v.toLowerCase(); m.set(w, (m.get(w) || 0) + 1); }
    return m;
  }

  /**
   * The keywords the grammar allows next, whatever the place: the word a word takes (INNER → JOIN), the clauses that
   * may follow the one the caret is in (SET … → WHERE), a CASE's own words only inside it, SELECT in a "(" just opened,
   * AS after a WITH's name. Right after a whole value (a column, a number, ")") they come first: that's where a clause
   * or an AND starts; after an operator the values do.
   */
  function following(ctx, place, items, up, eng) {
    const { tokens, cut, before } = ctx;
    const prev = tokens[cut - 1];
    const prevWord = low(prev);
    const level = before.filter((x) => x.depth === 0).map((x) => x.tok);
    const words = level.map(low);
    const first = words[0] || "";
    const add = (list, group) => { for (const w of list) items.push(kw(w, up, group)); };
    // Not a CASE's words outside one; and an open CASE's at hand.
    const caseWords = new Set(["when", "then", "else", "end"]);
    let open = 0;
    for (const x of before) { const w = low(x.tok); if (w === "case") open++; else if (w === "end" && open > 0) open--; }
    for (let k = items.length - 1; k >= 0; k--) if (items[k].kind === "keyword" && caseWords.has(items[k].label.toLowerCase()) && !open) items.splice(k, 1);
    if (open && prevWord !== "case") add(["WHEN", "THEN", "ELSE", "END"], 0);

    if ((prevWord === "all" || prevWord === "distinct") && /^(union|intersect|except)$/.test(low(tokens[cut - 2]))) { add(["SELECT"], 0); return; }
    if (FOLLOW[prevWord] && prev.t === "word") { add(FOLLOW[prevWord], 0); return; }
    if (place.kind === "type") return;
    // A "(" just opened, or IN ( / EXISTS (: a subquery.
    if (prev && prev.t === "punct" && prev.v === "(") { add(["SELECT"], 1); return; }
    // WITH name |: AS. WITH name AS ( … ) |: the statement.
    if (first === "with") {
      if (isName(prev) && (low(level[level.length - 2]) === "with" || (level[level.length - 2] && level[level.length - 2].v === ","))) { add(["AS"], 0); return; }
      if (prev && prev.t === "punct" && prev.v === ")" && before[before.length - 1].depth === 0) { add(["SELECT", "INSERT INTO", "UPDATE", "DELETE FROM"], 0); return; }
    }
    // ALTER TABLE t ADD [COLUMN] name |: its type.
    if (first === "alter" && isName(prev) && /^(column|add)$/.test(low(tokens[cut - 2]))) {
      for (const t of TYPES[eng] || TYPES.postgresql) items.push({ label: t, kind: "type", insertText: t, group: 0, space: true });
      return;
    }
    const statement = first === "with" ? (words.find((w) => CLAUSE_ORDER[w]) || "select") : first;
    const order = CLAUSE_ORDER[statement];
    if (!order) return;
    // The clause the caret is in: the last of the statement's clauses written before it.
    const written = [];
    for (let k = 0; k < words.length; k++) {
      const two = words[k] + " " + (words[k + 1] || "");
      if (order.includes(two)) written.push(two);
      else if (order.includes(words[k])) written.push(words[k]);
      else if (words[k] === "join" || words[k] === "on") written.push("from");
    }
    const lastAt = written.length ? Math.max(...written.map((w) => order.indexOf(w))) : statement === "select" ? -1 : -1;
    const value = prev && (prev.t === "number" || prev.t === "string" || prev.t === "ident" || prev.t === "var"
      || (prev.t === "punct" && prev.v === ")") || (prev.t === "word" && !WANTS_MORE.has(prevWord) && !CLAUSES.has(prevWord))
      || (prev.t === "op" && prev.v === "*" && words[words.length - 1] === "select"));
    const group = value ? 0 : 7;
    let next = order.slice(lastAt + 1).filter((w) => !written.includes(w));
    if (statement === "select" && lastAt < 0) next = ["from", ...next.filter((w) => w !== "from")];
    if (eng === "sqlserver") next = next.filter((w) => w !== "limit" && w !== "returning");
    if (eng !== "mysql") next = next.filter((w) => w !== "on duplicate key update");
    if (eng !== "postgresql" && eng !== "sqlite") next = next.filter((w) => w !== "on conflict");
    if (statement === "insert" && !(prev && prev.t === "punct" && prev.v === ")") && !words.includes("values") && !words.includes("select") && lastAt < 0) next = next.filter((w) => w === "values" || w === "select");
    add(next.map((w) => w.toUpperCase()), group);
    if (statement === "select" && written.includes("from") && !written.some((w) => order.indexOf(w) > 0) && value) add(JOINS, 1);
    if (statement === "select" && written.includes("from") && value) add(["UNION", "UNION ALL", "INTERSECT", "EXCEPT"], 3);
    if (value && /^(where|having|on)$/.test(clauseNameBefore(ctx) || "")) { add(["AND", "OR"], 0); add(["IS NULL", "IS NOT NULL", "IN", "NOT IN", "LIKE", "BETWEEN"], 1); }
    if (value && /^(order)$/.test(words.includes("order") ? "order" : "") && order.indexOf("order by") >= lastAt) add(["ASC", "DESC"], 1);
  }

  /** Whether a space typed here opens the list: after FROM, JOIN, ON, SET, SELECT, a joined table … not mid-expression. */
  function opensOnSpace(ctx, place) {
    const prev = ctx.tokens[ctx.cut - 1];
    const w = low(prev);
    const comma = prev && prev.t === "punct" && prev.v === ",";
    switch (place.kind) {
      case "table": case "join": case "joined": case "afterInsert": case "valuesStart": case "type": case "references": case "afterFrom": case "insertColumns":
        return true;
      case "on": return w === "on" || w === "and" || w === "or";
      case "set": return w === "set" || comma;
      case "select": return w === "select" || w === "distinct" || comma;
      case "groupBy": case "orderBy": return w === "by" || comma;
      case "expression": return w === "where" || w === "and" || w === "or" || w === "having";
      default: return false;
    }
  }

  function clauseNameBefore(ctx) {
    const level = ctx.before.filter((x) => x.depth === 0);
    for (let k = level.length - 1; k >= 0; k--) {
      const w = low(level[k].tok);
      if (CLAUSES.has(w)) return w;
    }
    return "";
  }

  /** The offset before the whitespace that ends text at `end`. */
  function trimEnd(text, end) {
    let e = end;
    while (e > 0 && /\s/.test(text[e - 1])) e--;
    return e;
  }

  /** A snippet's SQL words in the file's case (the placeholders left alone). */
  function casedSnippet(body, up) {
    return body.replace(/\$\{\d+:[^}]*\}|\b(SELECT|FROM|JOIN|ON|INSERT|INTO|VALUES|UPDATE|SET|WHERE|DELETE|WITH|AS|CREATE|TABLE|PRIMARY|KEY|INTEGER|TEXT)\b/g,
      (m, w) => (w ? up(w) : m));
  }

  /** A table's description, in Markdown: its columns with types and keys, and how it links. */
  function tableDoc(t, index) {
    const lines = [`**${t.name}**${t.schema ? ` · ${t.schema}` : ""}${t.view ? " · view" : ""}${t.mine ? " · made in this file" : ""}`];
    for (const c of t.detail.slice(0, 40)) lines.push(`- \`${c.name}\`${c.type ? ` ${c.type}` : ""}${c.key ? " · **PK**" : ""}${c.nullable === false && !c.key ? " · NOT NULL" : ""}`);
    if (t.detail.length > 40) lines.push(`- … ${t.detail.length - 40} more`);
    const links = (index.keysOf.get(t.name.toLowerCase()) || []).slice(0, 12);
    if (links.length) {
      lines.push("", "Links:");
      for (const k of links) lines.push(`- ${k.table}.${k.column} → ${k.refTable}.${k.refColumn}`);
    }
    return lines.join("\n");
  }

  // ---------------------------------------------------------------- hover and checks

  /** What a hover over a table, alias or column shows: {from, to, markdown}, or null. */
  function hover(text, offset, schema, engine) {
    const eng = engineOf(engine || (schema && schema.engine));
    const tokens = tokenize(text, eng);
    const tok = tokens.find((t) => isName(t) && t.s <= offset && offset < t.e);
    if (!tok) return null;
    const index = indexOf(schema, text, eng);
    const st = statementAt(tokens, tok.e, text.length);
    const { blocks } = readBlocks(st.tokens);
    const i = st.tokens.indexOf(tok);
    const prev = st.tokens[i - 1];
    const refs = blocks.flatMap((b) => b.refs.map((r) => ({ r, b })));
    if (prev && prev.t === "punct" && prev.v === "." && isName(st.tokens[i - 2])) {
      const owner = nameOf(st.tokens[i - 2]);
      const hit = refs.find((x) => x.r.alias && same(x.r.alias, owner)) || refs.find((x) => same(x.r.table, owner));
      const cols = hit ? columnsOfRef(index, blocks, hit.r, hit.b) : (tableOf(index, owner) || { detail: [] }).detail;
      const c = cols.find((x) => same(x.name, tok.v));
      if (c) return { from: tok.s, to: tok.e, markdown: `\`${hit ? hit.r.table : owner}.${c.name}\`${c.type ? ` ${c.type}` : ""}${c.key ? " · **PK**" : ""}${c.nullable === false && !c.key ? " · NOT NULL" : ""}` };
      const t = tableOf(index, tok.v, owner);
      return t ? { from: tok.s, to: tok.e, markdown: tableDoc(t, index) } : null;
    }
    const ref = refs.find((x) => x.r.tok === tok || x.r.aliasTok === tok);
    const t = ref ? tableOf(index, ref.r.table, ref.r.schema) : tableOf(index, tok.v);
    if (t) return { from: tok.s, to: tok.e, markdown: tableDoc(t, index) };
    const alias = refs.find((x) => x.r.alias && same(x.r.alias, tok.v));
    if (alias) {
      const at = tableOf(index, alias.r.table, alias.r.schema);
      return at ? { from: tok.s, to: tok.e, markdown: tableDoc(at, index) } : null;
    }
    // A bare column of the statement's tables.
    for (const x of refs) {
      const c = columnsOfRef(index, blocks, x.r, x.b).find((col) => same(col.name, tok.v));
      if (c) return { from: tok.s, to: tok.e, markdown: `\`${x.r.table}.${c.name}\`${c.type ? ` ${c.type}` : ""}${c.key ? " · **PK**" : ""}` };
    }
    return null;
  }

  /**
   * What looks wrong, once the database's tables are known: a table nobody has (not the database's, not made in the
   * file, not a WITH table), an alias's column its table doesn't have. Each: {from, to, message, severity: "warning"}.
   */
  function check(text, schema, engine) {
    const eng = engineOf(engine || (schema && schema.engine));
    const index = indexOf(schema, text, eng);
    if (!index.loaded) return [];
    const tokens = tokenize(text, eng);
    const out = [];
    let start = 0;
    for (let i = 0; i <= tokens.length; i++) {
      if (i < tokens.length && !(tokens[i].t === "punct" && tokens[i].v === ";")) continue;
      const st = tokens.slice(start, i).filter((t) => t.t !== "comment");
      start = i + 1;
      if (!st.length) continue;
      const first = low(st[0]);
      if (/^(create|drop|alter|grant|revoke|comment|vacuum|analyze|set|show|use|begin|commit|rollback|declare|exec|execute|call|do|copy)$/.test(first)) continue;
      const { blocks } = readBlocks(st);
      for (const b of blocks) {
        const ctes = ctesVisible(blocks, b);
        for (const r of b.refs) {
          if (r.derived !== undefined || r.func || !r.tok) continue;
          if (ctes.some((c) => same(c.name, r.table)) || tableOf(index, r.table, r.schema)) continue;
          if (r.schema && !index.schemas.some((s) => same(s, r.schema))) continue; // another schema or database: not known here
          out.push({ from: r.tok.s, to: r.end ?? r.tok.e, message: `Unknown table ${r.table}`, severity: "warning" });
        }
      }
      for (let k = 2; k < st.length; k++) {
        if (!(st[k - 1].t === "punct" && st[k - 1].v === "." && isName(st[k]) && isName(st[k - 2]))) continue;
        if (st[k + 1] && st[k + 1].t === "punct" && (st[k + 1].v === "." || st[k + 1].v === "(")) continue;
        const owner = nameOf(st[k - 2]);
        const hit = blocks.flatMap((b) => b.refs.map((r) => ({ r, b }))).find((x) => x.r.alias && same(x.r.alias, owner))
          || blocks.flatMap((b) => b.refs.map((r) => ({ r, b }))).find((x) => !x.r.alias && same(x.r.table, owner));
        if (!hit || hit.r.derived !== undefined || hit.r.func) continue;
        const cols = columnsOfRef(index, blocks, hit.r, hit.b);
        if (!cols.length) continue;
        if (!cols.some((c) => same(c.name, st[k].v))) out.push({ from: st[k].s, to: st[k].e, message: `${hit.r.table} has no column ${st[k].v}`, severity: "warning" });
      }
    }
    return out;
  }

  // ---------------------------------------------------------------- format (Ctrl+Alt+L)

  // Words the formatter writes in the file's keyword case. Not names: a word right after FROM / JOIN / INTO / UPDATE /
  // TABLE / AS or beside a "." keeps its case (a MySQL table name is case-sensitive on Linux).
  const FMT_WORDS = new Set(["select", "from", "where", "and", "or", "not", "in", "is", "null", "like", "ilike", "between", "join", "inner", "left",
    "right", "full", "outer", "cross", "natural", "on", "as", "by", "group", "order", "having", "limit", "offset", "union", "all", "distinct", "insert",
    "into", "values", "update", "set", "delete", "case", "when", "then", "else", "end", "exists", "asc", "desc", "create", "table", "alter", "drop",
    "primary", "foreign", "key", "references", "default", "unique", "with", "returning", "using", "over", "partition", "true", "false", "fetch",
    "lateral", "intersect", "except", "escape", "any", "some", "if", "add", "column", "constraint", "check", "index", "view", "truncate", "cascade",
    "nulls", "first", "last", "conflict", "do", "nothing", "duplicate", "window", "rows", "range", "preceding", "following", "unbounded", "current", "row"]);
  const NAME_AFTER = new Set(["from", "join", "into", "update", "table", "as", "references", "index", "view", "exists", "column", "constraint"]);
  // A clause starts its own line; the words that make it, longest first.
  const FMT_CLAUSES = [
    ["on", "duplicate", "key", "update"], ["left", "outer", "join"], ["right", "outer", "join"], ["full", "outer", "join"], ["natural", "left", "join"],
    ["union", "all"], ["group", "by"], ["order", "by"], ["insert", "into"], ["delete", "from"], ["left", "join"], ["right", "join"], ["full", "join"],
    ["inner", "join"], ["cross", "join"], ["natural", "join"], ["on", "conflict"], ["join"], ["select"], ["from"], ["where"], ["having"], ["limit"],
    ["offset"], ["fetch"], ["union"], ["intersect"], ["except"], ["values"], ["set"], ["returning"], ["window"], ["update"], ["delete"], ["using"]];
  const PROCEDURAL = /^(begin|declare|delimiter|do|if|while|loop|function|procedure|trigger|for|exec|execute|call)$/;
  const BINARY = new Set(["=", "<", ">", "<=", ">=", "<>", "!=", "||", "+", "-", "*", "/", "%", ":=", "->", "->>", "#>", "#>>", "@>", "<@", "&&"]);
  const IND = "    ";

  /**
   * The text laid out the way SQL style guides agree on: each clause on its own line (SELECT, FROM, JOINs, WHERE, GROUP BY
   * …), a long select or SET list one item a line, AND / OR of a WHERE on their own lines, a subquery and a CREATE
   * TABLE's columns indented inside their parentheses, several VALUES rows one a line, one blank line between
   * statements, keywords in the file's case. Only whitespace and keyword case change: a statement whose words wouldn't
   * come out the same, or that's procedural (BEGIN … END, a function's body, DELIMITER), is left as written.
   */
  function format(text, engine) {
    const eng = engineOf(engine);
    const toks = tokenize(text, eng);
    const up = caseOf(text);
    const pieces = [];
    let start = 0;
    for (let i = 0; i < toks.length; i++) {
      const t = toks[i];
      const go = eng === "sqlserver" && t.t === "word" && /^go$/i.test(t.v) && /(^|\n)[ \t]*$/.test(text.slice(0, t.s)) && /^[ \t]*(\r?\n|$)/.test(text.slice(t.e));
      if (t.t === "punct" && t.v === ";") {
        let end = i + 1;
        // A comment on the same line after the ";" stays with its statement.
        if (toks[end] && toks[end].t === "comment" && !/\n/.test(text.slice(t.e, toks[end].s))) end++;
        pieces.push(toks.slice(start, end));
        start = end;
        i = end - 1;
      } else if (go) {
        if (i > start) pieces.push(toks.slice(start, i));
        pieces.push([t]);
        start = i + 1;
      }
    }
    if (start < toks.length) pieces.push(toks.slice(start));
    if (!pieces.length) return text;
    const out = pieces.map((p) => formatStatement(text, p, eng, up)).filter((x) => x.length);
    return out.join("\n\n") + "\n";
  }

  function formatStatement(text, toks, eng, up) {
    const original = text.slice(toks[0].s, toks[toks.length - 1].e).trim();
    const words = toks.filter((t) => t.t === "word").map((t) => t.v.toLowerCase());
    if (words.some((w) => PROCEDURAL.test(w)) || toks.some((t) => t.t === "string" && t.dollar)) return original;
    const src = (t) => text.slice(t.s, t.e);
    const lines = [];
    let cur = "";
    let fresh = true;
    const nl = (indent) => { if (cur.trim()) lines.push(cur.replace(/\s+$/, "")); cur = indent; fresh = true; };
    const put = (str, space) => { if (!fresh && space) cur += " "; cur += str; fresh = false; };
    const indentOf = () => /^ */.exec(cur)[0];
    // Frames: the statement, then each "(": its kind (sub: a subquery, defs: CREATE TABLE's columns, call: anything
    // else, inline), the indent its lines take, the clause it's in, whether its list breaks a line per item.
    const frames = [{ kind: "stmt", base: "", clause: "", breaks: false, between: false }];
    const top = () => frames[frames.length - 1];
    const lowAt = (k) => (toks[k] && toks[k].t === "word" ? toks[k].v.toLowerCase() : "");
    const nextSig = (k) => { let j = k + 1; while (toks[j] && toks[j].t === "comment") j++; return j; };
    // The words of a clause starting at k (FMT_CLAUSES' longest match), or null.
    const clauseAt = (k) => {
      for (const c of FMT_CLAUSES) if (c.every((w, n) => lowAt(k + n) === w)) return c;
      return null;
    };
    // Whether the list a clause starts at k is long: several items over 60 characters, or four and more.
    const longList = (k) => {
      let depth = 0, commas = 0, len = 0;
      for (let j = k; j < toks.length; j++) {
        const t = toks[j];
        if (t.t === "punct" && t.v === "(") depth++;
        else if (t.t === "punct" && t.v === ")") { if (depth === 0) break; depth--; }
        else if (depth === 0 && t.t === "punct" && (t.v === ";")) break;
        else if (depth === 0 && t.t === "punct" && t.v === ",") commas++;
        else if (depth === 0 && j > k && clauseAt(j)) break;
        len += t.e - t.s + 1;
      }
      return commas >= 3 || (commas >= 1 && len > 60);
    };
    let prev = null;
    let unary = false;
    for (let i = 0; i < toks.length; i++) {
      const t = toks[i];
      const f = top();
      const w = t.t === "word" ? t.v.toLowerCase() : "";
      if (t.t === "comment") {
        put(src(t).replace(/\s+$/, ""), !fresh);
        if (t.line) nl(indentOf());
        prev = t;
        continue;
      }
      // A clause: its own line in a statement or a subquery.
      const clause = (f.kind === "stmt" || f.kind === "sub") && t.t === "word" && !(prev && prev.t === "punct" && prev.v === ".") ? clauseAt(i) : null;
      const isJoinOn = clause && clause[0] === "on" && clause.length === 1;
      if (clause && !isJoinOn && !(clause[0] === "using" && f.clause !== "delete from") && !(clause[0] === "set" && f.clause === "on duplicate key update")
        && !(clause[0] === "update" && f.clause === "on duplicate key update") && !(clause[0] === "select" && /^(insert into|union|union all|intersect|except)$/.test(f.clause) && false)) {
        if (!(lines.length === 0 && fresh && !cur.trim())) nl(f.base);
        const name = clause.join(" ");
        put(clause.map((x) => up(x)).join(" "), true);
        f.clause = name;
        f.between = false;
        f.breaks = (name === "select" || name === "set" || name === "values" || name === "returning" || name === "group by" || name === "order by") && longList(i + clause.length);
        if (name === "select" && /^(distinct|all)$/.test(lowAt(i + 1))) { put(up(toks[i + 1].v), true); i++; }
        if (f.breaks) nl(f.base + IND);
        i += clause.length - 1;
        prev = toks[i];
        unary = false;
        continue;
      }
      if (t.t === "punct" && t.v === "(") {
        const j = nextSig(i);
        const sub = /^(select|with)$/.test(lowAt(j));
        const defs = !sub && frames.length === 1 && words[0] === "create" && words.includes("table") && f.kind === "stmt" && !frames.some((x) => x.kind === "defs") && /^(table|exists)$/.test(lowAt(i - 2) || lowAt(i - 4) || "") ;
        const call = prev && (prev.t === "word" || prev.t === "ident") && prev.e === t.s && !FMT_WORDS.has(low(prev));
        put("(", !call && !(prev && prev.t === "punct" && prev.v === "(") && !fresh);
        const kind = sub ? "sub" : defs || (words[0] === "create" && f.kind === "stmt" && frames.length === 1 && /^(table)$/.test(words[1] || "") && !frames.some((x) => x.kind === "defs")) && !call ? "defs" : "call";
        frames.push({ kind, base: indentOf() + IND, close: indentOf(), clause: "", breaks: kind === "defs", between: false });
        if (kind !== "call") nl(indentOf() + IND);
        prev = t;
        unary = false;
        continue;
      }
      if (t.t === "punct" && t.v === ")") {
        if (frames.length > 1) {
          const g = frames.pop();
          if (g.kind !== "call") nl(g.close);
        }
        put(")", false);
        prev = t;
        continue;
      }
      if (t.t === "punct" && t.v === ",") {
        put(",", false);
        if (f.breaks) nl(f.kind === "defs" ? f.base : f.base + IND);
        prev = t;
        unary = false;
        continue;
      }
      if (t.t === "punct" && t.v === ";") { put(";", false); prev = t; continue; }
      // AND / OR of a WHERE, HAVING or ON: a line each (not BETWEEN's AND).
      if ((w === "and" || w === "or") && (f.kind === "stmt" || f.kind === "sub") && /^(where|having)$/.test(f.clause)) {
        if (w === "and" && f.between) { f.between = false; put(up(t.v), true); prev = t; continue; }
        nl(f.base + "  ");
        put(up(t.v), true);
        prev = t;
        unary = false;
        continue;
      }
      if (w === "between") f.between = true;
      // Everything else: spaced as SQL is read.
      let text0 = src(t);
      if (t.t === "word" && FMT_WORDS.has(w) && !(prev && prev.t === "punct" && prev.v === ".") && !(toks[i + 1] && toks[i + 1].t === "punct" && toks[i + 1].v === ".")
        && !(prev && prev.t === "word" && NAME_AFTER.has(prev.v.toLowerCase()) && !FMT_WORDS.has(w === "select" ? "" : "~"))) text0 = up(t.v);
      let space = !fresh;
      if (prev) {
        if (prev.t === "punct" && (prev.v === "(" || prev.v === ".")) space = false;
        if (prev.t === "op" && (prev.v === "::" || prev.v === ".")) space = false;
        if (unary) space = false;
      }
      if (t.t === "punct" && t.v === ".") space = false;
      if (t.t === "op" && t.v === "::") space = false;
      unary = false;
      if (t.t === "op" && (t.v === "-" || t.v === "+") && (!prev || prev.t === "op" || (prev.t === "punct" && prev.v !== ")") || (prev.t === "word" && WANTS_MORE.has(prev.v.toLowerCase())))) unary = true;
      if (t.t === "op" && !BINARY.has(t.v) && t.v !== "::") space = space && t.s > 0 && /\s/.test(text[t.s - 1]);
      if (t.t === "op" && t.v === "*" && prev && ((prev.t === "punct" && (prev.v === "(" || prev.v === ".")) )) space = false;
      if (prev && prev.t === "op" && !BINARY.has(prev.v) && prev.v !== "::" && !/\s/.test(text[t.s - 1] || "")) space = false;
      put(text0, space);
      prev = t;
    }
    nl("");
    const result = lines.join("\n").trim();
    // Nothing but whitespace and case changed, else it stays as written.
    const sig = (x) => tokenize(x, eng).map((k) => (k.t === "word" ? k.v.toLowerCase() : k.t === "comment" ? x.slice(k.s, k.e).trim() : x.slice(k.s, k.e))).join("\u0001");
    return sig(result) === sig(original) ? result : original;
  }

  return { suggest, hover, check, format, tokenize, analyze, aliasFor, ownTables, engineOf, linksBetween: (schema, a, b) => linksBetween(indexOf(schema, "", ""), a, b) };
});
