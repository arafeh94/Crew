// Connect's viewer kinds: how a CloudWatch Logs event of each source (Celery, RDS MySQL, ElastiCache Redis, OpenSearch)
// becomes a LogEvent for the table, facets, query box and detail panel. Pure functions, no DOM.
// Loaded by index.html (window.ConnectKinds) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === 'object' && module.exports) module.exports = make();
  else root.ConnectKinds = make();
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  // ---------------------------------------------------------------- shared helpers

  const RANK = { INFO: 0, WARN: 1, ERROR: 2 };
  const worse = (a, b) => (b && RANK[b] > RANK[a || 'INFO'] ? b : a || 'INFO');
  const str = v => (v === undefined || v === null ? '' : String(v));
  const msgOf = raw => str(raw && raw.message);
  const linesOf = text => text.split(/\r?\n/);
  const rawTs = raw => {
    const t = Number(raw && raw.timestamp);
    if (Number.isFinite(t)) return t;
    const i = Number(raw && raw.ingestionTime);
    return Number.isFinite(i) ? i : 0;
  };
  const sameStream = (prev, raw) => !!prev && !!raw && str(raw.logStreamName) === prev.stream;
  const num = v => (v !== null && v !== '' && Number.isFinite(Number(v)) ? Number(v) : v);
  const round = (n, d = 3) => Math.round(n * 10 ** d) / 10 ** d;

  /** The line's level word (any logging library's) → INFO | WARN | ERROR, or null if it isn't one. */
  function normLevel(s) {
    s = str(s).trim().toUpperCase();
    if (/^(ERROR|ERR|CRITICAL|CRIT|FATAL|SEVERE|EMERG|ALERT|PANIC)\b/.test(s)) return 'ERROR';
    if (/^(WARN|WARNING)\b/.test(s)) return 'WARN';
    if (/^(INFO|DEBUG|TRACE|NOTE|NOTICE|SYSTEM|VERBOSE)\b/.test(s)) return 'INFO';
    return null;
  }

  /** Level from keywords, for lines that carry no level of their own. */
  function keywordLevel(text) {
    if (/\b(ERROR|CRITICAL|FATAL)\b|Exception|Traceback|\b[A-Z]\w*Error\b/.test(text)) return 'ERROR';
    if (/\bWARN(ING)?\b/i.test(text)) return 'WARN';
    return 'INFO';
  }

  function oneLine(s) {
    const line = linesOf(str(s)).find(l => l.trim()) || '';
    const t = line.trim();
    return t.length > 1000 ? t.slice(0, 999) + '…' : t;
  }
  const squash = s => str(s).replace(/\s+/g, ' ').trim();

  function tryJson(s) {
    s = str(s).trim();
    if (!/^[{[]/.test(s)) return null;
    try { return JSON.parse(s); } catch (e) { return null; }
  }
  const isObj = v => !!v && typeof v === 'object' && !Array.isArray(v);

  /**
   * A Python literal (what logging prints for a dict: {'kind': 'ai_usage', 'x': None}) → JS value. Throws on anything
   * else (datetime(...), bytes …); callers catch.
   */
  function parsePy(s) {
    let i = 0;
    const ws = () => { while (i < s.length && /\s/.test(s[i])) i++; };
    const fail = () => { throw new Error('not a Python literal at ' + i); };
    const ATOM = /-?(?:\d+\.?\d*(?:[eE][+-]?\d+)?|\.\d+)|None|True|False/y;
    function value() {
      ws();
      const c = s[i];
      if (c === '{') return dict();
      if (c === '[') return seq(']');
      if (c === '(') return seq(')');
      if (c === "'" || c === '"') return text();
      ATOM.lastIndex = i;
      const m = ATOM.exec(s);
      if (!m) fail();
      i += m[0].length;
      return m[0] === 'None' ? null : m[0] === 'True' ? true : m[0] === 'False' ? false : Number(m[0]);
    }
    function text() {
      const q = s[i++];
      let out = '';
      while (i < s.length && s[i] !== q) {
        if (s[i] !== '\\') { out += s[i++]; continue; }
        const n = s[i + 1];
        i += 2;
        if (n === 'n') out += '\n';
        else if (n === 't') out += '\t';
        else if (n === 'r') out += '\r';
        else if (n === 'x') { out += String.fromCharCode(parseInt(s.substr(i, 2), 16)); i += 2; }
        else if (n === 'u') { out += String.fromCharCode(parseInt(s.substr(i, 4), 16)); i += 4; }
        else if (n === 'U') { out += String.fromCodePoint(parseInt(s.substr(i, 8), 16)); i += 8; }
        else out += n;
      }
      if (s[i] !== q) fail();
      i++;
      return out;
    }
    function items(close, one) {
      i++;
      ws();
      if (s[i] === close) { i++; return; }
      for (;;) {
        one();
        ws();
        if (s[i] === ',') { i++; ws(); if (s[i] === close) { i++; return; } continue; }
        if (s[i] === close) { i++; return; }
        fail();
      }
    }
    function seq(close) { const out = []; items(close, () => out.push(value())); return out; }
    function dict() {
      const out = {};
      items('}', () => {
        const k = value();
        ws();
        if (s[i] !== ':') fail();
        i++;
        out[String(k)] = value();
      });
      return out;
    }
    const v = value();
    ws();
    if (i !== s.length) fail();
    return v;
  }

  /** A JSON object or a Python dict repr → object, else null. */
  function objectOf(s) {
    s = str(s).trim();
    if (!s.startsWith('{')) return null;
    const j = tryJson(s);
    if (isObj(j)) return j;
    try { const p = parsePy(s); return isObj(p) ? p : null; } catch (e) { return null; }
  }

  // ---- time

  const MONTHS = ['jan', 'feb', 'mar', 'apr', 'may', 'jun', 'jul', 'aug', 'sep', 'oct', 'nov', 'dec'];
  const msOf = frac => (frac ? Number(frac.slice(0, 3).padEnd(3, '0')) : 0);

  function zoneMinutes(z) {
    z = str(z).trim();
    if (!z) return null;
    if (/^(Z|UTC|GMT)$/i.test(z)) return 0;
    const m = /^([+-])(\d{2}):?(\d{2})?$/.exec(z);
    return m ? (m[1] === '-' ? -1 : 1) * (Number(m[2]) * 60 + Number(m[3] || 0)) : null;
  }

  /**
   * Wall-clock parts → ms. A time without a zone is read as UTC (ECS containers, RDS, ElastiCache and OpenSearch all
   * log in UTC); if CloudWatch's own timestamp (ref) differs by a quarter hour or more, up to 14 h, the process ran in
   * another zone, and the time is shifted by that difference rounded to the quarter hour.
   */
  function wallMs(y, mo, d, h, mi, s, frac, zone, ref) {
    const t = Date.UTC(Number(y), mo, Number(d), Number(h), Number(mi), Number(s), msOf(frac));
    if (!Number.isFinite(t)) return null;
    const off = zoneMinutes(zone);
    if (off !== null) return t - off * 60000;
    if (!Number.isFinite(ref) || !ref) return t;
    const diff = ref - t;
    if (Math.abs(diff) < 15 * 60000 || Math.abs(diff) > 14.5 * 3600000) return t;
    return t + Math.round(diff / 900000) * 900000;
  }

  /** 2026-12-04T10:42:01.123456Z · 2026-12-04 10:42:06,123 · 2026-12-04T14:42:06.123+04:00 · … +0400 · … UTC */
  function isoMs(s, ref) {
    const m = /^(\d{4})-(\d{2})-(\d{2})[T ](\d{2}):(\d{2}):(\d{2})(?:[.,](\d+))?\s*(Z|UTC|GMT|[+-]\d{2}:?\d{2})?$/i
      .exec(str(s).trim());
    return m ? wallMs(m[1], Number(m[2]) - 1, m[3], m[4], m[5], m[6], m[7], m[8], ref) : null;
  }

  /** Redis: 04 Dec 2026 10:42:01.123 [UTC] */
  function redisMs(s, ref) {
    const m = /^(\d{1,2}) (\w{3}) (\d{4}) (\d{2}):(\d{2}):(\d{2})(?:\.(\d+))?(?:\s+(UTC|GMT))?$/i.exec(str(s).trim());
    if (!m) return null;
    const mo = MONTHS.indexOf(m[2].toLowerCase());
    return mo < 0 ? null : wallMs(m[3], mo, m[1], m[4], m[5], m[6], m[7], m[8], ref);
  }

  /** Any of the above, a MySQL 5.6 "261204 10:42:01", or epoch seconds / ms. */
  function anyMs(v, ref) {
    if (typeof v === 'number' && Number.isFinite(v)) return v < 1e11 ? v * 1000 : v;
    const s = str(v).trim();
    if (/^\d{9,13}(\.\d+)?$/.test(s)) return anyMs(Number(s), ref);
    let m = /^(\d{2})(\d{2})(\d{2})\s+(\d{1,2}):(\d{2}):(\d{2})(?:\.(\d+))?$/.exec(s);
    if (m) return wallMs(2000 + Number(m[1]), Number(m[2]) - 1, m[3], m[4], m[5], m[6], m[7], null, ref);
    m = /^(\d{4})(\d{2})(\d{2}) (\d{2}):(\d{2}):(\d{2})$/.exec(s);
    if (m) return wallMs(m[1], Number(m[2]) - 1, m[3], m[4], m[5], m[6], null, null, ref);
    return isoMs(s, ref) ?? redisMs(s, ref);
  }

  // ---- formatting

  function fmtSeconds(s) {
    if (s === null || s === undefined || s === '' || !Number.isFinite(Number(s))) return '';
    s = Number(s);
    if (s < 1) return Math.round(s * 1000) + ' ms';
    if (s < 10) return s.toFixed(2) + ' s';
    if (s < 60) return s.toFixed(1) + ' s';
    const r = Math.round(s % 60);
    return Math.floor(s / 60) + ' m ' + String(r).padStart(2, '0') + ' s';
  }
  const fmtMs = ms => (ms === null || ms === undefined || ms === '' || !Number.isFinite(Number(ms)) ? ''
    : Number(ms) < 1 ? round(Number(ms), 2) + ' ms'
      : Number(ms) < 1000 ? round(Number(ms), 1) + ' ms' : fmtSeconds(Number(ms) / 1000));
  const fmtCount = n => (n === null || n === undefined || n === '' ? '' : Number.isFinite(Number(n))
    ? Number(n).toLocaleString('en-US') : String(n));

  // ---- Python tracebacks

  const FRAME = /^\s*File "([^"]+)", line (\d+)(?:, in (.+?))?\s*$/;

  /** Path trimmed to its project part: site-packages/celery/app/trace.py → celery/app/trace.py, /app/app/x.py → app/x.py. */
  function trimPath(p) {
    p = str(p).replace(/\\/g, '/');
    let m = /\/(?:site-packages|dist-packages)\/(.+)$/.exec(p) || /\/lib\/python\d[\d.]*\/(.+)$/.exec(p);
    if (m) return m[1];
    m = /^(?:\/usr\/src\/app|\/opt\/app|\/srv\/app|\/home\/[^/]+\/app|\/code|\/app|\/srv|\/workspace|\/var\/task|\/src)\/(.+)$/
      .exec(p);
    return m ? m[1] : p;
  }

  function frameOf(path, line, fn) {
    const p = str(path).replace(/\\/g, '/');
    const lib = /\/(site-packages|dist-packages)\/|\/lib\/python\d|^<[^>]*>$/.test(p);
    return { file: trimPath(p), line: Number(line), fn: str(fn).trim(), app: !lib };
  }

  /** The traceback in these lines, if any: its frames, its text and the exception it ends in. */
  function traceback(lines) {
    const start = lines.findIndex(l => /^\s*Traceback \(most recent call last\):/.test(l));
    if (start < 0) return null;
    const tb = lines.slice(start);
    const stack = [];
    for (const l of tb) {
      const m = FRAME.exec(l);
      if (m) stack.push(frameOf(m[1], m[2], m[3]));
    }
    let exception = null;
    for (let k = tb.length - 1; k > 0; k--) {
      const l = tb[k];
      if (!l.trim() || /^\s/.test(l) || /^(Traceback|During handling|The above exception)/.test(l)) continue;
      exception = l.trim();
      break;
    }
    return { start, stack, exception, text: tb.join('\n').replace(/\s+$/, '') };
  }

  // ---- LogEvent

  function grid(pairs) {
    return pairs.filter(([, v]) => v !== null && v !== undefined && v !== '')
      .map(([k, v]) => [k, typeof v === 'number' ? String(v) : str(v)]);
  }

  function makeEvent(raw, p) {
    const detail = { grid: p.grid || [] };
    if (p.stack && p.stack.length) detail.stack = p.stack;
    if (p.code && p.code.text) detail.code = p.code;
    return {
      id: str(raw.eventId),
      ts: Number.isFinite(p.ts) ? p.ts : rawTs(raw),
      stream: str(raw.logStreamName),
      level: p.level || 'INFO',
      title: oneLine(p.title !== undefined && p.title !== null && p.title !== '' ? p.title : msgOf(raw)),
      fields: p.fields || {},
      json: p.json === undefined ? null : p.json,
      text: msgOf(raw),
      detail,
    };
  }

  /** Anything we can't read: level from keywords, first line as title, no fields. */
  function fallback(raw) {
    const text = msgOf(raw);
    const tb = traceback(linesOf(text));
    const j = tryJson(text);
    return makeEvent(raw, {
      level: keywordLevel(text),
      fields: {},
      json: j && typeof j === 'object' ? j : null,
      stack: tb && tb.stack,
      code: tb ? { lang: 'text', text: tb.text } : null,
      grid: tb && tb.exception ? [['exception', tb.exception]] : [],
    });
  }

  /** append() for kinds whose parse reads a whole multi-line message: parse the joined text again. */
  function reparse(parse) {
    return (prev, raw) => {
      const joined = { eventId: prev.id, timestamp: prev.ts, logStreamName: prev.stream,
        message: prev.text + '\n' + msgOf(raw) };
      let ev;
      try { ev = parse(joined); } catch (e) { ev = fallback(joined); }
      return ev || prev;
    };
  }

  /** Never throw: parse errors become the fallback event, continues errors "no", append errors a plain text join. */
  function guard(kind) {
    const parse = kind.parse, continues = kind.continues, append = kind.append;
    kind.parse = raw => {
      if (!raw || typeof raw !== 'object') return null;
      if (!msgOf(raw).trim()) return null;
      try { return parse(raw); } catch (e) { return fallback(raw); }
    };
    if (continues) kind.continues = (prev, raw) => { try { return !!continues(prev, raw); } catch (e) { return false; } };
    if (append) {
      kind.append = (prev, raw) => {
        try { return append(prev, raw); } catch (e) { return Object.assign({}, prev, { text: prev.text + '\n' + msgOf(raw) }); }
      };
    }
    return kind;
  }

  const flexTitle = (label) => ({ key: 'title', label, width: 'flex', format: (v, ev) => (ev ? ev.title : str(v)) });
  const levelFacet = { key: 'level', title: 'Level' };   // ev.level (not in fields)

  /** Scalar fields of an object, for query terms (key:value). Nested values stay in json. */
  function scalars(o, skip) {
    const out = {};
    for (const [k, v] of Object.entries(o)) {
      if (skip && skip.includes(k)) continue;
      if (v === null || typeof v === 'number' || (typeof v === 'string' && v.length <= 200)) out[k] = v;
      else if (typeof v === 'boolean') out[k] = String(v);
    }
    return out;
  }

  /** One line for a structured payload: its message, else a request line, else its kind and the telling bits. */
  function summarize(o) {
    for (const k of ['message', 'msg', 'event', 'text']) if (typeof o[k] === 'string' && o[k].trim()) return o[k];
    if (o.method && o.path) return `${o.method} ${o.path}` + (o.status_code !== undefined ? ` → ${o.status_code}` : '');
    const model = o.provider && o.model ? `${o.provider}/${o.model}` : o.model;
    const parts = [o.kind || o.event_type, o.feature, o.action, model, o.verdict, o.status, o.error_class]
      .filter(v => v !== undefined && v !== null && v !== '');
    return parts.length ? parts.join(' · ') : JSON.stringify(o).slice(0, 300);
  }

  function objLevel(o) {
    const l = normLevel(o.levelname || o.level || o.severity || o.log_level || o.loglevel);
    if (l) return l;
    const code = Number(o.status_code);
    if (code >= 500) return 'ERROR';
    if (code >= 400) return 'WARN';
    if (o.status === 'error' || o.error_class) return 'ERROR';
    return null;
  }

  function objTs(o, ref) {
    for (const k of ['timestamp', '@timestamp', 'time', 'asctime', 'created_at', 'ts']) {
      if (o[k] !== undefined && o[k] !== null) {
        const t = anyMs(o[k], ref);
        if (Number.isFinite(t)) return t;
      }
    }
    return null;
  }

  // ---------------------------------------------------------------- Celery

  // Celery worker stdout (ECS awslogs: one event per line). Celery 5's worker_log_format is
  // "[%(asctime)s: %(levelname)s/%(processName)s] %(message)s" (asctime "2026-12-04 10:42:06,123", no zone), and
  // worker_task_log_format adds "%(task_name)s[%(task_id)s]: "; also the app's own
  // "%(asctime)s %(levelname)s %(name)s: %(message)s" handlers, logging's basic "INFO:name:msg", and JSON lines.
  const CEL_HEAD = /^\[(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}(?:,\d+)?): ([A-Z]+)\/([^\]]+)\]\s?(.*)$/;
  const PLAIN_HEAD = /^(\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}(?:[.,]\d+)?(?:Z|[+-]\d{2}:?\d{2})?)\s+(DEBUG|INFO|WARNING|WARN|ERROR|CRITICAL|FATAL)\s+([^\s:]+):\s?(.*)$/;
  const BASIC_HEAD = /^(DEBUG|INFO|WARNING|ERROR|CRITICAL):([^\s:]*):(.*)$/;
  const TASK = '([\\w.:-]+)\\[([^\\]\\s]+)\\]';

  // Celery's own messages (celery/app/trace.py, celery/worker/strategy.py, request.py, pool).
  const CELERY_SAYS = [
    [new RegExp('^Task ' + TASK + ' received'), m => ({ task: m[1], task_id: m[2], state: 'received' })],
    [new RegExp('^Received task: ' + TASK), m => ({ task: m[1], task_id: m[2], state: 'received' })],
    [new RegExp('^Task accepted: ' + TASK), m => ({ task: m[1], task_id: m[2], state: 'started' })],
    [new RegExp('^Task ' + TASK + ' started'), m => ({ task: m[1], task_id: m[2], state: 'started' })],
    [new RegExp('^Task ' + TASK + ' succeeded in ([\\d.eE+-]+)s(?::\\s*(.*))?$'),
      m => ({ task: m[1], task_id: m[2], state: 'succeeded', runtime: Number(m[3]), result: m[4] })],
    [new RegExp('^Task ' + TASK + ' retry: (.*)$'), m => {
      const r = /Retry (?:in (\d+(?:\.\d+)?)s|at (\S+))(?::\s*(.*))?/.exec(m[3]);
      return { task: m[1], task_id: m[2], state: 'retry', level: 'WARN',
        retryIn: r && r[1] ? Number(r[1]) : null, retryAt: r && r[2], exception: r ? r[3] : m[3] };
    }],
    [new RegExp('^Task ' + TASK + ' (raised unexpected|raised expected|INTERNAL ERROR): (.*)$'),
      m => ({ task: m[1], task_id: m[2], state: 'failed', level: 'ERROR', exception: m[4] })],
    [new RegExp('^Task ' + TASK + ' (ignored|rejected|revoked)'), m => ({ task: m[1], task_id: m[2], state: 'other' })],
    [new RegExp('^Discarding revoked task: ' + TASK), m => ({ task: m[1], task_id: m[2], state: 'other' })],
    [new RegExp('^Hard time limit \\((\\d+(?:\\.\\d+)?)s\\) exceeded for ' + TASK),
      m => ({ task: m[2], task_id: m[3], state: 'failed', level: 'ERROR', limit: Number(m[1]) })],
    [new RegExp('^Soft time limit \\((\\d+(?:\\.\\d+)?)s\\) exceeded for ' + TASK),
      m => ({ task: m[2], task_id: m[3], state: 'other', level: 'WARN', limit: Number(m[1]) })],
    [/^Task handler raised error: (.*)$/, m => ({ state: 'failed', level: 'ERROR', exception: m[1] })],
    [/^Process '([^']+)' pid:(\d+) exited with '([^']*)'/, m => ({ level: 'ERROR', process: m[1], exception: m[3] })],
    [new RegExp('^' + TASK.replace('[^\\]\\s]+', '[0-9a-f-]{36}') + ': (.*)$'),
      m => ({ task: m[1], task_id: m[2], state: 'other', message: m[3] })],   // worker_task_log_format
  ];

  const STATES = ['received', 'started', 'succeeded', 'failed', 'retry'];
  function normState(s) {
    s = str(s).toLowerCase();
    if (!s) return null;
    if (s === 'success') return 'succeeded';
    if (s === 'failure') return 'failed';
    return STATES.includes(s) ? s : 'other';
  }

  function isCeleryHead(line) {
    return CEL_HEAD.test(line) || PLAIN_HEAD.test(line) || BASIC_HEAD.test(line) || !!objectOf(line);
  }

  function celeryParse(raw) {
    const text = msgOf(raw);
    const lines = linesOf(text);
    const ref = rawTs(raw);
    const f = { task: null, task_id: null, state: null, runtime: null, retries: null, worker: null };
    let ts = null, level = null, lineLevel = null, body, logger = null, m;

    if ((m = CEL_HEAD.exec(lines[0]))) { ts = isoMs(m[1], ref); lineLevel = m[2]; f.worker = m[3]; body = m[4]; }
    else if ((m = PLAIN_HEAD.exec(lines[0]))) { ts = isoMs(m[1], ref); lineLevel = m[2]; logger = m[3]; body = m[4]; }
    else if ((m = BASIC_HEAD.exec(lines[0]))) { lineLevel = m[1]; logger = m[2] || null; body = m[3]; }
    else {
      const o = objectOf(text) || objectOf(lines[0]);
      return o ? celeryObject(raw, o, null, lines.slice(1)) : fallback(raw);
    }
    level = normLevel(lineLevel);

    const obj = objectOf(body);
    if (obj) return celeryObject(raw, obj, { ts, level, worker: f.worker, logger }, lines);

    let said = {};
    for (const [re, read] of CELERY_SAYS) {
      const mm = re.exec(body);
      if (mm) { said = read(mm); break; }
    }
    for (const k of Object.keys(f)) if (said[k] !== undefined) f[k] = said[k];
    if (said.process) f.worker = said.process;
    level = worse(level || 'INFO', said.level);

    const tb = traceback(lines);
    if (tb && level === 'INFO') level = 'ERROR';
    const exception = (tb && tb.exception) || said.exception || null;
    if (logger) f.logger = logger;

    return makeEvent(raw, {
      ts, level, title: body || lines[0], fields: f,
      json: Object.assign({ level: lineLevel }, f, {
        message: body, result: said.result, exception, retry_in: said.retryIn, retry_at: said.retryAt,
      }),
      stack: tb && tb.stack,
      code: tb ? { lang: 'text', text: tb.text } : null,
      grid: grid([
        ['task', f.task], ['task id', f.task_id], ['state', f.state], ['runtime', fmtSeconds(f.runtime)],
        ['result', said.result], ['retry in', said.retryIn !== null && said.retryIn !== undefined ? fmtSeconds(said.retryIn) : null],
        ['retry at', said.retryAt], ['time limit', said.limit ? fmtSeconds(said.limit) : null],
        ['exception', exception], ['process', f.worker], ['logger', logger],
      ]),
    });
  }

  /** A JSON line, or a header line whose message is a dict (the app's telemetry payloads). */
  function celeryObject(raw, o, head, lines) {
    const ref = rawTs(raw);
    head = head || {};
    const f = {
      task: o.task_name || o.task || null,
      task_id: o.task_id || null,
      state: normState(o.state || o.task_state),
      runtime: Number.isFinite(Number(o.runtime)) && o.runtime !== null && o.runtime !== '' ? Number(o.runtime) : null,
      retries: Number.isFinite(Number(o.retries)) && o.retries !== null && o.retries !== '' ? Number(o.retries) : null,
      worker: head.worker || o.processName || o.worker || o.hostname || null,
    };
    if (head.logger || o.name || o.logger) f.logger = head.logger || o.name || o.logger;
    Object.assign(f, scalars(o, Object.keys(f).concat(['message', 'msg'])));
    let level = worse(head.level || objLevel(o) || 'INFO', objLevel(o));
    if (f.state === 'failed') level = 'ERROR';
    else if (f.state === 'retry') level = worse(level, 'WARN');
    const tbText = o.exc_info || o.stack_trace || o.traceback || o.exc_text;
    const tb = traceback(typeof tbText === 'string' ? linesOf(tbText) : lines || []);
    const exception = (tb && tb.exception) || (o.error_class ? [o.error_class, o.error_message].filter(Boolean).join(': ') : null);
    return makeEvent(raw, {
      ts: objTs(o, ref) ?? head.ts,
      level, title: summarize(o), fields: f, json: o,
      stack: tb && tb.stack,
      code: tb ? { lang: 'text', text: tb.text } : null,
      grid: grid([
        ['kind', o.kind || o.event_type], ['task', f.task], ['task id', f.task_id], ['state', f.state],
        ['runtime', fmtSeconds(f.runtime)], ['retries', f.retries], ['feature', o.feature],
        ['model', o.provider && o.model ? `${o.provider}/${o.model}` : o.model],
        ['tokens', o.total_tokens], ['latency', o.latency_ms !== undefined && o.latency_ms !== null ? fmtMs(o.latency_ms) : null],
        ['request', o.method && o.path ? `${o.method} ${o.path}` : null], ['status', o.status_code ?? o.status],
        ['tenant', o.tenant_id], ['user', o.user_id], ['trace id', o.trace_id],
        ['exception', exception], ['process', f.worker], ['logger', f.logger],
      ]),
    });
  }

  const stateTone = v => ({ succeeded: 'ok', failed: 'error', retry: 'warn', received: 'muted', started: 'muted' })[v] || '';

  const celery = guard({
    id: 'celery',
    label: 'Celery',
    description: 'Tasks: name, task id, state, runtime, retries.',
    match(group) {
      const g = str(group).toLowerCase();
      if (/celery/.test(g)) return 1;
      if (/(^|[\/_-])(worker|beat|flower)s?([\/_-]|$)/.test(g)) return 0.6;
      // Nothing that says Celery: Backend's general viewer fits better. Scoring any /ecs/ group here once made a
      // group like /ecs/app-dev/logging open as Celery.
      return 0;
    },
    columns: [
      { key: 'task', label: 'Task', width: 220, mono: true },
      { key: 'state', label: 'State', width: 92, tone: stateTone },
      flexTitle('Message'),
      { key: 'runtime', label: 'Runtime', width: 84, align: 'right', mono: true, format: v => fmtSeconds(v),
        tone: v => (v >= 300 ? 'error' : v >= 60 ? 'warn' : '') },
      { key: 'retries', label: 'Retries', width: 64, align: 'right', mono: true, format: v => str(v),
        tone: v => (v > 0 ? 'warn' : '') },
      { key: 'worker', label: 'Worker', width: 130, tone: () => 'muted' },
      { key: 'task_id', label: 'Task id', width: 92, mono: true, format: v => str(v).slice(0, 8), tone: () => 'muted' },
    ],
    facets: [levelFacet, { key: 'state', title: 'State' }, { key: 'task', title: 'Task name' }],
    parse: celeryParse,
    // A traceback (and everything up to the next log line) or an indented line belongs to the line before it.
    continues(prev, raw) {
      if (!sameStream(prev, raw)) return false;
      const line = linesOf(msgOf(raw))[0];
      if (isCeleryHead(line)) return false;
      const t = Number(raw.timestamp);
      if (Number.isFinite(t) && Number.isFinite(prev.ts) && Math.abs(t - prev.ts) > 10000) return false;
      if (/^\s*Traceback \(most recent call last\):/.test(line)) return true;
      if (/Traceback \(most recent call last\):/.test(prev.text)) return true;
      return /^\s+\S/.test(line);
    },
    append: reparse(celeryParse),
  });

  // ---------------------------------------------------------------- Database (RDS MySQL)

  // RDS MySQL exports to /aws/rds/instance/<id>/{slowquery,error,general,audit}, one stream per instance.
  // Slow log: RDS publishes each entry as one multi-line event ("# Time:", "# User@Host: u[u] @  [ip]  Id: n",
  // "# Query_time: … Lock_time: … Rows_sent: … Rows_examined: …", "use db;", "SET timestamp=n;", the SQL), but
  // line-per-event streams (other shippers) are joined through continues/append.
  // Error log (8.0): "2026-12-04T10:42:01.123456Z 12 [Warning] [MY-010055] [Server] msg"; 5.7 lacks code/subsystem.
  // General log: "<time>\t<thread> <Command>\t<argument>". Audit (MariaDB audit plugin):
  // "20261204 10:42:01,host,user,client,conn,query,OPERATION,db,'object',retcode".
  const DB_ERR = /^(\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})?)\s+(\d+)\s+\[([A-Za-z]+)\]\s*(?:\[(MY-\d+)\]\s*\[([A-Za-z]+)\]\s*)?(.*)$/;
  const DB_GENERAL = /^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})?)\s+(\d+)\s+(Query|Connect|Quit|Init DB|Execute|Prepare|Close stmt|Reset stmt|Field List|Statistics|Ping|Change user|Binlog Dump GTID|Binlog Dump|Set option|Fetch|Daemon|Refresh|Shutdown|Kill|Processlist|Register Replica|Register Slave|Long Data|Create DB|Drop DB|Debug|Time|Sleep)\b\s*(.*)$/;
  const DB_AUDIT = /^(\d{8} \d{2}:\d{2}:\d{2}),([^,]*),([^,]*),([^,]*),(\d+),(\d+),([A-Z_]+),([^,]*),(.*),(\d+)$/;
  const SLOW_START = /^#\s*(Time|User@Host|Query_time|Schema):|^SET timestamp=\d+;/i;
  const DB_DEFAULT_LONG_QUERY = 10;

  const dbFields = o => Object.assign({ kind: null, db: null, user: null, host: null, query_time: null, lock_time: null,
    rows_sent: null, rows_examined: null, code: null }, o);

  /** The parts of a slow-log entry (whole or partial). */
  function slowParts(lines) {
    const o = {};
    const sql = [];
    let time = null, setTs = null, db = null, user = null, host = null, thread = null, m;
    for (const l of lines) {
      if ((m = /^#\s*Time:\s*(.+?)\s*$/.exec(l))) time = m[1];
      else if ((m = /^#\s*User@Host:\s*(.*)$/.exec(l))) {
        const u = /^(\S*?)\[([^\]]*)\]\s*@\s*([^\s[]*)\s*(?:\[([^\]]*)\])?(?:\s+Id:\s*(\d+))?/.exec(m[1]);
        if (u) { user = u[1] || u[2] || null; host = u[4] || u[3] || null; thread = u[5] ? Number(u[5]) : null; }
        else user = m[1].trim();
      }
      else if (/^#/.test(l) && !/^#\s*administrator command:/i.test(l)) {
        for (const p of l.slice(1).matchAll(/([A-Za-z_]+):\s*(\S+)/g)) o[p[1].toLowerCase()] = num(p[2]);
      }
      else if ((m = /^use\s+`?([^`;\s]+)`?;\s*$/i.exec(l))) db = m[1];
      else if ((m = /^SET timestamp=(\d+);\s*$/i.exec(l))) setTs = Number(m[1]);
      else sql.push(l);
    }
    const statement = sql.join('\n').trim();
    return { o, time, setTs, db: db || (o.schema !== undefined ? str(o.schema) : null), user, host, thread,
      sql: statement, complete: /;\s*$/.test(statement) };
  }

  function dbSlow(raw, lines) {
    const ref = rawTs(raw);
    const p = slowParts(lines);
    const qt = typeof p.o.query_time === 'number' ? p.o.query_time : null;
    // WARN; ERROR at ≥ 10 s: MySQL's default long_query_time, i.e. slow even by the stock threshold.
    const level = qt !== null && qt >= DB_DEFAULT_LONG_QUERY ? 'ERROR' : 'WARN';
    const ts = (p.time && anyMs(p.time, ref)) || (p.setTs ? p.setTs * 1000 : null);
    const known = ['query_time', 'lock_time', 'rows_sent', 'rows_examined', 'schema'];
    const extra = Object.entries(p.o).filter(([k]) => !known.includes(k));
    const fields = dbFields({ kind: 'slow', db: p.db, user: p.user, host: p.host, query_time: qt,
      lock_time: typeof p.o.lock_time === 'number' ? p.o.lock_time : null,
      rows_sent: typeof p.o.rows_sent === 'number' ? p.o.rows_sent : null,
      rows_examined: typeof p.o.rows_examined === 'number' ? p.o.rows_examined : null });
    return makeEvent(raw, {
      ts, level, title: squash(p.sql) || oneLine(msgOf(raw)), fields,
      json: Object.assign({ time: p.time, user: p.user, host: p.host, thread_id: p.thread }, p.o,
        { db: p.db, timestamp: p.setTs, sql: p.sql }),
      code: p.sql ? { lang: 'sql', text: p.sql } : null,
      grid: grid([
        ['database', p.db], ['user', p.user], ['host', p.host], ['query time', fmtSeconds(qt)],
        ['lock time', fmtSeconds(fields.lock_time)], ['rows sent', fmtCount(fields.rows_sent)],
        ['rows examined', fmtCount(fields.rows_examined)], ['connection id', p.thread],
      ].concat(extra.map(([k, v]) => [k.replace(/_/g, ' '), v]))),
    });
  }

  function dbParse(raw) {
    const text = msgOf(raw);
    const lines = linesOf(text);
    const first = lines[0];
    const ref = rawTs(raw);
    let m;
    if (SLOW_START.test(first)) return dbSlow(raw, lines);
    if ((m = DB_ERR.exec(first))) {
      const [, time, thread, lvl, code, subsystem, msg] = m;
      const body = [msg].concat(lines.slice(1)).join('\n');
      const db = /\bdb: '([^']*)'/.exec(msg);
      const user = /\buser: '([^']*)'|for user '([^']*)'/.exec(msg);
      const host = /\bhost: '([^']*)'|'@'([^']*)'|IP address '([^']*)'/.exec(msg);
      const fields = dbFields({ kind: 'error', db: db ? db[1] : null, user: user ? user[1] || user[2] : null,
        host: host ? host[1] || host[2] || host[3] : null, code: code || null });
      return makeEvent(raw, {
        ts: isoMs(time, ref), level: normLevel(lvl) || keywordLevel(lvl), title: msg, fields,
        json: { time, thread_id: Number(thread), level: lvl, code: code || null, subsystem: subsystem || null, message: body },
        code: lines.length > 1 ? { lang: 'text', text: body } : null,
        grid: grid([['level', lvl], ['code', code], ['subsystem', subsystem], ['thread', thread],
          ['database', fields.db], ['user', fields.user], ['host', fields.host]]),
      });
    }
    if ((m = DB_GENERAL.exec(first))) {
      const [, time, thread, command, arg0] = m;
      const arg = [arg0].concat(lines.slice(1)).join('\n').trim();
      const conn = command === 'Connect' ? /^(\S+?)@(\S+)(?: on (\S*))?/.exec(arg) : null;
      const fields = dbFields({ kind: 'general', db: command === 'Init DB' ? arg : conn && conn[3] ? conn[3] : null,
        user: conn ? conn[1] : null, host: conn ? conn[2] : null });
      fields.command = command;
      const isSql = ['Query', 'Execute', 'Prepare'].includes(command);
      return makeEvent(raw, {
        ts: isoMs(time, ref), level: /Access denied/i.test(arg) ? 'WARN' : keywordLevel(arg),
        title: squash(arg) ? (isSql ? squash(arg) : `${command} ${squash(arg)}`) : command, fields,
        json: { time, thread_id: Number(thread), command, argument: arg },
        code: isSql && arg ? { lang: 'sql', text: arg } : null,
        grid: grid([['command', command], ['thread', thread], ['database', fields.db], ['user', fields.user], ['host', fields.host]]),
      });
    }
    if ((m = DB_AUDIT.exec(first))) {
      const [, time, server, user, host, conn, query, op, db, object, ret] = m;
      const sql = object.replace(/^'([\s\S]*)'$/, '$1').replace(/\\'/g, "'");
      const fields = dbFields({ kind: 'audit', db: db || null, user: user || null, host: host || null,
        code: Number(ret) ? String(ret) : null });
      fields.operation = op;
      return makeEvent(raw, {
        ts: anyMs(time, ref), level: Number(ret) ? 'WARN' : 'INFO',   // retcode is the MySQL error number, 0 = ok
        title: sql ? squash(sql) : `${op} ${user}@${host}`, fields,
        json: { time, server, user, host, connection_id: Number(conn), query_id: Number(query), operation: op, db, object: sql, retcode: Number(ret) },
        code: sql && op === 'QUERY' ? { lang: 'sql', text: sql } : null,
        grid: grid([['operation', op], ['database', db], ['user', user], ['host', host], ['server', server],
          ['connection id', conn], ['return code', ret]]),
      });
    }
    return fallback(raw);
  }

  const secondsBucket = v => {
    if (v === null || v === undefined || v === '' || !Number.isFinite(Number(v))) return '';
    v = Number(v);
    return v < 1 ? '< 1 s' : v < 5 ? '1–5 s' : v < 10 ? '5–10 s' : '≥ 10 s';
  };

  const database = guard({
    id: 'database',
    label: 'Database',
    description: 'MySQL on RDS: slow queries, errors, general log.',
    match(group) {
      const g = str(group).toLowerCase();
      if (/^\/aws\/rds\/(instance|cluster)\/[^/]+\/(slowquery|error|general|audit)$/.test(g)) return 1;
      if (/^\/aws\/rds\//.test(g)) return 0.9;
      if (/mysql|mariadb|aurora|(^|[\/_-])rds([\/_-]|$)/.test(g)) return 0.7;
      return /(^|[\/_-])(db|database)([\/_-]|$)/.test(g) ? 0.4 : 0;
    },
    columns: [
      { key: 'kind', label: 'Kind', width: 72, tone: v => (v === 'error' ? 'warn' : 'muted') },
      { key: 'db', label: 'Database', width: 110 },
      { key: 'user', label: 'User', width: 110, tone: () => 'muted' },
      flexTitle('Query'),
      { key: 'query_time', label: 'Duration', width: 88, align: 'right', mono: true, format: v => fmtSeconds(v),
        tone: v => (v >= DB_DEFAULT_LONG_QUERY ? 'error' : v >= 1 ? 'warn' : '') },
      { key: 'rows_examined', label: 'Examined', width: 92, align: 'right', mono: true, format: v => fmtCount(v),
        tone: v => (v >= 1e6 ? 'warn' : '') },
      { key: 'code', label: 'Code', width: 96, mono: true, tone: () => 'muted' },
    ],
    facets: [
      { key: 'kind', title: 'Kind', bucket: v => ({ slow: 'Slow query', error: 'Error log', general: 'General log', audit: 'Audit' })[v] || str(v) },
      { key: 'db', title: 'Database' },
      { key: 'query_time', title: 'Duration', bucket: secondsBucket },
    ],
    parse: dbParse,
    continues(prev, raw) {
      if (!sameStream(prev, raw)) return false;
      const first = linesOf(msgOf(raw))[0];
      if (prev.fields.kind === 'slow') {
        if (/^#\s*Time:/i.test(first) || DB_ERR.test(first) || DB_GENERAL.test(first)) return false;
        const p = slowParts(linesOf(prev.text));
        if (/^#\s*User@Host:/i.test(first)) return !p.user && !p.sql;
        if (/^#/.test(first) && !/^#\s*administrator command:/i.test(first)) return !p.sql;
        return !p.complete;   // use / SET timestamp / SQL lines until the statement's closing ';'
      }
      if (prev.fields.kind === 'error') {
        const t = Number(raw.timestamp);
        const near = !Number.isFinite(t) || Math.abs(t - prev.ts) <= 2000;
        return near && !!first.trim() && !/^\d{4}-?\d{2}-?\d{2}[ T]/.test(first) && !/^#/.test(first);
      }
      return false;
    },
    append: reparse(dbParse),
  });

  // ---------------------------------------------------------------- Redis (ElastiCache)

  // ElastiCache log delivery (docs: "Log delivery", ElastiCache user guide), JSON or TEXT:
  // slow log JSON {CacheClusterId, CacheNodeId, Id, Timestamp (s), "Duration (us)", Command, ClientAddress, ClientName};
  // slow log TEXT "cluster,node,timestamp,duration_us,command,client_address,client_name";
  // engine log JSON {CacheClusterId, CacheNodeId, LogLevel, Role, Time: "12 Nov 2020 01:28:57.994 UTC", Message};
  // engine log TEXT "cluster/0001:M 29 Oct 2020 20:12:20.499 UTC * msg"; and a plain redis-server line
  // "1:M 04 Dec 2026 10:42:01.123 * msg". Level marks: . debug, - verbose, * notice, # warning.
  const REDIS_ENGINE_TEXT = /^([^\s/]+)\/([^\s:]+):([MSCX]) (\d{1,2} \w{3} \d{4} \d{2}:\d{2}:\d{2}(?:\.\d+)?(?: (?:UTC|GMT))?) ([.\-*#]) (.*)$/;
  const REDIS_NATIVE = /^(\d+):([MSCX]) (\d{1,2} \w{3} \d{4} \d{2}:\d{2}:\d{2}(?:\.\d+)?(?: (?:UTC|GMT))?) ([.\-*#]) (.*)$/;
  const ROLES = { M: 'primary', S: 'replica', C: 'child (RDB/AOF)', X: 'sentinel' };
  const MARKS = { '.': 'DEBUG', '-': 'VERBOSE', '*': 'NOTICE', '#': 'WARNING' };
  const REDIS_SLOW_ERROR_MS = 100;

  const redisFields = o => Object.assign({ kind: null, command: null, duration_ms: null, client: null, node: null }, o);
  const nodeOf = (cluster, node) => (cluster && node ? `${cluster}/${node}` : cluster || node || null);

  function redisSlow(raw, s) {
    const ms = Number.isFinite(s.durationUs) ? s.durationUs / 1000 : null;
    // WARN; ERROR at ≥ 100 ms: 10× Redis's default slowlog-log-slower-than (10 ms), all clients blocked that long.
    const level = ms !== null && ms >= REDIS_SLOW_ERROR_MS ? 'ERROR' : 'WARN';
    const command = str(s.command).trim();
    const fields = redisFields({ kind: 'slow', command: command ? command.split(/\s+/)[0].toUpperCase() : null,
      duration_ms: ms === null ? null : round(ms), client: s.client || null, node: nodeOf(s.cluster, s.node) });
    return makeEvent(raw, {
      ts: anyMs(s.ts, rawTs(raw)), level, title: command, fields, json: s.json,
      grid: grid([['command', command], ['duration', fmtMs(ms)], ['client', s.client], ['client name', s.clientName],
        ['cluster', s.cluster], ['node', s.node], ['slow log id', s.id]]),
    });
  }

  function redisEngine(raw, e) {
    const word = MARKS[e.mark] || str(e.logLevel).toUpperCase();
    let level = normLevel(word) || 'INFO';
    // Redis has no ERROR level: a warning that reports a failure counts as one.
    if (level === 'WARN' && /\b(error|failed|failure|OOM|MISCONF)\b/i.test(e.message)) level = 'ERROR';
    const fields = redisFields({ kind: 'engine', node: nodeOf(e.cluster, e.node) });
    fields.role = ROLES[e.role] || e.role || null;
    return makeEvent(raw, {
      ts: redisMs(e.time, rawTs(raw)), level, title: e.message, fields,
      json: e.json || { cluster: e.cluster, node: e.node, pid: e.pid, role: e.role, time: e.time, level: word, message: e.message },
      grid: grid([['level', word], ['role', fields.role], ['cluster', e.cluster], ['node', e.node], ['pid', e.pid]]),
    });
  }

  function redisSlowText(line) {
    const p = line.split(',');
    if (p.length < 6 || !/^\w[\w.-]*$/.test(p[0]) || !/^\w+$/.test(p[1])) return null;
    let i = 2, id = null;
    if (/^\d+$/.test(p[2]) && /^\d{9,}$/.test(p[3]) && Number(p[2]) < 1e9 && /^\d+$/.test(p[4])) { id = Number(p[2]); i = 3; }
    if (!/^\d{9,}$/.test(p[i]) || !/^\d+$/.test(p[i + 1])) return null;
    let a = p.length - 1;
    while (a > i + 2 && !/^\S*:\d+$/.test(p[a].trim())) a--;
    if (!/^\S*:\d+$/.test(p[a].trim())) a = p.length;   // no address: the command runs to the end
    return { cluster: p[0], node: p[1], id, ts: Number(p[i]), durationUs: Number(p[i + 1]),
      command: p.slice(i + 2, a).join(',').trim(), client: a < p.length ? p[a].trim() : null,
      clientName: a < p.length ? p.slice(a + 1).join(',').trim() : null, json: null };
  }

  function redisParse(raw) {
    const text = msgOf(raw).trim();
    const o = objectOf(text);
    let m;
    if (o) {
      if ('Command' in o || 'Duration (us)' in o) {
        return redisSlow(raw, { cluster: o.CacheClusterId, node: o.CacheNodeId, id: o.Id, ts: o.Timestamp,
          durationUs: Number(o['Duration (us)']), command: o.Command, client: o.ClientAddress, clientName: o.ClientName, json: o });
      }
      if ('Message' in o) {
        return redisEngine(raw, { cluster: o.CacheClusterId, node: o.CacheNodeId, logLevel: o.LogLevel, role: o.Role,
          time: o.Time, message: str(o.Message), json: o });
      }
      return fallback(raw);
    }
    if ((m = REDIS_ENGINE_TEXT.exec(text))) {
      return redisEngine(raw, { cluster: m[1], node: m[2], role: m[3], time: m[4], mark: m[5], message: m[6] });
    }
    if ((m = REDIS_NATIVE.exec(text))) return redisEngine(raw, { pid: Number(m[1]), role: m[2], time: m[3], mark: m[4], message: m[5] });
    const s = redisSlowText(text);
    if (s) {
      s.json = { CacheClusterId: s.cluster, CacheNodeId: s.node, Id: s.id, Timestamp: s.ts, 'Duration (us)': s.durationUs,
        Command: s.command, ClientAddress: s.client, ClientName: s.clientName };
      return redisSlow(raw, s);
    }
    return fallback(raw);
  }

  const redis = guard({
    id: 'redis',
    label: 'Redis',
    description: 'ElastiCache slow log and engine log: command, duration, client.',
    match(group) {
      const g = str(group).toLowerCase();
      if (/^\/aws\/elasticache\//.test(g)) return 1;
      if (/redis|valkey|elasticache/.test(g)) return 0.9;
      return /cache/.test(g) ? 0.3 : 0;
    },
    columns: [
      { key: 'kind', label: 'Kind', width: 72, tone: () => 'muted' },
      { key: 'command', label: 'Command', width: 100, mono: true },
      flexTitle('Detail'),
      { key: 'duration_ms', label: 'Duration', width: 88, align: 'right', mono: true, format: v => fmtMs(v),
        tone: v => (v >= REDIS_SLOW_ERROR_MS ? 'error' : v >= 10 ? 'warn' : '') },
      { key: 'client', label: 'Client', width: 150, mono: true, tone: () => 'muted' },
      { key: 'node', label: 'Node', width: 160, tone: () => 'muted' },
    ],
    facets: [
      { key: 'kind', title: 'Kind', bucket: v => ({ slow: 'Slow log', engine: 'Engine log' })[v] || str(v) },
      { key: 'command', title: 'Command' },
      { key: 'duration_ms', title: 'Duration', bucket: v => (v === null || v === undefined || v === '' ? ''
        : v < 10 ? '< 10 ms' : v < 100 ? '10–100 ms' : '≥ 100 ms') },
    ],
    parse: redisParse,
  });

  // ---------------------------------------------------------------- Elastic (Amazon OpenSearch Service)

  // OpenSearch's log4j2 layout "[%d{ISO8601}][%-5p][%-25c{1.}] [%node_name]%marker %m%n" (time in UTC, no zone):
  // shard slow logs "[t][WARN ][index.search.slowlog.query] [node] [index][0] took[1.2s], took_millis[1234],
  // total_hits[…], …, source[{…}], id[]" (also .fetch, and index.indexing.slowlog.index with "[index/uuid] took[…],
  // …, id[…], routing[], source[…]"), search request slow log (cluster.search.request.slowlog), error/application
  // logs "[t][ERROR][o.o.a.b.TransportShardBulkAction] [node] message" (stack trace lines in the same event), and
  // the JSON audit log ({"audit_category": …, "@timestamp": …}).
  const ES_HEAD = /^\[(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:[,.]\d+)?(?:Z|[+-]\d{2}:?\d{2})?)\]\s*\[\s*([A-Za-z]+)\s*\]\s*\[\s*([^\]]+?)\s*\]\s*(?:\[([^\]]*)\]\s?)?(.*)$/;
  const ES_STACK = /^\s*at |^\tat |^Caused by: |^\s*\.\.\. \d+ more|^\s*Suppressed: |^[a-z][\w$]*(\.[\w$]+)+(Exception|Error)\b/;
  const AUDIT_WARN = ['FAILED_LOGIN', 'MISSING_PRIVILEGES', 'BAD_HEADERS', 'SSL_EXCEPTION', 'OPENSEARCH_SECURITY_INDEX_ATTEMPT', 'SG_INDEX_ATTEMPT'];

  /** key[value], key[value] … pairs; values may hold nested brackets (source[{…[…]…}]). */
  function bracketPairs(s) {
    const out = {};
    const re = /([A-Za-z_][\w.]*)\[/g;
    let m;
    while ((m = re.exec(s))) {
      const from = re.lastIndex;
      let depth = 1, j = from, inStr = false;
      for (; j < s.length && depth; j++) {
        const c = s[j];
        if (inStr) { if (c === '\\') j++; else if (c === '"') inStr = false; }
        else if (c === '"') inStr = true;
        else if (c === '[') depth++;
        else if (c === ']') depth--;
      }
      if (depth) { out[m[1]] = s.slice(from); break; }   // truncated value (index.*.slowlog.source limit)
      out[m[1]] = s.slice(from, j - 1);
      re.lastIndex = j;
    }
    return out;
  }

  /** 1.2s, 850ms, 1.5m, 350micros, 12nanos → ms. */
  function durMs(s) {
    const m = /^([\d.]+)\s*(nanos|micros|ms|s|m|h|d)?$/.exec(str(s).trim());
    if (!m) return null;
    const k = { nanos: 1e-6, micros: 1e-3, ms: 1, s: 1000, m: 60000, h: 3600000, d: 86400000 }[m[2] || 'ms'];
    return round(Number(m[1]) * k);
  }

  const esFields = o => Object.assign({ kind: null, index: null, shard: null, took_ms: null, node: null, logger: null }, o);

  function esParse(raw) {
    const text = msgOf(raw);
    const lines = linesOf(text);
    const ref = rawTs(raw);
    const o = objectOf(text);
    if (o && o.audit_category) {
      const cat = str(o.audit_category);
      const user = o.audit_request_effective_user || o.audit_request_initiating_user || null;
      const indices = Array.isArray(o.audit_trace_indices) ? o.audit_trace_indices.join(', ') : o.audit_trace_indices || null;
      const fields = esFields({ kind: 'audit', index: indices, node: o.audit_node_name || null, logger: 'audit' });
      fields.category = cat;
      fields.user = user;
      return makeEvent(raw, {
        ts: objTs(o, ref), level: AUDIT_WARN.includes(cat) ? 'WARN' : 'INFO',
        title: [cat, user, o.audit_rest_request_method, o.audit_rest_request_path || o.audit_transport_request_type]
          .filter(Boolean).join(' '),
        fields, json: o,
        grid: grid([['category', cat], ['user', user], ['request', [o.audit_rest_request_method, o.audit_rest_request_path].filter(Boolean).join(' ')],
          ['layer', o.audit_request_layer], ['origin', o.audit_request_origin], ['remote address', o.audit_request_remote_address],
          ['indices', indices], ['node', o.audit_node_name]]),
      });
    }
    const m = ES_HEAD.exec(lines[0]);
    if (!m) return fallback(raw);
    const [, time, lvl, logger, node] = m;
    let body = m[5];
    const rest = lines.slice(1);
    const slow = /slowlog/.test(logger);
    const kind = slow ? (/indexing/.test(logger) ? 'index_slow' : 'search_slow')
      : /^(ERROR|FATAL)$/i.test(lvl) || /Exception|\bError\b/.test(text) ? 'error' : 'app';

    let index = null, shard = null, uuid = null;
    const im = /^\[([^\]\s/]+)(?:\/([^\]\s]+))?\](?:\[(\d+)\])?\s*/.exec(body);
    if (im && (slow || (im[3] !== undefined && im[1] !== 'gc'))) {
      index = im[1]; uuid = im[2] || null; shard = im[3] !== undefined ? Number(im[3]) : null;
      body = body.slice(im[0].length).replace(/^[,\s]+/, '');
    }
    const pairs = slow ? bracketPairs(body) : {};
    const took = pairs.took_millis !== undefined ? Number(pairs.took_millis) : pairs.took !== undefined ? durMs(pairs.took) : null;
    const source = pairs.source !== undefined ? pairs.source : null;
    const sourceJson = source ? tryJson(source) : null;

    // Slow logs are WARN whatever tier logged them: the tiers (trace…warn) are the user's own thresholds per index,
    // so nothing in the line justifies ERROR. Error logs keep their level; DEBUG exceptions AWS publishes count as ERROR.
    let level = slow ? 'WARN' : normLevel(lvl) || 'INFO';
    if (!slow && kind === 'error') level = worse(level, /Exception/.test(text) ? 'ERROR' : level);

    const fields = esFields({ kind, index, shard, took_ms: took, node: node || null, logger });
    let title;
    if (kind === 'search_slow') title = source ? squash(source) : squash(body);
    else if (kind === 'index_slow') title = (pairs.id ? `id ${pairs.id} ` : '') + squash(source || body);
    else title = body;

    const stack = rest.filter(l => l.trim()).join('\n');
    return makeEvent(raw, {
      ts: isoMs(time, ref), level, title, fields,
      json: Object.assign({ timestamp: time, level: lvl, logger, node: node || null, index, index_uuid: uuid, shard },
        slow ? Object.assign({}, pairs, { source: sourceJson || source }) : { message: [body].concat(rest).join('\n') }),
      code: source ? { lang: sourceJson ? 'json' : 'text', text: sourceJson ? JSON.stringify(sourceJson, null, 2) : source }
        : stack ? { lang: 'text', text: stack } : null,
      grid: grid([
        ['kind', ES_KIND_LABEL[kind]], ['index', index], ['shard', shard], ['took', took !== null ? fmtMs(took) : null],
        ['total hits', pairs.total_hits], ['search type', pairs.search_type], ['total shards', pairs.total_shards],
        ['document id', slow ? pairs.id : null], ['routing', pairs.routing],
        ['exception', rest.find(l => /^[a-z][\w$]*(\.[\w$]+)+(Exception|Error)\b/.test(l)) || null],
        ['node', node], ['logger', logger],
      ]),
    });
  }

  const ES_KIND_LABEL = { search_slow: 'Search slow log', index_slow: 'Indexing slow log', error: 'Error', app: 'Application', audit: 'Audit' };

  const elastic = guard({
    id: 'elastic',
    label: 'Elastic',
    description: 'OpenSearch slow logs and error logs: index, shard, took, query.',
    match(group) {
      const g = str(group).toLowerCase();
      if (/elasticache/.test(g)) return 0;
      if (/^\/aws\/(opensearchservice|aes|opensearch)\//.test(g)) return 1;
      if (/opensearch|elasticsearch/.test(g)) return 0.9;
      if (/\/es\/|(^|[\/_-])es([\/_-]|$)/.test(g)) return 0.7;
      return /elastic|kibana/.test(g) ? 0.5 : 0;
    },
    columns: [
      { key: 'kind', label: 'Kind', width: 110, format: v => ES_KIND_LABEL[v] || str(v), tone: v => (v === 'error' ? 'error' : 'muted') },
      { key: 'index', label: 'Index', width: 150, mono: true },
      { key: 'shard', label: 'Shard', width: 56, align: 'right', mono: true, format: v => str(v) },
      flexTitle('Query / message'),
      { key: 'took_ms', label: 'Took', width: 84, align: 'right', mono: true, format: v => fmtMs(v),
        tone: v => (v >= 10000 ? 'error' : v >= 1000 ? 'warn' : '') },
      { key: 'node', label: 'Node', width: 110, mono: true, format: v => str(v).slice(0, 12), tone: () => 'muted' },
    ],
    facets: [
      { key: 'kind', title: 'Kind', bucket: v => ES_KIND_LABEL[v] || str(v) },
      { key: 'index', title: 'Index' },
      levelFacet,
    ],
    parse: esParse,
    // A Java stack trace on lines of its own belongs to the log line before it.
    continues(prev, raw) {
      if (!sameStream(prev, raw)) return false;
      const first = linesOf(msgOf(raw))[0];
      return !ES_HEAD.test(first) && ES_STACK.test(first);
    },
    append: reparse(esParse),
  });

  // ---------------------------------------------------------------- samples

  // Mock data: realistic events for the last 15 minutes before 2026-12-04T15:05:00Z.
  const pad = (n, w = 2) => String(n).padStart(w, '0');
  function stamps(t) {
    const d = new Date(t);
    const Y = d.getUTCFullYear(), M = pad(d.getUTCMonth() + 1), D = pad(d.getUTCDate());
    const h = pad(d.getUTCHours()), mi = pad(d.getUTCMinutes()), s = pad(d.getUTCSeconds()), ms = pad(d.getUTCMilliseconds(), 3);
    const dubai = new Date(t + 4 * 3600000);
    return {
      py: `${Y}-${M}-${D} ${h}:${mi}:${s},${ms}`,                                  // Python asctime
      iso: `${Y}-${M}-${D}T${h}:${mi}:${s}.${ms}${pad(d.getUTCMilliseconds() * 7 % 1000, 3)}Z`,   // MySQL, µs
      dubai: dubai.toISOString().replace('Z', '').replace(/\.(\d{3})$/, '.$1000') + '+04:00',  // isoformat(), Asia/Dubai
      es: `${Y}-${M}-${D}T${h}:${mi}:${s},${ms}`,                                  // log4j ISO8601
      esZ: `${Y}-${M}-${D}T${h}:${mi}:${s}.${ms}+00:00`,
      redis: `${D} ${MONTHS[d.getUTCMonth()][0].toUpperCase()}${MONTHS[d.getUTCMonth()].slice(1)} ${Y} ${h}:${mi}:${s}.${ms}`,
      sec: Math.floor(t / 1000),
    };
  }
  function sampleSet(n, rows) {
    return rows.map(([clock, stream, message, lag], i) => {
      const [h, mi, s, ms] = clock.split(/[:.]/).map(Number);
      const t = Date.UTC(2026, 11, 4, h, mi, s, ms || 0);
      const timestamp = t + (lag === undefined ? 2 : lag);
      return {
        eventId: `3${n}${pad(i, 3)}${String(timestamp).padStart(16, '0')}${pad(i * 7919 % 100000, 5)}`,
        timestamp,
        message: typeof message === 'function' ? message(stamps(t)) : message,
        logStreamName: stream,
        ingestionTime: timestamp + 640 + (i * 37) % 300,
      };
    });
  }

  const W1 = 'celery/celery-worker/5d1c0b8e2f4a4f0f9b3e6c7a8d9e0f12';
  const W2 = 'celery/celery-worker/a07e3c9d1b2f4e5a8c6d7e8f9a0b1c2d';
  const SWEEP = 'webhooks.sweep[0b7d9a52-3c1e-4f8a-9d2b-6e5f4a3c2b1d]';
  const GRADE = 'graded_quiz.grade_ai_question_batch[8f2c3b1e-4d5a-4c6b-9e7f-1a2b3c4d5e6f]';
  const USAGE = 'telemetry.record_ai_usage_event[c41e7a90-2b3d-4e5f-8a6b-7c8d9e0f1a2b]';
  const EMBED = 'pdf.embed_content_v2[5a6b7c8d-9e0f-4a1b-8c2d-3e4f5a6b7c8d]';
  const BULK = 'bulk_import.run[e3d2c1b0-a9f8-4e7d-b6c5-a4b3c2d1e0f9]';
  const COMPACT = 'chat.compaction_sweep[71c2d3e4-f5a6-4b7c-8d9e-0f1a2b3c4d5e]';
  const celerySamples = sampleSet(1, [
    ['14:50:02.118', W1, t => `[${t.py}: INFO/MainProcess] Task ${SWEEP} received`],
    ['14:50:02.391', W1, t => `[${t.py}: INFO/ForkPoolWorker-1] [WEBHOOK] task webhooks.sweep queued 2 due deliveries`],
    ['14:50:02.402', W1, t => `[${t.py}: INFO/ForkPoolWorker-1] Task ${SWEEP} succeeded in 0.2817s: None`],
    ['14:51:40.010', W2, t => `[${t.py}: INFO/MainProcess] Task ${GRADE} received`],
    ['14:51:43.874', W2, t => `[${t.py}: ERROR/ForkPoolWorker-2] Task ${GRADE} raised unexpected: KeyError('tenant_id')`],
    ['14:51:43.874', W2, 'Traceback (most recent call last):', 3],
    ['14:51:43.874', W2, '  File "/usr/local/lib/python3.12/site-packages/celery/app/trace.py", line 453, in trace_task', 3],
    ['14:51:43.874', W2, '    R = retval = fun(*args, **kwargs)', 4],
    ['14:51:43.874', W2, '  File "/app/app/tenancy/context.py", line 188, in wrapper', 4],
    ['14:51:43.874', W2, '    with tenant_scope(kwargs.pop("tenant_id")):', 4],
    ['14:51:43.874', W2, "KeyError: 'tenant_id'", 5],
    ['14:53:05.220', W1, t => `${t.py} WARNING ChatAgent: Primary model timed out after 30s; falling back to tier=fast model=gpt-4.1-mini`],
    ['14:54:12.507', W1, t => `[${t.py}: INFO/MainProcess] Task ${USAGE} received`],
    ['14:54:12.733', W1, t => `[${t.py}: INFO/ForkPoolWorker-1] {'kind': 'ai_usage', 'feature': 'grading', 'provider': 'openai', 'model': 'gpt-4.1', 'prompt_tokens': 1812, 'completion_tokens': 264, 'latency_ms': 2140, 'status': 'success', 'total_tokens': 2076, 'cached_tokens': 0, 'reasoning_tokens': None, 'user_id': 5121, 'institute_id': 12, 'tenant_id': 7, 'trace_id': 'f1e2d3c4b5a69788', 'request_id': None, 'cost_estimate_usd': 0.00573, 'error_class': None, 'created_at': '${t.dubai}'}`],
    ['14:54:12.741', W1, t => `[${t.py}: INFO/ForkPoolWorker-1] Task ${USAGE} succeeded in 0.2205s: None`],
    ['14:56:30.002', W2, t => `[${t.py}: INFO/MainProcess] Task ${EMBED} received`],
    ['14:56:41.660', W2, t => `[${t.py}: INFO/ForkPoolWorker-3] Task ${EMBED} retry: Retry in 60s: RateLimitError('Error code: 429 - Rate limit reached for text-embedding-3-small')`],
    ['14:57:41.702', W2, t => `[${t.py}: INFO/MainProcess] Task ${EMBED} received`],
    ['14:58:20.913', W2, t => `[${t.py}: INFO/ForkPoolWorker-3] Task ${EMBED} succeeded in 38.9412s: None`],
    ['14:59:05.300', W1, t => `{"timestamp": "${t.dubai}", "event_type": "prohibited_topic_screen", "verdict": "allowed", "tenant_id": 7, "user_id": 5121, "thread_id": "t_9c2e41", "latency_ms": 412}`],
    ['14:59:50.118', W2, t => `[${t.py}: INFO/MainProcess] Task ${BULK} received`],
    ['15:01:10.452', W2, t => `[${t.py}: ERROR/MainProcess] Process 'ForkPoolWorker-4' pid:61 exited with 'signal 9 (SIGKILL)'`],
    ['15:01:10.467', W2, t => `[${t.py}: ERROR/MainProcess] Task handler raised error: WorkerLostError('Worker exited prematurely: signal 9 (SIGKILL) Job: 41.')`],
    ['15:03:58.120', W1, t => `[${t.py}: WARNING/ForkPoolWorker-1] [WEBHOOK ERROR] delivery 1842 failed: HTTP 502 from lms.example.edu; next attempt in 240s`],
    ['15:04:59.800', W1, t => `[${t.py}: INFO/ForkPoolWorker-1] Task ${COMPACT} succeeded in 0.0412s: None`],
  ]);

  const DB = 'schools-uat-db';
  const slow = (qt, lock, sent, examined, sql, db = 'schools', user = 'schools_app', ip = '10.0.12.41', id = 48213) => t =>
    `# Time: ${t.iso}\n# User@Host: ${user}[${user}] @  [${ip}]  Id: ${id}\n` +
    `# Query_time: ${qt.toFixed(6)}  Lock_time: ${lock.toFixed(6)} Rows_sent: ${sent}  Rows_examined: ${examined}\n` +
    `use ${db};\nSET timestamp=${t.sec - Math.floor(qt)};\n${sql}`;
  const databaseSamples = sampleSet(2, [
    ['14:50:31.204', DB, slow(2.418734, 0.000012, 25, 412880,
      "SELECT s.id, s.student_id, s.score FROM graded_quiz_submissions s JOIN users u ON u.id = s.student_id WHERE s.quiz_id = 911 AND s.status = 'pending' ORDER BY s.created_at DESC LIMIT 25;"), 900],
    ['14:51:02.877', DB, t => `${t.iso} 48190 [Note] [MY-010914] [Server] Aborted connection 48190 to db: 'schools' user: 'schools_app' host: '10.0.12.41' (Got an error reading communication packets).`],
    ['14:52:10.015', DB, slow(1.093122, 0.000009, 1, 98213,
      'SELECT COUNT(*) FROM chat_messages WHERE thread_id = \'t_9c2e41\' AND created_at > \'2026-12-01 00:00:00\';'), 900],
    ['14:53:44.630', DB, slow(6.120544, 0.000210, 0, 1840022,
      "UPDATE graded_quiz_answers a\n  JOIN graded_quiz_submissions s ON s.id = a.submission_id\n   SET a.ai_status = 'failed'\n WHERE s.quiz_id = 911\n   AND a.ai_status = 'pending';", 'schools', 'schools_app', '10.0.12.57', 48244), 900],
    ['14:54:20.330', DB, t => `${t.iso} 0 [Warning] [MY-010055] [Server] IP address '10.0.7.19' could not be resolved: Name or service not known`],
    ['14:55:12.402', DB, slow(1.412007, 0.000015, 340, 340, 'SELECT * FROM knowledge_base_chunks WHERE knowledge_base_id IN (14, 15, 16) ORDER BY position;'), 900],
    ['14:56:58.991', DB, slow(12.734501, 3.004112, 1, 9215573,
      "SELECT tenant_id, COUNT(*) AS n, SUM(cost_estimate_usd) FROM ai_usage_events WHERE created_at >= '2026-11-01' GROUP BY tenant_id;", 'schools', 'report_ro', '10.0.9.3', 48301), 900],
    ['14:57:30.114', DB, t => `${t.iso} 48302 [Note] [MY-010926] [Server] Access denied for user 'report_ro'@'10.0.9.3' (using password: YES)`],
    ['14:58:45.509', DB, slow(1.877310, 0.000011, 50, 61022, "SELECT id, title FROM courses WHERE institute_id = 12 AND title LIKE '%algebra%' LIMIT 50;"), 900],
    ['15:00:03.020', DB, t => `${t.iso}\t48213 Query\tSELECT id FROM webhook_deliveries WHERE status = 'pending' AND next_attempt_at <= NOW() LIMIT 100`],
    ['15:00:40.881', DB, slow(3.802119, 0.000013, 1, 552310,
      'DELETE FROM chat_checkpoints WHERE thread_id = \'t_51aa09\' AND checkpoint_ns = \'\' AND created_at < \'2026-11-27 00:00:00\';', 'schools', 'schools_app', '10.0.12.57', 48244), 900],
    ['15:01:55.217', DB, t => `${t.iso} 48377 [ERROR] [MY-013132] [Server] The table '/rdsdbdata/tmp/#sql1_2a_7' is full!`],
    ['15:02:30.640', DB, slow(0.731456, 0.000008, 12, 24019, 'SELECT * FROM attendance_records WHERE student_id = 5121 AND date >= \'2026-11-01\';'), 900],
    ['15:04:12.003', DB, slow(4.518874, 0.000020, 2000, 2000,
      "INSERT INTO bulk_import_rows (job_id, line_no, payload) VALUES (77, 1, '{\"name\": \"A. Student\"}'), (77, 2, '{\"name\": \"B. Student\"}');", 'schools', 'schools_app', '10.0.12.57', 48390), 900],
  ]);

  const RC = 'schools-uat-redis-001';
  const slowJson = (id, us, command, client) => t => JSON.stringify({ CacheClusterId: RC, CacheNodeId: '0001', Id: id,
    Timestamp: t.sec, 'Duration (us)': us, Command: command, ClientAddress: client, ClientName: '' });
  const engineJson = (lvl, role, message) => t => JSON.stringify({ CacheClusterId: RC, CacheNodeId: '0001', LogLevel: lvl,
    Role: role, Time: `${t.redis} UTC`, Message: message });
  const redisSamples = sampleSet(3, [
    ['14:50:12.000', RC, slowJson(4812, 12450, 'BRPOP ... (5 more arguments)', '10.0.12.41:51234'), 9000],
    ['14:51:30.000', RC, slowJson(4813, 15800, 'EVALSHA ... (4 more arguments)', '10.0.12.57:40112'), 9000],
    ['14:52:05.511', RC, engineJson('NOTICE', 'C', 'Background saving started'), 800],
    ['14:52:07.903', RC, engineJson('NOTICE', 'M', 'Background saving terminated with success'), 800],
    ['14:53:48.000', RC, slowJson(4814, 182340, 'KEYS ... (1 more arguments)', '10.0.9.3:60021'), 9000],
    ['14:55:20.000', RC, slowJson(4815, 10920, 'LRANGE ... (3 more arguments)', '10.0.12.41:51234'), 9000],
    ['14:56:02.000', RC, t => `${RC},0001,${t.sec},27650,HGETALL ... (1 more arguments),10.0.12.57:40112,`, 9000],
    ['14:57:41.000', RC, slowJson(4817, 11200, 'SET ... (4 more arguments)', '10.0.12.41:51240'), 9000],
    ['14:58:33.120', RC, engineJson('WARNING', 'M', 'Client closed for overcoming of output buffer limits.'), 800],
    ['14:59:59.000', RC, slowJson(4818, 48900, 'DEL ... (37 more arguments)', '10.0.12.57:40112'), 9000],
    ['15:01:14.000', RC, slowJson(4819, 13100, 'ZRANGEBYSCORE ... (5 more arguments)', '10.0.12.41:51234'), 9000],
    ['15:02:40.770', RC, t => `${RC}/0001:M ${t.redis} UTC * DB saved on disk`, 800],
    ['15:03:22.000', RC, slowJson(4820, 104500, 'SCAN ... (4 more arguments)', '10.0.9.3:60021'), 9000],
    ['15:04:41.000', RC, slowJson(4821, 16700, 'MGET ... (12 more arguments)', '10.0.12.57:40112'), 9000],
  ]);

  const ND = '9c1f6e2a4b7d8e3f0a5c6b1d2e7f8a9b';
  const SS = 'Kq7vD2pZx4LmN8rT-search-slow-logs';
  const IS = 'Kq7vD2pZx4LmN8rT-index-slow-logs';
  const AL = 'Kq7vD2pZx4LmN8rT-application-logs';
  const elasticSamples = sampleSet(4, [
    ['14:50:18.442', SS, t => `[${t.es}][WARN ][index.search.slowlog.query] [${ND}] [app-logs][0] took[1.4s], took_millis[1432], total_hits[10000+ hits], types[], stats[], search_type[QUERY_THEN_FETCH], total_shards[5], source[{"size":50,"query":{"bool":{"filter":[{"term":{"tenant_id":{"value":7}}},{"range":{"created_at":{"gte":"now-7d"}}}]}},"sort":[{"created_at":{"order":"desc"}}]}], id[], `],
    ['14:51:02.903', IS, t => `[${t.es}][WARN ][index.indexing.slowlog.index] [${ND}] [ai_usage_events/Xq2mVt8bS3Kc1pR9wN4yHg] took[812.4ms], took_millis[812], type[_doc], id[qW3eR5tY7uI9oP1a], routing[], source[{"kind":"ai_usage","feature":"grading","provider":"openai","model":"gpt-4.1","total_tokens":2076,"tenant_id":7}]`],
    ['14:52:40.117', AL, t => `[${t.es}][WARN ][o.o.m.j.JvmGcMonitorService] [${ND}] [gc][1834201] overhead, spent [1.1s] collecting in the last [1.6s]`],
    ['14:53:15.660', SS, t => `[${t.es}][WARN ][index.search.slowlog.fetch] [${ND}] [audit_events][2] took[620ms], took_millis[620], total_hits[318 hits], types[], stats[], search_type[QUERY_THEN_FETCH], total_shards[3], source[{"size":500,"query":{"term":{"entity_type":{"value":"submission"}}}}], id[], `],
    ['14:54:02.318', AL, t => `[${t.es}][ERROR][o.o.a.b.TransportShardBulkAction] [${ND}] [audit_events][1] failed to execute bulk item (index) index {[audit_events][_doc][e1f2a3b4], source[n/a, actual length: [2.1kb], max length: 2kb]}\norg.opensearch.index.mapper.MapperParsingException: failed to parse field [after.score] of type [long] in document with id 'e1f2a3b4'. Preview of field's value: '97.5'\n\tat org.opensearch.index.mapper.FieldMapper.parse(FieldMapper.java:255) ~[opensearch-2.11.0.jar:2.11.0]\n\tat org.opensearch.index.mapper.DocumentParser.parseObjectOrField(DocumentParser.java:540) ~[opensearch-2.11.0.jar:2.11.0]\nCaused by: java.lang.IllegalArgumentException: Value [97.5] has a decimal part\n\tat org.opensearch.index.mapper.NumberFieldMapper$NumberType$7.parse(NumberFieldMapper.java:1101) ~[opensearch-2.11.0.jar:2.11.0]\n\t... 22 more`],
    ['14:55:47.009', SS, t => `[${t.es}][WARN ][index.search.slowlog.query] [${ND}] [ai_usage_events][0] took[4.8s], took_millis[4821], total_hits[912 hits], types[], stats[], search_type[QUERY_THEN_FETCH], total_shards[5], source[{"size":0,"query":{"range":{"created_at":{"gte":"2026-11-01"}}},"aggregations":{"by_tenant":{"terms":{"field":"tenant_id","size":500},"aggregations":{"cost":{"sum":{"field":"cost_estimate_usd"}}}}}}], id[], `],
    ['14:57:03.224', AL, t => `[${t.es}][DEBUG][o.o.a.s.TransportSearchAction] [${ND}] [app-logs][3], node[${ND}], [P], s[STARTED], a[id=pX1q2W3e]: Failed to execute [SearchRequest{searchType=QUERY_THEN_FETCH, indices=[app-logs]}] lastShard [true]\norg.opensearch.search.SearchParseException: failed to parse search source. unknown field [qeury]`],
    ['14:58:30.551', IS, t => `[${t.es}][WARN ][index.indexing.slowlog.index] [${ND}] [app-logs/aB3cD4eF5gH6iJ7kL8mN9o] took[1.2s], took_millis[1204], type[_doc], id[zX9cV8bN7mQ6], routing[], source[{"path":"/api/graded-quiz/911/submissions","method":"GET","status_code":200,"process_time":0.412,"tenant_id":7}]`],
    ['14:59:12.870', AL, t => `[${t.es}][WARN ][o.o.c.r.a.DiskThresholdMonitor] [${ND}] high disk watermark [90%] exceeded on [${ND}][${ND}][/hdd1/nodes/0] free: 4.6gb[9.2%], shards will be relocated away from this node`],
    ['15:00:25.093', SS, t => `[${t.es}][WARN ][index.search.slowlog.query] [${ND}] [webhook_events][1] took[12.3s], took_millis[12310], total_hits[48211 hits], types[], stats[], search_type[QUERY_THEN_FETCH], total_shards[3], source[{"size":10000,"query":{"wildcard":{"payload.event":{"wildcard":"*submission*"}}}}], id[], `],
    ['15:01:44.410', AL, t => JSON.stringify({ audit_cluster_name: '111122223333:schools-uat', audit_node_name: ND, audit_category: 'FAILED_LOGIN',
      audit_request_origin: 'REST', audit_request_layer: 'REST', audit_rest_request_method: 'GET', audit_rest_request_path: '/_plugins/_security/authinfo',
      audit_request_effective_user: 'report_ro', audit_request_remote_address: '10.0.9.3', '@timestamp': t.esZ, audit_format_version: 4 })],
    ['15:02:58.006', SS, t => `[${t.es}][WARN ][index.search.slowlog.query] [${ND}] [audit_events][0] took[2.2s], took_millis[2207], total_hits[1043 hits], types[], stats[], search_type[QUERY_THEN_FETCH], total_shards[3], source[{"size":100,"query":{"bool":{"must":[{"match":{"action":"grade.update"}}],"filter":[{"term":{"tenant_id":7}}]}}}], id[], `],
    ['15:04:20.732', AL, t => `[${t.es}][ERROR][o.o.i.e.Engine] [${ND}] [app-logs][4] failed engine [refresh failed source[schedule]]\njava.io.IOException: No space left on device\n\tat sun.nio.ch.FileDispatcherImpl.write0(Native Method) ~[?:?]`],
  ]);

  return {
    celery, database, redis, elastic,
    samples: { celery: celerySamples, database: databaseSamples, redis: redisSamples, elastic: elasticSamples },
  };
});
