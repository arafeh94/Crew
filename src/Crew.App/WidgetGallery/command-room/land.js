// Command Room's ground: grass, sand or snow with relief, and moving water, painted by the graphics card on a canvas
// under the battle. Loaded by index.html (window.CommandLand, after maps.js).
(function (root) {
  const Maps = root.CommandMaps, N = Maps.N, TX = 32, TY = 16, BIG = 512;
  const LOOK = { // low and high ground, bare earth, shore, shallow and deep water, how grassy, ice
    river: ["#4F7034", "#7C9A4A", "#8A7748", "#C9B27E", "#4FA0A8", "#1D5673", 1, 0],
    valley: ["#BE9A62", "#D3B47B", "#A67E4C", "#C7A56C", "#5B9FA8", "#275C70", .12, 0],
    frozen: ["#C4D1DD", "#E0E8EF", "#A9B6C2", "#D5E1EA", "#A8CFE0", "#5F93B4", 0, 1],
  };
  const lin = c => [1, 3, 5].map(i => Math.pow(parseInt(c.slice(i, i + 2), 16) / 255, 2.2));
  const VS = "#version 300 es\nvoid main(){vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2);gl_Position=vec4(p*2.-1.,0.,1.);}";
  const FS = `#version 300 es
precision highp float;uniform sampler2D map,noise;uniform vec2 size,cam;uniform float zoom,time;uniform vec3 lo,hi,earth,shore,shallow,deep;uniform float grass,ice;out vec4 o;
void main(){vec2 px=(vec2(gl_FragCoord.x,size.y-gl_FragCoord.y)-size*.5)/zoom+cam,t=vec2(px.x/32.+px.y/16.,px.y/16.-px.x/32.)*.5;
float edge=min(min(t.x,t.y),min(${N}.-t.x,${N}.-t.y));vec4 a=texture(noise,t/23.),b=texture(noise,t/6.7+.3),c=texture(noise,t/1.7);if(edge<-.4){o=vec4(.043,.055,.031,1.);return;}
vec4 m=texture(map,t/${N}.);vec2 L=vec2(-.79,.61);float up=texture(noise,(t+L*.16)/6.7+.3).r-b.r,up2=texture(noise,(t+L*.05)/1.7).r-c.r;
float hgt=a.r*.62+b.r*.38;vec3 col=mix(lo,hi,smoothstep(.3,.7,hgt+(c.g-.5)*.16));
float bare=smoothstep(.5,.66,m.a*.62+b.b*.34+(a.a-.5)*.5+m.b*.22+m.g*.16);col=mix(col,earth*(.82+.4*c.r),bare*.8);
float blade=texture(noise,vec2(px.x/330.,px.y/900.)).g-.5,blade2=texture(noise,vec2(px.x/170.+.4,px.y/520.)).g-.5,grit=texture(noise,px/290.+.7).g-.5;col*=1.+(blade*1.5+blade2*.9)*grass*(1.-bare*.75)+grit*.55*(1.-grass)*(1.-ice*.6)+grit*.5*bare*grass;
float bloom=smoothstep(.93,.97,texture(noise,px/410.+.13).g)*smoothstep(.55,.7,texture(noise,t/8.+.2).a)*grass*(1.-bare);col=mix(col,vec3(.85,.78,.42),bloom*.8);
float tuft=smoothstep(.6,.68,texture(noise,t/6.1+.6).a+blade*.35)*grass*(1.-bare);col=mix(col,lo*.55,tuft*.55);
float rip=sin((t.x*.8+t.y*1.3+b.r*3.)*7.)*.5+.5;col*=1.+(rip-.5)*.11*(1.-grass)*(1.-ice*.55);
col*=1.-up*mix(1.05,2.1,grass)-up2*mix(.3,.55+.5*bare,grass)+(c.g-.5)*.12;
float peb=smoothstep(.82,.88,texture(noise,px/460.+.2).g)*(.12+bare)*(1.-ice*.7);col=mix(col,earth*(1.5-1.1*c.r),peb*.45);
col*=1.-.42*smoothstep(.15,.95,m.g);col=mix(col,col*vec3(1.18,.98,.6),smoothstep(.1,.9,m.b)*.45);
float w=m.r+(b.r-.5)*.24+(c.r-.5)*.07,bank=smoothstep(.2,.42,w);col=mix(col,shore*(.86+.3*c.r),bank);col*=1.-.4*smoothstep(.4,.5,w);
if(w>.47){float d=smoothstep(.5,.98,w);vec3 q;if(ice>.5){float cr=1.-smoothstep(.0,.045,abs(texture(noise,t/9.).b-.5)),cs=1.-smoothstep(.0,.03,abs(texture(noise,t/4.3+.5).b-.47));q=mix(shallow,deep,d*.75+(a.r-.5)*.5)*(.92+.2*c.r)+cr*.16+cs*.08;q=mix(q,hi*.94,smoothstep(.56,.72,b.r+a.a*.16)*.75);q+=pow(max(0.,1.-abs(fract((px.x+px.y*.6)/420.)-.5)*3.2),4.)*.05;}
else{vec2 f=vec2(time*.021,-time*.013);float u=texture(noise,t/5.1+f).r,v=texture(noise,t/3.3-f.yx*1.3).r,s=u+v;q=mix(shallow,deep,d);q*=.86+.34*smoothstep(.75,1.25,s);float g=abs(texture(noise,t/4.6+f*1.6).r-texture(noise,t/3.7-f*1.9+.4).r),h=texture(noise,vec2(px.x/260.+time*.02,px.y/70.-time*.016)).g;q+=vec3(.55,.8,.9)*(1.-smoothstep(0.,.05,g))*.13+vec3(.8,.95,1.)*smoothstep(.72,.9,h)*.16;
float ring=w+sin(time*.9+b.a*9.)*.018;q=mix(q,vec3(.86,.93,.9),(1.-smoothstep(.485,.525+.03*c.g,ring))*.75+(1.-smoothstep(.0,.014,abs(ring-.585-(c.r-.5)*.09)))*.3*smoothstep(.35,.6,c.a));}
col=mix(col,q,smoothstep(.47,.49,w));}
col*=1.-.16*smoothstep(.5,.72,texture(noise,t/52.+vec2(time*.0035,time*.002)).r);
col*=1.02;col=pow(clamp(col,0.,1.),vec3(1./2.2));o=vec4(mix(vec3(.043,.055,.031),col,smoothstep(.1,1.05,edge+(b.r-.5)*.7)),1.);}`;

  /** Soft noise that repeats, in four kinds: hills, grain, cracks and patches. */
  function noise() {
    const n = 256, d = new Uint8Array(n * n * 4), rand = Maps.random(77), grid = k => Float32Array.from({ length: k * k }, rand);
    const layer = (k, out, f) => { const g = grid(k); for (let y = 0; y < n; y++) { const v = y / n * k, j = Math.floor(v), q = v - j, b = q * q * (3 - 2 * q), r0 = j * k, r1 = (j + 1) % k * k; for (let x = 0; x < n; x++) { const u = x / n * k, i = Math.floor(u), p = u - i, a = p * p * (3 - 2 * p), i1 = (i + 1) % k; out[y * n + x] += f * ((g[r0 + i] * (1 - a) + g[r0 + i1] * a) * (1 - b) + (g[r1 + i] * (1 - a) + g[r1 + i1] * a) * b); } } };
    [[[5, .5], [10, .26], [21, .14], [43, .07], [85, .03]], [[64, .25], [128, .4], [256, .35]], [[6, .6], [13, .28], [27, .12]], [[7, .55], [15, .3], [31, .15]]].forEach((L, c) => { const f = new Float32Array(n * n); for (const [k, a] of L) layer(k, f, a); let lo = 1, hi = 0; for (const v of f) { lo = Math.min(lo, v); hi = Math.max(hi, v); } for (let i = 0; i < f.length; i++) d[i * 4 + c] = (f[i] - lo) / (hi - lo) * 255; }); return d;
  }
  /** Where the map is wet, rocky, rich and trodden, softened. */
  function chart(w) {
    const k = BIG / N, d = new Uint8Array(BIG * BIG * 4), soft = (f, r) => { let a = new Float32Array(BIG * BIG); for (let y = 0; y < BIG; y++) for (let x = 0; x < BIG; x++) a[y * BIG + x] = f(Math.floor(x / k), Math.floor(y / k)); for (let pass = 0; pass < 2; pass++) for (const [s, t] of [[1, BIG], [BIG, 1]]) { const b = new Float32Array(BIG * BIG); for (let j = 0; j < BIG; j++) { let sum = 0; const at = i => a[j * t + Math.max(0, Math.min(BIG - 1, i)) * s]; for (let i = -r; i <= r; i++) sum += at(i); for (let i = 0; i < BIG; i++) { b[j * t + i * s] = sum / (2 * r + 1); sum += at(i + r + 1) - at(i - r); } } a = b; } return a; };
    [soft((x, y) => w.land[y * N + x] === 1 || w.land[y * N + x] === 3 ? 1 : 0, 4), soft((x, y) => w.land[y * N + x] === 2 ? 1 : w.land[y * N + x] === 4 ? .5 : 0, 6), soft((x, y) => w.ore[y * N + x] ? 1 : 0, 7), soft((x, y) => Math.max(...Maps.STARTS.map(([a, b]) => 1 - Math.hypot(x - a - 2, y - b - 2) / 13), 0) + (w.land[y * N + x] === 3 ? 1 : 0), 10)].forEach((f, c) => { for (let i = 0; i < f.length; i++) d[i * 4 + c] = Math.min(1, f[i]) * 255; }); return d;
  }

  /** Paints on `canvas`, or null when this PC can't. */
  function create(canvas) {
    let gl, U = {}, W = null; const setup = () => {
      gl = canvas.getContext("webgl2", { alpha: false, antialias: false, depth: false, powerPreference: "high-performance" }); if (!gl) return false; const p = gl.createProgram(); for (const [t, s] of [[gl.VERTEX_SHADER, VS], [gl.FRAGMENT_SHADER, FS]]) { const x = gl.createShader(t); gl.shaderSource(x, s); gl.compileShader(x); gl.attachShader(p, x); if (!gl.getShaderParameter(x, gl.COMPILE_STATUS)) { console.warn("Command Room's ground:", gl.getShaderInfoLog(x)); return false; } } gl.linkProgram(p); if (!gl.getProgramParameter(p, gl.LINK_STATUS)) return false; gl.useProgram(p); for (const n of ["map", "noise", "size", "cam", "zoom", "time", "lo", "hi", "earth", "shore", "shallow", "deep", "grass", "ice"]) U[n] = gl.getUniformLocation(p, n); gl.bindVertexArray(gl.createVertexArray());
      const tex = (i, wrap, n, d) => { gl.activeTexture(gl.TEXTURE0 + i); gl.bindTexture(gl.TEXTURE_2D, gl.createTexture()); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, n, n, 0, gl.RGBA, gl.UNSIGNED_BYTE, d); for (const [k, v] of [[gl.TEXTURE_WRAP_S, wrap], [gl.TEXTURE_WRAP_T, wrap], [gl.TEXTURE_MAG_FILTER, gl.LINEAR], [gl.TEXTURE_MIN_FILTER, i ? gl.LINEAR_MIPMAP_LINEAR : gl.LINEAR]]) gl.texParameteri(gl.TEXTURE_2D, k, v); if (i) gl.generateMipmap(gl.TEXTURE_2D); };
      tex(0, gl.CLAMP_TO_EDGE, BIG, null); tex(1, gl.REPEAT, 256, noise()); gl.uniform1i(U.map, 0); gl.uniform1i(U.noise, 1); return true;
    };
    if (!setup()) return null; const charts = new Map();
    function use(w) { W = w; if (!charts.has(w.map)) charts.set(w.map, chart({ map: w.map, ...Maps.build(w.map) })); gl.activeTexture(gl.TEXTURE0); gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, BIG, BIG, gl.RGBA, gl.UNSIGNED_BYTE, charts.get(w.map)); const l = LOOK[w.map]; ["lo", "hi", "earth", "shore", "shallow", "deep"].forEach((n, i) => gl.uniform3fv(U[n], lin(l[i]))); gl.uniform1f(U.grass, l[6]); gl.uniform1f(U.ice, l[7]); }
    const draw = (x, y, zoom, time) => { gl.viewport(0, 0, canvas.width, canvas.height); gl.uniform2f(U.size, canvas.width, canvas.height); gl.uniform2f(U.cam, x, y); gl.uniform1f(U.zoom, zoom); gl.uniform1f(U.time, time); gl.drawArrays(gl.TRIANGLES, 0, 3); };
    canvas.addEventListener("webglcontextlost", e => e.preventDefault()); canvas.addEventListener("webglcontextrestored", () => { if (setup() && W) use(W); });
    /** The whole map, w pixels wide, on a canvas of its own. */
    function plan(world, w) { const s = [canvas.width, canvas.height], c = document.createElement("canvas"); canvas.width = c.width = w; canvas.height = c.height = w / 2; use(world); draw(0, N * TY, w / (N * TX * 2), 3); c.getContext("2d").drawImage(canvas, 0, 0); [canvas.width, canvas.height] = s; return c; }
    return { use, draw, plan };
  }
  root.CommandLand = { create };
})(self);
