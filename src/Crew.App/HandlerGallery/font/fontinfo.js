// What a font file says about itself: family, style, version, designer, glyph count. Reads TrueType and OpenType
// files (and the first font of a collection) from their table directory: the name table and maxp. WOFF and WOFF2 are
// compressed, so nothing is read from them (the viewer still shows the font). Pure: tested with node --test.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.FontInfo = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const NAMES = { 0: "copyright", 1: "family", 2: "subfamily", 4: "fullName", 5: "version", 8: "manufacturer", 9: "designer", 13: "license", 16: "typoFamily", 17: "typoSubfamily" };

  const tag = (v, o) => String.fromCharCode(v.getUint8(o), v.getUint8(o + 1), v.getUint8(o + 2), v.getUint8(o + 3));

  function utf16be(v, o, len) {
    let s = "";
    for (let i = 0; i + 1 < len; i += 2) s += String.fromCharCode(v.getUint16(o + i));
    return s;
  }

  function latin1(v, o, len) {
    let s = "";
    for (let i = 0; i < len; i++) s += String.fromCharCode(v.getUint8(o + i));
    return s;
  }

  /** The table records of the font at `at`: {tag: {offset, length}}. */
  function tables(v, at) {
    const n = v.getUint16(at + 4);
    const out = {};
    for (let i = 0; i < n; i++) {
      const r = at + 12 + i * 16;
      if (r + 16 > v.byteLength) break;
      out[tag(v, r)] = { offset: v.getUint32(r + 8), length: v.getUint32(r + 12) };
    }
    return out;
  }

  /** The name table's strings by name, preferring Windows English (US), then any Windows Unicode, then Mac Roman. */
  function names(v, t) {
    const base = t.offset;
    const count = v.getUint16(base + 2);
    const strings = base + v.getUint16(base + 4);
    const best = {};
    for (let i = 0; i < count; i++) {
      const r = base + 6 + i * 12;
      if (r + 12 > v.byteLength) break;
      const platform = v.getUint16(r), encoding = v.getUint16(r + 2), language = v.getUint16(r + 4);
      const key = NAMES[v.getUint16(r + 6)];
      const len = v.getUint16(r + 8), off = strings + v.getUint16(r + 10);
      if (!key || off + len > v.byteLength) continue;
      let rank, text;
      if (platform === 3 && (encoding === 1 || encoding === 10)) {
        rank = language === 0x409 ? 3 : 2;
        text = utf16be(v, off, len);
      } else if (platform === 0) {
        rank = 2;
        text = utf16be(v, off, len);
      } else if (platform === 1 && encoding === 0) {
        rank = 1;
        text = latin1(v, off, len);
      } else continue;
      text = text.replace(/\0+$/, "").trim();
      if (text && (!best[key] || best[key].rank < rank)) best[key] = { rank, text };
    }
    const out = {};
    for (const k of Object.keys(best)) out[k] = best[k].text;
    return out;
  }

  /**
   * Reads a font file. Returns {format, family, style, fullName, version, designer, manufacturer, copyright, license,
   * glyphs, fonts} with what it found (missing fields left out), or {format} alone for WOFF/WOFF2 and unknown data.
   */
  function read(buf) {
    const bytes = buf instanceof Uint8Array ? buf : new Uint8Array(buf);
    const v = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    if (v.byteLength < 12) return { format: "" };
    const sig = tag(v, 0);
    if (sig === "wOFF") return { format: "WOFF" };
    if (sig === "wOF2") return { format: "WOFF2" };
    let at = 0, fonts = 1, format;
    if (sig === "ttcf") {
      fonts = v.getUint32(8);
      at = v.getUint32(12);
      format = "Font collection";
      if (at + 12 > v.byteLength) return { format };
    }
    const version = v.getUint32(at);
    if (!format) {
      if (version === 0x00010000 || sig === "true") format = "TrueType";
      else if (sig === "OTTO") format = "OpenType";
      else return { format: "" };
    }
    const out = { format };
    if (fonts > 1) out.fonts = fonts;
    try {
      const t = tables(v, at);
      if (t.name) {
        const n = names(v, t.name);
        const family = n.typoFamily || n.family;
        const style = n.typoSubfamily || n.subfamily;
        if (family) out.family = family;
        if (style) out.style = style;
        for (const k of ["fullName", "designer", "manufacturer", "copyright", "license"]) if (n[k]) out[k] = n[k];
        if (n.version) out.version = n.version.replace(/^Version\s+/i, "");
      }
      if (t.maxp && t.maxp.offset + 6 <= v.byteLength) out.glyphs = v.getUint16(t.maxp.offset + 4);
    } catch {
      // A damaged table: keep what was read.
    }
    return out;
  }

  return { read };
});
