// Bug Swarm's drawing: every bug kind, the developers, the map's trees, rocks, mountains, bushes, grass, flowers and
// ponds, the ground, story points, shots, enemy fire, splats and the vignette. Every colour comes from Crew's theme
// (theme(C) with the page's --crew-* colours), mixed here: nothing is a fixed colour. What doesn't change from frame
// to frame (a bug kind at a size and leg step, a tree, a gem) is drawn once into a small canvas and reused.
// Loaded by index.html (window.BugSwarmArt).
(function (root, make) { root.BugSwarmArt = make(); })(self, function () {
  let P = {}, isDark = true, res = 1, K = 1, OX = 0, OY = 0, reduce = false;
  const cache = new Map();

  // ---------- colours: read any CSS colour once, mix them as numbers
  const norm = document.createElement("canvas").getContext("2d");
  const rgbs = new Map();
  function rgb(c) {
    let v = rgbs.get(c);
    if (v) return v;
    norm.fillStyle = "rgb(128,128,128)"; norm.fillStyle = c || "gray";
    const s = String(norm.fillStyle);
    if (s[0] === "#") v = [parseInt(s.slice(1, 3), 16), parseInt(s.slice(3, 5), 16), parseInt(s.slice(5, 7), 16)];
    else { const m = s.match(/[\d.]+/g) || [128, 128, 128]; v = [+m[0], +m[1], +m[2]]; }
    rgbs.set(c, v);
    return v;
  }
  /** a mixed toward b by t (0..1). */
  function mix(a, b, t) { const A = rgb(a), B = rgb(b); return `rgb(${Math.round(A[0] + (B[0] - A[0]) * t)},${Math.round(A[1] + (B[1] - A[1]) * t)},${Math.round(A[2] + (B[2] - A[2]) * t)})`; }
  function alpha(c, a) { const A = rgb(c); return `rgba(${A[0]},${A[1]},${A[2]},${Math.max(0, Math.min(1, a))})`; }
  const lum = c => { const A = rgb(c); return (0.299 * A[0] + 0.587 * A[1] + 0.114 * A[2]) / 255; };

  /** Takes the page's colours (index.html readTheme) and makes the game's palette from them. */
  function theme(C) {
    rgbs.clear(); cache.clear(); pattern = null; vig = null;
    isDark = lum(C.page || "black") < 0.5;
    const light = isDark ? C.text : C.page, dark = isDark ? C.page : C.text;
    // The game world has its own colours, not the theme's: real greens, browns, stone and water, and a bright colour
    // for each kind of bug and story point. A touch darker on a dark page so they don't glare; the interface (cards,
    // text, buttons) keeps the theme's.
    const nat = c => isDark ? mix(c, dark, 0.1) : c, nats = list => list.map(nat);
    const brown = nat("rgb(112,72,40)");
    P = {
      ...C, light, dark, brown,
      shadow: alpha(dark, isDark ? 0.4 : 0.12),
      leaf: nats(["rgb(30,84,42)", "rgb(48,124,52)", "rgb(82,166,62)", "rgb(156,212,104)"]),
      autumn: nats(["rgb(138,58,26)", "rgb(196,96,34)", "rgb(232,150,46)", "rgb(250,206,112)"]),
      pine: nats(["rgb(18,62,48)", "rgb(28,98,68)", "rgb(54,138,90)"]),
      blossom: nats(["rgb(150,58,104)", "rgb(212,96,152)", "rgb(244,150,192)", "rgb(255,212,232)"]),
      gold: nats(["rgb(150,104,20)", "rgb(212,160,30)", "rgb(246,206,64)", "rgb(255,236,150)"]),
      // rocks and mountains come in four stones: grey, sandstone, slate and rust
      stones: [
        ["rgb(86,78,72)", "rgb(128,118,106)", "rgb(170,160,146)", "rgb(214,206,194)"],
        ["rgb(122,90,58)", "rgb(176,136,90)", "rgb(214,178,128)", "rgb(240,218,178)"],
        ["rgb(58,70,98)", "rgb(90,106,140)", "rgb(132,150,184)", "rgb(186,200,226)"],
        ["rgb(112,60,46)", "rgb(164,92,64)", "rgb(204,132,96)", "rgb(234,184,152)"],
      ].map(nats),
      snow: "rgb(244,248,252)",
      water: nats(["rgb(24,84,142)", "rgb(48,138,204)", "rgb(146,212,246)"]),
      // the ground under each area of the map, and what grows on it
      soil: { grass: "rgb(84,140,56)", forest: "rgb(30,104,58)", meadow: "rgb(150,184,60)", rocky: "rgb(160,116,72)" },
      petals: ["rgb(240,96,150)", "rgb(250,250,250)", "rgb(176,128,246)", "rgb(230,90,220)"],
      fruit: ["rgb(220,52,48)", "rgb(250,170,50)"],
      // story points by size: blue, green, gold
      gems: nats(["rgb(64,168,255)", "rgb(70,214,110)", "rgb(255,196,48)"]),
    };
    const pop = c => isDark ? c : mix(c, dark, 0.12);
    P.stone = P.stones[0];
    P.bug = {
      swarm: pop("rgb(232,70,70)"), race: pop("rgb(255,128,40)"), flaky: pop("rgb(246,196,40)"), loop: pop("rgb(56,182,255)"),
      conflict: pop("rgb(178,98,250)"), nullptr: pop("rgb(150,164,184)"), heisen: pop("rgb(112,120,255)"), leak: pop("rgb(44,206,196)"),
      deadlock: pop("rgb(138,120,104)"), creep: pop("rgb(118,206,64)"), shard: pop("rgb(236,84,200)"), miniboss: pop("rgb(255,150,36)"), boss: pop("rgb(222,36,64)"),
    };
    // each power-up's colour (icon)
    P.power = {
      linter: "rgb(70,150,255)", tests: "rgb(60,200,110)", review: "rgb(170,116,250)", duck: "rgb(250,200,40)", deploy: "rgb(244,120,48)",
      migration: "rgb(36,196,186)", pager: "rgb(64,214,246)", coffee: "rgb(196,124,72)", desk: "rgb(255,146,96)", monitor: "rgb(130,160,255)",
      docs: "rgb(236,108,196)", owners: "rgb(240,72,88)", heal: "rgb(76,210,128)", star: "rgb(255,204,56)",
      retry: "rgb(150,226,60)", gc: "rgb(196,170,84)", breakpoint: "rgb(232,44,64)", coverage: "rgb(112,112,246)", health: "rgb(96,226,186)", balancer: "rgb(150,172,196)",
      pizza: "rgb(255,164,52)", sync: "rgb(176,124,255)", hotfix: "rgb(255,86,70)", freeze: "rgb(120,214,255)",
      growth: "rgb(96,214,140)", coin: "rgb(255,196,60)", cards: "rgb(110,160,255)",
      crit: "rgb(255,92,92)", brutal: "rgb(232,64,96)", execute: "rgb(255,120,80)", apex: "rgb(255,200,70)", scope: "rgb(90,200,255)",
      knock: "rgb(255,150,60)", affliction: "rgb(170,120,255)", pierce: "rgb(80,220,200)", ricochet: "rgb(120,230,120)",
      barrier: "rgb(100,180,255)", evasion: "rgb(180,200,255)", thorns: "rgb(120,200,90)", mercy: "rgb(255,80,80)",
      impulse: "rgb(255,220,80)", spoils: "rgb(100,230,210)", jackpot: "rgb(255,170,60)", headstart: "rgb(120,220,140)",
      toolbox: "rgb(200,160,110)", allround: "rgb(255,210,90)", quester: "rgb(110,210,255)", crunch: "rgb(255,110,60)",
    };
    P.dev = { frontend: C.accent, backend: C.ok, qa: C.review, devops: C.warn, lead: mix(C.bad, C.review, 0.4) }; // the lead: rose, apart from the frontend's blue
  }

  /** The frame's transform (world → screen: x · k + ox) and settings. */
  function begin(o) { K = o.k; OX = o.ox; OY = o.oy; reduce = !!o.reduce; res = Math.max(1, Math.ceil(K * 4) / 4); }
  function world(c) { c.setTransform(K, 0, 0, K, OX, OY); }

  /** A cached drawing: box (x0, y0, x1, y1) in world units around its anchor, drawn once by fn at this zoom. */
  function sprite(key, x0, y0, x1, y1, fn) {
    const id = key + "|" + res;
    let s = cache.get(id);
    if (!s) {
      if (cache.size > 2500) cache.clear();
      const w = Math.max(2, Math.ceil((x1 - x0) * res)), h = Math.max(2, Math.ceil((y1 - y0) * res));
      const cv = document.createElement("canvas"); cv.width = w; cv.height = h;
      const c = cv.getContext("2d");
      c.setTransform(res, 0, 0, res, -x0 * res, -y0 * res);
      fn(c);
      s = { cv, x0, y0, w: x1 - x0, h: y1 - y0 };
      cache.set(id, s);
    }
    return s;
  }
  function put(c, s, x, y, rot, a) {
    if (a !== undefined) c.globalAlpha = a;
    if (rot) {
      const co = Math.cos(rot) * K, si = Math.sin(rot) * K;
      c.setTransform(co, si, -si, co, OX + K * x, OY + K * y);
      c.drawImage(s.cv, s.x0, s.y0, s.w, s.h);
      world(c);
    } else c.drawImage(s.cv, x + s.x0, y + s.y0, s.w, s.h);
    if (a !== undefined) c.globalAlpha = 1;
  }
  const glow = (c, x, y, r, col, a) => {
    const g = c.createRadialGradient(x, y, 0, x, y, r);
    g.addColorStop(0, alpha(col, a)); g.addColorStop(1, alpha(col, 0));
    c.fillStyle = g; c.beginPath(); c.arc(x, y, r, 0, Math.PI * 2); c.fill();
  };
  // a small seeded random for shapes that vary by a number
  const rnd = seed => { let s = (seed * 2654435761) >>> 0 || 1; return () => { s ^= s << 13; s >>>= 0; s ^= s >>> 17; s ^= s << 5; s >>>= 0; return s / 4294967296; }; };

  // ---------- bugs (drawn facing up: the caller turns them)
  function legs(c, r, frame, col, pairs, reach) {
    const sw = [0, 1, 0, -1][frame] * r * 0.24;
    c.strokeStyle = col; c.lineWidth = Math.max(1.1, r * 0.12); c.lineCap = "round"; c.lineJoin = "round";
    c.beginPath();
    for (let i = 0; i < pairs; i++) {
      const ly = (i - (pairs - 1) / 2) * r * (pairs > 3 ? 0.4 : 0.5), s = i % 2 ? sw : -sw;
      c.moveTo(-r * 0.3, ly); c.lineTo(-r * 0.78, ly + s - r * 0.12); c.lineTo(-r * reach, ly + s + r * 0.14);
      c.moveTo(r * 0.3, ly); c.lineTo(r * 0.78, ly - s - r * 0.12); c.lineTo(r * reach, ly - s + r * 0.14);
    }
    c.stroke();
  }
  function feelers(c, r, col, len, spread) {
    c.strokeStyle = col; c.lineWidth = Math.max(1, r * 0.08); c.lineCap = "round";
    c.beginPath();
    c.moveTo(-r * 0.15, -r * 0.9); c.quadraticCurveTo(-r * spread * 0.5, -r * (0.9 + len * 0.6), -r * spread, -r * (0.9 + len));
    c.moveTo(r * 0.15, -r * 0.9); c.quadraticCurveTo(r * spread * 0.5, -r * (0.9 + len * 0.6), r * spread, -r * (0.9 + len));
    c.stroke();
  }
  function shell(c, rx, ry, cy, col) {
    const g = c.createRadialGradient(-rx * 0.35, cy - ry * 0.45, rx * 0.05, 0, cy, Math.max(rx, ry) * 1.1);
    g.addColorStop(0, mix(col, P.light, 0.4)); g.addColorStop(0.45, col); g.addColorStop(1, mix(col, P.dark, 0.4));
    c.fillStyle = g; c.beginPath(); c.ellipse(0, cy, rx, ry, 0, 0, Math.PI * 2); c.fill();
    c.strokeStyle = mix(col, P.dark, 0.55); c.lineWidth = Math.max(0.8, rx * 0.09); c.stroke();
  }
  function head(c, r, col, y, w, h) {
    c.fillStyle = mix(col, P.dark, 0.55); c.beginPath(); c.ellipse(0, y, r * w, r * h, 0, 0, Math.PI * 2); c.fill();
  }
  function eyes(c, r, y, gap, size, col) {
    c.fillStyle = col || P.light;
    c.beginPath(); c.arc(-r * gap, y, r * size, 0, Math.PI * 2); c.arc(r * gap, y, r * size, 0, Math.PI * 2); c.fill();
  }
  function seam(c, r, y0, y1, col) { c.strokeStyle = mix(col, P.dark, 0.5); c.lineWidth = Math.max(0.8, r * 0.07); c.beginPath(); c.moveTo(0, r * y0); c.lineTo(0, r * y1); c.stroke(); }
  function halves(c, rx, ry, cy, left, right) {
    shell(c, rx, ry, cy, left);
    c.save(); c.beginPath(); c.rect(0, cy - ry - 2, rx + 2, ry * 2 + 4); c.clip(); shell(c, rx, ry, cy, right); c.restore();
  }

  function bugBody(c, kind, r, frame, col) {
    const dk = mix(col, P.dark, 0.6);
    if (kind === "swarm" || kind === "shard") {
      legs(c, r, frame, dk, 3, 1.05); feelers(c, r, dk, 0.5, 0.55);
      shell(c, r * 0.62, r * 0.8, r * 0.15, col); seam(c, r, -0.4, 0.92, col);
      c.fillStyle = mix(col, P.dark, 0.3); c.beginPath(); c.arc(-r * 0.3, r * 0.3, r * 0.12, 0, 7); c.arc(r * 0.28, r * 0.05, r * 0.1, 0, 7); c.fill();
      head(c, r, col, -r * 0.72, 0.38, 0.3); eyes(c, r, -r * 0.8, 0.17, 0.08);
      if (kind === "shard") { c.strokeStyle = P.light; c.lineWidth = r * 0.1; c.beginPath(); c.moveTo(-r * 0.4, r * 0.5); c.lineTo(-r * 0.1, r * 0.25); c.lineTo(r * 0.2, r * 0.55); c.stroke(); }
    } else if (kind === "race") {
      legs(c, r, frame, dk, 3, 0.95);
      c.strokeStyle = dk; c.lineWidth = Math.max(1, r * 0.08); c.beginPath();
      c.moveTo(-r * 0.12, -r * 1.1); c.quadraticCurveTo(-r * 0.6, -r * 1.3, -r * 0.95, -r * 0.6);
      c.moveTo(r * 0.12, -r * 1.1); c.quadraticCurveTo(r * 0.6, -r * 1.3, r * 0.95, -r * 0.6); c.stroke();
      shell(c, r * 0.45, r * 1.02, r * 0.1, col);
      c.strokeStyle = alpha(P.light, 0.75); c.lineWidth = r * 0.13; c.lineCap = "round"; c.beginPath();
      for (let i = 0; i < 3; i++) { const y = r * (0.0 + i * 0.32); c.moveTo(-r * 0.3, y + r * 0.12); c.lineTo(0, y - r * 0.05); c.lineTo(r * 0.3, y + r * 0.12); }
      c.stroke();
      c.fillStyle = mix(col, P.dark, 0.55); c.beginPath(); c.moveTo(0, -r * 1.25); c.lineTo(r * 0.3, -r * 0.8); c.lineTo(-r * 0.3, -r * 0.8); c.closePath(); c.fill();
      eyes(c, r, -r * 0.9, 0.12, 0.07);
    } else if (kind === "flaky") {
      legs(c, r, frame, dk, 3, 1.05); feelers(c, r, dk, 0.5, 0.55);
      halves(c, r * 0.64, r * 0.8, r * 0.15, P.ok, P.bad);
      c.strokeStyle = col; c.lineWidth = r * 0.14; c.beginPath(); c.ellipse(0, r * 0.15, r * 0.68, r * 0.84, 0, 0, 7); c.stroke();
      c.strokeStyle = P.light; c.lineWidth = r * 0.11; c.lineCap = "round"; c.beginPath();
      c.moveTo(-r * 0.42, r * 0.15); c.lineTo(-r * 0.28, r * 0.32); c.lineTo(-r * 0.1, r * 0.0);
      c.moveTo(r * 0.12, r * 0.02); c.lineTo(r * 0.38, r * 0.3); c.moveTo(r * 0.38, r * 0.02); c.lineTo(r * 0.12, r * 0.3); c.stroke();
      head(c, r, col, -r * 0.72, 0.36, 0.28); eyes(c, r, -r * 0.8, 0.16, 0.07);
    } else if (kind === "loop") {
      c.fillStyle = mix(col, P.dark, 0.35); c.beginPath(); c.ellipse(0, r * 0.05, r * 0.55, r * 1.0, 0, 0, 7); c.fill();
      c.strokeStyle = dk; c.lineWidth = Math.max(1, r * 0.08); c.beginPath(); c.moveTo(-r * 0.15, -r * 0.85); c.lineTo(-r * 0.3, -r * 1.25); c.moveTo(r * 0.15, -r * 0.85); c.lineTo(r * 0.3, -r * 1.25); c.stroke();
      eyes(c, r, -r * 1.25, 0.3, 0.1);
      shell(c, r * 0.78, r * 0.78, r * 0.18, col);
      c.strokeStyle = mix(col, P.dark, 0.55); c.lineWidth = Math.max(1, r * 0.12); c.lineCap = "round"; c.beginPath();
      for (let a = 0; a <= Math.PI * 4.2; a += 0.2) { const d = r * (0.08 + a / (Math.PI * 4.2) * 0.6), x = Math.cos(a) * d, y = r * 0.18 + Math.sin(a) * d; a ? c.lineTo(x, y) : c.moveTo(x, y); }
      c.stroke();
    } else if (kind === "conflict") {
      legs(c, r, frame, mix(P.review, P.dark, 0.6), 3, 1.05); feelers(c, r, mix(P.review, P.dark, 0.6), 0.45, 0.6);
      halves(c, r * 0.66, r * 0.82, r * 0.15, P.review, P.bad);
      c.strokeStyle = P.light; c.lineWidth = r * 0.1; c.lineJoin = "round"; c.beginPath();
      for (let i = 0; i <= 6; i++) { const y = r * (-0.55 + i * 0.25), x = i % 2 ? r * 0.1 : -r * 0.1; i ? c.lineTo(x, y) : c.moveTo(x, y); }
      c.stroke();
      head(c, r, P.review, -r * 0.75, 0.38, 0.28); eyes(c, r, -r * 0.82, 0.17, 0.08);
    } else if (kind === "nullptr") {
      legs(c, r, frame, dk, 3, 1.0);
      shell(c, r * 0.72, r * 0.75, r * 0.12, col);
      c.fillStyle = P.dark; c.beginPath(); c.arc(0, -r * 0.2, r * 0.42, 0, 7); c.fill();
      c.strokeStyle = P.light; c.lineWidth = r * 0.1; c.beginPath(); c.arc(0, -r * 0.2, r * 0.3, 0, 7); c.stroke();
      c.strokeStyle = P.bad; c.lineWidth = r * 0.11; c.lineCap = "round"; c.beginPath(); c.moveTo(-r * 0.32, r * 0.1); c.lineTo(r * 0.32, -r * 0.5); c.stroke();
      c.fillStyle = mix(col, P.dark, 0.5); c.fillRect(-r * 0.1, -r * 1.05, r * 0.2, r * 0.45);
    } else if (kind === "heisen") {
      legs(c, r, frame, alpha(dk, 0.7), 3, 1.05);
      c.globalAlpha = 0.3; shell(c, r * 0.62, r * 0.8, r * 0.15 - r * 0.25, col); shell(c, r * 0.62, r * 0.8, r * 0.15 + r * 0.25, col);
      c.globalAlpha = 0.85; shell(c, r * 0.62, r * 0.8, r * 0.15, col); c.globalAlpha = 1;
      c.fillStyle = P.light; c.font = `800 ${Math.round(r * 1.05)}px "Segoe UI", system-ui, sans-serif`; c.textAlign = "center"; c.textBaseline = "middle";
      c.save(); c.translate(0, r * 0.18); c.rotate(Math.PI / 2); c.fillText("?", 0, 0); c.restore();
      head(c, r, col, -r * 0.72, 0.36, 0.28); eyes(c, r, -r * 0.8, 0.16, 0.08);
    } else if (kind === "leak") {
      const wob = 1 + [0, 0.05, 0, -0.05][frame];
      c.save(); c.scale(wob, 2 - wob);
      const g = c.createRadialGradient(-r * 0.25, -r * 0.3, r * 0.1, 0, 0, r * 1.1);
      g.addColorStop(0, mix(col, P.light, 0.45)); g.addColorStop(0.5, col); g.addColorStop(1, mix(col, P.dark, 0.35));
      c.fillStyle = g; c.beginPath();
      c.moveTo(0, r * 1.15); c.bezierCurveTo(r * 0.55, r * 0.75, r * 0.85, r * 0.25, r * 0.78, -r * 0.2);
      c.arc(0, -r * 0.2, r * 0.78, 0, Math.PI, true); c.bezierCurveTo(-r * 0.85, r * 0.25, -r * 0.55, r * 0.75, 0, r * 1.15); c.fill();
      c.strokeStyle = mix(col, P.dark, 0.5); c.lineWidth = r * 0.08; c.stroke();
      c.fillStyle = alpha(P.light, 0.55); c.beginPath(); c.arc(r * 0.25, r * 0.15, r * 0.14, 0, 7); c.arc(-r * 0.15, r * 0.45, r * 0.09, 0, 7); c.arc(r * 0.05, -r * 0.05, r * 0.07, 0, 7); c.fill();
      c.restore();
      eyes(c, r, -r * 0.55, 0.22, 0.11, P.dark); eyes(c, r, -r * 0.58, 0.22, 0.045, P.light);
    } else if (kind === "deadlock") {
      legs(c, r, frame, dk, 3, 0.9);
      const g = c.createLinearGradient(-r, -r, r, r); g.addColorStop(0, mix(col, P.light, 0.3)); g.addColorStop(1, mix(col, P.dark, 0.45));
      c.fillStyle = g; c.beginPath();
      for (let i = 0; i < 8; i++) { const a = (i / 8) * Math.PI * 2 + Math.PI / 8; c.lineTo(Math.cos(a) * r * 0.82, r * 0.08 + Math.sin(a) * r * 0.9); }
      c.closePath(); c.fill(); c.strokeStyle = mix(col, P.dark, 0.6); c.lineWidth = r * 0.09; c.stroke();
      c.beginPath(); c.moveTo(-r * 0.75, -r * 0.2); c.lineTo(r * 0.75, -r * 0.2); c.moveTo(-r * 0.75, r * 0.45); c.lineTo(r * 0.75, r * 0.45); c.lineWidth = r * 0.06; c.stroke();
      c.strokeStyle = P.warn; c.lineWidth = r * 0.11; c.beginPath(); c.arc(0, r * 0.05, r * 0.2, Math.PI, 0); c.stroke();
      c.fillStyle = P.warn; c.beginPath(); c.roundRect(-r * 0.3, r * 0.05, r * 0.6, r * 0.42, r * 0.08); c.fill();
      c.fillStyle = P.dark; c.beginPath(); c.arc(0, r * 0.22, r * 0.07, 0, 7); c.fill();
      head(c, r, col, -r * 0.88, 0.32, 0.2); eyes(c, r, -r * 0.92, 0.14, 0.06, P.bad);
    } else if (kind === "creep") {
      legs(c, r, frame, dk, 4, 1.0); feelers(c, r, dk, 0.4, 0.5);
      shell(c, r * 0.6, r * 0.42, r * 0.62, col); shell(c, r * 0.72, r * 0.45, r * 0.12, col); shell(c, r * 0.55, r * 0.35, -r * 0.42, col);
      c.fillStyle = mix(col, P.light, 0.5); c.strokeStyle = mix(col, P.dark, 0.4); c.lineWidth = r * 0.05;
      for (const [x, y, s] of [[-0.3, 0.1, 0.18], [0.28, 0.2, 0.16], [0, 0.6, 0.15], [0.05, -0.15, 0.12]]) { c.beginPath(); c.arc(r * x, r * y, r * s, 0, 7); c.fill(); c.stroke(); }
      head(c, r, col, -r * 0.82, 0.3, 0.22); eyes(c, r, -r * 0.88, 0.14, 0.06);
    } else if (kind === "miniboss") {
      legs(c, r, frame, dk, 3, 1.1);
      c.strokeStyle = mix(col, P.dark, 0.5); c.lineWidth = r * 0.12; c.lineCap = "round"; c.beginPath();
      c.moveTo(-r * 0.2, -r * 0.95); c.quadraticCurveTo(-r * 0.55, -r * 1.25, -r * 0.2, -r * 1.45);
      c.moveTo(r * 0.2, -r * 0.95); c.quadraticCurveTo(r * 0.55, -r * 1.25, r * 0.2, -r * 1.45); c.stroke();
      shell(c, r * 0.7, r * 0.86, r * 0.12, col); seam(c, r, -0.3, 0.95, col);
      c.strokeStyle = mix(col, P.dark, 0.4); c.lineWidth = r * 0.05; c.beginPath(); c.ellipse(0, r * 0.12, r * 0.55, r * 0.7, 0, 0.3, Math.PI - 0.3); c.stroke();
      c.fillStyle = alpha(P.dark, 0.55); c.beginPath(); c.roundRect(-r * 0.3, -r * 0.05, r * 0.6, r * 0.6, r * 0.12); c.fill();
      c.strokeStyle = P.light; c.lineWidth = r * 0.09; c.lineJoin = "round"; c.beginPath(); c.moveTo(-r * 0.15, r * 0.25); c.lineTo(-r * 0.02, r * 0.4); c.lineTo(r * 0.18, r * 0.1); c.stroke();
      head(c, r, col, -r * 0.8, 0.4, 0.28); eyes(c, r, -r * 0.86, 0.18, 0.08, P.bad);
    } else if (kind === "boss") {
      legs(c, r, frame, dk, 4, 1.12);
      c.fillStyle = mix(col, P.dark, 0.45);
      for (let i = 0; i < 5; i++) { const a = -Math.PI / 2 + (i - 2) * 0.42, x = Math.cos(a) * r * 0.55, y = -r * 0.62 + Math.sin(a) * r * 0.32; c.beginPath(); c.moveTo(x - r * 0.1, y); c.lineTo(x + Math.cos(a) * r * 0.35, y + Math.sin(a) * r * 0.45); c.lineTo(x + r * 0.1, y); c.fill(); }
      shell(c, r * 0.74, r * 0.86, r * 0.15, col);
      c.strokeStyle = mix(col, P.dark, 0.45); c.lineWidth = r * 0.04;
      for (let i = 1; i <= 2; i++) { c.beginPath(); c.ellipse(0, r * 0.15, r * 0.74 * i / 3, r * 0.86 * i / 3 + r * 0.25, 0, 0, 7); c.stroke(); }
      c.fillStyle = P.review; c.strokeStyle = P.light; c.lineWidth = r * 0.05; c.lineJoin = "round"; c.beginPath();
      c.moveTo(r * 0.08, -r * 0.3); c.lineTo(-r * 0.25, r * 0.22); c.lineTo(-r * 0.02, r * 0.22); c.lineTo(-r * 0.1, r * 0.62); c.lineTo(r * 0.25, r * 0.05); c.lineTo(r * 0.02, r * 0.05); c.closePath(); c.fill(); c.stroke();
      head(c, r, col, -r * 0.72, 0.42, 0.26);
      eyes(c, r, -r * 0.78, 0.15, 0.06, P.warn); eyes(c, r, -r * 0.68, 0.28, 0.05, P.warn);
    } else bugBody(c, "swarm", r, frame, col);
  }

  /** A bug of the swarm, facing a (radians), cached by kind, size and leg step; hit flashes it, blink fades it. */
  function bug(c, b, a, t) {
    const col = P.bug[b.kind] || P.bad, r = Math.max(4, Math.round(b.r)), frame = Math.floor((t * (b.kind === "race" ? 16 : 10) + b.id * 0.37) % 4);
    const hit = b.hit && !reduce ? 1 : 0, big = b.kind === "boss" || b.kind === "miniboss";
    if (b.charge) {
      const pulse = 0.5 + 0.5 * Math.sin(t * 22);
      c.strokeStyle = alpha(P.bad, 0.35 + 0.5 * pulse); c.lineWidth = big ? 3 : 1.6;
      c.beginPath(); c.arc(b.x, b.y, r * (1.35 + pulse * 0.12), 0, Math.PI * 2); c.stroke();
    }
    const s = sprite(`b|${b.kind}|${r}|${frame}|${hit}`, -r * 1.7, -r * 1.75, r * 1.7, r * 1.65, cc => {
      bugBody(cc, b.kind, r, frame, col);
      // big ones are hit all the time: a lighter flash, so their colour still shows
      if (hit) { cc.globalCompositeOperation = "source-atop"; cc.fillStyle = alpha(P.light, big ? 0.28 : 0.55); cc.fillRect(-r * 2, -r * 2, r * 4, r * 4); cc.globalCompositeOperation = "source-over"; }
    });
    if (b.bounty) {
      // a bounty: a gold ring turning round it, and a glow
      if (!reduce) glow(c, b.x, b.y, r * 2.4, P.warn, isDark ? 0.35 : 0.25);
      c.strokeStyle = P.warn; c.lineWidth = 2.5; c.setLineDash([8, 6]); c.lineDashOffset = -t * 30;
      c.beginPath(); c.arc(b.x, b.y, r * 1.6, 0, Math.PI * 2); c.stroke(); c.setLineDash([]);
    }
    put(c, s, b.x, b.y, a + Math.PI / 2, b.blink ? 0.28 : undefined);
    if (b.slow) { c.strokeStyle = alpha(P.info, 0.7); c.lineWidth = 1.5; c.setLineDash([3, 3]); c.beginPath(); c.arc(b.x, b.y, r * 1.3, 0, Math.PI * 2); c.stroke(); c.setLineDash([]); }
  }
  /** One bug drawn straight (the logo, the start screen). */
  function bugAt(c, kind, x, y, r, a, frame) {
    c.save(); c.translate(x, y); c.rotate(a + Math.PI / 2); bugBody(c, kind, r, frame & 3, P.bug[kind] || P.bad); c.restore();
  }
  /** The shadows under the bugs, one fill. */
  function shadows(c, list) {
    c.fillStyle = P.shadow; c.beginPath();
    for (const b of list) { const r = b.r; c.moveTo(b.x + r * 0.85, b.y + r * 0.7); c.ellipse(b.x + r * 0.1, b.y + r * 0.7, r * 0.75, r * 0.3, 0, 0, Math.PI * 2); }
    c.fill();
  }

  // ---------- developers
  /** A developer at x, y (r: size), with their one item: headphones, a database backpack, a magnifier, a hard hat. */
  function dev(c, x, y, r, id, o) {
    o = o || {};
    const t = o.t || 0, face = o.face || 1, col = o.down ? P.faint : P.dev[id] || P.accent;
    const bob = o.moving ? Math.abs(Math.sin(t * 11)) * r * 0.14 : Math.sin(t * 2.5) * r * 0.03;
    const step = o.moving ? Math.sin(t * 11) * r * 0.16 : 0, darkc = mix(col, P.dark, 0.5);
    c.save(); c.translate(x, y);
    if (o.down) c.rotate(face * Math.PI / 2);
    if (!o.down) { c.fillStyle = P.shadow; c.beginPath(); c.ellipse(0, r * 1.02, r * 0.85, r * 0.28, 0, 0, Math.PI * 2); c.fill(); }
    if (o.hurt && !reduce) glow(c, 0, -r * 0.2, r * 1.8, P.bad, 0.45);
    // feet
    c.fillStyle = mix(col, P.dark, 0.6);
    c.beginPath(); c.ellipse(-r * 0.32, r * 0.88 + step * 0.4, r * 0.24, r * 0.15, 0, 0, 7); c.ellipse(r * 0.32, r * 0.88 - step * 0.4, r * 0.24, r * 0.15, 0, 0, 7); c.fill();
    c.translate(0, -bob);
    if (id === "backend") {
      const bx = -face * r * 0.72;
      c.fillStyle = mix(P.ok, P.dark, 0.3); c.beginPath(); c.roundRect(bx - r * 0.3, -r * 0.35, r * 0.6, r * 0.85, r * 0.12); c.fill();
      c.fillStyle = mix(P.ok, P.light, 0.25); c.beginPath(); c.ellipse(bx, -r * 0.35, r * 0.3, r * 0.12, 0, 0, 7); c.fill();
      c.strokeStyle = alpha(P.dark, 0.6); c.lineWidth = r * 0.06; c.beginPath(); c.moveTo(bx - r * 0.3, -r * 0.05); c.lineTo(bx + r * 0.3, -r * 0.05); c.moveTo(bx - r * 0.3, r * 0.2); c.lineTo(bx + r * 0.3, r * 0.2); c.stroke();
    }
    // body: a hoodie
    const g = c.createLinearGradient(-r, -r * 0.3, r, r * 0.9);
    g.addColorStop(0, mix(col, P.light, 0.22)); g.addColorStop(1, mix(col, P.dark, 0.32));
    c.fillStyle = g; c.beginPath(); c.roundRect(-r * 0.68, -r * 0.28, r * 1.36, r * 1.12, r * 0.42); c.fill();
    c.strokeStyle = darkc; c.lineWidth = r * 0.07; c.stroke();
    c.strokeStyle = alpha(P.dark, 0.35); c.lineWidth = r * 0.06; c.beginPath(); c.moveTo(-r * 0.3, r * 0.42); c.lineTo(r * 0.3, r * 0.42); c.stroke();
    // head
    const hy = -r * 0.62, hg = c.createRadialGradient(-r * 0.2, hy - r * 0.25, r * 0.05, 0, hy, r * 0.7);
    hg.addColorStop(0, mix(col, P.light, 0.4)); hg.addColorStop(1, mix(col, P.dark, 0.15));
    c.fillStyle = hg; c.beginPath(); c.arc(0, hy, r * 0.6, 0, Math.PI * 2); c.fill(); c.strokeStyle = darkc; c.lineWidth = r * 0.07; c.stroke();
    // visor and eyes (a blink now and then)
    c.fillStyle = alpha(P.dark, 0.9); c.beginPath(); c.roundRect(face * r * 0.12 - r * 0.44, hy - r * 0.2, r * 0.88, r * 0.36, r * 0.17); c.fill();
    const blink = !o.down && ((t + (id.length * 0.7)) % 3.7) < 0.12;
    c.fillStyle = o.down ? P.faint : mix(col, P.light, 0.55);
    for (const ex of [-0.18, 0.2]) {
      const px = face * r * 0.14 + ex * r;
      c.beginPath(); blink ? c.rect(px - r * 0.09, hy - r * 0.03, r * 0.18, r * 0.05) : c.ellipse(px, hy - r * 0.02, r * 0.075, r * 0.1, 0, 0, 7); c.fill();
    }
    if (id === "frontend") {
      c.strokeStyle = mix(P.dark, col, 0.25); c.lineWidth = r * 0.15; c.lineCap = "round";
      c.beginPath(); c.arc(0, hy, r * 0.7, Math.PI * 1.08, Math.PI * 1.92); c.stroke();
      c.fillStyle = mix(col, P.dark, 0.45);
      c.beginPath(); c.roundRect(-r * 0.8, hy - r * 0.18, r * 0.24, r * 0.4, r * 0.1); c.roundRect(r * 0.56, hy - r * 0.18, r * 0.24, r * 0.4, r * 0.1); c.fill();
    } else if (id === "devops") {
      const hg2 = c.createLinearGradient(0, hy - r * 0.7, 0, hy - r * 0.1); hg2.addColorStop(0, mix(P.warn, P.light, 0.3)); hg2.addColorStop(1, mix(P.warn, P.dark, 0.2));
      c.fillStyle = hg2; c.beginPath(); c.arc(0, hy - r * 0.1, r * 0.62, Math.PI, 0); c.fill();
      c.fillStyle = mix(P.warn, P.dark, 0.3); c.beginPath(); c.roundRect(-r * 0.82, hy - r * 0.16, r * 1.64, r * 0.16, r * 0.08); c.fill();
      c.fillStyle = alpha(P.light, 0.6); c.fillRect(-r * 0.06, hy - r * 0.7, r * 0.12, r * 0.55);
    } else if (id === "lead") {
      // a tie and a lanyard badge
      c.fillStyle = mix(P.dev.lead, P.dark, 0.45);
      c.beginPath(); c.moveTo(-r * 0.1, -r * 0.24); c.lineTo(r * 0.1, -r * 0.24); c.lineTo(r * 0.13, r * 0.42); c.lineTo(0, r * 0.58); c.lineTo(-r * 0.13, r * 0.42); c.closePath(); c.fill();
      c.strokeStyle = alpha(P.light, 0.7); c.lineWidth = r * 0.06; c.beginPath(); c.moveTo(-face * r * 0.45, -r * 0.2); c.lineTo(-face * r * 0.35, r * 0.25); c.stroke();
      c.fillStyle = P.light; c.beginPath(); c.roundRect(-face * r * 0.5, r * 0.22, r * 0.3, r * 0.22, r * 0.05); c.fill();
    } else if (id === "qa") {
      const mx = face * r * 0.95, my = r * 0.12;
      c.strokeStyle = mix(P.dark, col, 0.2); c.lineWidth = r * 0.14; c.lineCap = "round"; c.beginPath(); c.moveTo(mx - face * r * 0.2, my + r * 0.22); c.lineTo(mx - face * r * 0.42, my + r * 0.5); c.stroke();
      c.fillStyle = alpha(P.info, 0.35); c.beginPath(); c.arc(mx, my, r * 0.3, 0, 7); c.fill();
      c.strokeStyle = P.light; c.lineWidth = r * 0.1; c.stroke();
      c.fillStyle = alpha(P.light, 0.7); c.beginPath(); c.arc(mx - r * 0.1, my - r * 0.1, r * 0.07, 0, 7); c.fill();
    }
    c.restore();
  }

  // ---------- the map
  const TREE_X = 1.0, TREE_UP = 2.0;
  function treeShape(c, s, v) {
    const L = v > 0.84 ? P.autumn : v > 0.7 ? P.blossom : v > 0.6 ? P.gold : P.leaf;
    c.fillStyle = P.shadow; c.beginPath(); c.ellipse(s * 0.18, s * 0.05, s * 0.8, s * 0.3, 0, 0, 7); c.fill();
    const tg = c.createLinearGradient(-s * 0.12, 0, s * 0.12, 0); tg.addColorStop(0, mix(P.brown, P.light, 0.15)); tg.addColorStop(1, mix(P.brown, P.dark, 0.35));
    c.fillStyle = tg; c.beginPath(); c.moveTo(-s * 0.13, 0); c.lineTo(-s * 0.08, -s * 0.7); c.lineTo(s * 0.08, -s * 0.7); c.lineTo(s * 0.13, 0); c.quadraticCurveTo(0, s * 0.06, -s * 0.13, 0); c.fill();
    const R = rnd(Math.floor(v * 1000) + 7);
    const blobs = [[-0.42, -0.95, 0.46], [0.42, -1.0, 0.46], [0, -1.32, 0.52], [-0.12, -0.78, 0.48], [0.2, -0.75, 0.42]].map(([x, y, r]) => [s * (x + (R() - 0.5) * 0.12), s * (y + (R() - 0.5) * 0.1), s * r * (0.9 + R() * 0.2)]);
    c.fillStyle = L[0]; for (const [x, y, r] of blobs) { c.beginPath(); c.arc(x + s * 0.06, y + s * 0.08, r, 0, 7); c.fill(); }
    c.fillStyle = L[1]; for (const [x, y, r] of blobs) { c.beginPath(); c.arc(x, y, r, 0, 7); c.fill(); }
    c.fillStyle = L[2]; for (const [x, y, r] of blobs) { c.beginPath(); c.arc(x - r * 0.18, y - r * 0.2, r * 0.68, 0, 7); c.fill(); }
    c.fillStyle = L[3]; for (const [x, y, r] of blobs.slice(0, 3)) { c.beginPath(); c.arc(x - r * 0.32, y - r * 0.38, r * 0.25, 0, 7); c.fill(); }
    if (v > 0.4 && v <= 0.6) { c.fillStyle = v > 0.5 ? P.fruit[1] : P.fruit[0]; for (let i = 0; i < 4; i++) { const [x, y, r] = blobs[i]; c.beginPath(); c.arc(x + r * 0.3, y + r * 0.2, s * 0.045, 0, 7); c.fill(); } }
  }
  function pineShape(c, s, v) {
    c.fillStyle = P.shadow; c.beginPath(); c.ellipse(s * 0.2, s * 0.05, s * 0.65, s * 0.24, 0, 0, 7); c.fill();
    c.fillStyle = mix(P.brown, P.dark, 0.2); c.fillRect(-s * 0.08, -s * 0.45, s * 0.16, s * 0.48);
    const tiers = 3 + (v > 0.5 ? 1 : 0);
    for (let i = 0; i < tiers; i++) {
      const base = -s * (0.3 + i * 0.42), top = base - s * 0.85, w = s * (0.72 - i * 0.13);
      c.fillStyle = P.pine[1]; c.beginPath(); c.moveTo(-w, base); c.lineTo(0, top); c.lineTo(w, base); c.quadraticCurveTo(0, base + s * 0.12, -w, base); c.fill();
      c.fillStyle = P.pine[0]; c.beginPath(); c.moveTo(0, top); c.lineTo(w, base); c.quadraticCurveTo(w * 0.5, base + s * 0.09, 0, base + s * 0.1); c.fill();
      c.fillStyle = P.pine[2]; c.beginPath(); c.moveTo(0, top); c.lineTo(-w * 0.55, base - s * 0.1); c.lineTo(-w * 0.15, base - s * 0.08); c.fill();
    }
  }
  function rockShape(c, s, v) {
    const ST = P.stones[Math.floor(v * 4) % 4];
    const R = rnd(Math.floor(v * 1000) + 3), pts = [];
    for (let i = 0; i < 8; i++) { const a = (i / 8) * Math.PI * 2, d = s * (0.8 + R() * 0.3); pts.push([Math.cos(a) * d, -s * 0.35 + Math.sin(a) * d * 0.72]); }
    c.fillStyle = P.shadow; c.beginPath(); c.ellipse(s * 0.15, s * 0.1, s * 1.05, s * 0.38, 0, 0, 7); c.fill();
    const g = c.createLinearGradient(-s, -s, s, s * 0.4); g.addColorStop(0, ST[2]); g.addColorStop(0.55, ST[1]); g.addColorStop(1, ST[0]);
    c.fillStyle = g; c.beginPath(); pts.forEach(([x, y], i) => i ? c.lineTo(x, y) : c.moveTo(x, y)); c.closePath(); c.fill();
    c.strokeStyle = ST[0]; c.lineWidth = Math.max(1, s * 0.07); c.lineJoin = "round"; c.stroke();
    c.fillStyle = alpha(ST[3], 0.55); c.beginPath(); c.moveTo(pts[4][0] * 0.7, pts[4][1] * 0.7 - s * 0.1); c.lineTo(pts[5][0] * 0.8, pts[5][1] * 0.85); c.lineTo(pts[6][0] * 0.6, pts[6][1] * 0.7); c.lineTo(0, -s * 0.35); c.fill();
    c.strokeStyle = alpha(ST[0], 0.8); c.lineWidth = Math.max(0.8, s * 0.05); c.beginPath(); c.moveTo(s * 0.1, -s * 0.5); c.lineTo(s * 0.25, -s * 0.25); c.lineTo(s * 0.15, -s * 0.05); c.stroke();
  }
  function mountainShape(c, s, v) {
    const ST = P.stones[Math.floor(v * 4) % 4];
    c.fillStyle = P.shadow; c.beginPath(); c.ellipse(s * 0.12, s * 0.15, s * 1.15, s * 0.42, 0, 0, 7); c.fill();
    const R = rnd(Math.floor(v * 1000) + 11), mid = (R() - 0.5) * 0.3;
    const peaks = [[-0.55 + R() * 0.1, -0.75 - R() * 0.2], [mid, -1.25 - R() * 0.25], [0.5 + R() * 0.1, -0.85 - R() * 0.2]].map(([x, y]) => [x * s, y * s]);
    const outline = [[-s * 1.08, s * 0.1], [-s * 0.82, -s * 0.35], peaks[0], [-s * 0.25, -s * 0.6], peaks[1], [s * 0.28, -s * 0.66], peaks[2], [s * 0.85, -s * 0.32], [s * 1.08, s * 0.1]];
    const path = () => { c.beginPath(); outline.forEach(([x, y], i) => i ? c.lineTo(x, y) : c.moveTo(x, y)); c.quadraticCurveTo(0, s * 0.42, -s * 1.08, s * 0.1); c.closePath(); };
    const g = c.createLinearGradient(-s, -s, s, s * 0.3); g.addColorStop(0, ST[2]); g.addColorStop(0.5, ST[1]); g.addColorStop(1, ST[0]);
    c.fillStyle = g; path(); c.fill();
    c.save(); path(); c.clip();
    c.fillStyle = alpha(ST[0], 0.75);
    for (const [px, py] of peaks) { c.beginPath(); c.moveTo(px, py); c.lineTo(px + s * 0.55, s * 0.4); c.lineTo(px + s * 0.05, s * 0.4); c.closePath(); c.fill(); }
    c.fillStyle = P.snow;
    for (const [px, py] of peaks) {
      const d = s * 0.22 * (py / (-1.25 * s));
      c.beginPath(); c.moveTo(px, py); c.lineTo(px + d, py + d * 1.25); c.lineTo(px + d * 0.4, py + d * 1.05); c.lineTo(px, py + d * 1.35); c.lineTo(px - d * 0.45, py + d * 1.0); c.lineTo(px - d * 0.95, py + d * 1.3); c.closePath(); c.fill();
    }
    c.fillStyle = alpha(P.leaf[1], isDark ? 0.35 : 0.22); c.beginPath(); c.ellipse(0, s * 0.34, s * 1.15, s * 0.24, 0, 0, 7); c.fill();
    c.restore();
    c.strokeStyle = ST[0]; c.lineWidth = Math.max(1.2, s * 0.025); c.lineJoin = "round"; path(); c.stroke();
    for (let i = 0; i < 4; i++) { const x = (R() - 0.5) * s * 1.6, r = s * (0.05 + R() * 0.05); c.fillStyle = ST[1]; c.beginPath(); c.ellipse(x, s * 0.2 + R() * s * 0.1, r * 1.3, r, 0, 0, 7); c.fill(); }
  }
  function bushShape(c, s, v) {
    const R = rnd(Math.floor(v * 1000) + 5), L = P.leaf;
    c.fillStyle = P.shadow; c.beginPath(); c.ellipse(s * 0.1, s * 0.1, s * 0.85, s * 0.3, 0, 0, 7); c.fill();
    const bl = [[-0.4, -0.25, 0.45], [0.4, -0.25, 0.45], [0, -0.45, 0.5]].map(([x, y, r]) => [s * (x + (R() - 0.5) * 0.15), s * y, s * r]);
    c.fillStyle = L[1]; for (const [x, y, r] of bl) { c.beginPath(); c.arc(x, y, r, 0, 7); c.fill(); }
    c.fillStyle = L[2]; for (const [x, y, r] of bl) { c.beginPath(); c.arc(x - r * 0.2, y - r * 0.22, r * 0.62, 0, 7); c.fill(); }
    if (v > 0.55) { c.fillStyle = v > 0.8 ? P.fruit[1] : P.fruit[0]; for (let i = 0; i < 5; i++) { c.beginPath(); c.arc((R() - 0.5) * s * 1.1, -s * (0.15 + R() * 0.45), s * 0.07, 0, 7); c.fill(); } }
  }
  function grassShape(c, s, v) {
    const R = rnd(Math.floor(v * 1000) + 9);
    c.strokeStyle = alpha(v > 0.5 ? P.leaf[2] : P.leaf[1], isDark ? 0.6 : 0.7); c.lineWidth = Math.max(1, s * 0.12); c.lineCap = "round"; c.beginPath();
    for (let i = 0; i < 5; i++) { const x = (i - 2) * s * 0.22 + (R() - 0.5) * s * 0.1, h = s * (0.6 + R() * 0.6); c.moveTo(x, 0); c.quadraticCurveTo(x + (R() - 0.5) * s * 0.3, -h * 0.6, x + (R() - 0.5) * s * 0.5, -h); }
    c.stroke();
  }
  function flowerShape(c, s, v) {
    // not the story points' colours (blue, green, gold), so a flower never looks like one
    const petals = P.petals[Math.floor(v * 4)];
    c.strokeStyle = alpha(P.leaf[1], 0.8); c.lineWidth = Math.max(1, s * 0.25); c.beginPath(); c.moveTo(0, s * 1.2); c.lineTo(0, 0); c.stroke();
    c.fillStyle = petals;
    for (let i = 0; i < 5; i++) { const a = (i / 5) * Math.PI * 2; c.beginPath(); c.arc(Math.cos(a) * s * 0.55, Math.sin(a) * s * 0.55, s * 0.45, 0, 7); c.fill(); }
    c.fillStyle = petals === P.light ? P.info : P.light; c.beginPath(); c.arc(0, 0, s * 0.35, 0, 7); c.fill();
  }
  function pondShape(c, s, v) {
    const R = rnd(Math.floor(v * 1000) + 13), pts = [];
    for (let i = 0; i < 12; i++) { const a = (i / 12) * Math.PI * 2, d = s * (0.85 + R() * 0.2); pts.push([Math.cos(a) * d, Math.sin(a) * d * 0.6]); }
    const loop = scale => { c.beginPath(); pts.forEach(([x, y], i) => { const nx = pts[(i + 1) % 12]; const mx = (x + nx[0]) / 2 * scale, my = (y + nx[1]) / 2 * scale; i ? c.quadraticCurveTo(x * scale, y * scale, mx, my) : c.moveTo(mx, my); }); c.quadraticCurveTo(pts[0][0] * scale, pts[0][1] * scale, (pts[0][0] + pts[1][0]) / 2 * scale, (pts[0][1] + pts[1][1]) / 2 * scale); c.closePath(); };
    c.fillStyle = alpha(P.stone[1], 0.8); loop(1.08); c.fill();
    const g = c.createRadialGradient(-s * 0.3, -s * 0.2, s * 0.1, 0, 0, s); g.addColorStop(0, P.water[2]); g.addColorStop(0.6, P.water[1]); g.addColorStop(1, P.water[0]);
    c.fillStyle = g; loop(1); c.fill();
    c.strokeStyle = alpha(P.light, 0.35); c.lineWidth = Math.max(1, s * 0.03);
    for (let i = 0; i < 3; i++) { const x = (R() - 0.5) * s, y = (R() - 0.5) * s * 0.5, w = s * (0.12 + R() * 0.15); c.beginPath(); c.ellipse(x, y, w, w * 0.4, 0, Math.PI * 1.1, Math.PI * 1.9); c.stroke(); }
    c.fillStyle = P.leaf[2];
    for (let i = 0; i < 2; i++) { const x = (R() - 0.5) * s * 0.9, y = (R() - 0.5) * s * 0.5, r = s * 0.09; c.beginPath(); c.arc(x, y, r, 0.4, Math.PI * 2 - 0.4 + Math.PI * 0); c.lineTo(x, y); c.fill(); }
    c.strokeStyle = P.leaf[1]; c.lineWidth = Math.max(1, s * 0.035); c.lineCap = "round"; c.beginPath();
    for (let i = 0; i < 5; i++) { const x = s * (0.6 + R() * 0.3) * (i % 2 ? 1 : -1), y = s * 0.3 + R() * s * 0.15; c.moveTo(x, y); c.lineTo(x + (R() - 0.5) * s * 0.1, y - s * (0.25 + R() * 0.2)); }
    c.stroke();
  }
  const THINGS = {
    tree: { box: s => [-s * TREE_X, -s * TREE_UP, s * TREE_X + s * 0.2, s * 0.4], draw: treeShape },
    pine: { box: s => [-s * 0.85, -s * 2.0, s * 0.9, s * 0.3], draw: pineShape },
    rock: { box: s => [-s * 1.25, -s * 1.15, s * 1.3, s * 0.55], draw: rockShape },
    mountain: { box: s => [-s * 1.3, -s * 1.65, s * 1.35, s * 0.6], draw: mountainShape },
    bush: { box: s => [-s * 1.0, -s * 1.05, s * 1.0, s * 0.45], draw: bushShape },
    grass: { box: s => [-s * 0.9, -s * 1.5, s * 0.9, s * 0.2], draw: grassShape },
    flower: { box: s => [-s * 1.2, -s * 1.2, s * 1.2, s * 1.4], draw: flowerShape },
    pond: { box: s => [-s * 1.15, -s * 0.8, s * 1.15, s * 0.8], draw: pondShape },
  };
  /** One thing on the map at its spot (a fade when something stands behind it). */
  function thing(c, o, a) {
    const T = THINGS[o.type];
    if (!T) return;
    const size = Math.round(o.size / 2) * 2, v = Math.floor(o.v * 8) / 8 + 0.01;
    const s = sprite(`t|${o.type}|${size}|${v}`, ...T.box(size), cc => T.draw(cc, size, v));
    put(c, s, o.x, o.y, 0, a);
  }
  /** Whether the point is hidden behind thing o (its top reaches over it). */
  function behind(o, x, y) {
    if (!o.solid || y >= o.y) return false;
    const T = THINGS[o.type], [x0, y0, x1] = T.box(o.size);
    return x > o.x + x0 * 0.75 && x < o.x + x1 * 0.75 && y > o.y + y0 * 0.75;
  }
  /** The y things sort by: lower on screen is drawn later (in front). */
  const depth = o => o.y;

  // ---------- ground
  let pattern = null;
  function ground(c, w, x0, y0, x1, y1) {
    const CH = 512;
    c.fillStyle = mix(isDark ? P.dark : P.light, P.soil.grass, isDark ? 0.34 : 0.42); c.fillRect(x0, y0, x1 - x0, y1 - y0);
    if (!reduce && w) {
      for (let cx = Math.floor(x0 / CH) - 1; cx <= Math.floor(x1 / CH) + 1; cx++) for (let cy = Math.floor(y0 / CH) - 1; cy <= Math.floor(y1 / CH) + 1; cy++) {
        const kind = w.biome(cx * CH + 1, cy * CH + 1), R = rnd((cx * 73856093) ^ (cy * 19349663)), x = (cx + 0.3 + R() * 0.4) * CH, y = (cy + 0.3 + R() * 0.4) * CH;
        glow(c, x, y, CH * 0.9, P.soil[kind] || P.soil.grass, isDark ? 0.36 : 0.42);
      }
    }
    if (!pattern) {
      const S = 256, cv = document.createElement("canvas"); cv.width = cv.height = S;
      const g = cv.getContext("2d"), R = rnd(42);
      for (let i = 0; i < 70; i++) { g.fillStyle = alpha(P.text, isDark ? 0.05 + R() * 0.05 : 0.05 + R() * 0.05); const r = 0.8 + R() * 1.4; g.beginPath(); g.arc(R() * S, R() * S, r, 0, 7); g.fill(); }
      g.strokeStyle = alpha(P.leaf[2], isDark ? 0.3 : 0.35); g.lineWidth = 1.2; g.lineCap = "round"; g.beginPath();
      for (let i = 0; i < 26; i++) { const x = R() * S, y = R() * S; g.moveTo(x, y); g.lineTo(x - 2, y - 5); g.moveTo(x + 2, y); g.lineTo(x + 3, y - 6); }
      g.stroke();
      for (let i = 0; i < 9; i++) { g.fillStyle = alpha(P.petals[i % P.petals.length], isDark ? 0.55 : 0.7); g.beginPath(); g.arc(R() * S, R() * S, 1.3 + R() * 0.8, 0, 7); g.fill(); }
      for (let i = 0; i < 10; i++) { g.fillStyle = alpha(P.stone[isDark ? 1 : 2], isDark ? 0.3 : 0.35); g.beginPath(); g.ellipse(R() * S, R() * S, 2 + R() * 2, 1.5 + R() * 1.2, R() * 3, 0, 7); g.fill(); }
      pattern = c.createPattern(cv, "repeat");
    }
    c.fillStyle = pattern; c.fillRect(x0, y0, x1 - x0, y1 - y0);
  }

  // ---------- story points, shots, enemy fire, decals
  function gem(c, g, t) {
    // snapshots carry no id for story points: the bob's phase comes from where it lies
    const y = g.y + Math.sin(t * 3 + g.x * 0.13 + g.y * 0.07) * 1.6;
    if (g.item) {
      const col = powerColor(g.item);
      const s = sprite(`i|${g.item}`, -17, -17, 17, 17, cc => {
        cc.fillStyle = alpha(P.dark, 0.55); cc.beginPath(); cc.arc(0, 0, 16, 0, 7); cc.fill();
        cc.strokeStyle = col; cc.lineWidth = 2; cc.stroke();
        cc.translate(-14, -14); icon(cc, g.item, 28);
      });
      const by = y + Math.sin(t * 4) * 2, k = (t * 1.4) % 1;
      c.strokeStyle = alpha(col, 0.7 * (1 - k)); c.lineWidth = 2; c.beginPath(); c.arc(g.x, by, 17 + k * 12, 0, 7); c.stroke();
      put(c, s, g.x, by);
      return;
    }
    if (g.chest) {
      const s = sprite("chest", -22, -22, 22, 22, cc => {
        if (!reduce) glow(cc, 0, 0, 22, P.review, 0.45);
        const gr = cc.createLinearGradient(0, -10, 0, 10); gr.addColorStop(0, mix(P.review, P.light, 0.25)); gr.addColorStop(1, mix(P.review, P.dark, 0.3));
        cc.fillStyle = gr; cc.beginPath(); cc.roundRect(-11, -9, 22, 18, 4); cc.fill(); cc.strokeStyle = mix(P.review, P.dark, 0.5); cc.lineWidth = 1.5; cc.stroke();
        cc.strokeStyle = P.light; cc.lineWidth = 2; cc.lineCap = "round"; cc.beginPath(); cc.moveTo(-4, -5); cc.lineTo(-4, 5); cc.moveTo(-4, -1); cc.quadraticCurveTo(4, -1, 4, 4); cc.stroke();
        cc.fillStyle = P.light; cc.beginPath(); cc.arc(-4, -5, 2, 0, 7); cc.arc(-4, 5, 2, 0, 7); cc.arc(4, 4, 2, 0, 7); cc.fill();
      });
      put(c, s, g.x, y + Math.sin(t * 4) * 1.5);
      return;
    }
    const tier = g.xp >= 5 ? 2 : g.xp >= 2 ? 1 : 0, col = P.gems[tier], sz = [5.5, 7, 9][tier];
    const s = sprite(`g|${tier}|${reduce ? 1 : 0}`, -sz * 2.8, -sz * 2.8, sz * 2.8, sz * 2.8, cc => {
      if (!reduce) glow(cc, 0, 0, sz * 2, col, isDark ? 0.28 : 0.18);
      cc.fillStyle = mix(col, P.dark, 0.25); cc.beginPath(); cc.moveTo(0, -sz * 1.35); cc.lineTo(sz, 0); cc.lineTo(0, sz * 1.35); cc.lineTo(-sz, 0); cc.closePath(); cc.fill();
      cc.fillStyle = col; cc.beginPath(); cc.moveTo(0, -sz * 1.35); cc.lineTo(sz, 0); cc.lineTo(0, sz * 0.3); cc.lineTo(-sz, 0); cc.closePath(); cc.fill();
      cc.fillStyle = mix(col, P.light, 0.5); cc.beginPath(); cc.moveTo(0, -sz * 1.35); cc.lineTo(-sz, 0); cc.lineTo(-sz * 0.2, -sz * 0.1); cc.closePath(); cc.fill();
      cc.strokeStyle = alpha(P.light, 0.85); cc.lineWidth = 1.3; cc.lineJoin = "round";
      cc.beginPath(); cc.moveTo(0, -sz * 1.35); cc.lineTo(sz, 0); cc.lineTo(0, sz * 1.35); cc.lineTo(-sz, 0); cc.closePath(); cc.stroke();
    });
    put(c, s, g.x, y);
  }
  function foe(c, f, t) {
    const s = sprite(`f|${reduce ? 1 : 0}`, -14, -14, 14, 14, cc => {
      if (!reduce) glow(cc, 0, 0, 14, P.bad, isDark ? 0.55 : 0.4);
      cc.fillStyle = P.bad; cc.beginPath(); cc.arc(0, 0, 6, 0, 7); cc.fill();
      cc.strokeStyle = mix(P.bad, P.dark, 0.5); cc.lineWidth = 1.5; cc.stroke();
      cc.fillStyle = mix(P.bad, P.light, 0.7); cc.beginPath(); cc.arc(-1.5, -1.5, 2.2, 0, 7); cc.fill();
    });
    put(c, s, f.x, f.y, (t * 6) % 6.28);
  }
  function shot(c, sh, t) {
    if (sh.kind === "linter") {
      const s = sprite(`sh|linter|${reduce ? 1 : 0}`, -26, -8, 8, 8, cc => {
        const g = cc.createLinearGradient(-26, 0, 4, 0); g.addColorStop(0, alpha(P.accent, 0)); g.addColorStop(1, P.accent);
        if (!reduce) glow(cc, 2, 0, 8, P.accent, 0.5);
        cc.strokeStyle = g; cc.lineWidth = 4; cc.lineCap = "round"; cc.beginPath(); cc.moveTo(-24, 0); cc.lineTo(2, 0); cc.stroke();
        cc.fillStyle = mix(P.accent, P.light, 0.6); cc.beginPath(); cc.arc(2, 0, 2.4, 0, 7); cc.fill();
      });
      put(c, s, sh.x, sh.y, sh.a);
    } else if (sh.kind === "pager") {
      // the pager's zap: a jagged line from where it came to the bug it hit
      const x2 = sh.x + Math.cos(sh.a) * sh.r, y2 = sh.y + Math.sin(sh.a) * sh.r, n = Math.max(3, Math.round(sh.r / 22));
      const nx = -Math.sin(sh.a), ny = Math.cos(sh.a), R = rnd(Math.floor(t * 30) + Math.round(sh.x));
      const line = w => { c.beginPath(); c.moveTo(sh.x, sh.y); for (let i = 1; i < n; i++) { const k = i / n, off = (R() - 0.5) * 16; c.lineTo(sh.x + (x2 - sh.x) * k + nx * off, sh.y + (y2 - sh.y) * k + ny * off); } c.lineTo(x2, y2); c.lineWidth = w; c.stroke(); };
      if (!reduce) { c.strokeStyle = alpha(P.info, 0.35); line(7); }
      c.strokeStyle = mix(P.info, P.light, 0.55); line(2.2);
      if (!reduce) glow(c, x2, y2, 12, P.info, 0.6);
    } else if (sh.kind === "duck") {
      const s = sprite("sh|duck", -12, -14, 16, 11, cc => {
        cc.fillStyle = P.shadow; cc.beginPath(); cc.ellipse(1, 9, 9, 2.5, 0, 0, 7); cc.fill();
        const g = cc.createRadialGradient(-3, -2, 1, 0, 0, 10); g.addColorStop(0, mix(P.warn, P.light, 0.45)); g.addColorStop(1, mix(P.warn, P.dark, 0.15));
        cc.fillStyle = g; cc.beginPath(); cc.ellipse(0, 2, 9, 6.5, 0, 0, 7); cc.arc(5, -5, 5, 0, 7); cc.fill();
        cc.strokeStyle = mix(P.warn, P.dark, 0.4); cc.lineWidth = 1.2; cc.beginPath(); cc.ellipse(-1, 2, 4.5, 3, -0.3, 0, Math.PI); cc.stroke();
        cc.fillStyle = mix(P.warn, P.bad, 0.6); cc.beginPath(); cc.moveTo(9, -6); cc.lineTo(14.5, -4); cc.lineTo(9, -2.5); cc.closePath(); cc.fill();
        cc.fillStyle = P.dark; cc.beginPath(); cc.arc(6, -6.3, 1.3, 0, 7); cc.fill();
      });
      put(c, s, sh.x, sh.y, Math.sin(t * 9 + sh.x * 0.05) * 0.35);
    } else if (sh.kind === "deploy") {
      const d = Math.min(1, Math.max(0, sh.delay / 0.6)), k = 1 - d;
      c.fillStyle = alpha(P.warn, 0.1 + 0.25 * k); c.beginPath(); c.arc(sh.x, sh.y, sh.r * (0.3 + 0.7 * k), 0, Math.PI * 2); c.fill();
      c.strokeStyle = alpha(P.warn, 0.85); c.lineWidth = 2; c.setLineDash([7, 5]); c.lineDashOffset = -t * 40;
      c.beginPath(); c.arc(sh.x, sh.y, sh.r, 0, Math.PI * 2); c.stroke(); c.setLineDash([]);
      c.beginPath(); c.moveTo(sh.x - 8, sh.y); c.lineTo(sh.x + 8, sh.y); c.moveTo(sh.x, sh.y - 8); c.lineTo(sh.x, sh.y + 8); c.stroke();
      if (d > 0) {
        c.fillStyle = alpha(P.dark, 0.3 * k); c.beginPath(); c.ellipse(sh.x, sh.y, 10 * (0.4 + k * 0.6), 4 * (0.4 + k * 0.6), 0, 0, 7); c.fill();
        const s = sprite("sh|box", -11, -11, 11, 11, cc => {
          const g = cc.createLinearGradient(-9, -9, 9, 9); g.addColorStop(0, mix(P.brown, P.light, 0.35)); g.addColorStop(1, P.brown);
          cc.fillStyle = g; cc.beginPath(); cc.roundRect(-9, -9, 18, 18, 2.5); cc.fill(); cc.strokeStyle = mix(P.brown, P.dark, 0.4); cc.lineWidth = 1.4; cc.stroke();
          cc.fillStyle = alpha(P.warn, 0.9); cc.fillRect(-2, -9, 4, 18);
          cc.strokeStyle = P.light; cc.lineWidth = 1.6; cc.lineCap = "round"; cc.beginPath(); cc.moveTo(-5, 3); cc.lineTo(-5, -4); cc.moveTo(-7, -2); cc.lineTo(-5, -4.5); cc.lineTo(-3, -2); cc.stroke();
        });
        put(c, s, sh.x, sh.y - d * 360, d * 3);
      }
    } else if (sh.kind === "retry") {
      // a spinning loop arrow
      const col = powerColor("retry");
      const s = sprite("sh|retry", -13, -13, 13, 13, cc => {
        cc.strokeStyle = mix(col, P.dark, 0.25); cc.lineWidth = 4.5; cc.lineCap = "round";
        cc.beginPath(); cc.arc(0, 0, 8, -Math.PI * 0.3, Math.PI * 1.3); cc.stroke();
        cc.strokeStyle = col; cc.lineWidth = 2.6; cc.beginPath(); cc.arc(0, 0, 8, -Math.PI * 0.3, Math.PI * 1.3); cc.stroke();
        const a = -Math.PI * 0.3, x = Math.cos(a) * 8, y = Math.sin(a) * 8;
        cc.fillStyle = col; cc.beginPath(); cc.moveTo(x + 5, y - 1); cc.lineTo(x - 1.5, y - 4.5); cc.lineTo(x + 0.5, y + 4); cc.closePath(); cc.fill();
      });
      put(c, s, sh.x, sh.y, t * 14 + sh.x * 0.01);
    } else if (sh.kind === "gc") {
      // a puddle of collected garbage, with bubbles
      const col = powerColor("gc");
      c.fillStyle = alpha(col, isDark ? 0.2 : 0.26); c.beginPath(); c.arc(sh.x, sh.y, sh.r, 0, 7); c.fill();
      c.strokeStyle = alpha(col, 0.55); c.lineWidth = 1.6; c.setLineDash([6, 5]); c.lineDashOffset = -t * 18; c.beginPath(); c.arc(sh.x, sh.y, sh.r, 0, 7); c.stroke(); c.setLineDash([]);
      const R = rnd(Math.round(sh.x * 7 + sh.y));
      c.fillStyle = alpha(col, 0.6);
      for (let i = 0; i < 4; i++) { const a = R() * 7, d = R() * sh.r * 0.7, k = (t * 0.8 + R()) % 1; c.beginPath(); c.arc(sh.x + Math.cos(a) * d, sh.y + Math.sin(a) * d - k * 6, 1.5 + k * 2, 0, 7); c.fill(); }
    } else if (sh.kind === "breakpoint") {
      // a thin red line to the bug, and the dot on it
      const col = powerColor("breakpoint"), x2 = sh.x + Math.cos(sh.a) * sh.r, y2 = sh.y + Math.sin(sh.a) * sh.r;
      c.strokeStyle = alpha(col, 0.85); c.lineWidth = 2; c.setLineDash([8, 6]); c.beginPath(); c.moveTo(sh.x, sh.y); c.lineTo(x2, y2); c.stroke(); c.setLineDash([]);
      c.fillStyle = col; c.beginPath(); c.arc(x2, y2, 7, 0, 7); c.fill();
      c.strokeStyle = alpha(P.light, 0.8); c.lineWidth = 1.5; c.beginPath(); c.arc(x2, y2, 11, 0, 7); c.stroke();
    } else if (sh.kind === "migration") {
      if (!reduce) { c.strokeStyle = alpha(P.ok, 0.18); c.lineWidth = 12; c.beginPath(); c.arc(sh.x, sh.y, sh.r, 0, Math.PI * 2); c.stroke(); }
      c.strokeStyle = alpha(P.ok, 0.85); c.lineWidth = 3; c.beginPath(); c.arc(sh.x, sh.y, sh.r, 0, Math.PI * 2); c.stroke();
      c.strokeStyle = alpha(P.light, 0.45); c.lineWidth = 1.2; c.beginPath(); c.arc(sh.x, sh.y, sh.r - 4, 0, Math.PI * 2); c.stroke();
    }
  }
  function aura(c, p, radius, col, t) {
    const g = c.createRadialGradient(p.x, p.y, radius * 0.2, p.x, p.y, radius);
    g.addColorStop(0, alpha(col, 0.02)); g.addColorStop(1, alpha(col, isDark ? 0.12 : 0.1));
    c.fillStyle = g; c.beginPath(); c.arc(p.x, p.y, radius, 0, Math.PI * 2); c.fill();
    c.strokeStyle = alpha(col, 0.5); c.lineWidth = 1.6; c.setLineDash([10, 8]); c.lineDashOffset = -t * 24;
    c.beginPath(); c.arc(p.x, p.y, radius, 0, Math.PI * 2); c.stroke(); c.setLineDash([]);
  }
  function orbiter(c, o, t) {
    const sz = Math.round(o.size);
    const s = sprite(`o|${sz}|${reduce ? 1 : 0}`, -sz * 1.6, -sz * 1.6, sz * 1.6, sz * 1.6, cc => {
      const g = cc.createLinearGradient(-sz, -sz, sz, sz); g.addColorStop(0, mix(P.ok, P.light, 0.35)); g.addColorStop(1, mix(P.ok, P.dark, 0.2));
      cc.fillStyle = g; cc.beginPath(); cc.roundRect(-sz / 2 - 2, -sz / 2 - 2, sz + 4, sz + 4, 4); cc.fill();
      cc.strokeStyle = P.light; cc.lineWidth = 2; cc.lineCap = "round"; cc.lineJoin = "round"; cc.beginPath(); cc.moveTo(-3.5, 0); cc.lineTo(-1, 3); cc.lineTo(4, -3); cc.stroke();
    });
    put(c, s, o.x, o.y, Math.sin(t * 4 + o.x * 0.01) * 0.3);
  }

  // splats where bugs died, and scorch where deploys landed: they fade out
  const decals = [];
  function splat(x, y, r, col, scorch) {
    if (reduce) return;
    if (decals.length >= 160) decals.shift();
    decals.push({ x, y, r: Math.max(5, r), col, scorch: !!scorch, v: Math.floor(Math.random() * 4), rot: Math.random() * 6.28, life: scorch ? 5 : 7, max: scorch ? 5 : 7 });
  }
  function drawDecals(c, dt, seen) {
    for (let i = decals.length - 1; i >= 0; i--) { decals[i].life -= dt; if (decals[i].life <= 0) decals.splice(i, 1); }
    for (const d of decals) {
      if (!seen(d)) continue;
      const rr = Math.round(d.r / 3) * 3, key = d.scorch ? "scorch" : rgb(d.col).join(",");
      const s = sprite(`d|${key}|${rr}|${d.v}`, -rr * 1.8, -rr * 1.8, rr * 1.8, rr * 1.8, cc => {
        const R = rnd(d.v + rr * 7 + 1);
        cc.fillStyle = d.scorch ? alpha(P.dark, 0.5) : alpha(mix(d.col, P.dark, 0.35), 0.55);
        cc.beginPath(); cc.arc(0, 0, rr * 0.75, 0, 7); cc.fill();
        for (let i = 0; i < 7; i++) { const a = R() * 6.28, dd = rr * (0.6 + R() * 0.9), r2 = rr * (0.12 + R() * 0.25); cc.beginPath(); cc.arc(Math.cos(a) * dd, Math.sin(a) * dd, r2, 0, 7); cc.fill(); }
      });
      put(c, s, d.x, d.y, d.rot, Math.min(1, d.life / d.max * 1.5) * (isDark ? 0.55 : 0.4));
    }
  }
  const clearDecals = () => { decals.length = 0; };

  // ---------- power-up icons: a tinted tile with the thing on it, each in its own colour (P.power)
  const GLYPH = {
    linter(c) { // a dart, flying up and right
      c.beginPath(); c.moveTo(-6, 6); c.lineTo(4, -4); c.stroke();
      c.beginPath(); c.moveTo(7.5, -7.5); c.lineTo(0.5, -5.5); c.lineTo(5.5, -0.5); c.closePath(); c.fill();
      c.beginPath(); c.moveTo(-6, 6); c.lineTo(-8.5, 3); c.moveTo(-6, 6); c.lineTo(-3, 8.5); c.stroke();
    },
    tests(c, col) { // a ticked box
      c.fillStyle = alpha(col, 0.3); c.beginPath(); c.roundRect(-7, -7, 14, 14, 3); c.fill(); c.stroke();
      c.lineWidth = 2.4; c.beginPath(); c.moveTo(-3.8, 0); c.lineTo(-0.8, 3.2); c.lineTo(4.2, -3.2); c.stroke();
    },
    review(c, col) { // a magnifier
      c.fillStyle = alpha(col, 0.25); c.lineWidth = 2.2; c.beginPath(); c.arc(-2, -2, 5.5, 0, 7); c.fill(); c.stroke();
      c.lineWidth = 3.2; c.beginPath(); c.moveTo(2.2, 2.2); c.lineTo(7, 7); c.stroke();
    },
    duck(c) { // a rubber duck
      c.beginPath(); c.ellipse(-0.5, 3, 7.5, 4.6, 0, 0, 7); c.fill();
      c.beginPath(); c.arc(3, -3.5, 3.8, 0, 7); c.fill();
      c.fillStyle = P.power.deploy; c.beginPath(); c.moveTo(6.2, -4.6); c.lineTo(10, -3.2); c.lineTo(6.2, -1.8); c.closePath(); c.fill();
      c.fillStyle = "rgb(30,30,36)"; c.beginPath(); c.arc(3.8, -4.4, 0.9, 0, 7); c.fill();
    },
    deploy(c, col) { // a crate coming down
      c.fillStyle = alpha(col, 0.35); c.beginPath(); c.roundRect(-6, -1, 12, 9, 1.5); c.fill(); c.stroke();
      c.beginPath(); c.moveTo(0, -1); c.lineTo(0, 8); c.stroke();
      c.beginPath(); c.moveTo(0, -10); c.lineTo(0, -4); c.moveTo(-2.8, -6.6); c.lineTo(0, -3.6); c.lineTo(2.8, -6.6); c.stroke();
    },
    migration(c, col) { // rings going out
      c.beginPath(); c.arc(0, 0, 2.6, 0, 7); c.fill();
      c.beginPath(); c.arc(0, 0, 6, 0, 7); c.stroke();
      c.strokeStyle = alpha(col, 0.5); c.beginPath(); c.arc(0, 0, 9.4, 0, 7); c.stroke();
    },
    pager(c) { // a bolt
      c.beginPath(); c.moveTo(2.5, -9.5); c.lineTo(-5.5, 1.5); c.lineTo(-0.5, 1.5); c.lineTo(-2.5, 9.5); c.lineTo(5.5, -2); c.lineTo(0.5, -2); c.closePath(); c.fill();
    },
    coffee(c, col) { // a mug, steaming
      c.beginPath(); c.roundRect(-6.5, -1.5, 10, 9, 2); c.fill();
      c.lineWidth = 2; c.beginPath(); c.arc(4, 2.8, 2.8, -Math.PI / 2, Math.PI / 2); c.stroke();
      c.strokeStyle = alpha(col, 0.8); c.lineWidth = 1.4;
      for (const x of [-3.5, 0.5]) { c.beginPath(); c.moveTo(x, -3.5); c.quadraticCurveTo(x - 2, -6, x, -8); c.quadraticCurveTo(x + 2, -10, x, -11); c.stroke(); }
    },
    desk(c) { // a standing desk with a laptop
      c.lineWidth = 2.4; c.beginPath(); c.moveTo(-8.5, -0.5); c.lineTo(8.5, -0.5); c.stroke();
      c.lineWidth = 1.8; c.beginPath(); c.moveTo(-6, -0.5); c.lineTo(-6, 8); c.moveTo(6, -0.5); c.lineTo(6, 8); c.moveTo(-8, 8); c.lineTo(-4, 8); c.moveTo(4, 8); c.lineTo(8, 8); c.stroke();
      c.beginPath(); c.roundRect(-4, -7, 7, 5, 1); c.fill();
    },
    monitor(c, col) { // two screens
      c.fillStyle = alpha(col, 0.3);
      for (const x of [-9.5, 0.5]) { c.beginPath(); c.roundRect(x, -6.5, 9, 7, 1.2); c.fill(); c.stroke(); }
      c.beginPath(); c.moveTo(-5, 0.5); c.lineTo(-5, 5); c.moveTo(5, 0.5); c.lineTo(5, 5); c.moveTo(-8, 5.5); c.lineTo(8, 5.5); c.stroke();
    },
    docs(c, col) { // a page with lines
      c.fillStyle = alpha(col, 0.3); c.beginPath(); c.moveTo(-6, -8.5); c.lineTo(2.5, -8.5); c.lineTo(6.5, -4.5); c.lineTo(6.5, 8.5); c.lineTo(-6, 8.5); c.closePath(); c.fill(); c.stroke();
      c.lineWidth = 1.5; c.beginPath(); for (const y of [-2.5, 0.8, 4.1]) { c.moveTo(-3, y); c.lineTo(3.5, y); } c.stroke();
    },
    owners(c) { // a heart
      c.beginPath(); c.moveTo(0, 7.5); c.bezierCurveTo(-11, 0, -6.5, -10, 0, -4); c.bezierCurveTo(6.5, -10, 11, 0, 0, 7.5); c.fill();
    },
    retry(c) { // a circular arrow
      c.lineWidth = 2.4; c.beginPath(); c.arc(0, 0.5, 6.5, -Math.PI * 0.35, Math.PI * 1.35); c.stroke();
      const a = -Math.PI * 0.35, x = Math.cos(a) * 6.5, y = 0.5 + Math.sin(a) * 6.5;
      c.beginPath(); c.moveTo(x + 4, y - 1); c.lineTo(x - 1, y - 3.5); c.lineTo(x + 0.5, y + 3); c.closePath(); c.fill();
    },
    gc(c, col) { // a bin
      c.fillStyle = alpha(col, 0.3); c.beginPath(); c.moveTo(-5.5, -4); c.lineTo(5.5, -4); c.lineTo(4.3, 8); c.lineTo(-4.3, 8); c.closePath(); c.fill(); c.stroke();
      c.lineWidth = 2.2; c.beginPath(); c.moveTo(-7.5, -5.5); c.lineTo(7.5, -5.5); c.moveTo(-2, -8); c.lineTo(2, -8); c.stroke();
      c.lineWidth = 1.4; c.beginPath(); c.moveTo(-1.8, -1); c.lineTo(-1.5, 5.5); c.moveTo(1.8, -1); c.lineTo(1.5, 5.5); c.stroke();
    },
    breakpoint(c) { // the red dot in the gutter
      c.beginPath(); c.arc(0, 0, 7, 0, 7); c.fill();
      c.fillStyle = "rgba(255,255,255,0.55)"; c.beginPath(); c.arc(-2.2, -2.4, 2.2, 0, 7); c.fill();
    },
    coverage(c, col) { // a pie, mostly covered
      c.fillStyle = alpha(col, 0.3); c.beginPath(); c.arc(0, 0, 7.5, 0, 7); c.fill();
      c.fillStyle = col; c.beginPath(); c.moveTo(0, 0); c.arc(0, 0, 7.5, -Math.PI / 2, Math.PI * 1.1); c.closePath(); c.fill();
    },
    health(c) { // a heartbeat
      c.lineWidth = 2.2; c.beginPath(); c.moveTo(-9, 1); c.lineTo(-4.5, 1); c.lineTo(-2.5, -6); c.lineTo(0.5, 7); c.lineTo(3, -2); c.lineTo(4.5, 1); c.lineTo(9, 1); c.stroke();
    },
    balancer(c) { // one box splitting to three
      c.lineWidth = 1.6; c.beginPath(); c.moveTo(0, -4); c.lineTo(0, -1); c.moveTo(-6.5, 3.5); c.lineTo(-6.5, 1); c.lineTo(6.5, 1); c.lineTo(6.5, 3.5); c.moveTo(0, 1); c.lineTo(0, 3.5); c.stroke();
      c.beginPath(); c.roundRect(-3.5, -9, 7, 5, 1.2); c.fill();
      for (const x of [-6.5, 0, 6.5]) { c.beginPath(); c.roundRect(x - 2.6, 3.5, 5.2, 5, 1); c.fill(); }
    },
    pizza(c, col) { // a slice: crust at the top, cheese, two pepperoni
      c.fillStyle = alpha(col, 0.85); c.beginPath(); c.moveTo(-7.5, -5.5); c.lineTo(7.5, -5.5); c.lineTo(0, 9); c.closePath(); c.fill();
      c.lineWidth = 3; c.beginPath(); c.moveTo(-8, -6.5); c.quadraticCurveTo(0, -9.5, 8, -6.5); c.stroke();
      c.fillStyle = "rgb(214,58,48)"; c.beginPath(); c.arc(-2.2, -1.6, 1.8, 0, 7); c.arc(1.8, 2.6, 1.6, 0, 7); c.fill();
    },
    sync(c) { // a magnet
      c.lineWidth = 4.2; c.lineCap = "butt"; c.beginPath(); c.arc(0, -0.5, 5.5, Math.PI, 0, true); c.moveTo(-5.5, -0.5); c.lineTo(-5.5, -7); c.moveTo(5.5, -0.5); c.lineTo(5.5, -7); c.stroke();
      c.strokeStyle = "rgb(240,240,248)"; c.beginPath(); c.moveTo(-5.5, -5); c.lineTo(-5.5, -8); c.moveTo(5.5, -5); c.lineTo(5.5, -8); c.stroke();
    },
    hotfix(c, col) { // a bomb, lit
      c.beginPath(); c.arc(-1, 2, 6.5, 0, 7); c.fill();
      c.lineWidth = 2; c.beginPath(); c.moveTo(3, -3); c.quadraticCurveTo(5, -7, 8, -6.5); c.stroke();
      c.fillStyle = P.power.star; c.beginPath(); c.arc(8.4, -7, 2.2, 0, 7); c.fill();
      c.fillStyle = alpha(P.light, 0.6); c.beginPath(); c.arc(-3.4, -0.4, 1.8, 0, 7); c.fill();
    },
    freeze(c) { // a snowflake
      c.lineWidth = 2;
      for (let i = 0; i < 3; i++) {
        c.save(); c.rotate(i * Math.PI / 3);
        c.beginPath(); c.moveTo(0, -8.5); c.lineTo(0, 8.5);
        for (const y of [-5.5, 5.5]) { const d = Math.sign(y) * 2.6; c.moveTo(0, y); c.lineTo(-2.6, y + d); c.moveTo(0, y); c.lineTo(2.6, y + d); }
        c.stroke(); c.restore();
      }
    },
    growth(c) { // a chart going up
      c.lineWidth = 2.2; c.beginPath(); c.moveTo(-8, 6); c.lineTo(-3, 0); c.lineTo(1, 3); c.lineTo(7, -5); c.stroke();
      c.beginPath(); c.moveTo(8.5, -7); c.lineTo(2.5, -6.5); c.lineTo(8, -1); c.closePath(); c.fill();
    },
    coin(c, col) { // a coin with a star on it
      c.beginPath(); c.arc(0, 0, 7.5, 0, 7); c.fill();
      c.strokeStyle = alpha(P.dark, 0.35); c.lineWidth = 1.2; c.beginPath(); c.arc(0, 0, 5.4, 0, 7); c.stroke();
      c.fillStyle = alpha(P.dark, 0.4); c.beginPath();
      for (let i = 0; i < 10; i++) { const a = -Math.PI / 2 + i * Math.PI / 5, d = i % 2 ? 1.5 : 3.6; c.lineTo(Math.cos(a) * d, Math.sin(a) * d); }
      c.closePath(); c.fill();
    },
    cards(c, col) { // a hand of cards, fanned
      for (const [a, f] of [[-0.35, 0.35], [0, 0.6], [0.35, 1]]) {
        c.save(); c.rotate(a); c.fillStyle = alpha(col, f); c.beginPath(); c.roundRect(-3.5, -8, 7, 11, 1.4); c.fill(); c.restore();
      }
    },
    crit(c) { // a crosshair
      c.lineWidth = 2; c.beginPath(); c.arc(0, 0, 6, 0, 7); c.stroke();
      c.beginPath(); c.moveTo(0, -9); c.lineTo(0, -3.5); c.moveTo(0, 9); c.lineTo(0, 3.5); c.moveTo(-9, 0); c.lineTo(-3.5, 0); c.moveTo(9, 0); c.lineTo(3.5, 0); c.stroke();
      c.beginPath(); c.arc(0, 0, 1.6, 0, 7); c.fill();
    },
    brutal(c) { // a burst
      c.beginPath();
      for (let i = 0; i < 16; i++) { const a = i * Math.PI / 8, d = i % 2 ? 3.6 : 8.5; c.lineTo(Math.cos(a) * d, Math.sin(a) * d); }
      c.closePath(); c.fill();
    },
    execute(c, col) { // a nearly empty health bar, struck through
      c.lineWidth = 1.6; c.beginPath(); c.roundRect(-8.5, -3.5, 17, 7, 2); c.stroke();
      c.beginPath(); c.roundRect(-7, -2, 4, 4, 1); c.fill();
      c.lineWidth = 2.2; c.beginPath(); c.moveTo(4, -9); c.lineTo(-1, 9); c.stroke();
    },
    apex(c) { // a crown
      c.beginPath(); c.moveTo(-8, 6); c.lineTo(-8, -4); c.lineTo(-4, 0); c.lineTo(0, -7); c.lineTo(4, 0); c.lineTo(8, -4); c.lineTo(8, 6); c.closePath(); c.fill();
    },
    scope(c, col) { // rings going out from a dot
      c.beginPath(); c.arc(0, 0, 2.2, 0, 7); c.fill();
      c.lineWidth = 1.8; c.beginPath(); c.arc(0, 0, 5, 0, 7); c.stroke();
      c.strokeStyle = alpha(col, 0.55); c.beginPath(); c.arc(0, 0, 8.3, 0, 7); c.stroke();
    },
    knock(c) { // two chevrons, pushing out
      c.lineWidth = 2.4;
      for (const x of [-3.5, 2.5]) { c.beginPath(); c.moveTo(x, -6); c.lineTo(x + 5, 0); c.lineTo(x, 6); c.stroke(); }
    },
    affliction(c, col) { // an hourglass
      c.lineWidth = 1.8; c.beginPath(); c.moveTo(-6, -8); c.lineTo(6, -8); c.moveTo(-6, 8); c.lineTo(6, 8); c.stroke();
      c.fillStyle = alpha(col, 0.35); c.beginPath(); c.moveTo(-5, -7); c.lineTo(5, -7); c.lineTo(0, 0); c.lineTo(5, 7); c.lineTo(-5, 7); c.lineTo(0, 0); c.closePath(); c.fill(); c.stroke();
      c.fillStyle = col; c.beginPath(); c.moveTo(-3.5, 7); c.lineTo(3.5, 7); c.lineTo(0, 3); c.closePath(); c.fill();
    },
    pierce(c) { // an arrow through a bar
      c.lineWidth = 2.2; c.beginPath(); c.moveTo(-9, 0); c.lineTo(6, 0); c.stroke();
      c.beginPath(); c.moveTo(9.5, 0); c.lineTo(4, -4); c.lineTo(4, 4); c.closePath(); c.fill();
      c.globalAlpha = 0.55; c.beginPath(); c.roundRect(-2, -8, 4, 16, 1.5); c.fill(); c.globalAlpha = 1;
    },
    ricochet(c) { // a path bouncing
      c.lineWidth = 2.2; c.beginPath(); c.moveTo(-9, 6); c.lineTo(-3, -5); c.lineTo(3, 5); c.lineTo(6, -2); c.stroke();
      c.beginPath(); c.moveTo(8.5, -7); c.lineTo(3.5, -4.5); c.lineTo(8, -0.5); c.closePath(); c.fill();
    },
    barrier(c, col) { // a shield
      c.fillStyle = alpha(col, 0.35); c.lineWidth = 1.8;
      c.beginPath(); c.moveTo(0, -8.5); c.lineTo(7, -5.5); c.lineTo(6, 2); c.quadraticCurveTo(4, 6.5, 0, 9); c.quadraticCurveTo(-4, 6.5, -6, 2); c.lineTo(-7, -5.5); c.closePath(); c.fill(); c.stroke();
      c.beginPath(); c.moveTo(0, -5.5); c.lineTo(0, 6); c.stroke();
    },
    evasion(c, col) { // a figure dashing, with speed lines
      c.beginPath(); c.arc(3, -5, 2.6, 0, 7); c.fill();
      c.lineWidth = 2.4; c.beginPath(); c.moveTo(2, -1.5); c.lineTo(0, 4); c.lineTo(3.5, 8); c.moveTo(0, 4); c.lineTo(-3, 8); c.stroke();
      c.strokeStyle = alpha(col, 0.55); c.lineWidth = 1.6; c.beginPath(); c.moveTo(-9, -3); c.lineTo(-3.5, -3); c.moveTo(-9, 1); c.lineTo(-4.5, 1); c.stroke();
    },
    thorns(c) { // a spiky ring
      c.lineWidth = 2; c.beginPath(); c.arc(0, 0, 4.5, 0, 7); c.stroke();
      c.beginPath();
      for (let i = 0; i < 8; i++) { const a = i * Math.PI / 4, b = a + 0.3, e = a - 0.3; c.moveTo(Math.cos(e) * 4.5, Math.sin(e) * 4.5); c.lineTo(Math.cos(a) * 9, Math.sin(a) * 9); c.lineTo(Math.cos(b) * 4.5, Math.sin(b) * 4.5); }
      c.fill();
    },
    mercy(c, col) { // a big red button
      c.fillStyle = alpha(col, 0.35); c.beginPath(); c.roundRect(-8.5, 2, 17, 6, 2); c.fill();
      c.fillStyle = col; c.beginPath(); c.ellipse(0, 1.5, 6.5, 5, 0, Math.PI, 0); c.lineTo(6.5, 3.5); c.lineTo(-6.5, 3.5); c.closePath(); c.fill();
      c.fillStyle = "rgba(255,255,255,0.5)"; c.beginPath(); c.ellipse(-2.4, -1.4, 2, 1.2, -0.3, 0, 7); c.fill();
    },
    impulse(c) { // a lightning bolt with speed lines
      c.beginPath(); c.moveTo(2, -9); c.lineTo(-4, 1); c.lineTo(0.5, 1); c.lineTo(-2, 9); c.lineTo(5, -2); c.lineTo(0.5, -2); c.closePath(); c.fill();
      c.lineWidth = 1.6; c.beginPath(); c.moveTo(-9, -4); c.lineTo(-5.5, -4); c.moveTo(-9.5, 3.5); c.lineTo(-6.5, 3.5); c.stroke();
    },
    spoils(c, col) { // a pile of gems
      for (const [x, y, r] of [[-4, 3, 4], [4, 3, 4], [0, -3.5, 4.5]]) {
        c.beginPath(); c.moveTo(x, y - r); c.lineTo(x + r * 0.8, y); c.lineTo(x, y + r); c.lineTo(x - r * 0.8, y); c.closePath(); c.fill();
      }
      c.fillStyle = "rgba(255,255,255,0.45)"; c.beginPath(); c.moveTo(0, -8); c.lineTo(1.8, -3.5); c.lineTo(0, -3.5); c.closePath(); c.fill();
    },
    jackpot(c) { // three coins stacked
      for (const [x, y] of [[-3.5, 4], [3.5, 4], [0, -3]]) { c.beginPath(); c.arc(x, y, 4.2, 0, 7); c.fill(); }
      c.strokeStyle = alpha(P.dark, 0.35); c.lineWidth = 1;
      for (const [x, y] of [[-3.5, 4], [3.5, 4], [0, -3]]) { c.beginPath(); c.arc(x, y, 2.4, 0, 7); c.stroke(); }
    },
    headstart(c) { // a flag
      c.lineWidth = 2; c.beginPath(); c.moveTo(-6, 9); c.lineTo(-6, -8.5); c.stroke();
      c.beginPath(); c.moveTo(-5, -8); c.quadraticCurveTo(0, -10, 7.5, -6); c.lineTo(7.5, 1); c.quadraticCurveTo(0, -2.5, -5, 0); c.closePath(); c.fill();
    },
    toolbox(c, col) { // a toolbox
      c.lineWidth = 1.8; c.beginPath(); c.roundRect(-4, -8, 8, 5, 1.5); c.stroke();
      c.beginPath(); c.roundRect(-8.5, -3.5, 17, 11.5, 2); c.fill();
      c.fillStyle = alpha(P.dark, 0.4); c.fillRect(-8.5, 0.5, 17, 1.6); c.beginPath(); c.roundRect(-1.8, -0.5, 3.6, 3.6, 0.8); c.fill();
    },
    allround(c) { // a five-point star
      c.beginPath();
      for (let i = 0; i < 10; i++) { const a = -Math.PI / 2 + i * Math.PI / 5, d = i % 2 ? 3.6 : 8.8; c.lineTo(Math.cos(a) * d, Math.sin(a) * d + 0.6); }
      c.closePath(); c.fill();
    },
    quester(c, col) { // a checklist
      c.lineWidth = 1.8;
      for (const y of [-5.5, 0.5, 6.5]) { c.beginPath(); c.moveTo(-1, y); c.lineTo(8, y); c.stroke(); }
      c.lineWidth = 2; c.beginPath(); c.moveTo(-8.5, -5.5); c.lineTo(-6.5, -3.5); c.lineTo(-3, -8); c.moveTo(-8.5, 0.5); c.lineTo(-6.5, 2.5); c.lineTo(-3, -2); c.stroke();
      c.strokeStyle = alpha(col, 0.45); c.beginPath(); c.roundRect(-8, 4.5, 4, 4, 1); c.stroke();
    },
    crunch(c, col) { // a flame
      c.beginPath(); c.moveTo(0, 9); c.bezierCurveTo(-8, 8, -8, 0, -3, -4); c.bezierCurveTo(-2, -1, -1, 0, 0, 0); c.bezierCurveTo(0, -4, 1, -7, 3, -9);
      c.bezierCurveTo(6, -4, 8, 1, 6, 5); c.bezierCurveTo(5, 7.5, 3, 9, 0, 9); c.fill();
      c.fillStyle = "rgba(255,240,180,0.75)"; c.beginPath(); c.moveTo(0, 8); c.bezierCurveTo(-3.5, 7.5, -3.5, 3.5, -0.5, 1.5); c.bezierCurveTo(1, 3.5, 3.5, 4.5, 2.5, 6.5); c.closePath(); c.fill();
    },
    heal(c) { // a plus
      c.beginPath(); c.roundRect(-2.6, -7.5, 5.2, 15, 1.5); c.roundRect(-7.5, -2.6, 15, 5.2, 1.5); c.fill();
    },
  };
  /** A power-up's colour: its own, a little deeper on a light page. */
  const powerColor = id => { const c = P.power[id] || P.accent; return isDark ? c : mix(c, P.dark, 0.18); };
  /**
   * A power-up's icon, filling a size × size square at (0, 0) of c. id: a weapon, a perk or "heal"; star: a
   * combination (the weapon's icon with a gold star).
   */
  function icon(c, id, size, star) {
    const col = powerColor(id), k = size / 24;
    c.save(); c.scale(k, k);
    c.fillStyle = alpha(col, isDark ? 0.16 : 0.12); c.strokeStyle = alpha(col, 0.45); c.lineWidth = 1;
    c.beginPath(); c.roundRect(0.5, 0.5, 23, 23, 6); c.fill(); c.stroke();
    c.translate(12, 12.5);
    c.fillStyle = col; c.strokeStyle = col; c.lineWidth = 1.8; c.lineCap = "round"; c.lineJoin = "round";
    (GLYPH[id] || (cc => { cc.beginPath(); cc.arc(0, 0, 5, 0, 7); cc.fill(); }))(c, col);
    c.restore();
    if (star) {
      c.save(); c.scale(k, k); c.translate(19.5, 4.5);
      c.beginPath();
      for (let i = 0; i < 10; i++) { const a = -Math.PI / 2 + i * Math.PI / 5, r = i % 2 ? 2.2 : 5; c.lineTo(Math.cos(a) * r, Math.sin(a) * r); }
      c.closePath(); c.fillStyle = P.power.star; c.fill(); c.strokeStyle = alpha(P.dark, 0.6); c.lineWidth = 1; c.stroke();
      c.restore();
    }
  }

  // ---------- on screen: vignette, low health
  let vig = null;
  function vignette(c, W, H, low, t) {
    if (reduce) return;
    if (!vig || vig.W !== W || vig.H !== H) {
      const g = c.createRadialGradient(W / 2, H / 2, Math.min(W, H) * 0.35, W / 2, H / 2, Math.hypot(W, H) * 0.6);
      g.addColorStop(0, alpha(P.dark, 0)); g.addColorStop(1, alpha(P.dark, isDark ? 0.55 : 0.18));
      vig = { W, H, g };
    }
    c.fillStyle = vig.g; c.fillRect(0, 0, W, H);
    if (low > 0) {
      const g = c.createRadialGradient(W / 2, H / 2, Math.min(W, H) * 0.3, W / 2, H / 2, Math.hypot(W, H) * 0.6);
      g.addColorStop(0, alpha(P.bad, 0)); g.addColorStop(1, alpha(P.bad, low * (0.25 + 0.12 * Math.sin(t * 6))));
      c.fillStyle = g; c.fillRect(0, 0, W, H);
    }
  }

  return {
    theme, begin, world, mix, alpha, rgb, icon, powerColor, get P() { return P; }, get dark() { return isDark; },
    bug, bugAt, shadows, dev, thing, behind, depth, ground, gem, foe, shot, aura, orbiter, glow, splat, drawDecals, clearDecals, vignette,
  };
});
