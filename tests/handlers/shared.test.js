// Tests for the shared helpers every viewer uses: crew-handler.js (links, paths, sizes), crew-markdown.js (GitHub-style
// markdown), crew-zoom.js (the picture viewer's maths) and crew-diagram.js (the diagrams' sizes). Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery", "_shared");
const H = require(path.join(dir, "crew-handler.js"));
const M = require(path.join(dir, "crew-markdown.js"));
const Z = require(path.join(dir, "crew-zoom.js"));
const D = require(path.join(dir, "crew-diagram.js"));
const marked = require(path.join(dir, "vendor", "marked.umd.js"));
const hljs = require(path.join(dir, "vendor", "highlight.min.js"));

// ---- crew-handler.js

test("a relative link resolves against the file's folder", () => {
  assert.equal(H.resolvePath("docs/guide/a.md", "b.md"), "docs/guide/b.md");
  assert.equal(H.resolvePath("docs/guide/a.md", "./img/x.png"), "docs/guide/img/x.png");
  assert.equal(H.resolvePath("docs/guide/a.md", "../README.md"), "docs/README.md");
  assert.equal(H.resolvePath("docs/guide/a.md", "../../src/main.c"), "src/main.c");
  assert.equal(H.resolvePath("README.md", "docs/a.md"), "docs/a.md");
  assert.equal(H.resolvePath("docs/a.md", "sub/./x/../y.md"), "docs/sub/y.md");
});

test("the query and hash are dropped, %-escapes decoded, backslashes read as slashes", () => {
  assert.equal(H.resolvePath("docs/a.md", "b.md#install"), "docs/b.md");
  assert.equal(H.resolvePath("docs/a.md", "src/x.js?raw=1#L12"), "docs/src/x.js");
  assert.equal(H.resolvePath("docs/a.md", "my%20notes.md"), "docs/my notes.md");
  assert.equal(H.resolvePath("docs/a.md", "..\\src\\x.cs"), "src/x.cs");
  assert.equal(H.resolvePath("docs/a.md", "bad%zzname.md"), "docs/bad%zzname.md", "a broken escape stays as typed");
});

test("a leading slash starts at the repo's top", () => {
  assert.equal(H.resolvePath("docs/guide/a.md", "/src/app.js"), "src/app.js");
});

test("absolute, external, climbing and empty links resolve to nothing", () => {
  assert.equal(H.resolvePath("docs/a.md", "../../x.md"), null, "climbs above the top");
  assert.equal(H.resolvePath("a.md", "../x.md"), null);
  for (const href of ["https://x.com/a", "mailto:a@b.c", "javascript:alert(1)", "data:text/html,x", "//cdn.x/y.js", "C:\\x\\y.md", "file:///etc/passwd", "#top", "?q=1", "", null]) {
    assert.equal(H.resolvePath("docs/a.md", href), null, String(href));
  }
  assert.equal(H.resolvePath("docs/a.md", ".."), null, "the repo's top folder isn't a file");
});

test("line hashes give a line; other hashes don't", () => {
  assert.equal(H.lineOf("L12"), 12);
  assert.equal(H.lineOf("#L12"), 12);
  assert.equal(H.lineOf("L12-L20"), 12);
  assert.equal(H.lineOf("L7C3"), 7);
  assert.equal(H.lineOf("install"), null);
  assert.equal(H.lineOf("L0"), null);
  assert.equal(H.lineOf(""), null);
});

test("http, https and mailto open in the browser; nothing else does", () => {
  assert.ok(H.isExternal("https://example.com"));
  assert.ok(H.isExternal(" HTTP://example.com"));
  assert.ok(H.isExternal("mailto:a@b.c"));
  for (const h of ["javascript:alert(1)", "file:///x", "docs/a.md", "#x", "ftp://x", "", null]) assert.ok(!H.isExternal(h), String(h));
});

