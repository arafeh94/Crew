// The Godot scene viewer's logic, without the page: a .tscn / .tres file (Godot 4's format=3 and Godot 3's format=2)
// read into its header, external resources, sub-resources, node tree (instanced scenes included) and signal connections.
// Loaded by index.html (window.Tscn) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.Tscn = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  /** Where a value that starts at s[i] ends: a "string", or text up to a space outside brackets and strings. */
  function valueEnd(s, i) {
    if (s[i] === '"') {
      for (let j = i + 1; j < s.length; j++) {
        if (s[j] === "\\") { j++; continue; }
        if (s[j] === '"') return j + 1;
      }
      return s.length;
    }
    let depth = 0;
    for (let j = i; j < s.length; j++) {
      const c = s[j];
      if (c === '"') { j = valueEnd(s, j) - 1; continue; }
      if (c === "(" || c === "[" || c === "{") depth++;
      else if (c === ")" || c === "]" || c === "}") depth--;
      else if (/\s/.test(c) && depth <= 0) return j;
    }
    return s.length;
  }

  /** A "quoted" value's text; anything else as written. */
  function unquote(v) {
    if (v.length >= 2 && v[0] === '"' && v[v.length - 1] === '"') {
      try { return JSON.parse(v); } catch { return v.slice(1, -1); }
    }
    return v;
  }

  /** A heading's attributes: `name="Player" type="Node2D" groups=["a"]` → { name: "Player", type: "Node2D", groups: '["a"]' }. */
  function attrs(s) {
    const o = {};
    let i = 0;
    while (i < s.length) {
      while (i < s.length && /\s/.test(s[i])) i++;
      const k = /^[A-Za-z_][\w/.:-]*/.exec(s.slice(i));
      if (!k) break;
      i += k[0].length;
      while (i < s.length && /\s/.test(s[i])) i++;
      if (s[i] !== "=") { o[k[0]] = true; continue; }
      i++;
      while (i < s.length && /\s/.test(s[i])) i++;
      const end = valueEnd(s, i);
      o[k[0]] = unquote(s.slice(i, end));
      i = end;
    }
    return o;
  }

  /** The id inside ExtResource("1_abc") / ExtResource( 1 ) (or SubResource), else null. */
  function refId(v, kind) {
    const m = new RegExp(`^${kind || "ExtResource"}\\(\\s*"?([^")\\s]*)"?\\s*\\)$`).exec(String(v || "").trim());
    return m ? m[1] : null;
  }

  /** A group list as written in a heading (["a", "b"]) → ["a", "b"]. */
  function list(v) {
    if (typeof v !== "string") return [];
    return Array.from(v.matchAll(/"((?:[^"\\]|\\.)*)"/g), (m) => unquote(`"${m[1]}"`));
  }

  /** Brackets and strings still open at the end of a line (a value that goes on to the next line). */
  function openDepth(s, start) {
    let depth = start.depth, str = start.str;
    for (let j = 0; j < s.length; j++) {
      const c = s[j];
      if (str) {
        if (c === "\\") j++;
        else if (c === '"') str = false;
        continue;
      }
      if (c === '"') str = true;
      else if (c === "(" || c === "[" || c === "{") depth++;
      else if (c === ")" || c === "]" || c === "}") depth--;
    }
    return { depth, str };
  }

  /**
   * A scene or resource file → {
   *   kind: "scene" | "resource" | "unknown", header: {…heading attributes},
   *   ext: [{ id, type, path, uid }], sub: [{ id, type, props }],
   *   nodes: [{ name, type, parent, path, instance, instancePath, script, groups, props, children, line, placeholder }],
   *   root, connections: [{ signal, from, to, method }], resource: { props } | null
   * }. props are [key, value-as-written] pairs.
   */
  function parse(text) {
    const lines = String(text == null ? "" : text).replace(/^\uFEFF/, "").split(/\r\n|\r|\n/);
    const out = { kind: "unknown", header: {}, ext: [], sub: [], nodes: [], root: null, connections: [], resource: null, editable: [] };
    let section = null;
    for (let i = 0; i < lines.length; i++) {
      const line = lines[i];
      const t = line.trim();
      if (!t || t[0] === ";") continue;
      const head = /^\[([A-Za-z_]\w*)(?:\s+([\s\S]*))?\]$/.exec(t);
      if (head) {
        const a = attrs(head[2] || "");
        const tag = head[1];
        section = { tag, a, props: [], line: i + 1 };
        if (tag === "gd_scene") { out.kind = "scene"; out.header = a; }
        else if (tag === "gd_resource") { out.kind = "resource"; out.header = a; }
        else if (tag === "ext_resource") out.ext.push({ id: String(a.id == null ? "" : a.id), type: a.type || "", path: a.path || "", uid: a.uid || "" });
        else if (tag === "sub_resource") out.sub.push((section.item = { id: String(a.id == null ? "" : a.id), type: a.type || "", props: section.props }));
        else if (tag === "node") {
          const n = { name: a.name || "", type: a.type || "", parent: typeof a.parent === "string" ? a.parent : null, path: "", instance: refId(a.instance),
            instancePath: "", script: "", groups: list(a.groups), props: section.props, children: [], line: i + 1, placeholder: false, owner: a.owner || "" };
          out.nodes.push(n);
          section.item = n;
        } else if (tag === "connection") out.connections.push({ signal: a.signal || "", from: a.from || "", to: a.to || "", method: a.method || "" });
        else if (tag === "resource") out.resource = { props: section.props };
        else if (tag === "editable") out.editable.push(a.path || "");
        continue;
      }
      if (!section) continue;
      const kv = /^([^=\s][^=]*?)\s*=\s*(.*)$/.exec(line);
      if (!kv) continue;
      let value = kv[2];
      let depth = openDepth(value, { depth: 0, str: false });
      while ((depth.depth > 0 || depth.str) && i + 1 < lines.length && !/^\[[A-Za-z_]\w*(\s[^\]]*)?\]\s*$/.test(lines[i + 1].trim())) {
        i++;
        value += "\n" + lines[i];
        depth = openDepth(lines[i], depth);
      }
      section.props.push([kv[1].trim(), value.trim()]);
    }

    // Scripts and instanced scenes by path.
    const ext = new Map(out.ext.map((e) => [e.id, e]));
    for (const n of out.nodes) {
      if (n.instance && ext.has(n.instance)) n.instancePath = ext.get(n.instance).path;
      const script = n.props.find(([k]) => k === "script");
      const sid = script && refId(script[1]);
      if (sid && ext.has(sid)) n.script = ext.get(sid).path;
    }

    // The tree: the node without a parent is the root; parent="." is the root, parent="A/B" a path from it.
    const byPath = new Map();
    for (const n of out.nodes) {
      if (n.parent == null) {
        if (!out.root) { out.root = n; n.path = "."; byPath.set(".", n); }
        continue;
      }
      n.path = n.parent === "." ? n.name : `${n.parent}/${n.name}`;
      let parent = byPath.get(n.parent);
      if (!parent && out.root) {
        // A node under one that comes from an instanced or inherited scene: show the missing ones on the way.
        let at = out.root, walked = "";
        for (const part of n.parent.split("/").filter((p) => p && p !== ".")) {
          walked = walked ? `${walked}/${part}` : part;
          let next = byPath.get(walked);
          if (!next) {
            next = { name: part, type: "", parent: at.path, path: walked, instance: null, instancePath: "", script: "", groups: [], props: [], children: [], line: 0, placeholder: true, owner: "" };
            at.children.push(next);
            byPath.set(walked, next);
          }
          at = next;
        }
        parent = at;
      }
      if (parent) parent.children.push(n);
      byPath.set(n.path, n);
    }
    return out;
  }

  /** "res://scenes/a.tscn" → the repo path, given the folder holding project.godot (repo-relative; "" for the top). */
  function resPath(res, projectDir) {
    const m = /^res:\/\/(.*)$/.exec(String(res || ""));
    if (!m) return null;
    const rel = m[1].replace(/^\/+/, "");
    return projectDir ? `${projectDir.replace(/\/+$/, "")}/${rel}` : rel;
  }

  /** How many nodes a tree holds (placeholders left out). */
  function count(node) {
    if (!node) return 0;
    let n = node.placeholder ? 0 : 1;
    for (const c of node.children) n += count(c);
    return n;
  }

  return { parse, attrs, refId, resPath, count, list };
});
