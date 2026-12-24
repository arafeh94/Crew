// Command Room's pictures: the lit models (bake.js) in every direction and colour, made once and kept, and how the
// battle puts them on the map. Loaded by index.html (window.CommandArt, after sim.js and bake.js).
(function (root) {
  const Maps = root.CommandMaps, S = root.CommandSim, Models = root.CommandModels, Bake = root.CommandBake, N = Maps.N, TX = 32, TY = 16, TURN = 2 * Math.PI, DIRS = 32, MEN = 16;
  const iso = (x, y, z = 0) => [(x - y) * TX, (x + y) * TY - z];
  const make = (w, h) => { const c = document.createElement("canvas"); c.width = w; c.height = h; return c; };
  function poly(g, pts, f) { g.beginPath(); pts.forEach(([x, y], i) => i ? g.lineTo(x, y) : g.moveTo(x, y)); g.closePath(); g.fillStyle = f; g.fill(); }
  const flat = (g, x, y, w, d, c, z = 0) => poly(g, [iso(x, y, z), iso(x + w, y, z), iso(x + w, y + d, z), iso(x, y + d, z)], c);

  // ---------- the kept pictures
  const kept = new Map(), step = (a, n) => ((Math.round(a / TURN * n) % n) + n) % n;
  /** Model k (its part and number) turned to step d of n, in colour c. */
  function pic(k, part, num, d, n, c, burn) { const key = `${k}|${part}|${num}|${d}|${c}|${burn || 0}`; let p = kept.get(key); if (!p) kept.set(key, p = Bake.picture(Models.get(k, part, num), d / n * TURN, c, burn || 0)); return p; }
  const put = (g, p, x, y) => g.drawImage(p.c, x - p.ox, y - p.oy, p.w, p.h);

  // Pictures are made ahead, a few at a time, so none is made in the middle of a fight.
  let queue = [], asked = "";
  /** players: [{colour, nation}]. What a battle needs first comes first; a nation's own units only in its players' colours. */
  function warm(map, players) {
    const colours = [...new Set(players.map(p => p.colour))], key = map + JSON.stringify(players); if (key === asked) return; asked = key; queue = []; const all = (k, part, num, n, only = colours) => { for (let d = 0; d < n; d++) for (const c of only) queue.push([k, part, num, d, n, c]); }, whole = (k, only) => { if (Models.turns(k)) { all(k, "", 0, DIRS, only); if (Models.tops(k)) all(k, "top", 0, DIRS, only); } else for (let s = 0; s < 5; s++) all(k, "", s, MEN, only); };
    for (const k of ["hq", "power", "refinery", "barracks", "factory", "turret"]) all(k, "", 0, 1); all("light", "", 0, DIRS); all("light", "top", 0, DIRS); for (let s = 0; s < 5; s++) all("rifle", "", s, MEN); all("turret", "top", 0, DIRS); all("harvester", "", 0, DIRS); for (let d = 0; d < DIRS; d++) { queue.push(["harvester", "load", 0, d, DIRS, "-"]); } for (const c of colours) for (let d = 0; d < DIRS; d++) queue.push(["hq", "top", 0, d, DIRS, c]);
    all("heavy", "", 0, DIRS); all("heavy", "top", 0, DIRS); for (let s = 0; s < 5; s++) all("rocket", "", s, MEN); all("artillery", "", 0, DIRS); all("artillery", "top", 0, DIRS); for (let s = 0; s < 5; s++) all("engineer", "", s, MEN);
    for (const k of ["grenadier", "scout", "medic"]) whole(k); const own = i => { for (const [n, T] of Object.entries(S.NATIONS)) { const only = [...new Set(players.filter(p => p.nation === n).map(p => p.colour))]; if (only.length) whole(T.units[i], only); } };
    own(0); all("lab", "", 0, 1); all("tower", "", 0, 1); own(1); whole("barrage"); all("tower", "top", 0, DIRS);
  }
  /** Lights the next `n` models, in every colour each. False when all pictures are there. */
  function bake(n) { let was = ""; while (queue.length) { const [k, part, num, d, , c] = queue[0], id = `${k}|${part}|${num}|${d}|`; if (!kept.has(`${id}${c}|0`)) { if (id !== was && n-- <= 0) return true; was = id; pic(...queue[0]); } queue.shift(); } return false; }

  // ---------- buildings
  const DISH = [1.42, 1.42, 71], TALLEST = { hq: 118, power: 66, refinery: 80, barracks: 54, factory: 68, turret: 32, lab: 86, tower: 58 }, BODY = { hq: 60, power: 58, refinery: 46, barracks: 34, factory: 44, turret: 28, lab: 44, tower: 50 };
  /** v: {t: the gun's angle, kick: 0 to 1 just after a shot, up: 0 to 1 while it goes up, spin: the radar's angle}. */
  function building(g, e, c, v) {
    const [x, y] = iso(e.x, e.y), K = S.KINDS[e.k], p = pic(e.k, "", 0, 0, 1, c), up = v && v.up != null ? v.up : 1;
    if (up < 1) { const top = TALLEST[e.k], foot = (K.w + K.h) * TY, cut = y + foot - (foot + top) * up; g.save(); g.beginPath(); g.rect(x - p.ox, cut, p.w, 9999); g.clip(); put(g, p, x, y); g.restore(); g.save(); g.globalCompositeOperation = "lighter"; g.globalAlpha = .5 * (1 - up); g.fillStyle = "#FFD98A"; const a = iso(e.x + K.w / 2, e.y + K.h / 2)[0], w = (K.w + K.h) * TX * .42; g.fillRect(a - w, cut - 1.5, w * 2, 3); g.restore(); return; }
    put(g, p, x, y); if (e.k === "hq") { const [a, b] = iso(e.x + DISH[0], e.y + DISH[1], DISH[2]); put(g, pic("hq", "top", 0, step(v ? v.spin : .7, DIRS), DIRS, c), a, b); }
    if (K.range) { const t = v ? v.t : .9, k = v ? v.kick * 4 : 0, m = K.w / 2, [a, b] = iso(e.x + m - Math.cos(t) * k / 45, e.y + m - Math.sin(t) * k / 45); put(g, pic(e.k, "top", 0, step(t, DIRS), DIRS, c), a, b); }
  }

  // ---------- units
  const KICK = { light: 4, scout: 1.5, raider: 2, barrage: 3, arc: 0 };
  /** v: {a: the hull's angle, t: the gun's, kick, walk: how far it has walked (tiles), moving}. */
  function unit(g, e, c, x, y, v) {
    if (!Models.turns(e.k)) { const [a, b] = iso(x, y); put(g, pic(e.k, "", v.moving ? Math.floor(v.walk * 5.5 + e.id) % 4 : 4, step(v.moving ? v.a : v.t, MEN), MEN, c), a, b); return; }
    const [a, b] = iso(x, y), d = step(v.a, DIRS), bob = v.moving ? Math.sin(v.walk * 14 + e.id) * .35 : 0; put(g, pic(e.k, "", 0, d, DIRS, c), a, b + bob); if (e.k === "harvester") { if (e.load > 120) put(g, pic("harvester", "load", 0, d, DIRS, "-"), a, b + bob - (e.load < 420 ? 0 : 2)); return; } if (!Models.tops(e.k)) return;
    const k = v.kick * (KICK[e.k] ?? 6) / 45, [p, q] = iso(x - Math.cos(v.t) * k, y - Math.sin(v.t) * k); put(g, pic(e.k, "top", 0, step(v.t, DIRS), DIRS, c), p, q + bob);
  }
  /** What is left of a vehicle, as a function that draws it. */
  function wreck(k, a, c) { const p = pic(k, "", 0, step(a, DIRS), DIRS, c, .93); return (g, x, y) => put(g, p, x, y); }
  const REACH = { rifle: [.44, 16], rocket: [.5, 21], light: [.88, 19], heavy: [1.1, 23], artillery: [1.06, 40], turret: [1, 23.5], tower: [1.3, 45], scout: [.36, 22], barrage: [.2, 37], bastion: [1.2, 26], raider: [.1, 25], hunter: [1.24, 13], arc: [0, 41], grenadier: [.32, 15], burner: [.38, 14], ranger: [.62, 17], shock: [.36, 15] };
  /** Where a shot leaves the gun, in map pixels: [x, y, z]. */
  function muzzle(k, x, y, t) { const [r, z] = REACH[k] || [.4, 14], [X, Y] = iso(x + Math.cos(t) * r, y + Math.sin(t) * r); return [X, Y, z]; }

  function ghost(g, k, x, y, ok, c, now) {
    const K = S.KINDS[k], q = ok ? "76,201,134" : "240,82,82"; for (let j = 0; j < K.h; j++) for (let i = 0; i < K.w; i++) flat(g, x + i + .04, y + j + .04, .92, .92, `rgba(${q},.34)`); g.globalAlpha = ok ? .72 + Math.sin(now / 160) * .1 : .4; building(g, { k, x, y }, c); g.globalAlpha = 1;
    if (K.range) { const [X, Y] = iso(x + K.w / 2, y + K.h / 2), r = K.range * TX * Math.SQRT2; g.strokeStyle = `rgba(${q},.55)`; g.setLineDash([9, 7]); g.lineDashOffset = -now / 40; g.lineWidth = 1.5; g.beginPath(); g.ellipse(X, Y, r, r / 2, 0, 0, 7); g.stroke(); g.setLineDash([]); g.lineDashOffset = 0; }
  }
  function icon(k, c, w, h) {
    const Q = 2, cv = make(w * Q, h * Q), g = cv.getContext("2d"), K = S.KINDS[k]; g.scale(Q, Q); g.imageSmoothingQuality = "high";
    if (K.b) { const wide = (K.w + K.h) * TX + 10, foot = (K.w + K.h) * TY, top = TALLEST[k] - { hq: 26, power: 30, refinery: 32, barracks: 22, factory: 26, turret: 0, lab: 26, tower: 0 }[k], z = Math.min((w - 6) / wide, (h - 6) / (foot + top)); g.translate(w / 2 + (K.h - K.w) * TX / 2 * z, h - 4 - foot * z); g.scale(z, z); building(g, { k, x: 0, y: 0 }, c, { t: .9, kick: 0, spin: .7 }); }
    else { const t = Models.turns(k), z = t ? h / ({ light: 58, scout: 52, raider: 54, arc: 78, bastion: 82, barrage: 76, harvester: 82 }[k] || 70) : h / 38; g.translate(w / 2 - (t ? 0 : 3), h * (t ? .62 : .88)); g.scale(z, z); unit(g, { k, id: 0, load: 700 }, c, 0, 0, { a: .32, t: .32, kick: 0, walk: 0, moving: false }); }
    return cv;
  }

  // ---------- the map: what stands on it, and its ore
  /** Trees and rocks are drawn between the units, back to front; bridges lie under everyone. */
  function scenery(w) {
    const M = Maps.byId(w.map), out = [], under = [], at = (x, y) => x < 0 || y < 0 || x >= N || y >= N ? 0 : w.land[y * N + x], stone = { river: "#8F8C82,#7C796F", valley: "#A87B4B,#946A3E", frozen: "#97A4AF,#83919D" }[w.map];
    for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) {
      const l = at(x, y), v = (x * 7 + y * 13 + (x * y) % 5) % 6; if (l === 3) under.push({ x, y, k: pic("bridge", "", (at(x, y - 1) !== 3 ? 1 : 0) + (at(x, y + 1) !== 3 ? 2 : 0), 0, 1, "-") });
      else if (l === 2) out.push({ d: x + y + 1, x, y, k: pic("rock", stone, v, 0, 1, "-") }); else if (l === 4) out.push({ d: x + y + 1, x, y, k: w.map === "valley" ? pic("cactus", "", v, 0, 1, "-") : pic("tree", w.map === "frozen" ? "snow" : "", v, 0, 1, "-") });
    }
    out.under = under; return out;
  }
  const prop = (g, p) => { const [x, y] = iso(p.x, p.y); put(g, p.k, x, y); };
  function ore(g, x, y, amount) { const [a, b] = iso(x, y); put(g, pic("ore", String(amount > 500 ? 3 : amount > 200 ? 2 : 1), (x * 5 + y * 3) % 5, 0, 1, "-"), a, b); }
  /** The ground in plain colours, for a PC whose graphics card can't paint it (land.js). */
  function ground(w) {
    const M = Maps.byId(w.map), c = make(N * TX * 2, N * TY * 2 + 40), g = c.getContext("2d"), rand = Maps.random(5), wet = (x, y) => x >= 0 && y >= 0 && x < N && y < N && (w.land[y * N + x] === 1 || w.land[y * N + x] === 3), each = f => { for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) f(x, y); }; g.translate(N * TX, 0);
    flat(g, 0, 0, N, N, M.ground); each((x, y) => { if (rand() < .25) flat(g, x, y, 1, 1, M.spots[Math.floor(rand() * 3)]); }); each((x, y) => { if (wet(x, y)) flat(g, x - .35, y - .35, 1.7, 1.7, M.shore); }); each((x, y) => { if (wet(x, y)) flat(g, x - .02, y - .02, 1.04, 1.04, M.water); }); return c;
  }
  root.CommandArt = { TX, TY, BODY, TALLEST, iso, make, flat, warm, bake, ground, scenery, prop, ore, building, unit, wreck, muzzle, ghost, icon, tank: k => Models.turns(k), fixed: k => Models.turns(k) && !Models.tops(k) && !!S.KINDS[k].range };
})(self);
