const test = require("node:test"), assert = require("node:assert"), path = require("node:path");
const D = path.join(__dirname, "../../src/Crew.App/WidgetGallery/tidekeep/"), Maps = require(D + "maps.js"), Sim = require(D + "sim.js"), Bot = require(D + "bot.js"), { N } = Maps;
const make = (o = {}) => Sim.create({ map: "skerries", seed: 7, goods: "plenty", tides: "normal", peace: 0, players: [{ name: "A", team: 1 }, { name: "B", team: 2 }], ...o });
const run = (w, n, think) => { for (let i = 0; i < n && !w.over; i++) Sim.tick(w, [], think); return w; }, clear = w => { for (const e of w.list.slice()) if (!e.b) { w.list.splice(w.list.indexOf(e), 1); w.by.delete(e.id); } };
const built = (w, p, k, x, y) => { const b = Sim.add(w, p, k, x, y); b.built = 1; b.hp = Sim.KINDS[k].hp; w.fields.clear(); return b; };

test("islands never touch: only sandbars join them, and every bar crosses at low tide", () => {
  for (const m of Maps.LIST) {
    const { land, at, bars } = Maps.build(m.id), fill = ok => { const s = new Set([at[0][1] * N + at[0][0]]), q = [...s]; while (q.length) { const t = q.pop(); for (const n of [t + 1, t - 1, t + N, t - N]) if (!s.has(n) && ok(land[n])) { s.add(n); q.push(n); } } return s; };
    const high = fill(v => v === Maps.LAND || v === Maps.ROCK), low = fill(v => v !== Maps.SEA);
    at.slice(1).forEach(([x, y]) => { assert.ok(!high.has(y * N + x), m.id + " joined at high tide"); assert.ok(low.has(y * N + x), m.id + " not joined at low tide"); }); assert.ok(bars.length >= 3);
  }
});
test("the tide turns, and drowns whoever is still on the sand", () => {
  const w = make(); run(w, w.high); assert.equal(w.low, true); const t = w.land.findIndex(v => v === Maps.SAND), u = Sim.unit(w, 0, "spear", t % N + .5, Math.floor(t / N) + .5); run(w, w.lowFor); assert.equal(w.low, false); assert.ok(!w.by.has(u.id)); assert.equal(w.players[0].stats.drowned, 1);
});
test("people work, eat and pay; hungry, taxed people leave", () => {
  const w = make(), P = w.players[0], [x, y] = w.homes[0]; Sim.command(w, 0, { t: "build", k: "farm", x: x + 5, y: y + 3 }); assert.equal(P.timber, 480); const coin = P.coin; run(w, 200); assert.equal(P.count.farm, 1); assert.ok(P.make.food > .05); assert.ok(P.coin > coin); assert.ok(P.people > 14);
  P.food = 0; Sim.command(w, 0, { t: "food", n: 0 }); Sim.command(w, 0, { t: "tax", n: 3 }); const n = P.people; run(w, 900); assert.ok(P.mood < 35); assert.ok(P.people < n);
});
test("nothing goes up on the sea, off the island, on another building, or a quarry off the rock", () => { const w = make(), [x, y] = w.homes[0]; assert.ok(!Sim.canPlace(w, 0, "farm", x, y)); assert.ok(!Sim.canPlace(w, 0, "farm", w.homes[1][0] + 6, y)); assert.ok(!Sim.canPlace(w, 0, "quarry", x + 5, y + 3)); assert.ok(Sim.canPlace(w, 0, "quarry", x + 4, y - 11)); });
test("a wall drawn at a slant has no gaps", () => { const l = Sim.line(3, 3, 11, 8); for (let i = 1; i < l.length; i++) assert.equal(Math.abs(l[i][0] - l[i - 1][0]) + Math.abs(l[i][1] - l[i - 1][1]), 1); });
function ring(w, p, r) { const [x, y] = w.homes[p]; for (let i = -r; i <= r; i++) for (const [a, b] of [[i, -r], [i, r], [-r, i], [r, i]]) if (!w.at[(y + b) * N + x + a]) built(w, p, "wall", x + a, y + b); return [x, y]; }
test("own troops climb by the stairs and stand on the wall; a foe can't walk up", () => {
  const w = make(); clear(w); const [x, y] = ring(w, 0, 6); built(w, 0, "stairs", x, y + 5); const u = Sim.unit(w, 0, "archer", x + .5, y + 3.5); Sim.command(w, 0, { t: "man", ids: [u.id], x, y: y + 6 }); run(w, 150); assert.equal(u.up, 1);
  const f = Sim.unit(w, 1, "archer", x + .5, y + 8.5); Sim.command(w, 1, { t: "move", ids: [f.id], x: x + .5, y: y + 6.5 }); run(w, 30); assert.equal(f.up, 0);
});
test("a ladder lets its own side over a wall; without one they must break it", () => {
  const w = make(); clear(w); const [x, y] = ring(w, 0, 6), n = w.list.length, l = Sim.unit(w, 1, "ladder", x + .5, y + 8.5); Sim.command(w, 1, { t: "attack", ids: [l.id], id: w.players[0].keep }); run(w, 60); assert.ok(!w.by.has(l.id)); assert.ok(w.ladders.includes(1));
  const s = Sim.unit(w, 1, "spear", x + .5, y + 8.5); Sim.command(w, 1, { t: "attack", ids: [s.id], id: w.players[0].keep }); run(w, 120); assert.ok(Math.abs(s.y - y) < 6 && Math.abs(s.x - x) < 6, "inside the wall"); assert.equal(w.list.length, n + 1);
});
test("a ram breaks a gate and the keep falls: the match is over", () => {
  const w = make(); clear(w); const [x, y] = ring(w, 0, 6); w.by.get(w.players[0].keep).hp = 900; const r = Sim.unit(w, 1, "ram", x + .5, y + 9.5); Sim.command(w, 1, { t: "attack", ids: [r.id], id: w.players[0].keep }); run(w, 900); assert.deepEqual(w.over, { team: 2 });
});
test("nothing is repaired while under attack, and ladders go with the tide", () => {
  const w = make(); clear(w); const k = w.by.get(w.players[0].keep); k.hp = 3000; k.hit = w.tick; Sim.command(w, 0, { t: "repair", ids: [k.id] }); assert.equal(k.hp, 3000); run(w, 101); Sim.command(w, 0, { t: "repair", ids: [k.id] }); assert.equal(k.hp, 6000);
  w.ladders[5] = 1; run(w, w.high + w.lowFor); assert.ok(!w.ladders.includes(1));
});
test("pitch burns a crowd at the wall", () => { const w = make(); clear(w); const [x, y] = w.homes[0]; built(w, 0, "pitch", x, y + 7); for (let i = 0; i < 6; i++) Sim.unit(w, 1, "spear", x - 1 + i * .4, y + 8.6); run(w, 12); assert.ok(w.list.filter(e => e.k === "spear").length === 0); });
test("bots build a hold, cross at low tide, and one wins; the same seed plays the same match", () => {
  const play = () => { const w = Sim.create({ map: "ring", seed: 21, goods: "normal", tides: "fast", peace: 0, players: [{ name: "a", team: 1, bot: "hard" }, { name: "b", team: 2, bot: "medium" }] }); let crossed = 0; const marks = []; for (let i = 0; i < 24000 && !w.over; i++) { Sim.tick(w, [], Bot.think); if (w.low && w.list.some(u => !u.b && w.land[Math.floor(u.y) * N + Math.floor(u.x)] === Maps.SAND)) crossed++; if (i % 1000 === 0) marks.push(Sim.hash(w)); } return { w, crossed, marks }; };
  const a = play(), b = play(); console.log("over", a.w.over, "minutes", (a.w.tick / 600).toFixed(1), a.w.players.map(P => [P.bot, P.troops, P.people, Math.round(P.mood), JSON.stringify(P.count), JSON.stringify(P.stats)].join(" ")).join("\n  ")); assert.deepEqual(a.marks, b.marks); assert.ok(a.crossed > 50); assert.ok(a.w.players[0].count.wall > 30 || a.w.over); assert.ok(a.w.over, "nobody won in 40 minutes");
});
test("640 fighting at once stays well inside a tick", () => {
  const w = make({ players: [1, 2, 1, 2].map((team, i) => ({ name: "p" + i, team })) }); clear(w); ring(w, 0, 6); w.low = true; w.high = 0; const [x, y] = w.homes[0], K = ["spear", "archer", "shield", "warden"]; for (let p = 0; p < 4; p++) for (let i = 0; i < 160; i++) Sim.unit(w, p, K[i % 4], x - 8 + i % 16 + .5, y + (p % 2 ? 8 : 3) + (i >> 4) * .3); for (const p of [1, 3]) Sim.command(w, p, { t: "attack", ids: w.list.filter(e => !e.b && e.p === p).map(e => e.id), id: w.players[0].keep });
  const ms = []; for (let i = 0; i < 100; i++) { const t = performance.now(); Sim.tick(w, []); ms.push(performance.now() - t); } ms.sort((a, b) => a - b); console.log("tick ms: middle", ms[50].toFixed(2), "slowest", ms[99].toFixed(2)); assert.ok(ms[95] < 50);
});
test("a tower or a gate takes the place of your own wall, and only yours", () => {
  const w = make(); clear(w); const [x, y] = ring(w, 0, 6), P = w.players[0]; P.stone = P.timber = 500; const on = Sim.unit(w, 0, "archer", x + .5, y + 6.5); on.up = 1;
  assert.ok(Sim.canPlace(w, 0, "gate", x, y + 6)); assert.ok(!Sim.canPlace(w, 0, "farm", x, y + 6)); assert.ok(!Sim.canPlace(w, 1, "gate", x, y + 6));
  Sim.command(w, 0, { t: "build", k: "gate", x, y: y + 6 }); assert.equal(w.by.get(w.at[(y + 6) * N + x]).k, "gate"); assert.equal(w.by.get(w.at[(y + 7) * N + x + 1]).k, "gate"); assert.ok(!(on.x > x && on.x < x + 2 && on.y > y + 6 && on.y < y + 8), "the archer steps aside");
});
test("holding out: raiders land at every low tide; a bot alone and a hold that does nothing both end, the same way each time", () => {
  const play = (bot, n) => { const w = Sim.create({ map: "ring", mode: "hold", seed: 5, goods: "normal", tides: "fast", peace: 0, players: Array.from({ length: n }, (_, i) => ({ name: "p" + i, team: 1, bot })) }); let most = 0; for (let i = 0; i < 24000 && !w.over; i++) { Sim.tick(w, [], Bot.think); most = Math.max(most, w.players[n].troops); } return { w, most, h: Sim.hash(w) }; };
  const none = play("", 1), a = play("hard", 2), b = play("hard", 2); console.log("alone, idle:", none.w.over, "wave", none.w.wave, "| two hard bots:", a.w.over, "wave", a.w.wave, "raiders at once", a.most, "minutes", a.w.tick / 600);
  assert.deepEqual(none.w.over, { team: 9 }); assert.ok(a.w.over); assert.equal(a.h, b.h); assert.ok(a.most > 20);
});
