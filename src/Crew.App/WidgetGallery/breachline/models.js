// Breachline's models: every texture, weapon, soldier and prop is generated here in code, nothing is a file.
// window.BreachModels, loaded by index.html after vendor/three.js.
(function (T) {
const { RoundedBoxGeometry } = T
let seed = 7; const rnd = () => (seed = (seed * 16807) % 2147483647) / 2147483647
// ---------- textures: tiling noise -> colour, normal and roughness maps
const N = 1024
function noise(oct, base) {
  const out = new Float32Array(N * N); let amp = 1, tot = 0
  for (let o = 0, f = base; o < oct; o++, f *= 2, amp *= .5) {
    const g = new Float32Array(f * f).map(rnd); tot += amp
    for (let y = 0; y < N; y++) { const v = y / N * f, j = v | 0, b = v - j, sb = b * b * (3 - 2 * b), j1 = (j + 1) % f
      for (let x = 0; x < N; x++) { const u = x / N * f, i = u | 0, a = u - i, sa = a * a * (3 - 2 * a), i1 = (i + 1) % f
        const p = g[j * f + i] + (g[j * f + i1] - g[j * f + i]) * sa, q = g[j1 * f + i] + (g[j1 * f + i1] - g[j1 * f + i]) * sa
        out[y * N + x] += (p + (q - p) * sb) * amp } } }
  return out.map(v => v / tot)
}
const big = noise(5, 4), mid = noise(5, 16), fine = noise(3, 128), streak = (() => { const a = noise(4, 32), o = new Float32Array(N * N); for (let x = 0; x < N; x++) { let s = 0; for (let y = 0; y < N; y++) { s = s * .985 + a[y * N + x] * .015; o[y * N + x] = s } } return o })()
const canvas = d => { const c = document.createElement('canvas'); c.width = c.height = N; c.getContext('2d').putImageData(new ImageData(d, N, N), 0, 0); const t = new T.CanvasTexture(c); t.wrapS = t.wrapT = T.RepeatWrapping; t.anisotropy = 16; return t }
function surface(fn, strength, extra = {}) { // fn(x,y,i) -> [r,g,b,height,rough]
  const C = new Uint8ClampedArray(N * N * 4), H = new Float32Array(N * N), R = new Uint8ClampedArray(N * N * 4), M = new Uint8ClampedArray(N * N * 4)
  for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) { const i = y * N + x, k = i * 4, [r, g, b, h, q] = fn(x, y, i); C[k] = r; C[k + 1] = g; C[k + 2] = b; H[i] = h; R[k] = R[k + 1] = R[k + 2] = q * 255; C[k + 3] = R[k + 3] = M[k + 3] = 255 }
  for (let y = 0; y < N; y++) for (let x = 0; x < N; x++) { const k = (y * N + x) * 4, dx = (H[y * N + (x + 1) % N] - H[y * N + (x + N - 1) % N]) * strength, dy = (H[((y + 1) % N) * N + x] - H[((y + N - 1) % N) * N + x]) * strength, l = Math.hypot(dx, dy, 1); M[k] = (-dx / l * .5 + .5) * 255; M[k + 1] = (dy / l * .5 + .5) * 255; M[k + 2] = (1 / l * .5 + .5) * 255 }
  const map = canvas(C); map.colorSpace = T.SRGBColorSpace
  return new T.MeshStandardMaterial({ map, normalMap: canvas(M), roughnessMap: canvas(R), roughness: 1, ...extra })
}
const mixc = (a, b, t) => a.map((v, i) => v + (b[i] - v) * t), sat = v => Math.max(0, Math.min(1, v))
const seam = (v, n, w) => { const d = v % n; return Math.min(d, n - d) < w ? 1 : 0 }
const concrete = (tone, panel) => surface((x, y, i) => {
  const s = panel ? Math.max(seam(x, 512, 3), seam(y, 512, 3)) : 0, hx = (x % 256) - 128, hy = (y % 256) - 128, hole = panel && Math.hypot(hx, hy) < 7 ? 1 : 0, pit = fine[i] > .74 ? 1 : 0, st = sat((streak[i] - .5) * 7) * (panel ? .55 : 0), wet = sat((big[i] - .53) * 6)
  let c = mixc(tone, tone.map(v => v * .62), sat((big[i] - .35) * 1.5) * .6 + st * .6); c = c.map(v => v * (.86 + mid[i] * .28) * (1 - .5 * s) * (1 - .55 * hole) * (1 - .16 * pit)); return [...c, mid[i] * .5 + fine[i] * .25 - s * .8 - hole - pit * .25, sat(.93 - wet * (panel ? .08 : .42))]
}, panel ? 3 : 2.4)
const stone = (tone, cut) => surface((x, y, i) => { const v = Math.pow(1 - Math.abs(Math.sin((x * .6 + y * .9) / 163 + big[i] * 16)), 7) * .55 + Math.pow(1 - Math.abs(Math.sin((x - y * .4) / 97 + mid[i] * 11)), 12) * .3, s = cut ? Math.max(seam(y, 256, 2), seam(x + ((y >> 8) % 2) * 256, 512, 2)) : 0, k = (.93 + mid[i] * .12) * (1 - .4 * s); return [tone[0] * k - v * 92, tone[1] * k - v * 88, tone[2] * k - v * 78, fine[i] * .12 - s, sat(.38 + mid[i] * .3)] }, 1.4)
const paint = (col, wear = .6, ribs = 0, streaks = .52) => surface((x, y, i) => {
  const chip = sat((mid[i] * .6 + big[i] * .4 - wear) * 26), rust = sat((streak[i] - streaks) * 9) * .5, rb = ribs ? Math.sin(x / N * Math.PI * 2 * ribs) : 0
  let c = mixc(col.map(v => v * (.84 + big[i] * .32)), [92, 54, 34], Math.max(chip * .95, rust)); c = c.map(v => v * (.92 + fine[i] * .16)); return [...c, rb * 3 - chip * .5 + fine[i] * .12, .46 + chip * .45 + mid[i] * .15]
}, 2, { metalness: .25 })
const cloth = col => surface((x, y, i) => { const w = ((x >> 2) + (y >> 2)) % 2, blot = big[i] > .53 ? .74 : mid[i] > .56 ? 1.16 : 1; return [...col.map(v => v * blot * (.88 + fine[i] * .24)), w * .35 + fine[i] * .5 + big[i] * 3, .95] }, 1.6)
const metal = (col, rough, m = .85) => surface((x, y, i) => { const e = sat((mid[i] - .6) * 9); return [...col.map(v => v * (.9 + fine[i] * .2) + e * 26), fine[i] * .22, sat(rough + (mid[i] - .5) * .35)] }, .8, { metalness: m })
const glow = (c, i) => new T.MeshStandardMaterial({ color: '#000', emissive: c, emissiveIntensity: i })
const tool = (col, rough, m) => surface((x, y, i) => [...col.map(v => v * (.93 + fine[i] * .14)), fine[i] * .3, sat(rough + (mid[i] - .5) * .2)], .7, { metalness: m })
const make = {
  floor: () => concrete([150, 145, 136], false), wall: () => concrete([172, 165, 152], true), dam: () => concrete([148, 147, 143], true), yellow: () => paint([196, 146, 42]), orange: () => paint([176, 88, 38], .57, 14), blue: () => paint([66, 96, 108], .58, 14), pipe: () => paint([78, 110, 112], .6), steel: () => metal([104, 108, 112], .5), dark: () => metal([42, 45, 49], .5), gun: () => tool([44, 46, 50], .4, .6), poly: () => tool([74, 82, 70], .7, 0), black: () => tool([27, 28, 30], .62, .1),
  teal: () => cloth([44, 92, 88]), rose: () => cloth([128, 52, 66]), trouser: () => cloth([66, 68, 66]), vest: () => cloth([52, 54, 50]), glove: () => cloth([46, 48, 50]), skin: () => new T.MeshStandardMaterial({ color: '#b98768', roughness: .6 }), lamp: () => new T.MeshStandardMaterial({ color: '#000', emissive: '#ffc67a', emissiveIntensity: 3.2 }), glass: () => new T.MeshStandardMaterial({ color: '#1c2a30', roughness: .06, metalness: .9 }), lens: () => new T.MeshStandardMaterial({ color: '#223036', roughness: .03, metalness: 1 }), dot: () => new T.MeshBasicMaterial({ color: '#ff8a4c' }),
  marble: () => stone([236, 233, 226], false), marblewall: () => stone([226, 221, 210], true), dust: () => concrete([176, 164, 142], false), brick: () => surface((x, y, i) => { const row = y >> 5, bx = (x + (row % 2) * 64) % 128, m = y % 32 < 3 || bx < 3 ? 1 : 0, t = ((row * 37 + ((x + (row % 2) * 64) >> 7) * 91) % 17) / 17, c = m ? [138, 130, 120] : [120 + t * 34, 66 + t * 18, 52 + t * 12]; return [...c.map(v => v * (.8 + mid[i] * .4)), m ? -.6 : fine[i] * .4, .92]; }, 2.4),
  tile: () => surface((x, y, i) => { const s = Math.max(seam(x, 128, 2), seam(y, 128, 2)), t = (((x >> 7) * 53 + (y >> 7) * 97) % 11) / 11, c = [152 + t * 16, 158 + t * 14, 146 + t * 14]; return [...c.map(v => v * (.88 + mid[i] * .2) * (1 - .45 * s)), -s + fine[i] * .1, sat(.42 + big[i] * .4)]; }, 1.6),
  hedge: () => surface((x, y, i) => { const l = fine[i] * .7 + mid[i] * .5; return [38 + l * 46, 70 + l * 66, 30 + l * 32, l * 5, .95]; }, 2.6), leaf: () => { const m = surface((x, y, i) => { const v = Math.abs((x % 256) - 128) < 3 ? 1.35 : 1, l = .7 + mid[i] * .5; return [48 * l * v, 98 * l * v, 44 * l * v, v, .6]; }, 1); m.side = T.DoubleSide; return m; },
  wood: () => surface((x, y, i) => { const s = seam(y, 128, 3), g = Math.sin((y + mid[i] * 60 + big[i] * 90) * .35) * .5 + .5, t = ((y >> 7) * 43 % 7) / 7, k = (.72 + g * .2 + t * .16) * (1 - .6 * s); return [142 * k, 104 * k, 68 * k, g * .5 - s * 2, .72]; }, 1.6), snow: () => surface((x, y, i) => { const v = .86 + big[i] * .16 + fine[i] * .05; return [222 * v, 230 * v, 242 * v, big[i] * 4 + fine[i] * .8, .88]; }, 1.4), slush: () => concrete([126, 132, 142], false), night: () => concrete([112, 116, 124], true),
  skinless: () => cloth([150, 132, 92]), red: () => paint([150, 44, 40], .62), cream: () => paint([206, 190, 156], .8, 0, .72), green: () => paint([56, 94, 70], .6), plum: () => paint([96, 52, 78], .8, 0, .72), rail: () => metal([150, 154, 158], .3), ballast: () => surface((x, y, i) => { const v = .4 + fine[i] * .75; return [96 * v + 20, 94 * v + 20, 94 * v + 22, fine[i] * 5, .95]; }, 2.6), coal: () => surface((x, y, i) => { const v = fine[i]; return [18 + v * 30, 19 + v * 30, 22 + v * 32, v * 6, .5]; }, 2.6),
  bulbA: () => glow('#ffd27a', 3), bulbB: () => glow('#ff7d9c', 2.6), bulbC: () => glow('#7de0ff', 2.4), signal: () => glow('#5dffa0', 3), warm: () => glow('#ffcf8a', 2.2), cool: () => glow('#cfe6ff', 2.4), letter: () => new T.MeshStandardMaterial({ color: '#e7c44f', roughness: .8 }),
}
const MAT = new Proxy({}, { get: (o, k) => o[k] || (o[k] = make[k]()) })
const add = (p, g, m, x = 0, y = 0, z = 0) => { const o = new T.Mesh(g, m); o.position.set(x, y, z); o.castShadow = o.receiveShadow = true; p.add(o); return o }
function uvbox(w, h, d, s = 4, r = 0) { // texture size stays the same on every object
  const g = r ? new RoundedBoxGeometry(w, h, d, 3, r) : new T.BoxGeometry(w, h, d), p = g.attributes.position, n = g.attributes.normal, u = g.attributes.uv
  for (let i = 0; i < p.count; i++) { const a = Math.abs(n.getX(i)), b = Math.abs(n.getY(i)), c = Math.abs(n.getZ(i)); a > b && a > c ? u.setXY(i, p.getZ(i) / s, p.getY(i) / s) : b > c ? u.setXY(i, p.getX(i) / s, p.getZ(i) / s) : u.setXY(i, p.getX(i) / s, p.getY(i) / s) } return g }
const V = (x, y, z) => new T.Vector3(x, y, z)
const block = (p, m, x, y, z, w, h, d, s = 4, r = 0) => add(p, uvbox(w, h, d, s, r), m, x + w / 2, y + h / 2, z + d / 2)
function limb(p, a, b, r1, r2, m) { const d = b.clone().sub(a), o = add(p, new T.CylinderGeometry(r2, r1, d.length(), 24, 1), m); o.position.copy(a).addScaledVector(d, .5); o.quaternion.setFromUnitVectors(V(0, 1, 0), d.normalize()); for (const [q, r] of [[a, r1], [b, r2]]) add(p, new T.SphereGeometry(r, 24, 16), m, q.x, q.y, q.z); return o }
const tube = (p, m, x1, x2, y, r, z = 0, seg = 32) => { const o = add(p, new T.CylinderGeometry(r, r, x2 - x1, seg), m, (x1 + x2) / 2, y, z); o.rotation.z = Math.PI / 2; return o }
function plate(p, pts, t, m, z = 0, bevel = .004) { const s = new T.Shape(pts.map(q => new T.Vector2(...q))), g = new T.ExtrudeGeometry(s, { depth: t - 2 * bevel, bevelEnabled: true, bevelSize: bevel, bevelThickness: bevel, bevelSegments: 3 }), u = g.attributes.uv; for (let i = 0; i < u.count; i++) u.setXY(i, u.getX(i) * 3, u.getY(i) * 3); g.translate(0, 0, z - t / 2 + bevel); return add(p, g, m) }
// ---------- weapons, in metres, muzzle along +x. Invented designs.
function weapon(kind) {
  const g = new T.Group(), { gun, poly, black, steel } = MAT, rail = (a, b, y) => { for (let x = a; x < b; x += .012) block(g, black, x, y, -.0105, .007, .006, .021, .3, .001) }
  const grip = (x, y, m = black) => plate(g, [[x, y], [x + .046, y], [x + .026, y - .105], [x - .026, y - .1]], .03, m, 0, .006)
  const guard = x => { const c = new T.CatmullRomCurve3([V(x, -.03, 0), V(x + .012, -.058, 0), V(x + .05, -.058, 0), V(x + .062, -.028, 0)]); add(g, new T.TubeGeometry(c, 24, .0035, 8), black); block(g, steel, x + .026, -.052, -.003, .005, .024, .006, .3, .002) }
  const screws = l => { for (const [x, y] of l) for (const z of [-1, 1]) { const o = add(g, new T.CylinderGeometry(.0042, .0042, .046, 12), steel, x, y, 0); o.rotation.x = Math.PI / 2 } }
  if (kind === 'pistol' || kind === 'heavy') {
    const L = kind === 'heavy' ? .235 : .18, h = kind === 'heavy' ? .04 : .032
    plate(g, [[-.03, 0], [L, 0], [L, h * .8], [L - .012, h], [-.022, h], [-.034, h * .6]], .028, gun); plate(g, [[-.03, -.026], [L - .03, -.022], [L - .018, 0], [-.03, 0]], .025, poly); tube(g, steel, L - .01, L + (kind === 'heavy' ? .03 : .006), h * .55, .0072)
    grip(-.022, -.018, kind === 'heavy' ? poly : black); guard(.03); for (let i = 0; i < 6; i++) block(g, black, -.018 + i * .008, .006, -.0148, .003, h * .7, .0296, .3); block(g, black, L - .014, h, -.002, .008, .006, .004, .3); block(g, black, -.022, h, -.008, .008, .006, .016, .3)
  } else if (kind === 'shot') {
    plate(g, [[-.1, -.026], [.11, -.026], [.13, -.01], [.13, .03], [-.07, .034], [-.1, .016]], .04, gun); tube(g, gun, .12, .56, .018, .0115); tube(g, gun, .12, .5, -.01, .0125); const f = tube(g, poly, .2, .36, -.01, .024); f.scale.z = 1.15; for (let i = 0; i < 9; i++) tube(g, black, .212 + i * .016, .217 + i * .016, -.01, .0255)
    plate(g, [[-.095, .014], [-.095, -.022], [-.15, -.052], [-.37, -.092], [-.385, .0], [-.2, .008]], .036, poly, 0, .01); guard(-.05); block(g, black, .0, .008, -.021, .06, .016, .042, .3, .002); tube(g, steel, .45, .465, .004, .03); block(g, steel, .545, .029, -.002, .006, .01, .004, .3); screws([[-.06, -.01], [.09, -.016]])
  } else {
    const smg = kind === 'smg', long = kind === 'long', B = smg ? .27 : long ? .64 : .47, F = smg ? .2 : long ? .34 : .33
    plate(g, [[-.11, -.004], [.12, -.004], [.135, .008], [.135, .04], [.12, .05], [-.09, .05], [-.11, .036]], .044, gun)                       // upper
    plate(g, [[-.1, -.034], [.02, -.036], [.036, -.05], [.108, -.05], [.12, -.006], [-.105, -.006]], .038, poly)                                  // lower
    plate(g, [[.13, -.022], [F - .02, -.018], [F, -.002], [F, .038], [F - .012, .046], [.13, .046]], .05, poly, 0, .009)                         // handguard
    for (let i = 0; .16 + i * .036 < F - .03; i++) for (const z of [-.0252, .0252]) { const o = add(g, new T.CapsuleGeometry(.0052, .014, 4, 12), black, .16 + i * .036, .018, z); o.rotation.z = Math.PI / 2; o.scale.z = .25 }
    rail(-.09, .12, .051); rail(.14, F - .02, .047); tube(g, gun, F - .02, B, .018, long ? .0105 : .0088); tube(g, black, B - .01, B + (smg ? .07 : .055), .018, smg ? .017 : .0125); for (let i = 0; i < 3; i++) block(g, steel, B + .006 + i * .013, .012, -.0129, .005, .012, .0258, .3)
    grip(-.07, -.03); guard(-.02); screws([[-.085, -.02], [.106, -.018], [.0, .012]]); block(g, black, .0, .014, -.0232, .072, .02, .0464, .3, .002); block(g, steel, .006, .018, .0226, .05, .012, .002, .3)
    const bolt = tube(g, steel, .05, .058, .034, .005, 0); bolt.rotation.set(Math.PI / 2, 0, 0); bolt.scale.y = 8
    const mag = smg ? [[.05, -.045], [.088, -.045], [.094, -.2], [.058, -.2]] : long ? [[.044, -.045], [.104, -.045], [.106, -.1], [.048, -.1]] : [[.042, -.045], [.1, -.045], [.112, -.12], [.134, -.185], [.08, -.198], [.054, -.13]]; plate(g, mag, .026, black, 0, .005)
    if (smg) { for (const z of [-.014, .014]) tube(g, steel, -.27, -.1, .02, .005, z); plate(g, [[-.285, .034], [-.268, .034], [-.268, -.075], [-.285, -.08]], .036, black) } else { tube(g, gun, -.17, -.1, .016, .014); plate(g, long ? [[-.13, .04], [-.35, .042], [-.36, -.1], [-.33, -.1], [-.25, -.03], [-.13, -.012]] : [[-.13, .034], [-.3, .036], [-.31, -.094], [-.28, -.094], [-.22, -.018], [-.13, -.004]], .036, poly, 0, .008) }
    if (long) { tube(g, black, -.07, .12, .094, .015); tube(g, black, .1, .17, .094, .025); tube(g, black, -.11, -.06, .094, .02); tube(g, MAT.lens, .168, .1712, .094, .022); for (const x of [-.03, .07]) block(g, black, x, .052, -.012, .02, .035, .024, .3, .002); const k = tube(g, black, .02, .04, .118, .009); k.rotation.z = 0 }
    else { const ring = add(g, new T.TorusGeometry(.021, .0042, 14, 40), black, .035, .088, 0); ring.rotation.y = Math.PI / 2; const o2 = ring.clone(); o2.position.x = -.005; g.add(o2); const sh = add(g, new T.CylinderGeometry(.0245, .0245, .046, 40, 1, true), black, .015, .088, 0); sh.rotation.z = Math.PI / 2; sh.material = MAT.black.clone(); sh.material.side = T.DoubleSide; block(g, black, -.012, .054, -.014, .056, .014, .028, .3, .003); const d = add(g, new T.SphereGeometry(.0011, 12, 8), MAT.dot, .03, .088, 0); d.castShadow = false }
  } return g
}
function gear(kind) {
  const g = new T.Group()
  if (kind === 'vest') { const s = add(g, new T.SphereGeometry(.2, 48, 32), MAT.vest, 0, 0, 0); s.scale.set(1, 1.15, .55); block(g, MAT.vest, -.14, -.17, .06, .28, .3, .07, .5, .025); for (let i = 0; i < 3; i++) block(g, MAT.black, -.125 + i * .087, -.15, .12, .076, .12, .04, .4, .012); for (let i = 0; i < 3; i++) block(g, MAT.black, -.13, .0 + i * .035, .128, .26, .014, .008, .4, .003); for (const x of [-.12, .06]) block(g, MAT.vest, x, .1, -.05, .06, .16, .13, .4, .025); return g }
  const m = { smoke: MAT.pipe, flash: MAT.steel, burn: MAT.orange }[kind]; add(g, new T.CylinderGeometry(.03, .03, .1, 40), m); for (const y of [-.05, .05]) add(g, new T.TorusGeometry(.028, .004, 12, 40), MAT.dark, 0, y, 0).rotation.x = Math.PI / 2; add(g, new T.CylinderGeometry(.013, .022, .024, 24), MAT.dark, 0, .064, 0); block(g, MAT.steel, -.011, .072, -.009, .034, .014, .018, .3, .003); plate(g, [[.02, .084], [.034, .078], [.043, -.02], [.037, -.022], [.028, .07], [.02, .074]], .014, MAT.steel, 0, .002); add(g, new T.TorusGeometry(.012, .0016, 8, 28), MAT.steel, -.024, .076, 0); add(g, new T.CylinderGeometry(.0306, .0306, .012, 40), kind === 'flash' ? MAT.dark : MAT.yellow, 0, .018, 0); return g
}
function soldier(p, x, z, turn, cl, crouch = 0) {
  const g = new T.Group(); g.position.set(x, 0, z); g.rotation.y = turn; p.add(g); const c = MAT[cl], { trouser: t, vest: v, black: b, skin, glove } = MAT, dy = -crouch   // faces +z
  for (const [s, fz] of [[-1, .17], [1, -.2]]) { const hip = V(s * .105, .94 + dy, 0), knee = V(s * .15, .5 + dy * .55, fz * .7 + .07 + crouch * .5), an = V(s * .16, .1, fz); limb(g, hip, knee, .098, .068, t); limb(g, knee, an, .066, .048, t); const k = add(g, new T.SphereGeometry(.07, 24, 16), b, knee.x, knee.y, knee.z + .03); k.scale.set(.9, 1.1, .65); block(g, b, s * .16 - .052, 0, fz - .09, .104, .11, .27, .5, .04) }
  const u = new T.Group(); u.position.set(0, .94 + dy, 0); u.rotation.x = .14; g.add(u)
  const body = add(u, new T.LatheGeometry([[0, -.08], [.15, -.07], [.165, .02], [.155, .14], [.18, .3], [.19, .4], [.15, .5], [.07, .55], [0, .56]].map(q => new T.Vector2(...q)), 40), c); body.scale.z = .68
  block(u, v, -.165, .1, .075, .33, .35, .07, .5, .025); block(u, v, -.165, .08, -.17, .33, .38, .075, .5, .025); for (const s of [-1, 1]) { block(u, v, s * .11 - .03, .4, -.12, .06, .1, .24, .5, .025); block(u, v, s * .165 - .02, .14, -.12, .04, .17, .24, .5, .015) }
  for (let i = 0; i < 3; i++) block(u, b, -.15 + i * .102, .11, .135, .092, .15, .045, .5, .012); add(u, new T.TorusGeometry(.158, .022, 12, 40), b, 0, .0, 0).rotation.x = Math.PI / 2; block(u, v, -.13, .1, -.27, .26, .32, .12, .5, .04)
  limb(u, V(0, .5, 0), V(0, .62, .03), .058, .055, skin); const hd = add(u, new T.SphereGeometry(.098, 32, 24), skin, 0, .7, .04); hd.scale.set(.86, 1.14, 1); const mask = add(u, new T.SphereGeometry(.1, 32, 20, 0, 7, 1.62, 1.2), c, 0, .7, .042); mask.scale.set(.9, 1.18, 1.04)
  const he = add(u, new T.SphereGeometry(.132, 40, 24, 0, 7, 0, 1.72), v, 0, .735, .02); he.scale.set(.96, .98, 1.12); add(u, new T.TorusGeometry(.129, .007, 8, 40), b, 0, .715, .02).rotation.x = Math.PI / 2; for (const s of [-1, 1]) block(u, b, s * .122 - .022, .655, -.025, .044, .09, .075, .5, .016); block(u, MAT.glass, -.078, .69, .105, .156, .048, .045, .5, .02); block(u, b, -.02, .79, .12, .04, .035, .035, .5, .008)
  const w = weapon('rifle'); w.position.set(-.06, .43, .28); w.rotation.y = -Math.PI / 2; u.add(w)
  const R = [V(-.2, .43, 0), V(-.29, .22, .1), V(-.075, .36, .22)], L = [V(.2, .43, 0), V(.21, .22, .24), V(-.045, .4, .5)]; for (const q of [R, L]) { limb(u, q[0], q[1], .07, .054, c); limb(u, q[1], q[2], .053, .038, c); const h = add(u, new T.SphereGeometry(.046, 20, 16), glove, q[2].x, q[2].y, q[2].z); h.scale.set(.9, 1, 1.25) } return g
}
function hand(p, m, o, dir) { // gloved hand wrapped round something running along x
  const g = new T.Group(); g.position.copy(o); p.add(g); const pm = add(g, new RoundedBoxGeometry(.085, .035, .07, 4, .016), m); pm.position.set(0, -.032, dir * .012)
  for (let i = 0; i < 4; i++) { const x = -.032 + i * .0215; limb(g, V(x, -.034, -dir * .02), V(x, -.012, -dir * .04), .0112, .0106, m); limb(g, V(x, -.012, -dir * .04), V(x, .016, -dir * .034), .0106, .0092, m); block(g, MAT.black, x - .008, -.03, -dir * .042 - .006, .016, .018, .012, .3, .004) } limb(g, V(-.034, -.022, dir * .034), V(-.004, .014, dir * .036), .0135, .0105, m); return g
}

// ---------- joining: one mesh per material, so a whole map is a few draws
function join(group, opt = {}) {
  group.updateMatrixWorld(true); const inv = group.matrixWorld.clone().invert(), by = new Map(), out = new T.Group(), seen = new Set()
  group.traverse(o => { if (!o.isMesh || o.userData.keep) return; let g = o.geometry.clone(); seen.add(o.geometry); if (g.index) { const n = g.toNonIndexed(); g.dispose(); g = n } for (const k in g.attributes) if (!['position', 'normal', 'uv'].includes(k)) g.deleteAttribute(k); const m = inv.clone().multiply(o.matrixWorld); g.applyMatrix4(m); if (m.determinant() < 0) { const p = g.attributes.position; for (const a of Object.values(g.attributes)) for (let i = 0; i < p.count; i += 3) for (let c = 0; c < a.itemSize; c++) { const t = a.array[(i + 1) * a.itemSize + c]; a.array[(i + 1) * a.itemSize + c] = a.array[(i + 2) * a.itemSize + c]; a.array[(i + 2) * a.itemSize + c] = t } } g.morphAttributes = {}; const l = by.get(o.material) || []; l.push(g); by.set(o.material, l) })
  for (const [m, l] of by) { const g = l.length > 1 ? T.mergeGeometries(l) : l[0]; if (l.length > 1) l.forEach(x => x.dispose()); const o = new T.Mesh(g, m); o.castShadow = opt.cast !== false; o.receiveShadow = true; out.add(o) } seen.forEach(g => g.dispose()); return out
}
const kinds = {}; const gunOf = kind => { const k = kinds[kind] || (kinds[kind] = join(weapon(kind))); return k.clone() }
const gears = {}; const gearOf = kind => { const k = gears[kind] || (gears[kind] = join(gear(kind))); return k.clone() }
// a soldier in joints: hips, two thighs with shins, and a body that leans with the aim. Faces -z, as yaw 0 does.
const parts = {}
function figure(cl) {
  if (!parts[cl]) {
    const src = new T.Group(), old = MAT[cl]; soldier(src, 0, 0, 0, cl); const s = src.children[0], torso = s.children.find(o => o.isGroup), held = torso.children.find(o => o.isGroup); torso.remove(held); torso.rotation.set(0, 0, 0); torso.position.set(0, 0, 0)
    const leg = side => { const c = old && MAT.trouser, b = MAT.black, th = new T.Group(), sh = new T.Group(); limb(th, V(0, 0, 0), V(0, -.43, 0), .1, .07, c); const k = add(th, new T.SphereGeometry(.072, 20, 14), b, 0, -.43, .03); k.scale.set(.9, 1.1, .65); block(th, b, side * .07 - .02, -.24, -.06, .05, .15, .12, .5, .012); limb(sh, V(0, 0, 0), V(0, -.4, 0), .066, .048, c); block(sh, b, -.052, -.5, -.09, .104, .13, .27, .5, .04); return [join(th), join(sh)] }
    parts[cl] = { torso: join(torso), legs: [leg(-1), leg(1)] }
  }
  const P = parts[cl], root = new T.Group(), turn = new T.Group(), torso = new T.Group(), gunAt = new T.Group(), legs = []; turn.rotation.y = Math.PI; root.add(turn); torso.add(P.torso.clone()); torso.position.y = .94; torso.rotation.x = .1; gunAt.position.set(-.06, .43, .28); gunAt.rotation.y = -Math.PI / 2; torso.add(gunAt); turn.add(torso)
  P.legs.forEach(([a, b], i) => { const hip = new T.Group(), knee = new T.Group(); hip.position.set((i ? 1 : -1) * .115, .94, 0); hip.add(a.clone()); knee.position.y = -.43; knee.add(b.clone()); hip.add(knee); turn.add(hip); legs.push({ hip, knee }) })
  return { root, turn, torso, gunAt, legs, phase: Math.random() * 6, kind: '' }
}
function pose(f, s) { // s: { speed, along, low, pitch, dead, kind, dt, held }
  f.phase += s.speed * s.dt * 2.6; const sw = Math.min(1, s.speed / 4.6), low = s.low, d = s.dead; if (f.kind !== s.kind) { f.kind = s.kind; f.gunAt.clear(); if (s.kind) f.gunAt.add(gunOf(s.kind)) }
  f.legs.forEach((l, i) => { const a = Math.sin(f.phase + i * Math.PI) * sw * (s.along < -.3 ? -1 : 1); l.hip.rotation.x = -a * .62 - low * (i ? 1.45 : .55) + (sw < .1 && !low ? (i ? .16 : -.2) : 0); l.knee.rotation.x = Math.max(0, .12 + Math.cos(f.phase + i * Math.PI) * sw * .75) + low * (i ? 1.75 : 1.65) })
  const y = .94 - low * .42 - Math.abs(Math.sin(f.phase)) * sw * .035; f.torso.position.y = y; f.legs.forEach(l => { l.hip.position.y = y }); f.torso.rotation.x = .1 + low * .16 - s.pitch * .75; f.torso.rotation.y = s.held ? 0 : 0
  f.turn.rotation.x = -d * Math.PI / 2 * .97; f.turn.position.y = d * .16; if (d) f.torso.rotation.x = .1 * (1 - d) - d * .15
}
/** What you see of yourself: the weapon and two gloved hands. */
const firsts = {}; const firstPerson = (kind, cl) => firsts[kind + cl] || (firsts[kind + cl] = firstPersonOf(kind, cl))
function firstPersonOf(kind, cl) {
  const o = new T.Group(), w = new T.Group(); w.rotation.y = Math.PI / 2; o.add(w); w.add(gunOf(kind)); const small = kind === 'pistol' || kind === 'heavy', a = new T.Group()
  if (small) { const h = hand(a, MAT.glove, V(-.018, -.055, .004), -1); h.rotation.z = 1.35; const q = hand(a, MAT.glove, V(-.012, -.075, -.012), 1); q.rotation.z = 1.2; limb(a, V(-.045, -.085, .02), V(-.36, -.2, .1), .036, .056, MAT[cl]); limb(a, V(-.04, -.1, -.03), V(-.34, -.24, -.16), .036, .056, MAT[cl]) }
  else { const fx = { smg: .165, shot: .28, rifle: .225, long: .24 }[kind], fy = kind === 'shot' ? -.02 : 0; hand(a, MAT.glove, V(fx, fy, 0), 1); const h = hand(a, MAT.glove, V(kind === 'shot' ? -.12 : -.05, -.07, 0), -1); h.rotation.z = 1.25; limb(a, V(fx - .035, fy - .05, -.03), V(-.14, -.2, -.22), .036, .056, MAT[cl]); limb(a, V(-.085, -.085, .012), V(-.36, -.23, .1), .038, .056, MAT[cl]) }
  w.add(join(a)); o.traverse(m => { m.castShadow = false }); return o
}
self.BreachModels = { MAT, add, block, limb, tube, plate, uvbox, V, join, gunOf, gearOf, figure, pose, firstPerson, rnd }
})(self.THREE)
