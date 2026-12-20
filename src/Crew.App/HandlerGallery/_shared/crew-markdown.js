// Markdown → HTML the way GitHub shows it: heading ids, tables, task lists, highlighted code, GitHub alerts
// (> [!NOTE] …) and front matter as a small table. Used by the markdown and notebook viewers.
// Loaded by the pages (window.CrewMarkdown, with marked, DOMPurify and hljs from ../_shared/vendor) and by the node
// tests (module.exports; they pass marked in and leave the sanitising out).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.CrewMarkdown = make();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  const esc = (s) => String(s == null ? "" : s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);

  const ENTITIES = { amp: "&", lt: "<", gt: ">", quot: '"', "#39": "'", nbsp: " " };
  /** Rendered inline HTML → its text (tags dropped, the usual entities read back). */
  function plain(html) {
    return String(html).replace(/<[^>]*>/g, "").replace(/&(amp|lt|gt|quot|#39|nbsp);/g, (_, e) => ENTITIES[e])
      .replace(/&#(\d+);/g, (_, n) => String.fromCodePoint(+n));
  }

  /**
   * GitHub's heading ids: lower case, punctuation dropped, spaces to dashes; a repeat gets -1, -2, ….
   * Returns a function that gives each heading text its id; one per document.
   */
  function slugger() {
    const seen = Object.create(null);
    return function slug(text) {
      const original = String(text == null ? "" : text).toLowerCase().trim()
        .replace(/[^\p{L}\p{M}\p{N}\p{Pc}\- ]/gu, "")
        .replace(/ /g, "-");
      let result = original;
      while (Object.prototype.hasOwnProperty.call(seen, result)) {
        seen[original]++;
        result = `${original}-${seen[original]}`;
      }
      seen[result] = 0;
      return result;
    };
  }

  const unquote = (v) => {
    const m = /^(["'])([\s\S]*)\1$/.exec(v);
    return m ? m[2] : v;
  };

  /** A front matter's YAML as [key, value] rows for display: top-level keys; lists joined; nested blocks as text. */
  function yamlRows(src) {
    const rows = [];
    let cur = null;
    for (const line of String(src).split(/\r?\n/)) {
      const top = /^([^\s#-][^:]*?|"[^"]*"|'[^']*'):(?:[ \t]+(.*))?$/.exec(line);
      if (top && !/^\s/.test(line)) {
        cur = { key: unquote(top[1].trim()), value: (top[2] || "").replace(/[ \t]+#.*$/, "").trim(), more: [] };
        rows.push(cur);
      } else if (/^\s*(#.*)?$/.test(line)) {
        if (cur && cur.more.length) cur.more.push("");
      } else if (cur) cur.more.push(line);
      else rows.push((cur = { key: "", value: line.trim(), more: [] }));
    }
    return rows.map((r) => {
      const more = r.more.slice();
      while (more.length && !more[more.length - 1].trim()) more.pop();
      if (!more.length) return [r.key, unquote(r.value)];
      const indent = Math.min(...more.filter((l) => l.trim()).map((l) => /^\s*/.exec(l)[0].length));
      const lines = more.map((l) => l.slice(indent));
      if (lines.every((l) => !l.trim() || /^- /.test(l))) return [r.key, lines.filter((l) => l.trim()).map((l) => unquote(l.slice(2).trim())).join(", ")];
      if (/^[|>][+-]?$/.test(r.value)) return [r.key, lines.join(r.value[0] === ">" ? " " : "\n").trim()];
      return [r.key, (r.value ? r.value + "\n" : "") + lines.join("\n")];
    });
  }

  /** Splits YAML front matter (--- … --- at the very top) from the body. rows: null when there is none. */
  function frontMatter(text) {
    const s = String(text == null ? "" : text);
    const m = /^\uFEFF?---[ \t]*\r?\n(?:([\s\S]*?)\r?\n)?(?:---|\.\.\.)[ \t]*(?:\r?\n|$)/.exec(s);
    if (!m) return { rows: null, body: s };
    return { rows: yamlRows(m[1] || ""), body: s.slice(m[0].length) };
  }

  const ALERTS = {
    note: { title: "Note", icon: "\uE946" },
    tip: { title: "Tip", icon: "\uEA80" },
    important: { title: "Important", icon: "\uE8BD" },
    warning: { title: "Warning", icon: "\uE7BA" },
    caution: { title: "Caution", icon: "\uE783" },
  };
  const ALERT_START = /^<p>\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\][ \t]*(?:\n|<br>\n?|(?=<\/p>))/i;

  /** A blockquote's inner HTML → a GitHub alert when it starts with [!NOTE] and the like; null otherwise. */
  function alertHtml(inner) {
    const m = ALERT_START.exec(inner);
    if (!m) return null;
    const kind = m[1].toLowerCase();
    const a = ALERTS[kind];
    const rest = ("<p>" + inner.slice(m[0].length)).replace(/^<p>\s*<\/p>\n?/, "");
    return `<div class="markdown-alert markdown-alert-${kind}"><p class="markdown-alert-title">`
      + `<span class="crew-ico" aria-hidden="true">${a.icon}</span>${a.title}</p>\n${rest}</div>\n`;
  }

  function frontTable(rows) {
    if (!rows || !rows.length) return "";
    return `<table class="crew-front"><tbody>${rows.map(([k, v]) => `<tr><th>${esc(k)}</th><td>${esc(v)}</td></tr>`).join("")}</tbody></table>\n`;
  }

  const PURIFY = { FORBID_TAGS: ["style", "form"], FORBID_ATTR: ["style"] };

  /**
   * A renderer. lib: { marked (required), hljs, DOMPurify } (the page passes the globals).
   * render(text, { frontMatter = true, slug }) → HTML; pass a shared `slug` (slugger()) to keep ids unique across calls.
   */
  function create(lib) {
    const { marked, hljs, DOMPurify } = lib || {};
    if (!marked) throw new Error("marked is needed");
    let slug = slugger();
    const md = new marked.Marked({ gfm: true, breaks: false });
    md.use({
      renderer: {
        heading({ tokens, depth }) {
          const inner = this.parser.parseInline(tokens);
          return `<h${depth} id="${esc(slug(plain(inner)))}">${inner}</h${depth}>\n`;
        },
        code({ text, lang }) {
          const language = String(lang || "").trim().split(/\s+/)[0].toLowerCase();
          let html = null;
          if (hljs && language && hljs.getLanguage(language)) {
            try { html = hljs.highlight(text, { language, ignoreIllegals: true }).value; } catch { html = null; }
          }
          return `<pre class="crew-code"><code class="hljs${language ? ` language-${esc(language)}` : ""}">${html == null ? esc(text) : html}\n</code></pre>\n`;
        },
        blockquote({ tokens }) {
          const inner = this.parser.parse(tokens);
          return alertHtml(inner) || `<blockquote>\n${inner}</blockquote>\n`;
        },
        listitem(item) {
          const inner = this.parser.parse(item.tokens);
          return item.task ? `<li class="task-list-item">${inner}</li>\n` : `<li>${inner}</li>\n`;
        },
        checkbox({ checked }) {
          return `<input type="checkbox" class="task-list-item-checkbox" disabled${checked ? " checked" : ""}> `;
        },
        table(token) {
          // GitHub scrolls a wide table inside the text column.
          const html = marked.Renderer.prototype.table.call(this, token);
          return `<div class="crew-table-wrap">${html}</div>\n`;
        },
      },
    });
    return {
      render(text, opts) {
        const o = opts || {};
        slug = o.slug || slugger();
        const fm = o.frontMatter === false ? { rows: null, body: String(text == null ? "" : text) } : frontMatter(text);
        const html = frontTable(fm.rows) + md.parse(fm.body);
        return DOMPurify ? DOMPurify.sanitize(html, PURIFY) : html;
      },
    };
  }

  return { create, slugger, frontMatter, yamlRows, alertHtml, plain, PURIFY };
});
