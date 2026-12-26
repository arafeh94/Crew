// OCI logs, for profiles whose logs come from Oracle Cloud. The page can't reach them itself (the pods sit behind a
// tunnel), so it asks connect's helper on this PC (connect-ui.py, 127.0.0.1): the helper runs `connect.sh s3` with the
// OCI login already on the machine and hands back its lines. No OCI key is ever asked for or stored here.
// Client.call answers the FilterLogEvents calls source.js makes for CloudWatch, so everything after it is the same for
// both clouds. Loaded by index.html (window.ConnectOci) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === 'object' && module.exports) module.exports = make();
  else root.ConnectOci = make();
})(typeof self !== 'undefined' ? self : this, function () {
  /** The services an OCI profile can read: connect's code, and the viewer its lines open in. */
  const SERVICES = [
    { code: 's3', kind: 'backend', label: 'Backend', description: 'API requests and app logs' },
    { code: 's31', kind: 'celery', label: 'Celery', description: 'Background tasks' },
  ];
  const STATE_FILE = 'connect-ui.json';
  const LIVE_MAX = 10800;          // seconds: connect streams the pods up to this far back, else it reads OCI Logging
  const DAYS_MAX = 14;
  const KEEP = 20000;              // lines kept per service
  const LINE = /^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.\d+)?Z {2}(\S+) {2}(.*)$/;

  /** An error already in the user's words. giveUp: following stops instead of trying again. */
  function OciError(message, { type = 'ConnectError', giveUp = false } = {}) {
    const e = new Error(message);
    e.type = type;
    e.plain = true;
    e.giveUp = giveUp;
    return e;
  }

  const hash = s => { let h = 2166136261; for (let i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = Math.imul(h, 16777619); } return (h >>> 0).toString(36); };

  /** How far back to ask connect for, as its --since. A bit more than the range: opening the tunnel takes a minute. */
  function sinceFor(from, now) {
    const s = Math.max(1, Math.ceil((now - from) / 1000));
    if (s > DAYS_MAX * 86400 + 60) return null;
    if (s <= LIVE_MAX + 60) return Math.min(LIVE_MAX, s + 120) + 's';
    return Math.min(DAYS_MAX * 1440, Math.ceil(s / 60) + 2) + 'm';
  }

  /**
   * connect's helper. readState() → {port, token} from the file it writes while it runs, or null when there is none.
   */
  function Helper({ readState, fetch: f = (...a) => globalThis.fetch(...a), timeoutMs = 30000 }) {
    async function api(path, body) {
      const st = await readState();
      if (!st || !st.token) throw OciError("Connect isn't running. Start it, then retry.", { type: 'HelperDown' });
      const base = `http://127.0.0.1:${Number(st.port) || 8765}`;
      const ctl = new AbortController();
      const timer = setTimeout(() => ctl.abort(), timeoutMs);
      let res, json;
      try {
        res = await f(base + path, {
          method: body ? 'POST' : 'GET', cache: 'no-store', signal: ctl.signal,
          headers: { 'X-Connect-Token': st.token, ...(body ? { 'Content-Type': 'application/json' } : {}) },
          ...(body ? { body: JSON.stringify(body) } : {}),
        });
        json = await res.json().catch(() => ({}));
      } catch {
        // The browser says the same for "nobody there" and "answers, but not to this page".
        let there = false;
        try { await f(base + '/__probe', { mode: 'no-cors', cache: 'no-store' }); there = true; } catch { /* nobody */ }
        if (there) throw OciError("Connect is running but doesn't allow this widget.", { type: 'HelperBlocked' });
        throw OciError("Connect isn't running. Start it, then retry.", { type: 'HelperDown' });
      } finally { clearTimeout(timer); }
      if (res.status === 403) throw OciError("Connect didn't accept its token. Restart it, then retry.", { type: 'HelperDown' });
      if (!res.ok) throw OciError(json.error ? `Connect said: ${json.error}` : 'Connect answered with an error.');
      return json;
    }
    return {
      catalog: () => api('/api/catalog'),
      start: body => api('/api/start', body),
      poll: cursors => api('/api/poll', { cursors }),
      stop: id => api('/api/stop', { id }),
      remove: id => api('/api/remove', { id }),
      /** Rejects unless the helper is up, allows this page and knows the OCI services. */
      async check() {
        const cat = await api('/api/catalog');
        const codes = new Set((cat.services || []).map(s => s.code));
        if (!SERVICES.every(s => codes.has(s.code))) throw OciError('This version of connect has no OCI logs. Update it, then retry.');
      },
    };
  }

  /**
   * One service's lines. opts: {code, helper, follow() → whether the view is live, from() → where its
   * whole range starts (source.js asks for it in pieces), onMode(mode), memory?, now?, sleep?,
   * idleMs?}. memory {get, set}: keeps which tail is this widget's, so one left behind by a restart is closed, not
   * taken for someone else's.
   * mode: opening | live | reconnecting | behind (OCI Logging, because the range is long) | fallback (OCI Logging,
   * because the pods can't be reached) | null
   */
  function Client(opts) {
    const { code, helper } = opts;
    const now = opts.now || (() => Date.now());
    const sleep = opts.sleep || (ms => new Promise(r => setTimeout(r, ms)));
    const follow = opts.follow || (() => false);
    const idleMs = opts.idleMs == null ? 5 * 60e3 : opts.idleMs;
    const onMode = opts.onMode || (() => {});
    const memory = opts.memory || { get: async () => null, set: async () => {} };
    const tag = x => `${x.id}@${x.started}`;

    let run = null;            // {id, from, until, follow, cursor, ready, status, tail, capped}
    let lines = [];            // in the order they came
    let byId = new Set();
    let perSecond = new Map(); // second → lines so far, which keeps their order inside it
    let mode = null, floor = Infinity, mark = -1, newest = 0, failures = 0;
    let lock = Promise.resolve(), idle = null, gen = 0;

    function setMode(m) { if (m !== mode) { mode = m; onMode(m); } }
    const locked = fn => { const p = lock.then(fn); lock = p.catch(() => {}); return p; };

    function clear() { lines = []; byId = new Set(); perSecond = new Map(); mark = -1; newest = 0; floor = Infinity; }

    function addLine(text, seen) {
      const m = LINE.exec(text);
      if (!m) return false;
      // The same line can come again when a stopped tail starts over: its id is its time, pod, text and which of the
      // identical ones it is.
      const key = `${m[1]}|${m[2]}|${hash(m[3])}`;
      const nth = (seen.get(key) || 0) + 1;
      seen.set(key, nth);
      const id = `${key}|${nth}`;
      if (byId.has(id)) return true;
      byId.add(id);
      const sec = Date.parse(m[1] + 'Z');
      const k = perSecond.get(sec) || 0;
      perSecond.set(sec, k + 1);
      // connect prints whole seconds: steps under a millisecond keep the order without showing a made-up time.
      const ts = sec + Math.min(k, 1023) / 1024;
      lines.push({ eventId: id, timestamp: ts, message: m[3], logStreamName: m[2] });
      if (ts > newest) newest = ts;
      return true;
    }

    /** connect's own notes: what it is doing now. */
    function note(text) {
      if (/straight from Kubernetes/.test(text)) setMode('opening');
      else if (/── live:/.test(text)) { run.ready = true; setMode('live'); }
      else if (/more than 3 h back/.test(text)) setMode('behind');
      else if (/Using OCI Logging instead/.test(text)) setMode('fallback');
      else if (/── following:/.test(text)) run.ready = true;
      else if (/tunnel dropped|session ended|API not answering|login refused/.test(text) && mode === 'live') setMode('reconnecting');
      else if (/API back after|login accepted again/.test(text) && mode === 'reconnecting') setMode('live');
      else if (/showing the newest/i.test(text)) run.capped = true;
      if (text.trim()) { run.tail.push(text.trim()); if (run.tail.length > 20) run.tail.shift(); }
    }

    const alive = () => !!run && (run.status === 'starting' || run.status === 'running');

    /** Reads what the helper has since the last look. */
    async function pull() {
      const r = run;
      if (!r || r.until != null) return;
      const res = await helper.poll({ ...r.others, [r.id]: r.cursor });
      if (r !== run) return;
      const mine = (res.runs || []).find(x => x.id === r.id);
      r.others = {};
      for (const x of res.runs || []) if (x.id !== r.id) r.others[x.id] = 1e12; // other services' lines aren't needed
      if (!mine) { r.status = 'gone'; r.until = now(); return; }
      if (!r.known) { r.known = true; await memory.set(tag(mine)); }
      if (mine.from > r.cursor) r.capped = true; // the helper dropped lines before they were read
      let got = 0;
      for (const text of mine.lines || []) if (addLine(text, r.seen)) got++; else note(text);
      if (got && mode === 'reconnecting') setMode('live');
      if (got && r.ready) failures = 0;
      r.cursor = mine.next;
      r.status = mine.status;
      if (!alive()) { r.until = now(); r.rc = mine.rc; if (mine.status === 'exited') r.ready = true; }
      if (lines.length > KEEP) {
        const drop = lines.length - KEEP;
        for (const l of lines.splice(0, drop)) byId.delete(l.eventId);
        if (mark >= 0) mark = Math.max(0, mark - drop);
        r.capped = true;
      }
    }

    function failure() {
      const t = run.tail;
      const err = [...t].reverse().find(x => /^ERROR:/.test(x));
      return OciError(err ? err.replace(/^ERROR:\s*/, 'Connect said: ') : 'Connect stopped before the logs came.');
    }

    async function end() {
      const r = run;
      if (!r || r.until != null) return;
      r.until = now();
      r.status = 'stopped';
      await helper.stop(r.id).catch(() => {});
    }

    async function begin(from, following, my) {
      const since = sinceFor(from, now());
      if (!since) throw OciError(`OCI logs go back ${DAYS_MAX} days at most. Pick a shorter range.`);
      await end();
      // One tail per service: someone may be reading it in Connect's own page.
      const others = {}, own = await memory.get();
      for (const x of (await helper.poll({})).runs || []) {
        others[x.id] = 1e12;
        if (x.code !== code || (x.status !== 'starting' && x.status !== 'running')) continue;
        if (tag(x) === own) await helper.stop(x.id);
        else throw OciError('Connect is already showing these logs in another window. Stop them there, then retry.');
      }
      if (my !== gen) throw OciError('Stopped.', { type: 'AbortError' });
      setMode('opening');
      const { id } = await helper.start({ code, since, follow: following });
      run = { id, from, until: null, follow: following, cursor: 0, ready: false, status: 'starting', tail: [], capped: false, others, seen: new Map() };
      if (my !== gen) { await end(); throw OciError('Stopped.', { type: 'AbortError' }); }
    }

    /** Whether what's here already answers from..to. */
    const covers = (from, to) => !!run && run.from <= from && (alive() ? true : run.ready && to <= run.until);

    function touch() {
      if (idle) clearTimeout(idle);
      idle = setTimeout(() => { idle = null; locked(end); }, idleMs); // nobody is reading: close the tunnel
      if (idle.unref) idle.unref();
    }

    const stopped = signal => { if (signal && signal.aborted) throw OciError('Stopped.', { type: 'AbortError' }); };

    async function range(p, signal) {
      mark = -1;
      const my = gen;
      await locked(async () => {
        stopped(signal);
        // A run that only read a range can't go on to follow it.
        if (covers(p.startTime, p.endTime) && (!follow() || (run.follow && alive()))) return;
        clear();
        await begin(Math.min(p.startTime, (opts.from && opts.from()) || Infinity), follow(), my);
      });
      while (!run.ready) {
        await pull();
        if (run.ready) break;
        if (!alive()) { setMode(null); throw failure(); }
        await sleep(1000);
        stopped(signal);
        touch();
      }
      // connect can say it is live a moment before its last history lines are through: read until none come.
      for (let i = 0; i < 6 && !run.settled && alive(); i++) {
        const had = lines.length;
        await sleep(500);
        stopped(signal);
        await pull();
        if (lines.length === had) break;
      }
      run.settled = true;
      if (!run.follow && mode === 'opening') setMode(null);
      floor = Math.min(floor, p.startTime);
      const events = lines.filter(l => l.timestamp >= p.startTime && l.timestamp < p.endTime + 1).sort((a, b) => a.timestamp - b.timestamp);
      return { events, truncated: run.capped };
    }

    async function tail(p) {
      const my = gen;
      if (!alive()) {
        if (failures >= 3) { setMode(null); throw OciError(`${failure().message.replace(/\.?$/, '.')} It was tried 3 times.`, { giveUp: true }); }
        failures++;
        const from = Math.max(newest ? newest - 60e3 : p.startTime, now() - LIVE_MAX * 1000);
        await locked(() => begin(from, true, my));
      }
      await pull();
      if (!alive()) throw failure();
      // First look after the range: what came since. Then every line not handed over yet, however late: OCI Logging
      // makes lines readable minutes after they were written.
      const events = mark < 0 ? lines.filter(l => l.timestamp >= p.startTime) : lines.slice(mark).filter(l => l.timestamp >= floor);
      mark = lines.length;
      return { events: events.sort((a, b) => a.timestamp - b.timestamp) };
    }

    return {
      get mode() { return mode; },
      call(action, payload, { signal } = {}) {
        touch();
        return payload.endTime != null ? range(payload, signal) : tail(payload);
      },
      /** Stops the tail and closes its tunnel. */
      stop() {
        gen++;
        failures = 0;
        if (idle) { clearTimeout(idle); idle = null; }
        setMode(null);
        return locked(end);
      },
      /** Forgets what's here, so the next call opens a new tail (Retry). */
      async reset() { await this.stop(); clear(); run = null; },
    };
  }

  return { SERVICES, STATE_FILE, Helper, Client, OciError, sinceFor };
});
