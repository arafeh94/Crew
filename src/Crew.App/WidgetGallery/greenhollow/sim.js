// The rules of Greenhollow: one farm as plain data, and every action on it. No drawing, no clock of its own (`now` is
// given), so a farm goes on while its owner is away. An action returns { ok, ... } or { err: "why not, in plain words" }.
const Sim = ((D) => {
  const { MIN, PLOT, PLOTS, SIDE, ITEMS, CROPS, RECIPES, ANIMALS, THINGS } = D, err = t => ({ err: t }), has = (o, k) => Object.prototype.hasOwnProperty.call(o, k);
  const rnd = s => { s.seed = (s.seed * 1103515245 + 12345) % 2147483648; return s.seed / 2147483648; }, pick = (s, a) => a[Math.floor(rnd(s) * a.length)];
  const day = now => { const d = new Date(now); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`; }, week = now => { const d = new Date(now); d.setDate(d.getDate() - (d.getDay() + 6) % 7); return day(d.getTime()); }, dayAfter = k => { const [y, m, d] = k.split("-").map(Number); return day(new Date(y, m - 1, d + 1, 12).getTime()); };
  const weekEnds = now => { const d = new Date(now); d.setHours(0, 0, 0, 0); d.setDate(d.getDate() + 7 - (d.getDay() + 6) % 7); return d.getTime(); }, dayEnds = now => { const d = new Date(now); d.setHours(24, 0, 0, 0); return d.getTime(); };

  function create({ id = "me", name = "Greenhollow", now = Date.now(), seed } = {}) {
    const s = { v: 1, id, farm: name, seed: (seed ?? Math.floor(now / 7)) % 2147483648 || 7, made: now, lvl: 1, xp: 0, coins: 120, room: 80, rooms: 0, inv: { wheat: 4 }, know: ["flour", "feed", "bread", "butter"], plots: [], things: [], next: 1, orders: [], goals: { day: "", list: [], got: 0 }, streak: { day: "", n: 0 }, shelves: [null, null, null, null], want: null, pending: null, quest: null, guest: 0, met: false, stats: { week: week(now), harvest: 0, goods: 0, help: 0, all: 0 }, helped: { day: "", by: 0, done: [] }, seen: 0 };
    for (let y = 1; y < 5; y++) for (let x = 1; x < 4; x++) s.plots.push(x + y * PLOTS);
    for (const [k, x, y, r] of [["barn", 9, 8, 0], ["house", 25, 9, 0], ["mill", 18, 9, 0], ["well", 22, 18, 0], ["stand", 20, 29, 0], ["board", 16, 30, 0], ["bed", 8, 16, 0], ["bed", 12, 16, 0], ["bed", 8, 20, 0], ["bed", 12, 20, 0], ["bed", 16, 16, 0], ["bed", 16, 20, 0], ["bush", 30, 28, 0], ["flowers-0", 23, 14, 0], ["rocks", 8, 30, 0], ["flowers-1", 30, 18, 0]]) add(s, k, x, y, r);
    const beds = s.things.filter(t => t.k === "bed"); for (const b of beds) Object.assign(b, { crop: "wheat", at: now - MIN, end: now }); s.orders.push({ who: "Miller's inn", need: { flour: 2 }, coins: 60, xp: 14, from: now }); tick(s, now); return s;
  }
  const add = (s, k, x, y, r = 0) => { const t = { id: s.next++, k, x, y, r }; if (k === "coop" || k === "pen") t.pets = []; if (RECIPES_AT[k]) Object.assign(t, { q: [], slots: 3 }); s.things.push(t); return t; }, RECIPES_AT = { mill: 1, bakery: 1, dairy: 1 };
  const get = (s, id) => s.things.find(t => t.id === id), count = (s, k) => s.things.filter(t => t.k === k).length, pets = (s, k) => s.things.reduce((n, t) => n + (t.pets || []).filter(p => p.k === k).length, 0);
  const size = (k, r) => r % 2 ? [THINGS[k].h, THINGS[k].w] : [THINGS[k].w, THINGS[k].h], owns = (s, x, y) => x >= 0 && y >= 0 && x < SIDE && y < SIDE && s.plots.includes(Math.floor(x / PLOT) + Math.floor(y / PLOT) * PLOTS);
  /** Whether a thing fits there: on own land and on nothing else (skip: the thing being moved). */
  function fits(s, k, x, y, r = 0, skip = 0) { const [w, h] = size(k, r); for (let j = 0; j < h; j++) for (let i = 0; i < w; i++) if (!owns(s, x + i, y + j)) return false; return !s.things.some(t => { if (t.id === skip) return false; const [a, b] = size(t.k, t.r); return x < t.x + a && t.x < x + w && y < t.y + b && t.y < y + h; }); }
  /** The free spot nearest a cell, or null. */
  function spot(s, k, x, y, r = 0) { let best = null, far = 1e9; const [w, h] = size(k, r); for (let j = 0; j <= SIDE - h; j++) for (let i = 0; i <= SIDE - w; i++) { const d = (i + w / 2 - x) ** 2 + (j + h / 2 - y) ** 2; if (d < far && fits(s, k, i, j, r)) { far = d; best = [i, j]; } } return best; }

  // ---------- the barn, coins and levels
  const stock = s => Object.values(s.inv).reduce((a, b) => a + b, 0), left = s => s.room - stock(s), have = (s, i) => s.inv[i] || 0;
  const give = (s, i, n) => { s.inv[i] = have(s, i) + n; if (!s.inv[i]) delete s.inv[i]; }, roomFor = (s, n) => left(s) >= n;
  function gain(s, xp) { s.xp += xp; const up = []; while (s.xp >= D.NEED(s.lvl)) { s.xp -= D.NEED(s.lvl); s.lvl++; s.room += 25; const coins = 25 * s.lvl; s.coins += coins; up.push({ lvl: s.lvl, coins, opens: D.opens(s.lvl), gift: s.lvl === 2 && gift(s) }); } return up; }
  /** Level 2 brings the first coop with two hens and their feed. */
  function gift(s) { const p = !count(s, "coop") && spot(s, "coop", 28, 21); if (!p) return 0; const t = add(s, "coop", p[0], p[1]); t.pets.push({ k: "hen", end: 0 }, { k: "hen", end: 0 }); give(s, "feed", 2); return t.id; }
  const score = (s, k, n, now) => { roll(s, now); s.stats[k] += n; s.stats.all += n; }, roll = (s, now) => { const w = week(now); if (s.stats.week !== w) Object.assign(s.stats, { week: w, harvest: 0, goods: 0, help: 0 }); }, total = (st, now) => st.week === week(now) ? st.harvest + st.goods + st.help : 0;
  const goal = (s, kind, item, n) => { for (const g of [...s.goals.list, ...(s.quest ? [s.quest] : [])]) if (g.kind === kind && (!g.item || g.item === item)) g.n = Math.min(g.of, g.n + n); };
  /** Things come in: into the barn, with their XP, score and goals. */
  function earn(s, item, n, now, from) { give(s, item, n); const xp = ITEMS[item].xp * n; score(s, from === "harvest" ? "harvest" : "goods", xp, now); goal(s, from, item, n); return { ok: true, item, n, xp, up: gain(s, xp) }; }
  function lack(s, need) { const o = {}; for (const i in need) if (have(s, i) < need[i]) o[i] = need[i] - have(s, i); return Object.keys(o).length ? o : null; }

  // ---------- fields and trees
  const stage = (t, now) => { if (t.k === "bed" && !t.crop) return "empty"; return t.end <= now ? "ready" : "growing"; };
  function plant(s, id, crop, now) {
    const t = get(s, id), c = CROPS[crop]; if (!t || t.k !== "bed" || !c) return err("That isn't a field."); if (t.crop) return err("Something is growing there."); if (s.lvl < c.lvl) return err(`${ITEMS[crop].n} opens at level ${c.lvl}.`);
    let paid = 0; if (have(s, crop) >= 3) give(s, crop, -3); else if (s.coins >= c.seed) s.coins -= paid = c.seed; else return err("Not enough coins for seeds."); Object.assign(t, { crop, at: now, end: now + c.min * MIN }); delete t.wet; goal(s, "plant", crop, 1); return { ok: true, paid };
  }
  function harvest(s, id, now) {
    const t = get(s, id); if (!t) return err("Nothing there."); if (stage(t, now) !== "ready") return err("Not ready yet.");
    if (t.k === "bed") { if (!roomFor(s, 6)) return err("Your barn is full."); const c = t.crop; delete t.crop; delete t.end; delete t.at; delete t.wet; return earn(s, c, 6, now, "harvest"); }
    const d = THINGS[t.k]; if (!d.gives) return err("Nothing to pick."); if (!roomFor(s, d.yield)) return err("Your barn is full."); t.at = now; t.end = now + d.min * MIN; delete t.wet; return earn(s, d.gives, d.yield, now, "harvest");
  }

  // ---------- animals: hungry (end 0), busy, or ready
  const mood = (p, now) => !p.end ? "hungry" : p.end <= now ? "ready" : "busy";
  function collect(s, id, now) { const t = get(s, id), out = {}, up = []; let xp = 0, n = 0; if (!t?.pets) return err("Nothing there."); for (const p of t.pets) if (mood(p, now) === "ready") { if (!roomFor(s, 1)) { if (!n) return err("Your barn is full."); break; } p.end = 0; const r = earn(s, ANIMALS[p.k].gives, 1, now, "goods"); out[r.item] = (out[r.item] || 0) + 1; xp += r.xp; up.push(...r.up); n++; } return n ? { ok: true, out, xp, up } : err("Nothing ready yet."); }
  function feed(s, id, now) { const t = get(s, id); let n = 0; if (!t?.pets) return err("Nothing there."); const hungry = t.pets.filter(p => mood(p, now) === "hungry"); if (!t.pets.length) return err("No animals here yet."); if (!hungry.length) return err("They have eaten."); for (const p of hungry) { const a = ANIMALS[p.k]; if (have(s, "feed") < a.eats) break; give(s, "feed", -a.eats); p.at = now; p.end = now + a.min * MIN; n++; } goal(s, "feed", null, n); return n ? { ok: true, fed: n, left: hungry.length - n } : err("You need feed. The mill makes it."); }

  // ---------- machines: a queue, one after another
  const done = (t, now) => (t.q || []).filter(j => j.end <= now).length;
  function make(s, id, r, now) {
    const t = get(s, id), c = RECIPES[r]; if (!t || !c || c.at !== t.k) return err("It isn't made here."); if (s.lvl < c.lvl) return err(`Opens at level ${c.lvl}.`); if (!s.know.includes(r)) return err("Buy the recipe in the shop first."); if (t.q.length >= t.slots) return err("No free tray."); if (lack(s, c.need)) return err("Something is missing.");
    for (const i in c.need) give(s, i, -c.need[i]); const at = Math.max(now, ...t.q.map(j => j.end)); t.q.push({ r, at, end: at + c.min * MIN }); return { ok: true };
  }
  function take(s, id, now) { const t = get(s, id), out = {}, up = []; let xp = 0, n = 0; if (!t?.q) return err("Nothing there."); while (t.q.length && t.q[0].end <= now) { const r = t.q[0].r, g = RECIPES[r].gives; if (!roomFor(s, g)) { if (!n) return err("Your barn is full."); break; } t.q.shift(); const e = earn(s, r, g, now, "goods"); goal(s, "make", r, g); out[r] = (out[r] || 0) + g; xp += e.xp; up.push(...e.up); n++; } return n ? { ok: true, out, xp, up } : err("Not ready yet."); }
  const slotCost = t => 250 * 2 ** (t.slots - 3); function addSlot(s, id) { const t = get(s, id); if (!t?.q || t.slots >= 5) return err("No more trays fit."); const c = slotCost(t); if (s.coins < c) return err("Not enough coins."); s.coins -= c; t.slots++; return { ok: true, paid: c }; }

  // ---------- the shop
  const round = n => n < 100 ? Math.round(n / 5) * 5 : n < 1000 ? Math.round(n / 10) * 10 : Math.round(n / 50) * 50;
  const START = { bed: 6, mill: 1 }, price = (s, k, more = 0) => { const d = THINGS[k] || ANIMALS[k], n = THINGS[k] ? Math.max(0, count(s, k) + more - (START[k] || 0)) : pets(s, k); return Math.max(5, round(d.cost * d.up ** n)); }, landPrice = s => round(300 * 1.5 ** (s.plots.length - 12)), roomPrice = s => round(120 * 1.55 ** s.rooms);
  const landOpen = (s, p) => { if (p < 0 || p >= PLOTS * PLOTS || s.plots.includes(p)) return false; const x = p % PLOTS, y = Math.floor(p / PLOTS); return s.plots.some(q => Math.abs(q % PLOTS - x) + Math.abs(Math.floor(q / PLOTS) - y) === 1); }, landLevel = s => 2 + Math.floor((s.plots.length - 12) * 1.25);
  /** What n more of a thing cost together. */
  const priceOf = (s, k, n) => { let c = 0; for (let i = 0; i < n; i++) c += price(s, k, i); return c; };
  function canBuy(s, k) { const d = THINGS[k]; if (!d || d.fixed) return err("Not for sale."); if (s.lvl < d.lvl) return err(`Opens at level ${d.lvl}.`); if (count(s, k) >= d.most(s.lvl)) { let l = s.lvl; while (l < 60 && d.most(l) <= count(s, k)) l++; return err(l < 60 ? `Opens at level ${l}.` : "You have them all."); } return s.coins < price(s, k) ? err("Not enough coins.") : { ok: true }; }
  function buy(s, k, x, y, r, now) { const c = canBuy(s, k); if (c.err) return c; if (!fits(s, k, x, y, r)) return err("It doesn't fit there."); const paid = price(s, k); s.coins -= paid; const t = add(s, k, x, y, r); if (THINGS[k].gives) { t.at = now; t.end = now + THINGS[k].min * MIN; } goal(s, "build", k, 1); return { ok: true, thing: t, paid, up: gain(s, Math.round(paid / 25)) }; }
  function buyPet(s, k) { const a = ANIMALS[k]; if (s.lvl < a.lvl) return err(`Opens at level ${a.lvl}.`); const h = s.things.find(t => t.k === a.home && t.pets.length < THINGS[a.home].holds); if (!h) return err(count(s, a.home) ? `Your ${THINGS[a.home].n.toLowerCase()} is full.` : `Build a ${THINGS[a.home].n.toLowerCase()} first.`); const paid = price(s, k); if (s.coins < paid) return err("Not enough coins."); s.coins -= paid; h.pets.push({ k, end: 0 }); goal(s, "pet", k, 1); return { ok: true, home: h.id, paid, up: gain(s, Math.round(paid / 25)) }; }
  function buyLand(s, p) { if (!landOpen(s, p)) return err("Buy the land beside yours first."); if (s.lvl < landLevel(s)) return err(`Opens at level ${landLevel(s)}.`); const paid = landPrice(s); if (s.coins < paid) return err("Not enough coins."); s.coins -= paid; s.plots.push(p); return { ok: true, paid, up: gain(s, Math.round(paid / 25)) }; }
  function learn(s, r) { const c = RECIPES[r]; if (s.know.includes(r)) return err("You know it already."); if (s.lvl < c.lvl) return err(`Opens at level ${c.lvl}.`); if (s.coins < c.cost) return err("Not enough coins."); s.coins -= c.cost; s.know.push(r); return { ok: true, paid: c.cost }; }
  function grow(s) { const c = roomPrice(s); if (s.coins < c) return err("Not enough coins."); s.coins -= c; s.rooms++; s.room += 25; return { ok: true, paid: c }; }
  function move(s, id, x, y, r) { const t = get(s, id); if (!t) return err("Nothing there."); if (!fits(s, t.k, x, y, r, id)) return err("It doesn't fit there."); Object.assign(t, { x, y, r }); return { ok: true }; }
  /** Puts a decoration away for half of what one costs. */
  function remove(s, id) { const t = get(s, id); if (!t || THINGS[t.k].tab !== "Pretty") return err("That stays."); s.things = s.things.filter(q => q !== t); const back = Math.floor(price(s, t.k) / 2); s.coins += back; return { ok: true, back }; }

  // ---------- selling: to the town now, or on a shelf for teammates at your own price
  function sellTown(s, i, n) { if (!has(ITEMS, i) || !(n > 0) || !Number.isInteger(n) || have(s, i) < n) return err("You don't have that many."); const c = ITEMS[i].town * n; give(s, i, -n); s.coins += c; goal(s, "sell", i, n); return { ok: true, coins: c }; }
  const shelfCost = s => 200 * 2 ** (s.shelves.length - 4); function addShelf(s) { if (s.shelves.length >= 8) return err("No more shelves fit."); const c = shelfCost(s); if (s.coins < c) return err("Not enough coins."); s.coins -= c; s.shelves.push(null); return { ok: true, paid: c }; }
  function list(s, i, n, each, now) { const k = s.shelves.indexOf(null); if (k < 0) return err("Every shelf is full."); if (!has(ITEMS, i) || !Number.isInteger(n) || n < 1 || n > 20 || have(s, i) < n) return err("You don't have that many."); each = Math.round(each); if (!(each >= 1) || each > ITEMS[i].town * 5) return err("That price is too high."); give(s, i, -n); s.shelves[k] = { id: `${now.toString(36)}${k}`, i, n, price: each * n, at: now, sold: null }; goal(s, "list", i, 1); return { ok: true, shelf: s.shelves[k] }; }
  const shelf = (s, id) => s.shelves.find(q => q?.id === id);
  function sold(s, id, who) { const q = shelf(s, id); if (!q || q.sold) return err("Not on sale."); q.sold = who; goal(s, "sell", q.i, q.n); return { ok: true, shelf: q }; }
  function cash(s, id) { const q = shelf(s, id); if (!q?.sold) return err("Not sold yet."); s.coins += q.price; s.shelves[s.shelves.indexOf(q)] = null; return { ok: true, coins: q.price }; }
  function unlist(s, id) { const q = shelf(s, id); if (!q || q.sold) return err("It has been sold."); if (!roomFor(s, q.n)) return err("Your barn is full."); give(s, q.i, q.n); s.shelves[s.shelves.indexOf(q)] = null; return { ok: true }; }
  /** Buying is asked for first (hold), then settled once the store has said who was first (settle). */
  function hold(s, from, q) { if (s.pending) return err("One moment: the last purchase isn't finished."); if (s.coins < q.price) return err("Not enough coins."); if (!roomFor(s, q.n)) return err("Your barn is full."); s.coins -= q.price; s.pending = { from, id: q.id, i: q.i, n: q.n, price: q.price }; return { ok: true }; }
  function settle(s, won) { const p = s.pending; s.pending = null; if (!p) return err("Nothing to buy."); if (!won) { s.coins += p.price; return err("Someone else was faster."); } give(s, p.i, p.n); return { ok: true, ...p }; }
  function ask(s, i, n, now) { if (s.want) return err("You are asking for something already."); const each = D.fair(i), c = each * n; if (!(n >= 1 && n <= 10)) return err("Ask for 1 to 10."); if (s.coins < c) return err("Not enough coins."); s.coins -= c; s.want = { id: `w${now.toString(36)}`, i, n, price: c, at: now, by: null }; return { ok: true }; }
  function wantDone(s) { const w = s.want; if (!w?.by) return err("Nobody has brought it yet."); if (!roomFor(s, w.n)) return err("Your barn is full."); give(s, w.i, w.n); s.want = null; return { ok: true, i: w.i, n: w.n }; }
  function wantBack(s) { const w = s.want; if (!w || w.by) return err("It has arrived."); s.coins += w.price; s.want = null; return { ok: true, coins: w.price }; }
  /** The goods leave the barn before the claim, so they can't be sold twice; lost, they come back. */
  function carry(s, w) { if (have(s, w.i) < w.n) return err("You don't have that many."); give(s, w.i, -w.n); return { ok: true }; }
  function bring(s, w, won, now) { if (!won) { give(s, w.i, w.n); return err("Someone else was faster."); } s.coins += w.price; score(s, "help", 15, now); goal(s, "help", null, 1); return { ok: true, coins: w.price, up: gain(s, 10) }; }

  // ---------- helping: water a teammate's field or tree, so it ripens sooner
  const HELPS = 5, thirsty = (t, now) => (t.k === "bed" ? !!t.crop : !!THINGS[t.k]?.gives) && t.end - now > MIN && !t.wet, helpsLeft = (s, now) => s.helped.day === day(now) ? HELPS - s.helped.by : HELPS;
  function help(s, farm, t, now) { if (s.helped.day !== day(now)) s.helped = { day: day(now), by: 0, done: [] }; const k = `${farm}/${t.id}/${t.at}`; if (s.helped.by >= HELPS) return err("That's all the water for today."); if (s.helped.done.includes(k) || !thirsty(t, now)) return err("It has had its water."); s.helped.by++; s.helped.done.push(k); s.coins += 15; score(s, "help", 15, now); goal(s, "help", null, 1); return { ok: true, coins: 15, xp: 5, up: gain(s, 5) }; }
  /** A teammate watered this at h.at: a fifth of the whole time off. */
  function watered(s, h) { const t = get(s, h.t); if (!t || t.at !== h.planted || t.wet || !(t.end > h.at)) return err("Too late."); t.wet = h.name || true; t.end = Math.max(h.at, t.end - (t.end - t.at) * .2); return { ok: true, thing: t }; }

  // ---------- villagers: now and then one buys from a shelf, if the price is fair. Never the best customers: that's the teammates.
  const HOUR = 60 * MIN, FOLK = ["Rosa", "Old Tom", "Mrs Bell", "Nadia", "Hugo", "Ines"], taste = q => { const p = q.price / q.n / ITEMS[q.i].town; return p <= 2.5 ? .8 : p <= 2.95 ? .5 : p <= 3.8 ? .1 : 0; };
  /** Who wants which offer now: { id, who }, or null. One looks in every four to nine hours; the very first offer is bought within the minute. */
  function guest(s, now) {
    const l = s.shelves.filter(q => q && !q.sold); if (!s.met) { const q = l.find(q => now - q.at > 25e3 && taste(q) >= .5); return q ? { id: q.id, who: FOLK[0] } : null; }
    if (!(s.guest > 0)) s.guest = now + 2 * HOUR; s.guest = Math.max(s.guest, now - 14 * HOUR); while (s.guest <= now) { const at = s.guest, who = pick(s, FOLK), can = l.filter(q => at - q.at > HOUR / 3); s.guest += (4 + 5 * rnd(s)) * HOUR; const q = can.length && pick(s, can); if (q && rnd(s) < taste(q)) return { id: q.id, who }; } return null;
  }
  function bought(s, id, who) { const r = sold(s, id, who); if (r.ok) s.met = true; return r; }

  // ---------- the one thing to do next
  /** Takes the next one that can be done: the first ones in order, then picked from what this farm does. */
  function nextQuest(s, last) {
    let at = s.quest ? s.quest.at + 1 : 0; for (; at < D.QUESTS.length; at++) { const q = { ...D.QUESTS[at], at, n: 0 }; if (s.solo && ["visit", "help"].includes(q.kind) || q.kind === "level" && s.lvl >= q.of || q.kind === "own" && owned(s, q.item)) continue; if (q.kind === "build") { q.of = Math.min(q.of, THINGS[q.item].most(s.lvl) - count(s, q.item)); if (q.of < 1) continue; } if (q.kind === "pet" && !room(s, q.item)) continue; return s.quest = q; }
    const c = pick(s, Object.keys(CROPS).filter(k => CROPS[k].lvl <= s.lvl).slice(-4)), all = makes(s), m = all.filter(i => RECIPES[i]), g = Object.keys(ANIMALS).filter(a => pets(s, a)), pay = 40 + 20 * s.lvl, l = [{ kind: "harvest", item: c, of: CROPS[c].min > 30 ? 12 : 36 }, { kind: "order", of: 3 }]; if (m.length) { const r = pick(s, m); l.push({ kind: "make", item: r, of: RECIPES[r].min > 10 ? 1 : 3 }); } if (g.length) { const a = pick(s, g); l.push({ kind: "goods", item: ANIMALS[a].gives, of: pets(s, a) }); } if (canBuy(s, "bed").ok) l.push({ kind: "build", item: "bed", of: 1 });
    return s.quest = { ...pick(s, l.filter(q => q.kind !== last)), at, n: 0, pay };
  }
  const owned = (s, k) => THINGS[k] ? count(s, k) : pets(s, k), room = (s, a) => s.things.some(t => t.k === ANIMALS[a].home && t.pets.length < THINGS[t.k].holds), questN = s => { const q = s.quest; return Math.min(q.of, q.kind === "level" ? s.lvl : q.kind === "own" ? owned(s, q.item) : q.n); };
  /** Pays for a finished one and brings the next. */
  function finish(s) { const q = s.quest; if (!q || questN(s) < q.of) return err("Not finished yet."); s.coins += q.pay; nextQuest(s, q.kind); return { ok: true, coins: q.pay, was: q }; }
  const visited = s => goal(s, "visit", null, 1);

  // ---------- orders, daily goals, days in a row
  const makes = s => { const o = Object.keys(CROPS).filter(c => CROPS[c].lvl <= s.lvl); for (const a in ANIMALS) if (pets(s, a)) o.push(ANIMALS[a].gives); for (const k of ["apple", "cherry"]) if (count(s, k)) o.push(k); for (const r in RECIPES) if (r !== "feed" && s.know.includes(r) && RECIPES[r].lvl <= s.lvl && count(s, RECIPES[r].at) && Object.keys(RECIPES[r].need).every(i => o.includes(i))) o.push(r); return o; };
  const WHO = ["Miller's inn", "School kitchen", "Rosa's cafe", "Village fair", "Hill hotel", "Weaver", "Old lighthouse", "Harbour shop", "Bus station", "Library", "Night bakery", "Town hall"];
  function order(s, now, wait = 0) { const all = makes(s), n = all.length > 1 && s.lvl > 1 && rnd(s) < .6 ? 2 : 1, need = {}; let worth = 0; while (Object.keys(need).length < n) { const i = pick(s, all.slice(-Math.max(4, Math.ceil(all.length * .7)))); if (need[i]) continue; const t = ITEMS[i].town, most = CROPS[i] ? 8 + 2 * s.lvl : t < 30 ? 4 : t < 80 ? 3 : 2; need[i] = Math.max(CROPS[i] ? 3 : 1, Math.ceil(rnd(s) * most)); worth += need[i] * t; } const used = s.orders.map(o => o?.who), coins = Math.max(8, Math.round(worth * (1.7 + rnd(s) * .5))); return { who: pick(s, WHO.filter(w => !used.includes(w))), need, coins, xp: Math.max(4, Math.round(coins * .12)), from: now + wait * MIN }; }
  const slots = s => Math.min(6, 2 + Math.floor(s.lvl / 2));
  function send(s, k, now) { const o = s.orders[k]; if (!o || o.from > now) return err("No order here yet."); if (lack(s, o.need)) return err("Something is missing."); for (const i in o.need) give(s, i, -o.need[i]); s.coins += o.coins; goal(s, "order", null, 1); s.orders[k] = null; s.orders[k] = order(s, now, .2); return { ok: true, coins: o.coins, xp: o.xp, up: gain(s, o.xp) }; }
  function skip(s, k, now) { if (!s.orders[k] || s.orders[k].from > now) return err("No order here yet."); s.orders[k] = null; s.orders[k] = order(s, now, 1); return { ok: true }; }
  const canSend = (s, now) => s.orders.filter(o => o && o.from <= now && !lack(s, o.need)).length;
  function goals(s, now) { const c = pick(s, Object.keys(CROPS).filter(q => CROPS[q].lvl <= s.lvl).slice(-4)), m = makes(s).filter(i => RECIPES[i]), r = m.length ? pick(s, m) : "flour", l = [{ kind: "harvest", item: c, of: CROPS[c].min > 60 ? 12 : 24, pay: 30 + 10 * s.lvl }, { kind: "order", of: 3, pay: 40 + 12 * s.lvl }, { kind: "make", item: r, of: RECIPES[r].min > 30 ? 2 : 5, pay: 40 + 12 * s.lvl }, { kind: "help", of: 2, pay: 80 }]; s.goals = { day: day(now), list: l.map(g => ({ ...g, n: 0, paid: false })) }; }
  function claim(s, k) { const g = s.goals.list[k]; if (!g || g.paid || g.n < g.of) return err("Not finished yet."); g.paid = true; s.coins += g.pay; return { ok: true, coins: g.pay }; }
  const streakReady = (s, now) => s.streak.day !== day(now), streakAt = (s, now) => streakReady(s, now) ? (s.streak.day && dayAfter(s.streak.day) === day(now) ? s.streak.n + 1 : 1) : s.streak.n;
  function streak(s, now) { if (!streakReady(s, now)) return err("Come back tomorrow."); const n = streakAt(s, now), g = D.STREAK[(n - 1) % D.STREAK.length]; s.streak = { day: day(now), n }; if (g.coins) s.coins += g.coins; else for (const i in g) give(s, i, g[i]); return { ok: true, n, ...(g.coins ? { coins: g.coins } : { item: Object.keys(g)[0], n2: Object.values(g)[0] }) }; }
  /** Keeps the day going: new goals, new orders, a new week. */
  function tick(s, now) { roll(s, now); if (s.goals.day !== day(now)) goals(s, now); while (s.orders.length < slots(s)) s.orders.push(order(s, now)); if (!s.quest) nextQuest(s); }
  /** What a teammate sees and what is saved is the same farm; a card is the little the list needs. */
  const card = (s, now) => ({ id: s.id, name: s.name, farm: s.farm, lvl: s.lvl, week: s.stats.week, harvest: s.stats.harvest, goods: s.stats.goods, help: s.stats.help, all: s.stats.all, sale: s.shelves.filter(q => q && !q.sold).length, has: s.shelves.filter(q => q && !q.sold).map(q => q.i), want: !!(s.want && !s.want.by), seen: now });
  return { create, tick, get, count, pets, size, owns, fits, spot, stock, left, have, stage, plant, harvest, mood, collect, feed, done, make, take, lack, slotCost, addSlot, price, priceOf, landPrice, landOpen, landLevel, roomPrice, canBuy, buy, buyPet, buyLand, learn, grow, move, remove, sellTown, shelfCost, addShelf, list, shelf, sold, cash, unlist, hold, settle, ask, wantDone, wantBack, carry, bring, HELPS, thirsty, helpsLeft, help, watered, guest, bought, questN, finish, visited, slots, send, skip, canSend, claim, streakReady, streakAt, streak, total, card, day, week, weekEnds, dayEnds, gain };
})(typeof module !== "undefined" ? require("./data.js") : Data);
if (typeof module !== "undefined") module.exports = Sim;
