// Reads a track's title, artist and embedded cover from the start of its file: ID3v2 (mp3, some aac/wav) and FLAC.
// Other formats answer nothing and the widget falls back to the file name and the coloured letter tile.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.MusicTags = make();
})(typeof self !== "undefined" ? self : this, function () {
  const MAX = 4 * 1024 * 1024;

  /**
   * How many bytes from the start of the file hold the tags, judged from what has been read so far (at least 10
   * bytes). 0: no tags to read. For FLAC the answer grows as more block headers arrive, until the last one.
   */
  function tagLength(head) {
    if (head.length >= 10 && head[0] === 0x49 && head[1] === 0x44 && head[2] === 0x33) // "ID3"
      return Math.min(MAX, 10 + syncsafe(head, 6) + (head[5] & 0x10 ? 10 : 0));
    if (head.length >= 4 && head[0] === 0x66 && head[1] === 0x4c && head[2] === 0x61 && head[3] === 0x43) { // "fLaC"
      let o = 4;
      while (o + 4 <= head.length) {
        const end = o + 4 + u24(head, o + 1);
        if (head[o] & 0x80) return Math.min(MAX, end);
        o = end;
      }
      return Math.min(MAX, Math.max(o + 4, head.length + 1)); // need the next block header
    }
    return 0;
  }

  /** Parses the bytes tagLength asked for. Answers {title, artist, picture: {mime, bytes} | null}, any field may be empty. */
  function parse(b) {
    if (b.length >= 10 && b[0] === 0x49 && b[1] === 0x44 && b[2] === 0x33) return id3(b);
    if (b.length >= 4 && b[0] === 0x66 && b[1] === 0x4c && b[2] === 0x61 && b[3] === 0x43) return flac(b);
    return { title: "", artist: "", picture: null };
  }

  const syncsafe = (b, o) => (b[o] & 0x7f) << 21 | (b[o + 1] & 0x7f) << 14 | (b[o + 2] & 0x7f) << 7 | (b[o + 3] & 0x7f);
  const u32 = (b, o) => (b[o] << 24 >>> 0) + (b[o + 1] << 16) + (b[o + 2] << 8) + b[o + 3];
  const u24 = (b, o) => (b[o] << 16) + (b[o + 1] << 8) + b[o + 2];
  const le32 = (b, o) => b[o] + (b[o + 1] << 8) + (b[o + 2] << 16) + (b[o + 3] << 24 >>> 0);
  const ascii = (b, o, n) => String.fromCharCode(...b.subarray(o, o + n));
  const unsync = b => { // ID3 unsynchronisation: every FF 00 was written for FF.
    const out = new Uint8Array(b.length); let n = 0;
    for (let i = 0; i < b.length; i++) { out[n++] = b[i]; if (b[i] === 0xff && b[i + 1] === 0x00) i++; }
    return out.subarray(0, n);
  };

  function decode(enc, b) {
    const label = enc === 0 ? "latin1" : enc === 1 ? "utf-16" : enc === 2 ? "utf-16be" : "utf-8";
    return new TextDecoder(label).decode(b).replace(/\0+$/, "").split("\0")[0].trim();
  }

  // Where the text ends: one zero byte (latin1/utf-8) or two aligned ones (utf-16).
  function textEnd(b, o, enc) {
    if (enc === 1 || enc === 2) { for (let i = o; i + 1 < b.length; i += 2) if (b[i] === 0 && b[i + 1] === 0) return [i, i + 2]; return [b.length, b.length]; }
    const i = b.indexOf(0, o); return i < 0 ? [b.length, b.length] : [i, i + 1];
  }

  function id3(all) {
    const v = all[3], flags = all[5];
    const size = Math.min(all.length - 10, syncsafe(all, 6));
    let b = all.subarray(10, 10 + size);
    if (v < 4 && flags & 0x80) b = unsync(b);
    let o = 0;
    if (flags & 0x40) o = v === 4 ? syncsafe(b, 0) : u32(b, 0) + 4; // extended header
    const out = { title: "", artist: "", picture: null };
    const idLen = v === 2 ? 3 : 4, headLen = v === 2 ? 6 : 10;
    while (o + headLen <= b.length) {
      const id = ascii(b, o, idLen);
      if (!/^[A-Z0-9]+$/.test(id)) break; // padding
      const len = v === 2 ? u24(b, o + 3) : v === 4 ? syncsafe(b, o + 4) : u32(b, o + 4);
      let body = b.subarray(o + headLen, o + headLen + len);
      if (v === 4 && b[o + 9] & 0x02) body = unsync(body);
      o += headLen + len;
      if (body.length === 0) continue;
      if ((id === "TIT2" || id === "TT2") && !out.title) out.title = decode(body[0], body.subarray(1));
      else if ((id === "TPE1" || id === "TP1") && !out.artist) out.artist = decode(body[0], body.subarray(1));
      else if ((id === "APIC" || id === "PIC") && !out.picture) {
        const enc = body[0];
        let p = 1, mime;
        if (id === "PIC") { const f = ascii(body, 1, 3).toLowerCase(); mime = f === "png" ? "image/png" : "image/jpeg"; p = 4; }
        else { const e = body.indexOf(0, 1); mime = ascii(body, 1, e - 1) || "image/jpeg"; p = e + 1; if (!mime.includes("/")) mime = "image/" + mime.toLowerCase(); }
        p += 1; // picture type
        p = textEnd(body, p, enc)[1]; // description
        if (p < body.length) out.picture = { mime, bytes: body.slice(p) };
      }
    }
    return out;
  }

  function flac(b) {
    const out = { title: "", artist: "", picture: null };
    let o = 4;
    while (o + 4 <= b.length) {
      const last = b[o] & 0x80, type = b[o] & 0x7f, len = u24(b, o + 1);
      const body = b.subarray(o + 4, o + 4 + len);
      o += 4 + len;
      if (type === 4) { // VORBIS_COMMENT
        let p = 4 + le32(body, 0);
        const n = le32(body, p); p += 4;
        for (let i = 0; i < n && p + 4 <= body.length; i++) {
          const l = le32(body, p); p += 4;
          const s = new TextDecoder("utf-8").decode(body.subarray(p, p + l)); p += l;
          const eq = s.indexOf("="), key = s.slice(0, eq).toUpperCase(), val = s.slice(eq + 1).trim();
          if (key === "TITLE" && !out.title) out.title = val;
          if (key === "ARTIST" && !out.artist) out.artist = val;
        }
      } else if (type === 6 && !out.picture && body.length >= 32) { // PICTURE
        let p = 4;
        const ml = u32(body, p); p += 4;
        const mime = ascii(body, p, ml); p += ml;
        p += 4 + u32(body, p); // description
        p += 16; // width, height, depth, colours
        const dl = u32(body, p); p += 4;
        if (p + dl <= body.length) out.picture = { mime: mime || "image/jpeg", bytes: body.slice(p, p + dl) };
      }
      if (last) break;
    }
    return out;
  }

  /** Reads the tags of the file at url, fetching only its start. Never throws: a file it can't read has no tags. */
  async function read(url) {
    try {
      const res = await fetch(url);
      if (!res.ok || !res.body) return null;
      const reader = res.body.getReader();
      const chunks = []; let have = 0, want = 10;
      while (have < want) {
        const { done, value } = await reader.read();
        if (done) break;
        chunks.push(value); have += value.length;
        if (have >= 10) { want = tagLength(join(chunks, have)); if (want === 0) break; }
      }
      reader.cancel().catch(() => {});
      return want === 0 || have < 10 ? null : parse(join(chunks, have));
    } catch { return null; }
  }

  function join(chunks, n) {
    if (chunks.length === 1) return chunks[0];
    const out = new Uint8Array(n); let o = 0;
    for (const c of chunks) { out.set(c, o); o += c.length; }
    chunks.length = 0; chunks.push(out);
    return out;
  }

  return { tagLength, parse, read };
});
