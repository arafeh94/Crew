// Tidekeep's fire, smoke, arrows, stones, rubble and rain. All particles are one draw: a small picture sheet, drawn as
// quads that face the camera, lit ones adding light and smoke covering what is behind. window.TideFx.
(function () {
  const T = THREE, { fbm, sm, cl } = window.TideWorld, J = (a, b) => a + Math.random() * (b - a), MOST = 5000;
  /** Four pictures side by side: flame, glow, smoke, water. */
  function sheet() {
    const c = document.createElement("canvas"); c.width = 512; c.height = 128; const g = c.getContext("2d"); let q = g.createRadialGradient(64, 88, 2, 64, 78, 44); q.addColorStop(0, "#fff3c0"); q.addColorStop(.3, "#ffb340"); q.addColorStop(.65, "rgba(230,70,10,.65)"); q.addColorStop(1, "rgba(120,10,0,0)"); g.fillStyle = q; g.beginPath(); g.moveTo(64, 2); g.bezierCurveTo(74, 40, 106, 60, 100, 94); g.bezierCurveTo(94, 126, 34, 126, 28, 94); g.bezierCurveTo(24, 66, 56, 44, 64, 2); g.fill();
    q = g.createRadialGradient(192, 64, 0, 192, 64, 62); q.addColorStop(0, "rgba(255,150,50,.6)"); q.addColorStop(.3, "rgba(255,110,25,.2)"); q.addColorStop(1, "rgba(255,80,0,0)"); g.fillStyle = q; g.fillRect(128, 0, 128, 128);
    const cloud = (x0, f) => { const d = g.createImageData(128, 128); for (let i = 0; i < 16384; i++) { const x = i % 128, y = i >> 7, r = Math.hypot(x - 64, y - 64) / 62; d.data.set([255, 255, 255, f(x, y, r) * 255], i * 4); } g.putImageData(d, x0, 0); }; cloud(256, (x, y, r) => cl((1 - r) * 1.5) * sm(.25, .7, fbm(x / 13, y / 13) + (1 - r) * .22)); cloud(384, (x, y, r) => cl(1 - r) * sm(.45, .62, fbm(x / 7 + 30, y / 7)));
    const t = new T.CanvasTexture(c); t.colorSpace = T.SRGBColorSpace; t.generateMipmaps = false; t.minFilter = T.LinearFilter; return t;
  }
  function create(scene, models) {
    const geo = new T.InstancedBufferGeometry(); geo.setAttribute("position", new T.BufferAttribute(new Float32Array([-.5, -.5, 0, .5, -.5, 0, .5, .5, 0, -.5, .5, 0]), 3)); geo.setIndex([0, 1, 2, 0, 2, 3]); const A = new Float32Array(MOST * 4), Bq = new Float32Array(MOST * 4), Cq = new Float32Array(MOST * 4), at = (n, a) => { const b = new T.InstancedBufferAttribute(a, 4); b.setUsage(T.DynamicDrawUsage); geo.setAttribute(n, b); return b; }, aA = at("where", A), aB = at("how", Bq), aC = at("tone", Cq);
    const mat = new T.ShaderMaterial({ uniforms: { map: { value: sheet() } }, transparent: true, depthWrite: false, blending: T.CustomBlending, blendSrc: T.OneFactor, blendDst: T.OneMinusSrcAlphaFactor, blendEquation: T.AddEquation,
      vertexShader: `attribute vec4 where, how, tone; varying vec2 vU; varying vec4 vT; varying float vA; void main() { float c = cos(how.y), s = sin(how.y); vec2 p = mat2(c, s, -s, c) * (position.xy * vec2(where.w, how.x)); vec4 m = viewMatrix * vec4(where.xyz, 1.); m.xy += p; m.z += .5; gl_Position = projectionMatrix * m; vU = vec2((position.x + .5 + how.z) / 4., position.y + .5); vT = tone; vA = how.w; }`,
      fragmentShader: `uniform sampler2D map; varying vec2 vU; varying vec4 vT; varying float vA; void main() { vec4 q = texture2D(map, vU); float a = q.a * vT.a; gl_FragColor = vec4(q.rgb * vT.rgb * a, a * (1. - vA)); }` });
    const mesh = new T.Mesh(geo, mat); mesh.frustumCulled = false; mesh.renderOrder = 5; scene.add(mesh);
    let n = 0; const ps = [];
    /** One quad this frame. pic: 0 flame, 1 glow, 2 smoke, 3 water; lit: adds light. */
    function quad(pic, x, y, z, w, h, r, g, b, a, lit = 0, rot = 0) { if (n >= MOST) return; const i = n++ * 4; A[i] = x; A[i + 1] = y; A[i + 2] = z; A[i + 3] = w; Bq[i] = h; Bq[i + 1] = rot; Bq[i + 2] = pic; Bq[i + 3] = lit; Cq[i] = r; Cq[i + 1] = g; Cq[i + 2] = b; Cq[i + 3] = a; }
    /** One that lives on: v how it moves, s and S its size at first and at last. */
    const puff = p => { if (ps.length < 2600) ps.push({ pic: 2, t: 0, life: 1, vx: 0, vy: 0, vz: 0, s: .5, S: 1, r: 1, g: 1, b: 1, a: .4, lit: 0, rot: J(0, 6), fall: 0, tall: 1, ...p }); };
    const smoke = (x, y, z, k = 1, dark = .5) => { const v = J(.32, .42) * (1 - dark * .62); puff({ x: x + J(-.15, .15) * k, y, z: z + J(-.15, .15) * k, vx: -.75 - J(0, .3), vy: J(.8, 1.3), vz: -.12, s: .45 * k, S: 2.6 * k, life: J(2.4, 4), r: v, g: v * 1.03, b: v * 1.06, a: .34 }); };
    const spark = (x, y, z, k = 1) => puff({ pic: 1, x, y, z, vx: J(-1.2, .3) * k, vy: J(1, 3) * k, vz: J(-.6, .6) * k, s: .14, S: .05, r: 5, g: 3, b: 1.4, a: 1, lit: 1, life: J(.6, 1.7) });
    const flame = (x, y, z, k) => puff({ pic: 0, x: x + J(-.5, .5) * k, y: y + J(0, .3) * k, z: z + J(-.5, .5) * k, vx: -.15, vy: J(.5, 1.2) * k, s: J(.45, .8) * k, S: .2 * k, tall: 1.9, r: 1.7, g: 1.4, b: 1.1, a: .8, lit: 1, rot: J(-.25, .25), life: J(.35, .7) });
    const dust = (x, y, z, k = 1, c = .3) => puff({ x: x + J(-.5, .5) * k, y: y + J(0, .4), z: z + J(-.5, .5) * k, vx: J(-.8, .5), vy: J(.2, .9), vz: J(-.5, .5), s: .6 * k, S: 2 * k, life: J(.8, 2), r: c * 1.06, g: c, b: c * .92, a: .42 });
    const splash = (x, y, z, k = 1) => { for (let i = 0; i < 7; i++) puff({ pic: 3, x: x + J(-.25, .25), y, z: z + J(-.25, .25), vx: J(-.8, .8), vy: J(1.2, 2.8) * k, vz: J(-.8, .8), fall: 6, s: .25 * k, S: .8 * k, life: J(.4, .8), r: .6, g: .72, b: .76, a: .7 }); };

    // things that fly: arrows, stones, and what is left of a wall
    const pool = (g, m, k) => { const q = new T.InstancedMesh(g, m, k); q.count = 0; q.frustumCulled = false; q.castShadow = true; q.receiveShadow = true; scene.add(q); return q; }, shaft = pool(new T.CylinderGeometry(.017, .017, .66, 4), new T.MeshBasicMaterial({ color: "#a3a8a2" }), 700), ball = pool(new T.IcosahedronGeometry(.19, 1), models.M.rubble, 40), chunk = pool(new T.BoxGeometry(1, 1, 1), models.M.rubble, 500), plank = pool(new T.BoxGeometry(1, .16, .24), models.M.beam, 300); shaft.castShadow = false;
    const shots = [], bits = [], mx = new T.Matrix4(), q = new T.Quaternion(), up = new T.Vector3(0, 1, 0), v = new T.Vector3(), o = new T.Vector3(), one = new T.Vector3(1, 1, 1), e = new T.Euler();
    /** Something thrown from a to b ([x, y, z]); land(): when it gets there. */
    function shot(a, b, o2 = {}) { if (shots.length > 680) return; const d = Math.hypot(b[0] - a[0], b[2] - a[2]); shots.push({ a, b, t: -(o2.wait || 0), T: d / (o2.stone ? 11 : 17) + .12, h: o2.stone ? 1.5 + d * .3 : .3 + d * .11, stone: o2.stone, fire: o2.fire, land: o2.land }); }
    function ruin(x, y, z, w, d, h, wood) { const k = Math.min(26, 5 + w * d * 2.2); for (let i = 0; i < k; i++) { if (bits.length > 480) bits.shift(); bits.push({ wood: wood && i % 3 !== 0, x: x + J(-.5, .5) * w, y: y + J(.1, 1) * h, z: z + J(-.5, .5) * d, vx: J(-1.6, 1.6), vy: J(0, 2.4), vz: J(-1.6, 1.6), rx: J(0, 6), ry: J(0, 6), sx: J(-5, 5), s: wood && i % 3 !== 0 ? J(.4, 1.1) : J(.16, .46), t: 0 }); } for (let i = 0; i < 8 + w * 5; i++) dust(x + J(-.5, .5) * w, y + J(0, .6) * h, z + J(-.5, .5) * d, 1.2); }

    /** ground(x, z): where rubble comes to rest. */
    function step(dt, ground) {
      n = 0; for (let i = ps.length - 1; i >= 0; i--) { const p = ps[i]; p.t += dt; const f = p.t / p.life; if (f >= 1) { ps[i] = ps[ps.length - 1]; ps.pop(); continue; } p.vy -= p.fall * dt; p.x += p.vx * dt; p.y += p.vy * dt; p.z += p.vz * dt; const s = p.s + (p.S - p.s) * f; quad(p.pic, p.x, p.y, p.z, s, s * p.tall, p.r, p.g, p.b, p.a * (p.lit ? 1 - f : Math.min(1, f * 6) * (1 - f)), p.lit, p.rot + (p.pic === 2 ? p.t * .15 : 0)); }
      let a = 0, b = 0; for (let i = shots.length - 1; i >= 0; i--) {
        const s = shots[i]; s.t += dt; if (s.t < 0) continue; const f = s.t / s.T; if (f >= 1) { shots[i] = shots[shots.length - 1]; shots.pop(); if (s.land) s.land(); continue; }
        const y = s.a[1] + (s.b[1] - s.a[1]) * f + 4 * s.h * f * (1 - f); o.set(s.a[0] + (s.b[0] - s.a[0]) * f, y, s.a[2] + (s.b[2] - s.a[2]) * f);
        if (s.stone) { e.set(s.t * 7, s.t * 3, 0); mx.compose(o, q.setFromEuler(e), one); ball.setMatrixAt(b++, mx); if (b > 39) b = 39; if (Math.random() < dt * 30) smoke(o.x, o.y, o.z, .3, .1); } else { v.set(s.b[0] - s.a[0], s.b[1] - s.a[1] + 4 * s.h * (1 - 2 * f), s.b[2] - s.a[2]).normalize(); mx.compose(o, q.setFromUnitVectors(up, v), one); shaft.setMatrixAt(a++, mx); if (s.fire) { quad(1, o.x, o.y, o.z, .9, .9, 1.6, 1.3, 1, .8, 1); quad(0, o.x, o.y + .06, o.z, .16, .3, 1.7, 1.4, 1.1, 1, 1); } }
      }
      let c = 0, w = 0; for (let i = bits.length - 1; i >= 0; i--) { const p = bits[i]; p.t += dt; if (p.t > 26) { bits.splice(i, 1); continue; } const g = ground(p.x, p.z) + p.s * .2; if (!p.down) { p.vy -= 11 * dt; p.x += p.vx * dt; p.z += p.vz * dt; p.y += p.vy * dt; p.rx += p.sx * dt; if (p.y < g && p.vy < 0) { p.y = g; if (p.vy > -2.5) p.down = true; p.vy *= -.25; p.vx *= .5; p.vz *= .5; p.sx *= .4; } } const k = p.s * cl((26 - p.t) / 4); e.set(p.rx, p.ry, 0); mx.compose(o.set(p.x, p.y, p.z), q.setFromEuler(e), v.set(k, p.wood ? k : k * .7, p.wood ? k : k * .85)); p.wood ? w < 300 && plank.setMatrixAt(w++, mx) : c < 500 && chunk.setMatrixAt(c++, mx); }
      for (const [m, k] of [[shaft, a], [ball, b], [chunk, c], [plank, w]]) { m.count = k; m.visible = k > 0; if (k) m.instanceMatrix.needsUpdate = true; }
    }
    function done() { geo.instanceCount = n; for (const b of [aA, aB, aC]) { b.clearUpdateRanges(); b.addUpdateRange(0, n * 4); b.needsUpdate = true; } }

    // rain, drawn straight onto the picture
    const drops = 900, rg = new T.InstancedBufferGeometry(); rg.setAttribute("position", new T.BufferAttribute(new Float32Array([-.5, 0, 0, .5, 0, 0, .5, 1, 0, -.5, 1, 0]), 3)); rg.setIndex([0, 1, 2, 0, 2, 3]); const rs = new Float32Array(drops * 4); for (let i = 0; i < drops * 4; i++) rs[i] = Math.random(); rg.setAttribute("drop", new T.InstancedBufferAttribute(rs, 4)); rg.instanceCount = drops;
    const ru = { t: { value: 0 }, a: { value: 1 }, k: { value: .3 } }, rain = new T.Mesh(rg, new T.ShaderMaterial({ uniforms: ru, transparent: true, depthTest: false, depthWrite: false, vertexShader: "attribute vec4 drop; uniform float t, a; varying float o; void main() { float l = .05 + drop.z * .09, y = 1.15 - 2.4 * fract(drop.y + t * (1.1 + drop.w * .7)), x = drop.x * 2.8 - 1.4 - y * .16; gl_Position = vec4(x + (position.x * .0016 - position.y * l * .24) / 1., y + position.y * l, 0., 1.); o = .25 + .75 * drop.z; }", fragmentShader: "uniform float k; varying float o; void main() { gl_FragColor = vec4(.5, .62, .7, k * o); }" })); rain.frustumCulled = false; rain.renderOrder = 9; scene.add(rain);
    return { quad, puff, smoke, spark, flame, dust, splash, shot, ruin, step, done, rain(t, k) { ru.t.value = t; ru.k.value = k; rain.visible = k > .01; }, clear() { ps.length = shots.length = bits.length = 0; } };
  }
  window.TideFx = { create, J };
})();
