// ZIP for the design viewers: .figcraft and .fig files are ZIP archives. It reads an entry's bytes (stored or deflated)
// and writes the archive again with one entry's bytes replaced, every other entry copied byte for byte (its header,
// data and data descriptor) and the central directory kept as it was apart from the offsets and the replaced entry's
// sizes and CRC. Deflate and inflate are the browser's CompressionStream / DecompressionStream ("deflate-raw"), which
// node has too. Loaded by the pages (window.CrewZip) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.CrewZip = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const LOC = 0x04034b50, CEN = 0x02014b50, EOCD = 0x06054b50, LOC64 = 0x07064b50;

  /**
   * The most one entry unpacks to (a design's document, its canvas, a picture): checked against what the archive says
   * and again while it unpacks, so a small file that unpacks to gigabytes stops at the limit instead of filling memory.
   */
  const MAX_ENTRY = 256 * 1024 * 1024;
  const tooBig = (limit = MAX_ENTRY) => Object.assign(new Error(`This file unpacks to more than ${Math.round(limit / 1048576)} MB: too big to show here.`), { code: "tooBig" });

  const u8of = (data) => (data instanceof Uint8Array ? data : new Uint8Array(data.buffer ? data.buffer : data, data.byteOffset || 0, data.byteLength));

  let CRC_TABLE = null;
  /** CRC-32 of bytes, as ZIP stores it. */
  function crc32(bytes) {
    if (!CRC_TABLE) {
      CRC_TABLE = new Uint32Array(256);
      for (let n = 0; n < 256; n++) {
        let c = n;
        for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
        CRC_TABLE[n] = c >>> 0;
      }
    }
    let c = 0xffffffff;
    for (let i = 0; i < bytes.length; i++) c = CRC_TABLE[(c ^ bytes[i]) & 0xff] ^ (c >>> 8);
    return (c ^ 0xffffffff) >>> 0;
  }

  /** True when the bytes start like a ZIP archive (a local file header). */
  const isZip = (data) => {
    const b = u8of(data);
    return b.length >= 4 && b[0] === 0x50 && b[1] === 0x4b && b[2] === 0x03 && b[3] === 0x04;
  };

  const MAX32 = 0xffffffff;

  /**
   * The ZIP64 fields of an extra block (id 0x0001): which of the 32-bit fields they stand for, in their order, and
   * where each 8-byte value sits. `wants` lists the fields whose 32-bit value is 0xFFFFFFFF ("size", "csize", "local").
   */
  function zip64Fields(dv, start, length, wants) {
    const out = {};
    for (let q = start; q + 4 <= start + length;) {
      const id = dv.getUint16(q, true), sz = dv.getUint16(q + 2, true);
      if (id === 0x0001) {
        let r = q + 4;
        for (const w of wants) {
          if (r + 8 > q + 4 + sz) break;
          out[w] = r;
          r += 8;
        }
        return out;
      }
      q += 4 + sz;
    }
    return out;
  }
  const get64 = (dv, p) => dv.getUint32(p + 4, true) * 4294967296 + dv.getUint32(p, true);
  function set64(dv, p, v) {
    dv.setUint32(p, v % 4294967296, true);
    dv.setUint32(p + 4, Math.floor(v / 4294967296), true);
  }

  /**
   * The archive's directory: { entries: [{ name, method, flags, crc, csize, size, local, data, cen, cenLength }], cd,
   * cdSize, eocd }. local is the entry's local header's offset, data its bytes' offset, cen its central record's. Sizes
   * and offsets kept in ZIP64 extra fields (as FigCraft writes them) are read from there.
   */
  function directory(data) {
    const b = u8of(data);
    const dv = new DataView(b.buffer, b.byteOffset, b.byteLength);
    const u16 = (p) => dv.getUint16(p, true), u32 = (p) => dv.getUint32(p, true);
    let end = -1;
    for (let p = b.length - 22; p >= Math.max(0, b.length - 22 - 65535); p--) {
      if (u32(p) === EOCD && p + 22 + u16(p + 20) <= b.length) { end = p; break; }
    }
    if (end < 0) throw new Error("This file isn't a ZIP archive, or its end is missing.");
    if (end >= 20 && u32(end - 20) === LOC64) throw new Error("ZIP64 archives over 4 GB aren't supported.");
    const total = u16(end + 10), cdSize = u32(end + 12), cd = u32(end + 16);
    const entries = [];
    const dec = typeof TextDecoder !== "undefined" ? new TextDecoder("utf-8") : null;
    for (let i = 0, p = cd; i < total; i++) {
      if (p + 46 > b.length || u32(p) !== CEN) throw new Error("This archive's file list is damaged.");
      const flags = u16(p + 8), method = u16(p + 10), crc = u32(p + 16);
      let csize = u32(p + 20), size = u32(p + 24), local = u32(p + 42);
      const nameLen = u16(p + 28), extraLen = u16(p + 30), commentLen = u16(p + 32);
      const wants = [];
      if (size === MAX32) wants.push("size");
      if (csize === MAX32) wants.push("csize");
      if (local === MAX32) wants.push("local");
      const z = wants.length ? zip64Fields(dv, p + 46 + nameLen, extraLen, wants) : {};
      if (z.size != null) size = get64(dv, z.size);
      if (z.csize != null) csize = get64(dv, z.csize);
      if (z.local != null) local = get64(dv, z.local);
      const nameBytes = b.subarray(p + 46, p + 46 + nameLen);
      const name = dec ? dec.decode(nameBytes) : String.fromCharCode(...nameBytes);
      if (local + 30 > b.length || u32(local) !== LOC) throw new Error(`The entry ${name} is damaged.`);
      const dataAt = local + 30 + u16(local + 26) + u16(local + 28);
      const cenLength = 46 + nameLen + extraLen + commentLen;
      entries.push({ name, method, flags, crc, csize, size, local, data: dataAt, cen: p, cenLength, nameLen, extraLen });
      p += cenLength;
    }
    return { entries, cd, cdSize, eocd: end };
  }

  /** Bytes through a (de)compression stream, read in chunks and counted: past `limit`, it stops and throws. */
  async function pipe(bytes, stream, limit) {
    const reader = new Blob([bytes]).stream().pipeThrough(stream).getReader();
    const parts = [];
    let total = 0;
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      total += value.length;
      if (total > limit) {
        reader.cancel().catch(() => {});
        throw tooBig(limit);
      }
      parts.push(value);
    }
    if (parts.length === 1 && parts[0].byteOffset === 0 && parts[0].byteLength === parts[0].buffer.byteLength) return parts[0];
    const out = new Uint8Array(total);
    let at = 0;
    for (const p of parts) { out.set(p, at); at += p.length; }
    return out;
  }

  /** Raw deflate (async). */
  const deflate = (bytes) => pipe(bytes, new CompressionStream("deflate-raw"), Infinity);
  /** Raw inflate (async), at most `limit` bytes out (MAX_ENTRY). */
  const inflate = (bytes, limit) => pipe(bytes, new DecompressionStream("deflate-raw"), limit == null ? MAX_ENTRY : limit);

  /** An entry's bytes, unpacked (null when the archive has no such entry); at most `limit` bytes (MAX_ENTRY). */
  async function read(data, name, dir, limit = MAX_ENTRY) {
    const b = u8of(data);
    const d = dir || directory(b);
    const e = typeof name === "string" ? d.entries.find((x) => x.name === name) : name;
    if (!e) return null;
    if (e.flags & 1) throw new Error(`${e.name} is encrypted.`);
    if (e.size > limit || e.csize > limit) throw tooBig(limit);
    const raw = b.subarray(e.data, e.data + e.csize);
    if (e.method === 0) return raw.slice();
    if (e.method === 8) return inflate(raw, limit);
    throw new Error(`${e.name} is packed in a way this viewer can't read (method ${e.method}).`);
  }

  /** The names of the entries, in the archive's order. */
  const names = (data) => directory(data).entries.map((e) => e.name);

  /**
   * The archive with one entry's bytes replaced by `content` (deflated when the entry was, else stored). Every other
   * entry is copied as it was, byte for byte; the central directory keeps its records apart from the offsets, and the
   * end record its comment. Throws when the archive has no such entry.
   */
  async function replace(data, name, content, opts) {
    const b = u8of(data);
    const d = directory(b);
    const target = d.entries.find((e) => e.name === name);
    if (!target) throw new Error(`The archive has no ${name}.`);
    const body = u8of(content);
    const packed = target.method === 8 ? await ((opts && opts.deflate) || deflate)(body) : body;
    const method = target.method === 8 ? 8 : 0;
    const crc = crc32(body);

    // Each entry's span: from its local header to the next one's (or the directory).
    const byOffset = d.entries.slice().sort((x, y) => x.local - y.local);
    const spanEnd = new Map();
    byOffset.forEach((e, i) => spanEnd.set(e, i + 1 < byOffset.length ? byOffset[i + 1].local : d.cd));
    const firstLocal = byOffset.length ? byOffset[0].local : d.cd;

    const parts = [];
    let size = 0;
    const push = (u) => { parts.push(u); size += u.length; };
    if (firstLocal > 0) push(b.subarray(0, firstLocal)); // data before the first entry (a stub), kept
    const newLocal = new Map();
    for (const e of byOffset) {
      newLocal.set(e, size);
      if (e !== target) {
        push(b.subarray(e.local, spanEnd.get(e)));
        continue;
      }
      // The replaced entry: its own local header with the new sizes and CRC (no data descriptor), then its bytes.
      const head = b.slice(e.local, e.data);
      const hv = new DataView(head.buffer);
      hv.setUint16(6, hv.getUint16(6, true) & ~0x0008, true);
      hv.setUint16(8, method, true);
      hv.setUint32(14, crc, true);
      // Sizes kept in a ZIP64 extra field (the 32-bit ones say 0xFFFFFFFF) are written there.
      const lz = hv.getUint32(22, true) === MAX32 || hv.getUint32(18, true) === MAX32
        ? zip64Fields(hv, 30 + hv.getUint16(26, true), hv.getUint16(28, true), ["size", "csize"]) : {};
      if (lz.size != null) set64(hv, lz.size, body.length); else hv.setUint32(22, body.length, true);
      if (lz.csize != null) set64(hv, lz.csize, packed.length); else hv.setUint32(18, packed.length, true);
      push(head);
      push(packed);
    }
    // Whatever sat between the last entry and the directory stays (spanEnd already covered it).
    const cdStart = size;
    for (const e of d.entries) {
      const rec = b.slice(e.cen, e.cen + e.cenLength);
      const rv = new DataView(rec.buffer);
      const wants = [];
      if (rv.getUint32(24, true) === MAX32) wants.push("size");
      if (rv.getUint32(20, true) === MAX32) wants.push("csize");
      if (rv.getUint32(42, true) === MAX32) wants.push("local");
      const cz = wants.length ? zip64Fields(rv, 46 + e.nameLen, e.extraLen, wants) : {};
      if (cz.local != null) set64(rv, cz.local, newLocal.get(e)); else rv.setUint32(42, newLocal.get(e), true);
      if (e === target) {
        rv.setUint16(8, rv.getUint16(8, true) & ~0x0008, true);
        rv.setUint16(10, method, true);
        rv.setUint32(16, crc, true);
        if (cz.csize != null) set64(rv, cz.csize, packed.length); else rv.setUint32(20, packed.length, true);
        if (cz.size != null) set64(rv, cz.size, body.length); else rv.setUint32(24, body.length, true);
      }
      push(rec);
    }
    const cdSize = size - cdStart;
    const eocd = b.slice(d.eocd);
    const ev = new DataView(eocd.buffer);
    ev.setUint32(12, cdSize, true);
    ev.setUint32(16, cdStart, true);
    push(eocd);

    const out = new Uint8Array(size);
    let at = 0;
    for (const p of parts) { out.set(p, at); at += p.length; }
    return out;
  }

  return { crc32, isZip, directory, read, names, replace, deflate, inflate, MAX_ENTRY };
});
