// The farm online, in the team's shared store (crew.kv). Everyone writes only names of their own:
//   farms/<me>                      my whole farm                      cards/<me>     the little the list of farms needs
//   claims/<seller>/<offer>/<me>    "I want this", see claim()         water/<owner>/<me>/<field>  a watered field
// The store has no "write if unchanged", so two buyers of one offer both leave a claim and look again a moment later:
// the lowest id wins, on every PC alike. A seller takes goods back by claiming their own offer.
const Net = (() => {
  const LATER = 180 * 86400, key = s => encodeURIComponent(String(s)), un = decodeURIComponent, wait = ms => new Promise(r => setTimeout(r, ms));
  /** kv: crew.kv; local: crew.storage; me: { id, name }; settle: how long a claim waits for a rival's. */
  function create({ kv, local, me, settle = 2000, now = Date.now, session = Math.random().toString(36).slice(2) }) {
    const mine = key(me.id); let alone = false, online = false, open = false, seen = 0, why = "", saving = null, again = null, stops = [], lost = false;
    const quiet = async (f, or = null) => { try { return await f(); } catch (e) { why = e?.message || String(e); return or; } };
    async function connect() { why = ""; const s = kv ? await quiet(() => kv.status(), { ready: false }) : { ready: false, error: "" }; online = !!s?.ready; alone = !online && !why && (!kv || !!s); why = online ? "" : s?.error || why; return online; }
    /** My farm. This PC's copy counts only while it follows on from the online one (synced: the online version it came from); once another PC
        saved a later one, that wins. Throws when the store is there but can't be read, and nothing is saved online before this has worked. */
    async function load(have) { const here = have || await quiet(() => local.get("farm")); if (!online) return here; let there; try { there = await kv.get("farms/" + mine); } catch (e) { why = "The team store isn't answering. We keep trying."; throw e; } why = ""; open = true; seen = there?.saved || 0; return there && (!here || seen > (here.synced || 0)) ? { ...there, synced: seen } : here; }
    async function write(farm, card) {
      farm.saved = now(); farm.session = session; const text = JSON.stringify(farm); await quiet(() => local.set("farm", JSON.parse(text)));
      if (!online || !open || lost) return false; try { await kv.set("farms/" + mine, JSON.parse(text)); seen = farm.synced = JSON.parse(text).saved; await quiet(() => local.set("farm", { ...JSON.parse(text), synced: seen })); await kv.set("cards/" + mine, card); why = ""; return true; } catch (e) { why = e?.message || String(e); return false; }
    }
    /** Saves one at a time; asked again meanwhile, the newest goes next. */
    function save(farm, card) { if (saving) { again = [farm, card]; return saving; } saving = (async () => { let r = await write(farm, card); while (again) { const [f, c] = again; again = null; r = await write(f, c); } saving = null; return r; })(); return saving; }
    const farm = id => kv.get("farms/" + key(id));
    async function cards() { const names = await kv.list("cards/"), out = []; for (let i = 0; i < names.length; i += 8) out.push(...await Promise.all(names.slice(i, i + 8).map(n => quiet(() => kv.get(n))))); return out.filter(c => c?.id && c.id !== me.id); }

    const offer = (seller, id) => `claims/${key(seller)}/${key(id)}/`, who = n => un(n.split("/").pop());
    /** Asks for an offer: { won }. Leaves no claim behind when it was too late. */
    async function claim(seller, id) {
      const at = offer(seller, id), seen = (await kv.list(at)).map(who); if (seen.some(w => w !== me.id)) { if (seen.includes(me.id) && [...seen].sort()[0] === me.id) return { won: true }; return { won: false }; }
      await kv.set(at + mine, { by: me.id, name: me.name, at: now() }, { ttl: LATER }); await wait(settle); const all = (await kv.list(at)).map(who).sort(); if (all[0] === me.id) return { won: true }; await quiet(() => kv.remove(at + mine)); return { won: false };
    }
    /** After a crash in the middle of buying: did it go through? */
    async function finished(seller, id) { return (await kv.list(offer(seller, id))).map(who).sort()[0] === me.id; }
    /** Who took each of my offers: { offer id: {by, name} }. A claim younger than the wait is still being settled. */
    async function takers() { const names = await kv.list(`claims/${mine}/`), by = {}, out = {}; for (const n of names) { const p = n.split("/"); (by[un(p[2])] ||= []).push(n); } for (const id in by) { const n = by[id].sort((a, b) => who(a) < who(b) ? -1 : 1)[0], c = await quiet(() => kv.get(n)); if (c && who(n) !== me.id && now() - c.at >= settle * 1.5) out[id] = { by: who(n), name: c.name || "A teammate" }; } return out; }
    async function clear(id) { for (const n of await quiet(() => kv.list(offer(me.id, id)), [])) await quiet(() => kv.remove(n)); }
    const water = (owner, t) => kv.set(`water/${key(owner)}/${mine}/${t.id}-${t.at}`, { t: t.id, planted: t.at, at: now(), name: me.name }, { ttl: 7 * 86400 });
    /** What teammates watered here, each given once. */
    async function rain() { const out = []; for (const n of await kv.list(`water/${mine}/`)) { const h = await quiet(() => kv.get(n)); await kv.remove(n); if (h) out.push(h); } return out; }
    /** on.shop: someone took an offer; on.rain; on.cards: a farm changed; on.away: my farm went on on another PC. */
    async function watch(on) {
      const soon = f => { let t = 0; return () => { clearTimeout(t); t = setTimeout(f, 400); }; }, shop = soon(on.shop), rainy = soon(on.rain), list = soon(on.cards);
      stops = await Promise.all([kv.watch(`claims/${mine}/`, shop), kv.watch(`water/${mine}/`, e => e.kind !== "delete" && rainy()), kv.watch("cards/", list), kv.watch("farms/" + mine, async e => { if (e.kind === "delete" || lost) return; const f = await quiet(() => farm(me.id)); if (f?.session && f.session !== session && f.saved !== seen) { lost = true; on.away(); } })]);
    }
    return { connect, load, save, farm, cards, claim, finished, takers, clear, water, rain, watch, stop: () => stops.forEach(f => f?.()), /** No team store on this PC at all, so nobody else can take an offer. */ get alone() { return alone; }, get online() { return online && open; }, get why() { return why; }, get lost() { return lost; }, session };
  }
  return { create };
})();
if (typeof module !== "undefined") module.exports = Net;
