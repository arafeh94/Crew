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
    const r = new Reader(bytes);
    const count = r.uint();
    const definitions = [];
    for (let d = 0; d < count; d++) {
      const name = r.string();
      const kind = KINDS[r.byte()];
      if (!kind) throw new Error("Not a Kiwi schema.");
      const n = r.uint();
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
    return { definitions, byName };
  }

  // ---------------------------------------------------------------- the data

  /** Decodes `bytes` as the schema's `root` message (Figma's is "Message"). Enums come out as their names. */
  function decode(schema, bytes, root) {
    const r = new Reader(bytes);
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
      if (f.type === "byte") return r.bytes(n).slice();
      if (n > r.b.length - r.i + 1 && f.type !== "bool") throw new Error("A Kiwi list is longer than the file.");
      const out = new Array(n);
      for (let k = 0; k < n; k++) out[k] = read(f.type);
      return out;
    };
    const readDef = (def) => {
      if (!def) throw new Error("A Kiwi type is missing from the schema.");
      if (def.kind === "ENUM") {
        const v = r.uint();
        const f = def.byValue.get(v);
        return f ? f.name : v;
      }
      const out = {};
      if (def.kind === "STRUCT") {
        for (const f of def.fields) out[f.name] = readField(f);
        return out;
      }
      for (;;) {
        const id = r.uint();
        if (id === 0) return out;
        const f = def.byValue.get(id);
        if (!f) throw new Error(`A field Figma's schema doesn't have (${id} in ${def.name}).`);
        out[f.name] = readField(f);
      }
    };
    const def = schema.byName.get(root);
    if (!def) throw new Error(`The schema has no ${root}.`);
    return readDef(def);
  }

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

  /** A chunk's bytes: Zstandard (Figma's newer files) or deflate-raw (older ones), or as they are. */
  async function unpack(b) {
    if (isZstd(b)) {
      if (!fzstd) throw new Error("This Figma file is compressed with Zstandard, which isn't available here.");
      return fzstd.decompress(b);
    }
    try {
      return await Zip.inflate(b);
    } catch {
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
    const schema = decodeSchema(await unpack(parts[0]));
    const message = decode(schema, await unpack(parts[1]), schema.byName.has("Message") ? "Message" : schema.definitions[schema.definitions.length - 1].name);
    const files = new Map(dir ? dir.entries.map((e) => [e.name, e]) : []);
    const read = async (name) => (files.has(name) ? Zip.read(b, files.get(name), dir) : null);
    let meta = null;
    if (files.has("meta.json")) {
      try { meta = JSON.parse(UTF8.decode(await read("meta.json"))); } catch { meta = null; }
    }
    return { version, schema, message, files, read, meta };
  }

  return { Reader, decodeSchema, decode, isKiwi, chunks, unpack, open, isZstd };
});
