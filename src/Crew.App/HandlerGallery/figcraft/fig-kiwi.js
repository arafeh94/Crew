// Figma's file container for the design viewer. A .fig is a ZIP (canvas.fig, meta.json, images/<sha1>, thumbnail.png)
// or, from older Figma, canvas.fig alone. canvas.fig is "fig-kiwi", a version (u32) and chunks ([u32 length][bytes]):
// the first is the Kiwi schema, the second the document (a Message whose nodeChanges are the layers), each
// deflate-raw or Zstandard (Figma's newer files). Kiwi is Evan Wallace's binary format (github.com/evanw/kiwi): the
// schema is read here and the data decoded by walking it, with no generated code (no eval, no new Function).
// Loaded by the Figma viewer page (window.CrewFigKiwi) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("../_shared/design/design-zip.js"), require("../_shared/vendor/fzstd.min.js"));
  else root.CrewFigKiwi = make(root.CrewZip, root.fzstd);
})(typeof self !== "undefined" ? self : this, function (Zip, fzstd) {
  "use strict";

  const MAGIC = "fig-kiwi";
  const TYPES = ["bool", "byte", "int", "uint", "float", "string", "int64", "uint64"];
  const KINDS = ["ENUM", "STRUCT", "MESSAGE"];

  // Limits on what a file may make the viewer build: a small file must not turn into millions of objects or gigabytes.
  /** The most a chunk unpacks to (zstd or deflate), as for a ZIP entry. */
  const MAX_UNPACKED = 256 * 1024 * 1024;
  /**
   * What decoding may build, weighed by what it costs in memory (a unit is about 8 bytes of heap): an object or a list
   * WEIGH_OBJECT, a field or a list's item 1, a list of bytes 1 per 8 of them. While it reads, what it has built may not
   * pass BUDGET_MIN and BUDGET_PER_BYTE units per byte read so far, nor BUDGET_MAX in all (about 300 MB of heap).
   * Figma-shaped data needs about 1.1 per byte (the tests measure it); data made of empty objects needs 9 per byte, so
   * a file of them stops after a few MB, whatever it unpacks to.
   */
  const WEIGH_OBJECT = 8;
  const BUDGET_MIN = 1e6, BUDGET_PER_BYTE = 2, BUDGET_MAX = 40e6;
  /** How deep messages and structs may nest. */
  const MAX_DEPTH = 64;
  /**
   * The schema's own limits (it's read before any budget applies): its chunk unpacks to at most 4 MB, with at most
   * 10 000 definitions and 100 000 fields in all. Figma's runs to tens of KB and hundreds of definitions (the test
   * fixture's: 14 833 bytes, 144 definitions, 844 fields), so a file at a limit is made to fill memory, not a design.
   */
  const MAX_SCHEMA_BYTES = 4 * 1024 * 1024, MAX_DEFINITIONS = 10000, MAX_FIELDS = 100000;
  /**
   * Lists of numbers decode to typed arrays (Float32Array for float, Int32Array, Uint32Array, Uint8Array for bool,
   * BigInt64Array / BigUint64Array): 1 to 8 bytes an item, where a list of values takes an 8-byte slot each and copies
   * itself as it grows.
   */
  const TYPED = { float: Float32Array, int: Int32Array, uint: Uint32Array, bool: Uint8Array, int64: BigInt64Array, uint64: BigUint64Array };
  /** A list's item, counted with what growing the list costs (a slot, and the copy when it doubles). */
  const WEIGH_ITEM = 2;
  const TOO_BIG = "This Figma file is too big to show.";
  const tooBig = () => Object.assign(new Error(TOO_BIG), { code: "tooBig" });

  // ---------------------------------------------------------------- reading bytes

  class Reader {
    constructor(bytes) {
      this.b = bytes;
      this.i = 0;
      this.view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    }
    byte() {
      if (this.i >= this.b.length) throw new Error("The file ends too soon.");
      return this.b[this.i++];
    }
    bool() {
      const v = this.byte();
      if (v > 1) throw new Error("Not a Kiwi boolean.");
      return v === 1;
    }
    uint() {
      let shift = 0, result = 0, byte;
      do {
        byte = this.byte();
        result |= (byte & 127) << shift;
        shift += 7;
      } while (byte & 128 && shift < 35);
      return result >>> 0;
    }
    int() {
      const v = this.uint();
      return v & 1 ? ~(v >>> 1) : v >>> 1;
    }
    float() {
      // Kiwi moves the exponent to the first byte, so 0 is one byte.
      if (this.i >= this.b.length) throw new Error("The file ends too soon.");
      const first = this.b[this.i];
      if (first === 0) { this.i++; return 0; }
      if (this.i + 4 > this.b.length) throw new Error("The file ends too soon.");
      let bits = this.view.getUint32(this.i, true);
      this.i += 4;
      bits = ((bits << 23) | (bits >>> 9)) >>> 0;
      F32[0] = 0;
      U32[0] = bits;
      return F32[0];
    }
    uint64() {
      let shift = 0n, result = 0n, byte, n = 0;
      do {
        byte = this.byte();
        result |= BigInt(n < 8 ? byte & 127 : byte) << shift;
        shift += 7n;
        n++;
      } while (byte & 128 && n < 9);
      return result;
    }
    int64() {
      const v = this.uint64();
      return v & 1n ? ~(v >> 1n) : v >> 1n;
    }
    string() {
      const start = this.i;
      while (this.i < this.b.length && this.b[this.i] !== 0) this.i++;
      if (this.i >= this.b.length) throw new Error("The file ends inside a text.");
      const s = UTF8.decode(this.b.subarray(start, this.i));
      this.i++;
      return s;
    }
    bytes(n) {
      if (this.i + n > this.b.length) throw new Error("The file ends too soon.");
      const out = this.b.subarray(this.i, this.i + n);
      this.i += n;
      return out;
    }
  }

  const F32 = new Float32Array(1);
  const U32 = new Uint32Array(F32.buffer);
  const UTF8 = new TextDecoder("utf-8");

  // ---------------------------------------------------------------- the schema

  /** A binary Kiwi schema → { definitions: [{ name, kind, fields: [{ name, type, isArray, value }] }], byName }. */
  function decodeSchema(bytes) {
    if (bytes.length > MAX_SCHEMA_BYTES) throw tooBig();
    const r = new Reader(bytes);
    const count = r.uint();
    if (count > MAX_DEFINITIONS) throw tooBig();
    const definitions = [];
    let fieldsLeft = MAX_FIELDS;
    for (let d = 0; d < count; d++) {
      const name = r.string();
      const kind = KINDS[r.byte()];
      if (!kind) throw new Error("Not a Kiwi schema.");
      const n = r.uint();
      fieldsLeft -= n;
      if (fieldsLeft < 0) throw tooBig();
      const fields = [];
      for (let f = 0; f < n; f++) {
        const fname = r.string();
        const type = r.int();
        const isArray = !!(r.byte() & 1);
        const value = r.uint();
        fields.push({ name: fname, type: type < 0 ? TYPES[~type] : type, isArray, value });
      }
      definitions.push({ name, kind, fields });
    }
    for (const def of definitions) {
      for (const f of def.fields) {
        if (typeof f.type === "number") {
          if (!definitions[f.type]) throw new Error("A Kiwi field names a type that isn't there.");
          f.type = definitions[f.type].name;
        } else if (f.type == null) throw new Error("A Kiwi field has a type Kiwi doesn't have.");
      }
      def.byValue = new Map(def.fields.map((f) => [f.value, f]));
    }
    const byName = new Map(definitions.map((d) => [d.name, d]));
    checkSchema(byName);
    return { definitions, byName };
  }

  /**
   * Refuses a schema whose data could grow without the bytes to show for it: a struct that holds itself (it never ends)
   * and a list of something that takes no bytes (a struct with no fields: a list of them costs nothing per item, so a
   * few KB become millions of objects).
   */
  function checkSchema(byName) {
    const size = new Map(); // struct name → the fewest bytes one takes
    const visiting = new Set();
    const least = (f) => (f.isArray || TYPES.includes(f.type) ? 1 : minOf(byName.get(f.type)));
    function minOf(def) {
      if (!def || def.kind !== "STRUCT") return 1; // an enum or a message: at least one byte
      if (size.has(def.name)) return size.get(def.name);
      if (visiting.has(def.name)) throw new Error(`Not a Figma file: its schema's ${def.name} holds itself.`);
      visiting.add(def.name);
      let n = 0;
      for (const f of def.fields) n += least(f);
      visiting.delete(def.name);
      size.set(def.name, n);
      return n;
    }
    for (const def of byName.values()) {
      minOf(def);
      for (const f of def.fields) {
        if (f.isArray && !TYPES.includes(f.type) && minOf(byName.get(f.type)) === 0) {
          throw new Error(`Not a Figma file: its schema has a list of ${f.type}, which holds nothing.`);
        }
      }
    }
  }

  // ---------------------------------------------------------------- the data

  /**
   * Decodes `bytes` as the schema's `root` message (Figma's is "Message"). Enums come out as their names. Stops with
   * "too big to show" past its budget (the units above: opts.budget in all, BUDGET_MAX by default, and never more than
   * its pace allows for the bytes read) or 64 levels deep.
   */
  function decode(schema, bytes, root, opts) {
    const r = new Reader(bytes);
    const total = opts && opts.budget != null ? opts.budget : BUDGET_MAX;
    let spent = 0, depth = 0;
    const count = (n) => {
      spent += n;
      if (spent > total || spent > BUDGET_MIN + BUDGET_PER_BYTE * r.i) throw tooBig();
    };
    const read = (type) => {
      switch (type) {
        case "bool": return r.bool();
        case "byte": return r.byte();
        case "int": return r.int();
        case "uint": return r.uint();
        case "float": return r.float();
        case "string": return r.string();
        case "int64": return r.int64();
        case "uint64": return r.uint64();
        default: return readDef(schema.byName.get(type));
      }
    };
    const readField = (f) => {
      if (!f.isArray) return read(f.type);
      const n = r.uint();
      if (f.type === "byte") {
        const b = r.bytes(n).slice();
        count(WEIGH_OBJECT + Math.ceil(n / 8));
        return b;
      }
      if (n > r.b.length - r.i + 1) throw new Error("A Kiwi list is longer than the file.");
      count(WEIGH_OBJECT);
      // Grown as items are read (each takes a byte at least), so a list costs only what its bytes have shown.
      const Typed = TYPED[f.type];
      if (Typed) {
        // Numbers: a typed array doubled as it fills (never past n), each size counted when it's made.
        let out = new Typed(0);
        for (let k = 0; k < n; k++) {
          if (k === out.length) {
            const size = Math.min(n, Math.max(1024, out.length * 2));
            count(Math.ceil((size * Typed.BYTES_PER_ELEMENT) / 8));
            const grown = new Typed(size);
            grown.set(out);
            out = grown;
          }
          const v = read(f.type);
          out[k] = f.type === "bool" ? (v ? 1 : 0) : v;
        }
        return out;
      }
      const out = [];
      for (let k = 0; k < n; k++) {
        count(WEIGH_ITEM);
        out.push(read(f.type));
      }
      return out;
    };
    const readDef = (def) => {
      if (!def) throw new Error("A Kiwi type is missing from the schema.");
      if (def.kind === "ENUM") {
        const v = r.uint();
        const f = def.byValue.get(v);
        return f ? f.name : v;
      }
      if (++depth > MAX_DEPTH) throw tooBig();
      count(WEIGH_OBJECT);
      const out = {};
      if (def.kind === "STRUCT") {
        count(def.fields.length);
        for (const f of def.fields) out[f.name] = readField(f);
        depth--;
        return out;
      }
      for (;;) {
        const id = r.uint();
        if (id === 0) { depth--; return out; }
        const f = def.byValue.get(id);
        if (!f) throw new Error(`A field Figma's schema doesn't have (${id} in ${def.name}).`);
        count(1);
        out[f.name] = readField(f);
      }
    };
    const def = schema.byName.get(root);
    if (!def) throw new Error(`The schema has no ${root}.`);
    return readDef(def);
  }

  /** The most units a document of `length` bytes may decode to (see WEIGH_OBJECT). */
  const budgetOf = (length) => Math.min(BUDGET_MAX, BUDGET_MIN + BUDGET_PER_BYTE * length);

  // ---------------------------------------------------------------- the container

  /** True for canvas.fig's own bytes ("fig-kiwi"). */
  function isKiwi(b) {
    if (!b || b.length < 12) return false;
    for (let i = 0; i < MAGIC.length; i++) if (b[i] !== MAGIC.charCodeAt(i)) return false;
    return true;
  }

  /** canvas.fig → { version, chunks: [Uint8Array] } (still compressed). */
  function chunks(b) {
    if (!isKiwi(b)) throw new Error("This isn't a Figma file (no fig-kiwi header).");
    const dv = new DataView(b.buffer, b.byteOffset, b.byteLength);
    const version = dv.getUint32(8, true);
    const out = [];
    let i = 12;
    while (i + 4 <= b.length) {
      const n = dv.getUint32(i, true);
      i += 4;
      if (i + n > b.length) throw new Error("The Figma file is cut short.");
      out.push(b.subarray(i, i + n));
      i += n;
    }
    return { version, chunks: out };
  }

  const isZstd = (b) => b.length >= 4 && b[0] === 0x28 && b[1] === 0xb5 && b[2] === 0x2f && b[3] === 0xfd;

  /**
   * The most Zstandard data can unpack to, read from its frames' headers and blocks without unpacking it: a frame's
   * declared size, or its blocks' (a raw or RLE block's own size, a compressed one at most its block maximum). Throws
   * "too big to show" as soon as it passes `limit`, before anything is allocated for it.
   */
  function zstdBound(b, limit) {
    const max = limit == null ? MAX_UNPACKED : limit;
    const dv = new DataView(b.buffer, b.byteOffset, b.byteLength);
    let i = 0, total = 0;
    const need = (n) => { if (i + n > b.length) throw new Error("The Figma file's compressed data is cut short."); };
    const add = (n) => { total += n; if (total > max) throw tooBig(); };
    while (i < b.length) {
      need(4);
      const magic = dv.getUint32(i, true);
      if ((magic & 0xfffffff0) === 0x184d2a50) { // a skippable frame
        need(8);
        i += 8 + dv.getUint32(i + 4, true);
        continue;
      }
      if (magic !== 0xfd2fb528) throw new Error("The Figma file's compressed data is damaged.");
      i += 4;
      need(1);
      const fhd = b[i++];
      const fcsFlag = fhd >> 6, single = (fhd >> 5) & 1, checksum = (fhd >> 2) & 1, dictFlag = fhd & 3;
      let window = 0;
      if (!single) {
        need(1);
        const wd = b[i++];
        const base = 2 ** (10 + (wd >> 3));
        window = base + (base / 8) * (wd & 7);
      }
      i += [0, 1, 2, 4][dictFlag];
      const fcsBytes = [single ? 1 : 0, 2, 4, 8][fcsFlag];
      need(fcsBytes);
      let declared = null;
      if (fcsBytes === 1) declared = b[i];
      else if (fcsBytes === 2) declared = dv.getUint16(i, true) + 256;
      else if (fcsBytes === 4) declared = dv.getUint32(i, true);
      else if (fcsBytes === 8) declared = dv.getUint32(i, true) + dv.getUint32(i + 4, true) * 2 ** 32;
      i += fcsBytes;
      if (declared != null && declared > max) throw tooBig();
      if (window > max) throw tooBig();
      const blockMax = Math.min(single ? (declared == null ? 128 * 1024 : declared) : window, 128 * 1024);
      let frame = 0;
      for (let last = 0; !last;) {
        need(3);
        const h = b[i] | (b[i + 1] << 8) | (b[i + 2] << 16);
        i += 3;
        last = h & 1;
        const type = (h >> 1) & 3, size = h >>> 3;
        if (type === 3) throw new Error("The Figma file's compressed data is damaged.");
        const out = type === 2 ? blockMax : size; // raw and RLE give their size; compressed at most the block maximum
        frame += out;
        add(out);
        i += type === 1 ? 1 : size;
      }
      if (declared != null && declared > frame) add(declared - frame); // what's set aside for the frame
      if (checksum) i += 4;
    }
    return total;
  }

  /** A chunk's bytes: Zstandard (Figma's newer files) or deflate-raw (older ones), or as they are; at most `limit` (256 MB). */
  async function unpack(b, limit = MAX_UNPACKED) {
    if (isZstd(b)) {
      if (!fzstd) throw new Error("This Figma file is compressed with Zstandard, which isn't available here.");
      zstdBound(b, limit);
      const out = fzstd.decompress(b);
      if (out.length > limit) throw tooBig();
      return out;
    }
    try {
      return await Zip.inflate(b, limit);
    } catch (err) {
      if (err && err.code === "tooBig") throw err;
      return b; // stored as is
    }
  }

  /**
   * A .fig file's bytes → { version, schema, message, files: Map(name → entry), read(name) → bytes, meta }.
   * `files` are the ZIP's entries (images/<sha1>, thumbnail.png, meta.json); none for a bare canvas.fig.
   */
  async function open(bytes) {
    const b = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    let canvas = b, dir = null;
    if (Zip.isZip(b)) {
      dir = Zip.directory(b);
      const entry = dir.entries.find((e) => e.name === "canvas.fig") || dir.entries.find((e) => /\.fig$/i.test(e.name));
      if (!entry) throw new Error("This archive has no canvas.fig: it isn't a Figma file.");
      canvas = await Zip.read(b, entry, dir);
    }
    const { version, chunks: parts } = chunks(canvas);
    if (parts.length < 2) throw new Error("The Figma file has no document in it.");
    const schema = decodeSchema(await unpack(parts[0], MAX_SCHEMA_BYTES));
    const message = decode(schema, await unpack(parts[1]), schema.byName.has("Message") ? "Message" : schema.definitions[schema.definitions.length - 1].name);
    const files = new Map(dir ? dir.entries.map((e) => [e.name, e]) : []);
    const read = async (name, limit) => (files.has(name) ? Zip.read(b, files.get(name), dir, limit) : null);
    let meta = null;
    if (files.has("meta.json")) {
      try { meta = JSON.parse(UTF8.decode(await read("meta.json"))); } catch { meta = null; }
    }
    return { version, schema, message, files, read, meta };
  }

  return { Reader, decodeSchema, decode, budgetOf, isKiwi, chunks, unpack, open, isZstd, zstdBound, MAX_UNPACKED, MAX_SCHEMA_BYTES, MAX_DEFINITIONS, MAX_FIELDS, TOO_BIG };
});
