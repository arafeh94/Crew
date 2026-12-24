// Tidekeep's models, all made here from shapes: castle pieces, workshops, people and engines. Buildings are lists of
// [material, geometry], drawn as instances (view.js); their origin is the middle of their footprint at ground level,
// and their stone goes on below it, so they stand on slopes. People and engines are one geometry each, coloured by
// vertex, with a number per vertex saying which limb it is. window.TideModels.
(function () {
  const T = THREE, PI = Math.PI, V = (x, y, z) => new T.Vector3(x, y, z), { fbm, sm, cl, mix } = window.TideWorld;
  let seed = 11; const R = (a = 1, b) => { seed = (seed + 0x6D2B79F5) | 0; let t = Math.imul(seed ^ seed >>> 15, seed | 1); t ^= t + Math.imul(t ^ t >>> 7, t | 61); const v = ((t ^ t >>> 14) >>> 0) / 4294967296; return b == null ? v * a : a + v * (b - a); };

  // ---------- surfaces
  function paint(n, f, colour = true) { const c = document.createElement("canvas"); c.width = c.height = n; f(c.getContext("2d"), n); const t = new T.CanvasTexture(c); t.wrapS = t.wrapT = T.RepeatWrapping; if (colour) t.colorSpace = T.SRGBColorSpace; t.anisotropy = 8; return t; }
  const grey = v => `rgb(${v | 0},${v | 0},${v | 0})`;
  function courses(g, n, base, vary, gap) { g.fillStyle = grey(gap); g.fillRect(0, 0, n, n); const rows = 12, h = n / rows; for (let j = 0; j < rows; j++) { const ws = []; let x = 0; while (x < n - 70) { const w = R(28, 62); ws.push([x, w]); x += w; } ws.push([x, n - x]); const off = R(50); for (const [a, w] of ws) for (const o of [off, off - n]) { const v = base + (((a * 7919 + j * 104729) % 100) / 50 - 1) * vary; g.fillStyle = grey(v); g.beginPath(); g.roundRect(a + o + 1.5, j * h + 1.5, w - 3, h - 3, 5); g.fill(); g.fillStyle = "rgba(255,255,255,.05)"; g.fillRect(a + o + 4, j * h + 3, w - 9, 3); } } for (let i = 0; i < 2600; i++) { g.fillStyle = `rgba(0,0,0,${R(.16)})`; g.fillRect(R(n), R(n), R(1, 4), R(1, 4)); } }
  const stoneT = paint(512, (g, n) => { seed = 11; courses(g, n, 172, 34, 70); }), stoneB = paint(512, (g, n) => { seed = 11; courses(g, n, 180, 40, 20); }, false);
  const strawT = paint(256, (g, n) => { g.fillStyle = "#999"; g.fillRect(0, 0, n, n); for (let i = 0; i < 2600; i++) { g.strokeStyle = grey(R(80, 225)); g.lineWidth = R(1, 2.4); const x = R(n), y = R(n); g.beginPath(); g.moveTo(x, y); g.lineTo(x + R(-3, 3), y + R(12, 34)); g.stroke(); } });
  const plankT = paint(256, (g, n) => { for (let i = 0; i < 8; i++) { g.fillStyle = grey(R(120, 190)); g.fillRect(i * 32, 0, 30, n); g.fillStyle = "#222"; g.fillRect(i * 32 + 30, 0, 2, n); for (let k = 0; k < 14; k++) { g.fillStyle = `rgba(0,0,0,${R(.25)})`; g.fillRect(i * 32 + R(28), R(n), 1.4, R(20, 90)); } } });
  const roughB = paint(512, (g, n) => { const d = g.createImageData(n, n); for (let i = 0; i < n * n; i++) { const x = i % n, y = i / n | 0, q = (a, b) => fbm(a / 20, b / 20), u = x / n, v = y / n, k = mix(mix(q(x, y), q(x - n, y), u), mix(q(x, y - n), q(x - n, y - n), u), v) * 255; d.data.set([k, k, k, 255], i * 4); } g.putImageData(d, 0, 0); }, false);
  const std = (c, o = {}) => new T.MeshStandardMaterial({ color: c, roughness: .85, ...o });
  /** Texture by place in the world, not by model, so a row of walls doesn't repeat itself. */
  function placed(m, s) { m.onBeforeCompile = q => { q.vertexShader = q.vertexShader.replace("#include <fog_vertex>", `#include <fog_vertex>
    { vec4 a = vec4(transformed, 1.); vec3 b = objectNormal;
    #ifdef USE_INSTANCING
      a = instanceMatrix * a; b = mat3(instanceMatrix) * b;
    #endif
      a = modelMatrix * a; b = abs(mat3(modelMatrix) * b); vec2 c = (b.y > max(b.x, b.z) ? a.xz : b.x > b.z ? a.zy : a.xy) * ${s};
    #ifdef USE_MAP
      vMapUv = c;
    #endif
    #ifdef USE_BUMPMAP
      vBumpMapUv = c;
    #endif
    }`); }; return m; }
  const M = {
    stone: std("#8b9296", { map: stoneT, bumpMap: stoneB, bumpScale: 2.2, roughness: .62 }), block: placed(std("#8b9296", { map: stoneT, bumpMap: stoneB, bumpScale: 2.2, roughness: .62 }), ".3"), cap: placed(std("#747b7e", { bumpMap: roughB, bumpScale: 1.5, roughness: .55 }), ".3"),
    dark: std("#6c7276", { map: stoneT, bumpMap: stoneB, bumpScale: 2.2, roughness: .55 }), rubble: std("#757b7f", { bumpMap: roughB, bumpScale: 3, roughness: .8 }), roof: std("#ffffff", { map: plankT, roughness: .42, metalness: .35 }), straw: std("#7c6a48", { map: strawT, bumpMap: strawT, bumpScale: 3 }), wheat: std("#a98d4c", { roughness: 1 }), turf: std("#4d5c38", { map: strawT, bumpMap: strawT, bumpScale: 3 }),
    slate: std("#4b545b", { map: plankT, roughness: .5 }), wood: std("#6a4c33", { map: plankT, bumpMap: plankT, bumpScale: 1.5 }), beam: std("#3d2c1f", { map: plankT }), daub: std("#8d8168", { bumpMap: roughB, bumpScale: 2 }), sack: std("#8f7c5a", { bumpMap: roughB, bumpScale: 2 }), iron: std("#2a2e31", { roughness: .4, metalness: .7 }), black: std("#0a0c0d"), crag: std("#434846", { bumpMap: roughB, bumpScale: 6, roughness: .95 }), scrub: std("#7b8450", { roughness: 1, side: 2 }), heath: std("#5b6540", { roughness: 1, side: 2 }), lit: new T.MeshBasicMaterial({ color: new T.Color("#ff9a3c").multiplyScalar(1.7) }), hot: new T.MeshBasicMaterial({ color: new T.Color("#ff6a1c").multiplyScalar(2) }), char: std("#241f19", { bumpMap: roughB, bumpScale: 4 }), cloth: std("#ffffff", { roughness: .85, side: 2 }),
  };

  // ---------- parts gathered by material
  let parts, base = new T.Matrix4();
  const place = (x, y, z, ry = 0, rx = 0, rz = 0) => new T.Matrix4().compose(V(x, y, z), new T.Quaternion().setFromEuler(new T.Euler(rx, ry, rz, "YXZ")), V(1, 1, 1));
  function world(g, s) { const p = g.attributes.position, n = g.attributes.normal, u = g.attributes.uv; for (let i = 0; i < p.count; i++) { const x = p.getX(i), y = p.getY(i), z = p.getZ(i), a = Math.abs(n.getX(i)), b = Math.abs(n.getY(i)), c = Math.abs(n.getZ(i)); if (b > a && b > c) u.setXY(i, x * s, z * s); else if (a > c) u.setXY(i, z * s, y * s); else u.setXY(i, x * s, y * s); } return g; }
  function add(m, g, q) { g = g.index ? g.toNonIndexed() : g; if (q) g.applyMatrix4(q); g.applyMatrix4(base); for (const k of Object.keys(g.attributes)) if (!["position", "normal", "uv"].includes(k)) g.deleteAttribute(k); if (!parts.has(m)) parts.set(m, []); parts.get(m).push(g); }
  const at = (m, f) => { const was = base; base = base.clone().multiply(m); f(); base = was; };
  const box = (m, x, y, z, w, h, d, ry = 0, s = .3) => add(m, world(new T.BoxGeometry(w, h, d), s), place(x, y + h / 2, z, ry));
  function cyl(m, x, y, z, r0, r1, h, seg = 28, uv = .3) { const g = new T.CylinderGeometry(r1, r0, h, seg, 1), u = g.attributes.uv; for (let i = 0; i < u.count; i++) u.setXY(i, u.getX(i) * Math.round(r0 * 6.28 * uv + .5), u.getY(i) * h * uv); add(m, g, place(x, y + h / 2, z)); }
  function pole(m, a, b, r = .06, seg = 7) { const d = b.clone().sub(a), g = new T.CylinderGeometry(r, r, d.length(), seg); add(m, g, new T.Matrix4().compose(a.clone().add(b).multiplyScalar(.5), new T.Quaternion().setFromUnitVectors(V(0, 1, 0), d.normalize()), V(1, 1, 1))); }
  const make = f => { parts = new Map(); base = new T.Matrix4(); f(); return [...parts].map(([m, l]) => [m, T.mergeGeometries(l)]); };
  const rock = (m, x, y, z, k) => { const g = new T.IcosahedronGeometry(k, 1), p = g.attributes.position, o = R(50); for (let i = 0; i < p.count; i++) { const f = .78 + .5 * fbm(p.getX(i) / k * 1.3 + o, p.getY(i) / k * 1.3 + p.getZ(i) / k); p.setXYZ(i, p.getX(i) * f, p.getY(i) * f * .85, p.getZ(i) * f); } g.computeVertexNormals(); add(m, world(g, .3), place(x, y, z, R(6))); };
  const barrel = (x, y, z, k = 1) => { const g = new T.CylinderGeometry(.17 * k, .17 * k, .44 * k, 14, 4), p = g.attributes.position; for (let i = 0; i < p.count; i++) { const f = 1 + .16 * Math.cos(p.getY(i) / k * 6.5); p.setX(i, p.getX(i) * f); p.setZ(i, p.getZ(i) * f); } add(M.wood, g, place(x, y + .22 * k, z)); for (const h of [.09, .35]) cyl(M.iron, x, y + h * k - .02, z, .19 * k, .19 * k, .035, 14); };
  const sack = (x, y, z, k = 1) => { const g = new T.SphereGeometry(.17 * k, 12, 9); g.scale(1, 1.15, .85); add(M.sack, g, place(x, y + .16 * k, z, R(6))); add(M.sack, new T.ConeGeometry(.07 * k, .12 * k, 8), place(x, y + .38 * k, z, 0, PI)); };

  // ---------- the castle
  const DEEP = 3.4, WALL = 2.9, TOWER = 4.9;
  function crown(x, y, z, r, n, k = 1) { for (let i = 0; i < n; i++) { const a = (i + .5) / n * 2 * PI; add(M.cap, world(new T.BoxGeometry(.24 * k, .5 * k, r * 2 * PI / n * .58), .3), place(x + Math.cos(a) * r, y + .25 * k, z + Math.sin(a) * r, -a)); } }
  function drum(x, z, r, h, deep = DEEP) {
    cyl(M.stone, x, -deep, z, r * 1.16, r * 1.1, deep + .5); cyl(M.stone, x, .5, z, r * 1.05, r * .97, h - 1.2); cyl(M.cap, x, h - .75, z, r * .98, r * 1.2, .35); cyl(M.stone, x, h - .4, z, r * 1.2, r * 1.2, .4); crown(x, h, z, r * 1.1, Math.max(6, Math.round(r * 9)));
    for (let i = 0; i < 5; i++) { const a = i * 1.257 + .5; box(M.black, x + Math.cos(a) * r * .97, h * (.34 + (i % 2) * .22), z + Math.sin(a) * r * .97, .1, .55, .12, -a); }
  }
  function cone(x, y, z, r) { for (let i = 0; i < 8; i++) { const a = i / 8 * 2 * PI; pole(M.beam, V(x + Math.cos(a) * r * .85, y, z + Math.sin(a) * r * .85), V(x + Math.cos(a) * r * .85, y + .95, z + Math.sin(a) * r * .85), .06); } cyl(M.roof, x, y + .9, z, r * 1.32, .04, r * 1.75, 14, .8); pole(M.iron, V(x, y + r * 1.75 + .7, z), V(x, y + r * 1.75 + 2, z), .035); flag(x, y + r * 1.75 + 1.6, z); }
  function flag(x, y, z, k = 1) { const g = new T.PlaneGeometry(1.3 * k, .55 * k, 12, 2), p = g.attributes.position; for (let i = 0; i < p.count; i++) { const u = p.getX(i) / k + .65; p.setZ(i, Math.sin(u * 5) * .13 * u); p.setY(i, p.getY(i) * (1 - u * .45) - u * .1); } g.computeVertexNormals(); add(M.cloth, g, place(x + .46 * k, y, z - .46 * k, PI / 4)); }
  const B = {
    wall: make(() => { box(M.block, 0, -DEEP, 0, 1, DEEP + WALL - .12, 1); box(M.cap, 0, WALL - .12, 0, 1, .12, 1); }),
    // on the side at +x: a parapet with two merlons, over a string of stone
    merlon: make(() => { box(M.cap, .44, WALL - .3, 0, .2, .16, 1); box(M.block, .41, WALL, 0, .2, .24, 1); for (const z of [-.26, .26]) { box(M.block, .41, WALL + .24, z, .22, .34, .3); box(M.cap, .41, WALL + .56, z, .27, .06, .35); } }),
    slit: make(() => { box(M.black, .5, 1.3, 0, .03, .6, .1); }),
    tower: make(() => { drum(0, 0, .98, TOWER); cyl(M.wood, 0, TOWER - .02, 0, 1.02, 1.02, .05, 24, .6); }),
    roof: make(() => cone(0, TOWER, 0, .98)), pennon: make(() => { pole(M.iron, V(-.75, TOWER, -.75), V(-.75, TOWER + 1.9, -.75), .03); flag(-.75, TOWER + 1.6, -.75, .8); }),
    // the way through runs along z
    gate: make(() => {
      for (const s of [-1, 1]) { cyl(M.stone, s * .9, -DEEP, .62, .4, .36, DEEP + 3.9, 20); cyl(M.stone, s * .9, -DEEP, -.62, .4, .36, DEEP + 3.9, 20); box(M.block, s * .78, -DEEP, 0, .44, DEEP + 3.8, 1.2); for (const z of [.62, -.62]) { cyl(M.cap, s * .9, 3.8, z, .37, .46, .22, 20); crown(s * .9, 4.02, z, .38, 6, .6); } }
      const a = new T.Shape(); a.moveTo(-.6, 4); a.lineTo(-.6, 1.5); a.absarc(0, 1.5, .55, PI, 0, true); a.lineTo(.6, 1.5); a.lineTo(.6, 4); const g = new T.ExtrudeGeometry(a, { depth: 1.3, bevelEnabled: false, curveSegments: 14 }); add(M.block, g, place(0, -.12, -.65)); box(M.cap, 0, 3.86, 0, 1.3, .12, 1.4); for (const z of [.6, -.6]) for (const x of [-.3, .3]) box(M.block, x, 3.96, z, .28, .4, .22);
      for (const z of [.68, -.68]) { for (let i = 0; i < 9; i++) { const q = PI * (i + .5) / 9; add(M.cap, world(new T.BoxGeometry(.2, .17, .1), .3), place(Math.cos(q) * .64, 1.38 + Math.sin(q) * .64, z, 0, 0, q)); } add(M.cloth, new T.PlaneGeometry(.4, .8), place(0, 3.24, z * 1.04)); }
    }),
    bars: make(() => { for (let i = -3; i <= 3; i++) { box(M.iron, i * .15, -.06, 0, .045, 1.95, .05); add(M.iron, new T.ConeGeometry(.04, .14, 5), place(i * .15, -.1, 0, 0, PI)); } for (let i = 0; i < 5; i++) box(M.iron, 0, .2 + i * .38, 0, 1.04, .05, .055); }),
    stairs: make(() => { const n = 9; for (let i = 0; i < n; i++) { box(M.block, -.5 + (i + .5) / n, -DEEP, 0, 1 / n + .002, DEEP + WALL * (i + 1) / n - .07, .92); box(M.cap, -.5 + (i + .5) / n - .012, WALL * (i + 1) / n - .07, 0, 1 / n + .03, .07, .98); } }),
    pitch: make(() => {
      cyl(M.dark, 0, -1, 0, .47, .45, 1.12, 18); for (const s of [-1, 1]) { pole(M.beam, V(s * .4, 0, .3), V(s * .4, 1.12, 0), .045); pole(M.beam, V(s * .4, 0, -.3), V(s * .4, 1.12, 0), .045); } pole(M.iron, V(-.48, 1.08, 0), V(.48, 1.08, 0), .035);
      add(M.iron, new T.LatheGeometry([[0, 0], [.2, .03], [.33, .17], [.36, .34], [.3, .48], [.34, .52], [.29, .52], [.26, .46], [.0, .42]].map(q => new T.Vector2(...q)), 22), place(0, .42, 0)); cyl(M.hot, 0, .83, 0, .27, .27, .03, 18); for (let i = 0; i < 6; i++) { const a = i * 1.05; pole(M.beam, V(Math.cos(a) * .34, .16, Math.sin(a) * .34), V(-Math.cos(a) * .1, .28, -Math.sin(a) * .1), .04, 5); } cyl(M.hot, 0, .13, 0, .2, .1, .08, 9);
    }),
    // pointing to +x
    stakes: make(() => { for (let i = 0; i < 7; i++) { const z = -.42 + i * .14 + R(-.03, .03), x = (i % 2) * .22 - .2, a = V(x - .2, -.3, z), b = V(x + .42 + R(-.05, .05), .85 + R(-.1, .12), z + R(-.05, .05)), d = b.clone().sub(a).normalize(); pole(M.wood, a, b, .05, 8); const g = new T.ConeGeometry(.05, .2, 8); add(M.sack, g, new T.Matrix4().compose(b.clone().addScaledVector(d, .1), new T.Quaternion().setFromUnitVectors(V(0, 1, 0), d), V(1, 1, 1))); } pole(M.beam, V(-.12, .22, -.5), V(-.12, .22, .5), .045); pole(M.beam, V(.12, .4, -.5), V(.12, .4, .5), .04); }),
    keep: make(() => {
      const k = .9; cyl(M.stone, 0, -DEEP, 0, 2.85, 2.7, DEEP + .2, 44); cyl(M.stone, 0, .2, 0, 2.7, 2.35, 1.4, 44); cyl(M.stone, 0, 1.6, 0, 2.35, 2.15, 5.6, 44); cyl(M.wood, 0, 7.1, 0, 2.48, 2.56, 1.05, 44, .5); for (let i = 0; i < 20; i++) { const a = i / 20 * 2 * PI, c = Math.cos(a), s = Math.sin(a); pole(M.beam, V(c * 2.12, 6.2, s * 2.12), V(c * 2.52, 7.2, s * 2.52), .055); box(M.black, c * 2.53, 7.5, s * 2.53, .1, .28, .26, -a); }
      cyl(M.roof, 0, 8.1, 0, 2.84, .8, 1.9, 24, .8); cyl(M.stone, 0, 9.8, 0, .78, .78, 1.2, 20); crown(0, 11, 0, .7, 7, k); pole(M.iron, V(0, 11, 0), V(0, 13.8, 0), .05); flag(0, 13.2, 0, 1.9);
      for (let q = 0; q < 3; q++) for (let i = 0; i < 12; i++) { const a = .1 + i * .5236 + q * .2, r = 2.31 - q * .06; box((i * 5 + q * 3) % 4 ? M.black : M.lit, Math.cos(a) * r, 2.5 + q * 1.5, Math.sin(a) * r, .12, .56, .18, -a); }
      at(place(1.72, 0, -1.72), () => { cyl(M.stone, 0, -DEEP, 0, .86, .78, DEEP + 7.6, 24); cyl(M.cap, 0, 7.55, 0, .76, .95, .3, 24); cyl(M.stone, 0, 7.8, 0, .95, .95, .35, 24); crown(0, 8.15, 0, .86, 8, k); cone(0, 8.15, 0, .74); });
      at(place(1.78, 0, 1.78, -PI / 4), () => { box(M.block, 0, -DEEP, 0, .9, DEEP + 2.3, 1.5); box(M.slate, 0, 2.28, 0, 1.1, .12, 1.7); box(M.black, .47, 0, 0, .03, 1.5, .8); box(M.wood, .5, 0, 0, .05, 1.42, .74, 0, .8); for (const y of [.3, 1]) box(M.iron, .54, y, 0, .03, .06, .7); });
    }),
    scaffold: make(() => { for (const x of [-.5, .5]) for (const z of [-.5, .5]) pole(M.wood, V(x, -.4, z), V(x, 1.05, z), .035, 6); for (const y of [.32, .64, .96]) { for (const s of [-.5, .5]) { pole(M.wood, V(-.56, y, s), V(.56, y, s), .028, 5); pole(M.wood, V(s, y, -.56), V(s, y, .56), .028, 5); } } box(M.wood, 0, .64, .42, 1, .03, .16); box(M.wood, .42, .32, 0, .16, .03, 1); }),
  };

  // what grows and lies about on the islands
  B.tuft = make(() => { for (let i = 0; i < 9; i++) { const a = R(6.3), r = R(.17), h = R(.1, .24); add(M.scrub, new T.ConeGeometry(.018, h, 3, 1, true), place(Math.cos(a) * r, h / 2 - .02, Math.sin(a) * r, R(3), R(-.45, .45), R(-.45, .45))); } });
  B.bush = make(() => { for (let i = 0; i < 46; i++) { const a = R(6.3), e = R(1.5), r = .26, d = V(Math.cos(a) * Math.cos(e), Math.sin(e) * .8 + .05, Math.sin(a) * Math.cos(e)); const g = new T.ConeGeometry(.05, .3, 4, 1, true); add(M.heath, g, new T.Matrix4().compose(d.clone().multiplyScalar(r * R(.5, 1)), new T.Quaternion().setFromUnitVectors(V(0, 1, 0), d.clone().add(V(-.35, .1, 0)).normalize()), V(1, 1, 1))); } });
  B.boulder = make(() => rock(M.crag, 0, .05, 0, .5)); B.crag = make(() => { rock(M.crag, 0, .05, 0, .5); rock(M.crag, .45, 0, .2, .3); rock(M.crag, -.3, 0, .4, .2); });

  // ---------- the workshops
  function house(w, d, h, roof, o = {}) {
    const wall = o.wall || M.daub; box(M.dark, 0, -DEEP * .6, 0, w + .1, DEEP * .6 + .14, d + .1); box(wall, 0, .1, 0, w, h - .1, d); for (const sx of [-1, 0, 1]) for (const sz of [-1, 1]) box(M.beam, sx * w / 2, 0, sz * d / 2, .12, h, .12); for (const sz of [-1, 1]) { box(M.beam, 0, h - .1, sz * d / 2, w, .13, .1); box(M.beam, 0, h * .45, sz * d / 2, w, .09, .08); }
    const rise = d * .62, L = Math.hypot(d / 2 + .25, rise), a = Math.atan2(rise, d / 2 + .25); for (const s of [-1, 1]) add(roof, world(new T.BoxGeometry(w + .4, .16, L), .45), place(0, h + rise / 2 - .02, s * (d / 4 + .12), 0, s * a)); pole(M.beam, V(-w / 2 - .22, h + rise + .07, 0), V(w / 2 + .22, h + rise + .07, 0), .07);
    for (const s of [-1, 1]) { add(wall, new T.ShapeGeometry(new T.Shape([new T.Vector2(-d / 2, 0), new T.Vector2(d / 2, 0), new T.Vector2(0, rise * .92)])), place(s * w / 2, h, 0, s * PI / 2)); box(M.beam, s * (w / 2 + .01), h - .06, 0, .07, .1, d); }
    if (o.door !== false) { box(M.black, w / 2 + .01, .05, 0, .06, h * .72, .44); box(M.wood, w / 2 + .05, .05, .26, .04, h * .68, .1); } for (const s of o.lights || [-.28, .28]) for (const z of [-1, 1]) { box(M.beam, w * s, h * .4, z * (d / 2 + .02), .34, .36, .05); box(M.lit, w * s, h * .43, z * (d / 2 + .04), .24, .27, .04); }
    if (o.smoke) { box(M.block, o.smoke, h, -d * .2, .4, rise + .45, .4); box(M.cap, o.smoke, h + rise + .43, -d * .2, .5, .08, .5); }
  }
  Object.assign(B, {
    farm: make(() => {
      box(M.char, 0, -1.6, 0, 3.8, 1.64, 2.8); for (let i = 0; i < 8; i++) { const g = new T.CylinderGeometry(.11, .11, 2.6, 7).rotateX(PI / 2); add(M.char, g, place(-1.62 + i * .36, .02, 0)); for (let j = 0; j < 26; j++) { const h = R(.38, .6), x = -1.62 + i * .36 + R(-.06, .06), z = -1.25 + j * .1; for (let q = 0; q < 2; q++) add(M.wheat, new T.ConeGeometry(.045, h, 4, 1, true), place(x + R(-.07, .07), .1 + h / 2, z + R(-.04, .04), R(3), R(-.16, .16), R(-.16, .16))); } }
      for (const s of [-1, 1]) { for (const y of [.2, .4]) { pole(M.wood, V(-1.95, y, s * 1.45), V(1.95, y, s * 1.45), .03, 5); pole(M.wood, V(s * 1.95, y, -1.45), V(s * 1.95, y, 1.45), .03, 5); } for (let i = 0; i < 6; i++) pole(M.beam, V(-1.95 + i * .78, -.3, s * 1.45), V(-1.95 + i * .78, .52, s * 1.45), .04, 6); }
      at(place(1.48, 0, .75), () => { for (const x of [-.32, .32]) for (const z of [-.5, .5]) pole(M.beam, V(x, 0, z), V(x, .95, z), .045); for (const s of [-1, 1]) add(M.straw, world(new T.BoxGeometry(.62, .1, 1.35), .5), place(s * .24, 1.12, 0, 0, 0, -s * .6)); for (let i = 0; i < 3; i++) add(M.straw, new T.CylinderGeometry(.16, .2, .44, 9), place(0, .22, -.34 + i * .34, R(3))); }); at(place(1.45, 0, -.8), () => { sack(-.1, 0, 0); sack(.2, 0, .2); sack(.15, 0, -.25); });
    }),
    mill: make(() => { cyl(M.stone, 0, -DEEP * .6, 0, 1.02, .98, DEEP * .6 + .2, 26); cyl(M.stone, 0, .2, 0, .96, .7, 2.9, 26); cyl(M.wood, 0, 3, 0, .74, .8, .22, 26, .6); cyl(M.straw, 0, 3.15, 0, .98, .05, 1.25, 22, 1); pole(M.beam, V(0, 3.3, 0), V(.75, 3.3, .75), .08); box(M.black, .68, .1, .68, .5, 1.1, .1, PI / 4); box(M.wood, .7, .1, .7, .42, 1, .1, PI / 4); for (const a of [2.2, 5.2, 1.2]) box(M.lit, Math.cos(a) * .82, 1.8, Math.sin(a) * .82, .08, .3, .2, -a); sack(-.2, 0, .98, .8); sack(.98, 0, -.1, .8); }),
    // turning about z, in front of the mill
    sails: make(() => { cyl(M.beam, 0, -.12, 0, .14, .14, .24, 10); for (let i = 0; i < 4; i++) at(place(0, 0, 0, 0, 0, i * PI / 2), () => { box(M.beam, 0, 0, .06, .08, 2.1, .06); box(M.sack, .22, .45, .06, .4, 1.6, .025); for (let k = 0; k < 6; k++) box(M.beam, .22, .45 + k * .31, .085, .44, .035, .03); box(M.beam, .42, .45, .06, .035, 1.6, .04); }); }),
    sawpit: make(() => {
      box(M.char, 0, -1.6, 0, 2.9, 1.63, 1.9); for (const x of [-1.25, .35]) for (const z of [-.8, .8]) pole(M.beam, V(x, -.3, z), V(x, 1.55, z), .07); for (const z of [-.8, .8]) pole(M.beam, V(-1.4, 1.52, z), V(.5, 1.52, z), .06); for (const s of [-1, 1]) add(M.turf, world(new T.BoxGeometry(2.1, .12, 1.15), .45), place(-.45, 1.86, s * .5, 0, s * .52));
      pole(M.wood, V(-1.2, .62, 0), V(.5, .62, 0), .19, 12); for (const x of [-.95, .2]) for (const s of [-1, 1]) pole(M.beam, V(x, 0, s * .34), V(x, .56, -s * .12), .05); box(M.iron, -.35, .3, 0, .5, .75, .025, PI / 2); for (let i = 0; i < 5; i++) box(M.wood, 1, .02 + i * .1, -.42 + R(-.03, .03), .85, .08, .7 - i * .04, R(-.06, .06), .9);
      for (const [y, l] of [[.16, [-.34, 0, .34]], [.45, [-.17, .17]], [.74, [0]]]) for (const x of l) { const g = new T.CylinderGeometry(.16, .16, .9, 12).rotateX(PI / 2); add(M.beam, g, place(1 + x, y, .5)); add(M.sack, new T.CircleGeometry(.14, 12), place(1 + x, y, .956)); }
    }),
    quarry: make(() => {
      box(M.rubble, 0, -1.6, 0, 2.9, 1.55, 2.9); for (const [x, z, k] of [[-1.05, -1, .62], [-.25, -1.15, .55], [.6, -1.1, .5], [-1.2, -.2, .5], [-1.1, .5, .34], [1.2, -.9, .36]]) rock(M.rubble, x, .15, z, k); for (const [x, y, z, a] of [[.35, 0, .3, .1], [.95, 0, .35, -.05], [.62, .3, .32, .2], [.2, 0, .95, .5], [1.1, 0, 1.05, .3], [-.5, 0, .95, -.3]]) box(M.cap, x, y, z, .5, .3, .34, a); for (let i = 0; i < 16; i++) rock(M.rubble, R(-1.3, 1.3), .02, R(-.6, 1.3), R(.05, .12));
      pole(M.wood, V(-.55, 0, -.35), V(-.55, 2.5, -.35), .08); pole(M.wood, V(-.95, 2.3, -.75), V(.75, 2.75, .7), .065); pole(M.beam, V(-.55, 1.3, -.35), V(.2, 2.55, .25), .045); pole(M.sack, V(.62, 2.7, .6), V(.62, .7, .6), .015, 4); for (const s of [-1, 1]) pole(M.beam, V(-.55, 1.1, -.35), V(-.55 + s * .5, -.1, -.35 - s * .1), .045); box(M.cap, .62, .62, .6, .42, .28, .3, .4);
    }),
    smithy: make(() => {
      at(place(-.45, 0, -.12), () => house(1.9, 1.45, 1.35, M.slate, { wall: M.block, smoke: -.5, door: false })); box(M.dark, 1, -1.6, 0, 1, 1.63, 1.8); for (const z of [-.75, .75]) pole(M.beam, V(1.38, 0, z), V(1.38, 1.25, z), .06); add(M.slate, world(new T.BoxGeometry(1.15, .1, 1.8), .5), place(.98, 1.38, 0, 0, 0, -.28));
      box(M.block, .78, 0, -.45, .55, .55, .6); cyl(M.hot, .78, .53, -.45, .18, .12, .07, 10); cyl(M.wood, 1.05, 0, .35, .17, .15, .32, 12); box(M.iron, 1.05, .32, .35, .16, .12, .2); box(M.iron, 1.05, .43, .35, .22, .1, .48); add(M.iron, new T.ConeGeometry(.06, .24, 8), place(1.05, .48, .7, 0, PI / 2)); barrel(.62, 0, .68, .8); for (let i = 0; i < 4; i++) pole(M.beam, V(1.42, 0, -.55 + i * .1), V(1.36, 1.05, -.5 + i * .1), .018, 4);
    }),
    store: make(() => { at(place(-.25, 0, -.2), () => house(2.2, 1.35, 1.25, M.straw, { lights: [-.3] })); for (const [x, z, k] of [[1.15, -.4, 1], [1.2, .05, 1.05], [.85, .75, 1], [.45, .8, .9]]) barrel(x, 0, z, k); barrel(1.02, .44, -.18, .85); for (const [x, z] of [[-.3, .82], [-.62, .84], [-1, .8], [1.2, .5]]) sack(x, 0, z); sack(-.46, .28, .8, .9); box(M.wood, .05, 0, .82, .36, .32, .32, .2, .9); }),
    alehouse: make(() => { at(place(-.2, 0, -.18), () => house(2.3, 1.4, 1.45, M.turf, { smoke: .6, lights: [-.32, 0, .32] })); at(place(.3, 0, .8), () => { box(M.wood, 0, .3, 0, .8, .06, .3, 0, .9); for (const x of [-.32, .32]) box(M.beam, x, 0, 0, .07, .3, .26); for (const x of [-.2, .12]) cyl(M.wood, x, .36, 0, .06, .055, .13, 10); }); barrel(1.22, 0, -.6); barrel(1.24, 0, .55); const g = new T.CylinderGeometry(.24, .24, .5, 16).rotateZ(PI / 2); add(M.wood, g, place(-.75, .42, .8)); for (const s of [-1, 1]) box(M.beam, -.75 + s * .16, 0, .8, .07, .22, .42); pole(M.beam, V(1.02, 1.3, .3), V(1.5, 1.3, .3), .03); add(M.cloth, new T.PlaneGeometry(.36, .42), place(1.32, 1.06, .3)); }),
  });

  // ---------- people: limb 0 body, 1 and 2 legs, 3 the arm with the weapon, 4 a ram's log, 5 a slinger's arm; team 1: the side's colour
  let bits; const tint = (g, c, limb = 0, team = 0) => { g = g.index ? g.toNonIndexed() : g; const k = new T.Color(c), n = g.attributes.position.count, a = new Float32Array(n * 3), l = new Float32Array(n).fill(limb), t = new Float32Array(n).fill(team); for (let i = 0; i < n; i++) a.set([k.r, k.g, k.b], i * 3); g.setAttribute("color", new T.BufferAttribute(a, 3)); g.setAttribute("limb", new T.BufferAttribute(l, 1)); g.setAttribute("team", new T.BufferAttribute(t, 1)); for (const q of Object.keys(g.attributes)) if (!["position", "normal", "color", "limb", "team"].includes(q)) g.deleteAttribute(q); bits.push(g); };
  const G = (g, x, y, z, rx = 0, ry = 0, rz = 0, s) => { if (s) g.scale(...s); return g.applyMatrix4(place(x, y, z, ry, rx, rz)); }, rod = (a, b, r, r2 = r, seg = 7) => { const d = b.clone().sub(a), g = new T.CylinderGeometry(r2, r, d.length(), seg); return g.applyMatrix4(new T.Matrix4().compose(a.clone().add(b).multiplyScalar(.5), new T.Quaternion().setFromUnitVectors(V(0, 1, 0), d.normalize()), V(1, 1, 1))); };
  const lathe = (p, seg = 12, a = 0, l = 2 * PI) => new T.LatheGeometry(p.map(q => new T.Vector2(...q)), seg, a, l), whole = f => { bits = []; f(); return T.mergeGeometries(bits); };
  const SK = "#b98d6d", STEEL = "#8e989e", DARK = "#454c51", LEATHER = "#4a3222", WOOD = "#6a4c33", BRASS = "#b98a3e", W = "#ffffff", SHADE = "#a8a8a8";
  /** Someone about .85 tall, looking along +x. */
  function man(kind) {
    const plate = kind === "warden", bare = kind === "folk" || kind === "crew", legs = plate ? DARK : bare ? "#4b4034" : "#3a332b";
    for (const [l, z] of [[1, .065], [2, -.065]]) { tint(rod(V(0, .36, z), V(.005, .06, z), .058, .045), legs, l); tint(G(new T.SphereGeometry(.05, 8, 5), .03, .035, z, 0, 0, 0, [1.5, .75, .9]), "#2b211a", l); if (plate) tint(G(new T.SphereGeometry(.05, 8, 6), .015, .22, z), STEEL, l); }
    tint(G(lathe([[.165, 0], [.15, .1], [.115, .19], [.13, .32], [.125, .4], [.05, .45]]), 0, .27, 0, 0, 0, 0, [.82, 1, 1.05]), bare ? kind === "crew" ? "#6d5a42" : "#7a5a3a" : W, 0, bare ? 0 : 1); tint(G(new T.TorusGeometry(.122, .017, 5, 14), 0, .47, 0, PI / 2, 0, 0, [.84, 1.07, 1]), LEATHER);
    if (!bare) { tint(G(lathe([[.13, 0], [.138, .1], [.12, .19]], 12), 0, .5, 0, 0, 0, 0, [.86, 1, 1.06]), plate ? DARK : kind === "archer" ? LEATHER : "#767f84"); if (kind !== "archer") tint(G(lathe([[.2, 0], [.17, .2], [.1, .38]], 8, PI * 1.08, PI * .84), -.02, .3, 0), SHADE, 0, 1); }
    for (const [z, l] of [[.15, 3], [-.15, 0]]) { const s = V(0, .64, z), e = V(l ? .07 : .08, .5, z * 1.25), h = V(.17, l ? .5 : .47, z * (l ? 1.15 : .8)); tint(rod(s, e, .042, .036), plate ? DARK : bare ? "#6b4f34" : W, l, plate || bare ? 0 : 1); tint(rod(e, h, .034, .03), plate ? STEEL : LEATHER, l); tint(G(new T.SphereGeometry(.034, 7, 5), h.x, h.y, h.z), plate ? DARK : SK, l); if (plate || kind === "shield") tint(G(new T.SphereGeometry(.068, 9, 6, 0, 2 * PI, 0, PI / 2), 0, .635, z * 1.05), plate ? DARK : STEEL); }
    tint(G(new T.SphereGeometry(.082, 12, 9), .005, .79, 0, 0, 0, 0, [1, 1.12, .92]), SK); tint(rod(V(0, .68, 0), V(0, .74, 0), .045), SK);
    if (bare) tint(G(new T.SphereGeometry(.09, 10, 6, 0, 2 * PI, 0, PI / 2), -.008, .8, 0), kind === "crew" ? LEATHER : "#3b2a1c");
    else if (kind === "archer") { tint(G(lathe([[.1, -.12], [.108, 0], [.095, .08], [.05, .14], [0, .16]], 12, PI * .73, PI * 1.54), -.006, .79, 0), W, 0, 1); tint(G(lathe([[.15, 0], [.1, .08]], 12), 0, .645, 0), W, 0, 1); tint(rod(V(-.12, .42, -.07), V(-.13, .7, .05), .036, .042), LEATHER); for (let i = 0; i < 4; i++) tint(rod(V(-.13, .68, .03 + i * .012), V(-.14 - i * .006, .8, .06 + i * .012), .007, .012, 4), "#c9c2b2"); }
    else { tint(G(lathe([[.095, 0], [.1, .02], [.088, .08], [.05, .15], [0, .19]], 14), 0, .81, 0), plate ? DARK : kind === "shield" ? "#6c757b" : STEEL); tint(G(new T.TorusGeometry(.097, .01, 5, 16), 0, .82, 0, PI / 2), plate ? BRASS : DARK); tint(G(new T.BoxGeometry(.014, .08, .022), .098, .79, 0), plate ? BRASS : DARK); tint(G(lathe([[.13, -.02], [.09, .04], [.093, .12]], 12, PI * .76, PI * 1.48), 0, .68, 0), "#5d666b"); if (plate) { tint(G(new T.SphereGeometry(.089, 12, 8, 0, 2 * PI, 1.2, 1.2), .006, .785, 0), DARK); tint(G(new T.TorusGeometry(.115, .024, 6, 12, 2.4), -.005, .86, 0, 0, 0, .45), W, 0, 1); tint(G(new T.TorusGeometry(.13, .042, 7, 14), 0, .665, 0, PI / 2), "#6d5a49"); } }
    if (kind === "spear") { tint(rod(V(.17, .02, .172), V(.17, 1.3, .172), .013, .011, 6), WOOD, 3); tint(G(new T.ConeGeometry(.034, .17, 6), .17, 1.37, .172), "#c3cace", 3); board(.15, 0); }
    if (kind === "shield") { tint(G(new T.BoxGeometry(.03, .5, .012), .18, .78, .172), "#c3cace", 3); tint(G(new T.ConeGeometry(.02, .07, 4), .18, 1.06, .172), "#c3cace", 3); tint(G(new T.BoxGeometry(.035, .022, .14), .18, .535, .172), BRASS, 3); board(.225, 1); }
    if (kind === "warden") { tint(rod(V(.17, .02, .172), V(.17, 1.3, .172), .015, .013, 6), "#46331f", 3); tint(G(new T.ConeGeometry(.026, .2, 5), .17, 1.4, .172), BRASS, 3); const s = new T.Shape(); s.moveTo(0, -.09); s.quadraticCurveTo(.13, -.16, .17, -.12); s.quadraticCurveTo(.21, 0, .17, .12); s.lineTo(0, .06); tint(G(new T.ExtrudeGeometry(s, { depth: .014, bevelEnabled: false }), .175, 1.2, .165), "#b4bdc2", 3); }
    if (kind === "archer") { const c = new T.CatmullRomCurve3([V(.1, .1, 0), V(.22, .24, 0), V(.26, .47, 0), V(.22, .7, 0), V(.1, .84, 0)]); tint(G(new T.TubeGeometry(c, 14, .013, 5), .0, .04, -.13), WOOD); tint(rod(V(.1, .14, -.13), V(.1, .88, -.13), .003, .003, 3), "#cfc8b4"); }
    if (kind === "torch" || kind === "crew") return;
  }
  function board(r, big) { const y = .46, z = -.2, x = .13, t = (g, c, team = 0) => tint(g.applyMatrix4(place(x, y, z, .95)), c, 0, team), f = g => g.rotateX(PI / 2); t(f(new T.CylinderGeometry(r, r, .03, 20)), W, 1); t(new T.TorusGeometry(r, .013, 6, 24), DARK); for (const s of [-1, 1]) t(new T.SphereGeometry(r * .32, 10, 6).scale(1, 1, .5).translate(0, 0, s * .012), STEEL); if (big) for (const a of [0, PI / 2]) for (const s of [-1, 1]) t(new T.BoxGeometry(r * 1.95, .022, .008).rotateZ(a + .785).translate(0, 0, s * .018), DARK); }
  function ladderAt(a, b, w, l = 0, n = 11) { const s = V(0, 0, w); for (const q of [-1, 1]) tint(rod(a.clone().addScaledVector(s, q), b.clone().addScaledVector(s, q), .026, .024, 6), WOOD, l); for (let i = 1; i < n; i++) { const c = a.clone().lerp(b, i / n); tint(rod(c.clone().addScaledVector(s, -1.1), c.clone().addScaledVector(s, 1.1), .017, .017, 5), "#7a5a3e", l); } }
  const wheel = (x, y, z, r) => { tint(G(new T.CylinderGeometry(r, r, .1, 18), x, y, z, PI / 2), WOOD); tint(G(new T.TorusGeometry(r, .03, 6, 22), x, y, z), DARK); tint(G(new T.CylinderGeometry(.07, .07, .16, 10), x, y, z, PI / 2), DARK); for (let i = 0; i < 3; i++) tint(G(new T.BoxGeometry(r * 1.9, .05, .12), x, y, z, 0, 0, i * PI / 3), "#3d2c1f"); };
  const people = {}; for (const k of ["spear", "archer", "shield", "warden", "folk", "crew"]) people[k] = whole(() => man(k));
  people.ladder = whole(() => { man("crew"); ladderAt(V(-1.25, .74, .2), V(1.35, .74, .2), .13); });
  people.ram = whole(() => { // its log strikes along +x
    for (const x of [-.75, .75]) for (const z of [-.5, .5]) { wheel(x, .27, z * 1.12, .27); tint(rod(V(x, .3, z), V(x, 1.35, z), .055), "#3d2c1f"); tint(rod(V(x, 1.33, z), V(x, 1.86, 0), .045), "#3d2c1f"); } for (const s of [-1, 1]) { tint(G(new T.BoxGeometry(2.3, .13, .12), 0, .36, s * .5), "#4a3525"); for (let i = 0; i < 6; i++) tint(G(new T.BoxGeometry(.385, .06, .98), -.98 + i * .392, 1.62, s * .39, s * .72), i % 2 ? "#54402d" : "#463322"); } tint(rod(V(-1.2, 1.93, 0), V(1.2, 1.93, 0), .055), "#33251a");
    tint(rod(V(-1.25, .82, 0), V(1.45, .82, 0), .16, .16, 14), WOOD, 4); for (const x of [-.6, .4, 1.05]) tint(rod(V(x, .82, 0), V(x + .1, .82, 0), .178, .178, 14), DARK, 4); tint(G(lathe([[.2, 0], [.2, .16], [.13, .34], [0, .42]], 14), 1.42, .82, 0, 0, 0, -PI / 2), "#3a4045", 4); for (const x of [-.5, .5]) for (const s of [-1, 1]) tint(rod(V(x, 1.75, s * .06), V(x, .72, s * .17), .015, .015, 4), "#8a7650", 4);
  });
  people.slinger = whole(() => { // throws along +x; its arm turns about (0, 1.75)
    for (const s of [-1, 1]) { tint(G(new T.BoxGeometry(2.3, .16, .14), 0, .16, s * .45), "#4a3525"); tint(rod(V(-.68, .2, s * .45), V(0, 1.8, s * .33), .065), WOOD); tint(rod(V(.68, .2, s * .45), V(0, 1.8, s * .33), .065), WOOD); tint(rod(V(-.38, .92, s * .4), V(.38, .92, s * .4), .045), "#4a3525"); } for (const x of [-1, 0, 1]) tint(G(new T.BoxGeometry(.13, .13, 1.1), x, .2, 0), "#4a3525"); tint(rod(V(0, 1.75, -.45), V(0, 1.75, .45), .05), DARK);
    tint(rod(V(.72, 1.75, 0), V(-2.05, 1.75, 0), .085, .045, 9), WOOD, 5); for (const x of [.4, -.5, -1.2]) tint(rod(V(x, 1.75, 0), V(x - .08, 1.75, 0), .095, .095, 9), DARK, 5); tint(G(new T.BoxGeometry(.56, .56, .56), .74, 1.36, 0), "#4a3525", 5); for (const y of [1.18, 1.54]) tint(G(new T.BoxGeometry(.6, .07, .6), .74, y, 0), DARK, 5); for (let i = 0; i < 4; i++) tint(G(new T.IcosahedronGeometry(.13, 1), .62 + (i % 2) * .22, 1.68, (i > 1 ? .12 : -.12)), "#757b7f", 5); tint(G(new T.IcosahedronGeometry(.17, 1), -2.08, 1.66, 0), "#757b7f", 5);
  });
  /** The leaning ladder against a wall whose face is at x = 0, seen from +x. */
  const leaning = whole(() => ladderAt(V(1.15, -.05, 0), V(-.04, WALL + .5, 0), .17, 0, 13));

  /** One material for everyone. anim: walk phase, how much they walk, how far a strike is (0 to 1), how far fallen. */
  const crowd = std("#ffffff", { vertexColors: true, roughness: .62, metalness: .08, side: 2 });
  const MOVE = `attribute float limb; attribute float team; attribute vec4 anim; attribute vec3 side;
    vec3 swing(vec3 p, float a, vec2 c) { float s = sin(a), k = cos(a); p.xy = c + mat2(k, s, -s, k) * (p.xy - c); return p; }
    vec3 limbs(vec3 p) { float w = sin(anim.x) * .62 * anim.y;
      if (limb > .5 && limb < 1.5) p = swing(p, w, vec2(0., .36)); else if (limb > 1.5 && limb < 2.5) p = swing(p, -w, vec2(0., .36)); else if (limb > 2.5 && limb < 3.5) p = swing(p, -1.5 * anim.z + w * .25, vec2(0., .62)); else if (limb > 3.5 && limb < 4.5) p.x += anim.z * .75; else if (limb > 4.5) p = swing(p, .55 - 2.1 * anim.z, vec2(0., 1.75));
      if (limb < 3.5) p.y += abs(cos(anim.x)) * .035 * anim.y; return p; }`;
  crowd.onBeforeCompile = s => { s.vertexShader = s.vertexShader.replace("#include <common>", "#include <common>\n" + MOVE).replace("#include <color_vertex>", "#include <color_vertex>\nvColor.rgb *= mix(vec3(1.), side, team);").replace("#include <begin_vertex>", "vec3 transformed = limbs(position);"); };
  const shade = new T.MeshDepthMaterial({ side: 2 }); shade.onBeforeCompile = s => { s.vertexShader = s.vertexShader.replace("#include <common>", "#include <common>\n" + MOVE).replace("#include <begin_vertex>", "vec3 transformed = limbs(position);"); };
  window.TideModels = { M, B, people, leaning, crowd, shade, WALL, TOWER, roughB, R };
})();
