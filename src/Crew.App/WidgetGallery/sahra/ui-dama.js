// Sahra's Dama board on the page. The 64 squares are built once; each piece is one element kept by its id, so a
// move slides that piece along its path (hop by hop through a multi-capture) while the jumped pieces fade as it
// passes them. Black sees the board turned round. Click a piece of yours to see where it can go, then a square.
// window.SahraDamaBoard.create(board, grid, seatsBox, on) → {render(view), layout(), clear()}; on: {move(from, path)}.
(function (root) {
  const D = root.SahraDama, CT = root.SahraCardTable;
  const HOP = 230; // ms per square of a move

  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };

  function create(board, grid, seatsBox, on) {
    const squares = [], pieces = new Map(); // id → {el, sq, side, king}
    const badges = [];
    let G = null, v = null, flip = false, picked = null, lastSeq = -1, busy = 0;

    for (let i = 0; i < 64; i++) {
      const s = el("div", "sq" + ((((i >> 3) + (i & 7)) % 2) ? " alt" : ""));
      s.append(el("span", "dot"));
      s.dataset.i = i;
      // The square on screen at i is board square disp(i): Black sees the board turned round.
      s.addEventListener("click", () => clickSquare(disp(Number(s.dataset.i))));
      grid.append(s);
      squares.push(s);
    }

    const disp = sq => flip ? 63 - sq : sq; // the square's place on screen (and back: turning round twice is none)
    const at = sq => squares[disp(sq)]; // the square element showing board square sq

    function layout() {
      const W = board.parentElement.clientWidth || innerWidth, H = board.parentElement.clientHeight || innerHeight;
      const wide = W > H * 1.25;
      const size = Math.floor(Math.min(wide ? W - 2 * 230 : W - 32, H - (wide ? 40 : 150), 720));
      const x = Math.round((W - size) / 2), y = Math.round((H - size) / 2 + (wide ? 0 : 10));
      Object.assign(board.style, { left: x + "px", top: y + "px", width: size + "px", height: size + "px" });
      const inner = size - 28, s = inner / 8;
      G = { W, H, size, x, y, s, wide, pad: 14 };
      for (const p of pieces.values()) put(p, p.sq, true);
      placeBadges();
    }

    function xy(sq) { const d = disp(sq); return [G.pad + (d & 7) * G.s, G.pad + (d >> 3) * G.s]; }

    function put(p, sq, now) {
      const [x, y] = xy(sq);
      p.el.style.width = p.el.style.height = G.s + "px";
      if (now) { p.el.style.transition = "none"; p.el.style.transform = `translate(${x}px, ${y}px)`; void p.el.offsetWidth; p.el.style.transition = ""; }
      else p.el.style.transform = `translate(${x}px, ${y}px)`;
    }

    function makePiece(id, side) {
      const e = el("div", "piece " + (side > 0 ? "w" : "b"));
      const disc = el("div", "disc");
      e.append(disc, CT.crownSvg("crown"));
      board.append(e);
      const p = { el: e, sq: -1, side, king: false, id };
      e.addEventListener("click", ev => { ev.stopPropagation(); clickPiece(p); });
      pieces.set(id, p);
      return p;
    }

    // ---------- badges: the other player above the board, you below (or beside a wide board)
    function badge(i) {
      if (badges[i]) return badges[i];
      const e = el("div", "pseat"), av = el("span", "av"), who = el("div", "who"), nm = el("span", "nm"), meta = el("span", "meta");
      who.append(nm, meta); e.append(av, who);
      seatsBox.append(e);
      return (badges[i] = { el: e, av, nm, meta, key: "" });
    }

    function placeBadges() {
      if (!v || !G) return;
      const me = v.seat === 1 ? 1 : 0;
      for (const seat of [0, 1]) {
        const b = badge(seat), mine = seat === me;
        let x, y, tr;
        // Wide: right of the board (the score panel has the top left). Else above and below it.
        if (G.wide) { x = G.x + G.size + 18; y = mine ? G.y + G.size - 10 : G.y + 10; tr = mine ? "translate(0, -100%)" : "translate(0, 0)"; }
        else { x = G.x; y = mine ? G.y + G.size + 12 : G.y - 12; tr = mine ? "translate(0, 0)" : "translate(0, -100%)"; }
        b.el.style.transform = `translate(${x}px, ${y}px) ${tr}`;
        b.el.className = "pseat side" + (b.turn ? " turn" : "");
      }
    }

    function badges2() {
      for (const seat of [0, 1]) {
        const p = v.players[seat], b = badge(seat);
        const key = p.name + "|" + p.bot;
        if (b.key !== key) {
          b.key = key;
          b.nm.textContent = seat === v.seat && p.name !== "You" ? `${p.name} (you)` : p.name;
          b.av.textContent = CT.initials(p.name);
          b.av.style.background = p.bot ? "#5b6270" : CT.AVATARS[CT.hash(p.id || p.name) % CT.AVATARS.length];
        }
        const lost = 16 - v.counts[1 - seat];
        const dot = el("span", "tag2", seat === 0 ? "White" : "Black");
        b.meta.replaceChildren(dot, document.createTextNode(lost ? `${lost} taken` : "No captures yet"));
        b.turn = v.phase === "play" && v.turn === seat;
      }
      placeBadges();
    }

    // ---------- the view
    function render(view) {
      if (!G) layout();
      const was = v;
      v = view;
      const newFlip = v.seat === 1;
      const flipped = newFlip !== flip;
      flip = newFlip;
      if (flipped) for (const p of pieces.values()) if (p.sq >= 0) put(p, p.sq, true);
      if (!was || was.game !== "dama" || v.plies < (was.plies || 0)) { for (const p of pieces.values()) p.el.remove(); pieces.clear(); lastSeq = -1; }
      picked = null;

      const animate = was && v.last && v.plies === (was.plies || 0) + 1 && v.last.id && pieces.has(v.last.id);
      let delay = 0;
      if (animate) delay = slide(v.last);

      // Every piece to its square; new ones appear, gone ones fade.
      const seen = new Set();
      for (let sq = 0; sq < 64; sq++) {
        const id = v.ids[sq], val = v.board[sq];
        if (!id || !val) continue;
        seen.add(id);
        let p = pieces.get(id);
        const fresh = !p;
        if (!p) p = makePiece(id, Math.sign(val));
        p.king = Math.abs(val) === 2;
        if (animate && id === v.last.id) { p.sq = sq; setTimeout(() => p.el.classList.toggle("king", p.king), delay); continue; }
        p.el.classList.toggle("king", p.king);
        if (p.sq !== sq) { put(p, sq, fresh || !was); p.sq = sq; }
      }
      for (const [id, p] of pieces) {
        if (seen.has(id)) continue;
        pieces.delete(id);
        const i = animate ? v.last.capIds.indexOf(id) : -1;
        const at = i >= 0 ? HOP * (i + 0.7) : 0;
        setTimeout(() => { p.el.classList.add("taken"); p.el.style.transform += " scale(.4)"; }, at);
        setTimeout(() => p.el.remove(), at + 400);
      }

      for (const s of squares) s.classList.remove("last", "target", "can");
      if (v.last) for (const sq of [v.last.from, v.last.path[v.last.path.length - 1]]) at(sq).classList.add("last");
      busy = delay;
      setTimeout(() => marks(), animate ? delay : 0);
      badges2();
    }

    /** Slides the moving piece through its path; returns how long it takes. */
    function slide(m) {
      const p = pieces.get(m.id);
      const pts = [m.from, ...m.path].map(xy);
      const frames = pts.map(([x, y]) => ({ transform: `translate(${x}px, ${y}px)` }));
      const ms = HOP * m.path.length + (m.caps.length ? 0 : 40);
      p.el.classList.add("lift");
      p.el.style.transition = "none";
      const end = frames[frames.length - 1].transform;
      p.el.style.transform = end;
      if (p.el.animate) {
        const a = p.el.animate(frames, { duration: ms, easing: m.path.length > 1 ? "cubic-bezier(.4,.1,.3,1)" : "cubic-bezier(.2,.85,.25,1.06)" });
        a.onfinish = () => { p.el.classList.remove("lift"); p.el.style.transition = ""; };
      } else { p.el.classList.remove("lift"); p.el.style.transition = ""; }
      return ms;
    }

    // ---------- choosing a move
    const myMoves = () => (v && v.phase === "play" && v.turn === v.seat ? v.legal.filter(a => a.type === "move") : []);

    function marks() {
      const ms = myMoves(), froms = new Set(ms.map(m => m.from)), must = ms.length && ms[0].caps.length > 0;
      for (const p of pieces.values()) {
        const mine = froms.has(p.sq);
        p.el.classList.toggle("mine", mine);
        p.el.classList.toggle("must", mine && must);
        p.el.classList.toggle("sel", picked === p.sq);
      }
      for (const s of squares) s.classList.remove("target", "can");
      if (picked != null) for (const m of ms.filter(x => x.from === picked)) {
        const t = at(m.path[m.path.length - 1]);
        t.classList.add("target", "can");
        t.querySelector(".dot").classList.toggle("cap", m.caps.length > 0);
      }
    }

    function clickPiece(p) {
      const ms = myMoves();
      if (!ms.some(m => m.from === p.sq)) return;
      picked = picked === p.sq ? null : p.sq;
      marks();
    }

    function clickSquare(i) {
      const ms = myMoves();
      if (picked == null) {
        // A click on an empty square that only one piece can reach moves it.
        const reach = ms.filter(m => m.path[m.path.length - 1] === i);
        if (reach.length === 1) return go(reach[0]);
        return;
      }
      const m = ms.find(x => x.from === picked && x.path[x.path.length - 1] === i);
      if (m) go(m); else { picked = null; marks(); }
    }

    function go(m) { picked = null; for (const p of pieces.values()) p.el.classList.remove("mine", "must", "sel"); for (const s of squares) s.classList.remove("target", "can"); on.move(m.from, m.path); }

    function clear() { for (const p of pieces.values()) p.el.remove(); pieces.clear(); for (const b of badges) if (b) b.el.remove(); badges.length = 0; v = null; }

    return { render, layout, clear };
  }

  root.SahraDamaBoard = { create };
})(self);
