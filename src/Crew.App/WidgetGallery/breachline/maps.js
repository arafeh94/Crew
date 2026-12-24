// Breachline's five maps, as data, and the solid world built from them. Plans are drawn on a 100 x 80 grid; `scale` is
// metres per square. Heights are metres. Loaded by index.html (window.BreachMaps) and by the node tests.
(function (root, make) { if (typeof module === "object" && module.exports) module.exports = make(); else root.BreachMaps = make(); })(typeof self !== "undefined" ? self : this, function () {
  const GW = 100, GH = 80;
  // floors: [x, y, w, h]. levels: [x, y, w, h, from, to, axis] (a slope when `to` is given). cover: [x, y, w, h, height, kind].
  // low: blocks that aren't full walls [x, y, w, h, height]. boxes: [x, y, w, h, bottom, top, kind].
  const MAPS = [
    { id: "coldwater", name: "Coldwater", note: "Normal. A mountain dam, two sites", size: "Normal", mode: "jammer", team: 5, time: 115, scale: .8, wall: 6, look: "dam",
      twist: "The low tunnel floods with 0:45 left.",
      floors: [[34, 33, 30, 12], [8, 8, 6, 24], [8, 8, 42, 8], [50, 10, 8, 6], [8, 50, 6, 21], [8, 64, 40, 7], [48, 65, 8, 5], [18, 37, 16, 5], [64, 37, 18, 5], [38, 16, 5, 17], [59, 24, 5, 9], [87, 12, 5, 19], [80, 12, 12, 5], [87, 49, 5, 20], [78, 64, 14, 5], [44, 45, 6, 19]],
      sites: [[58, 5, 22, 19], [56, 57, 22, 18]], atk: [4, 32, 14, 18], dfn: [82, 31, 14, 18],
      levels: [[44, 45, 6, 4, 0, -1.7, "y"], [44, 49, 6, 11, -1.7], [44, 60, 6, 4, -1.7, 0, "y"]],
      cover: [[64, 10, 4, 4, 1.3, "machine"], [72, 16, 5, 3, 2.3, "container"], [62, 18, 3, 3, 1.1, "crate"], [75, 8, 2, 3, 1.1, "crate"], [61, 62, 5, 3, 2.3, "container"], [70, 67, 4, 4, 1.3, "machine"], [71, 59, 3, 3, 1.1, "crate"], [58, 70, 3, 2, 1.1, "crate"], [45, 36, 3, 3, 1.2, "crate"], [53, 40, 5, 2, 1, "barrier"], [38, 41, 2, 2, 1.1, "crate"], [24, 10, 3, 3, 1.2, "crate"], [34, 12, 4, 2, 1, "barrier"], [22, 66, 3, 3, 1.2, "crate"], [36, 64, 3, 3, 1.2, "crate"], [70, 37, 2, 2, 1.1, "crate"], [26, 40, 2, 2, 1.1, "crate"]],
      boxes: [[44, 48, 6, 13, .75, 6, "wall"], [58, 5, 22, 19, 5.6, 5.9, "roof"], [56, 57, 22, 18, 5.6, 5.9, "roof"]],
      flood: [44, 45, 6, 19], via: [[11, 12], [40, 24], [26, 39], [49, 39], [11, 67], [30, 67]],
      labels: [[11, 41, "Boat dock"], [89, 40, "Control room"], [28, 12, "Pipe gallery"], [49, 39, "Crest road"], [28, 67, "Fish ladder"], [69, 14, "Turbine hall"], [67, 66, "Spillway"], [47, 54, "Low tunnel"], [89, 22, "North stairs"], [89, 60, "South stairs"]] },
    { id: "harrow-quarry", name: "Harrow Quarry", note: "Big. Marble terraces, two sites", size: "Big", mode: "jammer", team: 5, time: 135, scale: 1.2, wall: 8, look: "quarry",
      twist: "A stone train crosses the quarry floor every 25 seconds.",
      floors: [[6, 8, 7, 24], [6, 8, 30, 8], [34, 10, 28, 7], [44, 16, 6, 14], [14, 36, 20, 7], [32, 28, 30, 22], [60, 36, 28, 6], [64, 18, 6, 20], [6, 48, 7, 24], [6, 66, 34, 8], [38, 66, 22, 7], [50, 48, 6, 20], [22, 42, 6, 26], [88, 10, 7, 20], [80, 10, 14, 7], [88, 44, 7, 26], [80, 64, 14, 7], [72, 40, 6, 22]],
      sites: [[60, 3, 22, 17], [58, 60, 24, 17]], atk: [3, 29, 13, 21], dfn: [85, 28, 13, 18],
      levels: [[6, 8, 30, 8, 2.4], [34, 10, 22, 7, 2.4], [6, 16, 7, 13, 2.4, 0, "y"], [44, 17, 6, 11, 2.4, 0, "y"], [56, 10, 4, 7, 2.4, 0, "x"]],
      low: [[13, 16, 31, 12, 2.5], [50, 17, 10, 11, 2.5]],
      cover: [[16, 10, 4, 2, 3.5, "marble"], [27, 13, 4, 2, 3.5, "marble"], [48, 11, 3, 2, 3.5, "marble"], [63, 6, 4, 4, 1.4, "machine"], [75, 13, 4, 3, 2.2, "marble"], [76, 5, 3, 3, 1.2, "marble"], [68, 14, 2, 3, 1.2, "crate"], [34, 31, 4, 3, 1.3, "marble"], [54, 31, 5, 3, 2.4, "marble"], [52, 43, 4, 3, 1.3, "marble"], [34, 44, 3, 3, 2.2, "marble"], [46, 37, 3, 3, 1.3, "machine"], [61, 63, 5, 3, 2.3, "container"], [75, 71, 4, 3, 1.3, "marble"], [74, 63, 3, 3, 1.2, "crate"], [66, 70, 3, 3, 2.2, "marble"], [18, 68, 3, 2, 1.2, "crate"], [30, 71, 4, 2, 1.3, "marble"], [47, 67, 3, 2, 1.2, "crate"], [23, 54, 2, 3, 1.2, "crate"], [67, 28, 2, 2, 1.2, "crate"], [66, 37, 3, 2, 1.2, "marble"], [78, 39, 3, 2, 1.2, "crate"], [22, 37, 3, 2, 1.2, "marble"]],
      boxes: [[60, 3, 22, 17, 7, 7.4, "roof"]],
      cart: { x: 41, from: 20, to: 58, every: 25 }, via: [[9, 12], [47, 13], [24, 39], [47, 39], [66, 28], [9, 69], [25, 56], [47, 69], [53, 55]],
      labels: [[9, 39, "Rail yard"], [91, 37, "Site office"], [21, 12, "Upper terrace"], [45, 13, "Upper terrace"], [71, 11, "Saw hall"], [47, 39, "Quarry floor"], [70, 68, "Crane pit"], [22, 70, "Haul road"], [25, 55, "Water cut"], [91, 20, "North road"], [91, 57, "South road"]] },
    { id: "glasshouse", name: "Glasshouse", note: "Very small. Every pane can break", size: "Very small", mode: "jammer", team: 3, time: 70, scale: .42, wall: 3.6, look: "garden",
      twist: "Shoot out the palm house's glass to open new angles.",
      floors: [[14, 8, 72, 9], [14, 8, 7, 24], [79, 8, 7, 24], [14, 63, 72, 9], [14, 48, 7, 24], [79, 48, 7, 24], [18, 36, 18, 8], [64, 36, 18, 8], [46, 15, 8, 7], [46, 58, 8, 7]],
      sites: [[34, 20, 32, 40]], atk: [6, 30, 15, 20], dfn: [79, 30, 15, 20],
      levels: [[14, 63, 72, 9, -.8], [14, 50, 7, 13, 0, -.8, "y"], [79, 50, 7, 13, 0, -.8, "y"], [46, 60, 8, 3, 0, -.8, "y"]],
      low: [[21, 17, 13, 19, .4], [21, 44, 13, 19, .4], [66, 17, 13, 19, .4], [66, 44, 13, 19, .4], [34, 17, 12, 3, .4], [54, 17, 12, 3, .4], [34, 60, 12, 3, .4], [54, 60, 12, 3, .4]],
      cover: [[38, 24, 7, 3, 1.1, "planter"], [55, 24, 7, 3, 1.1, "planter"], [38, 53, 7, 3, 1.1, "planter"], [55, 53, 7, 3, 1.1, "planter"], [40, 36, 3, 8, 1.3, "planter"], [57, 36, 3, 8, 1.3, "planter"], [48, 30, 4, 3, 2, "urn"], [30, 9, 5, 2, 1.1, "planter"], [62, 13, 5, 2, 1.1, "planter"], [30, 69, 5, 2, .4, "planter"], [62, 64, 5, 2, .4, "planter"], [26, 37, 2, 3, 1.1, "crate"], [71, 40, 2, 3, 1.1, "crate"]],
      boxes: [], glass: [[34, 20, 12, 0], [54, 20, 12, 0], [34, 60, 12, 0], [54, 60, 12, 0], [34, 20, 0, 16], [34, 44, 0, 16], [66, 20, 0, 16], [66, 44, 0, 16]],
      via: [[50, 12], [27, 40], [50, 67]], labels: [[13, 40, "Potting shed"], [86, 40, "Boiler room"], [50, 12, "Seed beds"], [50, 40, "Palm house"], [50, 68, "Canal walk"]] },
    { id: "last-carousel", name: "Last Carousel", note: "Very small. Last team standing", size: "Very small", mode: "stand", team: 3, time: 60, scale: .42, wall: 3.4, look: "fair",
      twist: "The carousel's cover keeps moving. Shoot the box to stop it.",
      floors: [[12, 26, 8, 30], [40, 10, 36, 8], [24, 62, 36, 8], [80, 24, 8, 30], [34, 24, 8, 9], [58, 47, 8, 9], [24, 50, 14, 8], [62, 22, 14, 8], [10, 8, 32, 20], [58, 52, 32, 20]], circle: [50, 40, 19],
      sites: [], atk: [8, 54, 18, 18], dfn: [74, 8, 18, 18], levels: [], ring: [50, 40, 12.5, .25],
      cover: [[15, 11, 4, 5, 1.8, "arcade"], [24, 18, 8, 3, 1.8, "arcade"], [33, 11, 4, 5, 1.8, "arcade"], [62, 60, 1, 8, 2.2, "mirror"], [70, 56, 1, 8, 2.2, "mirror"], [78, 60, 1, 8, 2.2, "mirror"], [54, 12, 4, 3, 1.1, "crate"], [40, 65, 4, 3, 1.1, "crate"], [14, 40, 3, 3, 1.1, "crate"], [83, 38, 3, 3, 1.1, "crate"]],
      boxes: [], via: [[16, 40], [50, 14], [50, 57], [84, 40], [26, 14], [74, 68]], labels: [[17, 63, "Ticket gate"], [83, 17, "Workshop"], [26, 18, "Arcade"], [74, 62, "Mirror hall"], [50, 40, "Carousel"]] },
    { id: "freight-depot", name: "Freight Depot", note: "Rescue. Hostages on a train", size: "Rescue", mode: "rescue", team: 5, time: 125, scale: .8, wall: 6, look: "snow",
      twist: "Once a round the defenders can move the train one carriage along.",
      floors: [[16, 34, 80, 12], [16, 24, 68, 10], [16, 46, 68, 10], [24, 5, 34, 16], [64, 5, 18, 16], [30, 20, 6, 5], [48, 20, 6, 5], [70, 20, 6, 5], [57, 10, 8, 6], [22, 61, 50, 13], [32, 55, 6, 7], [58, 55, 6, 7], [6, 9, 7, 21], [6, 9, 19, 7], [6, 50, 7, 21], [6, 64, 17, 7], [71, 63, 14, 6], [87, 45, 7, 7]],
      sites: [], atk: [3, 29, 13, 22], dfn: [84, 51, 14, 18],
      levels: [[16, 34, 80, 12, -1.1], [16, 34, 5, 12, 0, -1.1, "x"], [87, 45, 7, 6, -1.1, 0, "y"]],
      cover: [[28, 26, 4, 2, 1.2, "crate"], [44, 26, 4, 2, 1.2, "crate"], [66, 27, 4, 3, 1.2, "crate"], [28, 51, 4, 3, 1.2, "crate"], [46, 49, 5, 2, 1, "barrier"], [66, 51, 4, 3, 1.2, "crate"], [28, 9, 26, 2, .95, "belt"], [28, 15, 26, 2, .95, "belt"], [67, 8, 4, 3, 1, "bench"], [75, 14, 4, 3, 1, "bench"], [27, 64, 6, 4, 1.6, "coal"], [43, 69, 5, 3, 1.6, "coal"], [62, 65, 5, 3, 2.3, "container"], [12, 11, 1, 3, 1.1, "crate"], [52, 63, 3, 3, 1.2, "crate"]],
      boxes: [[24, 5, 34, 16, 5.2, 5.5, "roof"], [64, 5, 18, 16, 5.2, 5.5, "roof"], [17, 30, 4, 20, 2.75, 3, "deck"], [80, 30, 3, 20, 2.75, 3, "deck"], [21, 30, 44, 3.5, 2.8, 3, "canopy"]],
      stairs: [[17, 25, 4, 5, 0, 3, "y"], [17, 50, 4, 5, 3, 0, "y"], [80, 25, 3, 5, 0, 3, "y"], [80, 50, 3, 5, 3, 0, "y"]],
      train: { x: 22, y: 34.4, w: 13, h: 11.2, step: 14.5, count: 4, hold: 2 }, via: [[9, 14], [40, 13], [54, 13], [73, 17], [40, 28], [10, 67], [46, 66], [40, 52]],
      labels: [[9, 40, "Snowplough"], [91, 60, "Signal cabin"], [41, 13, "Sorting hall"], [73, 12, "Waiting room"], [50, 28, "Platform 1"], [50, 52, "Platform 2"], [47, 67, "Coal yard"], [50, 40, "The train"]] },
  ];
  const byId = id => MAPS.find(m => m.id === id);
  const inside = (r, x, y) => x >= r[0] && x < r[0] + r[2] && y >= r[1] && y < r[1] + r[3];

  /** The solid world of a map: which squares have floor, how high, and every box that stops a body or a bullet. */
  function build(map) {
    const S = map.scale, walk = new Uint8Array(GW * GH), solids = [];
    const rects = [...map.floors, ...map.sites, map.atk, map.dfn], c = map.circle;
    for (let y = 0; y < GH; y++) for (let x = 0; x < GW; x++) if (rects.some(r => inside(r, x + .5, y + .5)) || (c && Math.hypot(x + .5 - c[0], y + .5 - c[1]) < c[2])) walk[y * GW + x] = 1;
    const box = (x, y, w, h, y0, y1, kind, more) => { const s = { x0: x * S, x1: (x + w) * S, z0: y * S, z1: (y + h) * S, y0, y1, kind, ...more }; solids.push(s); return s; };
    // walls: the squares without floor near a floor, joined into large boxes
    const kindOf = new Int8Array(GW * GH).fill(-1), low = map.low || [];
    for (let y = 0; y < GH; y++) for (let x = 0; x < GW; x++) {
      if (walk[y * GW + x]) continue; let near = false;
      for (let j = -2; j <= 2 && !near; j++) for (let i = -2; i <= 2; i++) { const a = x + i, b = y + j; if (a >= 0 && b >= 0 && a < GW && b < GH && walk[b * GW + a]) { near = true; break; } }
      const l = low.findIndex(r => inside(r, x + .5, y + .5)); if (l >= 0) kindOf[y * GW + x] = l + 1; else if (near) kindOf[y * GW + x] = 0;
    }
    const done = new Uint8Array(GW * GH);
    for (let y = 0; y < GH; y++) for (let x = 0; x < GW; x++) {
      const k = kindOf[y * GW + x]; if (k < 0 || done[y * GW + x]) continue;
      let w = 1; while (x + w < GW && kindOf[y * GW + x + w] === k && !done[y * GW + x + w]) w++;
      let h = 1; grow: while (y + h < GH) { for (let i = 0; i < w; i++) if (kindOf[(y + h) * GW + x + i] !== k || done[(y + h) * GW + x + i]) break grow; h++; }
      for (let j = 0; j < h; j++) for (let i = 0; i < w; i++) done[(y + j) * GW + x + i] = 1;
      box(x, y, w, h, -4, k ? low[k - 1][4] : map.wall, k ? "low" : "wall");
    }
    const levels = map.levels || [], ring = map.ring;
    const levelOf = new Int16Array(GW * GH).fill(-1); for (let y = 0; y < GH; y++) for (let x = 0; x < GW; x++) levels.forEach((l, i) => { if (inside(l, x + .5, y + .5)) levelOf[y * GW + x] = i; });
    const levelIn = (i, px, py) => { if (i < 0) return 0; const l = levels[i]; if (l.length < 7) return l[4]; const t = l[6] === "x" ? (px - l[0]) / l[2] : (py - l[1]) / l[3]; return l[4] + (l[5] - l[4]) * Math.max(0, Math.min(1, t)); };
    /** Floor height at a place in metres; -4 where there is no floor (a wall stands there). */
    const height = (x, z) => { const px = x / S, py = z / S, i = Math.floor(py) * GW + Math.floor(px); if (px < 0 || py < 0 || px >= GW || py >= GH || !walk[i]) return -4; if (ring && Math.hypot(px - ring[0], py - ring[1]) < ring[2]) return ring[3]; return levelIn(levelOf[i], px, py); };
    for (const [x, y, w, h, t, kind] of map.cover) { const g = height((x + w / 2) * S, (y + h / 2) * S); box(x, y, w, h, Math.min(0, g), t, kind, { cover: true }); }
    for (const [x, y, w, h, a, b, kind] of map.boxes) box(x, y, w, h, a, b, kind);
    for (const [x, y, w, h, a, b, axis] of map.stairs || []) { const n = Math.ceil(Math.abs(b - a) / .3), len = (axis === "y" ? h : w) / n; for (let i = 0; i < n; i++) { const top = b > a ? a + (b - a) * (i + 1) / n : a + (b - a) * i / n; box(axis === "y" ? x : x + i * len, axis === "y" ? y + i * len : y, axis === "y" ? w : len, axis === "y" ? len : h, Math.max(0, top - .3), top, "stair"); } }
    const glass = []; for (const [x, y, w, h] of map.glass || []) { const n = Math.max(1, Math.round((w || h) * S / 1.25)); for (let i = 0; i < n; i++) glass.push(box(w ? x + w * i / n : x - .07, w ? y - .07 : y + h * i / n, w ? w / n : .14, w ? .14 : h / n, 0, 2.7, "glass", { glass: true })); }
    const movers = [];
    if (map.cart) for (let i = 0; i < 3; i++) movers.push(box(map.cart.x - 1.1, -20 + i, 2.2, 3, .15, 1.7, "cart", { hurt: true, off: true }));
    if (ring) { for (let i = 0; i < 8; i++) movers.push(box(0, 0, 1.9, 1.9, ring[3], 1.75, "horse")); box(ring[0] - 2.6, ring[1] - 2.6, 5.2, 5.2, 0, 3.6, "hub"); box(ring[0] - 1, ring[1] + 13.6, 2, 1.2, 0, 1.3, "switch", { box: true }); }
    const cars = [];
    if (map.train) { const t = map.train; for (let i = 0; i < t.count; i++) { const x = t.x + i * t.step, p = [], add = (...a) => { const s = box(...a, { ride: true }); p.push(s); movers.push(s); }, d = 1.4, m = x + t.w / 2, e = .22;
      add(x, t.y, t.w, t.h, -.08, .06, "carfloor"); add(x, t.y, t.w, t.h, 2.5, 2.65, "carroof"); add(x, t.y, e, t.h, .06, 2.5, "carwall"); add(x + t.w - e, t.y, e, t.h, .06, 2.5, "carwall");
      for (const y of [t.y, t.y + t.h - e]) { add(x, y, t.w / 2 - d, e, .06, 2.5, "carwall"); add(m + d, y, t.w / 2 - d, e, .06, 2.5, "carwall"); } add(x + 1.2, t.y + 4, 1.6, 3, .06, 1.05, "crate"); cars.push(p); } }
    return { map, S, GW, GH, W: GW * S, H: GH * S, walk, levelOf, levelIn, height, solids, glass, movers, cars };
  }
  const place = (w, x, z) => { let best = "", d = 1e9; for (const [a, b, n] of w.map.labels) { const q = Math.hypot(a * w.S - x, b * w.S - z); if (q < d) { d = q; best = n; } } return best; };
  return { MAPS, byId, build, inside, place, GW, GH };
});
