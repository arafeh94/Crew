// Preview helper: only runs when the page is opened outside Crew (no window.crew). Crew ignores it. It fakes Crew
// (storage, theme, Jira) and AWS (STS and CloudWatch Logs, answered from made-up API logs and kinds.js's samples),
// with a clock starting at 2026-12-04 15:05 UTC. ?light: light theme · ?reset: forget saved profiles · ?one: one Jira project ·
// ?slow=ms: every AWS call takes this long. ?oci=down|blocked|fallback|opening: how connect's helper (OCI) behaves. ?quiet: nothing is logged.
(() => {
  if (window.crew) return;
  const q = new URLSearchParams(location.search);
  const dark = !q.has('light');
  const vars = dark
    ? { strip: '#1c1c1c', page: '#202020', card: '#2b2b2b', card2: '#323232', border: '#3d3d3d', text1: '#f3f3f3', text2: '#c5c5c5', text3: '#8f8f8f', accent: '#4cc2ff', 'accent-hover': '#47b1e8', 'accent-pressed': '#42a1d2', 'accent-text': '#99ebff', 'on-accent': '#000000', success: '#6ccb5f', warning: '#fce100', critical: '#ff99a4', info: '#60cdff', review: '#d7a6ff' }
    : { strip: '#eeeeee', page: '#f3f3f3', card: '#ffffff', card2: '#f7f7f7', border: '#e3e3e3', text1: '#1b1b1b', text2: '#5d5d5d', text3: '#6f6f6f', accent: '#0067c0', 'accent-hover': '#1975c5', 'accent-pressed': '#3183ca', 'accent-text': '#003e92', 'on-accent': '#ffffff', success: '#0f7b0f', warning: '#9d5d00', critical: '#c42b1c', info: '#0067c0', review: '#8764b8' };
  for (const [k, v] of Object.entries(vars)) document.documentElement.style.setProperty('--crew-' + k, v);
  window.addEventListener('error', e => { const d = document.createElement('pre'); d.style.cssText = 'position:fixed;bottom:0;left:0;right:0;background:#c00;color:#fff;z-index:999;margin:0;padding:6px;font-size:11px'; d.textContent = 'ERROR: ' + e.message + ' @' + e.lineno; document.body.appendChild(d); });

  // ---- the clock: starts at 2026-12-04 15:05 UTC and runs
  const T0 = Date.parse('2026-12-04T15:05:00Z');
  const realNow = Date.now.bind(Date);
  const started = realNow();
  Date.now = () => T0 + (realNow() - started);

  // ---- Crew
  const KEY = 'connect-mock';
  if (q.has('reset')) { localStorage.removeItem(KEY); indexedDB.deleteDatabase('connect-vault'); }
  const kv = JSON.parse(localStorage.getItem(KEY) || '{}');
  const handlers = {};
  window.crew = {
    context: async () => ({ theme: { name: dark ? 'Dark' : 'Light', dark } }),
    on: (n, h) => { (handlers[n] = handlers[n] || []).push(h); }, off: () => {},
    ready: async () => { document.title += ' ✓'; },
    storage: {
      get: async k => (k in kv ? JSON.parse(JSON.stringify(kv[k])) : null),
      set: async (k, v) => { kv[k] = JSON.parse(JSON.stringify(v)); localStorage.setItem(KEY, JSON.stringify(kv)); },
      remove: async k => { delete kv[k]; localStorage.setItem(KEY, JSON.stringify(kv)); },
      keys: async () => Object.keys(kv),
    },
    pickFolder: async () => ({ id: 'f1', name: 'connect', path: '\\\\wsl.localhost\\Ubuntu\\home\\me\\.cache\\connect' }),
    listFiles: async () => (q.get('oci') === 'down' ? [] : [{ path: 'connect-ui.json', name: 'connect-ui.json', url: 'mock:connect-ui.json' }]),
    jiraProjects: async () => (q.has('one') ? [{ key: 'INSTRUCT', name: 'InstrucTwin' }] : [{ key: 'INSTRUCT', name: 'InstrucTwin' }, { key: 'OPS', name: 'Operations' }]),
    ask: async prompt => { window.__lastAsk = prompt; await new Promise(r => setTimeout(r, 900)); return { json: { query: 'status:4xx path:/auth/*', range: '1h', summary: '4xx responses on /auth in the last hour' } }; },
    reportBug: async draft => { window.__lastReport = draft; return { key: draft.project + '-1234', url: 'https://example.atlassian.net/browse/' + draft.project + '-1234' }; },
  };
  window.__mockHide = h => (handlers[h ? 'hidden' : 'shown'] || []).forEach(f => f());

  // ---- AWS
  const GROUPS = [
    '/ecs/instructwin-api-prod', '/ecs/instructwin-celery-prod', '/ecs/instructwin-api-stg', '/ecs/instructwin-celery-stg',
    '/ecs/instructwin-api-dev', '/ecs/instructwin-uat/backend', '/ecs/instructwin-uat/celery-worker',
    '/aws/rds/instance/instructwin-prod/slowquery', '/aws/rds/instance/instructwin-prod/error',
    '/aws/elasticache/instructwin-redis/slow-log', '/aws/OpenSearchService/domains/instructwin/search-logs',
    '/codebuild/instructwin-uat', '/aws/lambda/instructwin-sql-backup', '/aws/lambda/billing-private',
  ];
  const DENIED = new Set(['/aws/lambda/billing-private']);

  let seed = 0;
  const hash = s => { let h = 2166136261; for (let i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = Math.imul(h, 16777619); } return h >>> 0; };
  const pick = (h, list) => list[h % list.length];

  const PATHS = [
    ['GET', '/teacher_students/gradebook/3006', { term_id: '567', limit: '50' }], ['GET', '/teacher_students/course_weight/3006', null],
    ['GET', '/terms', { academic_year_id: '550' }], ['GET', '/notifications/unread-count', null], ['GET', '/tenant/subscription/access-status', null],
    ['GET', '/auth/users/me', null], ['GET', '/config', null], ['GET', '/v1/public/tamm/t4k-ahmad.hammoud1001', null],
    ['GET', '/teacher_home/attainment', { term_id: '567' }], ['GET', '/teacher_report/trainees-summary/3006', null],
    ['POST', '/chat/messages', null], ['POST', '/activity/heartbeat', null],
  ];
  const STACK = 'Traceback (most recent call last):\n  File "/usr/local/lib/python3.12/site-packages/anyio/_backends/_asyncio.py", line 967, in run\n    result = context.run(func, *args)\n  File "/usr/local/lib/python3.12/site-packages/sqlalchemy/orm/session.py", line 2351, in execute\n    return self._execute_internal(\n  File "/app/app/auth/auth.py", line 1112, in read_current_user\n    user = user_service.get_user_by_id(db, uid)\n  File "/app/app/impersonate/service.py", line 63, in switchable_scopes\n    scopes = verified_actor(actor)\n  File "/app/app/impersonate/service.py", line 33, in verified_actor\n    return user_service.get_user_by_id(db, actor.id)\n  File "/app/app/users/user_service.py", line 128, in get_user_by_id\n    return guard.filter(stmt)\n  File "/app/app/tenancy/guard.py", line 192, in _filter_statements\n    raise KeyError("tenant_id")\nKeyError: \'tenant_id\'';

  /** The made-up API's log lines in one second. */
  function backendSecond(group, sec) {
    const h = hash(group + sec);
    const out = [];
    const n = h % 7 === 0 ? 2 : h % 3 === 0 ? 1 : h % 5 === 0 ? 1 : 0;
    for (let i = 0; i < n; i++) {
      const hh = hash(group + sec + ':' + i);
      const [method, path, qp] = pick(hh, PATHS);
      const t = sec * 1000 + (hh % 1000);
      let status = 200;
      if (hh % 41 === 0) status = 404; else if (hh % 97 === 0) status = 500; else if (method === 'POST' && hh % 2) status = 201;
      const tenant = hh % 3 ? 46 : 9;
      const user = 207700 + (hh % 90);
      const ev = {
        timestamp: new Date(t).toISOString().replace('Z', '+00:00'), path, method, status_code: status, user_id: user,
        actor_user_id: hh % 13 === 0 ? 1 : null, institute_id: 558, tenant_id: tenant, feature: null,
        trace_id: (hh.toString(16) + 'f61d4c259c0a8d48a464219d').slice(0, 8) + '-f61d-4c25-9c0a-8d48a464219d',
        request_body: method === 'POST' ? JSON.stringify({ text: 'hello', thread_id: 812 }) : null,
        response_body: status === 500 ? JSON.stringify({ detail: 'Internal server error' }) : JSON.stringify({ id: 3006, name: 'AI Literacy - AI-B', graded_assesments: [{ id: 1, score: 94 }, { id: 2, score: 88 }] }).slice(0, hh % 4 === 0 ? 80 : 2000) + (hh % 4 === 0 ? '...(truncated)' : ''),
        query_params: qp ? JSON.stringify(qp) : null, path_params: null, process_time: ((hh % 900) + 8) / 1000 * (status === 500 ? 4 : 1),
        started_at: new Date(t - 50).toISOString(), error_class: status === 500 ? 'builtins.KeyError' : null,
        error_message: status === 500 ? "'tenant_id'" : null, stack_trace: status === 500 ? STACK : null, event_type: 'audit',
      };
      const stream = 'ecs/backend/' + (hh % 2 ? '8f2c11aa04d2' : 'a91d77c3e5f0');
      out.push({ t, stream, message: JSON.stringify(ev) });
      const qs = qp ? '?' + new URLSearchParams(qp) : '';
      out.push({ t: t + 2, stream, message: `INFO:     94.187.23.${(hh % 200) + 10}:0 - "${method} ${path}${qs} HTTP/1.1" ${status} ${status === 200 ? 'OK' : status === 201 ? 'Created' : status === 404 ? 'Not Found' : 'Internal Server Error'}` });
    }
    if (h % 53 === 0) out.push({ t: sec * 1000 + 480, stream: 'ecs/backend/8f2c11aa04d2', message: `WARNING:app:{'message': 'nothing narrows the statement on user to tenant 46', 'level': 'warning', 'kind': 'app', 'logger': 'app.tenancy.guard', 'during': 'GET /auth/users/me', 'trace_id': '893c8bcc-1d2e-4f00-9a1b-ff9e', 'user_id': 207755, 'actor_user_id': 1, 'tenant_id': 46, 'stack': [{'file': '/app/app/auth/auth.py', 'line': 1112, 'fn': 'read_current_user'}, {'file': '/app/app/impersonate/service.py', 'line': 63, 'fn': 'switchable_scopes'}, {'file': '/app/app/impersonate/service.py', 'line': 33, 'fn': 'verified_actor'}, {'file': '/app/app/users/user_service.py', 'line': 128, 'fn': 'get_user_by_id'}, {'file': '/app/app/tenancy/guard.py', 'line': 192, 'fn': '_filter_statements'}, {'file': '/usr/local/lib/python3.12/site-packages/sqlalchemy/orm/query.py', 'line': 2700, 'fn': 'all'}, {'file': '/usr/local/lib/python3.12/site-packages/anyio/to_thread.py', 'line': 56, 'fn': 'run_sync'}, {'file': '/usr/lib/python3.12/threading.py', 'line': 1010, 'fn': 'run'}]}` });
    return out;
  }

  function eventsFor(group, from, to) {
    const out = [];
    const K = window.ConnectKinds || {};
    const L = window.ConnectLogs;
    const kinds = [L.backend, K.celery, K.database, K.redis, K.elastic].filter(Boolean);
    const kind = L.guessKind(group, kinds);
    if (kind.id !== 'backend' && K.samples && K.samples[kind.id]) {
      for (const e of K.samples[kind.id]) if (e.timestamp >= from && e.timestamp <= to) out.push({ eventId: group + e.eventId, timestamp: e.timestamp, message: e.message, logStreamName: e.logStreamName });
      return out;
    }
    const s0 = Math.floor(from / 1000), s1 = Math.floor(to / 1000);
    for (let s = s0; s <= s1; s++) for (const e of backendSecond(group, s)) if (e.t >= from && e.t <= to) out.push({ eventId: `${group}:${e.t}:${hash(e.message)}`, timestamp: e.t, message: e.message, logStreamName: e.stream });
    return out;
  }

  const json = (status, body) => new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json', 'x-amzn-ErrorType': status >= 400 ? body.__type || '' : '' } });
  const realFetch = window.fetch.bind(window);

  // ---- connect's helper: its runs, with the API's made-up lines
  const runs = [];
  function helperAnswer(u, init) {
    const how = q.get('oci');
    if (how === 'blocked' && init.mode !== 'no-cors') throw new TypeError('Failed to fetch');
    const b = JSON.parse(init.body || '{}');
    const stamp = t => new Date(t).toISOString().slice(0, 19) + 'Z';
    const linesOf = (r, from, to) => eventsFor(r.code === 's31' ? '/ecs/instructwin-celery-prod' : '/ecs/instructwin-api-prod', from, to).sort((x, y) => x.timestamp - y.timestamp).map(e => `${stamp(e.timestamp)}  ${r.code === 's31' ? 'celery-worker-7c9' : 'backend-5d8f'}  ${e.message.replace(/\n/g, ' ')}`);
    if (u.endsWith('/api/catalog')) return json(200, { services: [{ code: 's3' }, { code: 's31' }] });
    if (u.endsWith('/api/start')) {
      const n = parseInt(b.since, 10) * (b.since.endsWith('m') ? 60e3 : 1000);
      const r = { id: `${b.code}-${runs.length + 1}`, code: b.code, started: Date.now(), status: 'running', at: Date.now(), n, last: 0, all: ['→ ai-tutor · backend pods, straight from Kubernetes  (then live)'] };
      if (n > 10800e3) r.all = ['  (more than 3 h back: OCI Logging, which keeps 30 days)'];
      runs.push(r);
      return json(200, { id: r.id });
    }
    if (u.endsWith('/api/stop')) { const r = runs.find(x => x.id === b.id); if (r) r.status = 'stopped'; return json(200, {}); }
    if (u.endsWith('/api/poll')) {
      for (const r of runs) if (r.status === 'running' && how !== 'opening') {
        const t = Date.now();
        if (!r.last && t - r.at > 1500) {
          if (how === 'fallback') r.all.push('  → Using OCI Logging instead: complete, but lines show 3-5 min after they happen.');
          r.all.push(...linesOf(r, t - r.n, t), how === 'fallback' || r.n > 10800e3 ? '  ── following: new batches checked every 5 s ──' : '  ── live: 4 pod(s) ──');
          r.last = t;
        } else if (r.last) { r.all.push(...linesOf(r, r.last + 1, t)); r.last = t; }
      }
      return json(200, { runs: runs.map(r => { const c = b.cursors[r.id] || 0; return { id: r.id, code: r.code, started: r.started, status: r.status, rc: null, from: c, lines: r.all.slice(c), next: r.all.length }; }) });
    }
    return json(404, {});
  }
  window.fetch = async (url, init = {}) => {
    const u = String(url);
    if (u === 'mock:connect-ui.json') return json(200, { port: 8765, token: 'mock' });
    if (/^http:\/\/127\.0\.0\.1:/.test(u)) return helperAnswer(u, init);
    if (!/amazonaws\.com/.test(u)) return realFetch(url, init);
    // ?slow=ms: each AWS call takes this long, like a busy log group's FilterLogEvents
    await new Promise((r, no) => {
      const t = setTimeout(r, +q.get('slow') || 60);
      if (init.signal) init.signal.addEventListener('abort', () => { clearTimeout(t); no(new DOMException('Aborted', 'AbortError')); });
    });
    const auth = (init.headers && init.headers.authorization) || '';
    const keyId = (/Credential=([^/]+)/.exec(auth) || [])[1] || '';
    if (/sts\./.test(u)) {
      if (keyId.startsWith('AKIABAD')) return json(403, { Error: { Code: 'InvalidClientTokenId', Message: 'The security token included in the request is invalid.' } });
      return json(200, { GetCallerIdentityResponse: { GetCallerIdentityResult: { Account: '412654396288', Arn: 'arn:aws:iam::412654396288:user/instructwin-qa-log-reader', UserId: 'AIDA' } } });
    }
    const target = (init.headers['x-amz-target'] || '').split('.').pop();
    const p = JSON.parse(init.body || '{}');
    if (target === 'DescribeLogGroups') return json(200, { logGroups: GROUPS.map(n => ({ logGroupName: n })) });
    if (target === 'FilterLogEvents') {
      if (DENIED.has(p.logGroupName)) return json(400, { __type: 'AccessDeniedException', message: 'User is not authorized to perform: logs:FilterLogEvents' });
      const to = Math.min(p.endTime ?? Infinity, Date.now());
      // ?quiet: a log group with nothing logged (the empty state)
      const all = q.has('quiet') ? [] : eventsFor(p.logGroupName, p.startTime || 0, to).sort((a, b) => a.timestamp - b.timestamp);
      const at = p.nextToken ? +p.nextToken : 0;
      const lim = Math.min(p.limit || 10000, 2000);
      const page = all.slice(at, at + lim);
      seed++;
      return json(200, { events: page, ...(at + lim < all.length ? { nextToken: String(at + lim) } : {}) });
    }
    return json(400, { __type: 'UnknownOperationException', message: target });
  };
})();
