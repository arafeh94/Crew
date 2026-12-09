// notesStore: the only code that touches storage.
// - Notes and prefs go to crew.storage (JSON, one key each). Writes are queued, never overlap, and always send the
//   latest snapshot; typing is debounced, structural changes are written at once.
// - Attachment bytes go to IndexedDB as Blobs (crew.storage is JSON only and rewrites its whole file on every set,
//   so files there would be rewritten on every keystroke). A note keeps only each file's storageKey.
// The page never awaits a write while typing: it calls saveSoon()/saveNow() and listens to onStatus.
// The OneDrive copy (sync.js) sits on top: fetchMissing brings a file's bytes this PC doesn't have, filesDeleted
// tells it which files went.
// Backends are injectable for tests. Loaded by index.html (window.NotesStore) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./notes.js"));
  else root.NotesStore = make(root.NotesLib);
})(typeof self !== "undefined" ? self : this, function (N) {
  const KEYS = { notes: "notes.v1", prefs: "notes.prefs", legacy: "notes", file: "notes.file." };

  const isQuota = e => /quota|storage full|disk (is )?full|not enough space/i.test(`${e?.name || ""} ${e?.message || e || ""}`);

  /**
   * kv: {get, set, remove} (async, JSON values) — crew.storage in Crew.
   * blobs: {put(key, blob), get(key), remove(key), keys()} (async) — IndexedDB in the page.
   * snapshot(): the notes to write now. onStatus(state, error): "saving" | "saved" | "error".
   * fetchMissing(ref): a file's bytes from elsewhere (the cloud) when they aren't here, or null.
   * filesDeleted(refs): called after files' bytes were deleted here.
   */
  function createNotesStore({ kv, blobs, snapshot, onStatus = () => {}, delay = 400, timers = { setTimeout, clearTimeout },
    fetchMissing = null, filesDeleted = () => {} }) {
    const later = timers.setTimeout, cancel = timers.clearTimeout;
    let chain = Promise.resolve(), timer = null, dirty = false, status = "saved", lastError = null;
    const urls = new Map();   // storageKey → object URL

    const set = (s, e = null) => { status = s; lastError = e; onStatus(s, e); };

    /** Reads notes and prefs; moves the first widget's notes to the new key once. */
    async function load() {
      let notes, migrated = false;
      const stored = await kv.get(KEYS.notes);
      if (stored == null) {
        const legacy = await kv.get(KEYS.legacy);
        notes = legacy == null ? [] : N.migrateLegacy(legacy);
        if (legacy != null) {
          await kv.set(KEYS.notes, notes);       // new key first: a crash in between leaves both, and the new one wins
          await kv.remove(KEYS.legacy);
          migrated = true;
        }
      } else {
        notes = N.normalize(stored);
        if (await kv.get(KEYS.legacy) != null) await kv.remove(KEYS.legacy);
      }
      const prefs = N.normalizePrefs(await kv.get(KEYS.prefs));
      return { notes, prefs, migrated };
    }

    /** Deletes attachment bytes no note refers to (left by a crash or an app close in an undo window). */
    async function cleanOrphans(notes) {
      const used = N.fileKeys(notes);
      const keys = await blobs.keys();
      await Promise.all(keys.filter(k => k.startsWith(KEYS.file) && !used.has(k)).map(k => blobs.remove(k)));
    }

    function write() {
      cancel(timer); timer = null;
      if (!dirty) return chain;
      dirty = false;
      const data = JSON.parse(JSON.stringify(snapshot()));
      chain = chain
        .then(() => kv.set(KEYS.notes, data))
        .then(() => { if (!dirty && timer === null) set("saved"); },
              e => { dirty = true; set("error", isQuota(e) ? Object.assign(new Error("quota"), { quota: true, cause: e }) : e); });
      return chain;
    }

    /** Typing: "Saving…" now, the write 400 ms after the last call. */
    function saveSoon() {
      dirty = true;
      if (status !== "saving") set("saving");
      cancel(timer);
      timer = later(write, delay);
    }

    /** Structural change: write now. Resolves when the write settles (check status for the outcome). */
    function saveNow() {
      dirty = true;
      if (status !== "saving") set("saving");
      return write();
    }

    /** Write whatever is pending now (blur, close, switch, hide). */
    const flush = () => write();

    /** After a failed write: try again. */
    function retry() { dirty = true; set("saving"); return write(); }

    function savePrefs(prefs) {
      const data = N.normalizePrefs(prefs);
      chain = chain.then(() => kv.set(KEYS.prefs, data)).catch(() => {});
      return chain;
    }

    // ---- files

    /** Stores a file's bytes; returns its AttachmentRef. Throws (quota: true) when storage is full. */
    async function putFile(file, name) {
      const id = N.uid();
      const storageKey = KEYS.file + id;
      try { await blobs.put(storageKey, file); }
      catch (e) { throw isQuota(e) ? Object.assign(new Error("quota"), { quota: true, cause: e }) : e; }
      const type = file.type || "";
      return { id, name: name || file.name || "file", size: file.size, type, isImage: type.startsWith("image/"), storageKey };
    }

    /** An object URL for the file's bytes, made once and kept until release(). Null if the bytes are gone. */
    async function fileUrl(ref) {
      if (urls.has(ref.storageKey)) return urls.get(ref.storageKey);
      let blob = await blobs.get(ref.storageKey);
      if (!blob && fetchMissing) blob = await fetchMissing(ref).catch(() => null);
      if (!blob) return null;
      if (urls.has(ref.storageKey)) return urls.get(ref.storageKey);
      const url = URL.createObjectURL(blob);
      urls.set(ref.storageKey, url);
      return url;
    }
    const cachedUrl = ref => urls.get(ref.storageKey) || null;
    /** Shows a file before its bytes are stored (a just-dropped file). */
    function adoptUrl(ref, file) { if (!urls.has(ref.storageKey)) urls.set(ref.storageKey, URL.createObjectURL(file)); }

    /** Revokes the URLs of files no longer on screen. */
    function release(keep) {
      for (const [k, u] of urls) if (!keep.has(k)) { URL.revokeObjectURL(u); urls.delete(k); }
    }

    /** Deletes files' bytes. Call only once no note (and no undo window) refers to them. */
    async function deleteFiles(refs) {
      for (const r of refs) { const u = urls.get(r.storageKey); if (u) { URL.revokeObjectURL(u); urls.delete(r.storageKey); } }
      await Promise.all(refs.map(r => blobs.remove(r.storageKey).catch(() => {})));
      filesDeleted(refs);
    }

    return {
      load, cleanOrphans, saveSoon, saveNow, flush, retry, savePrefs,
      putFile, fileUrl, cachedUrl, adoptUrl, release, deleteFiles,
      get status() { return status; }, get error() { return lastError; },
    };
  }

  // ---- backends for the page

  /** crew.storage in Crew; localStorage when the page is opened on its own. */
  function kvBackend(crew) {
    if (crew) return crew.storage;
    const k = key => "crew-notes:" + key;
    return {
      get: async key => { try { return JSON.parse(localStorage.getItem(k(key)) ?? "null"); } catch { return null; } },
      set: async (key, v) => localStorage.setItem(k(key), JSON.stringify(v)),
      remove: async key => { const had = localStorage.getItem(k(key)) !== null; localStorage.removeItem(k(key)); return had; },
    };
  }

  /** IndexedDB object store "files": storageKey → Blob. */
  function idbBackend(name = "crew-notes") {
    let db = null;
    const open = () => db || (db = new Promise((ok, fail) => {
      const r = indexedDB.open(name, 1);
      r.onupgradeneeded = () => r.result.createObjectStore("files");
      r.onsuccess = () => ok(r.result);
      r.onerror = () => fail(r.error);
    }));
    const run = (mode, fn) => open().then(d => new Promise((ok, fail) => {
      const tx = d.transaction("files", mode);
      const req = fn(tx.objectStore("files"));
      tx.oncomplete = () => ok(req.result);
      tx.onerror = tx.onabort = () => fail(tx.error || req.error);
    }));
    return {
      put: (key, blob) => run("readwrite", s => s.put(blob, key)),
      get: key => run("readonly", s => s.get(key)),
      remove: key => run("readwrite", s => s.delete(key)),
      keys: () => run("readonly", s => s.getAllKeys()).then(k => k.map(String)),
    };
  }

  return { KEYS, createNotesStore, kvBackend, idbBackend, isQuota };
});
