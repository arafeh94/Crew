// The music widget's logic, without the page: the folder tree, the Play folder rule, stepping through a queue and
// auto-pause on presence. Loaded by index.html (window.MusicLib) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.MusicLib = make();
})(typeof self !== "undefined" ? self : this, function () {
  const EXT = ["mp3", "m4a", "aac", "flac", "wav", "ogg", "opus"];
  const byName = (a, b) => a.localeCompare(b, undefined, { numeric: true, sensitivity: "base" });
  const stripExt = name => name.replace(/\.[^.]+$/, "");

  /**
   * Builds the group tree. folders: [{id, name, path}]; filesOf: folderId → [{path, name, url, size}] from
   * crew.listFiles (path relative to the folder, with "/"). Every added folder is a top-level group, every subfolder
   * a nested group. Returns {roots, groups: Map id → group, tracks: Map id → track}.
   */
  function buildTree(folders, filesOf) {
    const groups = new Map(), tracks = new Map(), roots = [];
    const group = (folder, dir, parent) => {
      const id = `${folder.id}:${dir}`;
      let g = groups.get(id);
      if (g) return g;
      g = { id, name: dir ? dir.slice(dir.lastIndexOf("/") + 1) : folder.name, dir, folderId: folder.id, rootName: folder.name,
        path: dir ? `${folder.path}\\${dir.replace(/\//g, "\\")}` : folder.path, parentId: parent ? parent.id : null, children: [], tracks: [] };
      groups.set(id, g);
      if (parent) parent.children.push(g); else roots.push(g);
      return g;
    };
    for (const folder of folders) {
      const top = group(folder, "", null);
      for (const file of filesOf(folder.id) || []) {
        const parts = file.path.split("/");
        let g = top;
        for (let i = 0; i < parts.length - 1; i++) g = group(folder, parts.slice(0, i + 1).join("/"), g);
        const t = { id: `${folder.id}:${file.path}`, title: stripExt(file.name), name: file.name, path: file.path, url: file.url,
          size: file.size, durationSec: null, artist: "", groupId: g.id, folderId: folder.id };
        g.tracks.push(t);
        tracks.set(t.id, t);
      }
    }
    const sort = list => {
      for (const g of list) {
        g.children.sort((a, b) => byName(a.name, b.name));
        g.tracks.sort((a, b) => byName(a.name, b.name));
        sort(g.children);
      }
    };
    sort(roots);
    return { roots, groups, tracks };
  }

  /** Tracks in the group and all its subfolders. */
  const countAll = g => g.tracks.length + g.children.reduce((n, c) => n + countAll(c), 0);

  /** Play folder: the group itself when it has tracks, otherwise the first of its subfolders (in order, depth first) that has. */
  function firstPlayable(g) {
    if (!g) return null;
    if (g.tracks.length) return g;
    for (const c of g.children) { const found = firstPlayable(c); if (found) return found; }
    return null;
  }

  /** The groups from the top down to g (for the breadcrumb and opening the tree). */
  function ancestors(groups, g) {
    const list = [];
    for (let x = g; x; x = x.parentId ? groups.get(x.parentId) : null) list.unshift(x);
    return list;
  }

  /**
   * The next index in a queue of n. dir is +1 or -1. Past either end it wraps when repeat is on ("group" or "one"),
   * otherwise it answers null: playback stops.
   */
  function stepIndex(i, n, dir, repeat) {
    if (n === 0) return null;
    const j = i + dir;
    if (j >= 0 && j < n) return j;
    if (repeat === "off") return null;
    return (j + n) % n;
  }

  /** Fisher–Yates; `first` (when given) goes to the front so the track you picked plays first. */
  function shuffled(list, first, random = Math.random) {
    const out = [...list];
    for (let i = out.length - 1; i > 0; i--) { const j = Math.floor(random() * (i + 1)); [out[i], out[j]] = [out[j], out[i]]; }
    if (first) { const k = out.indexOf(first); if (k > 0) [out[0], out[k]] = [out[k], out[0]]; }
    return out;
  }

  /**
   * What a presence change does to playback. event: "clockIn" | "clockOut" | "break". s: {playing, pausedBy,
   * pauseOnClockOut, pauseOnBreak}. Answers {action: "pause" | "resume" | null, pausedBy}: music only comes back on
   * clock in when auto-pause stopped it, never after the user paused it.
   */
  function presence(event, s) {
    if (event === "clockOut" || event === "break") {
      const on = event === "clockOut" ? s.pauseOnClockOut : s.pauseOnBreak;
      if (on && s.playing) return { action: "pause", pausedBy: "presence" };
      return { action: null, pausedBy: s.pausedBy };
    }
    if (event === "clockIn" && !s.playing && s.pausedBy === "presence") return { action: "resume", pausedBy: null };
    return { action: null, pausedBy: s.pausedBy };
  }

  const time = s => s == null || !isFinite(s) ? "" : s >= 3600
    ? `${Math.floor(s / 3600)}:${String(Math.floor(s / 60) % 60).padStart(2, "0")}:${String(Math.floor(s % 60)).padStart(2, "0")}`
    : `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, "0")}`;

  return { EXT, buildTree, countAll, firstPlayable, ancestors, stepIndex, shuffled, presence, time };
});
