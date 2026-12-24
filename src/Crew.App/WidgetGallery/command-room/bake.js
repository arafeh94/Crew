// Command Room's light: turns a model (models.js) into a picture, once. Sun and sky are added up from many directions,
// each with its own shadows, so corners darken and shadows are soft; the battle then only draws the pictures.
// Loaded by index.html (window.CommandBake, after models.js).
(function (root) {
  const Models = root.CommandModels, TALL = Models.TALL, Q = 2, SS = 2, MW = 720, MH = 560, SH = 1024;   // Q: pixels kept for each pixel shown; SS: finer still while lighting
  const V = [.6124, .6124, .5];                                                                          // towards the eye
  const SUN = [-.52, .4, .82], hyp = Math.hypot(...SUN), S = SUN.map(a => a / hyp);
  const lin = c => [1, 3, 5].map(i => Math.pow(parseInt(c.slice(i, i + 2), 16) / 255, 2.2));

  /** Where the light comes from: [direction, colour, sun?]. */
  const LIGHTS = (() => {
    const out = [], N = 30, M = 8; for (let i = 0; i < N; i++) { const z = .08 + .92 * (i + .5) / N, a = i * 2.39996, r = Math.sqrt(1 - z * z); out.push([[Math.cos(a) * r, Math.sin(a) * r, z], [.62 * 2.1 / N, .74 * 2.1 / N, .95 * 2.1 / N], 0]); }
    for (let i = 0; i < M; i++) { const a = i * 2.39996, r = .065 * Math.sqrt((i + .5) / M), u = [S[1], -S[0], 0], w = [-S[2] * S[0], -S[2] * S[1], S[0] ** 2 + S[1] ** 2], d = S.map((q, k) => q + u[k] * Math.cos(a) * r + w[k] * Math.sin(a) * r), l = Math.hypot(...d); out.push([d.map(q => q / l), [2.5 / M, 2.22 / M, 1.78 / M], 1]); } return out;
  })();

  const HEAD = "#version 300 es\nprecision highp float;precision highp int;\n";
  const VS = HEAD + `layout(location=0) in vec3 p;layout(location=1) in vec3 n;layout(location=2) in vec3 c;layout(location=3) in float m;
uniform vec2 turn,size,org;uniform mat4 light;out vec3 P,N,C,O,L;flat out int K;
void main(){P=vec3(p.x*turn.x-p.y*turn.y,p.x*turn.y+p.y*turn.x,p.z);N=vec3(n.x*turn.x-n.y*turn.y,n.x*turn.y+n.y*turn.x,n.z);C=c;O=p;K=int(m+.5);L=(light*vec4(P,1.)).xyz*.5+.5;
vec2 s=(vec2((P.x-P.y)*32.,(P.x+P.y)*16.-P.z*${TALL.toFixed(1)})+org)/size;gl_Position=vec4(s.x*2.-1.,1.-s.y*2.,-dot(P,vec3(${V}))/14.,1.);}`;
  const VSHADOW = HEAD + `layout(location=0) in vec3 p;uniform vec2 turn;uniform mat4 light;void main(){gl_Position=light*vec4(p.x*turn.x-p.y*turn.y,p.x*turn.y+p.y*turn.x,p.z,1.);}`;
  const NOISE = `float h(vec3 p){p=fract(p*.3183+.1);p*=17.;return fract(p.x*p.y*p.z*(p.x+p.y+p.z));}
float noise(vec3 x){vec3 i=floor(x),f=fract(x);f=f*f*(3.-2.*f);return mix(mix(mix(h(i),h(i+vec3(1,0,0)),f.x),mix(h(i+vec3(0,1,0)),h(i+vec3(1,1,0)),f.x),f.y),mix(mix(h(i+vec3(0,0,1)),h(i+vec3(1,0,1)),f.x),mix(h(i+vec3(0,1,1)),h(i+vec3(1,1,1)),f.x),f.y),f.z);}`;
  // What the surface is made of: its colour, worn a little, and its material.
  const FALB = HEAD + NOISE + `in vec3 P,N,C,O,L;flat in int K;layout(location=0) out vec4 a;layout(location=1) out vec4 k;
void main(){vec3 q=O+7.;float g=noise(q*9.)*.6+noise(q*23.)*.4,w=1.+(g-.5)*(K==2||K==4?.04:.26);if(K<2||K==3){w*=mix(.8,1.,smoothstep(0.,.32,P.z+(g-.5)*.2));w*=1.-.16*smoothstep(.62,.8,noise(vec3(q.xy*15.,q.z*2.2)))*(1.-abs(N.z));}
a=vec4(clamp(C*w,0.,1.),1.);k=vec4(float(K)/8.,0.,0.,1.);}`;
  const FLIGHT = HEAD + `in vec3 P,N,C,O,L;flat in int K;uniform vec3 dir,col;uniform float sun;uniform highp sampler2DShadow sh;out vec4 o;
void main(){vec3 n=normalize(N),v=vec3(${V});if(dot(n,v)<0.)n=-n;float d=dot(n,dir);if(d<=0.)discard;float s=texture(sh,vec3(L.xy,L.z-.0022-.004*(1.-d)));
vec3 q=normalize(dir+v);float e=K==4?90.:K==3?26.:12.,f=K==4?2.4:K==3?.75:.07;o=vec4(col*d*s,s*pow(max(dot(n,q),0.),e)*f*(sun>.5?col.r:col.r*.5));}`;
  const VFULL = HEAD + "void main(){vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);gl_Position=vec4(p*2.-1.,0.,1.);}";
  const FDONE = HEAD + `uniform sampler2D ta,tk,tl;uniform vec3 team;uniform vec3 full;uniform float burn;uniform int H;out vec4 o;
vec3 tone(vec3 x){x*=.74;return clamp((x*(2.51*x+.03))/(x*(2.43*x+.59)+.14),0.,1.);}
void main(){ivec2 b=ivec2(gl_FragCoord.xy)*${SS};vec4 t=vec4(0.);for(int i=0;i<${SS * SS};i++){ivec2 q=b+ivec2(i%${SS},i/${SS});vec4 k=texelFetch(tk,q,0);if(k.a<.5)continue;vec4 l=texelFetch(tl,q,0);int m=int(k.r*8.+.5);
if(m==7){float s=1.-clamp(dot(l.rgb,vec3(.4))/dot(full,vec3(.4)),0.,1.);s=max(0.,s-.045)*1.05;t+=vec4(vec3(.015,.02,.05)*s*.7,s*.74);continue;}
vec3 a=pow(texelFetch(ta,q,0).rgb,vec3(2.2));if(m==1)a*=team*.6;vec3 c=a*(l.rgb+vec3(.17,.165,.15))+l.a*(m==3||m==1?mix(vec3(1.),a*2.,.35):vec3(1.))*.5;if(m==2)c=a*2.6;if(m==4)c+=vec3(.02,.05,.08);
if(burn>0.)c=mix(c,vec3(dot(c,vec3(.3)))*vec3(.34,.3,.28),burn);t+=vec4(pow(tone(c),vec3(1./2.2)),1.);}o=t/${(SS * SS).toFixed(1)};}`;

  let gl = null, tried = false, P = {}, FB = {}, last = null; const meshes = new Map(), canvas = document.createElement("canvas");
  function program(vs, fs) { const p = gl.createProgram(); for (const [t, s] of [[gl.VERTEX_SHADER, vs], [gl.FRAGMENT_SHADER, fs]]) { const x = gl.createShader(t); gl.shaderSource(x, s); gl.compileShader(x); gl.attachShader(p, x); } gl.linkProgram(p); if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error("shader: " + gl.getAttachedShaders(p).map(x => gl.getShaderInfoLog(x)).join(" ") + gl.getProgramInfoLog(p)); const u = {}; for (let i = 0; i < gl.getProgramParameter(p, gl.ACTIVE_UNIFORMS); i++) { const n = gl.getActiveUniform(p, i).name; u[n] = gl.getUniformLocation(p, n); } return { p, u }; }
  function texture(f, w, h, filter = gl.NEAREST) { const t = gl.createTexture(); gl.bindTexture(gl.TEXTURE_2D, t); gl.texStorage2D(gl.TEXTURE_2D, 1, f, w, h); for (const [k, v] of [[gl.TEXTURE_MIN_FILTER, filter], [gl.TEXTURE_MAG_FILTER, filter], [gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE], [gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE]]) gl.texParameteri(gl.TEXTURE_2D, k, v); return t; }
  function frame(colours, depth) { const f = gl.createFramebuffer(); gl.bindFramebuffer(gl.FRAMEBUFFER, f); colours.forEach((t, i) => gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0 + i, gl.TEXTURE_2D, t, 0)); gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.DEPTH_ATTACHMENT, gl.TEXTURE_2D, depth, 0); gl.drawBuffers(colours.length ? colours.map((_, i) => gl.COLOR_ATTACHMENT0 + i) : [gl.NONE]); if (gl.checkFramebufferStatus(gl.FRAMEBUFFER) !== gl.FRAMEBUFFER_COMPLETE) throw new Error("no such picture on this graphics card"); return f; }
  function start() {
    tried = true;
    try {
      canvas.width = MW; canvas.height = MH; gl = canvas.getContext("webgl2", { alpha: true, premultipliedAlpha: true, antialias: false, depth: false, preserveDrawingBuffer: true }); if (!gl) return;
      if (!gl.getExtension("EXT_color_buffer_float") && !gl.getExtension("EXT_color_buffer_half_float")) { gl = null; return; }
      P = { alb: program(VS, FALB), light: program(VS, FLIGHT), shadow: program(VSHADOW, HEAD + "void main(){}"), done: program(VFULL, FDONE) };
      const w = MW * SS, h = MH * SS, d = texture(gl.DEPTH_COMPONENT24, w, h), a = texture(gl.RGBA8, w, h), k = texture(gl.RGBA8, w, h), l = texture(gl.RGBA16F, w, h), s = texture(gl.DEPTH_COMPONENT24, SH, SH, gl.LINEAR); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_COMPARE_MODE, gl.COMPARE_REF_TO_TEXTURE); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_COMPARE_FUNC, gl.LEQUAL);
      FB = { a, k, l, s, g: frame([a, k], d), light: frame([l], d), shadow: frame([], s), empty: gl.createVertexArray() };
      canvas.addEventListener("webglcontextlost", e => { e.preventDefault(); gl = null; tried = false; meshes.clear(); last = null; });
    } catch (e) { console.warn("Command Room draws without lighting:", e.message); gl = null; }
  }
  /** The mesh and the ground that takes its shadow, on the graphics card. */
  function load(o) {
    let m = meshes.get(o); if (m) return m; const solid = o.v.length / 10, f = o.floor; let v = o.v;
    if (f) { const [x, y, w, d] = f, q = []; for (const [i, j] of [[0, 0], [1, 0], [1, 1], [0, 0], [1, 1], [0, 1]]) q.push(x + i * w, y + j * d, 0, 0, 0, 1, 1, 1, 1, 7); v = new Float32Array(o.v.length + q.length); v.set(o.v); v.set(q, o.v.length); }
    let R = 0; for (let i = 0; i < v.length; i += 10) R = Math.max(R, Math.hypot(v[i] - o.cx, v[i + 1] - o.cy, v[i + 2] - .5));
    const a = gl.createVertexArray(), b = gl.createBuffer(); gl.bindVertexArray(a); gl.bindBuffer(gl.ARRAY_BUFFER, b); gl.bufferData(gl.ARRAY_BUFFER, v, gl.STATIC_DRAW); [[0, 3, 0], [1, 3, 12], [2, 3, 24], [3, 1, 36]].forEach(([i, n, at]) => { gl.enableVertexAttribArray(i); gl.vertexAttribPointer(i, n, gl.FLOAT, false, 40, at); });
    m = { a, solid, n: v.length / 10, R }; meshes.set(o, m); return m;
  }
  function toLight(d, c, R) { const s = Math.abs(d[2]) > .95 ? [1, 0, 0] : [0, 0, 1], u = [d[1] * s[2] - d[2] * s[1], d[2] * s[0] - d[0] * s[2], d[0] * s[1] - d[1] * s[0]], l = Math.hypot(...u), U = u.map(q => q / l), W = [d[1] * U[2] - d[2] * U[1], d[2] * U[0] - d[0] * U[2], d[0] * U[1] - d[1] * U[0]], dot = a => -(a[0] * c[0] + a[1] * c[1] + a[2] * c[2]) / R; return [U[0] / R, W[0] / R, -d[0] / R, 0, U[1] / R, W[1] / R, -d[1] / R, 0, U[2] / R, W[2] / R, -d[2] / R, 0, dot(U), dot(W), -dot(d), 1]; }

  /** A picture of model o, turned by `turn`, in a team's colour; burn: how charred (0 to 1). {c, w, h, ox, oy} */
  function picture(o, turn, team, burn = 0) {
    if (!tried) start(); const [ox, oy, r, b] = o.room, w = ox + r, h = oy + b, c = document.createElement("canvas"); c.width = w * Q; c.height = h * Q; const g = c.getContext("2d"), out = { c, w, h, ox, oy };
    if (!gl) { plain(g, o, turn, team, burn, ox, oy); return out; }
    if (o.cx == null) { const f = o.floor; o.cx = f ? f[0] + f[2] / 2 : 0; o.cy = f ? f[1] + f[3] / 2 : 0; if (o.floor && f[0] < -1) o.cx = o.cy = 0; }
    const W = w * Q * SS, H = h * Q * SS, cs = Math.cos(turn), sn = Math.sin(turn), key = o;
    if (!last || last.o !== key || last.turn !== turn) {
      last = { o: key, turn }; const m = load(o), centre = [o.cx * cs - o.cy * sn, o.cx * sn + o.cy * cs, .5]; gl.bindVertexArray(m.a); gl.enable(gl.DEPTH_TEST); gl.disable(gl.BLEND);
      const view = p => { gl.useProgram(p.p); gl.uniform2f(p.u.turn, cs, sn); gl.uniform2f(p.u.size, w, h); gl.uniform2f(p.u.org, ox, oy); };
      gl.bindFramebuffer(gl.FRAMEBUFFER, FB.g); gl.viewport(0, 0, W, H); gl.depthMask(true); gl.depthFunc(gl.LESS); gl.clearColor(0, 0, 0, 0); gl.clearDepth(1); gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT); view(P.alb); gl.drawArrays(gl.TRIANGLES, 0, m.n);
      gl.bindFramebuffer(gl.FRAMEBUFFER, FB.light); gl.clear(gl.COLOR_BUFFER_BIT); view(P.light); gl.uniform1i(P.light.u.sh, 0); gl.activeTexture(gl.TEXTURE0);
      for (const [d, col, sun] of LIGHTS) {
        const L = toLight(d, centre, m.R); gl.bindTexture(gl.TEXTURE_2D, null); gl.bindFramebuffer(gl.FRAMEBUFFER, FB.shadow); gl.viewport(0, 0, SH, SH); gl.depthMask(true); gl.depthFunc(gl.LESS); gl.disable(gl.BLEND); gl.clear(gl.DEPTH_BUFFER_BIT); gl.useProgram(P.shadow.p); gl.uniform2f(P.shadow.u.turn, cs, sn); gl.uniformMatrix4fv(P.shadow.u.light, false, L); gl.drawArrays(gl.TRIANGLES, 0, m.solid);
        gl.bindTexture(gl.TEXTURE_2D, FB.s); gl.bindFramebuffer(gl.FRAMEBUFFER, FB.light); gl.viewport(0, 0, W, H); gl.depthMask(false); gl.depthFunc(gl.LEQUAL); gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE); gl.useProgram(P.light.p); gl.uniformMatrix4fv(P.light.u.light, false, L); gl.uniform3fv(P.light.u.dir, d); gl.uniform3fv(P.light.u.col, col); gl.uniform1f(P.light.u.sun, sun); gl.drawArrays(gl.TRIANGLES, 0, m.n);
      }
      gl.disable(gl.BLEND); gl.depthMask(true); gl.disable(gl.DEPTH_TEST);
    }
    const full = LIGHTS.reduce((a, [d, q]) => a.map((x, i) => x + q[i] * d[2]), [0, 0, 0]), u = P.done.u; gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.viewport(0, 0, w * Q, h * Q); gl.useProgram(P.done.p); gl.bindVertexArray(FB.empty);
    [["ta", FB.a], ["tk", FB.k], ["tl", FB.l]].forEach(([n, t], i) => { gl.activeTexture(gl.TEXTURE0 + i); gl.bindTexture(gl.TEXTURE_2D, t); gl.uniform1i(u[n], i); }); gl.uniform3fv(u.team, lin(team || "#888888")); gl.uniform3fv(u.full, full); gl.uniform1f(u.burn, burn); gl.disable(gl.DEPTH_TEST); gl.drawArrays(gl.TRIANGLES, 0, 3); gl.activeTexture(gl.TEXTURE0);
    g.drawImage(canvas, 0, MH - h * Q, w * Q, h * Q, 0, 0, w * Q, h * Q); return out;
  }
  /** Without a graphics card: the same model in flat light, its faces back to front. */
  function plain(g, o, turn, team, burn, ox, oy) {
    g.scale(Q, Q); g.translate(ox, oy); const cs = Math.cos(turn), sn = Math.sin(turn), v = o.v, T = [], tc = [1, 3, 5].map(i => parseInt((team || "#888888").slice(i, i + 2), 16) / 255); if (o.floor) { g.fillStyle = "rgba(0,0,0,.18)"; g.beginPath(); g.ellipse(8, o.room[3] / 3, o.room[0] * .8, o.room[0] * .4, 0, 0, 7); g.fill(); }
    for (let i = 0; i < v.length; i += 30) { let d = 0; const p = []; for (let k = 0; k < 30; k += 10) { const x = v[i + k] * cs - v[i + k + 1] * sn, y = v[i + k] * sn + v[i + k + 1] * cs, z = v[i + k + 2]; d += x * V[0] + y * V[1] + z * V[2]; p.push((x - y) * 32, (x + y) * 16 - z * TALL); } let n = [v[i + 3] * cs - v[i + 4] * sn, v[i + 3] * sn + v[i + 4] * cs, v[i + 5]]; if (n[0] * V[0] + n[1] * V[1] + n[2] * V[2] < 0) n = n.map(q => -q); const l = v[i + 9] === 2 ? 1.1 : (.5 + .55 * Math.max(0, n[0] * S[0] + n[1] * S[1] + n[2] * S[2])) * (1 - burn * .7), m = v[i + 9] === 1; T.push([d, p, "rgb(" + [0, 1, 2].map(q => Math.min(255, Math.round(v[i + 6 + q] * (m ? tc[q] : 1) * l * 255))).join() + ")"]); }
    T.sort((a, b) => a[0] - b[0]); for (const [, p, c] of T) { g.fillStyle = g.strokeStyle = c; g.lineWidth = .4; g.beginPath(); g.moveTo(p[0], p[1]); g.lineTo(p[2], p[3]); g.lineTo(p[4], p[5]); g.closePath(); g.fill(); g.stroke(); }
  }
  root.CommandBake = { picture, Q, get lit() { if (!tried) start(); return !!gl; } };
})(self);
