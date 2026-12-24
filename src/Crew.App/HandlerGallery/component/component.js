// The component viewer's helpers without a page (tests/handlers/component.test.js).
(function (root, make) {
  const api = make();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.CrewComponent = api;
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const WIDTHS = { phone: 390, tablet: 768, desktop: 0 };

  /** The page of a component on its project's server. */
  function pageUrl(server, file, state, theme) {
    const q = new URLSearchParams({ file });
    if (state) q.set("state", state);
    if (theme) q.set("theme", theme);
    return `${server}/__crew/page?${q}`;
  }

  /**
   * Where a component returns nothing: the lines with "return null" (undefined, false, <></>) after it
   * starts (not a bare "return;": that's an effect's), as
   * [{line, text}]; the component is found by name, a default export by "export default".
   */
  function nothingAt(source, name) {
    const lines = String(source || "").split(/\r?\n/);
    const start = lines.findIndex((l) => (name && name !== "default" ? new RegExp(`\\b(?:function|const|class)\\s+${name}\\b`).test(l) : /^export\s+default\b/.test(l)));
    const found = [];
    for (let i = Math.max(0, start); i < lines.length; i++) {
      if (i > start && /^(?:export\s+)?(?:default\s+)?(?:async\s+)?(?:function|class)\s/.test(lines[i])) break; // the next one
      if (/\breturn\s+(?:null\b|undefined\b|false\b|<>\s*<\/>)/.test(lines[i])) found.push({ line: i + 1, text: lines[i].trim() });
    }
    return found;
  }

  /** The title and the words of a message from the page: {title, detail, at: {path, line} | null, error (for Claude)}. */
  function explain(m, info) {
    const name = info.component === "default" ? "The component" : info.component;
    if (m.kind === "empty") {
      const at = nothingAt(info.source, info.component);
      return at.length
        ? { title: `${name} drew nothing`, detail: at[0].text, at: { path: info.prefix + info.file, line: at[0].line }, error: `it draws nothing (probably: ${at.map((a) => a.text).join(" / ")})` }
        : { title: `${name} drew nothing`, detail: "Nothing in this state has a size, text or a colour.", at: null, error: "it draws nothing visible" };
    }
    const place = m.at || null;
    // Vite names a file by its full path, the runtime from the project's folder.
    const rel = place && (place.file || (String(place.path || "").replace(/\\/g, "/").toLowerCase().startsWith(info.root.toLowerCase() + "/")
      ? String(place.path).replace(/\\/g, "/").slice(info.root.length + 1) : ""));
    const example = /\.example\.tsx$/.test((rel || "").split("?")[0]);
    return {
      title: example ? "The example has a mistake" : `${name} couldn't be drawn`,
      detail: String(m.message || "It failed without saying why."),
      at: rel && !example ? { path: info.prefix + rel.split("?")[0], line: place.line || 1 } : null,
      error: String(m.message || "it failed"),
    };
  }

  /** The states menu's items (CrewMenu): the states, the picked one ticked, then New state and Edit example. */
  function menu(names, state) {
    return [...names.map((n, i) => ({ id: `s${i}`, label: n, icon: n === state ? "\uE73E" : "", on: n === state })), "-",
      { id: "new", label: "New state", icon: "\uE710" }, { id: "edit", label: "Edit example", icon: "\uE70F" }];
  }

  return { WIDTHS, pageUrl, nothingAt, explain, menu };
});