test("split, escape, sizes and extensions", () => {
  assert.deepEqual(H.split("a/b.md?x=1#L3"), { path: "a/b.md", query: "x=1", hash: "L3" });
  assert.deepEqual(H.split("#top"), { path: "", query: "", hash: "top" });
  assert.equal(H.esc(`<a href="x">'&'</a>`), "&lt;a href=&quot;x&quot;&gt;&#39;&amp;&#39;&lt;/a&gt;");
  assert.equal(H.size(0), "0 bytes");
  assert.equal(H.size(1), "1 byte");
  assert.equal(H.size(1023), "1023 bytes");
  assert.equal(H.size(1536), "1.5 KB");
  assert.equal(H.size(250 * 1024), "250 KB");
  assert.equal(H.size(5 * 1024 * 1024), "5 MB");
  assert.equal(H.size(-1), "");
  assert.equal(H.extOf("docs/A.Tar.GZ"), ".gz");
  assert.equal(H.extOf(".env"), "", "a dot file has no extension");
  assert.equal(H.extOf("Makefile"), "");
});

// ---- crew-markdown.js

test("heading ids follow GitHub: lower case, punctuation out, repeats numbered", () => {
  const slug = M.slugger();
  assert.equal(slug("Hello World"), "hello-world");
  assert.equal(slug("Hello World"), "hello-world-1");
  assert.equal(slug("Hello World"), "hello-world-2");
  assert.equal(slug("What's new? (v2.0)"), "whats-new-v20");
  assert.equal(slug("  C# & .NET  "), "c--net");
  assert.equal(slug("Ünïcode Wörds"), "ünïcode-wörds");
  assert.equal(slug("snake_case-and-dash"), "snake_case-and-dash");
});

test("front matter becomes rows; lists are joined, nested blocks kept as text", () => {
  const fm = M.frontMatter("---\ntitle: \"Hello: world\"\ntags:\n  - a\n  - 'b'\nauthor:\n  name: X\n  mail: y\ndraft: false # not yet\nempty:\n---\n# Body\n");
  assert.deepEqual(fm.rows, [["title", "Hello: world"], ["tags", "a, b"], ["author", "name: X\nmail: y"], ["draft", "false"], ["empty", ""]]);
  assert.equal(fm.body, "# Body\n");
  assert.deepEqual(M.frontMatter("---\n---\ntext").rows, []);
  assert.equal(M.frontMatter("---\n---\ntext").body, "text");
  assert.equal(M.frontMatter("# No front matter\n---\n").rows, null);
  assert.equal(M.frontMatter("\n---\na: 1\n---\n").rows, null, "only at the very top");
  assert.deepEqual(M.frontMatter("---\r\na: 1\r\n---\r\nx").rows, [["a", "1"]]);
  assert.deepEqual(M.frontMatter("---\ndesc: |\n  line one\n  line two\n---\n").rows, [["desc", "line one\nline two"]]);
});

test("GitHub alerts: the five kinds, case ignored; other quotes stay quotes", () => {
  const html = M.alertHtml("<p>[!warning]\nCareful <strong>now</strong>.</p>\n");
  assert.match(html, /^<div class="markdown-alert markdown-alert-warning">/);
  assert.match(html, /<p class="markdown-alert-title"><span class="crew-ico" aria-hidden="true">.<\/span>Warning<\/p>/);
  assert.match(html, /<p>Careful <strong>now<\/strong>.<\/p>/);
  for (const k of ["NOTE", "TIP", "IMPORTANT", "CAUTION"]) assert.match(M.alertHtml(`<p>[!${k}]\nx</p>`), new RegExp(`markdown-alert-${k.toLowerCase()}`));
  assert.equal(M.alertHtml("<p>[!DANGER]\nx</p>"), null);
  assert.equal(M.alertHtml("<p>Just a quote</p>"), null);
  assert.equal(M.alertHtml("<p>[!NOTE] text on the same line</p>"), null);
  assert.match(M.alertHtml("<p>[!NOTE]</p>\n<p>Second paragraph</p>"), /Note<\/p>\n<p>Second paragraph<\/p>/);
});

