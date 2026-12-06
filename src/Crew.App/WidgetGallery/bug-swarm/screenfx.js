// Bug Swarm's screen effects: the 2D scene goes through WebGL for glow (bloom) and shock waves. It knows nothing of
// the game: index.html hands it the scene canvas, a glow layer (what shines, drawn small) and a few numbers each
// frame. The picture stays clear: no darkening, no haze. No WebGL, or it's lost: create gives null / render gives
// false, and the page shows the 2D canvas as it is.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BugSwarmScreen = make();
})(typeof self !== "undefined" ? self : this, function () {
  const MAX_WAVES = 6;

  /** The list as one flat Float32Array of 4 numbers each, the strongest (4th number) first, at most max. */
  function pack(list, max) {
    const out = new Float32Array(max * 4);
    const top = list.slice().sort((a, b) => b[3] - a[3]).slice(0, max);
    top.forEach((v, i) => out.set(v, i * 4));
    return { data: out, n: top.length };
  }

  const VS = "attribute vec2 p; varying vec2 uv; void main() { uv = p * 0.5 + 0.5; gl_Position = vec4(p, 0.0, 1.0); }";
  // a 9-tap gaussian in two passes (linear sampling: 5 reads)
  const BLUR = `precision mediump float; varying vec2 uv; uniform sampler2D t; uniform vec2 d;
    void main() {
      vec4 c = texture2D(t, uv) * 0.227027;
      c += (texture2D(t, uv + d * 1.384615) + texture2D(t, uv - d * 1.384615)) * 0.316216;
      c += (texture2D(t, uv + d * 3.230769) + texture2D(t, uv - d * 3.230769)) * 0.070270;
      gl_FragColor = c;
    }`;
  const MAIN = `precision mediump float; varying vec2 uv;
    uniform sampler2D scene, glow, wide;
    uniform vec2 size;
    uniform float dark, glowK, vig, low, hurt, time;
    uniform vec3 lowColor;
    uniform vec4 waves[${MAX_WAVES}];
    uniform int nw;
    void main() {
      vec2 px = uv * size, off = vec2(0.0);
      // shock waves: a ring that pushes the picture outwards as it passes
      for (int i = 0; i < ${MAX_WAVES}; i++) {
        if (i >= nw) break;
        vec4 w = waves[i];
        vec2 dv = px - w.xy;
        float d = length(dv) + 0.001, band = 10.0 + w.z * 0.1, k = (d - w.z) / band;
        off += dv / d * w.w * k * exp(-k * k);
      }
      vec2 suv = (px - off) / size;
      vec3 c = texture2D(scene, suv).rgb;
      if (hurt > 0.0) {
        float a = hurt * 3.0 / size.x;
        c.r = texture2D(scene, suv + vec2(a, 0.0)).r;
        c.b = texture2D(scene, suv - vec2(a, 0.0)).b;
      }
      // glow, added: only on a dark page (on a light one it would only wash the colours out)
      if (dark > 0.5) c += (texture2D(glow, uv).rgb * 0.8 + texture2D(wide, uv).rgb * 0.45) * glowK;
      // edges: a little darker, and red when you're nearly down
      float e = smoothstep(0.45, 1.0, length((uv - 0.5) * vec2(size.x / size.y, 1.0)) * 1.15);
      c *= 1.0 - e * vig;
      c = mix(c, lowColor, e * low * (0.25 + 0.12 * sin(time * 6.0)));
      gl_FragColor = vec4(c, 1.0);
    }`;

  /** The effects on a canvas: null when WebGL isn't there. */
  function create(canvas) {
    let gl = null;
    try { gl = canvas.getContext("webgl", { alpha: false, antialias: false, depth: false, stencil: false, premultipliedAlpha: false, preserveDrawingBuffer: false }); } catch { gl = null; }
    if (!gl) return null;
    let lost = false;
    canvas.addEventListener("webglcontextlost", e => { e.preventDefault(); lost = true; });

    const shader = (type, src) => { const s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s); if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s)); return s; };
    const program = fs => {
      const p = gl.createProgram();
      gl.attachShader(p, shader(gl.VERTEX_SHADER, VS)); gl.attachShader(p, shader(gl.FRAGMENT_SHADER, fs));
      gl.bindAttribLocation(p, 0, "p"); gl.linkProgram(p);
      if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(p));
      const u = {}, n = gl.getProgramParameter(p, gl.ACTIVE_UNIFORMS);
      for (let i = 0; i < n; i++) { const name = gl.getActiveUniform(p, i).name.replace(/\[0\]$/, ""); u[name] = gl.getUniformLocation(p, name); }
      return { p, u };
    };
    let blur, main;
    try { blur = program(BLUR); main = program(MAIN); } catch { return null; }

    const quad = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, quad);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);

    const texture = () => {
      const t = gl.createTexture(); gl.bindTexture(gl.TEXTURE_2D, t);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
      return t;
    };
    const target = (w, h) => {
      const t = texture(); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, w, h, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
      const f = gl.createFramebuffer(); gl.bindFramebuffer(gl.FRAMEBUFFER, f); gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, t, 0);
      return { t, f, w, h };
    };
    const sceneTex = texture(), glowTex = texture();
    let sz = null, A, B, Cw, Dw;

    function size(gw, gh) {
      if (sz && sz.gw === gw && sz.gh === gh) return;
      for (const x of [A, B, Cw, Dw]) if (x) { gl.deleteTexture(x.t); gl.deleteFramebuffer(x.f); }
      const ww = Math.max(1, gw >> 1), wh = Math.max(1, gh >> 1);
      A = target(gw, gh); B = target(gw, gh); Cw = target(ww, wh); Dw = target(ww, wh);
      sz = { gw, gh };
    }
    function pass(prog, out, w, h) {
      gl.useProgram(prog.p);
      gl.bindFramebuffer(gl.FRAMEBUFFER, out ? out.f : null);
      gl.viewport(0, 0, w, h);
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    }
    function blurInto(src, mid, out, w, h, spread) {
      gl.useProgram(blur.p); gl.uniform1i(blur.u.t, 0); gl.activeTexture(gl.TEXTURE0);
      gl.bindTexture(gl.TEXTURE_2D, src); gl.uniform2f(blur.u.d, spread / w, 0); pass(blur, mid, w, h);
      gl.bindTexture(gl.TEXTURE_2D, mid.t); gl.uniform2f(blur.u.d, 0, spread / h); pass(blur, out, w, h);
    }

    /**
     * One frame. scene: the 2D canvas; glowLayer: a smaller canvas of what shines (used on a dark page). o: {dark,
     * glowK, vig, low, hurt, lowColor [r,g,b] 0..1, time, waves [[x, y, radius, push]]} with x, y in the canvas's
     * pixels from the top left. False: draw nothing (lost).
     */
    function render(scene, glowLayer, o) {
      if (lost || gl.isContextLost()) return false;
      const w = scene.width, h = scene.height;
      if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; }
      gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, true);
      gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, sceneTex); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, scene);
      const shine = !!o.dark && !!glowLayer;
      if (shine) {
        size(glowLayer.width, glowLayer.height);
        gl.bindTexture(gl.TEXTURE_2D, glowTex); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, glowLayer);
        // the glow, soft (its own size) and wide (half that, blurred again)
        blurInto(glowTex, A, B, sz.gw, sz.gh, 1);
        blurInto(B.t, Cw, Dw, Cw.w, Cw.h, 1.6);
      }
      const Wv = pack((o.waves || []).map(l => [l[0], h - l[1], l[2], l[3]]), MAX_WAVES);
      const u = main.u;
      gl.useProgram(main.p);
      gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, sceneTex); gl.uniform1i(u.scene, 0);
      gl.activeTexture(gl.TEXTURE1); gl.bindTexture(gl.TEXTURE_2D, shine ? B.t : sceneTex); gl.uniform1i(u.glow, 1);
      gl.activeTexture(gl.TEXTURE2); gl.bindTexture(gl.TEXTURE_2D, shine ? Dw.t : sceneTex); gl.uniform1i(u.wide, 2);
      gl.uniform2f(u.size, w, h);
      gl.uniform1f(u.dark, shine ? 1 : 0); gl.uniform1f(u.glowK, o.glowK || 0);
      gl.uniform1f(u.vig, o.vig || 0); gl.uniform1f(u.low, o.low || 0); gl.uniform1f(u.hurt, o.hurt || 0); gl.uniform1f(u.time, o.time || 0);
      gl.uniform3fv(u.lowColor, o.lowColor || [1, 0, 0]);
      gl.uniform4fv(u.waves, Wv.data); gl.uniform1i(u.nw, Wv.n);
      pass(main, null, w, h);
      return true;
    }
    return { render, get lost() { return lost || gl.isContextLost(); } };
  }

  return { MAX_WAVES, pack, create };
});
