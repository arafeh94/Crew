// Weekly Standup's slides as shapes, in one place for every output: the widget draws them as SVG, the export as
// PowerPoint shapes or PDF. A slide is 1600 x 900 units. Text is wrapped here, with a measure function the caller
// gives (the page's canvas, jsPDF's font metrics, or an estimate in the tests), so every output breaks lines the same.
// Shapes: {t:"rect", x, y, w, h, fill, r, stroke}, {t:"circle", cx, cy, r, fill, stroke, sw},
// {t:"text", x, y (top), w, lines, size, weight, color, align, lh}, {t:"icon", kind, cx, cy, k, color},
// and, for the editor only, {t:"hit", kind, section, index, x, y, w, h}.
// Loaded by index.html (window.StandupLayout) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./week.js"), require("./palettes.js"));
  else root.StandupLayout = make(root.StandupWeek, root.StandupPalettes);
})(typeof self !== "undefined" ? self : this, function (W, P) {
  const WIDTH = 1600, HEIGHT = 900, M = 72;
  const FONT = "Segoe UI";

  function blend(fg, bg, a) {
    const c = h => [1, 3, 5].map(i => parseInt(h.slice(i, i + 2), 16));
    const f = c(fg), b = c(bg);
    return "#" + f.map((x, i) => Math.round(x * a + b[i] * (1 - a)).toString(16).padStart(2, "0")).join("").toUpperCase();
  }
  /** Theme.Soft: the colour at 0x2E (dark themes) or 0x22 (light) over a surface. */
  const soft = (t, c, on) => blend(c, on || t.Card, (t.dark ? 0x2e : 0x22) / 255);

  /** Breaks text into lines no wider than w. A word longer than a line is cut. */
  function wrap(text, w, size, weight, measure) {
    const words = String(text || "").split(/\s+/).filter(Boolean);
    const lines = [];
    let line = "";
    for (let word of words) {
      const tryLine = line ? line + " " + word : word;
      if (measure(tryLine, size, weight) <= w) { line = tryLine; continue; }
      if (line) lines.push(line);
      while (measure(word, size, weight) > w && word.length > 1) {
        let n = word.length - 1;
        while (n > 1 && measure(word.slice(0, n), size, weight) > w) n--;
        lines.push(word.slice(0, n)); word = word.slice(n);
      }
      line = word;
    }
    if (line) lines.push(line);
    return lines;
  }

  /** A canvas-free estimate (the tests' measure): Segoe UI's average glyph is about half the size wide. */
  const estimate = (s, size, weight) => String(s).length * size * (weight >= 600 ? 0.56 : 0.52);

  function avatarColor(t, id) {
    const list = t.dark ? P.projDark : P.projLight;
    return list[W.hue(id) % list.length];
  }

  class Out {
    constructor(t, measure) { this.t = t; this.measure = measure; this.items = []; }
    rect(x, y, w, h, fill, r = 0, stroke = null) { this.items.push({ t: "rect", x, y, w, h, fill, r, stroke }); }
    circle(cx, cy, r, fill, stroke = null, sw = 2) { this.items.push({ t: "circle", cx, cy, r, fill, stroke, sw }); }
    icon(kind, cx, cy, k, color) { this.items.push({ t: "icon", kind, cx, cy, k, color }); }
    hit(kind, section, index, x, y, w, h) { this.items.push({ t: "hit", kind, section, index, x, y, w, h }); }
    text(x, y, s, size, color, weight = 400, align = "left", w = null) {
      const width = w || this.measure(s, size, weight);
      const ax = align === "right" ? x - width : align === "center" ? x - width / 2 : x;
      this.items.push({ t: "text", x: ax, y, w: width, lines: [String(s)], size, weight, color, align, lh: size * 1.3 });
      return width;
    }
    para(x, y, lines, w, size, color, weight = 400, lh = size * 1.38) {
      this.items.push({ t: "text", x, y, w, lines, size, weight, color, align: "left", lh });
    }
    avatar(cx, cy, r, person, on) {
      const c = avatarColor(this.t, person.accountId || person.name);
      this.circle(cx, cy, r, soft(this.t, c, on || this.t.Page));
      this.text(cx, cy - r * 0.42, W.initials(person.name), r * 0.78, c, 700, "center");
    }
    footer(label, page, total) {
      const t = this.t;
      this.rect(M, 856, 8, 8, t.Accent, 2);
      this.text(M + 16, 851, label, 14, t.Text3);
      if (page) this.text(WIDTH - M, 851, `${page} / ${total}`, 14, t.Text3, 400, "right");
    }
  }

  const CARD_TOP = 316, CARD_BOTTOM = 828, CARD_GAP = 20;
  const COLS = [
    { section: "done", title: "Done", icon: "check", c: "Success", ct: "SuccessText" },
    { section: "next", title: "Next", icon: "arrow", c: "Info", ct: "InfoText" },
    { section: "block", title: "Blockers", icon: "block", c: "Critical", ct: "CriticalText" },
  ];

  /**
   * Fits a card's bullets: the largest text that fits, keys as small tags under each bullet; when even 15 doesn't
   * fit, the keys move in front of the text (no tag row); when 12 doesn't fit either, the rest is "+N more".
   */
  function fit(items, w, avail, measure, extra) {
    const tryFit = (size, compact) => {
      const lh = size * 1.38, gap = size * 1.05;
      let need = 0;
      const rows = items.map(it => {
        const text = compact && it.keys.length ? `${it.keys.join(" ")}  ${it.text}` : it.text;
        const lines = wrap(text, w, size, 400, measure);
        const tags = !compact && it.keys.length ? 30 : 0;
        const help = extra && ((it.needs && it.needs.length) || it.by) ? 30 : 0;
        const h = lines.length * lh + tags + help;
        need += h + gap;
        return { it, lines, h, tags: !compact, help: !!help };
      });
      return { size, lh, gap, rows, need: need - gap, compact };
    };
    for (let s = 19; s >= 15; s--) { const f = tryFit(s, false); if (f.need <= avail) return f; }
    for (let s = 17; s >= 12; s--) { const f = tryFit(s, true); if (f.need <= avail) return f; }
    // Still too long at 12: keep what fits, say how many more.
    const f = tryFit(12, true);
    let used = 0, keep = 0;
    for (const r of f.rows) { if (used + r.h + f.gap > avail - 24) break; used += r.h + f.gap; keep++; }
    f.more = f.rows.length - keep;
    f.rows = f.rows.slice(0, keep);
    return f;
  }

  /**
   * One person's slide. slide: a clean slide (week.js); theme: a palette; opts: {measure, edit, page, total, label,
   * week: "15 – 22 Dec", now}.
   */
  function person(slide, theme, opts) {
    const t = theme, o = new Out(t, opts.measure || estimate);
    const edit = !!opts.edit;
    o.rect(0, 0, WIDTH, HEIGHT, t.Page);
    const who = { accountId: slide.accountId, name: slide.name || "Someone" };
    o.avatar(106, 104, 38, who, t.Page);
    o.text(164, 54, who.name, 46, t.Text1, 700);
    o.text(166, 118, `${slide.role || "Dev"}  ·  ${opts.week || ""}`, 19, t.Text2);
    // status
    const st = W.status(slide), risk = st === "At risk";
    const sc = risk ? t.Critical : t.Success, sct = risk ? t.CriticalText : t.SuccessText;
    const tw = o.measure(st, 19, 600), cw = tw + 66;
    o.rect(WIDTH - M - cw, 78, cw, 48, soft(t, sc, t.Page), 24);
    o.circle(WIDTH - M - cw + 26, 102, 6, sc);
    o.text(WIDTH - M - cw + 42, 89, st, 19, sct, 600);
    if (edit) o.hit("status", null, 0, WIDTH - M - cw, 78, cw, 48);
    // the four numbers
    const tl = slide.tiles;
    const mets = [
      ["Delivered", t.Success, tl.delivered, tl.lastWeek == null || tl.lastWeek === tl.delivered ? "" : `${tl.delivered > tl.lastWeek ? "+" : "−"}${Math.abs(tl.delivered - tl.lastWeek)} vs last week`],
      ["In progress", t.Info, tl.inProgress, ""],
      ["Bugs opened", t.Warning, tl.bugs, ""],
      ["Critical bugs", t.Critical, tl.critical, ""],
    ];
    const mw = (WIDTH - 2 * M - 3 * 20) / 4;
    mets.forEach(([label, c, n, delta], i) => {
      const x = M + i * (mw + 20);
      o.rect(x, 172, mw, 120, t.Card, 16, t.Border);
      o.circle(x + 30, 210, 5, c);
      o.text(x + 44, 199, label, 17, t.Text2, 500);
      o.text(x + 28, 228, String(n), 44, n || i < 3 ? t.Text1 : t.Text3, 700);
      if (delta) o.text(x + mw - 26, 255, delta, 15, t.Text3, 500, "right");
    });
    // the three cards
    const cw3 = (WIDTH - 2 * M - 2 * CARD_GAP) / 3;
    COLS.forEach((col, ci) => {
      const x = M + ci * (cw3 + CARD_GAP), items = slide[col.section];
      o.rect(x, CARD_TOP, cw3, CARD_BOTTOM - CARD_TOP, t.Card, 16, t.Border);
      if (edit) o.hit("card", col.section, items.length, x, CARD_TOP, cw3, CARD_BOTTOM - CARD_TOP);
      o.rect(x + 24, CARD_TOP + 22, 40, 40, soft(t, t[col.c]), 12);
      o.icon(col.icon, x + 44, CARD_TOP + 42, 1, t[col.ct]);
      o.text(x + 78, CARD_TOP + 27, col.title, 22, t.Text1, 700);
      if (items.length) {
        o.rect(x + cw3 - 58, CARD_TOP + 28, 34, 26, t.Card2, 13);
        o.text(x + cw3 - 41, CARD_TOP + 33, String(items.length), 14, t.Text2, 600, "center");
      }
      o.rect(x + 24, CARD_TOP + 82, cw3 - 48, 1, t.Border);
      if (edit) {
        o.text(x + 42, CARD_BOTTOM - 40, "+ Add", 15, t.Text3, 600);
        o.hit("add", col.section, items.length, x + 30, CARD_BOTTOM - 48, 90, 32);
      }
      if (!items.length) {
        if (col.section === "block") {
          o.circle(x + cw3 / 2, CARD_TOP + 230, 26, soft(t, t.Success));
          o.icon("check", x + cw3 / 2, CARD_TOP + 230, 1.2, t.SuccessText);
          o.text(x + cw3 / 2, CARD_TOP + 272, "Nothing blocked", 18, t.Text2, 500, "center");
        } else {
          o.text(x + cw3 / 2, CARD_TOP + 230, "Nothing yet", 18, t.Text3, 500, "center");
        }
        return;
      }
      const avail = CARD_BOTTOM - CARD_TOP - 110 - (edit ? 48 : 16);
      const f = fit(items, cw3 - 82, avail, o.measure, col.section === "block");
      let y = CARD_TOP + 106;
      f.rows.forEach((r, j) => {
        const it = r.it;
        if (edit) o.hit("bullet", col.section, j, x + 14, y - 8, cw3 - 28, r.h + 16);
        o.circle(x + 42, y + f.size * 0.68, 4, t[col.c]);
        o.para(x + 58, y, r.lines, cw3 - 82, f.size, t.Text1, 400, f.lh);
        let ky = y + r.lines.length * f.lh + 6, kx = x + 58;
        if (r.tags) for (const key of it.keys) {
          const kw = o.measure(key, 13, 500) + 16;
          if (kx + kw > x + cw3 - 24) break;
          o.rect(kx, ky, kw, 22, t.Card2, 6);
          o.text(kx + 8, ky + 3, key, 13, t.Text2, 500);
          kx += kw + 6;
        }
        if (r.help) {
          if (r.tags && it.keys.length) { ky += 30; kx = x + 58; }
          if (it.needs && it.needs.length) {
            kx += o.text(kx, ky + 3, "Needs", 14, t.Text3, 500) + 8;
            for (const p of it.needs.slice(0, 4)) { o.avatar(kx + 11, ky + 11, 11, p, t.Card); kx += 26; }
          }
          if (it.by) o.text(kx + 8, ky + 3, "by " + W.shortDate(it.by), 14, t.WarningText, 600);
        }
        y += r.h + f.gap;
        if (j < f.rows.length - 1) o.rect(x + 58, y - f.gap / 2, cw3 - 82, 1, t.Border);
      });
      if (f.more) o.text(x + 58, y, `+${f.more} more`, 14, t.Text3, 600);
    });
    o.footer(opts.label || "Weekly Standup", opts.page, opts.total);
    return o.items;
  }

  /** The cover: the date, the week, who's in it, and the team's three totals. */
  function cover(deck, theme, opts) {
    const t = theme, o = new Out(t, opts.measure || estimate);
    o.rect(0, 0, WIDTH, HEIGHT, t.Page);
    o.rect(M, 96, 8, 8, t.Accent, 2);
    o.text(M + 18, 91, "WEEKLY STANDUP", 16, t.AccentText, 700);
    o.text(M - 2, 140, deck.date, 76, t.Text1, 700);
    o.text(M + 2, 240, `Week of ${deck.week}  ·  ${deck.total} slides`, 24, t.Text2);
    deck.people.slice(0, 22).forEach((p, i) => {
      const cx = M + 28 + i * 46;
      o.circle(cx, 360, 25, t.Page);
      o.avatar(cx, 360, 22, p, t.Page);
    });
    o.text(M, 404, `${deck.people.length} people  ·  ${deck.ready} ready`, 18, t.Text2, 500);
    const stats = [
      ["Delivered", deck.delivered, t.Success, deck.lastWeek == null ? "" : `${deck.delivered >= deck.lastWeek ? "+" : "−"}${Math.abs(deck.delivered - deck.lastWeek)} vs last week`],
      ["In progress", deck.inProgress, t.Info, ""],
      ["Blockers", deck.blockers, t.Critical, deck.blockers ? "On the Blockers & help slide" : "Nothing blocked"],
    ];
    const sw = (WIDTH - 2 * M - 2 * 24) / 3;
    stats.forEach(([label, n, c, sub], i) => {
      const x = M + i * (sw + 24), y = 540;
      o.rect(x, y, sw, 220, t.Card, 20, t.Border);
      o.circle(x + 36, y + 48, 6, c);
      o.text(x + 52, y + 36, label, 20, t.Text2, 500);
      o.text(x + 32, y + 82, String(n), 80, t.Text1, 700);
      if (sub) o.text(x + 32, y + 176, sub, 17, t.Text3, 500);
    });
    return o.items;
  }

  /** "Blockers & help needed": rows from everyone's blockers, 4 to a slide (part: which four). */
  function blockers(rows, theme, opts) {
    const t = theme, o = new Out(t, opts.measure || estimate);
    o.rect(0, 0, WIDTH, HEIGHT, t.Page);
    o.text(M - 2, 72, "Blockers & help needed", 46, t.Text1, 700);
    o.text(M, 136, "From everyone's slides. Give each an owner before leaving.", 19, t.Text2);
    const cols = [[M + 32, "Blocker"], [720, "Raised by"], [930, "Needs help from"], [1200, "Owner"], [1400, "Target"]];
    cols.forEach(([x, c]) => o.text(x, 202, c, 15, t.Text3, 600));
    if (!rows.length) {
      o.rect(M, 236, WIDTH - 2 * M, 128, t.Card, 16, t.Border);
      o.text(WIDTH / 2, 286, "Nothing blocked this week", 21, t.Text2, 500, "center");
    }
    let y = 236;
    rows.forEach(r => {
      o.rect(M, y, WIDTH - 2 * M, 128, t.Card, 16, t.Border);
      o.rect(M, y, 6, 128, t.Critical, 3);
      const lines = wrap(r.text, 580, 21, 500, o.measure).slice(0, 2);
      o.para(M + 32, y + 30, lines, 580, 21, t.Text1, 500, 28);
      let kx = M + 32;
      for (const key of r.keys.slice(0, 4)) {
        const kw = o.measure(key, 13, 500) + 16;
        o.rect(kx, y + 34 + lines.length * 28, kw, 24, t.Card2, 6);
        o.text(kx + 8, y + 38 + lines.length * 28, key, 13, t.Text2, 500);
        kx += kw + 6;
      }
      o.avatar(736, y + 64, 16, r.raisedBy, t.Card);
      o.text(760, y + 54, short(r.raisedBy.name, 18), 17, t.Text1);
      let x = 930;
      for (const p of r.needs.slice(0, 3)) { o.avatar(x + 16, y + 64, 16, p, t.Card); x += 38; }
      if (r.needs.length) o.text(x + 4, y + 56, short(r.needs.map(p => first(p.name)).join(", "), 22), 15, t.Text2);
      else o.text(930, y + 54, "—", 17, t.Text3);
      if (r.owner) { o.avatar(1216, y + 64, 16, r.owner, t.Card); o.text(1240, y + 54, short(r.owner.name, 16), 17, t.Text1); }
      else { o.rect(1200, y + 48, 110, 32, t.Card, 8, t.Border); o.text(1255, y + 55, "Assign", 15, t.Text3, 600, "center"); }
      if (r.by) {
        const today = W.shortDate(r.by, opts.now) === "Today";
        o.rect(1400, y + 48, 96, 32, today ? soft(t, t.Warning) : t.Card2, 8);
        o.text(1448, y + 55, W.shortDate(r.by, opts.now), 15, today ? t.WarningText : t.Text1, 600, "center");
      } else o.text(1400, y + 54, "—", 17, t.Text3);
      y += 144;
    });
    o.footer(opts.label || "Weekly Standup", opts.page, opts.total);
    return o.items;
  }

  /** The QA team's shared slide: one row per person, Done and Next side by side, 4 people to a slide. */
  function qa(slides, theme, opts) {
    const t = theme, o = new Out(t, opts.measure || estimate);
    o.rect(0, 0, WIDTH, HEIGHT, t.Page);
    o.text(M - 2, 72, "QA Team", 46, t.Text1, 700);
    o.text(M, 136, slides.map(s => s.name).join("  ·  "), 19, t.Text2);
    o.rect(M, 184, WIDTH - 2 * M, 640, t.Card, 16, t.Border);
    const cx = [M + 32, 400, 1000];
    o.rect(cx[1], 208, 28, 28, soft(t, t.Success), 8); o.icon("check", cx[1] + 14, 222, 0.7, t.SuccessText);
    o.text(cx[1] + 40, 208, "Done", 19, t.Text1, 700);
    o.rect(cx[2], 208, 28, 28, soft(t, t.Info), 8); o.icon("arrow", cx[2] + 14, 222, 0.7, t.InfoText);
    o.text(cx[2] + 40, 208, "Next", 19, t.Text1, 700);
    const rowH = (824 - 256) / Math.max(1, slides.length);
    slides.forEach((s, i) => {
      const y = 256 + i * rowH;
      if (i) o.rect(cx[0], y - 8, WIDTH - 2 * M - 64, 1, t.Border);
      o.avatar(cx[0] + 18, y + 18, 18, s, t.Card);
      o.text(cx[0] + 46, y + 6, short(s.name, 18), 18, t.Text1, 600);
      for (const [k, x, w] of [["done", cx[1], 560], ["next", cx[2], 460]]) {
        let size = 15, lines;
        const bullets = s[k].map(b => b.text);
        for (; size >= 11; size--) {
          lines = bullets.map(b => wrap(b, w - 20, size, 400, o.measure));
          if (lines.flat().length * size * 1.35 <= rowH - 20) break;
        }
        let yy = y + 4;
        lines.forEach(ls => {
          if (yy + ls.length * size * 1.35 > y + rowH - 12) return;
          o.circle(x + 5, yy + size * 0.68, 3, t.Text3);
          o.para(x + 18, yy, ls, w - 20, size, t.Text1, 400, size * 1.35);
          yy += ls.length * size * 1.35 + 4;
        });
      }
    });
    o.footer(opts.label || "Weekly Standup", opts.page, opts.total);
    return o.items;
  }

  const short = (s, n) => (s.length > n ? s.slice(0, n - 1) + "…" : s);
  /** "Souheir" from "Souheir Al Jammal"; a title keeps the name after it ("Dr. Ahmad"). */
  const first = name => { const w = String(name || "").split(/\s+/).filter(Boolean); return /^(dr|prof|eng|mr|mrs|ms)\.?$/i.test(w[0] || "") && w[1] ? `${w[0]} ${w[1]}` : (w[0] || ""); };

  return { WIDTH, HEIGHT, FONT, person, cover, blockers, qa, wrap, estimate, soft, blend, fit };
});
