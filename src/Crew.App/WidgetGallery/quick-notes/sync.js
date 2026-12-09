// notesSync: the notes in the user's OneDrive (crew.cloud), on top of the local store (store.js), which stays first:
// typing saves on this PC at once, and this copies the notes up and down a few seconds later.
// - notes.json in the widget's cloud folder holds every note and the ids of deleted ones ({id: when}), so a delete on
//   one PC reaches the others. Merging is per note: a note changed on two PCs keeps the later change; different notes
//   changed on different PCs are both kept.
// - Each attachment is files/<storageKey> there, uploaded once (its bytes never change); a PC without a file's bytes
//   downloads them the first time the file is shown.
// - What this PC last synced is kept in crew.storage ("notes.cloud": the note ids, the deleted ids, the cloud file's
//   ETag and a fingerprint of what was written), so a sync where nothing changed costs one small request.
// Loaded by index.html (window.NotesSync) and by the node tests.
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make(require("./notes.js"));
  else root.NotesSync = make(root.NotesLib);
})(typeof self !== "undefined" ? self : this, function (N) {
  const FILE = "notes.json", FILES = "files/", STATE = "notes.cloud";
  const KEEP_DELETED = 60 * 86400000;   // a deleted note's id is kept this long, for PCs that were away

  /** A short fingerprint of a text (to tell whether the notes changed since the last write). */
  function hash(text) {
    let h = 5381;
    for (let i = 0; i < text.length; i++) h = ((h << 5) + h + text.charCodeAt(i)) | 0;
    return (h >>> 0).toString(36) + ":" + text.length;
  }

  const byIdOrder = list => [...list].sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));

  /** The cloud file's content for notes and deleted ids: notes in one shape and order, so equal notes write equal text. */
  const docOf = ({ notes, deleted }) => ({
    version: 1,
    notes: byIdOrder(N.normalize(notes)),
    deleted: Object.fromEntries(Object.entries(deleted).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))),
  });

  /** The cloud file as notes and deleted ids, whatever it holds. */
  function readDoc(doc) {
    const o = doc && typeof doc === "object" ? doc : {};
    const deleted = {};
    if (o.deleted && typeof o.deleted === "object") for (const [id, t] of Object.entries(o.deleted)) if (Number.isFinite(t)) deleted[id] = t;
    return { notes: N.normalize(o.notes), deleted };
  }

  /**
   * This PC's notes and the cloud's, as one list. local: the notes here (objects kept as they are when they win, so an
   * open editor keeps its note). remote: the cloud's {notes, deleted}, or null when it hasn't changed since the last
   * sync. state: the last sync's {known, deleted, at}. Returns {notes, deleted}: the local order first, then notes new
   * from the cloud.
   */
  function merge(local, remote, state, now) {
    const known = new Set(state.known || []);
    const deleted = { ...(state.deleted || {}) };
    if (remote) for (const [id, t] of Object.entries(remote.deleted)) if (!(deleted[id] >= t)) deleted[id] = t;
    const here = new Set(local.map(n => n.id));
    for (const id of known) if (!here.has(id) && deleted[id] == null) deleted[id] = now;   // deleted on this PC since
    const gone = n => deleted[n.id] != null && deleted[n.id] >= n.updatedAt;
    const there = new Map((remote ? remote.notes : []).map(n => [n.id, n]));
    const out = [];
    for (const n of local) {
      const r = there.get(n.id);
      if (r) { const win = r.updatedAt > n.updatedAt ? r : n; if (!gone(win)) out.push(win); continue; }
      if (gone(n)) continue;
      // Synced before, now missing from the cloud: deleted on another PC (its id may have aged out), unless it was
      // changed here since.
      if (remote && known.has(n.id) && n.updatedAt <= (state.at || 0)) continue;
      out.push(n);
    }
    for (const r of there.values()) if (!here.has(r.id) && !gone(r)) out.push(r);
    for (const [id, t] of Object.entries(deleted)) if (now - t > KEEP_DELETED) delete deleted[id];
    return { notes: out, deleted };
  }

  /** crew.cloud's error for a file changed in OneDrive since it was read (a save with an old ETag). */
  const isConflict = e => /changed in OneDrive/i.test(String(e && (e.message || e)));

  /**
   * cloud: crew.cloud (or null outside Crew, or a Crew without it). kv: crew.storage. blobs: the attachments store.
   * snapshot(): the notes here now. apply(notes): the merged notes changed this PC's: show and save them.
   * onStatus(state, error): "off" (not in use) | "syncing" | "synced" | "error".
   */
  function createNotesSync({ cloud, kv, blobs, snapshot, apply, onStatus = () => {}, delay = 3000, retry = 30000,
    timers = { setTimeout, clearTimeout }, now = () => Date.now() }) {
    const later = timers.setTimeout, cancel = timers.clearTimeout;
    let ready = false, state = null, chain = Promise.resolve(), timer = null, status = "off", lastError = null;
    const set = (s, e = null) => { status = s; lastError = e; onStatus(s, e); };

    async function loadState() {
      if (state) return state;
      const s = await kv.get(STATE);
      state = { known: [], deleted: {}, at: 0, etag: null, hash: null, uploaded: [], ...(s && typeof s === "object" ? s : {}) };
      return state;
    }

    /** Whether OneDrive storage can be used; syncs once when it can. */
    async function start() {
      if (!cloud) { set("off"); return false; }
      try { ready = !!(await cloud.status()).ready; } catch { ready = false; }
      if (!ready) { set("off"); return false; }
      await sync();
      return true;
    }

    /** After a change here: a sync a few seconds after the last one. */
    function soon() {
      if (!ready) return;
      cancel(timer);
      timer = later(() => { timer = null; sync(); }, delay);
    }

    /** A sync now (after the one running, if any). Resolves when it's done; check status for the outcome. */
    function sync() {
      if (!ready) return chain;
      cancel(timer); timer = null;
      chain = chain.then(run);
      return chain;
    }

    async function run() {
      set("syncing");
      try {
        await loadState();
        for (let attempt = 0; ; attempt++) {
          const info = await cloud.get(FILE);
          const remote = !info ? { notes: [], deleted: {} } : info.etag === state.etag ? null : readDoc(await cloud.read(FILE, "json"));
          const local = snapshot();
          const t = now();
          const merged = merge(local, remote, state, t);
          if (merged.notes.length !== local.length || merged.notes.some((n, i) => n !== local[i])) apply(merged.notes);
          await upload(merged.notes);
          const doc = docOf(merged);
          const h = hash(JSON.stringify(doc));
          // What the cloud holds now: nothing yet, what it just gave, or (unchanged since) what this PC last synced.
          const there = !info ? null : remote ? hash(JSON.stringify(docOf(remote))) : state.hash;
          let etag = info ? info.etag : null;
          if (h !== there) {
            try { etag = (await cloud.save(FILE, doc, info ? { etag: info.etag } : undefined)).etag; }
            catch (e) { if (isConflict(e) && attempt < 3) continue; throw e; }   // changed meanwhile: merge again
          }
          Object.assign(state, { known: merged.notes.map(n => n.id), deleted: merged.deleted, at: t, etag, hash: h });
          await kv.set(STATE, state);
          break;
        }
        set("synced");
      } catch (e) {
        set("error", e);
        cancel(timer);
        timer = later(() => { timer = null; sync(); }, retry);
      }
    }

    /** Puts each attachment's bytes in the cloud once. A file whose bytes aren't here came from the cloud. */
    async function upload(notes) {
      const done = new Set(state.uploaded);
      let changed = false;
      for (const key of N.fileKeys(notes)) {
        if (done.has(key)) continue;
        const blob = await blobs.get(key);
        if (blob) await cloud.save(FILES + key, blob);
        done.add(key);
        changed = true;
      }
      // Keys no note uses any more are forgotten (their cloud files go with deleteFiles).
      const used = N.fileKeys(notes);
      const kept = [...done].filter(k => used.has(k));
      if (changed || kept.length !== state.uploaded.length) state.uploaded = kept;
    }

    /** A file's bytes from the cloud, kept here too. Null when it isn't there (or OneDrive isn't in use). */
    async function download(ref) {
      if (!ready) return null;
      const blob = await cloud.read(FILES + ref.storageKey, "blob");
      if (!blob) return null;
      await blobs.put(ref.storageKey, blob);
      return blob;
    }

    /** Files deleted here (their note gone, or removed from it): gone from the cloud too. */
    async function removeFiles(refs) {
      if (!ready) return;
      await Promise.all(refs.map(r => cloud.remove(FILES + r.storageKey).catch(() => false)));
      if (state) state.uploaded = state.uploaded.filter(k => !refs.some(r => r.storageKey === k));
    }

    return {
      start, soon, sync, download, removeFiles,
      get status() { return status; }, get error() { return lastError; }, get ready() { return ready; },
    };
  }

  return { FILE, FILES, STATE, merge, readDoc, hash, createNotesSync };
});
