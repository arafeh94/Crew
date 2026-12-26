// One profile's log stream: loads a time range (newest first, up to a cap), then follows it live by polling
// CloudWatch. Turns raw events into rows with the profile's viewer kind, joins multi-line entries, pairs access lines
// with their requests, and keeps the rows newest first. Loaded by index.html (window.ConnectSource) and by the node
// tests (module.exports); it gets AWS through `call`, so the tests give it a fake one.
(function (root, make) {
  if (typeof module === 'object' && module.exports) module.exports = make(require('./logs.js'));
  else root.ConnectSource = make(root.ConnectLogs);
})(typeof self !== 'undefined' ? self : this, function (Logs) {
  /**
   * Runs AWS calls one at a time with a gap between them. CloudWatch allows about 5 FilterLogEvents calls a second
   * for the whole account, shared by everyone using it, so one widget keeps well under that.
   */
  function Queue(gapMs = 350, now = () => Date.now(), sleep = ms => new Promise(r => setTimeout(r, ms))) {
    let chain = Promise.resolve();
    let last = -Infinity;
    return {
      run(fn) {
        const p = chain.then(async () => {
          const wait = last + gapMs - now();
          if (wait > 0) await sleep(wait);
          last = now();
          return fn();
        });
        chain = p.catch(() => {});
        return p;
      },
    };
  }

  /** Index where an event with time ts goes in a newest-first list (after equal times). */
  function slot(list, ts) {
    let lo = 0, hi = list.length;
    while (lo < hi) {
      const mid = (lo + hi) >> 1;
      if (list[mid].ts >= ts) lo = mid + 1; else hi = mid;
    }
    return lo;
  }

  /**
   * opts: {group, kind, call(action, payload, {signal}) → Promise, onChange(change), onState(state), now?, sleep?,
   * caps?, every?}. A range shows its rows as they come, window by window (newest first), at most every `every` ms;
   * starting again or stopping cancels the AWS call under way (signal).
   * change: {reset?, added: [ev], changed: [ev], removed: [id]} · state: {state, message?, loaded?}
   * state: loading | live | idle | reconnecting | error
   */
  function Source(opts) {
    const { group, kind, call } = opts;
    const now = opts.now || (() => Date.now());
    const caps = { live: 5000, range: 10000, ...(opts.caps || {}) };
    const every = opts.every == null ? 700 : opts.every;
    let abort = null;      // cancels the AWS call of the current start
    let parsed = new Map(); // eventId → parsed row, so showing a range again as it grows doesn't parse it again
    const onChange = opts.onChange || (() => {});
    const onState = opts.onState || (() => {});
    let timer = null, wake = null;
    const sleep = opts.sleep || (ms => new Promise(r => { wake = r; timer = setTimeout(r, ms); }));

    const self = {
      events: [],          // newest first
      byId: new Map(),
      state: 'idle',
      truncated: false,    // the range had more events than the cap
      range: null,         // {from, to, live}
      hidden: false,
    };
    let gen = 0;
    let lastByStream = new Map();
    let pairer = null;
    let held = [];         // access lines waiting for their request

    function setState(state, extra = {}) {
      self.state = state;
      onState({ state, ...extra });
    }

    function reset() {
      self.events = [];
      self.byId = new Map();
      self.truncated = false;
      lastByStream = new Map();
      pairer = kind.id === 'backend' && Logs.Pairer ? Logs.Pairer() : null;
      held = [];
    }

    const sig = () => (abort ? { signal: abort.signal } : undefined);
    function parse(raw) {
      if (raw.eventId != null && parsed.has(raw.eventId)) return parsed.get(raw.eventId);
      let ev;
      try { ev = kind.parse(raw); } catch { ev = null; }
      if (raw.eventId != null) parsed.set(raw.eventId, ev);
      return ev;
    }
    const same = (a, b) => a === b || (a.ts === b.ts && a.text === b.text && a.accessLine === b.accessLine);

    /**
     * Shows the rows of every raw event so far (oldest first): builds them again from scratch (a window can join or
     * pair with the one before it) and tells the screen only what changed. A row that didn't change keeps its object.
     */
    function show(raws, final, cap) {
      const before = self.byId, truncated = self.truncated;
      reset();
      self.truncated = truncated;
      const scratch = { added: [], changed: [], removed: [] };
      ingest(raws, scratch, final);
      trim(scratch, cap);
      const out = { added: [], changed: [], removed: [] };
      self.events = self.events.map(ev => {
        const old = before.get(ev.id);
        if (old && same(old, ev)) return old;
        (old ? out.changed : out.added).push(ev);
        return ev;
      });
      self.byId = new Map(self.events.map(ev => [ev.id, ev]));
      for (const id of before.keys()) if (!self.byId.has(id)) out.removed.push(id);
      if (out.added.length || out.changed.length || out.removed.length) onChange(out);
    }

    function insert(ev, out) {
      const i = slot(self.events, ev.ts);
      self.events.splice(i, 0, ev);
      self.byId.set(ev.id, ev);
      out.added.push(ev);
    }

    function replace(ev, out) {
      const old = self.byId.get(ev.id);
      if (!old) return;
      const i = self.events.indexOf(old);
      if (i >= 0) self.events[i] = ev;
      self.byId.set(ev.id, ev);
      if (!out.added.includes(old)) out.changed.push(ev); else out.added[out.added.indexOf(old)] = ev;
    }

    function drop(id, out) {
      const ev = self.byId.get(id);
      if (!ev) return;
      self.byId.delete(id);
      const i = self.events.indexOf(ev);
      if (i >= 0) self.events.splice(i, 1);
      const a = out.added.indexOf(ev);
      if (a >= 0) out.added.splice(a, 1); else out.removed.push(id);
    }

    /** Raw events (oldest first) → rows. `final`: show access lines still unpaired. */
    function ingest(raws, out, final) {
      for (const raw of raws) {
        const stream = raw.logStreamName || '';
        const prev = lastByStream.get(stream);
        if (prev && kind.continues && kind.append && self.byId.has(prev.id) && kind.continues(prev, raw)) {
          const joined = kind.append(prev, raw);
          lastByStream.set(stream, joined);
          replace(joined, out);
          continue;
        }
        const ev = parse(raw);
        if (!ev) continue;
        lastByStream.set(stream, ev);
        if (pairer && ev.fields && ev.fields.method && ev.fields.status != null) {
          const done = pairer.add(ev);
          if (done) {
            const [req, acc] = done.pair;
            const withAccess = { ...req, accessLine: acc.text };
            held = held.filter(h => h !== acc);
            if (self.byId.has(acc.id)) drop(acc.id, out);
            if (ev === req) insert(withAccess, out); else replace(withAccess, out);
            continue;
          }
          if (ev.access) { held.push(ev); continue; }
        }
        insert(ev, out);
      }
      // An access line with no request after 10 s (or at the end of a range) is a row of its own.
      const newest = self.events.length ? self.events[0].ts : 0;
      const keep = [];
      for (const h of held) { if (final || h.ts < newest - 10000) insert(h, out); else keep.push(h); }
      held = keep;
      if (pairer) pairer.prune(newest - 60000);
    }

    function trim(out, cap) {
      while (self.events.length > cap) {
        const ev = self.events[self.events.length - 1];
        drop(ev.id, out);
        self.truncated = true;
      }
    }

    /** A range's FilterLogEvents call, tried again (3 times, waiting longer each time) when AWS is slow, busy or unreachable. */
    async function retrying(payload, my) {
      for (let attempt = 0; ; attempt++) {
        try { return await call('FilterLogEvents', payload, sig()); }
        catch (e) {
          if (my !== gen || attempt >= 3 || !/Timeout|NetworkError|Throttling|TooManyRequests|LimitExceeded/.test(e.type || '')) throw e;
          await sleep(1000 * 2 ** attempt);
          if (my !== gen) throw e;
        }
      }
    }

    /**
     * Every raw event from..to, newest windows first, stopping at `cap` events. onWindow(got) after each page that
     * brought events, with everything so far: a busy log group pages for a long time, and its first rows show at once.
     * The first window is short (10 s), so a busy group rarely has to fetch it again smaller.
     */
    async function fetchRange(from, to, cap, my, onWindow) {
      const got = [];
      let cut = false; // the source itself had more than it could give (OCI)
      // A short range (15 minutes or less) is one call; a longer one starts with its newest 10 seconds, so rows show
      // at once, and the windows grow from there.
      let end = to, size = to - from <= 15 * 60e3 ? to - from : 10000;
      while (end > from && got.length < cap) {
        const start = Math.max(from, end - size);
        const window = [];
        let token, over = false;
        do {
          const r = await retrying({ logGroupName: group, startTime: Math.floor(start), endTime: Math.floor(end) - 1, limit: 10000, ...(token ? { nextToken: token } : {}) }, my);
          if (my !== gen) return null;
          for (const e of r.events || []) window.push(e);
          if (r.truncated) cut = true;
          token = r.nextToken;
          if (got.length + window.length > cap && end - start > 5000) { over = true; break; }
          if (token && onWindow && (r.events || []).length) onWindow(got.concat(window));
        } while (token);
        if (over) { size = Math.max(5000, (end - start) / 4); continue; } // too busy: a smaller window
        got.push(...window);
        onState({ state: 'loading', loaded: got.length });
        if (onWindow && window.length) onWindow(got);
        // Size the next window for what's left: quiet logs reach back faster.
        const rate = window.length / Math.max(1, end - start);
        size = rate > 0 ? Math.min(Math.max(5000, (cap - got.length) / rate / 2), 6 * 3600e3) : Math.min(size * 4, 6 * 3600e3);
        end = start;
      }
      if (got.length > cap) got.splice(0, got.length - cap);
      self.truncated = cut || (end > from && got.length >= cap);
      return got;
    }

    async function follow(my, cursor) {
      let delay = 0, backoff = 0, token = null, tokenFrom = 0;
      for (;;) {
        await sleep(delay);
        if (my !== gen) return;
        try {
          const from = token ? tokenFrom : cursor.from();
          const raws = [];
          let pages = 0;
          do {
            const r = await call('FilterLogEvents', { logGroupName: group, startTime: Math.floor(from), limit: 10000, ...(token ? { nextToken: token } : {}) }, sig());
            if (my !== gen) return;
            raws.push(...(r.events || []));
            token = r.nextToken || null;
            tokenFrom = from;
          } while (token && ++pages < 5);
          const fresh = cursor.take(raws);
          const out = { added: [], changed: [], removed: [] };
          ingest(fresh.map(e => e), out, false);
          trim(out, caps.live);
          if (out.added.length || out.changed.length || out.removed.length) onChange(out);
          if (self.state !== 'live') setState('live');
          backoff = 0;
          delay = token ? 500 : self.hidden ? 15000 : 3000;
        } catch (e) {
          if (my !== gen) return;
          if (Logs.fatal(e)) { setState('error', { message: Logs.explain(e, group), fatal: true }); return; }
          if (e.giveUp) { setState('error', { message: Logs.explain(e, group), fatal: false }); return; }
          const busy = /Throttling|TooManyRequests|LimitExceeded/.test(e.type || '');
          backoff = Math.min(60000, backoff ? backoff * 2 : 3000);
          delay = backoff;
          setState(busy ? 'live' : 'reconnecting', { message: Logs.explain(e, group) });
        }
      }
    }

    /** Loads from..to (newest first); with live, keeps following new lines until stop(). */
    self.start = async function ({ from, to, live }) {
      const my = ++gen;
      if (abort) abort.abort();
      abort = typeof AbortController === 'function' ? new AbortController() : null;
      self.range = { from, to, live };
      parsed = new Map();
      reset();
      onChange({ reset: true, added: [], changed: [], removed: [] });
      setState('loading', { loaded: 0 });
      const cap = live ? caps.live : caps.range;
      const sorted = got => got.slice().sort((a, b) => a.timestamp - b.timestamp);
      // The newest rows show after the first window; later windows add older ones, at most every `every` ms.
      let shownAt = -Infinity;
      const onWindow = got => {
        if (my !== gen || now() - shownAt < every) return;
        shownAt = now();
        show(sorted(got), !live, cap);
      };
      let raws;
      try {
        raws = await fetchRange(from, to, cap, my, onWindow);
      } catch (e) {
        if (my !== gen) return;
        setState('error', { message: Logs.explain(e, group), fatal: Logs.fatal(e) });
        return;
      }
      if (my !== gen || !raws) return;
      raws = sorted(raws);
      show(raws, !live, cap);
      if (!live) { setState('idle'); return; }
      const cursor = Logs.Cursor(raws.length ? raws[raws.length - 1].timestamp : to);
      cursor.take(raws.slice(-2000));
      setState('live');
      follow(my, cursor);
    };

    /** Stops loading and following. */
    self.stop = function () {
      gen++;
      if (abort) { abort.abort(); abort = null; }
      if (timer) clearTimeout(timer);
      if (wake) wake();
      if (self.state === 'live' || self.state === 'loading' || self.state === 'reconnecting') setState('idle');
    };

    /** Polls slower while the widget is hidden; a poll runs right away when it's shown again. */
    self.setHidden = function (hidden) {
      self.hidden = hidden;
      if (!hidden && wake) { clearTimeout(timer); wake(); }
    };

    reset();
    return self;
  }

  return { Queue, Source, slot };
});
