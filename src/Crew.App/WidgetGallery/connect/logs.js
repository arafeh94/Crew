// Connect's log logic, without the page: the Backend viewer (the API's request and app lines), the query language,
// facets, the volume chart, the live-tail cursor, and errors in plain words. Loaded by index.html (window.ConnectLogs)
// and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === 'object' && module.exports) module.exports = make();
  else root.ConnectLogs = make();
})(typeof self !== 'undefined' ? self : this, function () {
  const LEVELS = ['INFO', 'WARN', 'ERROR'];

  /** A level from free text: errors and tracebacks, then warnings, else info. */
  function levelOf(text) {
    if (/\b(ERROR|CRITICAL|FATAL)\b|Traceback \(most recent call last\)|\bException\b/.test(text)) return 'ERROR';
    if (/\bWARN(ING)?\b/.test(text)) return 'WARN';
    return 'INFO';
  }

  /** Python's level names → ours. */
  function normLevel(v) {
    const s = String(v || '').toUpperCase();
    if (s === 'ERROR' || s === 'CRITICAL' || s === 'FATAL' || s === 'EXCEPTION') return 'ERROR';
    if (s === 'WARN' || s === 'WARNING') return 'WARN';
    if (s === 'INFO' || s === 'DEBUG' || s === 'TRACE') return 'INFO';
    return null;
  }

  // ---------------------------------------------------------------- Python literals

  /**
   * A Python literal as `repr()` prints it (dicts, lists, tuples, strings, numbers, True/False/None) → the JS value,
   * or undefined if the text isn't one. The API's app logger prints its events this way ({'path': '/x', 'kind': 'app'}).
   */
  function pyLiteral(src) {
    let i = 0;
    const n = src.length;
    const ws = () => { while (i < n && /\s/.test(src[i])) i++; };
    const fail = () => { throw 0; };
    function str() {
      const q = src[i++];
      let out = '';
      while (i < n && src[i] !== q) {
        let c = src[i++];
        if (c === '\\') {
          const e = src[i++];
          const map = { n: '\n', t: '\t', r: '\r', '\\': '\\', "'": "'", '"': '"', '0': '\0', b: '\b', f: '\f' };
          if (e in map) c = map[e];
          else if (e === 'x') { c = String.fromCharCode(parseInt(src.substr(i, 2), 16)); i += 2; }
          else if (e === 'u') { c = String.fromCharCode(parseInt(src.substr(i, 4), 16)); i += 4; }
          else if (e === 'U') { c = String.fromCodePoint(parseInt(src.substr(i, 8), 16)); i += 8; }
          else c = '\\' + e;
        }
        out += c;
      }
      if (src[i] !== q) fail();
      i++;
      return out;
    }
    function seq(close) {
      const out = [];
      ws();
      if (src[i] === close) { i++; return out; }
      for (;;) {
        out.push(val());
        ws();
        if (src[i] === ',') { i++; ws(); if (src[i] === close) { i++; return out; } continue; }
        if (src[i] === close) { i++; return out; }
        fail();
      }
    }
    function val() {
      ws();
      const c = src[i];
      if (c === '{') {
        i++;
        const o = {};
        ws();
        if (src[i] === '}') { i++; return o; }
        for (;;) {
          const k = val();
          ws();
          if (src[i++] !== ':') fail();
          o[String(k)] = val();
          ws();
          if (src[i] === ',') { i++; ws(); if (src[i] === '}') { i++; return o; } continue; }
          if (src[i] === '}') { i++; return o; }
          fail();
        }
      }
      if (c === '[') { i++; return seq(']'); }
      if (c === '(') { i++; return seq(')'); }
      if (c === "'" || c === '"') return str();
      const m = /^(?:True|False|None|-?(?:\d+\.?\d*(?:[eE][+-]?\d+)?|\.\d+)|-?inf|nan)/.exec(src.slice(i, i + 40));
      if (!m) {
        // datetime.datetime(…), UUID('…'), Decimal('…'): kept as their text
        const call = /^[A-Za-z_][\w.]*\(/.exec(src.slice(i, i + 80));
        if (!call) fail();
        const start = i;
        i += call[0].length;
        let depth = 1;
        while (i < n && depth) { if (src[i] === '(') depth++; else if (src[i] === ')') depth--; else if (src[i] === "'" || src[i] === '"') { str(); continue; } i++; }
        return src.slice(start, i);
      }
      i += m[0].length;
      const t = m[0];
      return t === 'True' ? true : t === 'False' ? false : t === 'None' ? null : t.endsWith('inf') || t === 'nan' ? t : Number(t);
    }
    try {
      const v = val();
      ws();
      return i === n ? v : undefined;
    } catch { return undefined; }
  }

  /** A JSON or Python-literal object at the end of a line: {prefix, obj}, or null. */
  function tailObject(msg) {
    const end = msg.trimEnd();
    if (!end.endsWith('}')) return null;
    for (let at = msg.indexOf('{'); at >= 0; at = msg.indexOf('{', at + 1)) {
      const part = end.slice(at);
      let obj;
      try { obj = JSON.parse(part); } catch { obj = pyLiteral(part); }
      if (obj && typeof obj === 'object' && !Array.isArray(obj)) return { prefix: msg.slice(0, at).trim(), obj };
      if (at > 400) break; // a long prefix: not one of ours
    }
    return null;
  }

  // ---------------------------------------------------------------- tracebacks

  /** Trims a source path to the project's part: /app/app/x.py → app/x.py, …/site-packages/sqlalchemy/x.py → sqlalchemy/x.py. */
  function shortPath(file) {
    const f = file.replace(/\\/g, '/');
    const lib = /(?:site|dist)-packages\/(.+)$/.exec(f) || /\/lib\/python[\d.]+\/(.+)$/.exec(f);
    if (lib) return lib[1];
    const app = /\/app\/((?:app|core)\/.+)$/.exec(f) || /^\/(?:app|code|srv|src)\/(.+)$/.exec(f);
    return app ? app[1] : f.replace(/^\//, '');
  }

  const isLibrary = file => /(?:site|dist)-packages\/|\/lib\/python[\d.]+\/|^<frozen /.test(file.replace(/\\/g, '/'));

  /** A Python traceback's frames (outermost first), and its last line (the exception). */
  function traceback(text) {
    const frames = [];
    // Each frame, with the source line Python prints under it when it has one.
    const re = /File "([^"]+)", line (\d+), in ([^\n]+)(?:\r?\n(?![ \t]*File ")[ \t]+([^\r\n]+))?/g;
    let m;
    while ((m = re.exec(text))) frames.push({ file: shortPath(m[1]), path: m[1], line: +m[2], fn: m[3].trim(), code: m[4] ? m[4].trim() : '', app: !isLibrary(m[1]) });
    const lines = text.trim().split('\n').map(s => s.trim()).filter(Boolean);
    const last = lines.length ? lines[lines.length - 1] : '';
    return { frames, error: /^[\w.]+(Error|Exception|Warning|Exit|Interrupt)\b|^[\w.]+: /.test(last) ? last : '' };
  }

  // ---------------------------------------------------------------- the Backend viewer

  const ACCESS = /^(?:(DEBUG|INFO|WARNING|ERROR|CRITICAL):\s+)?(\S+?:\d+) - "(\w+) (\S+) HTTP\/[\d.]+" (\d{3})/;
  const PREFIX = /^(?:\[?(\d{4}-\d\d-\d\d[ T][\d:.,]+(?:Z|[+-]\d\d:?\d\d)?)\]?\s+)?\[?(DEBUG|INFO|WARNING|WARN|ERROR|CRITICAL|FATAL)\]?(?::\s*|\s+)(?:([\w.]+)(?::\s*|\s+-\s+))?/;

  const num = v => (v === null || v === undefined || v === '' || isNaN(+v) ? null : +v);

  /** A string holding JSON (the logger stores bodies and params that way) → the value; text stays text. */
  function unpack(v) {
    if (typeof v !== 'string') return v;
    const s = v.trim();
    if (!/^[[{"]/.test(s)) return v;
    try { return JSON.parse(s); } catch { return v; }
  }

  /** The query string of a request from the logged query_params. */
  function queryString(q) {
    const o = unpack(q);
    if (!o || typeof o !== 'object') return '';
    const parts = Object.entries(o).map(([k, v]) => `${encodeURIComponent(k)}=${encodeURIComponent(typeof v === 'object' ? JSON.stringify(v) : v)}`);
    return parts.length ? '?' + parts.join('&') : '';
  }

  /** The endpoint group of a path: its first part, with version/api/public parts kept together (/v1/public/tamm). */
  function endpointGroup(path) {
    const parts = String(path || '').split('?')[0].split('/').filter(Boolean);
    if (!parts.length) return '/';
    let n = 1;
    while (n < parts.length && /^(v\d+|api|public)$/i.test(parts[n - 1])) n++;
    return '/' + parts.slice(0, n).join('/');
  }

  const statusTone = v => (v === null || v === undefined || v === '' ? 'muted' : v >= 500 ? 'error' : v >= 400 ? 'warn' : v >= 200 && v < 300 ? 'ok' : '');
  const latencyTone = v => (v === null || v === undefined ? 'muted' : v >= 500 ? 'error' : v >= 120 ? 'warn' : '');

  function parseTime(s) {
    if (!s) return null;
    const t = Date.parse(String(s).replace(',', '.').replace(' ', 'T'));
    return isNaN(t) ? null : t;
  }

  const secs = v => (v === null || v === undefined ? null : Math.round(v * 1000 * 10) / 10);

  /** One CloudWatch event of the API's log → a LogEvent (see kinds.js for the shape). */
  function parseBackend(raw) {
    const text = raw.message || '';
    const base = { id: raw.eventId, ts: raw.timestamp, stream: raw.logStreamName || '', text, json: null };
    const first = text.split('\n')[0];

    const acc = ACCESS.exec(first);
    if (acc) {
      const [, lvl, client, method, path, status] = acc;
      const st = +status;
      return {
        ...base,
        level: st >= 500 ? 'ERROR' : st >= 400 ? 'WARN' : normLevel(lvl) || 'INFO',
        title: `${method} ${path}`,
        access: true,
        fields: { method, path, route: path.split('?')[0], status: st, client: client.replace(/:\d+$/, ''), group: endpointGroup(path) },
        detail: { grid: [['client', client]] },
      };
    }

    let obj = null, prefix = text;
    const whole = text.trim();
    if (whole.startsWith('{')) {
      try { obj = JSON.parse(whole); } catch { obj = pyLiteral(whole) || null; }
      if (obj) prefix = '';
    }
    if (!obj) { const t = tailObject(text); if (t) { obj = t.obj; prefix = t.prefix; } }

    const pre = PREFIX.exec(prefix) || [];
    const preLevel = normLevel(pre[2]);
    const logger = pre[3] || null;

    if (!obj || typeof obj !== 'object') {
      const tb = /Traceback \(most recent call last\)|File "[^"]+", line \d+/.test(text) ? traceback(text) : null;
      const msg = prefix.slice(pre[0] ? pre[0].length : 0).trim() || first;
      return {
        ...base,
        ts: parseTime(pre[1]) ?? raw.timestamp,
        level: preLevel || levelOf(text),
        title: msg.split('\n')[0],
        fields: { logger, message: msg },
        detail: { grid: logger ? [['logger', logger]] : [], ...(tb && tb.frames.length ? { stack: tb.frames } : {}), ...(text.includes('\n') ? { code: { lang: 'text', text } } : {}) },
      };
    }

    const o = obj;
    const status = num(o.status_code ?? o.status ?? o.http_status_code);
    const method = o.method || null;
    const path = o.path || null;
    const latency = o.process_time != null ? secs(num(o.process_time)) : num(o.latency_ms ?? o.duration_ms);
    const ts = parseTime(o.timestamp || o.created_at || o.started_at || pre[1]) ?? raw.timestamp;
    const kind = o.kind || o.event_type || null;
    const tb = o.stack_trace ? traceback(String(o.stack_trace)) : null;
    const stack = Array.isArray(o.stack)
      ? o.stack.map(f => (typeof f === 'object' && f ? { file: shortPath(String(f.file || f.filename || '')), line: +(f.line || f.lineno || 0), fn: String(f.fn || f.function || f.name || ''), app: f.app ?? !isLibrary(String(f.file || f.filename || '')) } : null)).filter(Boolean)
      : tb ? tb.frames : null;

    let level = normLevel(o.level || o.levelname) || preLevel;
    if (status >= 500 || o.error_class) level = 'ERROR';
    else if (status >= 400 && level !== 'ERROR') level = 'WARN';
    if (!level) level = 'INFO';

    let title;
    if (method && path) title = `${method} ${path}${queryString(o.query_params)}`;
    else if (o.message || o.msg) title = String(o.message || o.msg);
    else if (o.action) title = `${o.action} ${o.entity_type || ''}${o.entity_id != null ? ' #' + o.entity_id : ''}`.trim();
    else if (o.provider || o.model) title = `${o.feature || 'AI'} · ${o.model || o.provider} · ${o.status || ''}`.trim();
    else if (o.event_type && o.outcome) title = `${o.event_type} · ${o.outcome}`;
    else title = prefix.slice(pre[0] ? pre[0].length : 0).trim() || JSON.stringify(o).slice(0, 200);
    title = title.split('\n')[0];

    const user = num(o.user_id);
    const actor = num(o.actor_user_id);
    const fields = {
      method, path, route: path ? String(path).split('?')[0] : null, status, latency,
      user, actor, tenant: num(o.tenant_id), institute: num(o.institute_id),
      trace: o.trace_id || null, feature: o.feature || null, kind,
      logger: o.logger || o.name || logger, group: path ? endpointGroup(path) : null,
      error: o.error_class || null, source: o.source || (stack && stack.length ? (() => { const app = stack.filter(f => f.app); const f = (app.length ? app : stack)[(app.length ? app : stack).length - 1]; return `${f.file}:${f.line}`; })() : null),
      message: o.message || o.msg || o.error_message || null,
    };

    const grid = [];
    if (fields.source) grid.push(['source', fields.source]);
    if (o.during) grid.push(['during', String(o.during)]);
    if (fields.trace) grid.push(['trace_id', fields.trace]);
    if (user != null || actor != null) grid.push(['user / actor', actor != null && actor !== user ? `${user ?? '—'} ← impersonated by ${actor}` : String(user)]);
    if (fields.tenant != null) grid.push(['tenant', String(fields.tenant) + (fields.institute != null ? ` · institute ${fields.institute}` : '')]);
    if (fields.feature) grid.push(['feature', fields.feature]);
    if (status != null) grid.push(['status', String(status)]);
    if (latency != null) grid.push(['latency', `${latency} ms`]);
    if (o.error_class) grid.push(['error', `${o.error_class}${o.error_message ? ': ' + o.error_message : ''}`]);

    const blocks = [];
    for (const [key, label] of [['request_body', 'Request'], ['response_body', 'Response']]) {
      if (o[key] == null) continue;
      const v = unpack(o[key]);
      blocks.push({ title: label, lang: typeof v === 'object' ? 'json' : 'text', text: typeof v === 'object' ? JSON.stringify(v, null, 2) : String(v) });
    }

    return {
      ...base, ts, level, title, fields, json: o,
      detail: {
        grid,
        ...(stack && stack.length ? { stack } : {}),
        ...(o.stack_trace ? { code: { lang: 'text', text: String(o.stack_trace) } } : {}),
        ...(blocks.length ? { blocks } : {}),
      },
    };
  }

  const backend = {
    id: 'backend',
    label: 'Backend',
    description: 'FastAPI requests: method, path, status, latency, user, tenant.',
    match: g => (/backend|api|web|server|app/i.test(g) && !/celery|worker|rds|redis|elasticache|opensearch|codebuild|lambda/i.test(g) ? 0.6 : 0.1),
    columns: [
      { key: 'request', label: 'Request', width: 'flex', mono: true },
      { key: 'status', label: 'Status', width: 56, mono: true, tone: statusTone, format: v => (v == null ? '—' : String(v)) },
      { key: 'latency', label: 'Latency', width: 80, align: 'right', mono: true, tone: latencyTone, format: v => (v == null ? '' : v >= 1000 ? (v / 1000).toFixed(2) + ' s' : Math.round(v) + ' ms') },
      { key: 'user', label: 'User', width: 90, mono: true, format: (v, ev) => (v == null ? '' : String(v)) },
      { key: 'tenant', label: 'Tenant', width: 70, mono: true, format: v => (v == null ? '' : String(v)) },
    ],
    facets: [
      { key: 'level', title: 'Level' },
      { key: 'status', title: 'Status', bucket: v => (v == null ? null : Math.floor(v / 100) + 'xx') },
      { key: 'tenant', title: 'Tenant' },
      { key: 'group', title: 'Endpoint group' },
    ],
    parse: parseBackend,
    // A traceback printed line by line: each line after the first one joins it.
    continues: (prev, raw) => /^(\s+File "|\s{2,}\S|Traceback \(most recent call last\)|During handling|The above exception|[\w.]+(Error|Exception): )/.test(raw.message || '')
      && prev.stream === (raw.logStreamName || '') && Math.abs(raw.timestamp - prev.ts) < 5000 && !prev.json,
    append(prev, raw) {
      const text = prev.text + '\n' + (raw.message || '');
      const tb = traceback(text);
      return {
        ...prev, text, level: tb.frames.length || /Error|Exception/.test(raw.message) ? 'ERROR' : prev.level,
        detail: { ...prev.detail, ...(tb.frames.length ? { stack: tb.frames } : {}), code: { lang: 'text', text } },
      };
    },
  };

  /** The Request column: method (or logger) as its lead word, then the path (or message). */
  function requestCell(ev) {
    const f = ev.fields || {};
    if (f.method && f.path != null) return { lead: f.method, rest: ev.title.slice(f.method.length + 1) };
    if (f.logger) return { lead: f.logger.split('.').pop(), rest: ev.title };
    return { lead: '', rest: ev.title };
  }

  // ---------------------------------------------------------------- access lines

  /**
   * Pairs uvicorn access lines with their request's JSON line (same method, path, status, task, within 10 s), so a
   * request is one row with an "Access line" tab. add() returns the request a line joined, or null to show it as a row.
   */
  function Pairer(windowMs = 10000) {
    const pending = new Map(); // key → events waiting for their partner
    const keyOf = ev => `${ev.stream}|${ev.fields.method}|${ev.fields.route}|${ev.fields.status}`;
    function take(key, ts, want) {
      const list = pending.get(key);
      if (!list) return null;
      const i = list.findIndex(e => !!e.access === want && Math.abs(e.ts - ts) <= windowMs);
      if (i < 0) return null;
      const [e] = list.splice(i, 1);
      if (!list.length) pending.delete(key);
      return e;
    }
    return {
      /** ev: a parsed event. Returns {pair: [request, access]} when it completes one, else null. */
      add(ev) {
        if (!ev.fields || !ev.fields.method || ev.fields.status == null) return null;
        const key = keyOf(ev);
        const other = take(key, ev.ts, !ev.access);
        if (other) return { pair: ev.access ? [other, ev] : [ev, other] };
        const list = pending.get(key) || [];
        list.push(ev);
        pending.set(key, list);
        return null;
      },
      /** Forgets events older than `before` (ms). */
      prune(before) {
        for (const [k, list] of pending) {
          const keep = list.filter(e => e.ts >= before);
          if (keep.length) pending.set(k, keep); else pending.delete(k);
        }
      },
    };
  }

  // ---------------------------------------------------------------- query language

  const ALIASES = {
    tenant_id: 'tenant', status_code: 'status', user_id: 'user', actor_user_id: 'actor', institute_id: 'institute',
    trace_id: 'trace', duration: 'latency', duration_ms: 'latency', latency_ms: 'latency', process_time: 'latency',
    endpoint: 'group', msg: 'message', task_name: 'task',
  };

  /**
   * Parses a search: words are ANDed, `OR` joins the terms around it (and binds tighter than the space, so
   * `tenant_id:46 OR tenant_id:9 status:5xx` is (46 or 9) and 5xx), `-` negates, ( ) group. A term is free text,
   * "a phrase", field:value, field:* (has a value), field:/v1/public/* (wildcards), field:>500, status:5xx.
   */
  function parseQuery(q) {
    const toks = [];
    const re = /\s*(\(|\)|-?"(?:[^"\\]|\\.)*"|-?[^\s()"]+(?:"(?:[^"\\]|\\.)*")?)/y;
    let m;
    const s = String(q || '');
    while (re.lastIndex < s.length && (m = re.exec(s))) toks.push(m[1]);
    if (s.slice(re.lastIndex).trim()) throw new Error('Unclosed quote');
    let i = 0;
    function term(t) {
      let neg = false;
      if (t.startsWith('-') && t.length > 1) { neg = true; t = t.slice(1); }
      const unq = v => (v.startsWith('"') && v.endsWith('"') ? v.slice(1, -1).replace(/\\(.)/g, '$1') : v);
      const fm = /^([A-Za-z_][\w.]*):(.*)$/.exec(t);
      if (fm && !t.startsWith('"')) {
        const field = ALIASES[fm[1]] || fm[1];
        let v = unq(fm[2]);
        let op = '=';
        const cmp = /^(>=|<=|>|<)(.+)$/.exec(v);
        if (cmp) { op = cmp[1]; v = cmp[2]; }
        return { type: 'field', field, op, value: v, neg, raw: (neg ? '-' : '') + t };
      }
      return { type: 'text', value: unq(t).toLowerCase(), neg, raw: (neg ? '-' : '') + t };
    }
    function primary() {
      const t = toks[i++];
      if (t === undefined) throw new Error('The search ends too early');
      if (t === '(' || t === '-(') {
        const e = and(')');
        if (toks[i++] !== ')') throw new Error('Missing )');
        return t === '-(' ? { type: 'not', e } : e;
      }
      if (t === ')') throw new Error('Unexpected )');
      return term(t);
    }
    function or() {
      const items = [primary()];
      while (toks[i] === 'OR') { i++; items.push(primary()); }
      return items.length === 1 ? items[0] : { type: 'or', items };
    }
    function and(close) {
      const items = [];
      while (i < toks.length && toks[i] !== close) {
        if (toks[i] === 'AND') { i++; continue; }
        items.push(or());
      }
      return items.length === 1 ? items[0] : { type: 'and', items };
    }
    const ast = and(undefined);
    if (i < toks.length) throw new Error('Unexpected ' + toks[i]);
    return ast;
  }

  const wildcard = v => new RegExp('^' + v.split('*').map(p => p.replace(/[.+?^${}()|[\]\\]/g, '\\$&')).join('.*') + '$', 'i');

  /** The value a query field or facet reads from an event. */
  function valueOf(ev, field) {
    if (field === 'level') return ev.level;
    if (field === 'message' || field === 'title') return ev.title;
    if (field === 'stream') return ev.stream;
    const f = ev.fields || {};
    if (field in f) return f[field];
    if (ev.json && field in ev.json) return ev.json[field];
    return undefined;
  }

  function fieldMatches(ev, t) {
    const v = valueOf(ev, t.field);
    if (t.value === '*' && t.op === '=') return v !== undefined && v !== null && v !== '';
    if (v === undefined || v === null) return false;
    if (t.op !== '=') {
      const a = typeof v === 'number' ? v : parseFloat(v);
      const b = parseFloat(t.value);
      if (isNaN(a) || isNaN(b)) return false;
      return t.op === '>' ? a > b : t.op === '<' ? a < b : t.op === '>=' ? a >= b : a <= b;
    }
    const sv = String(v);
    if (/^\dxx$/i.test(t.value) && typeof v === 'number') return Math.floor(v / 100) === +t.value[0];
    if (t.field === 'level') return sv.toUpperCase() === (normLevel(t.value) || t.value.toUpperCase());
    if (t.value.includes('*')) return wildcard(t.value).test(sv);
    return sv.toLowerCase() === t.value.toLowerCase();
  }

  /** A predicate for parsed queries (or a query string). An empty search matches everything. */
  function compile(q) {
    const ast = typeof q === 'string' ? (q.trim() ? parseQuery(q) : null) : q;
    if (!ast || (ast.type === 'and' && !ast.items.length)) return () => true;
    function test(e, ev) {
      switch (e.type) {
        case 'and': return e.items.every(x => test(x, ev));
        case 'or': return e.items.some(x => test(x, ev));
        case 'not': return !test(e.e, ev);
        case 'text': { const hit = (ev.text || '').toLowerCase().includes(e.value) || (ev.title || '').toLowerCase().includes(e.value); return e.neg ? !hit : hit; }
        case 'field': { const hit = fieldMatches(ev, e); return e.neg ? !hit : hit; }
      }
      return true;
    }
    return ev => test(ast, ev);
  }

  const quoteValue = v => (/[\s()"]/.test(v) ? `"${v.replace(/(["\\])/g, '\\$1')}"` : v);

  /** The search with a facet item excluded (`-key:value` added) or included again (that term removed). */
  function toggleFacet(q, key, value, on) {
    const term = `-${key}:${quoteValue(String(value))}`;
    const words = String(q || '').trim();
    const parts = words ? words.split(/\s+(?=(?:[^"]*"[^"]*")*[^"]*$)/) : [];
    const rest = parts.filter(p => p !== term);
    if (!on) rest.push(term);
    return rest.join(' ');
  }

  /**
   * The search with a whole facet group ticked (its exclusions removed, whatever was unticked) or unticked (each of
   * `values` excluded): the group's All and None.
   */
  function toggleGroup(q, key, values, on) {
    let next = withoutExclusions(q, [key]).replace(/\s+/g, ' ').trim();
    if (!on) for (const v of values) next = toggleFacet(next, key, v, false);
    return next;
  }

  /**
   * The facet items a group lists: all of them while it's opened (Show more) or short; else the first `limit` (the
   * busiest) and, past them, the exceptions: unticked ones while most are ticked, ticked ones while most aren't (after
   * None), so what the search singles out stays in sight. `hidden`: how many more there are.
   */
  function shownFacets(items, open, limit = FACETS_SHOWN) {
    if (open || items.length <= limit) return { shown: items, hidden: 0 };
    const mostlyOn = items.filter(it => it.on).length * 2 >= items.length;
    const shown = items.filter((it, i) => i < limit || it.on !== mostlyOn);
    return { shown, hidden: items.length - shown.length };
  }

  /** How many items a long facet group lists before its Show more. */
  const FACETS_SHOWN = 8;

  /** The facet items the search excludes: {key: Set(values)}. */
  function excluded(q) {
    const out = {};
    const re = /(?:^|\s)-([A-Za-z_][\w.]*):("(?:[^"\\]|\\.)*"|\S+)/g;
    let m;
    while ((m = re.exec(String(q || '')))) {
      const v = m[2].startsWith('"') ? m[2].slice(1, -1).replace(/\\(.)/g, '$1') : m[2];
      (out[ALIASES[m[1]] || m[1]] = out[ALIASES[m[1]] || m[1]] || new Set()).add(v);
    }
    return out;
  }

  /** The search without its facet exclusions (what facet counts are taken over). */
  function withoutExclusions(q, keys) {
    const ks = new Set(keys);
    return String(q || '').replace(/(?:^|\s)-([A-Za-z_][\w.]*):("(?:[^"\\]|\\.)*"|\S+)/g, (all, k) => (ks.has(ALIASES[k] || k) ? '' : all)).trim();
  }

  /**
   * Facet groups with all their items and counts: [{key, title, items: [{value, label, count, on}]}]. Counted over the
   * events the search matches without its facet exclusions, so an unticked item keeps its count. Items that drop to 0
   * stay listed (`seen` remembers them).
   */
  function facets(events, kind, q, seen = {}) {
    const keys = kind.facets.map(f => f.key);
    let match;
    try { match = compile(withoutExclusions(q, keys)); } catch { match = () => true; }
    const off = excluded(q);
    const groups = kind.facets.map(f => ({ key: f.key, title: f.title, counts: new Map() }));
    for (const ev of events) {
      if (!match(ev)) continue;
      for (let g = 0; g < groups.length; g++) {
        const f = kind.facets[g];
        let v = valueOf(ev, f.key);
        if (f.bucket) v = f.bucket(v, ev);
        if (v === undefined || v === null || v === '') continue;
        const k = String(v);
        groups[g].counts.set(k, (groups[g].counts.get(k) || 0) + 1);
      }
    }
    return groups.map(g => {
      const known = (seen[g.key] = seen[g.key] || new Set());
      for (const k of g.counts.keys()) known.add(k);
      if (g.key === 'level') LEVELS.forEach(l => known.add(l));
      const offs = off[g.key] || new Set();
      for (const k of offs) known.add(k);
      let items = [...known].map(value => ({ value, label: value, count: g.counts.get(value) || 0, on: !offs.has(value) }));
      if (g.key === 'level') items.sort((a, b) => LEVELS.indexOf(a.value) - LEVELS.indexOf(b.value));
      else if (g.key === 'status') items.sort((a, b) => a.value.localeCompare(b.value));
      else items.sort((a, b) => b.count - a.count || a.value.localeCompare(b.value, undefined, { numeric: true }));
      if (g.key === 'level') items = items.map(it => ({ ...it, label: it.value === 'WARN' ? 'Warning' : it.value[0] + it.value.slice(1).toLowerCase() }));
      return { key: g.key, title: g.title, items };
    });
  }

  // ---------------------------------------------------------------- volume chart and summary

  /** Stacked info/warn/error counts in `n` equal buckets from `from` to `to`. */
  function histogram(events, from, to, n = 40) {
    const size = Math.max(1, (to - from) / n);
    const out = Array.from({ length: n }, (_, i) => ({ t0: from + i * size, t1: from + (i + 1) * size, INFO: 0, WARN: 0, ERROR: 0 }));
    for (const ev of events) {
      if (ev.ts < from || ev.ts > to) continue;
      const i = Math.min(n - 1, Math.floor((ev.ts - from) / size));
      out[i][ev.level]++;
    }
    return out;
  }

  /** The results line: events, warnings, errors and (for the API) how many tenants. */
  function summary(events) {
    let warn = 0, error = 0;
    const tenants = new Set();
    for (const ev of events) {
      if (ev.level === 'WARN') warn++;
      else if (ev.level === 'ERROR') error++;
      const t = ev.fields && ev.fields.tenant;
      if (t != null) tenants.add(t);
    }
    return { total: events.length, warn, error, tenants: tenants.size };
  }

  // ---------------------------------------------------------------- live tail cursor

  /**
   * A tail's cursor. Each poll asks from a little before the newest line seen (late lines arrive with older times),
   * so take() drops lines already seen and keeps ids only as long as they can come back.
   */
  function Cursor(start, overlapMs = 15000) {
    const seen = new Map();
    let last = start;
    return {
      get last() { return last; },
      /** Where the next poll starts. */
      from: () => Math.max(start, last - overlapMs),
      /** The new events of a poll, oldest first. */
      take(events) {
        const fresh = [];
        for (const e of events) {
          if (seen.has(e.eventId)) continue;
          seen.set(e.eventId, e.timestamp);
          fresh.push(e);
          if (e.timestamp > last) last = e.timestamp;
        }
        const keepFrom = last - overlapMs * 4;
        if (seen.size > 2000) for (const [id, t] of seen) if (t < keepFrom) seen.delete(id);
        fresh.sort((a, b) => a.timestamp - b.timestamp);
        return fresh;
      },
    };
  }

  // ---------------------------------------------------------------- errors in plain words

  /** An AWS error → what to tell the user. group: the log group the call was about, if any. */
  function explain(err, group) {
    if (err && err.plain) return err.message; // OCI's errors are already in the user's words
    const type = (err && err.type) || '';
    const msg = String((err && err.message) || '');
    if (/expired|RequestTimeTooSkewed|Signature not yet current/i.test(type + ' ' + msg)) return "Your PC's clock is off. Set the time to automatic and try again.";
    if (/InvalidClientTokenId|UnrecognizedClient/.test(type)) return "AWS doesn't know this access key. Check it, or ask for a new one.";
    if (/SignatureDoesNotMatch|InvalidSignature/.test(type)) return "The secret doesn't match this access key.";
    if (/AccessDenied|NotAuthorized|UnauthorizedOperation/.test(type)) return group ? `This key can't read ${group}.` : "This key isn't allowed to do that.";
    if (/ResourceNotFound/.test(type)) return group ? `${group} doesn't exist (anymore).` : "That log group doesn't exist.";
    if (/Throttling|TooManyRequests|LimitExceeded/.test(type)) return 'AWS is busy. Slowing down and retrying.';
    if (type === 'NetworkError') return "Can't reach AWS. Check the internet connection.";
    if (type === 'Timeout') return "AWS didn't answer in time.";
    return msg ? `AWS said: ${msg}` : 'Something went wrong talking to AWS.';
  }

  /** Errors that a retry can't fix (the key or its access): the tail stops and asks for the profile to be edited. */
  const fatal = err => /InvalidClientTokenId|UnrecognizedClient|SignatureDoesNotMatch|InvalidSignature|AccessDenied|NotAuthorized|ResourceNotFound/.test((err && err.type) || '');

  // ---------------------------------------------------------------- profiles

  /** "Production" + "Backend" → "PB"; one word → its first two letters. */
  function initials(env, kindLabel) {
    const a = String(env || '').trim();
    const b = String(kindLabel || '').trim();
    if (a && b) return (a[0] + b[0]).toUpperCase();
    const w = a.split(/\s+/);
    return (w.length > 1 ? w[0][0] + w[1][0] : a.slice(0, 2)).toUpperCase() || '?';
  }

  /** Whether an environment name is a live one (its badge is amber). */
  const isLive = env => /prod|live/i.test(String(env || ''));

  /** A steady colour slot (0..4) per environment name, for its avatar. */
  function colorSlot(env) {
    let h = 0;
    for (const c of String(env || '').toLowerCase()) h = (h * 31 + c.charCodeAt(0)) >>> 0;
    return isLive(env) ? 0 : 1 + (h % 4);
  }

  /** The viewer kind a log group most likely is: the kind whose match() scores highest. */
  function guessKind(group, kinds) {
    let best = kinds[0], score = -1;
    for (const k of kinds) { const s = k.match ? k.match(group) : 0; if (s > score) { best = k; score = s; } }
    return best;
  }

  // ---------------------------------------------------------------- formatting

  const pad = (n, w = 2) => String(n).padStart(w, '0');

  /** A saved zone as an IANA name: "GST" (the first version's only other choice) is Dubai. */
  const zoneId = tz => (tz === 'GST' ? 'Asia/Dubai' : tz || 'UTC');
  const zoneFormats = new Map();

  /** How far the zone's wall clock is ahead of UTC at that moment, in ms (summer time included). */
  function zoneOffset(ts, tz = 'UTC') {
    const z = zoneId(tz);
    if (z === 'UTC') return 0;
    if (!zoneFormats.has(z)) {
      let f = null;
      try { f = new Intl.DateTimeFormat('en-US', { timeZone: z, hourCycle: 'h23', year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric', second: 'numeric' }); } catch { f = null; }
      zoneFormats.set(z, f);
    }
    const f = zoneFormats.get(z);
    if (!f) return 0;
    const p = {};
    for (const x of f.formatToParts(ts)) p[x.type] = x.value;
    return Date.UTC(+p.year, +p.month - 1, +p.day, +p.hour % 24, +p.minute, +p.second) - Math.floor(ts / 1000) * 1000;
  }

  /** The moment a wall-clock time in the zone stands for (wall given as if it were UTC ms). */
  function fromZone(wall, tz = 'UTC') {
    const t = wall - zoneOffset(wall, tz);
    return wall - zoneOffset(t, tz);
  }

  /** "UTC+4", "UTC−5:30", "UTC". */
  function offsetText(ts, tz = 'UTC') {
    const o = Math.round(zoneOffset(ts, tz) / 60e3);
    if (!o) return 'UTC';
    const a = Math.abs(o);
    return `UTC${o > 0 ? '+' : '−'}${Math.floor(a / 60)}${a % 60 ? ':' + pad(a % 60) : ''}`;
  }

  // Browsers list some zones under a city's old name.
  const RENAMED = { Calcutta: 'Kolkata', Kiev: 'Kyiv', Saigon: 'Ho Chi Minh', Katmandu: 'Kathmandu', Rangoon: 'Yangon', Asmera: 'Asmara', Godthab: 'Nuuk', Faeroe: 'Faroe' };

  /** "Dubai", "New York", "Kolkata", "UTC": the zone's city, by today's name. */
  function zoneCity(tz = 'UTC') {
    const z = zoneId(tz);
    if (z === 'UTC') return 'UTC';
    const city = z.split('/').pop().replace(/_/g, ' ');
    return RENAMED[city] || city;
  }

  /** The zone as the time column and button show it: "UTC" or "Dubai (UTC+4)". */
  function zoneLabel(ts, tz = 'UTC') {
    return zoneId(tz) === 'UTC' ? 'UTC' : `${zoneCity(tz)} (${offsetText(ts, tz)})`;
  }

  /** 15:02:40.681 in the zone. */
  function clock(ts, tz = 'UTC', ms = true) {
    const d = new Date(ts + zoneOffset(ts, tz));
    return `${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}:${pad(d.getUTCSeconds())}${ms ? '.' + pad(d.getUTCMilliseconds(), 3) : ''}`;
  }

  /** "Dec 4" in the chosen zone. */
  function day(ts, tz = 'UTC') {
    const d = new Date(ts + zoneOffset(ts, tz));
    return ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][d.getUTCMonth()] + ' ' + d.getUTCDate();
  }

  /** The events as CSV with the kind's columns. */
  function csv(events, kind, tz = 'UTC') {
    const q = v => { const s = v == null ? '' : String(v); return /[",\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s; };
    const cols = kind.columns.filter(c => c.key !== 'request');
    const head = ['time', 'level', 'message', ...cols.map(c => c.label)];
    const rows = events.map(ev => [new Date(ev.ts).toISOString(), ev.level, ev.title, ...cols.map(c => valueOf(ev, c.key))]);
    return [head, ...rows].map(r => r.map(q).join(',')).join('\r\n');
  }

  // ---------------------------------------------------------------- JSON for the raw view

  /**
   * Pretty JSON split into lines of [class, text] tokens for colouring (key, str, num, lit, punct). Strings that hold
   * JSON (the logger stores bodies that way) are shown as the JSON they hold; a body the logger cut off stays a string
   * and is listed in `truncated`.
   */
  function jsonLines(value) {
    const lines = [];
    const truncated = [];
    let cur = [];
    const push = (cls, text) => cur.push([cls, text]);
    const nl = depth => { lines.push(cur); cur = [['', '  '.repeat(depth)]]; };
    function scalar(v) {
      if (v === null) push('lit', 'null');
      else if (typeof v === 'boolean') push('lit', String(v));
      else if (typeof v === 'number') push('num', String(v));
      else push('str', JSON.stringify(v));
    }
    function walk(v, depth, key) {
      if (typeof v === 'string' && key !== undefined) {
        const s = v.trim();
        if (/^[[{]/.test(s)) {
          try { v = JSON.parse(s); } catch { if (/\.\.\.\(truncated\)$|…$/.test(s)) truncated.push(key); }
        } else if (/\.\.\.\(truncated\)$/.test(s)) truncated.push(key);
      }
      if (v && typeof v === 'object') {
        const arr = Array.isArray(v);
        const entries = arr ? v.map((x, i) => [i, x]) : Object.entries(v);
        if (!entries.length) { push('punct', arr ? '[]' : '{}'); return; }
        push('punct', arr ? '[' : '{');
        entries.forEach(([k, x], i) => {
          nl(depth + 1);
          if (!arr) { push('key', JSON.stringify(String(k))); push('punct', ': '); }
          walk(x, depth + 1, arr ? key : String(k));
          if (i < entries.length - 1) push('punct', ',');
        });
        nl(depth);
        push('punct', arr ? ']' : '}');
        return;
      }
      scalar(v);
    }
    walk(value, 0);
    lines.push(cur);
    return { lines, truncated: [...new Set(truncated)] };
  }

  return {
    LEVELS, levelOf, normLevel, pyLiteral, tailObject, traceback, shortPath, endpointGroup, parseTime,
    backend, requestCell, Pairer,
    parseQuery, compile, valueOf, toggleFacet, toggleGroup, shownFacets, FACETS_SHOWN, excluded, facets, histogram, summary,
    Cursor, explain, fatal, initials, isLive, colorSlot, guessKind, clock, day, csv, jsonLines,
    zoneId, zoneOffset, fromZone, offsetText, zoneCity, zoneLabel,
  };
});
