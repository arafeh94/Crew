// Sahra's card table on the page: draws a card game's view and animates every change. Each card is one element,
// kept by its id for as long as it is on the table; a new view only moves, flips, adds or fades the cards that
// changed (dealt from the middle, played from a hand onto the trick, swept to whoever takes it, passed across).
// Other players' hands are card backs, kept per seat. Seat badges sit around the table, also updated in place.
// window.SahraCardTable.create(cardsBox, seatsBox, on) → {render(view, extra), layout(), clear()};
// on: {play(card), toggle(card)} for the clicks on your own hand.
(function (root) {
  const C = root.SahraCards;
  const NS = "http://www.w3.org/2000/svg";
  const AVATARS = ["#8B5CF6", "#22A06B", "#3B82F6", "#F97316", "#14B8A6", "#E5484D"];
  // Where the pips go on a number card: [x%, y%] of the middle area; those below the middle are drawn upside down.
  const PIPS = {
    2: [[50, 0], [50, 100]], 3: [[50, 0], [50, 50], [50, 100]], 4: [[0, 0], [100, 0], [0, 100], [100, 100]],
    5: [[0, 0], [100, 0], [50, 50], [0, 100], [100, 100]], 6: [[0, 0], [100, 0], [0, 50], [100, 50], [0, 100], [100, 100]],
    7: [[0, 0], [100, 0], [50, 25], [0, 50], [100, 50], [0, 100], [100, 100]],
    8: [[0, 0], [100, 0], [50, 25], [0, 50], [100, 50], [50, 75], [0, 100], [100, 100]],
    9: [[0, 0], [100, 0], [0, 33.3], [100, 33.3], [50, 50], [0, 66.6], [100, 66.6], [0, 100], [100, 100]],
    10: [[0, 0], [100, 0], [50, 16.6], [0, 33.3], [100, 33.3], [0, 66.6], [100, 66.6], [50, 83.3], [0, 100], [100, 100]],
  };

  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  function suitSvg(s, cls) {
    const svg = document.createElementNS(NS, "svg");
    svg.setAttribute("viewBox", "0 0 100 100");
    svg.setAttribute("class", "suit " + s + (cls ? " " + cls : ""));
    svg.setAttribute("aria-hidden", "true");
    const u = document.createElementNS(NS, "use");
    u.setAttribute("href", "#suit-" + s);
    svg.append(u);
    return svg;
  }
  function crownSvg(cls) {
    const svg = document.createElementNS(NS, "svg");
    svg.setAttribute("viewBox", "0 0 100 70"); svg.setAttribute("class", cls); svg.setAttribute("aria-hidden", "true");
    const u = document.createElementNS(NS, "use"); u.setAttribute("href", "#crown"); svg.append(u);
    return svg;
  }
  const rankText = r => r === "T" ? "10" : r;
  const hash = t => { let h = 0; for (const ch of String(t)) h = (h * 31 + ch.charCodeAt(0)) | 0; return Math.abs(h); };
  const initials = n => String(n || "?").trim().split(/\s+/).slice(0, 2).map(w => w[0]).join("").toUpperCase();
  const SUIT_WORD = { S: "spades", H: "hearts", D: "diamonds", C: "clubs" };
  const RANK_WORD = { T: "10", J: "jack", Q: "queen", K: "king", A: "ace" };
  const cardName = id => `${RANK_WORD[id[0]] || id[0]} of ${SUIT_WORD[id[1]]}`;

  /** The face of a card: corners, then pips, an ace's big suit, or a court panel. */
  function face(id) {
    const r = id[0], s = id[1];
    const f = el("div", "face " + s);
    for (const pos of ["tl", "br"]) {
      const c = el("div", "corner " + pos);
      c.append(el("span", "rk" + (r === "T" ? " ten" : ""), rankText(r)), suitSvg(s));
      f.append(c);
    }
    if (r === "A") f.append(suitSvg(s, "ace"));
    else if ("JQK".includes(r)) {
      const p = el("div", "court " + s);
      p.append(el("span", "big", r), suitSvg(s, "a"), suitSvg(s, "b"));
      if (r === "K") p.append(crownSvg("crown"));
      f.append(p);
    } else {
      const pips = el("div", "pips");
      for (const [x, y] of PIPS[C.rank(id) + 2]) {
        const p = suitSvg(s, y > 50 ? "flip" : "");
        p.style.left = x + "%"; p.style.top = y + "%";
        pips.append(p);
      }
      f.append(pips);
    }
    return f;
  }

  function makeCard(id) {
    const e = el("div", "card down");
    const inner = el("div", "in");
    if (id) { e.dataset.id = id; inner.append(face(id)); e.setAttribute("aria-label", cardName(id)); }
    inner.append(el("div", "back"));
    e.append(inner);
    return e;
  }

  function create(cardsBox, seatsBox, on) {
    const faces = new Map();   // id → {el, p}
    const backs = new Map();   // seat → [{el, p}]
    const badges = new Map();  // seat → {el, av, nm, meta, bubble}
    let prev = null, G = null, lastExtra = {};

    // ---------- geometry
    function layout() {
      const W = cardsBox.clientWidth || innerWidth, H = cardsBox.clientHeight || innerHeight;
      const cw = Math.round(Math.max(48, Math.min(96, W / 11.5, H / 6.4))), ch = Math.round(cw * 1.4);
      document.documentElement.style.setProperty("--cw", cw + "px");
      document.documentElement.style.setProperty("--ch", ch + "px");
      const roomy = W - 2 * 200 >= 13 * cw * 0.5;
      G = { W, H, cw, ch, cx: W / 2, cy: H * 0.45, roomy, small: 0.62 };
      if (prev) place(prev, lastExtra, true);
    }

    const rel = (seat, me) => (seat - me + 4) % 4;

    /** Where a seat's things are, by its place from you: 0 you (bottom), 1 right, 2 top, 3 left. */
    function spot(r) {
      const { W, H, cw, ch, cx, cy, small } = G, sw = ch * small;
      if (r === 0) return { badge: G.roomy ? [16, H - 16, "bl"] : [16, H - ch * 1.06 - 22, "l"], trick: [cx, cy + ch * 0.34, 3], from: [cx, H + ch] };
      if (r === 1) return { badge: [W - 14 - sw - 14, cy, "r"], trick: [cx + cw * 0.78, cy, 93], backs: [W - 14 - sw / 2, cy, 90, "v"], from: [W + ch, cy] };
      if (r === 2) return { badge: [cx, 14 + cw * small * 0.9 + 22, "t"], trick: [cx, cy - ch * 0.34, 182], backs: [cx, 12 + cw * small * 0.45, 180, "h"], from: [cx, -ch] };
      return { badge: [14 + sw + 14, cy, "l"], trick: [cx - cw * 0.78, cy, 87], backs: [14 + sw / 2, cy, 90, "v"], from: [-ch, cy] };
    }

    function handSlots(n, sel) {
      const { W, H, cw, ch } = G;
      const maxW = G.roomy ? W - 2 * 200 : W * 0.94;
      const step = n > 1 ? Math.min(cw * 0.66, (maxW - cw) / (n - 1)) : 0;
      const mid = (n - 1) / 2, tilt = Math.min(2.4, 26 / Math.max(n, 1)), R = cw * 9;
      // Lift the fan so its lowest point (the outer cards' turned corners) stays above the bottom edge.
      const ea = mid * tilt * Math.PI / 180;
      const low = R * (1 - Math.cos(ea)) + (ch / 2) * Math.cos(ea) + (cw / 2) * Math.sin(ea);
      const baseY = H - 12 - low;
      const out = [];
      for (let i = 0; i < n; i++) {
        const a = (i - mid) * tilt, rad = a * Math.PI / 180;
        out.push({ x: G.cx + (i - mid) * step, y: baseY + R * (1 - Math.cos(rad)) - (sel && sel[i] ? 22 : 0), r: a, s: 1, z: 200 + i });
      }
      return out;
    }

    function backSlots(r, n) {
      const sp = spot(r), [x, y, rot, dir] = sp.backs, { W, H, cw, ch, small } = G;
      const out = [];
      if (dir === "h") {
        const step = n > 1 ? Math.min(cw * small * 0.42, W * 0.32 / (n - 1)) : 0;
        for (let i = 0; i < n; i++) out.push({ x: x + (i - (n - 1) / 2) * step, y, r: rot + (i - (n - 1) / 2) * 1.2, s: small, z: 20 + i, down: true });
      } else {
        const step = n > 1 ? Math.min(cw * small * 0.34, H * 0.34 / (n - 1)) : 0;
        for (let i = 0; i < n; i++) out.push({ x, y: y + (i - (n - 1) / 2) * step, r: rot + (r === 1 ? -1 : 1) * (i - (n - 1) / 2) * 1.2, s: small, z: 20 + i, down: true });
      }
      return out;
    }

    /**
     * A trix row card: four suit rows in the middle, each growing from its jack, overlapping like a hand from low to
     * high so every card's corner shows.
     */
    function rowSlot(id) {
      const { cw, ch, cx, cy, H } = G, s = Math.min(0.66, (H * 0.5) / (ch * 4.3)), order = { S: 0, H: 1, D: 2, C: 3 };
      const i = order[id[1]], r = C.rank(id) - C.rank("J0");
      return { x: cx + r * cw * s * 0.4, y: cy + (i - 1.5) * ch * s * 1.06, r: 0, s, z: 60 + i * 20 + C.rank(id) };
    }

    // ---------- moving cards
    function put(e, p, now) {
      const t = `translate3d(${p.x - G.cw / 2}px, ${p.y - G.ch / 2}px, 0) rotate(${p.r || 0}deg) scale(${p.s || 1})`;
      if (now) { e.style.transition = "none"; e.style.transform = t; e.classList.toggle("down", !!p.down); void e.offsetWidth; e.style.transition = ""; }
      else { e.style.transform = t; e.classList.toggle("down", !!p.down); }
      e.style.zIndex = p.z || 1;
    }

    /** Puts an element at `from` at once, then sends it to `to` (after `delay` ms). */
    function fly(e, from, to, delay) {
      put(e, from, true);
      if (delay) { e.style.transitionDelay = delay + "ms"; e.querySelector(".in").style.transitionDelay = delay + 120 + "ms"; }
      requestAnimationFrame(() => {
        put(e, to);
        if (delay) setTimeout(() => { e.style.transitionDelay = ""; e.querySelector(".in").style.transitionDelay = ""; }, delay + 500);
      });
    }

    /** Sends an element off to `to` and removes it when it gets there. */
    function away(e, to) {
      e.classList.add("gone");
      e.style.zIndex = 400;
      e.style.transform = `translate3d(${to[0] - G.cw / 2}px, ${to[1] - G.ch / 2}px, 0) rotate(${(hash(e.dataset.id || "") % 30) - 15}deg) scale(.45)`;
      setTimeout(() => e.remove(), 650);
    }

    const at = (xy, extra) => Object.assign({ x: xy[0], y: xy[1], r: 0, s: 1, z: 1 }, extra);

    // ---------- seats
    function badge(seat) {
      let b = badges.get(seat);
      if (b) return b;
      const e = el("div", "pseat"), av = el("span", "av"), who = el("div", "who"), nm = el("span", "nm"), meta = el("span", "meta"), bubble = el("div", "bubble");
      who.append(nm, meta);
      e.append(av, who, bubble);
      seatsBox.append(e);
      b = { el: e, av, nm, meta, bubble, key: "" };
      badges.set(seat, b);
      return b;
    }

    function placeBadge(b, r) {
      const [x, y, anchor] = spot(r).badge;
      const tr = { bl: "translate(0, -100%)", l: "translate(0, -50%)", r: "translate(-100%, -50%)", t: "translate(-50%, 0)" }[anchor];
      b.el.style.transform = `translate(${x}px, ${y}px) ${tr}`;
      b.el.className = "pseat " + ["me", "right", "top", "left"][r] + (b.turn ? " turn" : "");
    }

    /** extra: {meta (seat) → [nodes], bubble (seat) → text or node, turn (seat) → bool} from the page. */
    function seats(v, extra) {
      const me = v.seat >= 0 ? v.seat : 0, n = v.players ? v.players.length : 4;
      for (let seat = 0; seat < n; seat++) {
        const p = v.players[seat], b = badge(seat);
        const key = p.name + (p.bot ? "|bot" : "");
        if (b.key !== key) {
          b.key = key;
          b.nm.textContent = seat === v.seat && p.name !== "You" ? `${p.name} (you)` : p.name;
          b.av.textContent = initials(p.name);
          b.av.style.background = p.bot ? "#5b6270" : AVATARS[hash(p.id || p.name) % AVATARS.length];
        }
        b.turn = !!(extra.turn && extra.turn(seat));
        b.meta.replaceChildren(...(extra.meta ? extra.meta(seat) : []));
        const bub = extra.bubble ? extra.bubble(seat) : null;
        if (bub) { b.bubble.replaceChildren(...(Array.isArray(bub) ? bub : [document.createTextNode(String(bub))])); b.bubble.classList.add("show"); }
        else b.bubble.classList.remove("show");
        placeBadge(b, rel(seat, me));
      }
    }

    // ---------- the view
    function render(v, extra = {}) {
      if (!G) layout();
      lastExtra = extra;
      place(v, extra, false);
      prev = v;
    }

    function place(v, extra, relayout) {
      const me = v.seat >= 0 ? v.seat : 0;
      const deal = !relayout && (!prev || prev.round !== v.round || prev.game !== v.game);
      const p0 = relayout ? null : prev;
      const targets = new Map(); // id → {p, kind}
      const sel = extra.selected || new Set();
      const hand = v.hand || [];
      const hs = handSlots(hand.length, hand.map(c => sel.has(c)));
      hand.forEach((c, i) => targets.set(c, { p: hs[i], kind: "hand" }));
      (v.trick || []).forEach((t, i) => {
        const sp = spot(rel(t.seat, me)).trick;
        targets.set(t.card, { p: { x: sp[0], y: sp[1], r: ((hash(t.card) % 13) - 6) + (sp[2] - Math.round(sp[2] / 90) * 90), s: 1, z: 120 + i }, kind: "trick", seat: t.seat });
      });
      if (v.layout) {
        for (const su of C.SUITS) {
          const row = v.layout[su];
          if (!Array.isArray(row)) continue;
          for (let r = row[0]; r <= row[1]; r++) { const id = C.RANKS[r] + su; targets.set(id, { p: rowSlot(id), kind: "row" }); }
        }
      }
      const center = [G.cx, G.cy];
      const playedBy = new Map((v.trick || []).map(t => [t.card, t.seat]));
      if (v.last && v.last.winner < 0) for (const t of v.last.cards || []) playedBy.set(t.card, t.seat);

      // Leaving: swept to whoever took the trick, passed to a seat, or gone with the old round.
      for (const [id, f] of faces) {
        if (targets.has(id)) continue;
        faces.delete(id);
        if (relayout) { f.el.remove(); continue; }
        let to = center;
        const lastHas = v.last && v.last.winner >= 0 && (v.last.cards || []).some(t => t.card === id);
        if (lastHas) to = spot(rel(v.last.winner, me)).badge.slice(0, 2).map((x, i) => i === 0 ? x + (rel(v.last.winner, me) === 1 ? -60 : 60) : x);
        else if (f.kind === "hand" && extra.passTo != null) { const sp = spot(rel(extra.passTo, me)); to = sp.backs ? sp.backs.slice(0, 2) : sp.from; }
        away(f.el, to);
      }

      // Backs: one per card in each other hand. A back that becomes a played card is taken off first.
      const taken = new Map();
      if (!deal && !relayout) {
        for (const [id, t] of targets) {
          if (faces.has(id) || t.kind === "hand") continue;
          const seat = playedBy.get(id);
          if (seat == null || seat === v.seat) continue;
          const list = backs.get(seat);
          if (list && list.length) { const b = list.pop(); taken.set(id, b); }
        }
      }

      // Arriving and moving cards.
      let k = 0;
      for (const [id, t] of targets) {
        let f = faces.get(id);
        if (f) { f.kind = t.kind; f.el.classList.toggle("mine", t.kind === "hand"); put(f.el, t.p, relayout); continue; }
        const e = makeCard(id);
        cardsBox.append(e);
        f = { el: e, kind: t.kind };
        faces.set(id, f);
        e.classList.toggle("mine", t.kind === "hand");
        if (relayout) { put(e, t.p, true); continue; }
        if (deal) { fly(e, at(center, { down: true, s: 0.9, z: 300 + k }), t.p, 40 + k * 28); k++; continue; }
        const b = taken.get(id);
        if (b) { const from = Object.assign({}, b.p, { z: 400 }); b.el.remove(); fly(e, from, t.p, 0); continue; }
        const seat = playedBy.get(id);
        if (t.kind === "hand") {
          const src = extra.passFrom != null ? spot(rel(extra.passFrom, me)) : null;
          const from = src ? (src.backs ? src.backs.slice(0, 2) : src.from) : center;
          e.classList.add("new"); setTimeout(() => e.classList.remove("new"), 1500);
          fly(e, at(from, { down: true, s: 0.62, z: 300 }), t.p, 60 + k++ * 60);
        } else fly(e, at(seat != null ? spot(rel(seat, me)).from : center, { down: false, z: 300 }), t.p, 0);
      }

      // The backs' places; dealt from the middle, received from the passer, or put back in the middle.
      for (const seat of [0, 1, 2, 3]) {
        if (seat === v.seat || !v.counts || v.counts[seat] == null) { for (const b of backs.get(seat) || []) b.el.remove(); backs.delete(seat); continue; }
        const r = rel(seat, me);
        if (r === 0 && v.seat >= 0) continue;
        const list = backs.get(seat) || [];
        const n = v.counts[seat];
        if (deal) { for (const b of list) away(b.el, center); list.length = 0; }
        while (list.length > n) { const b = list.pop(); if (relayout) b.el.remove(); else away(b.el, extra.passTo === undefined ? center : center); }
        const slots = r === 0 ? handSlots(n).map(s => Object.assign(s, { down: true })) : backSlots(r, n);
        list.forEach((b, i) => { b.p = slots[i]; put(b.el, slots[i], relayout); });
        for (let i = list.length; i < n; i++) {
          const e = makeCard(null);
          cardsBox.append(e);
          const b = { el: e, p: slots[i] };
          list.push(b);
          if (relayout) put(e, slots[i], true);
          else if (deal) fly(e, at(center, { down: true, s: 0.9, z: 300 + k }), slots[i], 40 + (k++) * 28);
          else fly(e, at(extra.passFrom != null ? (spot(rel(extra.passFrom, me)).backs || spot(rel(extra.passFrom, me)).from).slice(0, 2) : center, { down: true, s: G.small, z: 300 }), slots[i], 80 + i * 20);
        }
        backs.set(seat, list);
      }

      // Your hand: which cards you can click, and which are picked.
      const can = extra.playable || new Set();
      for (const c of hand) {
        const f = faces.get(c);
        f.el.classList.toggle("dim", !!extra.dimOthers && !can.has(c));
        f.el.classList.toggle("sel", sel.has(c));
        f.el.onclick = () => { if (extra.picking) on.toggle(c); else if (can.has(c)) on.play(c); };
        f.el.tabIndex = can.has(c) || extra.picking ? 0 : -1;
        f.el.onkeydown = e => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); f.el.onclick(); } };
      }
      for (const [id, f] of faces) if (f.kind !== "hand") { f.el.onclick = null; f.el.tabIndex = -1; f.el.classList.remove("dim", "sel"); f.el.classList.toggle("hot", !!(extra.hot && extra.hot.has(id))); }

      seats(v, extra);
    }

    function clear() {
      for (const f of faces.values()) f.el.remove();
      for (const list of backs.values()) for (const b of list) b.el.remove();
      for (const b of badges.values()) b.el.remove();
      faces.clear(); backs.clear(); badges.clear(); prev = null;
    }

    return { render, layout, clear, spot: r => spot(r), get geometry() { return G; } };
  }

  root.SahraCardTable = { create, suitSvg, crownSvg, cardName, initials, hash, AVATARS };
})(self);
