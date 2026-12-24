// Tidekeep's islands as pictures: the ground, the cliffs, the sandbars and the sea, all from the same tiles the match
// uses (maps.js). One tile is one unit. window.TideWorld.
(function () {
  const Maps = window.TideMaps, { N, SEA, LAND, SAND, ROCK } = Maps, FLOOR = -1.7, FINE = 4;
  const cl = (v, a = 0, b = 1) => Math.min(b, Math.max(a, v)), sm = (a, b, v) => { v = cl((v - a) / (b - a)); return v * v * (3 - 2 * v); }, mix = (a, b, t) => a + (b - a) * t;
  const noise = (x, y) => Maps.noise(x, y, 77), fbm = (x, y) => noise(x, y) * .5 + noise(x * 2.1 + 9, y * 2.1) * .27 + noise(x * 4.3, y * 4.3 + 5) * .15 + noise(x * 9, y * 9) * .08;

  /** The shape of a map: height(x, z) of the drawn ground, flat(x, z) of the level ground buildings stand on. */
  function shape(id) {
    const m = Maps.build(id), at = (x, y) => x < 0 || y < 0 || x >= N || y >= N ? SEA : m.land[y * N + x];
    const blur = f => { let a = new Float32Array(N * N); for (let i = 0; i < N * N; i++) a[i] = f(m.land[i]) ? 1 : 0; for (let k = 0; k < 2; k++) { const b = new Float32Array(N * N); for (let y = 1; y < N - 1; y++) for (let x = 1; x < N - 1; x++) { let s = 0; for (let j = -1; j < 2; j++) for (let i = -1; i < 2; i++) s += a[(y + j) * N + x + i]; b[y * N + x] = s / 9; } a = b; } return a; };
    const L = blur(t => t === LAND || t === ROCK), S = blur(t => t === SAND), K = blur(t => t === ROCK), D = new Float32Array(N * N).fill(99);
    for (let i = 0; i < N * N; i++) if (m.land[i] === SAND) D[i] = 0;   // how far the sandbar is: the ground comes down to it
    for (let y = 1; y < N - 1; y++) for (let x = 1; x < N - 1; x++) { const i = y * N + x; D[i] = Math.min(D[i], D[i - 1] + 1, D[i - N] + 1, D[i - N - 1] + 1.41, D[i - N + 1] + 1.41); }
    for (let y = N - 2; y > 0; y--) for (let x = N - 2; x > 0; x--) { const i = y * N + x; D[i] = Math.min(D[i], D[i + 1] + 1, D[i + N] + 1, D[i + N + 1] + 1.41, D[i + N - 1] + 1.41); }
    const get = (a, x, z, out) => { x -= .5; z -= .5; const i = Math.floor(x), j = Math.floor(z); if (i < 0 || j < 0 || i >= N - 1 || j >= N - 1) return out; const u = x - i, v = z - j, k = j * N + i; return (a[k] * (1 - u) + a[k + 1] * u) * (1 - v) + (a[k + N] * (1 - u) + a[k + N + 1] * u) * v; };
    function flat(x, z) { let h = mix(.46, 3, sm(.4, 7, get(D, x, z, 99))); for (const [a, b] of m.at) { const d = Math.hypot(x - a - .5, z - b - .5); if (d < 7) h += .9 * (1 - sm(3.4, 6.8, d)); } return h; }
    function height(x, z) {
      const l = get(L, x, z, 0), s = get(S, x, z, 0); if (l < .02 && s < .02) return FLOOR;
      const n = fbm(x * .5 + 40, z * .5 + 7), low = mix(FLOOR, .36 + (n - .5) * .3, sm(.2, .55, s + l * sm(0, .2, s) + (n - .5) * .3)), up = sm(.3, .62, l + (n - .5) * .5), ledge = sm(.08, .4, l + (n - .5) * .3) * (.5 + n * 1.1);
      return Math.max(low, mix(FLOOR, FLOOR + 1 + ledge, sm(.05, .25, l))) * (1 - up) + (flat(x, z) + (n - .5) * .2 + get(K, x, z, 0) * Math.max(0, n - .42) * 2.2) * up;
    }
    return { m, at, flat, height, rock: (x, z) => get(K, x, z, 0), sand: (x, z) => get(S, x, z, 0), land: (x, z) => get(L, x, z, 0) };
  }

  const RGB = s => [1, 3, 5].map(i => parseInt(s.slice(i, i + 2), 16)), C = {}; for (const [k, v] of Object.entries({ rock: "#545b5d", rock2: "#2d3335", grass: "#414b2d", grass2: "#2e3825", mud: "#4e4232", mud2: "#352c22", sand: "#7d705a", wet: "#3c3a34" })) C[k] = RGB(v);
  const lerp = (a, b, t) => { a[0] += (b[0] - a[0]) * t; a[1] += (b[1] - a[1]) * t; a[2] += (b[2] - a[2]) * t; return a; };
  /** The colour of the ground: up is how level it is (1 flat). */
  function colour(w, x, y, z, up) {
    const f = fbm(x * .9, z * .9), g = fbm(x * 2.7 + 3, z * 2.7), c = lerp(C.grass.slice(), C.grass2, sm(.3, .7, f)); let mud = sm(.56, .7, f); for (const [a, b] of w.m.at) { const d = Math.hypot(x - a - .5, z - b - .5); if (d < 13) mud = Math.max(mud, sm(.4, .6, f + .16) * (1 - sm(7, 13, d))); }
    lerp(c, lerp(C.mud.slice(), C.mud2, g), mud); if (y < 1.9) lerp(c, lerp(C.sand.slice(), C.wet, sm(.35, .62, g) * .8 + (y < .16 ? .2 : 0)), 1 - sm(.7, 1.9, y));
    lerp(c, lerp(C.rock.slice(), C.rock2, g), Math.max(1 - sm(.66, .88, up), w.rock(x, z) * .85)); return c;
  }

  /** A map drawn from above, as the lobby and the small map show it. x0, z0: the corner; k: tiles to a pixel. */
  function chart(w, W, H, x0, z0, k) {
    const c = document.createElement("canvas"); c.width = W; c.height = H; const g = c.getContext("2d"), d = g.createImageData(W, H), hs = new Float32Array((W + 1) * (H + 1)); for (let j = 0; j <= H; j++) for (let i = 0; i <= W; i++) hs[j * (W + 1) + i] = w.height(x0 + i * k, z0 + j * k);
    for (let j = 0; j < H; j++) for (let i = 0; i < W; i++) {
      const q = j * (W + 1) + i, y = hs[q], x = x0 + i * k, z = z0 + j * k, gx = (hs[q + 1] - y) / k, gz = (hs[q + W + 1] - y) / k; let c;
      if (y > .06) { c = colour(w, x, y, z, 1 / Math.sqrt(1 + gx * gx + gz * gz)); const lit = cl(1.25 + (gx + gz) * .34, .35, 2.1); c = c.map(v => v * lit * 1.12); }
      else { const n = fbm(x * .5 + 9, z * .5), e = sm(FLOOR, -.2, y); c = lerp(lerp([14, 40, 50], [42, 94, 104], e), [17, 50, 62], n * .7); lerp(c, [194, 208, 207], sm(-.75, 0, y) * sm(.35, .6, fbm(x * 1.4, z * 1.4)) * .75); }
      const v = 1 - .35 * cl(Math.hypot(i / W - .5, j / H - .5) * 1.5 - .3); d.data.set([c[0] * v, c[1] * v, c[2] * v, 255], (j * W + i) * 4);
    }
    g.putImageData(d, 0, 0); return c;
  }

  /** The ground and the sea in a three.js scene. rough: the grain both share. */
  function build(id, scene, rough) {
    const w = shape(id), n = N * FINE + 1, hs = new Float32Array(n * n), T = THREE; for (let j = 0; j < n; j++) for (let i = 0; i < n; i++) hs[j * n + i] = w.height(i / FINE, j / FINE);
    const pos = new Float32Array(n * n * 3), nor = new Float32Array(n * n * 3), col = new Float32Array(n * n * 3), uv = new Float32Array(n * n * 2), idx = [], lin = new T.Color();
    for (let j = 0; j < n; j++) for (let i = 0; i < n; i++) {
      const q = j * n + i, h = hs[q], x = i / FINE, z = j / FINE, a = hs[j * n + Math.min(n - 1, i + 1)] - hs[j * n + Math.max(0, i - 1)], b = hs[Math.min(n - 1, j + 1) * n + i] - hs[Math.max(0, j - 1) * n + i], l = Math.hypot(a, 2 / FINE, b);
      pos.set([x, h, z], q * 3); nor.set([-a / l, 2 / FINE / l, -b / l], q * 3); uv.set([x * .16, z * .16], q * 2); if (h > FLOOR + .05) { const c = colour(w, x, h, z, 2 / FINE / l), k = h < .12 ? .6 : 1; lin.setRGB(c[0] / 255, c[1] / 255, c[2] / 255, T.SRGBColorSpace); col.set([lin.r * k, lin.g * k, lin.b * k], q * 3); }
      if (i < n - 1 && j < n - 1 && Math.max(h, hs[q + 1], hs[q + n], hs[q + n + 1]) > FLOOR + .1) idx.push(q, q + n, q + 1, q + 1, q + n, q + n + 1);
    }
    const g = new T.BufferGeometry(); g.setAttribute("position", new T.BufferAttribute(pos, 3)); g.setAttribute("normal", new T.BufferAttribute(nor, 3)); g.setAttribute("color", new T.BufferAttribute(col, 3)); g.setAttribute("uv", new T.BufferAttribute(uv, 2)); g.setIndex(new T.BufferAttribute(new Uint32Array(idx), 1));
    const land = new T.Mesh(g, new T.MeshStandardMaterial({ vertexColors: true, bumpMap: rough, bumpScale: 5, roughness: .8 })); land.castShadow = land.receiveShadow = true; scene.add(land);

    // the sea: waves, and foam wherever the ground is just under it, so it follows the tide
    const half = new Uint16Array(n * n); for (let i = 0; i < n * n; i++) half[i] = T.DataUtils.toHalfFloat(hs[i]); const deep = new T.DataTexture(half, n, n, T.RedFormat, T.HalfFloatType); deep.magFilter = deep.minFilter = T.LinearFilter; deep.needsUpdate = true;
    const U = { uT: { value: 0 }, uL: { value: .95 }, uH: { value: deep }, uN: { value: rough }, uS: { value: N } }, mat = new T.MeshStandardMaterial({ color: "#ffffff", roughness: .34, metalness: .08 });
    mat.onBeforeCompile = s => {
      Object.assign(s.uniforms, U); s.vertexShader = s.vertexShader.replace("#include <common>", "#include <common>\nvarying vec2 vP;").replace("#include <begin_vertex>", "#include <begin_vertex>\nvP = (modelMatrix * vec4(position, 1.)).xz;");
      s.fragmentShader = s.fragmentShader.replace("#include <common>", `#include <common>
        varying vec2 vP; uniform float uT, uL, uS; uniform sampler2D uH, uN;
        float nz(vec2 p) { return texture2D(uN, p).r; }
        float swell(vec2 p) { return nz(p * .045 + uT * vec2(.006, .004)) * 1.5 + nz(p * .11 - uT * vec2(.009, .005)) * .62 + nz(p * .29 + uT * vec2(.012, -.016)) * .1; }`)
        .replace("#include <color_fragment>", `
        float under = (vP.x < 0. || vP.y < 0. || vP.x > uS || vP.y > uS ? -1.7 : texture2D(uH, vP / uS).r) - uL;
        float n1 = nz(vP * .02 + uT * .002), n2 = nz(vP * .075 - uT * vec2(.006, .003)), n3 = nz(vP * .21 + uT * vec2(.01, .013));
        float wv = sin(vP.x * .55 + vP.y * .8 + n1 * 16. + uT * .55), steep = smoothstep(.12, .5, fwidth(under) / max(length(fwidth(vP)), 1e-4)), near = smoothstep(mix(-.3, -1.2, steep), -.04, under) + (1. - steep) * smoothstep(-1.3, -.5, under) * smoothstep(.72, 1., (.5 + .5 * sin(vP.x * .9 - vP.y * .7 + n1 * 14. + uT * .8))) * .5, lap = .5 + .5 * sin(under * 7. + uT * 1.1 + n2 * 6.);
        vec3 sea = mix(vec3(.004, .0145, .0222), vec3(.0109, .0437, .0561), smoothstep(-1.9, -.5, under) * .8 + smoothstep(.5, 1., wv) * .3);
        float foam = near * smoothstep(.4, .66, n3 * .7 + n2 * .3 + near * .24) * (.6 + .4 * lap) + smoothstep(-.16, -.02, under) * .5 + smoothstep(.9, 1., wv) * smoothstep(.52, .68, n3) * .6;
        diffuseColor.rgb = mix(sea, vec3(.397, .509, .527), clamp(foam, 0., .85));`)
        .replace("#include <normal_fragment_maps>", `
        { float e = .3, h0 = swell(vP); vec3 nn = normalize(vec3((h0 - swell(vP + vec2(e, 0.))) / e, 1.5, (h0 - swell(vP + vec2(0., e))) / e)); normal = normalize((viewMatrix * vec4(nn, 0.)).xyz); }`);
    };
    const sea = new T.Mesh(new T.PlaneGeometry(420, 420).rotateX(-Math.PI / 2).translate(N / 2, 0, N / 2), mat); sea.receiveShadow = true; scene.add(sea);
    /** The drawn ground at a point, from the same grid. */
    const ground = (x, z) => { x = cl(x * FINE, 0, n - 1.001); z = cl(z * FINE, 0, n - 1.001); const i = Math.floor(x), j = Math.floor(z), u = x - i, v = z - j, q = j * n + i; return (hs[q] * (1 - u) + hs[q + 1] * u) * (1 - v) + (hs[q + n] * (1 - u) + hs[q + n + 1] * u) * v; };
    return { ...w, ground, tide(level, t) { U.uL.value = level; U.uT.value = t; sea.position.y = level; }, drop() { scene.remove(land, sea); g.dispose(); land.material.dispose(); sea.geometry.dispose(); mat.dispose(); deep.dispose(); } };
  }
  window.TideWorld = { shape, chart, build, fbm, sm, cl, mix };
})();