test("markdown renders like GitHub: ids, tasks, tables, alerts, highlighted code, front matter", () => {
  const md = M.create({ marked, hljs });
  const html = md.render([
    "---", "title: Demo", "---",
    "# Intro `code`", "", "## Intro code", "",
    "- [x] done", "- [ ] todo", "",
    "> [!TIP]", "> Use **this**.", "",
    "> A plain quote.", "",
    "| a | b |", "|---|--:|", "| 1 | 2 |", "",
    "```js", "const a = 1;", "```", "",
    "```nolang", "<raw>", "```", "",
    "[link](other.md#L3) ![pic](img/a.png)",
  ].join("\n"));
  assert.match(html, /<table class="crew-front"><tbody><tr><th>title<\/th><td>Demo<\/td><\/tr><\/tbody><\/table>/);
  assert.match(html, /<h1 id="intro-code">Intro <code>code<\/code><\/h1>/);
  assert.match(html, /<h2 id="intro-code-1">/);
  assert.match(html, /<li class="task-list-item"><input type="checkbox" class="task-list-item-checkbox" disabled checked> done<\/li>/);
  assert.match(html, /<li class="task-list-item"><input type="checkbox" class="task-list-item-checkbox" disabled> todo<\/li>/);
  assert.match(html, /markdown-alert-tip/);
  assert.match(html, /<blockquote>\n<p>A plain quote.<\/p>\n<\/blockquote>/);
  assert.match(html, /<div class="crew-table-wrap"><table>/);
  assert.match(html, /<th align="right">b<\/th>/);
  assert.match(html, /<pre class="crew-code"><code class="hljs language-js"><span class="hljs-keyword">const<\/span>/);
  assert.match(html, /<code class="hljs language-nolang">&lt;raw&gt;\n<\/code>/, "an unknown language is shown as plain text");
  assert.match(html, /<a href="other.md#L3">link<\/a>/);
  assert.match(html, /<img src="img\/a.png" alt="pic">/);
  assert.doesNotMatch(md.render("---\na: 1\n---\nx", { frontMatter: false }), /crew-front/);
});

test("ids stay unique across renders that share a slugger (a notebook's cells)", () => {
  const md = M.create({ marked });
  const slug = M.slugger();
  assert.match(md.render("# Setup", { slug }), /id="setup"/);
  assert.match(md.render("# Setup", { slug }), /id="setup-1"/);
  assert.match(md.render("# Setup"), /id="setup"/, "a new render starts again");
});

test("plain() reads rendered inline HTML back as text", () => {
  assert.equal(M.plain("A <code>b</code> &amp; <em>c</em> &lt;d&gt; &#39;e&#39;"), "A b & c <d> 'e'");
});

// ---- crew-zoom.js

test("fit shows the whole picture, centred, never above 100 %", () => {
  assert.deepEqual(Z.fit(2000, 1000, 1032, 532, 16), { z: 0.5, x: 16, y: 16 });
  const small = Z.fit(100, 50, 800, 600, 16);
  assert.equal(small.z, 1);
  assert.equal(small.x, 350);
  assert.equal(small.y, 275);
  assert.ok(Z.fit(1e6, 1e6, 100, 100).z >= Z.MIN, "never below the smallest zoom");
});

test("zooming at a point keeps that point of the picture under it", () => {
  const v = { z: 1, x: 10, y: 20 };
  const n = Z.zoomAt(v, 2, 110, 70);
  assert.equal(n.z, 2);
  // The picture's point (100, 50) was at (110, 70) and stays there.
  assert.equal(n.x + 100 * n.z, 110);
  assert.equal(n.y + 50 * n.z, 70);
  assert.equal(Z.zoomAt(v, 1000, 0, 0).z, Z.MAX);
  assert.equal(Z.zoomAt(v, 0, 0, 0).z, Z.MIN);
});

