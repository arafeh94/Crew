// Tidekeep's picture of a match: the island, the castles, the people and the fighting, from a fixed corner of the sky.
// It only looks at the match (`w`, from sim.js) and never changes it. window.TideView.create(canvas) → a view.
(function () {
  const T = THREE, S = window.TideSim, Maps = window.TideMaps, W = window.TideWorld, Mo = window.TideModels, { N, KINDS } = S, { cl, sm, mix } = W, PI = Math.PI, J = window.TideFx.J, V3 = (x, y, z) => new T.Vector3(x, y, z);
  const LOOK = V3(70, 72, 70), WALLS = new Set(["wall", "tower", "gate"]), DIRS = [[1, 0], [0, 1], [-1, 0], [0, -1]], turn = d => -d * PI / 2, GONE = 7;
  const near = (a, b, k, dt) => a + (b - a) * (1 - Math.exp(-k * dt)), angle = (a, b, t) => { let d = (b - a) % (2 * PI); if (d > PI) d -= 2 * PI; if (d < -PI) d += 2 * PI; return a + d * t; };

  function create(canvas) {
    const rd = new T.WebGLRenderer({ canvas, antialias: false, powerPreference: "high-performance" }); rd.shadowMap.enabled = true; rd.shadowMap.type = T.PCFShadowMap; rd.toneMapping = T.ACESFilmicToneMapping; rd.toneMappingExposure = 1.25;
    const scene = new T.Scene(); scene.background = new T.Color("#0b1318"); const cam = new T.OrthographicCamera(-1, 1, 1, -1, 1, 420), sky = new T.HemisphereLight("#8fb0c6", "#20262a", 1.5), moon = new T.DirectionalLight("#c4dcee", 3.7); moon.castShadow = true; moon.shadow.bias = -.0006; moon.shadow.normalBias = .03; scene.add(sky, moon, moon.target);
    const lamps = Array.from({ length: 10 }, () => { const l = new T.PointLight("#ff8a35", 0, 7, 1.7); scene.add(l); return l; }), fx = window.TideFx.create(scene, Mo);
    let comp, bloom, width = 1, height = 1, level = 0, land = null, w = null, M = null, colours = [], t = 0, sea = .95; const C = { x: N / 2, z: N / 2, zoom: 1.5, goal: null, shake: 0 };

    rd.info.autoReset = false;
    // ---------- instances: a pool per geometry, filled again whenever something changed
    const pools = [], mx = new T.Matrix4(), q = new T.Quaternion(), e3 = new T.Euler(), p3 = V3(), s3 = V3(1, 1, 1), white = new T.Color("#ffffff"); let now = [];
    function pool(geo, mat, cap = 16) {
      const P = { n: 0, cap, mesh: null, add(m, c) { if (P.n >= P.cap) grow(); P.mesh.setMatrixAt(P.n, m); if (P.tinted) P.mesh.setColorAt(P.n, c || white); P.n++; }, end() { P.mesh.count = P.n; P.mesh.visible = P.n > 0; P.mesh.instanceMatrix.needsUpdate = true; if (P.mesh.instanceColor) P.mesh.instanceColor.needsUpdate = true; } }; P.tinted = [Mo.M.cloth, Mo.M.roof].includes(mat) || mat.userData.tinted;
      function build() { const m = new T.InstancedMesh(geo, mat, P.cap); m.frustumCulled = false; m.castShadow = ![Mo.M.lit, Mo.M.hot].includes(mat) && !mat.userData.flat; m.receiveShadow = !mat.userData.flat; if (mat.userData.order) m.renderOrder = mat.userData.order; if (P.tinted) m.setColorAt(0, white); scene.add(m); return m; }
      function grow() { const old = P.mesh, was = P.cap; P.cap *= 2; P.mesh = build(); P.mesh.instanceMatrix.array.set(old.instanceMatrix.array.subarray(0, was * 16)); if (P.tinted) P.mesh.instanceColor.array.set(old.instanceColor.array.subarray(0, was * 3)); scene.remove(old); old.dispose(); }
      P.mesh = build(); pools.push(P); return P;
    }
    const kit = {}; for (const [k, list] of Object.entries(Mo.B)) kit[k] = list.map(([m, g]) => pool(g, m, ["wall", "merlon"].includes(k) ? 256 : ["tuft", "boulder", "bush"].includes(k) ? 2048 : 8));
    const put = (k, x, y, z, ry = 0, c, sx = 1, sy = 1, sz = 1, rz = 0) => { mx.compose(p3.set(x, y, z), q.setFromEuler(e3.set(0, ry, rz, "YXZ")), s3.set(sx, sy, sz)); for (const P of kit[k]) P.add(mx, P.mesh.material === Mo.M.roof ? c && c.roof : c && c.cloth); };
    const flat = (c, o = {}) => { const { order, ...rest } = o, m = new T.MeshBasicMaterial({ color: c, transparent: true, depthWrite: false, toneMapped: false, ...rest }); m.userData = { flat: true, tinted: true, order: order || 4 }; return m; };
    const rings = pool(new T.RingGeometry(.3, .38, 28).rotateX(-PI / 2), flat("#ffffff", { opacity: .9 }), 64), bar = pool(new T.PlaneGeometry(1, 1), flat("#ffffff", { depthTest: false, order: 7 }), 64), tiles = pool(new T.PlaneGeometry(.94, .94).rotateX(-PI / 2), flat("#ffffff", { opacity: .4, depthTest: false, order: 6 }), 64), frame = pool(new T.PlaneGeometry(1, 1).rotateX(-PI / 2), flat("#ffffff", { opacity: .85 }), 16);
    // the people, with where their limbs are
    const crowd = {}; function people(k, geo, cap) {
      const P = { n: 0, cap }; const build = () => { const g = geo.clone(); P.anim = new T.InstancedBufferAttribute(new Float32Array(P.cap * 4), 4); P.side = new T.InstancedBufferAttribute(new Float32Array(P.cap * 3), 3); g.setAttribute("anim", P.anim); g.setAttribute("side", P.side); const m = new T.InstancedMesh(g, Mo.crowd, P.cap); m.customDepthMaterial = Mo.shade; m.frustumCulled = false; m.castShadow = m.receiveShadow = true; m.count = 0; scene.add(m); return m; };
      P.mesh = build(); P.add = (m, c, a, b, d) => { if (P.n >= P.cap) { const old = P.mesh, oa = P.anim.array, os = P.side.array, om = old.instanceMatrix.array; P.cap *= 2; P.mesh = build(); P.mesh.instanceMatrix.array.set(om); P.anim.array.set(oa); P.side.array.set(os); scene.remove(old); old.geometry.dispose(); old.dispose(); } P.mesh.setMatrixAt(P.n, m); P.anim.setXYZW(P.n, a, b, d, 0); P.side.setXYZ(P.n, c.r, c.g, c.b); P.n++; };
      P.end = () => { P.mesh.count = P.n; P.mesh.visible = P.n > 0; P.mesh.instanceMatrix.needsUpdate = P.anim.needsUpdate = P.side.needsUpdate = true; P.n = 0; }; crowd[k] = P;
    }
    for (const [k, g] of Object.entries(Mo.people)) people(k, g, 48); people("leaning", Mo.leaning, 16);

    // ---------- size, and as much picture as the PC can keep up with
    const LEVELS = [{ px: 2, bloom: true, shadow: 4096 }, { px: 1.25, bloom: true, shadow: 2048 }, { px: 1, bloom: true, shadow: 2048 }, { px: .75, bloom: false, shadow: 1024 }]; let ms = 12, calm = 0;
    function size() { width = Math.max(2, canvas.clientWidth); height = Math.max(2, canvas.clientHeight); const L = LEVELS[level], r = Math.min(devicePixelRatio || 1, L.px); rd.setPixelRatio(r); rd.setSize(width, height, false); if (comp) comp.dispose(); comp = new T.EffectComposer(rd, new T.WebGLRenderTarget(width * r, height * r, { type: T.HalfFloatType, samples: level > 2 ? 0 : 4 })); comp.setPixelRatio(r); comp.setSize(width, height); comp.addPass(new T.RenderPass(scene, cam)); bloom = new T.UnrealBloomPass(new T.Vector2(width, height), .26, .5, .88); bloom.enabled = L.bloom; comp.addPass(bloom); comp.addPass(new T.OutputPass()); if (moon.shadow.mapSize.x !== L.shadow) { moon.shadow.mapSize.set(L.shadow, L.shadow); if (moon.shadow.map) { moon.shadow.map.dispose(); moon.shadow.map = null; } } }
    function pace(d) { ms += (Math.min(120, d * 1000) - ms) * .04; calm += d; if (ms > 27 && calm > 3 && level < LEVELS.length - 1) { level++; calm = 0; ms = 14; size(); } }

    // ---------- the camera
    const span = 21; function aim() { const h = span / C.zoom, a = h * width / height, jx = C.shake ? J(-1, 1) * C.shake : 0, jz = C.shake ? J(-1, 1) * C.shake : 0; cam.left = -a; cam.right = a; cam.top = h; cam.bottom = -h; cam.position.set(C.x + jx + LOOK.x, LOOK.y + 2.4, C.z + jz + LOOK.z); cam.lookAt(C.x + jx, 2.4, C.z + jz); cam.updateProjectionMatrix(); cam.updateMatrixWorld(); }
    const ray = new T.Raycaster(), nd = new T.Vector2();
    /** What is under a point of the picture: {x, y (tiles), b (a building), u (someone)}. */
    function pick(px, py, want) {
      nd.set(px / width * 2 - 1, 1 - py / height * 2); ray.setFromCamera(nd, cam); const o = ray.ray.origin, d = ray.ray.direction, out = { x: 0, y: 0, b: null, u: null }; let k = (o.y - 15) / -d.y, found = false;
      for (let y = 15; y > -.1; y -= .07) { const s = k + (15 - y) / -d.y, X = o.x + d.x * s, Z = o.z + d.z * s, i = Math.floor(X), j = Math.floor(Z); if (i >= 0 && j >= 0 && i < N && j < N) { const b = w && w.at[j * N + i] ? w.by.get(w.at[j * N + i]) : null; if (b && !(want === "ground") && y < baseOf(b) + tall(b)) { out.b = b; out.x = X; out.y = Z; found = true; break; } } if (land && y <= Math.max(land.ground(X, Z), sea)) { out.x = X; out.y = Z; found = true; break; } }
      if (!found) { const s = (o.y - .5) / -d.y; out.x = o.x + d.x * s; out.y = o.z + d.z * s; }
      if (w && want !== "ground") { let best = 20 * Math.max(1, C.zoom * .7); for (const [u, l] of looks) { if (!l.live) continue; const a = screen(l.x, l.y + .5, l.z), r = Math.hypot(a[0] - px, a[1] - py) - (KINDS[u.k].engine ? 14 * C.zoom : 0); if (r < best) { best = r; out.u = u; } } } return out;
    }
    const sv = V3(), screen = (x, y, z) => { sv.set(x, y, z).project(cam); return [(sv.x + 1) / 2 * width, (1 - sv.y) / 2 * height]; };
    /** The corners of what is on screen, on the ground: for the small map. */
    const corners = () => [[0, 0], [width, 0], [width, height], [0, height]].map(([x, y]) => { nd.set(x / width * 2 - 1, 1 - y / height * 2); ray.setFromCamera(nd, cam); const s = (ray.ray.origin.y - 2) / -ray.ray.direction.y; return [ray.ray.origin.x + ray.ray.direction.x * s, ray.ray.origin.z + ray.ray.direction.z * s]; });

    // ---------- where things stand
    const bases = new Map(); function baseOf(b) { let y = bases.get(b.id); if (y == null) { const X = b.x + b.w / 2, Z = b.y + b.h / 2; y = land.flat(X, Z); if (b.w > 1) { y = (y * 2 + land.flat(b.x + .3, b.y + .3) + land.flat(b.x + b.w - .3, b.y + b.h - .3)) / 4; } bases.set(b.id, y); } return y; }
    const tall = b => ({ keep: 9, wall: Mo.WALL, tower: Mo.TOWER, gate: 4, mill: 3.6, stakes: .7, farm: .5, pitch: 1.2, stairs: 2, quarry: 1.2 })[b.k] || 1.8, on = (x, y) => { const i = Math.floor(x), j = Math.floor(y); return i < 0 || j < 0 || i >= N || j >= N || !w.at[j * N + i] ? null : w.by.get(w.at[j * N + i]); };
    const wallAt = (x, y, team) => { const b = on(x, y); return b && WALLS.has(b.k) && w.players[b.p].team === team ? b : null; };
    /** Which way a building faces, 0 to 3, by what is around it. */
    function facing(b) {
      const team = w.players[b.p].team, h = w.homes[b.p]; if (b.k === "stairs") { for (let d = 0; d < 4; d++) { const o = on(b.x + DIRS[d][0], b.y + DIRS[d][1]); if (o && ["wall", "tower"].includes(o.k) && w.players[o.p].team === team) return d; } }
      if (b.k === "gate") { let a = 0, c = 0; for (let i = 0; i < 2; i++) { a += !!wallAt(b.x - 1, b.y + i, team) + !!wallAt(b.x + 2, b.y + i, team); c += !!wallAt(b.x + i, b.y - 1, team) + !!wallAt(b.x + i, b.y + 2, team); } if (a !== c) return a > c ? 0 : 1; return Math.abs(b.x - h[0]) > Math.abs(b.y - h[1]) ? 1 : 0; }
      if (["stairs", "stakes", "pitch"].includes(b.k)) { const x = b.x - h[0], y = b.y - h[1]; return Math.abs(x) > Math.abs(y) ? (x > 0 ? 0 : 2) : y > 0 ? 1 : 3; } return KINDS[b.k].w === 5 ? 0 : ((b.x * 7 + b.y * 13) % 2) * 2;
    }
    // scrub and rocks, wherever nothing is built
    let wild = []; function grow() { wild = []; const near_ = (x, y) => w.homes.some(([a, b]) => (x - a) ** 2 + (y - b) ** 2 < 22); for (let y = 2; y < N - 2; y++) for (let x = 2; x < N - 2; x++) { const l = w.land[y * N + x], h = i => Maps.hash(x, y, 40 + i); if (!l && land.land(x + .5, y + .5) < .06) continue; const X = x + h(1), Z = y + h(2), Y = land.ground(X, Z), t = y * N + x, s = .7 + h(3) * .7, r = h(4) * 6; if (l === Maps.ROCK) { if (h(5) < .24) wild.push([h(6) < .4 ? "crag" : "boulder", X, Y - .08, Z, r, s * .95, t]); } else if (!l) { if (h(5) < .13 && Y < .4) wild.push([h(6) < .3 ? "crag" : "boulder", X, Y - .05, Z, r, s * 1.5, t]); } else if (l === Maps.LAND && Y > 1.5) { if (h(5) < .5 && !near_(x, y)) wild.push(["tuft", X, Y, Z, r, s * 1.3, t]); if (h(7) < .09 && !near_(x, y)) wild.push(["bush", y % 2 ? X : x + .5, Y, Z, r, s * 1.2, t]); if (h(8) < .015) wild.push(["boulder", X, Y - .12, Z, r, s * .6, t]); } } }
    const spin = new WeakMap(), lift = new WeakMap(); const lit = [], burning = []; let gates = [], mills = [], chimneys = [], drawn = -1, drawnTick = -1, busy = false;
    /** Every building again: only after something was built, hit or lost. */
    function castles() {
      for (const k in kit) for (const P of kit[k]) P.n = 0; lit.length = burning.length = 0; gates = []; mills = []; chimneys = []; busy = false; const manned = new Set(); for (const [u] of looks) if (u.up) { const b = on(u.x, u.y); if (b) manned.add(b.id); }
      for (const [k, x, y, z, r, s, t_] of wild) if (!w.at[t_]) put(k, x, y, z, r, null, s, s, s);
      for (const b of w.list) {
        if (!b.b) continue; const K = KINDS[b.k], c = colours[b.p], X = b.x + b.w / 2, Z = b.y + b.h / 2, team = w.players[b.p].team, f = facing(b), base = baseOf(b), up = b.built >= 1; let y = base; if (!up) { busy = true; y -= (1 - sm(0, 1, b.built)) * (tall(b) + .3); if (b.k !== "stakes") put("scaffold", X, base, Z, 0, null, b.w * .98, Math.max(1, tall(b) * .8), b.h * .98); }
        if (b.k === "wall") { put("wall", X, y, Z); const h = w.homes[b.p]; for (let d = 0; d < 4; d++) { const [i, j] = DIRS[d]; if (wallAt(b.x + i, b.y + j, team)) continue; const o = on(b.x + i, b.y + j); if (o && o.k === "stairs") continue; if ((X - h[0] - .5) * i + (Z - h[1] - .5) * j > .1 && b.hp > K.hp * .35) put("merlon", X, y, Z, turn(d)); if ((b.x * 3 + b.y * 5) % 4 === 0) put("slit", X, y, Z, turn(d)); } }
        else if (b.k === "tower") { put("tower", X, y, Z, (b.x * 5 + b.y) % 7); const roof = (b.x + b.y * 3) % 2 === 0 && !manned.has(b.id); put(roof ? "roof" : "pennon", X, y, Z, 0, c); if (up) lit.push([X + .8, y + Mo.TOWER - 1.7, Z + .8, 1]); }
        else if (b.k === "gate") { const r = turn(f); put("gate", X, y, Z, r, c); gates.push({ b, x: X, y, z: Z, r, open: 0 }); if (up) for (const s of [-1, 1]) { const a = f ? [1.08, s * .9] : [s * .9, 1.08]; lit.push([X + a[0], y + 2.3, Z + a[1], .9]); } }
        else if (b.k === "keep") { put("keep", X, y, Z, 0, c); lit.push([X + 1.55, y + 2.6, Z + 1.9, 1.2], [X + 2.35, y + 2.6, Z + .7, 1.1]); }
        else { put(b.k, X, y, Z, turn(f), c); if (b.k === "mill") mills.push([X + .78, y + 3.3, Z + .78, b]); if (up && b.k === "pitch") lit.push([X, y + .35, Z, .8]); if (up && b.k === "smithy") { const s = f ? -1 : 1; lit.push([X + .78 * s, y + .75, Z - .45 * s, 1]); chimneys.push([X - .95 * s, y + 2.7, Z - .4 * s, b]); } if (up && b.k === "alehouse") { const s = f ? -1 : 1; chimneys.push([X + .4 * s, y + 2.9, Z - .45 * s, b]); } }
        if (up && b.hp < K.hp * .6 && b.k !== "stakes") burning.push({ x: X, y: base + Math.min(tall(b), 3) * .7, z: Z, w: b.w, k: 1 - b.hp / K.hp, stone: ["wall", "tower", "gate", "stairs"].includes(b.k) });
      }
      for (const P of pools) if (!P.live) P.end();
    }
    for (const P of [rings, bar, tiles, frame, ...kit.bars, ...kit.sails]) P.live = true;

    // ---------- people: where each is drawn, and those who fell
    const looks = new Map(), fallen = [], folk = []; let folkAt = 0;
    function footing(x, y, up) { const b = on(x, y); if (b && b.built >= 1) { const K = KINDS[b.k]; if (K.up === 1 && up) return baseOf(b) + (b.k === "tower" ? Mo.TOWER : Mo.WALL); if (K.up === 2) { const [i, j] = DIRS[facing(b)]; return baseOf(b) + Mo.WALL * cl((x - b.x - .5) * i + (y - b.y - .5) * j + .5); } } return Math.max(land.ground(x, y), sea - .12); }
    const TWIN = { ram: [[-.5, .72], [.5, .72], [-.5, -.72], [.5, -.72]], slinger: [[.9, .95], [-.7, .95], [.2, -.95]], ladder: [[-.95, 0]] };
    function body(k, x, y, z, ry, c, phase, move, strike, tip = 0, size = 1.12) { mx.compose(p3.set(x, y, z), q.setFromEuler(e3.set(0, ry, tip, "YXZ")), s3.set(size, size, size)); crowd[k].add(mx, c, phase, move, strike); }
    function drawPeople(a, dt, picked) {
      for (const l of looks.values()) l.live = false;
      for (const u of w.list) {
        if (u.b) continue; let l = looks.get(u); const x = u.px + (u.x - u.px) * a, z = u.py + (u.y - u.py) * a, foot = footing(x, z, u.up); if (!l) { l = { x, y: foot, z, ry: Math.atan2(-u.dy, u.dx), ph: J(0, 6), mv: 0, st: 9, foot: 0 }; looks.set(u, l); } l.live = true;
        const d = Math.hypot(x - l.x, z - l.z), K = KINDS[u.k]; l.x = x; l.z = z; l.y = Math.abs(foot - l.y) > 2 && d > 1 ? foot : near(l.y, foot, 12, dt); l.mv = near(l.mv, cl(d / Math.max(dt, .001) / 1.1), 10, dt); l.ph += d * 6.2; l.st += dt; l.ry = angle(l.ry, Math.atan2(-u.dy, u.dx), 1 - Math.exp(-9 * dt));
        const swing = K.engine && K.shoots ? (l.st < .22 ? l.st / .22 : Math.max(0, 1 - (l.st - .6) / 3.5)) : l.st < .1 ? l.st / .1 : Math.max(0, 1 - (l.st - .1) / .35), c = colours[u.p].cloth, eng = K.engine ? 1 : 1.12, k = K.climbs ? "ladder" : u.k; body(k, x, l.y, z, l.ry, c, l.ph, l.mv, cl(swing), 0, eng); if (TWIN[k]) for (const [i, j] of TWIN[k]) { const co = Math.cos(l.ry), si = Math.sin(l.ry), X = x + i * co + j * si, Z = z - i * si + j * co; body("crew", X, footing(X, Z, 0), Z, l.ry, c, l.ph + i * 3, l.mv, 0); }
        const sel = picked && picked.has(u.id); if (sel) { mx.compose(p3.set(x, l.y + .07, z), q.identity(), s3.setScalar(K.engine ? 3 : 1)); rings.add(mx, white); } if ((sel || u.hp < K.hp * .5) && u.hp < K.hp) life(x, l.y + (K.engine ? 2.3 : 1.45), z, .7, u.hp / K.hp, colours[u.p].bar);
      }
      for (const [u, l] of looks) if (!l.live) { looks.delete(u); if (!l.drowned && !KINDS[u.k].climbs) { fallen.push({ k: u.k, x: l.x, y: l.y, z: l.z, ry: l.ry, c: colours[u.p].cloth, t: 0, d: Math.random() < .5 ? 1 : -1, eng: !!KINDS[u.k].engine, up: u.up }); if (fallen.length > 260) fallen.shift(); } }
      for (let i = fallen.length - 1; i >= 0; i--) { const f = fallen[i]; f.t += dt; if (f.t > GONE) { fallen.splice(i, 1); continue; } if (f.eng) { if (f.t < dt * 1.5) { fx.ruin(f.x, f.y, f.z, 1.6, 1, 1.2, true); fx.spark(f.x, f.y + 1, f.z); } continue; } const k = sm(0, .45, f.t); if (f.up) { f.x += f.ox || 0; } body(f.k, f.x, f.y + .1 * k - sm(GONE - 2, GONE, f.t) * .35, f.z, f.ry, f.c, 0, 0, .3, f.d * 1.5 * k); }
    }
    const camQ = new T.Quaternion(), right = V3(), black = new T.Color("#0b0d0e"), green = new T.Color("#8fcb8a"), amber = new T.Color("#e9b44c"), red = new T.Color("#f0866b"), blue = new T.Color("#bfe6df");
    function life(x, y, z, l, f, c) { const k = 1.5 / Math.max(1, C.zoom * .8); mx.compose(p3.set(x, y, z), camQ, s3.set(l + .06 * k, .13 * k, 1)); bar.add(mx, black); f = cl(f, .02); mx.compose(p3.set(x, y, z).addScaledVector(right, -l * (1 - f) / 2), camQ, s3.set(l * f, .075 * k, 1)); bar.add(mx, c || (f > .6 ? green : f > .3 ? amber : red)); }

    // villagers: only for the eye. They walk between the keep and the workshops, by the ways the match itself knows
    function village(dt) {
      if ((folkAt -= dt) < 0) { folkAt = .25; const want = w.players.map(P => P.alive && !P.raid ? Math.min(12, P.busy + 2) : 0), has = w.players.map(() => 0); for (const f of folk) has[f.p]++; const p = want.findIndex((n, i) => has[i] < n), idle = folk.find(f => !f.path && f.wait < 0) || (p >= 0 ? (() => { const h = w.homes[p], f = { p, x: h[0] + J(-2, 3), y: h[1] + 3.6, ry: 0, ph: 0, wait: 0, path: null }; folk.push(f); return f; })() : null); if (idle) route(idle); }
      for (let i = folk.length - 1; i >= 0; i--) {
        const f = folk[i], P = w.players[f.p]; if (!P.alive) { folk.splice(i, 1); continue; } let mv = 0; f.wait -= dt;
        if (f.path && f.wait < 0) { const g = f.path[f.at]; if (!g) { f.path = null; f.wait = J(2, 7); } else { const dx = g[0] - f.x, dy = g[1] - f.y, d = Math.hypot(dx, dy), s = Math.min(d, dt * 1.05); if (d < .1) f.at++; else { f.x += dx / d * s; f.y += dy / d * s; f.ry = angle(f.ry, Math.atan2(-dy, dx), 1 - Math.exp(-8 * dt)); f.ph += s * 6.2; mv = .8; } } }
        const b = on(f.x, f.y); if (b && !KINDS[b.k].open && b.k !== "gate" && b.built > .1) { folk.splice(i, 1); continue; } body("folk", f.x, footing(f.x, f.y, 0), f.y, f.ry, white, f.ph, mv, 0);
      }
    }
    function route(f) { const mine = w.list.filter(b => b.b && b.p === f.p && b.built >= 1 && (KINDS[b.k].tab === "work" || b.k === "keep")); if (!mine.length) return; const b = mine[Math.floor(Math.random() * mine.length)], goals = []; for (let i = -1; i <= b.w; i++) for (let j = -1; j <= b.h; j++) if ((i < 0 || j < 0 || i === b.w || j === b.h) && S.level(w, f.p, (b.y + j) * N + b.x + i) === 0) goals.push((b.y + j) * N + b.x + i); f.wait = J(.5, 3); if (!goals.length) return; const d = S.field(w, f.p, "v" + b.id, goals), path = []; let t0 = Math.floor(f.y) * N + Math.floor(f.x); for (let n = 0; n < 90 && d[t0] > 0 && d[t0] < 700; n++) { let best = -1, v = d[t0]; for (const [i, j] of [[1, 0], [-1, 0], [0, 1], [0, -1], [1, 1], [1, -1], [-1, 1], [-1, -1]]) { const k = t0 + j * N + i; if (d[k] < v && S.level(w, f.p, k) === 0 && (!i || !j || (S.level(w, f.p, t0 + i) === 0 && S.level(w, f.p, t0 + j * N) === 0))) { v = d[k]; best = k; } } if (best < 0) break; t0 = best; path.push([t0 % N + J(.25, .75), Math.floor(t0 / N) + J(.25, .75)]); } f.path = path; f.at = 0; }

    // ---------- light: the ten fires nearest to the middle of the picture shine on what is around them
    function fires(dt) {
      const all = []; for (const [x, y, z, k] of lit) { const f = .85 + .15 * Math.sin(t * 11 + x * 7) * Math.sin(t * 7.3 + z * 5); fx.quad(0, x, y + .16, z, (.3 * k + .1) * (1.9 - f), (.55 * k + .2) * f, 1.7, 1.5, 1.3, 1, 1); fx.quad(1, x + .2, y + .2, z + .2, 2.6 * k * f, 2.6 * k * f, 1, 1, 1, .5, 1); all.push([x + .35, y + .4, z + .35, 8 * k * f, 6.5]); }
      for (const b of burning) { const r = b.stone ? .25 : 1; if (Math.random() < dt * 9 * b.k * (b.stone ? 1 : 2)) fx.smoke(b.x + J(-.4, .4) * b.w, b.y + .6, b.z + J(-.4, .4) * b.w, b.stone ? .6 : 1.1, .75); if (!b.stone || b.k > .7) { for (let i = 0; i < 2; i++) if (Math.random() < dt * 24 * b.k * r) fx.flame(b.x + J(-.35, .35) * b.w, b.y, b.z + J(-.35, .35) * b.w, .5 + b.k * .7); if (Math.random() < dt * 6 * b.k) fx.spark(b.x, b.y + .5, b.z); const f = .8 + .2 * Math.sin(t * 13 + b.x); fx.quad(1, b.x + 1, b.y + .8, b.z + 1, 6 * b.k, 6 * b.k, 1, 1, 1, .4 * f, 1); all.push([b.x + .4, b.y + 1.6, b.z + .4, 40 * b.k * f * (r + .2), 12]); } }
      const far = l => (l[0] - C.x) ** 2 + (l[2] - C.z) ** 2 - l[3] * 4; all.sort((a, b) => far(a) - far(b)); lamps.forEach((l, i) => { const a = all[i]; if (!a) { l.intensity = 0; return; } l.position.set(a[0], a[1], a[2]); l.intensity = a[3]; l.distance = a[4]; });
      for (const [x, y, z, b] of chimneys) if (b.staff && Math.random() < dt * 5) fx.smoke(x, y, z, .42, .05);
    }

    // ---------- what just happened
    const hears = { play() {} }; const heard = (n, x, z, v = 1) => { const [a, b] = screen(x, 2, z), dx = (a / width - .5) * 2, dy = (b / height - .5) * 2, far = Math.max(0, Math.max(Math.abs(dx), Math.abs(dy)) - 1); hears.play(n, v * cl(1 - far * .9) * cl(.45 + C.zoom * .3, 0, 1), cl(dx, -1, 1) * .7); };
    const legs = new Map(); function events(ev) {
      for (const e of ev) {
        if (e.t === "hit") {
          const K = KINDS[e.k], u = w.by.get(e.id), l = u && looks.get(u); if (l) l.st = 0; const b = w.by.get(e.to), ty = b ? b.b ? baseOf(b) + Math.min(1.6, tall(b) * .6) : footing(b.x, b.y, b.up) + .6 : land.ground(e.X, e.Y) + .5, sy = (l ? l.y : footing(e.x, e.y, e.up)) + (K.engine ? 3.4 : .85);
          if (K.shoots && K.engine) { heard("sling", e.x, e.y); fx.shot([e.x, sy, e.y], [e.X, ty, e.Y], { stone: true, wait: .15, land: () => { for (let i = 0; i < 9; i++) fx.dust(e.X, ty, e.Y, 1); for (let i = 0; i < 4; i++) fx.spark(e.X, ty, e.Y); heard("crash", e.X, e.Y); C.shake = Math.max(C.shake, .12); } }); }
          else if (K.shoots) { heard("arrow", e.x, e.y, .6); fx.shot([e.x, sy, e.y], [e.X + J(-.2, .2), ty, e.Y + J(-.2, .2)], { wait: J(0, .12), fire: e.id % 7 === 0 }); }
          else if (K.engine) { heard("ram", e.X, e.Y); C.shake = Math.max(C.shake, .06); const x = e.x + (e.X - e.x) * .8, z = e.y + (e.Y - e.y) * .8; for (let i = 0; i < 4; i++) fx.dust(x, ty, z, .6); }
          else { heard(b && b.b ? "chop" : "clash", e.X, e.Y, .7); if (Math.random() < .3) fx.spark(e.x + (e.X - e.x) * .6, ty, e.y + (e.Y - e.y) * .6, .6); }
        } else if (e.t === "down") { const K = KINDS[e.k]; if (K.b) { const y = land.flat(e.x, e.y); fx.ruin(e.x, y, e.y, K.w, K.h, e.k === "keep" ? 8 : 2.6, K.tab === "work" || e.k === "gate"); heard(e.k === "keep" ? "collapse" : "crash", e.x, e.y); C.shake = Math.max(C.shake, e.k === "keep" ? .5 : .1); } else heard("fall", e.x, e.y, .5); }
        else if (e.t === "drown") { fx.splash(e.x, sea + .1, e.y); for (const [u, l] of looks) if (!w.by.has(u.id) && Math.abs(l.x - e.x) + Math.abs(l.z - e.y) < 1) l.drowned = true; heard("splash", e.x, e.y, .6); }
        else if (e.t === "burn") { const y = land.flat(e.x, e.y); for (let i = 0; i < 46; i++) fx.flame(e.x + J(-1.9, 1.9), y + J(0, .5), e.y + J(-1.9, 1.9), J(.6, 1.2)); for (let i = 0; i < 14; i++) { fx.smoke(e.x + J(-1.5, 1.5), y + 1, e.y + J(-1.5, 1.5), 1, .8); fx.spark(e.x + J(-1, 1), y + .6, e.y + J(-1, 1)); } heard("burn", e.x, e.y); }
        else if (e.t === "ladder") { legs.set(e.y * N + e.x, Math.atan2(-(e.fy - e.y - .5), e.fx - e.x - .5)); heard("wood", e.x, e.y); }
        else if (e.t === "built") { for (let i = 0; i < 5; i++) fx.dust(e.x, land.flat(e.x, e.y), e.y, KINDS[e.k].w * .6); heard("wood", e.x, e.y, .8); }
      }
    }

    // ---------- the building being placed, and what is chosen
    let ghost = null; const WARM = new T.Color("#f0dcc0"), gMat = [new T.MeshStandardMaterial({ color: "#8fd0a0", transparent: true, opacity: .55, depthWrite: false }), new T.MeshStandardMaterial({ color: "#d06a55", transparent: true, opacity: .5, depthWrite: false })], halo = new T.Mesh(new T.RingGeometry(S.REACH - .12, S.REACH, 120).rotateX(-PI / 2), new T.MeshBasicMaterial({ color: "#efe6d2", transparent: true, opacity: .3, depthTest: false, depthWrite: false, toneMapped: false })); halo.visible = false; halo.renderOrder = 6; scene.add(halo);
    /** g: {k, at: [[x, y, ok]], p} or null. */
    function hint(g) {
      halo.visible = !!g; if (!g) { if (ghost) ghost.visible = false; return; } const h = w.homes[g.p]; halo.position.set(h[0] + .5, 3.2, h[1] + .5); const K = KINDS[g.k]; if (!ghost || ghost.userData.k !== g.k) { if (ghost) scene.remove(ghost); ghost = new T.Group(); ghost.userData.k = g.k; for (const [, geo] of Mo.B[g.k]) ghost.add(new T.Mesh(geo, gMat[0])); scene.add(ghost); }
      for (const [x, y, ok] of g.at) for (let j = 0; j < K.h; j++) for (let i = 0; i < K.w; i++) { mx.compose(p3.set(x + i + .5, land.ground(x + i + .5, y + j + .5) + .1, y + j + .5), q.identity(), s3.setScalar(1)); tiles.add(mx, ok ? green : red); }
      const one = g.at.length === 1 && g.at[0]; ghost.visible = !!one; if (one) { const f = { x: one[0], y: one[1], w: K.w, h: K.h, k: g.k, p: g.p }; ghost.position.set(one[0] + K.w / 2, land.flat(one[0] + K.w / 2, one[1] + K.h / 2), one[1] + K.h / 2); ghost.rotation.y = turn(facing(f)); for (const m of ghost.children) m.material = gMat[one[2] ? 0 : 1]; }
    }
    const marks = []; const mark = (x, y, foe) => marks.push({ x, y, t: 0, c: foe ? red : blue });

    /** One picture. o: {alpha: between two ticks, dt, picked: ids, building: a chosen building, ghost, still: no shaking or rain} */
    function draw(o) {
      const dt = o.dt; t += dt; pace(o.real || dt); if (C.goal) { C.x = near(C.x, C.goal[0], 9, dt); C.z = near(C.z, C.goal[1], 9, dt); if (Math.abs(C.x - C.goal[0]) + Math.abs(C.z - C.goal[1]) < .05) C.goal = null; } if (o.still) C.shake = 0; else C.shake = Math.max(0, C.shake - dt * .8);
      // the sea goes down just before the sand is dry, and comes back over it as it turns
      const T_ = S.tide(w, w.tick + o.alpha), s = T_.left / S.TICKS, up = T_.low ? 1 - sm(0, 9, s) * 1 : 0, goal = T_.low ? mix(.3, 0, 1 - up) : mix(.24, .95, sm(0, 11, s)); sea = near(sea, goal, 1.6, dt); land.tide(sea, t);
      const day = sm(.1, .8, sea); moon.color.set("#c4dcee").lerp(WARM, day); moon.intensity = 3.7 + .6 * day; sky.intensity = 1.5 + .5 * day; fx.rain(t, o.still ? 0 : .34 - .16 * day);
      aim(); camQ.copy(cam.quaternion); right.set(1, 0, 0).applyQuaternion(camQ); const r = Math.min(72, span / C.zoom * Math.max(1.5, width / height * 1.15)), g = r * 2 / moon.shadow.mapSize.x * 8, sx = Math.round(C.x / g) * g, sz = Math.round(C.z / g) * g; moon.target.position.set(sx, 0, sz); moon.position.set(sx - 34 * 1.6, 46 * 1.6, sz + 22 * 1.6); const sc = moon.shadow.camera; if (Math.abs(sc.right - r) > .01) { Object.assign(sc, { left: -r, right: r, top: r, bottom: -r, near: 1, far: 220 }); sc.updateProjectionMatrix(); }
      if (drawn !== w.version || ((busy || w.tick % 20 === 0) && drawnTick !== w.tick)) { castles(); drawn = w.version; drawnTick = w.tick; }
      fx.step(dt, (x, z) => Math.max(land.ground(x, z), sea - .3)); for (const P of [rings, bar, tiles, frame, ...kit.bars, ...kit.sails]) P.n = 0;
      drawPeople(o.alpha, dt, o.picked); village(dt); fires(dt); hint(o.ghost || null);
      for (const G of gates) { let near_ = false; for (const l of looks.values()) if (Math.abs(l.x - G.x) < 1.9 && Math.abs(l.z - G.z) < 1.9 && l.y < G.y + 1) { near_ = true; break; } if (!near_) for (const f of folk) if (f.path && Math.abs(f.x - G.x) < 1.9 && Math.abs(f.y - G.z) < 1.9) { near_ = true; break; } const o_ = near(lift.get(G.b) || 0, near_ ? 1 : 0, 5, dt); lift.set(G.b, o_); put("bars", G.x, G.y + o_ * 1.6, G.z, G.r); }
      for (const [x, y, z, b] of mills) { const a = (spin.get(b) || 0) + dt * (b.built >= 1 && b.staff ? .8 : .12); spin.set(b, a); put("sails", x, y, z, PI / 4, null, 1, 1, 1, a); }
      for (let i = 0; i < N * N; i++) { const p = w.ladders[i]; if (p < 0) continue; const x = i % N, z = Math.floor(i / N), b = on(x, z); if (!b) continue; const a = legs.get(i) || 0, d = Math.abs(Math.cos(a)) > Math.abs(Math.sin(a)) ? (Math.cos(a) > 0 ? 0 : 2) : Math.sin(a) < 0 ? 1 : 3; mx.compose(p3.set(x + .5 + DIRS[d][0] * .52, baseOf(b), z + .5 + DIRS[d][1] * .52), q.setFromEuler(e3.set(0, turn(d), 0)), s3.setScalar(1)); crowd.leaning.add(mx, white, 0, 0, 0); }
      const b = o.building && w.by.get(o.building); if (b) { const y = baseOf(b) + .12, L = (x, z, a, c) => { mx.compose(p3.set(x, y, z), q.identity(), s3.set(a, 1, c)); frame.add(mx, white); }; L(b.x + b.w / 2, b.y - .04, b.w + .16, .09); L(b.x + b.w / 2, b.y + b.h + .04, b.w + .16, .09); L(b.x - .04, b.y + b.h / 2, .09, b.h + .16); L(b.x + b.w + .04, b.y + b.h / 2, .09, b.h + .16); }
      for (const e of w.list) if (e.b && (e === b || w.tick - e.hit < 60) && e.hp < KINDS[e.k].hp && e.built >= 1) life(e.x + e.w / 2, baseOf(e) + tall(e) + (e.k === "keep" ? 1 : .8), e.y + e.h / 2, .5 + e.w * .45, e.hp / KINDS[e.k].hp);
      for (let i = marks.length - 1; i >= 0; i--) { const m = marks[i]; m.t += dt; if (m.t > .6) { marks.splice(i, 1); continue; } mx.compose(p3.set(m.x, Math.max(land.ground(m.x, m.y), sea) + .12, m.y), q.identity(), s3.setScalar(2.4 - m.t * 2.6)); rings.add(mx, m.c); }
      for (const P of pools) if (P.live) P.end(); for (const k in crowd) crowd[k].end(); fx.done(); rd.info.reset(); comp.render(dt);
    }

    /** Starts showing a match. */
    function show(match, sides) {
      if (land) land.drop(); M = match; w = match.w; looks.clear(); fallen.length = folk.length = marks.length = 0; bases.clear(); legs.clear(); fx.clear(); land = W.build(w.map, scene, Mo.roughB); grow(); sea = .95; drawn = -1; calm = 0; ms = 12;
      colours = sides.map(c => { const cloth = new T.Color(c), h = cloth.getHSL({}), roof = new T.Color().setHSL(h.h, h.s * .62, h.l * .74); return { cloth: cloth.multiplyScalar(.8), roof, bar: null }; }); size(); aim();
    }
    addEventListener("resize", () => { if (w) size(); });
    return { C, draw, show, size, pick, screen, corners, events, mark, hears, looks, get land() { return land; }, get sea() { return sea; }, get info() { return { level, ms: Math.round(ms), calls: rd.info.render.calls, tris: rd.info.render.triangles }; }, hide() { w = null; } };
  }
  window.TideView = { create };
})();
