// Command Room's pictures: everything is drawn from boxes and drums seen from above at an angle, then kept as images.
// These colours are the battlefield's own, not the app's. Loaded by index.html (window.CommandArt, after sim.js).
(function (root) {
  const Maps = root.CommandMaps, S = root.CommandSim, N = Maps.N, TX = 32, TY = 16, WALL = "#C9C4B6", DARK = "#33322E", GLASS = "#3A3934";
  const iso = (x, y, z = 0) => [(x - y) * TX, (x + y) * TY - z];
  const tone = (c, k) => "rgb(" + [1, 3, 5].map(i => Math.max(0, Math.min(255, Math.round(parseInt(c.slice(i, i + 2), 16) * k)))).join() + ")";
  const make = (w, h) => { const c = document.createElement("canvas"); c.width = w; c.height = h; return c; };
  function poly(g, pts, f) { g.beginPath(); pts.forEach(([x, y], i) => i ? g.lineTo(x, y) : g.moveTo(x, y)); g.closePath(); g.fillStyle = f; g.fill(); }
  function oval(g, x, y, a, b, f) { g.beginPath(); g.ellipse(x, y, a, b, 0, 0, 7); g.fillStyle = f; g.fill(); }
  function line(g, a, b, c, d, f, w) { g.beginPath(); g.moveTo(a, b); g.lineTo(c, d); g.strokeStyle = f; g.lineWidth = w; g.lineCap = "round"; g.stroke(); }
  /** A solid on any four-cornered floor: the sides that face us, darker the more they turn away from the light, then the top. */
  function solid(g, floor, z, h, c, top) {
    floor.forEach((a, i) => {
      const b = floor[(i + 1) % floor.length], nx = b[1] - a[1], ny = a[0] - b[0]; if (nx + ny <= 0.001) return;
      const l = Math.hypot(nx, ny); poly(g, [iso(a[0], a[1], z), iso(b[0], b[1], z), iso(b[0], b[1], z + h), iso(a[0], a[1], z + h)], tone(c, .58 + .2 * Math.max(0, ny / l)));
    });
    poly(g, floor.map(p => iso(p[0], p[1], z + h)), top || c);
  }
  const box = (g, x, y, w, d, h, c, z = 0) => solid(g, [[x, y], [x + w, y], [x + w, y + d], [x, y + d]], z, h, c);
  const flat = (g, x, y, w, d, c, z = 0) => poly(g, [iso(x, y, z), iso(x + w, y, z), iso(x + w, y + d, z), iso(x, y + d, z)], c);
  function drum(g, x, y, r, h, c, z = 0) { const [a, b] = iso(x, y, z); oval(g, a, b, r, r / 2, tone(c, .6)); g.fillStyle = tone(c, .74); g.fillRect(a - r, b - h, 2 * r, h); g.fillStyle = tone(c, .9); g.fillRect(a - r, b - h, r * .7, h); oval(g, a, b - h, r, r / 2, c); }
  const pad = (g, w, d) => { flat(g, 0, 0, w, d, "#8C8A80"); flat(g, .1, .1, w - .2, d - .2, "#A19F94"); };
  const door = (g, x, w, y, h) => poly(g, [iso(x, y, 0), iso(x + w, y, 0), iso(x + w, y, h), iso(x, y, h)], GLASS);
  const BUILD = {
    hq(g, c) { pad(g, 4, 4); box(g, .2, .2, 3.6, 3.6, 34, WALL); box(g, .5, .5, 2.4, 2.4, 28, c, 34); box(g, 1, 1, 1.3, 1.3, 20, WALL, 62); for (let i = 0; i < 3; i++) flat(g, 3.1, .5 + i, .5, .6, "#6E6C64", 34); const [a, b] = iso(1.65, 1.65, 82); line(g, a, b, a, b - 32, "#E9E6DC", 2.5); poly(g, [[a, b - 33], [a + 22, b - 27], [a, b - 20]], c); door(g, 1.5, 1, 3.8, 20); },
    power(g, c) { pad(g, 3, 2); box(g, .15, .15, 2.7, 1.7, 20, WALL); box(g, .25, 1.3, 2.5, .4, 7, c, 20); drum(g, .85, .75, 16, 42, "#D8D5CB", 20); drum(g, 2.1, .75, 16, 42, "#D8D5CB", 20); },
    refinery(g, c) { pad(g, 3, 3); box(g, .15, .15, 2.7, 1.6, 36, WALL); box(g, .3, .3, 1.2, 1.1, 16, c, 36); drum(g, 2.25, .9, 17, 26, "#D9B64A", 36); flat(g, .3, 1.95, 2.4, .85, "#5F5D56"); },
    barracks(g, c) { pad(g, 3, 2); box(g, .15, .15, 2.7, 1.7, 24, WALL); box(g, .3, .3, 2.4, 1.4, 7, c, 24); door(g, 1.1, .8, 1.85, 17); },
    factory(g, c) { pad(g, 4, 3); box(g, .15, .15, 3.7, 2.7, 32, WALL); for (let i = 0; i < 3; i++) box(g, .3 + i * 1.2, .3, .8, 2.4, 11, c, 32); door(g, 1, 2, 2.85, 25); },
    turret(g, c) { box(g, .08, .08, .84, .84, 16, "#8E8B80"); drum(g, .5, .5, 13, 9, c, 16); },
  };
  /** A box on wheels or tracks turned towards (dx, dy): l long, w wide, centred `f` ahead. */
  function turned(g, dx, dy, l, w, z, h, c, f = 0, side = 0) {
    const sx = -dy, sy = dx, p = (a, b) => [dx * (a + f) + sx * (b + side), dy * (a + f) + sy * (b + side)]; let q = [p(-l / 2, -w / 2), p(l / 2, -w / 2), p(l / 2, w / 2), p(-l / 2, w / 2)];
    solid(g, q, z, h, c);
  }
  const barrel = (g, dx, dy, a, b, z, w) => { const p = iso(dx * a, dy * a, z), q = iso(dx * b, dy * b, z); line(g, p[0], p[1], q[0], q[1], "#2B2A27", w); };
  const shadow = (g, r) => oval(g, 3, 4, r, r / 2, "rgba(0,0,0,.25)");
  const HULL = {
    light(g, c, dx, dy) { shadow(g, 25); for (const s of [-.31, .31].sort((a, b) => (dx - dy) * (a - b))) turned(g, dx, dy, 1, .22, 0, 8, DARK, 0, s); turned(g, dx, dy, .92, .5, 4, 9, c); },
    heavy(g, c, dx, dy) { shadow(g, 30); for (const s of [-.38, .38].sort((a, b) => (dx - dy) * (a - b))) turned(g, dx, dy, 1.2, .26, 0, 10, DARK, 0, s); turned(g, dx, dy, 1.1, .62, 5, 11, c); },
    artillery(g, c, dx, dy) { shadow(g, 27); for (const s of [-.33, .33].sort((a, b) => (dx - dy) * (a - b))) turned(g, dx, dy, 1.15, .22, 0, 8, DARK, 0, s); turned(g, dx, dy, 1.05, .55, 4, 7, c); },
    harvester(g, c, dx, dy) { shadow(g, 32); turned(g, dx, dy, 1.5, .8, 0, 8, DARK); const front = dx + dy > 0, a = () => turned(g, dx, dy, .95, .8, 6, 16, "#D9B64A", -.27), b = () => turned(g, dx, dy, .42, .72, 6, 13, c, .5); if (front) { a(); b(); } else { b(); a(); } },
  };
  const TOP = {
    light(g, c, dx, dy) { drum(g, 0, 0, 10, 6, tone6(c, 1.15), 13); barrel(g, dx, dy, .2, .85, 17, 4); },
    heavy(g, c, dx, dy) { drum(g, 0, 0, 13, 8, tone6(c, 1.15), 16); barrel(g, dx, dy, .25, 1.05, 21, 6); },
    artillery(g, c, dx, dy) { drum(g, 0, 0, 9, 5, tone6(c, 1.1), 11); const p = iso(-dx * .3, -dy * .3, 15), q = iso(dx * 1.1, dy * 1.1, 32); line(g, p[0], p[1], q[0], q[1], "#2B2A27", 6); },
    turret(g, c, dx, dy) { barrel(g, dx, dy, .1, 1, 22, 5); },
  };
  const tone6 = (c, k) => "#" + [1, 3, 5].map(i => Math.max(0, Math.min(255, Math.round(parseInt(c.slice(i, i + 2), 16) * k))).toString(16).padStart(2, "0")).join("");
  function person(g, k, c, dx, dy, step) {
    oval(g, 0, 1, 6, 3, "rgba(0,0,0,.3)"); const s = step ? 1.6 : 0; g.fillStyle = "#4B4A3C"; g.fillRect(-3.5, -7 + s, 3, 7 - s); g.fillRect(.5, -7, 3, 7 - s);
    g.beginPath(); g.roundRect(-4.5, -15, 9, 9, 3); g.fillStyle = k === "engineer" ? "#E8B931" : c; g.fill(); if (k === "engineer") { g.fillStyle = c; g.fillRect(-4.5, -10, 9, 3); } oval(g, 0, -18, 4, 4, "#E7C4A0"); oval(g, 0, -19.5, 4.4, 3, k === "engineer" ? "#F4D26A" : tone(c, .7));
    const [a, b] = iso(dx * .4, dy * .4); if (k === "rifle") line(g, 1, -11, 1 + a * .9, -11 + b * .9, "#2B2A27", 2); else if (k === "rocket") line(g, -a * .5, -14 - b * .5, a, -14 + b, "#3A3934", 4); else { g.fillStyle = "#8C8A80"; g.fillRect(4, -9, 5, 4); }
  }

  // ---------- kept images. They are drawn at twice the size, for sharp zooming.
  const Q = 2, kept = new Map();
  function keep(key, w, h, ox, oy, draw) { let k = kept.get(key); if (!k) { const c = make(w * Q, h * Q), g = c.getContext("2d"); g.scale(Q, Q); g.translate(ox, oy); draw(g); k = { c, w, h, ox, oy }; kept.set(key, k); } return k; }
  const put = (g, k, x, y) => g.drawImage(k.c, x - k.ox, y - k.oy, k.w, k.h);
  const DIRS = 24, dir = (x, y) => (Math.round(Math.atan2(y, x) / (2 * Math.PI) * DIRS) + DIRS) % DIRS, way = d => [Math.cos(d / DIRS * 2 * Math.PI), Math.sin(d / DIRS * 2 * Math.PI)];
  function building(g, e, c, grey) {
    const K = S.KINDS[e.k], [x, y] = iso(e.x, e.y); put(g, keep(`${e.k}|${c}`, (K.w + K.h) * TX + 4, (K.w + K.h) * TY + 122, K.h * TX + 2, 120, q => BUILD[e.k](q, c)), x, y);
    if (e.k === "turret" && !grey) { const d = dir(e.ax || 1, e.ay || 1), [a, b] = iso(e.x + .5, e.y + .5); put(g, keep(`gun|${d}`, 90, 80, 45, 50, q => TOP.turret(q, c, ...way(d))), a, b); }
  }
  function unit(g, e, c, x, y, now, moving) {
    const [a, b] = iso(x, y), aim = e.tg && !moving ? dir(e.ax, e.ay) : dir(e.dx, e.dy);
    if (!HULL[e.k]) { const s = moving && Math.floor(now / 140 + e.id) % 2; put(g, keep(`${e.k}|${c}|${aim}|${s}`, 50, 44, 25, 32, q => person(q, e.k, c, ...way(aim), s)), a, b); return; }
    const d = dir(e.dx, e.dy); put(g, keep(`${e.k}|${c}|${d}`, 100, 80, 50, 48, q => HULL[e.k](q, c, ...way(d))), a, b);
    if (TOP[e.k]) { const t = e.tg ? dir(e.ax, e.ay) : d; put(g, keep(`top|${e.k}|${c}|${t}`, 110, 100, 55, 64, q => TOP[e.k](q, c, ...way(t))), a, b); }
  }
  function ghost(g, k, x, y, ok, c) { const K = S.KINDS[k]; g.globalAlpha = .45; flat(g, x, y, K.w, K.h, ok ? "#4CC986" : "#F05252"); g.globalAlpha = .7; if (ok) building(g, { k, x, y }, c, true); g.globalAlpha = 1; }
  function icon(k, c, w, h) {
    const cv = make(w * Q, h * Q), g = cv.getContext("2d"), K = S.KINDS[k]; g.scale(Q, Q);
    if (K.b) { const z = Math.min((w - 8) / ((K.w + K.h) * TX), (h - 6) / ((K.w + K.h) * TY + ({ hq: 90, power: 34, refinery: 34, factory: 20, barracks: 14, turret: 20 }[k]))); g.translate(w / 2 + (K.h - K.w) * TX / 2 * z, h - 3 - (K.w + K.h) * TY * z); g.scale(z, z); building(g, { k, x: 0, y: 0, ax: .4, ay: 1 }, c); }
    else { const t = !!HULL[k], z = t ? h / 62 : h / 34; g.translate(w / 2, h * (t ? .62 : .84)); g.scale(z, z); unit(g, { k, id: 0, dx: 1, dy: .25, ax: 1, ay: .25, tg: 0 }, c, 0, 0, 0, false); }
    return cv;
  }

  // ---------- the ground, drawn once for a battle
  function ground(w) {
    const M = Maps.byId(w.map), c = make(N * TX * 2, N * TY * 2 + 40), g = c.getContext("2d"), rand = Maps.random(5), at = (x, y) => x < 0 || y < 0 || x >= N || y >= N ? -1 : w.land[y * N + x]; g.translate(N * TX, 0);
    flat(g, 0, 0, N, N, M.ground); for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) if (rand() < .25) flat(g, x, y, 1, 1, M.spots[Math.floor(rand() * 3)]);
    const wet = (x, y) => at(x, y) === 1 || at(x, y) === 3;
    for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) if (wet(x, y)) flat(g, x - .35, y - .35, 1.7, 1.7, M.shore);
    for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) if (wet(x, y)) flat(g, x - .02, y - .02, 1.04, 1.04, M.water);
    g.globalAlpha = .18; for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) if (wet(x, y) && rand() < .3) flat(g, x + rand() * .5, y + .4, .5, .08, "#FFFFFF"); g.globalAlpha = 1;
    for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) if (at(x, y) === 3) { flat(g, x, y, 1.02, 1.02, "#BDB6A3", 3); flat(g, x + .1, y, .1, 1, "#8F8877", 3); if (at(x, y - 1) !== 3) box(g, x, y, 1.02, .12, 6, "#A39C8A", 3); if (at(x, y + 1) !== 3) box(g, x, y + .9, 1.02, .12, 6, "#A39C8A", 0); }
    return c;
  }
  const rocks = (g, M, x, y, r) => { const h = 12 + r * 14; solid(g, [[x + .05, y + .2], [x + .6, y + .02], [x + 1, y + .5], [x + .8, y + .98], [x + .15, y + .9]], 0, h, M.rock); solid(g, [[x + .25, y + .3], [x + .65, y + .25], [x + .75, y + .7], [x + .35, y + .75]], h, 5 + r * 5, M.rock); };
  function tree(g, x, y, snow) { const [a, b] = iso(x + .5, y + .5); oval(g, a + 5, b + 2, 15, 6, "rgba(0,0,0,.2)"); g.fillStyle = "#6B4A2C"; g.fillRect(a - 2, b - 9, 4, 10); [[16, "#2F6B3B"], [13, "#3B7D47"], [9, snow ? "#E9F1F4" : "#4C9257"]].forEach(([w, c], i) => poly(g, [[a - w, b - 6 - i * 11], [a + w, b - 6 - i * 11], [a, b - 28 - i * 11]], c)); }
  /** What stands on the map and is drawn between the units: trees and rocks, back to front. */
  function scenery(w) {
    const M = Maps.byId(w.map), out = [];
    for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) { const l = w.land[y * N + x]; if (l !== 2 && l !== 4) continue; const v = (x * 7 + y * 13) % 5, k = l === 4 ? keep(`tree|${w.map}`, 44, 70, 20, 40, g => tree(g, 0, 0, w.map === "frozen")) : keep(`rock|${w.map}|${v}`, 70, 80, 35, 42, g => rocks(g, M, 0, 0, v / 4)); out.push({ d: x + y + 1, x, y, k }); }
    return out;
  }
  const prop = (g, p) => { const [x, y] = iso(p.x, p.y); put(g, p.k, x, y); };
  function ore(g, x, y, amount) {
    const n = amount > 500 ? 3 : amount > 200 ? 2 : 1, v = (x * 5 + y * 3) % 4, [a, b] = iso(x, y);
    put(g, keep(`ore|${n}|${v}`, 72, 48, 36, 12, q => { const r = Maps.random(v * 31 + n); for (let i = 0; i < n * 2 + 1; i++) { const [X, Y] = iso(.15 + r() * .7, .15 + r() * .7), z = 4 + r() * 3; poly(q, [[X - z, Y], [X, Y - z * 1.5], [X + z, Y], [X, Y + z * .6]], "#D9A92E"); poly(q, [[X - z, Y], [X, Y - z * 1.5], [X, Y + z * .6]], "#F4D26A"); } }), a, b);
  }
  root.CommandArt = { TX, TY, iso, ground, scenery, prop, ore, building, unit, ghost, icon, make };
})(self);