test("panning keeps the picture in view, centred where it is smaller than the window", () => {
  assert.deepEqual(Z.constrain({ z: 1, x: -500, y: 40 }, 100, 100, 400, 300), { z: 1, x: 150, y: 100 });
  assert.deepEqual(Z.constrain({ z: 2, x: 50, y: -5000 }, 400, 400, 400, 300), { z: 2, x: 0, y: -500 });
});

test("zoom steps go to the next round value", () => {
  assert.equal(Z.step(1, 1), 1.25);
  assert.equal(Z.step(1, -1), 0.75);
  assert.equal(Z.step(0.8, 1), 1);
  assert.equal(Z.step(0.8, -1), 0.75);
  assert.equal(Z.step(Z.MAX, 1), Z.MAX);
  assert.equal(Z.step(Z.MIN, -1), Z.MIN);
  assert.equal(Z.percent(0.5), "50%");
  assert.equal(Z.percent(16), "1,600%");
});

test("an SVG's size comes from width/height, else its viewBox", () => {
  assert.deepEqual(Z.svgSize('<svg xmlns="http://www.w3.org/2000/svg" width="120" height="80px">'), { w: 120, h: 80 });
  assert.deepEqual(Z.svgSize("<svg viewBox='0 0 24 12'><path/></svg>"), { w: 24, h: 12 });
  assert.deepEqual(Z.svgSize('<svg width="48" viewBox="0,0,24,12">'), { w: 48, h: 24 });
  assert.deepEqual(Z.svgSize('<svg width="100%" height="100%" viewBox="0 0 10 20">'), { w: 10, h: 20 });
  assert.equal(Z.svgSize("<svg>"), null);
  assert.equal(Z.svgSize("not svg"), null);
});

test("the middle button's drag: the content follows the pointer, never past the top or the left", () => {
  assert.deepEqual(H.panned({ left: 40, top: 300 }, { x: 500, y: 500 }, { x: 470, y: 380 }), { left: 70, top: 420 });
  assert.deepEqual(H.panned({ left: 10, top: 20 }, { x: 0, y: 0 }, { x: 50, y: 90 }), { left: 0, top: 0 });
});

test("a box scrolls along an axis only when its overflow lets it and its content is longer", () => {
  assert.equal(H.scrolls("auto", 900, 400), true);
  assert.equal(H.scrolls("scroll", 900, 400), true);
  assert.equal(H.scrolls("hidden", 900, 400), false);
  assert.equal(H.scrolls("visible", 900, 400), false);
  assert.equal(H.scrolls("auto", 400, 400), false);
});

// ---- crew-diagram.js

test("a diagram's size: width and height in px, pt or plain numbers, else its viewBox", () => {
  assert.deepEqual(D.svgSize('<svg width="625pt" height="131pt" viewBox="0 0 625 131">'), { w: 625 * 4 / 3, h: 131 * 4 / 3 });
  assert.deepEqual(D.svgSize("<svg xmlns='http://www.w3.org/2000/svg' width='300px' height='120'>"), { w: 300, h: 120 });
  // Mermaid's: width 100% and a max-width style, so the viewBox says.
  assert.deepEqual(D.svgSize('<svg id="m" width="100%" style="max-width: 928px;" viewBox="-8 -8 928.5 185">'), { w: 928.5, h: 185 });
  assert.deepEqual(D.svgSize('<?xml version="1.0"?>\n<svg viewBox="0,0,40,20"><svg width="9" height="9"/></svg>'), { w: 40, h: 20 });
  assert.equal(D.svgSize("<svg>"), null);
  assert.equal(D.svgSize("not svg"), null);
  assert.equal(D.svgSize('<svg width="0" height="10" viewBox="0 0 0 0">'), null);
});

test("a diagram's PNG is twice its size, its longest side at most 16000 px", () => {
  assert.deepEqual(D.pngSize(625, 131), { w: 1250, h: 262 });
  assert.deepEqual(D.pngSize(20000, 1000), { w: 16000, h: 800 });
  assert.deepEqual(D.pngSize(0.2, 0.2), { w: 1, h: 1 });
});
