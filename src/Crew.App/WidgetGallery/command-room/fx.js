// Command Room's effects: shots, explosions, smoke, dust, tracks and scorch marks. They only show; the battle never
// looks at them. Places are in pixels of the map (CommandArt.iso) with z up. Loaded by index.html (window.CommandFx).
(function (root) {
  const TX = 32, TY = 16, MOST = 900, R = Math.random, iso = (x, y) => [(x - y) * TX, (x + y) * TY];
  const make = (w, h) => { const c = document.createElement("canvas"); c.width = w; c.height = h; return c; };
  const blob = (n, stops) => { const c = make(n, n), g = c.getContext("2d"), q = g.createRadialGradient(n / 2, n / 2, 0, n / 2, n / 2, n / 2); for (const [a, s] of stops) q.addColorStop(a, s); g.fillStyle = q; g.fillRect(0, 0, n, n); return c; };
  /** A puff: many soft balls, lighter where the sun is. */
  function puff(seed, dark, light) { const r = root.CommandMaps.random(seed), c = make(96, 96), g = c.getContext("2d"); for (let i = 0; i < 26; i++) { const a = r() * 6.28, d = Math.sqrt(r()) * 24, x = 48 + Math.cos(a) * d, y = 48 + Math.sin(a) * d, s = 10 + r() * 13, q = g.createRadialGradient(x - s * .3, y - s * .35, 0, x, y, s), k = Math.max(0, Math.min(1, .55 - (x - 48) / 70 - (y - 48) / 60)), m = dark.map((v, j) => Math.round(v + (light[j] - v) * k)); q.addColorStop(0, `rgba(${m},.42)`); q.addColorStop(1, `rgba(${m},0)`); g.fillStyle = q; g.fillRect(0, 0, 96, 96); } return c; }
  const PIC = {
    smoke: [1, 2, 3].map(i => puff(i, [28, 27, 27], [92, 88, 84])), steam: [4, 5].map(i => puff(i, [168, 172, 178], [250, 250, 250])), fire: [6, 7, 8].map(i => puff(i, [190, 58, 10], [255, 196, 84])), dust: [9, 10].map(i => puff(i, [120, 104, 74], [196, 178, 138])), snow: [11, 12].map(i => puff(i, [170, 184, 198], [246, 250, 255])),
    glow: [blob(64, [[0, "rgba(255,236,180,1)"], [.25, "rgba(255,176,70,.62)"], [.6, "rgba(255,96,20,.2)"], [1, "rgba(255,60,0,0)"]])], cold: [blob(64, [[0, "rgba(235,252,255,1)"], [.25, "rgba(124,232,255,.62)"], [.6, "rgba(60,150,255,.2)"], [1, "rgba(40,90,255,0)"]])], plus: [(() => { const c = make(16, 16), g = c.getContext("2d"); g.fillStyle = "rgba(12,40,22,.7)"; g.fillRect(4, 0, 8, 16); g.fillRect(0, 4, 16, 8); g.fillStyle = "#6BF09B"; g.fillRect(6, 2, 4, 12); g.fillRect(2, 6, 12, 4); return c; })()],
    spark: [blob(16, [[0, "rgba(255,250,220,1)"], [.4, "rgba(255,190,80,.9)"], [1, "rgba(255,120,20,0)"]])], shine: [(() => { const c = make(32, 32), g = c.getContext("2d"); g.translate(16, 16); for (const [a, b] of [[15, 1.6], [1.6, 15], [6, 6]]) { const q = g.createRadialGradient(0, 0, 0, 0, 0, 1); q.addColorStop(0, "rgba(255,250,214,1)"); q.addColorStop(1, "rgba(255,226,130,0)"); g.save(); g.scale(a, b); g.fillStyle = q; g.beginPath(); g.arc(0, 0, 1, 0, 7); g.fill(); g.restore(); } return c; })()],
    bit: [0, 1, 2, 3].map(i => { const r = root.CommandMaps.random(i + 40), c = make(12, 12), g = c.getContext("2d"); g.fillStyle = ["#3A3835", "#6B665C", "#4B4640", "#8D8778"][i]; g.beginPath(); for (let k = 0; k < 5; k++) { const a = k / 5 * 6.28, d = 3 + r() * 2.6; g.lineTo(6 + Math.cos(a) * d, 6 + Math.sin(a) * d); } g.fill(); return c; }),
    scorch: [0, 1, 2].map(i => { const r = root.CommandMaps.random(i + 60), c = make(128, 64), g = c.getContext("2d"); g.scale(1, .5); for (let k = 0; k < 40; k++) { const a = r() * 6.28, d = r() * r() * 44, x = 64 + Math.cos(a) * d, y = 64 + Math.sin(a) * d, s = 6 + r() * 16, q = g.createRadialGradient(x, y, 0, x, y, s); q.addColorStop(0, "rgba(18,14,10,.24)"); q.addColorStop(1, "rgba(18,14,10,0)"); g.fillStyle = q; g.fillRect(0, 0, 128, 128); } return c; }),
  };
  /** How each gun shoots. as: bullet, shell, rocket, bolt (lightning) or flame; n: how many, gap ms apart, spread px; l: ms in the air (+ a px); arc: how high; big: its flash; hit: its blast. */
  const GUN = {
    rifle: { as: "bullet", n: 3, gap: 65, spread: 13, l: 40, a: .28, big: 7 }, scout: { as: "bullet", n: 3, gap: 55, spread: 11, l: 40, a: .26, big: 9 }, ranger: { as: "bullet", n: 1, gap: 0, spread: 0, l: 30, a: .16, big: 12, long: .5 },
    light: { as: "shell", l: 40, a: .5, big: 19, hit: 9 }, turret: { as: "shell", l: 40, a: .5, big: 19, hit: 9 }, heavy: { as: "shell", l: 40, a: .5, big: 27, hit: 12 }, hunter: { as: "shell", l: 30, a: .34, big: 29, hit: 13 },
    bastion: { as: "shell", n: 2, gap: 80, spread: 9, l: 40, a: .5, big: 31, hit: 13 }, tower: { as: "shell", n: 2, gap: 80, spread: 9, l: 40, a: .42, big: 31, hit: 14 },
    artillery: { as: "lob", l: 420, a: .7, arc: 60, far: .16, big: 27, hit: 24, scar: true }, grenadier: { as: "lob", l: 300, a: .8, arc: 30, far: .1, big: 8, hit: 13 },
    rocket: { as: "rocket", l: 90, a: 1.25, arc: 9, big: 13, hit: 13 }, raider: { as: "rocket", n: 2, gap: 110, spread: 9, l: 80, a: 1.1, arc: 8, big: 13, hit: 12 }, barrage: { as: "rocket", n: 12, gap: 70, spread: 74, l: 360, a: .9, arc: 70, far: .16, big: 16, hit: 15, scar: true },
    shock: { as: "bolt", hit: 5 }, arc: { as: "bolt", hit: 7 }, burner: { as: "flame" },
  };
  const ADD = new Set(["glow", "spark", "shine", "fire", "cold"]);

  function create(o = {}) {
    let bits = [], shots = [], bolts = [], marks = [], tracks = [], rings = [], shake = 0; const soil = o.snow ? "snow" : "dust";
    /** k: picture; from x, y at height z; v: speed; s, S: size at the start and the end; l: how long (ms); a: how solid; w: weight. */
    function add(k, x, y, z, p) { if (bits.length < MOST) bits.push({ k, p: PIC[k][Math.floor(R() * PIC[k].length)], x, y, z, vx: 0, vy: 0, vz: 0, s: 10, S: 20, l: 500, a: 1, w: 0, drag: 0, turn: k === "shine" ? 0 : R() * 6.28, spin: k === "shine" ? 0 : (R() - .5) * 1.4, age: 0, add: ADD.has(k), ...p }); }
    const many = (n, f) => { for (let i = 0; i < n; i++) f(R() * 6.28, R(), i); };
    function sparks(x, y, z, n, v) { many(n, (a, r) => add("spark", x, y, z, { vx: Math.cos(a) * v * (.3 + r), vy: Math.sin(a) * v * .5 * (.3 + r), vz: v * (.3 + R() * .9), w: 260, s: 3 + r * 2, S: 1, l: 240 + r * 320 })); }
    function dust(x, y, size = 1, n = 1) { const [X, Y] = iso(x, y); many(n, (a, r) => add(soil, X + Math.cos(a) * 9 * size, Y + Math.sin(a) * 5 * size, 2, { vx: Math.cos(a) * 9, vy: Math.sin(a) * 4, vz: 7 + r * 7, s: 7 * size, S: 22 * size, l: 620 + r * 420, a: .3 })); }
    function smoke(x, y, z, size = 1, k = "smoke", a = .5) { add(k, x + (R() - .5) * 5 * size, y + (R() - .5) * 3, z, { vx: 5 + R() * 5, vy: -1, vz: 20 + R() * 9, s: 8 * size, S: 30 * size, l: 1500 + R() * 900, a }); }
    function flame(x, y, z, size = 1) { add("fire", x + (R() - .5) * 9 * size, y + (R() - .5) * 5, z, { vz: 22 + R() * 14, s: 13 * size, S: 4 * size, l: 340 + R() * 240, a: .85 }); if (R() < .4) smoke(x, y, z + 12, size); }
    function blast(x, y, z, r, mark = true) {
      add("glow", x, y, z, { s: r * 4.6, S: r * 2.4, l: 170, spin: 0 }); many(Math.round(5 + r * .3), (a, q) => add("fire", x + Math.cos(a) * r * .3, y + Math.sin(a) * r * .16, z, { vx: Math.cos(a) * r * 1.7 * q, vy: Math.sin(a) * r * .8 * q, vz: r * (.5 + R() * 1.3), drag: 3, s: r * (.7 + q * .5), S: r * 1.25, l: 260 + R() * 260 }));
      many(Math.round(4 + r * .24), (a, q) => add("smoke", x + Math.cos(a) * r * .4, y + Math.sin(a) * r * .2, z, { vx: Math.cos(a) * r * .8 * q + 5, vy: Math.sin(a) * r * .4 * q, vz: r * .7 + R() * 16, drag: 1.2, s: r * .8, S: r * 2.1, l: 800 + R() * 900, a: .62, wait: 60 + R() * 120 })); sparks(x, y, z, Math.round(4 + r * .34), 60 + r * 3);
      if (r > 13) { many(Math.round(r * .32), (a, q) => add("bit", x, y, z, { vx: Math.cos(a) * r * 3.2 * q, vy: Math.sin(a) * r * 1.6 * q, vz: 60 + R() * r * 4, w: 300, s: 4 + R() * r * .13, S: 3 + R() * 3, l: 900 + R() * 500, spin: (R() - .5) * 22, bounce: true })); rings.push({ x, y, r: r * 2.5, age: 0, l: 340 }); }
      if (mark) { marks.push({ p: PIC.scorch[Math.floor(R() * 3)], x, y, s: r * 3.8, age: 0, l: 45000, a: .95 }); if (marks.length > 90) marks.shift(); }
    }
    function impact(s) { if (s.as === "bullet") { sparks(s.X, s.Y, s.Z, 2, 46); if (R() < .4) add(soil, s.X, s.Y, s.Z, { s: 4, S: 11, l: 260, a: .4, vz: 14 }); return; } blast(s.X, s.Y, s.Z, s.G.hit, !!s.G.scar); }
    /** A lightning bolt between two places, in map pixels. */
    function bolt(x, y, z, X, Y, Z, w = 1) {
      const d = Math.hypot(X - x, Y - Z - y + z), n = Math.max(3, Math.round(d / 13)), line = () => { const l = [[x, y - z]]; for (let i = 1; i < n; i++) { const k = i / n; l.push([x + (X - x) * k + (R() - .5) * 15, y - z + (Y - Z - y + z) * k + (R() - .5) * 12]); } l.push([X, Y - Z]); return l; };
      bolts.push({ x: X, y: Y, lines: [line(), line()], age: 0, l: 190, w }); add("cold", x, y, z, { s: 30 * w, S: 12, l: 130, spin: 0 }); add("cold", X, Y, Z, { s: 44 * w, S: 16, l: 190, spin: 0 }); sparks(X, Y, Z, 4, 70);
    }
    /** A shot from (x, y, z) to (X, Y, Z), in map pixels; to: the places lightning jumps on to. */
    function shot(k, x, y, z, X, Y, Z, to) {
      const G = GUN[k] || GUN.light, d = Math.hypot(X - x, Y - y), a = Math.atan2(Y - y, X - x), n = G.n || 1;
      if (G.as === "bolt") { bolt(x, y, z, X, Y, Z); let p = [X, Y]; (to || []).forEach((q, i) => { const [f, t] = [p, q]; later(55 * (i + 1), () => bolt(f[0], f[1], 10, t[0], t[1], 10, .75)); p = q; }); return; }
      if (G.as === "flame") { many(4, (q, r, i) => { const t = .5 + R() * .3, w = (R() - .5) * 12; add("fire", x, y, z, { vx: (X - x + w) / t, vy: (Y - y + w * .5) / t, vz: (Z - z) / t + 6, s: 6, S: 25 + r * 12, l: t * 900, a: .8, wait: i * 40 }); }); if (R() < .5) later(420, () => smoke(X, Y, Z, .7, "smoke", .3)); if (R() < .1) marks.push({ p: PIC.scorch[0], x: X, y: Y, s: 40, age: 0, l: 16000, a: .6 }); return; }
      for (let i = 0; i < n; i++) { const s = n > 1 ? G.spread : 0; shots.push({ G, as: G.as, x, y, z, X: X + (R() - .5) * s * (n > 4 ? 1.7 : 1), Y: Y + (R() - .5) * s * (n > 4 ? .9 : .6), Z: n > 4 ? 3 : Z, age: -i * G.gap, l: G.l + d * G.a, arc: G.arc ? G.arc + d * (G.far || 0) : 0, last: 0 }); }
      const big = G.big, man = G.as === "bullet", rocket = G.as === "rocket"; for (let i = 0; i < (man ? 1 : n); i++) later(i * (G.gap || 0), () => {
        add("glow", x, y, z, { s: big * 1.9, S: big, l: man ? 60 : 110, spin: 0 }); if (man) return;
        many(3, (q, r) => add("fire", x, y, z, { vx: Math.cos(a) * (60 + r * 70), vy: Math.sin(a) * (60 + r * 70), drag: 5, s: big * .5, S: big * .2, l: 110 + r * 60 })); many(rocket ? n > 4 ? 2 : 4 : 3, (q, r) => add("steam", x, y, z, { vx: Math.cos(a) * 26 * (rocket ? -r : r), vy: Math.sin(a) * 26 * r, vz: 9, drag: 2, s: big * .5, S: big * 1.4, l: 420 + r * 400, a: .42 }));
      });
    }
    /** A medic's help: a green plus rises. */
    const heal = (x, y, z) => add("plus", x + (R() - .5) * 14, y, z, { vz: 17, s: 8, S: 8, l: 800, a: .95, spin: 0, turn: 0 });
    /** Something is destroyed. size: how wide, in tiles. */
    function boom(x, y, size, near) {
      const [X, Y] = iso(x, y); if (size < .3) { many(3, (a, r) => add(soil, X, Y, 6, { vx: Math.cos(a) * 14, vy: Math.sin(a) * 7, vz: 12 * r, s: 7, S: 17, l: 400 })); return; }
      if (size < 1) { blast(X, Y, 10, 24); if (near) shake = Math.max(shake, 2.5); return; }
      blast(X, Y, 16, 24 + size * 9); for (let i = 0; i < 3 + size * 2; i++) later(90 + i * 95 + R() * 60, () => { const q = (R() - .5) * size * .9, p = (R() - .5) * size * .9, [a, b] = iso(x + q, y + p); blast(a, b, 6 + R() * 22, 15 + R() * 14); }); for (let i = 0; i < 16; i++) later(500 + i * 170, () => smoke(X + (R() - .5) * size * 30, Y + (R() - .5) * size * 14, 6, 1.6)); if (near) shake = Math.max(shake, 5 + size);
    }
    let queue = []; const later = (ms, f) => queue.push({ ms, f });
    function wreck(pic, x, y) { marks.push({ pic, x, y, age: 0, l: 9000, a: 1 }); if (marks.length > 90) marks.shift(); }
    function track(x, y, dx, dy, w) { const [a, b] = iso(-dy * w, dx * w), [c, d] = iso(dx * .13, dy * .13), [X, Y] = iso(x, y); tracks.push([X, Y, a, b, c, d, 0]); if (tracks.length > 700) tracks.splice(0, 60); }

    function step(dt) {
      const s = dt / 1000; shake = Math.max(0, shake - dt * .017); const due = queue.filter(q => (q.ms -= dt) <= 0); if (due.length) { queue = queue.filter(q => q.ms > 0); for (const q of due) q.f(); }
      let n = 0; for (const p of bits) { if (p.wait > 0) { p.wait -= dt; bits[n++] = p; continue; } p.age += dt; if (p.age >= p.l) continue; const f = p.drag ? Math.exp(-p.drag * s) : 1; p.vx *= f; p.vy *= f; if (p.drag) p.vz *= f; p.vz -= p.w * s; p.x += p.vx * s; p.y += p.vy * s; p.z += p.vz * s; if (p.z < 0 && p.w) { p.z = 0; if (p.bounce) { p.vz = -p.vz * .34; p.vx *= .5; p.vy *= .5; p.spin *= .4; } else p.vz = 0; } p.turn += p.spin * s; bits[n++] = p; } bits.length = n;
      const landed = []; shots = shots.filter(q => { q.age += dt; if (q.age >= q.l) { landed.push(q); return false; } if (q.age > 0 && (q.as === "rocket" || q.as === "lob") && q.age - q.last > (q.G.n > 4 ? 26 : 14)) { q.last = q.age; const [x, y] = place(q, q.age / q.l); add("steam", x, y, 0, { s: q.as === "rocket" ? 5 : 4, S: q.as === "rocket" ? 15 : 10, l: 420 + R() * 220, a: q.as === "rocket" ? .5 : .28, vz: 3 }); } return true; }); for (const q of landed) impact(q);
      for (const l of [marks, rings, bolts]) for (let i = l.length - 1; i >= 0; i--) if ((l[i].age += dt) >= l[i].l) l.splice(i, 1); let k = 0; for (const t of tracks) if ((t[6] += dt) < 14000) tracks[k++] = t; tracks.length = k;
    }
    const place = (q, k) => [q.x + (q.X - q.x) * k, q.y - q.z + (q.Y - q.Z - q.y + q.z) * k - Math.sin(k * Math.PI) * q.arc];
    /** What lies on the ground, under everyone. on(x, y): is that place in view. */
    function under(g, on) {
      g.lineCap = "butt"; g.lineWidth = 3.2; for (let b = 0; b < 4; b++) { g.beginPath(); let any = false; for (const t of tracks) { if (Math.min(3, Math.floor(t[6] / 3500)) !== b || !on(t[0], t[1])) continue; any = true; for (const s of [-1, 1]) { const x = t[0] + t[2] * s, y = t[1] + t[3] * s; g.moveTo(x - t[4], y - t[5]); g.lineTo(x + t[4], y + t[5]); } } if (any) { g.strokeStyle = `rgba(30,24,14,${[.26, .19, .12, .055][b]})`; g.stroke(); } }
      for (const m of marks) { if (!on(m.x, m.y)) continue; g.globalAlpha = m.a * Math.min(1, (m.l - m.age) / m.l * 3); if (m.pic) m.pic(g, m.x, m.y); else g.drawImage(m.p, m.x - m.s / 2, m.y - m.s / 4, m.s, m.s / 2); } g.globalAlpha = 1;
      for (const r of rings) { const k = r.age / r.l; g.globalAlpha = (1 - k) * .55; g.strokeStyle = "#FFE9BD"; g.lineWidth = 5 * (1 - k) + .6; g.beginPath(); g.ellipse(r.x, r.y, r.r * Math.sqrt(k), r.r * Math.sqrt(k) / 2, 0, 0, 7); g.stroke(); } g.globalAlpha = 1;
    }
    /** What flies, over everyone. */
    function over(g, on) {
      for (const lit of [false, true]) {
        g.globalCompositeOperation = lit ? "lighter" : "source-over";
        for (const p of bits) { if (p.add !== lit || p.wait > 0 || !on(p.x, p.y)) continue; const k = p.age / p.l, s = p.s + (p.S - p.s) * Math.sqrt(k), y = p.y - p.z; g.globalAlpha = p.a * (p.k === "bit" ? Math.min(1, (1 - k) * 5) : p.k === "shine" ? Math.sin(k * Math.PI) : (k < .12 && !lit ? k / .12 : 1) * (1 - k)); if (p.k === "smoke" || p.k === "dust" || p.k === "steam" || p.k === "bit" || p.k === "fire" || p.k === "snow") { const c = Math.cos(p.turn) * s / 2, n = Math.sin(p.turn) * s / 2; g.save(); g.transform(c, n, -n, c, p.x, y); g.drawImage(p.p, -1, -1, 2, 2); g.restore(); } else g.drawImage(p.p, p.x - s / 2, y - s / 2, s, s); }
        if (lit) for (const q of shots) {
          if (q.age < 0) continue; const k = q.age / q.l, [x, y] = place(q, k), [X, Y] = place(q, Math.max(0, k - (q.as === "bullet" ? q.G.long || .22 : q.as === "lob" ? .03 : q.G.n > 4 ? .05 : .16))); if (!on(x, y)) continue; g.globalAlpha = 1; g.lineCap = "round";
          for (const [w, c] of q.as === "bullet" ? [[q.G.long ? 1.9 : 1.3, "rgba(255,214,120,.85)"]] : [[7, "rgba(255,120,30,.28)"], [3.4, "rgba(255,186,84,.8)"], [1.4, "#FFF6DC"]]) { g.strokeStyle = c; g.lineWidth = w; g.beginPath(); g.moveTo(X, Y); g.lineTo(x, y); g.stroke(); } if (q.as !== "bullet") g.drawImage(PIC.glow[0], x - 9, y - 9, 18, 18);
        }
        if (lit) for (const b of bolts) { if (!on(b.x, b.y)) continue; g.lineCap = g.lineJoin = "round"; g.globalAlpha = 1 - b.age / b.l; const pts = b.lines[Math.floor(b.age / 60) % 2]; for (const [w, c] of [[9, "rgba(60,150,255,.25)"], [3.6, "rgba(124,232,255,.75)"], [1.4, "#F2FDFF"]]) { g.strokeStyle = c; g.lineWidth = w * b.w; g.beginPath(); pts.forEach(([x, y], i) => i ? g.lineTo(x, y) : g.moveTo(x, y)); g.stroke(); } }
      }
      g.globalAlpha = 1; g.globalCompositeOperation = "source-over";
    }
    return { step, under, over, shot, heal, boom, dust, smoke, flame, sparks, wreck, track, shine: (x, y, z) => add("shine", x, y, z, { s: 5 + R() * 8, S: 13, l: 650 }), glint: (x, y, z) => add("glow", x, y, z, { s: 9, S: 9, l: 120, a: .7, spin: 0 }), get shake() { return shake; }, get count() { return bits.length + shots.length; } };
  }
  root.CommandFx = { create };
})(self);
