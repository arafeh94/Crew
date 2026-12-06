// Bug Swarm's career: what carries over from run to run, kept per player with crew.storage ("career").
// Credits: every run pays some (story points picked up, minutes held, epics, quests, shipping), more at a higher
// priority; spent on upgrades that last (data.js UPGRADES), refunded in full whenever you like. Rank: a title from
// your total score over every run. Priority: the next one unlocks when you ship a release of 10 minutes or more (or
// hold 20 minutes in an unlimited run) at the one before.
// Loaded by index.html (window.BugSwarmCareer, after data.js) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./data.js"));
  else root.BugSwarmCareer = make(root.BugSwarmData);
})(typeof self !== "undefined" ? self : this, function (D) {
  const TOP = D.PRIORITIES.length - 1;
  const whole = (v, max) => { const n = Math.floor(Number(v)); return Number.isFinite(n) ? Math.max(0, Math.min(max, n)) : 0; };

  /** A new career: nothing yet. */
  const empty = () => ({ v: 1, credits: 0, total: 0, runs: 0, unlocked: 0, upgrades: {} });

  /** A stored career, checked (what storage gives back is never trusted as it is). */
  function load(raw) {
    const c = empty();
    if (!raw || typeof raw !== "object") return c;
    c.credits = whole(raw.credits, 1e9); c.total = whole(raw.total, 1e12); c.runs = whole(raw.runs, 1e7); c.unlocked = whole(raw.unlocked, TOP);
    c.upgrades = ranks(raw.upgrades);
    return c;
  }

  /** Upgrade ranks, checked: only known upgrades, each within its ranks. Also what a guest's profile carries. */
  function ranks(raw) {
    const out = {};
    if (!raw || typeof raw !== "object") return out;
    for (const [id, u] of Object.entries(D.UPGRADES)) { const n = whole(raw[id], u.ranks); if (n) out[id] = n; }
    return out;
  }

  /** What the next rank of upgrade id costs when you have `have` ranks: cost, 2×cost, 3×cost... */
  const cost = (id, have) => D.UPGRADES[id].cost * (have + 1);

  /** Whether you can buy the next rank of id now: {ok, why} (why: "max", "locked" or "credits"). */
  function canBuy(c, id) {
    const u = D.UPGRADES[id], have = c.upgrades[id] || 0;
    if (!u) return { ok: false, why: "max" };
    if (have >= u.ranks) return { ok: false, why: "max" };
    if ((u.needs || 0) > c.unlocked) return { ok: false, why: "locked" };
    if (c.credits < cost(id, have)) return { ok: false, why: "credits" };
    return { ok: true };
  }

  /** The career after buying the next rank of id (the same one when you can't). */
  function buy(c, id) {
    if (!canBuy(c, id).ok) return c;
    const have = c.upgrades[id] || 0;
    return { ...c, credits: c.credits - cost(id, have), upgrades: { ...c.upgrades, [id]: have + 1 } };
  }

  /** Everything spent on upgrades so far. */
  function spent(c) {
    let n = 0;
    for (const [id, have] of Object.entries(c.upgrades)) for (let r = 0; r < have; r++) n += cost(id, r);
    return n;
  }

  /** Every upgrade sold back for all it cost. */
  const refund = c => ({ ...c, credits: c.credits + spent(c), upgrades: {} });

  /** Your rank for a total score: {index, title, from, next (title or null), at (the next one's score), k (0..1 of the way)}. */
  function grade(total) {
    let i = 0;
    while (i + 1 < D.RANKS.length && total >= D.RANKS[i + 1][0]) i++;
    const [from, title] = D.RANKS[i], up = D.RANKS[i + 1];
    return { index: i, title, from, next: up ? up[1] : null, at: up ? up[0] : null, k: up ? Math.min(1, (total - from) / (up[0] - from)) : 1 };
  }
  const title = index => (D.RANKS[whole(index, D.RANKS.length - 1)] || D.RANKS[0])[1];

  /**
   * What a run pays you: {total, parts: [[what, credits]]}. sum: the run's summary (game.js), me: your player in it,
   * tier: its priority, c: your career (for Bonus).
   */
  function earn(sum, me, tier, c) {
    const P = D.PRIORITIES[whole(tier, TOP)], up = id => ((c && c.upgrades[id]) || 0) * D.UPGRADES[id].per;
    const bonus = (1 + up("greed")) * (1 + up("crunch"));
    const done = me && me.quests ? me.quests.filter(e => e.state === 1).length : 0;
    const parts = [
      ["Story points", Math.round(((me && me.points) || 0) * 0.12)],
      ["Time held", Math.round((sum.time || 0) / 60 * 8)],
      ["Epics beaten", (sum.bosses || 0) * 40],
      ["Quests", done * (25 + up("quester"))],
      ["Release shipped", sum.won ? 120 : 0],
    ].filter(([, n]) => n > 0);
    const base = parts.reduce((t, [, n]) => t + n, 0), total = Math.round(base * (1 + P.credits) * bonus);
    if (total > base) parts.push([[P.credits ? `${P.name} priority` : "", bonus > 1 ? "Bonus" : ""].filter(Boolean).join(" · "), total - base]);
    return { total, parts };
  }

  /** Whether a run unlocks the next priority: a release of 10 minutes or more shipped, or 20 minutes held with no end. */
  const cleared = sum => sum.endless ? (sum.time || 0) >= 1200 : !!sum.won && (sum.length || 0) >= 600;

  /**
   * The career after a run: credits paid, the score added, maybe a new priority and a new rank.
   * Gives {career, earned: {total, parts}, unlocked: the priority it unlocked or null, rankUp: the new title or null}.
   */
  function finish(c, sum, myId, tier) {
    const me = (sum.players || []).find(p => p.id === myId) || null, t = whole(tier, TOP);
    const earned = earn(sum, me, t, c), before = grade(c.total).index;
    const next = { ...c, credits: Math.min(1e9, c.credits + earned.total), total: Math.min(1e12, c.total + whole(sum.score, 1e9)), runs: c.runs + 1 };
    let unlocked = null;
    if (cleared(sum) && t >= c.unlocked && t < TOP) { next.unlocked = t + 1; unlocked = t + 1; }
    const after = grade(next.total);
    return { career: next, earned, unlocked, rankUp: after.index > before ? after.title : null };
  }

  return { empty, load, ranks, cost, canBuy, buy, spent, refund, grade, title, earn, cleared, finish, TOP };
});
