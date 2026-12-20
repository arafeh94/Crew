// The archive viewer's logic, without the page: a ZIP file's list of entries read straight from its central directory
// (ZIP64 and archives with data before them included; nothing is unpacked), and that list as a folder tree.
// Loaded by index.html (window.ZipDir) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.ZipDir = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  // Code page 437, the names' encoding when an entry doesn't say UTF-8: characters 0x80–0xFF.
  const CP437 = "ÇüéâäàåçêëèïîìÄÅÉæÆôöòûùÿÖÜ¢£¥₧ƒáíóúñÑªº¿⌐¬½¼¡«»░▒▓│┤╡╢╖╕╣║╗╝╜╛┐└┴┬├─┼╞╟╚╔╩╦╠═╬╧╨╤╥╙╘╒╓╫╪┘┌█▄▌▐▀αßΓπΣσµτΦΘΩδ∞φε∩≡±≥≤⌠⌡÷≈°∙·√ⁿ²■\u00a0";

  const EOCD = 0x06054b50, LOC64 = 0x07064b50, EOCD64 = 0x06064b50, CEN = 0x02014b50;
  const MAX32 = 0xffffffff, MAX16 = 0xffff;

  function decodeName(bytes, utf8) {
    if (typeof TextDecoder !== "undefined") {
      try { return new TextDecoder("utf-8", { fatal: !utf8 }).decode(bytes); } catch { /* not UTF-8: CP437 below */ }
    }
    let s = "";
    for (const b of bytes) s += b < 0x80 ? String.fromCharCode(b) : CP437[b - 0x80];
    return s;
  }

  /** An MS-DOS date and time → "YYYY-MM-DD HH:MM" ("" when not a real date). */
  function dosTime(date, time) {
    const y = ((date >> 9) & 0x7f) + 1980, mo = (date >> 5) & 0xf, d = date & 0x1f;
    if (!date || mo < 1 || mo > 12 || d < 1) return "";
    const h = (time >> 11) & 0x1f, mi = (time >> 5) & 0x3f;
    const p = (n) => String(n).padStart(2, "0");
    return `${y}-${p(mo)}-${p(d)} ${p(h)}:${p(mi)}`;
  }

  /**
   * An archive's bytes (ArrayBuffer or typed array) → { entries: [{ name, dir, size, csize, method, encrypted, modified }],
   * comment, zip64, truncated }. Throws when it finds no ZIP directory.
   */
  function read(data) {
    const u8 = data instanceof Uint8Array ? data : new Uint8Array(data.buffer ? data.buffer : data, data.byteOffset || 0, data.byteLength);
    const dv = new DataView(u8.buffer, u8.byteOffset, u8.byteLength);
    const len = u8.byteLength;
    const u16 = (p) => dv.getUint16(p, true), u32 = (p) => dv.getUint32(p, true);
    const u64 = (p) => u32(p + 4) * 4294967296 + u32(p);

    // The end-of-directory record: the last one whose comment ends at the end of the file (else the last one found).
    let end = -1;
    for (let p = len - 22; p >= Math.max(0, len - 22 - 65535); p--) {
      if (u32(p) !== EOCD) continue;
      if (p + 22 + u16(p + 20) === len) { end = p; break; }
      if (end < 0) end = p;
    }
    if (end < 0) throw new Error("This file isn't a ZIP archive, or its end is missing.");

    let total = u16(end + 10), cdSize = u32(end + 12), cdOffset = u32(end + 16);
    const comment = decodeName(u8.subarray(end + 22, Math.min(len, end + 22 + u16(end + 20))), true);
    let zip64 = false;
    if ((total === MAX16 || cdSize === MAX32 || cdOffset === MAX32) && end >= 20 && u32(end - 20) === LOC64) {
      const at = u64(end - 20 + 8);
      if (at + 56 <= len && u32(at) === EOCD64) {
        zip64 = true;
        total = u64(at + 32);
        cdSize = u64(at + 40);
        cdOffset = u64(at + 48);
      }
    }
    // Data before the archive (a self-extracting stub): the directory sits just before its end record.
    let shift = 0;
    if (!(cdOffset + 4 <= len && u32(cdOffset) === CEN) && total > 0) {
      const dirEnd = zip64 ? end - 20 - 56 : end;
      shift = dirEnd - cdSize - cdOffset;
      if (!(cdOffset + shift >= 0 && cdOffset + shift + 4 <= len && u32(cdOffset + shift) === CEN)) {
        throw new Error("This archive's file list is damaged.");
      }
    }

    const entries = [];
    let p = cdOffset + shift, truncated = false;
    for (let i = 0; i < total; i++) {
      if (p + 46 > len || u32(p) !== CEN) { truncated = true; break; }
      const flags = u16(p + 8), method = u16(p + 10), time = u16(p + 12), date = u16(p + 14);
      let csize = u32(p + 20), size = u32(p + 24);
      const nameLen = u16(p + 28), extraLen = u16(p + 30), commentLen = u16(p + 32);
      const madeBy = u16(p + 4) >> 8, ext = u32(p + 38);
      if (p + 46 + nameLen + extraLen > len) { truncated = true; break; }
      let name = decodeName(u8.subarray(p + 46, p + 46 + nameLen), (flags & 0x800) !== 0);
      // Extra fields: ZIP64 sizes, and Info-ZIP's UTF-8 name.
      for (let q = p + 46 + nameLen, stop = q + extraLen; q + 4 <= stop;) {
        const id = u16(q), sz = u16(q + 2), body = q + 4;
        if (id === 0x0001) {
          let r = body;
          if (size === MAX32 && r + 8 <= body + sz) { size = u64(r); r += 8; }
          if (csize === MAX32 && r + 8 <= body + sz) { csize = u64(r); r += 8; }
        } else if (id === 0x7075 && sz > 5) {
          name = decodeName(u8.subarray(body + 5, body + sz), true);
        }
        q = body + sz;
      }
      const unixDir = madeBy === 3 && ((ext >>> 16) & 0o170000) === 0o040000;
      const dir = /[\\/]$/.test(name) || unixDir || ((ext & 0x10) !== 0 && size === 0 && madeBy === 0);
      entries.push({ name, dir, size, csize, method, encrypted: (flags & 1) !== 0, modified: dosTime(date, time) });
      p += 46 + nameLen + extraLen + commentLen;
    }
    return { entries, comment, zip64, truncated };
  }

  const collator = typeof Intl !== "undefined" ? new Intl.Collator(undefined, { numeric: true, sensitivity: "base" }) : null;
  const byName = (a, b) => (collator ? collator.compare(a.name, b.name) : a.name < b.name ? -1 : a.name > b.name ? 1 : 0);

  /**
   * Entries → a folder tree: { name, dir: true, children, size, csize, files, modified } with files as
   * { name, dir: false, size, csize, encrypted, modified, path }. Folders first, then names in natural order.
   */
  function tree(entries) {
    const root = { name: "", dir: true, children: [], size: 0, csize: 0, files: 0, modified: "", path: "" };
    const folders = new Map([["", root]]);
    const folder = (path) => {
      if (folders.has(path)) return folders.get(path);
      const cut = path.lastIndexOf("/");
      const parent = folder(cut < 0 ? "" : path.slice(0, cut));
      const f = { name: path.slice(cut + 1), dir: true, children: [], size: 0, csize: 0, files: 0, modified: "", path };
      parent.children.push(f);
      folders.set(path, f);
      return f;
    };
    for (const e of entries) {
      const path = e.name.replace(/\\/g, "/").replace(/^(\.\/|\/)+/, "").split("/").filter((s) => s && s !== ".").join("/");
      if (!path) continue;
      if (e.dir) {
        const f = folder(path);
        f.modified = e.modified;
        continue;
      }
      const cut = path.lastIndexOf("/");
      const parent = folder(cut < 0 ? "" : path.slice(0, cut));
      parent.children.push({ name: path.slice(cut + 1), dir: false, size: e.size, csize: e.csize, encrypted: e.encrypted, modified: e.modified, path });
    }
    (function total(f) {
      f.size = 0; f.csize = 0; f.files = 0;
      for (const c of f.children) {
        if (c.dir) total(c);
        f.size += c.size;
        f.csize += c.csize;
        f.files += c.dir ? c.files : 1;
      }
      f.children.sort((a, b) => (a.dir !== b.dir ? (a.dir ? -1 : 1) : byName(a, b)));
    })(root);
    return root;
  }

  return { read, tree, dosTime, decodeName, CP437 };
});
