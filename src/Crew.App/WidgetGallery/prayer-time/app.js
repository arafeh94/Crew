'use strict';
/* Salaty (prayer times) — next prayer countdown, the day on the sun's path, month table, athkar and tasbih, settings and
   Windows reminders before and at each prayer. Times come from praytimes.js; the place from the internet. */
(() => {
  const crew = window.crew;
  if (!crew) return;
  const PT = window.PT, AK = window.ATHKAR;

  // ---------------------------------------------------------------- helpers
  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => [...r.querySelectorAll(s)];
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const pad = n => String(n).padStart(2, '0');
  const clamp = (v, a, b) => Math.max(a, Math.min(b, v));
  const MIN = 60000;
  const BELL = '<svg viewBox="0 0 20 20"><path d="M4 13.5V9a6 6 0 0 1 12 0v4.5l1.5 2h-15z"/><path d="M8 17.5h4"/></svg>';
  const BELL_OFF = '<svg viewBox="0 0 20 20"><path d="M4 13.5V9a6 6 0 0 1 12 0v4.5l1.5 2h-15z"/><path d="M8 17.5h4"/><path d="M2.5 2.5l15 15"/></svg>';
  const PRAYERS = PT.PRAYERS, NAMES = PT.NAMES;
  const SALAH = ['fajr', 'dhuhr', 'asr', 'maghrib', 'isha'];     // the five, without sunrise
  let toastT = null;
  const toast = msg => { const t = $('#toast'); t.textContent = msg; t.hidden = false; clearTimeout(toastT); toastT = setTimeout(() => { t.hidden = true; }, 2600); };

  // ---------------------------------------------------------------- state
  const onAll = () => Object.fromEntries(PRAYERS.map(k => [k, { before: k !== 'sunrise', at: k !== 'sunrise' }]));
  const DEF = {
    v: 1, loc: null, method: 'MWL', asr: 'standard', before: 10, alerts: onAll(), adjust: {}, athkarRemind: true,
    view: 'today', cal: 'greg',
    athkar: { cat: 'morning', idx: 0, mode: 'athkar' },
    tasbih: { phrase: 'subhan', target: 33, count: 0, round: 1, day: '', today: 0 },
  };
  let S = JSON.parse(JSON.stringify(DEF));
  let saveT = null;
  const save = () => { clearTimeout(saveT); saveT = setTimeout(() => { Promise.resolve(crew.storage.set('pt-state', S)).catch(() => {}); }, 400); };

  async function load() {
    let saved = null;
    try { saved = await crew.storage.get('pt-state'); } catch { /* first run */ }
    if (saved && typeof saved === 'object') {
      S = Object.assign(JSON.parse(JSON.stringify(DEF)), saved);
      S.alerts = Object.assign(onAll(), saved.alerts || {});
      S.athkar = Object.assign({}, DEF.athkar, saved.athkar || {});
      S.tasbih = Object.assign({}, DEF.tasbih, saved.tasbih || {});
      S.adjust = Object.assign({}, saved.adjust || {});
    }
  }

  // ---------------------------------------------------------------- time at the place
  const tz = () => (S.loc && S.loc.tz) || Intl.DateTimeFormat().resolvedOptions().timeZone;
  const fmts = new Map();
  const fmt = (opts) => { const k = tz() + JSON.stringify(opts); let f = fmts.get(k); if (!f) { f = new Intl.DateTimeFormat('en-US', Object.assign({ timeZone: tz() }, opts)); fmts.set(k, f); } return f; };
  const clock = ms => fmt({ hour: 'numeric', minute: '2-digit' }).format(new Date(ms));
  const clockParts = ms => { const s = clock(ms); const m = s.match(/^(.*?)\s*([AP]M)$/i); return m ? [m[1], m[2]] : [s, '']; };
  const short = ms => clockParts(ms)[0];
  const longDate = date => new Intl.DateTimeFormat('en-GB', { timeZone: 'UTC', weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' }).format(Date.UTC(date.y, date.m - 1, date.d));
  const hijriText = date => { const h = PT.hijri(date); return `${h.d} ${h.month} ${h.y} AH`; };
  const inText = ms => { const m = Math.max(0, Math.round(ms / MIN)); const h = Math.floor(m / 60); return h ? `${h}h ${pad(m % 60)}m` : `${m}m`; };

  const dayCache = new Map();
  const opts = () => ({ method: S.method, asr: S.asr, adjust: S.adjust });
  const optKey = () => JSON.stringify([S.loc && S.loc.lat, S.loc && S.loc.lng, S.method, S.asr, S.adjust]);
  function day(date) {
    const k = PT.key(date) + optKey();
    let d = dayCache.get(k);
    if (!d) {
      const o = Object.assign(opts(), { ramadan: PT.hijri(date).m === 9 });
      d = { date, t: PT.dayTimes(date, S.loc.lat, S.loc.lng, o) };
      if (dayCache.size > 400) dayCache.clear();
      dayCache.set(k, d);
    }
    return d;
  }

  /** Where now sits between prayers: today's, tomorrow's and the previous and next of the five. */
  function where(now) {
    const today = PT.ymd(now, tz());
    const Y = day(PT.addDays(today, -1)), T = day(today), N = day(PT.addDays(today, 1));
    const seq = [{ k: 'isha', at: Y.t.isha, d: Y }]
      .concat(SALAH.map(k => ({ k, at: T.t[k], d: T })))
      .concat([{ k: 'fajr', at: N.t.fajr, d: N }]);
    let i = seq.findIndex(e => e.at > now);
    if (i < 1) i = seq.length - 1;
    return { today, T, N, prev: seq[i - 1], next: seq[i] };
  }

  // ---------------------------------------------------------------- location
  async function getJson(url, ms = 7000) {
    const c = new AbortController(); const tm = setTimeout(() => c.abort(), ms);
    try { const r = await fetch(url, { signal: c.signal }); if (!r.ok) throw new Error('HTTP ' + r.status); return await r.json(); }
    finally { clearTimeout(tm); }
  }
  const IP_LOOKUPS = [
    async () => { const j = await getJson('https://ipapi.co/json/'); return { name: j.city, country: j.country_name, lat: +j.latitude, lng: +j.longitude, tz: j.timezone }; },
    async () => { const j = await getJson('https://ipwho.is/'); if (j.success === false) throw new Error(j.message); return { name: j.city, country: j.country, lat: +j.latitude, lng: +j.longitude, tz: j.timezone && j.timezone.id }; },
    async () => { const j = await getJson('https://get.geojs.io/v1/ip/geo.json'); return { name: j.city, country: j.country, lat: +j.latitude, lng: +j.longitude, tz: j.timezone }; },
  ];
  const validLoc = l => l && isFinite(l.lat) && isFinite(l.lng) && Math.abs(l.lat) <= 90 && Math.abs(l.lng) <= 180 && !(l.lat === 0 && l.lng === 0);
  const validTz = z => { try { new Intl.DateTimeFormat('en', { timeZone: z }); return true; } catch { return false; } };

  let detecting = false;
  async function detect(manual) {
    if (detecting) return;
    detecting = true; $('#locDetect').disabled = true; renderNoPlace();
    let found = null;
    for (const look of IP_LOOKUPS) {
      try { const l = await look(); if (validLoc(l)) { found = l; break; } } catch { /* next service */ }
    }
    detecting = false; $('#locDetect').disabled = false;
    if (found) {
      if (!validTz(found.tz)) found.tz = Intl.DateTimeFormat().resolvedOptions().timeZone;
      found.name = found.name || 'Your location';
      setLoc(Object.assign(found, { auto: true }));
      if (manual) toast(`Found ${found.name}`);
    } else {
      if (manual) toast("Couldn't find your location. Search for your city instead.");
      renderNoPlace(true);
    }
  }

  function setLoc(l) {
    S.loc = { name: l.name, country: l.country || '', lat: +l.lat, lng: +l.lng, tz: l.tz, auto: !!l.auto, at: Date.now() };
    fmts.clear(); dayCache.clear(); save();
    changed();
  }

  let searchT = null, searchN = 0;
  function searchCity(q) {
    clearTimeout(searchT);
    const box = $('#locRes');
    if (q.trim().length < 2) { box.innerHTML = ''; return; }
    searchT = setTimeout(async () => {
      const n = ++searchN;
      box.innerHTML = '<div class="muted">Searching…</div>';
      try {
        const j = await getJson('https://geocoding-api.open-meteo.com/v1/search?count=8&language=en&format=json&name=' + encodeURIComponent(q.trim()));
        if (n !== searchN) return;
        const rs = (j.results || []).filter(r => validTz(r.timezone));
        box.innerHTML = rs.length ? rs.map((r, i) => `<button data-i="${i}">${esc(r.name)}<small>${esc([r.admin1, r.country].filter(Boolean).join(', '))}</small></button>`).join('')
          : '<div class="muted">No city by that name</div>';
        $$('button', box).forEach(b => b.onclick = () => {
          const r = rs[+b.dataset.i];
          setLoc({ name: r.name, country: r.country, lat: r.latitude, lng: r.longitude, tz: r.timezone, auto: false });
          $('#locSearch').hidden = true; $('#locQ').value = ''; box.innerHTML = '';
        });
      } catch { if (n === searchN) box.innerHTML = '<div class="muted">Search needs the internet; try again</div>'; }
    }, 300);
  }

  // ---------------------------------------------------------------- header + views
  function showView(v) {
    S.view = v; save();
    $$('.tabs button').forEach(b => b.classList.toggle('on', b.dataset.view === v));
    $$('.view').forEach(s => { s.hidden = s.id !== 'v-' + v; });
    if (v === 'month') scrollToday();
  }
  function renderPlace() {
    const m = PT.method(S.method);
    $('#placeText').textContent = S.loc ? `${S.loc.name}${S.loc.country ? ', ' + S.loc.country : ''}  ·  ${m.name}` : m.name;
  }

  // ---------------------------------------------------------------- today
  function renderNoPlace(failed) {
    const has = !!S.loc;
    $('#todayBody').hidden = !has;
    const box = $('#noPlace');
    box.hidden = has;
    if (has) return;
    box.innerHTML = detecting || !failed
      ? '<p>Finding where you are for the prayer times…</p>'
      : `<p>Couldn't find your location from the internet. Pick your city to see the prayer times.</p><button class="btn" id="npSet">Set location</button>`;
    const b = $('#npSet', box);
    if (b) b.onclick = () => { showView('settings'); openSearch(); };
  }

  function buildTiles() {
    $('#tiles').innerHTML = PRAYERS.map(k => `
      <div class="tile" data-k="${k}">
        <div class="tn">${NAMES[k]}</div>
        <div class="tt"><b></b><span></span></div>
        <div class="ts"></div>
        <div class="bar sm tbar" hidden><div class="fill"></div></div>
        <button class="bell" aria-label="Alerts for ${NAMES[k]}"></button>
      </div>`).join('');
    $$('#tiles .tile').forEach(el => {
      const k = el.dataset.k;
      $('.bell', el).onclick = () => {
        const a = S.alerts[k]; const on = !(a.before || a.at);
        S.alerts[k] = { before: on, at: on };
        save(); renderAlerts(); renderBells(); syncReminders();
        toast(on ? `${NAMES[k]} alerts on` : `${NAMES[k]} alerts off`);
      };
    });
    renderBells();
  }
  function renderBells() {
    $$('#tiles .tile').forEach(el => {
      const a = S.alerts[el.dataset.k]; const on = a.before || a.at;
      const b = $('.bell', el); b.classList.toggle('on', on); b.innerHTML = on ? BELL : BELL_OFF;
    });
  }

  let sunKey = '';
  function renderSun(T, now) {
    const t = T.t;
    const svg = $('#sun');
    const ax0 = 30, ax1 = 730, base = 200, AH = 165;
    const t0 = t.fajr - 20 * MIN, t1 = t.isha + 20 * MIN;
    const X = v => ax0 + (v - t0) / (t1 - t0) * (ax1 - ax0);
    const Y = v => (v <= t.sunrise || v >= t.maghrib) ? base : base - AH * Math.sin(Math.PI * (v - t.sunrise) / (t.maghrib - t.sunrise));
    const path = (a, b) => { const pts = []; for (let v = a; v <= b; v += 4 * MIN) pts.push(`${X(v).toFixed(1)} ${Y(v).toFixed(1)}`); pts.push(`${X(b).toFixed(1)} ${Y(b).toFixed(1)}`); return 'M' + pts.join(' L'); };
    const k = PT.key(T.date) + optKey();
    if (sunKey !== k) {
      sunKey = k;
      let h = `<line x1="${ax0}" y1="${base}" x2="${ax1}" y2="${base}" stroke="var(--crew-border)" stroke-width="1.5"/>`;
      h += `<path d="${path(t.sunrise, t.maghrib)}" fill="none" stroke="var(--crew-card2)" stroke-width="3" stroke-linecap="round"/>`;
      h += `<path id="sunDone" fill="none" stroke="var(--crew-accent)" stroke-width="3" stroke-linecap="round"/>`;
      h += `<line id="nightDone" y1="${base}" y2="${base}" stroke="var(--crew-accent)" stroke-width="3" stroke-linecap="round"/>`;
      for (const p of PRAYERS) {
        const x = X(t[p]), y = Y(t[p]);
        h += `<g data-p="${p}">`;
        if (y < base - 14) h += `<line class="drop" x1="${x}" y1="${y + 12}" x2="${x}" y2="${base}" stroke-width="1.2" stroke-dasharray="3 4" opacity=".7"/>`;
        h += `<line x1="${x}" y1="${base + 9}" x2="${x}" y2="${base + 15}" stroke="var(--crew-border)" stroke-width="1.5"/>`;
        h += `<circle class="mk" cx="${x}" cy="${y}" r="6" stroke-width="1.5"/>`;
        h += `<text class="nm" x="${x}" y="${base + 42}" text-anchor="middle" font-size="16"></text>`;
        h += `<text class="tm" x="${x}" y="${base + 64}" text-anchor="middle" font-size="14"></text></g>`;
      }
      h += `<circle id="nowGlow" r="22" fill="var(--crew-accent)" opacity=".2"/><circle id="nowDot" r="12" fill="var(--acc-text)"/>`;
      h += `<text id="nowTxt" text-anchor="middle" font-size="15" font-weight="600" fill="var(--crew-text1)"></text>`;
      svg.innerHTML = h;
    }
    // what changes through the day
    const w = where(now);
    const nextK = w.next.d === T ? w.next.k : null;
    for (const p of PRAYERS) {
      const g = $(`g[data-p="${p}"]`, svg); if (!g) continue;
      const past = t[p] <= now, nx = p === nextK;
      const mk = $('.mk', g);
      mk.setAttribute('r', nx ? 9 : 6);
      mk.setAttribute('fill', nx ? 'var(--crew-card)' : past ? 'var(--crew-accent)' : 'var(--crew-card2)');
      mk.setAttribute('stroke', nx ? 'var(--acc-text)' : past ? 'var(--crew-accent)' : 'var(--crew-text3)');
      mk.setAttribute('stroke-width', nx ? 3 : 1.5);
      const drop = $('.drop', g); if (drop) drop.setAttribute('stroke', nx ? 'var(--acc-text)' : 'var(--crew-text3)');
      const nm = $('.nm', g), tm = $('.tm', g);
      nm.textContent = NAMES[p]; tm.textContent = clock(t[p]);
      nm.setAttribute('fill', nx ? 'var(--acc-text)' : past ? 'var(--crew-text2)' : 'var(--crew-text1)');
      nm.setAttribute('font-weight', nx ? 700 : 500);
      tm.setAttribute('fill', nx ? 'var(--acc-text)' : 'var(--crew-text3)');
      tm.setAttribute('font-weight', nx ? 600 : 400);
    }
    const nowC = clamp(now, t0, t1);
    $('#sunDone', svg).setAttribute('d', now > t.sunrise ? path(t.sunrise, Math.min(now, t.maghrib)) : 'M0 0');
    const nd = $('#nightDone', svg);
    nd.setAttribute('x1', X(t0 + 20 * MIN)); nd.setAttribute('x2', X(clamp(now, t0 + 20 * MIN, t.sunrise)));
    nd.setAttribute('opacity', now > t.fajr ? 1 : 0);
    const nx = X(nowC), ny = Y(nowC);
    for (const id of ['#nowGlow', '#nowDot']) { const c = $(id, svg); c.setAttribute('cx', nx); c.setAttribute('cy', ny); }
    const nt = $('#nowTxt', svg);
    nt.setAttribute('x', clamp(nx, 60, 700)); nt.setAttribute('y', ny - 34);
    nt.textContent = 'Now ' + clock(now);
  }

  let lastMinute = -1, lastDayKey = '';
  function renderToday(now = Date.now()) {
    if (!S.loc) { renderNoPlace(); return; }
    renderNoPlace();
    const w = where(now);
    const dk = PT.key(w.today);
    if (dk !== lastDayKey) {
      lastDayKey = dk;
      $('#tGreg').textContent = longDate(w.today);
      $('#tHijri').textContent = hijriText(w.today);
      const n = w.N.t;
      $('#tmr').textContent = PRAYERS.map(k => `${NAMES[k]} ${short(n[k])}`).join('  ·  ');
      $('#tMethod').textContent = `${PT.method(S.method).name}  ·  Asr ${S.asr === 'hanafi' ? 'Hanafi' : 'standard'}`;
    }
    // next prayer + progress
    const nextTomorrow = w.next.d !== w.T;
    $('#nName').textContent = NAMES[w.next.k];
    $('#nTime').textContent = clock(w.next.at) + (nextTomorrow ? ' tomorrow' : '');
    $('#pFrom').textContent = `${NAMES[w.prev.k]} ${clock(w.prev.at)}`;
    $('#pTo').textContent = `${NAMES[w.next.k]} ${clock(w.next.at)}`;
    const frac = clamp((now - w.prev.at) / (w.next.at - w.prev.at), 0, 1);
    $('#pPct').textContent = Math.floor(frac * 100) + '%';
    $('#pFill').style.width = (frac * 100) + '%';
    $('#pKnob').style.left = (frac * 100) + '%';
    // tiles
    // the prayer whose time it is now; Fajr's ends at sunrise
    const curK = w.prev.d === w.T && !(w.prev.k === 'fajr' && now >= w.T.t.sunrise) ? w.prev.k : null;
    for (const el of $$('#tiles .tile')) {
      const k = el.dataset.k, at = w.T.t[k];
      const isNext = !nextTomorrow && w.next.k === k;
      const isNow = curK === k && k !== 'sunrise';
      const past = at <= now && !isNow;
      el.classList.toggle('next', isNext); el.classList.toggle('past', past);
      const [hm, ap] = clockParts(at);
      $('.tt b', el).textContent = hm; $('.tt span', el).textContent = ap;
      const ts = $('.ts', el);
      ts.className = 'ts' + (isNow ? ' now' : '');
      ts.textContent = isNow ? 'Now' : past ? 'Passed' : 'in ' + inText(at - now);
      const tb = $('.tbar', el); tb.hidden = !isNext;
      if (isNext) $('.fill', tb).style.width = (frac * 100) + '%';
    }
    renderSun(w.T, now);
  }

  function tick() {
    const now = Date.now();
    if (!S.loc) return;
    const w = where(now);
    const left = Math.max(0, w.next.at - now);
    const s = Math.floor(left / 1000);
    $('#cH').textContent = pad(Math.floor(s / 3600));
    $('#cM').textContent = pad(Math.floor(s / 60) % 60);
    $('#cS').textContent = pad(s % 60);
    const m = Math.floor(now / MIN);
    if (m !== lastMinute) {
      lastMinute = m;
      renderToday(now);
      if (PT.key(w.today) !== monthToday) renderMonth();
      if (m % 5 === 0) syncReminders();
    }
  }

  // ---------------------------------------------------------------- month
  let anchor = null, monthToday = '';
  function monthDays() {
    if (S.cal === 'hijri') {
      const h = PT.hijri(anchor);
      let a = anchor, b = anchor;
      while (PT.hijri(PT.addDays(a, -1)).m === h.m) a = PT.addDays(a, -1);
      while (PT.hijri(PT.addDays(b, 1)).m === h.m) b = PT.addDays(b, 1);
      const out = []; for (let d = a; PT.key(d) <= PT.key(b); d = PT.addDays(d, 1)) out.push(d);
      return out;
    }
    const n = new Date(Date.UTC(anchor.y, anchor.m, 0)).getUTCDate();
    return Array.from({ length: n }, (_, i) => ({ y: anchor.y, m: anchor.m, d: i + 1 }));
  }
  function renderMonth() {
    if (!S.loc) { $('#mRows').innerHTML = ''; return; }
    const today = PT.ymd(Date.now(), tz());
    monthToday = PT.key(today);
    if (!anchor) anchor = today;
    $$('#mCal button').forEach(b => b.classList.toggle('on', b.dataset.cal === S.cal));
    const days = monthDays();
    const first = days[0], last = days[days.length - 1];
    const gName = d => new Intl.DateTimeFormat('en-GB', { timeZone: 'UTC', month: 'long', year: 'numeric' }).format(Date.UTC(d.y, d.m - 1, 1));
    const hf = PT.hijri(first), hl = PT.hijri(last);
    if (S.cal === 'hijri') {
      $('#mTitle').textContent = `${hf.month} ${hf.y}`;
      $('#mSub').textContent = gName(first) === gName(last) ? gName(first) : `${gName(first).split(' ')[0]} – ${gName(last)}`;
    } else {
      $('#mTitle').textContent = gName(first);
      $('#mSub').textContent = hf.m === hl.m ? `${hf.month} ${hf.y}` : `${hf.month} – ${hl.month} ${hl.y}`;
    }
    const WD = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
    $('#mRows').innerHTML = days.map(d => {
      const t = day(d).t, h = PT.hijri(d), isT = PT.key(d) === monthToday, wd = PT.weekday(d);
      const cls = 'trow' + (isT ? ' today' : wd === 5 ? ' fri' : '');
      const first = S.cal === 'hijri' ? `${WD[wd]}  ${h.d}` : `${WD[wd]}  ${d.d}`;
      const second = S.cal === 'hijri' ? `${d.d} ${new Intl.DateTimeFormat('en-GB', { timeZone: 'UTC', month: 'short' }).format(Date.UTC(d.y, d.m - 1, d.d))}` : `${h.d} ${h.month}`;
      return `<div class="${cls}" data-k="${PT.key(d)}"><span>${first}${isT ? '<span class="tag">Today</span>' : ''}</span><span class="hj">${second}</span>${PRAYERS.map(k => `<span>${short(t[k])}</span>`).join('')}</div>`;
    }).join('');
  }
  function scrollToday() { const r = $('#mRows .today'); if (r) r.scrollIntoView({ block: 'center' }); }
  function stepMonth(dir) {
    const days = monthDays();
    if (S.cal === 'hijri') anchor = dir < 0 ? PT.addDays(days[0], -1) : PT.addDays(days[days.length - 1], 1);
    else { const x = new Date(Date.UTC(anchor.y, anchor.m - 1 + dir, 1)); anchor = { y: x.getUTCFullYear(), m: x.getUTCMonth() + 1, d: 1 }; }
    renderMonth(); $('#main').scrollTop = 0;
  }

  // ---------------------------------------------------------------- athkar + tasbih
  const cat = () => AK.CATEGORIES.find(c => c.id === S.athkar.cat) || AK.CATEGORIES[0];
  let athCount = 0;
  function buildAthkarList() {
    const items = AK.CATEGORIES.map(c => `<button class="ath-item" data-c="${c.id}"><b>${esc(c.name)}</b><small>${c.items.length} athkar</small></button>`).join('')
      + `<button class="ath-item" data-c="tasbih"><b>Tasbih</b><small>free count</small></button>`
      + `<div class="ath-sep"></div><div class="ath-rem"><span>Morning athkar reminder after Fajr</span><button class="toggle" id="athRem2" role="switch"></button></div>`;
    $('#athList').innerHTML = items;
    $$('#athList .ath-item').forEach(b => b.onclick = () => {
      if (b.dataset.c === 'tasbih') S.athkar.mode = 'tasbih';
      else { S.athkar.mode = 'athkar'; if (S.athkar.cat !== b.dataset.c) { S.athkar.cat = b.dataset.c; S.athkar.idx = 0; athCount = 0; } }
      save(); renderAthkar();
    });
    $('#athRem2').onclick = () => setAthkarRemind(!S.athkarRemind);
  }
  function setAthkarRemind(on) { S.athkarRemind = on; save(); renderRemToggles(); syncReminders(); }
  function renderRemToggles() {
    for (const id of ['#athRem', '#athRem2']) { const b = $(id); if (b) { b.classList.toggle('on', S.athkarRemind); b.setAttribute('aria-checked', S.athkarRemind); } }
  }
  function renderAthkar() {
    const tasbihMode = S.athkar.mode === 'tasbih';
    $$('#athList .ath-item').forEach(b => b.classList.toggle('on', tasbihMode ? b.dataset.c === 'tasbih' : b.dataset.c === S.athkar.cat));
    $('#athMain').hidden = tasbihMode;
    $('#tasbih').classList.toggle('big', tasbihMode);
    $('#tbHint').textContent = tasbihMode ? 'Space or click to count' : 'Click to count';
    const c = cat(), n = c.items.length;
    S.athkar.idx = clamp(S.athkar.idx, 0, n);
    $('#aTitle').textContent = c.title;
    const done = S.athkar.idx >= n;
    $('#aOf').textContent = done ? `All ${n} done` : `${S.athkar.idx + 1} of ${n}`;
    $('#aFill').style.width = ((done ? n : S.athkar.idx + 1) / n * 100) + '%';
    const it = done ? null : c.items[S.athkar.idx];
    $('#aAr').innerHTML = it ? it.ar.map(l => `<div>${esc(l)}</div>`).join('') : '<div>الْحَمْدُ لِلَّهِ</div>';
    $('#aEn').textContent = it ? it.en : `You finished the ${c.title.toLowerCase()}. May Allah accept them.`;
    $('#aSrc').textContent = it ? it.src : '';
    const btn = $('#aCount');
    btn.classList.toggle('done', done);
    btn.textContent = done ? 'Start again' : it.n > 1 ? `${athCount} of ${it.n}` : 'Done';
    $('#aPrev').disabled = S.athkar.idx === 0;
    $('#aNext').disabled = done;
    renderTasbih();
  }
  let advanceT = null;
  function countAthkar() {
    const c = cat(), n = c.items.length;
    if (S.athkar.idx >= n) { S.athkar.idx = 0; athCount = 0; save(); renderAthkar(); return; }
    if (advanceT) return;
    const it = c.items[S.athkar.idx];
    athCount = Math.min(it.n, athCount + 1);
    $('#aCount').textContent = it.n > 1 ? `${athCount} of ${it.n}` : 'Done';
    if (athCount >= it.n) advanceT = setTimeout(() => { advanceT = null; S.athkar.idx++; athCount = 0; save(); renderAthkar(); }, 350);
  }
  function stepAthkar(dir) { clearTimeout(advanceT); advanceT = null; S.athkar.idx = clamp(S.athkar.idx + dir, 0, cat().items.length); athCount = 0; save(); renderAthkar(); }

  const TARGETS = [33, 99, 100, 0];
  const CIRC = 2 * Math.PI * 112;
  function buildTasbih() {
    $('#tbPhrases').innerHTML = AK.TASBIH.map(p => `<button class="pill" data-p="${p.id}">${esc(p.name)}</button>`).join('');
    $$('#tbPhrases .pill').forEach(b => b.onclick = () => { S.tasbih.phrase = b.dataset.p; S.tasbih.count = 0; S.tasbih.round = 1; save(); renderTasbih(); });
    $('#tbTargets').innerHTML = TARGETS.map(t => `<button data-t="${t}">${t || '∞'}</button>`).join('');
    $$('#tbTargets button').forEach(b => b.onclick = () => { S.tasbih.target = +b.dataset.t; S.tasbih.count = 0; S.tasbih.round = 1; save(); renderTasbih(); });
    $('#tbArc').style.strokeDasharray = CIRC;
  }
  function tasbihDay() {
    const k = PT.key(PT.ymd(Date.now(), tz()));
    if (S.tasbih.day !== k) { S.tasbih.day = k; S.tasbih.today = 0; }
  }
  function renderTasbih() {
    tasbihDay();
    const T = S.tasbih, ph = AK.TASBIH.find(p => p.id === T.phrase) || AK.TASBIH[0];
    $$('#tbPhrases .pill').forEach(b => b.classList.toggle('on', b.dataset.p === ph.id));
    $$('#tbTargets button').forEach(b => b.classList.toggle('on', +b.dataset.t === T.target));
    $('#tbAr').textContent = ph.ar;
    $('#tbN').textContent = T.count;
    $('#tbOf').textContent = T.target ? `of ${T.target}` : 'no target';
    const frac = T.target ? T.count / T.target : (T.count % 100) / 100;
    $('#tbArc').style.strokeDashoffset = CIRC * (1 - frac);
    $('#tbStats').textContent = `${T.target ? `Round ${T.round}  ·  ` : ''}${T.today} today`;
  }
  function countTasbih() {
    tasbihDay();
    const T = S.tasbih;
    T.count++; T.today++;
    if (T.target && T.count >= T.target) {
      renderTasbih();
      T.count = 0; T.round++;
      setTimeout(renderTasbih, 300);
      if (navigator.vibrate) navigator.vibrate(60);
    } else renderTasbih();
    save();
  }

  // ---------------------------------------------------------------- settings
  function openSearch() { $('#locSearch').hidden = false; setTimeout(() => $('#locQ').focus(), 0); }
  function renderSettings() {
    const l = S.loc;
    $('#locHow').textContent = !l ? 'Not set yet' : l.auto ? 'Found from your internet connection' : 'Picked by you';
    $('#locName').textContent = l ? `${l.name}${l.country ? ', ' + l.country : ''}` : (detecting ? 'Finding…' : 'No location yet');
    if (l) {
      const zp = fmt({ timeZoneName: 'shortOffset' }).formatToParts(new Date()).find(p => p.type === 'timeZoneName');
      $('#locFacts').textContent = `${Math.abs(l.lat).toFixed(2)}° ${l.lat >= 0 ? 'N' : 'S'}, ${Math.abs(l.lng).toFixed(2)}° ${l.lng >= 0 ? 'E' : 'W'}  ·  ${l.tz}${zp ? ` (${zp.value.replace('GMT', 'UTC')})` : ''}`;
    } else $('#locFacts').textContent = '';
    $$('#asrOpts .opt').forEach(b => b.classList.toggle('on', b.dataset.asr === S.asr));
    $('#bVal').textContent = `${S.before} min`;
    renderAlerts(); renderRemToggles(); renderMethods(); renderAdjust();
  }
  function buildAlerts() {
    $('#alerts').insertAdjacentHTML('beforeend', PRAYERS.map(k => `<div class="arow" data-k="${k}"><span>${NAMES[k]}</span><button class="toggle" data-a="before" role="switch"></button><button class="toggle" data-a="at" role="switch"></button></div>`).join(''));
    $$('#alerts .arow').forEach(r => $$('.toggle', r).forEach(b => b.onclick = () => {
      const a = S.alerts[r.dataset.k]; a[b.dataset.a] = !a[b.dataset.a];
      save(); renderAlerts(); renderBells(); syncReminders();
    }));
  }
  function renderAlerts() {
    $$('#alerts .arow').forEach(r => $$('.toggle', r).forEach(b => {
      const on = !!S.alerts[r.dataset.k][b.dataset.a]; b.classList.toggle('on', on); b.setAttribute('aria-checked', on);
    }));
  }
  function buildMethods() {
    $('#methods').innerHTML = PT.METHODS.map(m => `<button class="method" data-m="${m.id}"><i class="radio"></i><span class="mn">${esc(m.name)}${m.id === 'MWL' ? '<span class="def">Default</span>' : ''}</span><span class="mf">${esc(PT.methodFacts(m))}</span></button>`).join('');
    $$('#methods .method').forEach(b => b.onclick = () => { S.method = b.dataset.m; save(); changed(); });
  }
  function renderMethods() {
    const q = $('#mQ').value.trim().toLowerCase();
    $$('#methods .method').forEach(b => {
      const m = PT.method(b.dataset.m);
      b.classList.toggle('on', m.id === S.method);
      b.hidden = !!q && !(m.name + ' ' + m.id).toLowerCase().includes(q);
    });
  }
  function buildAdjust() {
    $('#adjust').innerHTML = PRAYERS.map(k => `<div class="adj" data-k="${k}"><span>${NAMES[k]}</span><div class="stepper"><button data-d="-1" aria-label="Earlier">−</button><b></b><button data-d="1" aria-label="Later">+</button></div></div>`).join('');
    $$('#adjust .adj').forEach(r => $$('button', r).forEach(b => b.onclick = () => {
      const k = r.dataset.k; S.adjust[k] = clamp((S.adjust[k] || 0) + +b.dataset.d, -30, 30);
      if (!S.adjust[k]) delete S.adjust[k];
      save(); changed();
    }));
  }
  function renderAdjust() {
    $$('#adjust .adj').forEach(r => { const v = S.adjust[r.dataset.k] || 0; $('b', r).textContent = v ? `${v > 0 ? '+' : '−'}${Math.abs(v)} min` : '0 min'; });
    const n = Object.keys(S.adjust).length;
    $('#adjToggle').textContent = n ? `Adjust each prayer by minutes (${n} changed)` : 'Adjust each prayer by minutes';
  }

  /** Settings or place changed: redraw what depends on them and move the reminders. */
  function changed() {
    lastDayKey = ''; lastMinute = -1; sunKey = '';
    renderPlace(); renderSettings(); renderToday(); renderMonth(); tick();
    syncReminders();
  }

  // ---------------------------------------------------------------- reminders
  let syncing = false, syncAgain = false;
  async function syncReminders() {
    if (!S.loc || !crew.reminders) return;
    if (syncing) { syncAgain = true; return; }
    syncing = true;
    try {
      const now = Date.now(), today = PT.ymd(now, tz());
      const days = Array.from({ length: PT.PLAN_DAYS + 1 }, (_, i) => day(PT.addDays(today, i)));  // this page sleeps when unseen
      const want = PT.plan(days, S, now, S.loc.name, clock);
      const have = await crew.reminders.list() || [];
      const ids = new Set(want.map(w => w.id));
      for (const h of have) if (!ids.has(h.id)) await crew.reminders.remove(h.id);
      const byId = new Map(have.map(h => [h.id, h]));
      for (const w of want) {
        const h = byId.get(w.id);
        if (!h || Math.abs(h.at - w.at) > 1000 || h.title !== w.title || (h.text || '') !== w.text || h.until !== w.until || h.stay !== w.stay)
          await crew.reminders.set(w.id, { at: w.at, title: w.title, text: w.text, until: w.until, stay: w.stay });
      }
    } catch (e) { console.warn('reminders', e); }
    syncing = false;
    if (syncAgain) { syncAgain = false; syncReminders(); }
  }

  // ---------------------------------------------------------------- wiring
  function wire() {
    $$('.tabs button').forEach(b => b.onclick = () => showView(b.dataset.view));
    $('#place').onclick = () => showView('settings');
    $('#mPrev').onclick = () => stepMonth(-1);
    $('#mNext').onclick = () => stepMonth(1);
    $('#mToday').onclick = () => { anchor = PT.ymd(Date.now(), tz()); renderMonth(); scrollToday(); };
    $$('#mCal button').forEach(b => b.onclick = () => { S.cal = b.dataset.cal; save(); renderMonth(); scrollToday(); });
    $('#aCount').onclick = countAthkar;
    $('#aPrev').onclick = () => stepAthkar(-1);
    $('#aNext').onclick = () => stepAthkar(1);
    $('#tbRing').onclick = countTasbih;
    $('#tbCount').onclick = countTasbih;
    $('#tbReset').onclick = () => { S.tasbih.count = 0; S.tasbih.round = 1; save(); renderTasbih(); };
    $('#locDetect').onclick = () => detect(true);
    $('#locChange').onclick = () => { const s = $('#locSearch'); s.hidden = !s.hidden; if (!s.hidden) openSearch(); };
    $('#locQ').oninput = e => searchCity(e.target.value);
    $$('#asrOpts .opt').forEach(b => b.onclick = () => { S.asr = b.dataset.asr; save(); changed(); });
    const steps = [5, 10, 15, 20, 30, 45, 60];
    const stepBefore = d => { const i = steps.indexOf(S.before); S.before = steps[clamp((i < 0 ? 1 : i) + d, 0, steps.length - 1)]; save(); renderSettings(); syncReminders(); };
    $('#bMinus').onclick = () => stepBefore(-1);
    $('#bPlus').onclick = () => stepBefore(1);
    $('#athRem').onclick = () => setAthkarRemind(!S.athkarRemind);
    $('#mQ').oninput = renderMethods;
    $('#adjToggle').onclick = () => { $('#adjust').hidden = !$('#adjust').hidden; };
    document.addEventListener('keydown', e => {
      if (e.code !== 'Space' || S.view !== 'athkar' || e.repeat) return;
      if (/^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement && document.activeElement.tagName)) return;
      e.preventDefault();
      if (S.athkar.mode === 'tasbih') countTasbih(); else countAthkar();
    });
    if (crew.on) {
      crew.on('reminder', () => syncReminders());
      crew.on('shown', () => { lastMinute = -1; tick(); });
    }
  }

  async function start() {
    await load();
    wire();
    buildTiles(); buildAlerts(); buildMethods(); buildAdjust(); buildAthkarList(); buildTasbih();
    renderPlace(); renderSettings(); renderAthkar();
    showView(S.view);
    renderToday(); renderMonth(); tick();
    try { crew.ready(); } catch { /* outside Crew */ }
    setInterval(tick, 1000);
    if (!S.loc || (S.loc.auto && Date.now() - (S.loc.at || 0) > 7 * 864e5)) detect(false);  // auto places are checked weekly
    else syncReminders();
  }
  start();
})();
