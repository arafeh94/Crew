// Checks every handler in the gallery: its meta.json, a viewer's page and the files it loads, a language pack's
// language.json (every regex compiles the way Monarch compiles it, every token is one Crew's code theme colours,
// every state a rule goes to exists). Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");

const GALLERY = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery");
const slugs = fs.readdirSync(GALLERY, { withFileTypes: true }).filter((d) => d.isDirectory() && d.name !== "_shared").map((d) => d.name).sort();
const read = (...p) => fs.readFileSync(path.join(GALLERY, ...p), "utf8");
const metas = Object.fromEntries(slugs.map((s) => [s, JSON.parse(read(s, "meta.json"))]));

const COLORS = ["accent", "success", "warning", "critical", "info", "review"];
const TOKENS = ["keyword", "keyword.flow", "storage", "string", "string.escape", "regexp", "number", "comment", "comment.doc", "type",
  "type.identifier", "constant", "predefined", "variable.predefined", "variable", "annotation", "metatag", "tag", "attribute.name",
  "attribute.value", "key", "delimiter", "operator", "identifier", "function", "string.doc"];

test("the gallery has the handlers Crew expects", () => {
  for (const s of ["markdown", "pdf", "word", "spreadsheet", "csv", "image", "svg", "media", "json", "html", "notebook", "env", "font",
    "godot-scene", "zip", "gdscript", "godot-resource", "godot-shader", "dotenv", "toml", "makefile", "ignore", "groovy", "nginx", "cmake", "docker-extras", "jinja", "pseudocode", "sql", "vectorcraft", "deckcraft", "component"]) {
    assert.ok(slugs.includes(s), `missing handler ${s}`);
  }
  for (const s of slugs) assert.match(s, /^[a-z0-9][a-z0-9-]*$/, `slug ${s}`);
  assert.ok(!slugs.includes("react"), "React preview is retired: the component viewer draws through the project's own Vite");
});

// A handler's skill.md (FileSkills): what an AI agent reads before it reads or makes the handler's files. Crew gives
// at most 16000 characters of one (FileSkills.MaxText).
test("every skill.md is a short Markdown guide with a title", () => {
  const withSkill = slugs.filter((s) => fs.existsSync(path.join(GALLERY, s, "skill.md")));
  for (const s of ["figcraft", "sql", "mermaid", "graphviz", "drawio", "postman", "vectorcraft", "deckcraft", "spreadsheet", "word", "pdf"]) assert.ok(withSkill.includes(s), `${s} has a skill`);
  for (const s of withSkill) {
    const text = read(s, "skill.md");
    assert.match(text, /^# \S/, `${s}: starts with a title`);
    assert.ok(text.length > 200 && text.length <= 16000, `${s}: ${text.length} characters`);
    assert.equal((text.match(/```/g) || []).length % 2, 0, `${s}: every code block is closed`);
  }
});

test("every meta.json's writes is self, sidecar, both or absent; only the design viewer writes", () => {
  for (const slug of slugs) assert.ok([undefined, "self", "sidecar", "self sidecar"].includes(metas[slug].writes), `${slug}: writes ${JSON.stringify(metas[slug].writes)}`);
  const writers = Object.fromEntries(slugs.filter((s) => metas[s].writes !== undefined).map((s) => [s, metas[s].writes]));
  // FigCraft: a FigCraft document's comments inside it, a Figma file's beside it.
  assert.deepEqual(writers, { figcraft: "self sidecar" });
  assert.ok(!slugs.includes("figma"), "every design file opens in FigCraft");
  for (const ext of [".figcraft", ".fig", ".figma", ".xfig"]) assert.ok(metas.figcraft.extensions.includes(ext), `FigCraft opens ${ext}`);
});

for (const slug of slugs) {
  test(`${slug}: meta.json has every field, with valid values`, () => {
    const m = metas[slug];
    assert.equal(typeof m.name, "string");
    assert.ok(m.name.length > 0 && m.name.length <= 24, `name "${m.name}" is 1–24 characters`);
    assert.match(m.version, /^\d{1,4}(\.\d{1,4}){0,3}$/);
    assert.ok(["viewer", "language"].includes(m.type), `type ${m.type}`);
    assert.equal([...m.icon].length, 1, "icon is one character");
    const cp = m.icon.codePointAt(0);
    assert.ok(cp >= 0xe000 && cp <= 0xf8ff, "icon is a Segoe Fluent Icons glyph (private use area)");
    assert.ok(COLORS.includes(m.color), `color ${m.color}`);
    assert.equal(typeof m.description, "string");
    assert.ok(m.description.length > 10 && /[.]$/.test(m.description), "description is a sentence");
    for (const k of ["extensions", "filenames", "prefixes"]) assert.ok(Array.isArray(m[k]), `${k} is a list`);
    assert.ok(m.extensions.length + m.filenames.length + m.prefixes.length > 0, "it matches some files");
    for (const e of m.extensions) assert.match(e, /^\.[a-z0-9][a-z0-9._+-]*$/, `extension ${e} is lower case with its dot`);
    for (const f of m.filenames) assert.ok(typeof f === "string" && f && !/[\\/]/.test(f), `file name ${f}`);
    for (const p of m.prefixes) assert.ok(typeof p === "string" && p && !/[\\/]/.test(p), `prefix ${p}`);
    assert.equal(typeof m.preinstalled, "boolean");
    if (m.type === "viewer") {
      assert.ok(["text", "binary"].includes(m.mode), `mode ${m.mode}`);
      if (m.mode === "text") assert.ok(["preview", "code"].includes(m.start), `start ${m.start}`);
      else assert.equal(m.start, undefined, "a binary viewer has no start");
      if (m.editor !== undefined) {
        // The page that edits the format (the Editor view): one of the handler's own pages, for a text file.
        assert.equal(m.mode, "text", "only a text viewer has an editor");
        assert.match(m.editor, /^[a-z0-9][a-z0-9_-]*\.html$/i, `editor ${m.editor} is a page of the handler's folder`);
        assert.ok(fs.existsSync(path.join(GALLERY, slug, m.editor)), `editor ${m.editor} exists`);
      }
      // What the viewer may write, checked by Crew on each write (ViewerWrites.Allows): its own file, or the file
      // beside it. None declared: it writes nothing (an export through the user's picker is always allowed).
      if (m.writes !== undefined) assert.ok(["self", "sidecar", "self sidecar"].includes(m.writes), `writes ${JSON.stringify(m.writes)} is "self", "sidecar" or both`);
      // A database viewer (its file's database through Crew: the SQL package), its commands in Crew's menus, and a
      // script of its own folder the code view loads for its language's suggestions (FileHandlers.cs reads the same).
      if (m.database !== undefined) {
        assert.equal(typeof m.database, "boolean");
        assert.equal(m.mode, "text", "only a text viewer has a database");
      }
      if (m.commands !== undefined) {
        assert.ok(Array.isArray(m.commands) && m.commands.length <= 8, "commands is a short list");
        for (const c of m.commands) {
          assert.match(c.id, /^[a-z][a-z0-9-]{0,31}$/, `command id ${c.id}`);
          assert.ok(typeof c.label === "string" && c.label.length > 0 && c.label.length <= 40, `command label ${c.label}`);
          if (c.icon !== undefined) assert.equal([...c.icon].length, 1, "a command's icon is one glyph");
        }
        assert.equal(new Set(m.commands.map((c) => c.id)).size, m.commands.length, "command ids differ");
      }
      if (m.completion !== undefined) {
        assert.match(m.completion, /^[a-z0-9][a-z0-9_-]*\.js$/i, `completion ${m.completion} is a script of the handler's folder`);
        assert.ok(fs.existsSync(path.join(GALLERY, slug, m.completion)), `completion ${m.completion} exists`);
        assert.match(m.language, /^[a-z][a-z0-9-]{0,31}$/, "a completion names its code language");
      }
    } else {
      assert.equal(m.mode, undefined, "a language pack has no mode");
      assert.equal(m.writes, undefined, "a language pack writes nothing");
      assert.equal(m.start, undefined, "a language pack has no start");
      assert.equal(m.editor, undefined, "a language pack has no editor");
    }
  });

  if (metas[slug].editor) {
    test(`${slug}: its editor page loads the helper and the shared look`, () => {
      const html = read(slug, metas[slug].editor);
      assert.match(html, /<script src="\.\.\/_shared\/crew-handler\.js"><\/script>/);
      assert.match(html, /\.\.\/_shared\/crew-handler\.css/);
      assert.doesNotMatch(html.replace(/<script>[\s\S]*?<\/script>|<style>[\s\S]*?<\/style>/g, ""), /\stitle="/, "no hover tooltips: data-hint");
    });
  }

  if (metas[slug].type === "viewer") {
    test(`${slug}: the page and every file it loads are there, nothing from the internet`, () => {
      const html = read(slug, "index.html");
      const markup = html.replace(/<script>[\s\S]*?<\/script>|<style>[\s\S]*?<\/style>/g, "");
      assert.match(html, /^<!DOCTYPE html>/i);
      assert.match(html, /<script src="\.\.\/_shared\/crew-handler\.js"><\/script>/, "loads the helper");
      assert.match(html, /\.\.\/_shared\/crew-handler\.css/, "uses the shared look");
      for (const [, attr] of markup.matchAll(/<(?:script|link|img|iframe)\b[^>]*?\s(?:src|href)="([^"]+)"/g)) {
        assert.ok(!/^(https?:)?\/\//i.test(attr), `${attr} is loaded from the internet`);
        const file = path.join(GALLERY, slug, attr);
        assert.ok(file.startsWith(GALLERY), `${attr} stays in the gallery`);
        assert.ok(fs.existsSync(file), `${attr} exists`);
      }
      assert.doesNotMatch(markup, /\stitle="/, "no hover tooltips");
    });
  }

  if (metas[slug].type === "language") {
    test(`${slug}: language.json compiles as Monarch would, with Crew's token names`, () => {
      const lang = JSON.parse(read(slug, "language.json"));
      assert.match(lang.id, /^[a-z][a-z0-9-]*$/);
      assert.ok(Array.isArray(lang.aliases) && lang.aliases.length > 0 && lang.aliases.every((a) => typeof a === "string" && a));
      assert.equal(typeof lang.existing, "boolean");
      if (lang.existing) {
        assert.equal(lang.grammar, undefined, "an existing language brings no grammar");
        return;
      }
      checkGrammar(lang.grammar);
      checkConfiguration(lang.configuration);
    });
  }
}

test("the .env viewer has an editor (its own page, in the Editor view)", () => {
  assert.equal(metas.env.editor, "index.html");
  assert.match(metas.env.version, /^2\./);
});

test("no two viewers, and no two language packs, claim the same file", () => {
  for (const type of ["viewer", "language"]) {
    const seen = new Map();
    for (const s of slugs.filter((x) => metas[x].type === type)) {
      const m = metas[s];
      for (const k of [...m.extensions.map((e) => `ext:${e}`), ...m.filenames.map((f) => `name:${f.toLowerCase()}`), ...m.prefixes.map((p) => `prefix:${p.toLowerCase()}`)]) {
        assert.ok(!seen.has(k), `${k} is claimed by ${seen.get(k)} and ${s}`);
        seen.set(k, s);
      }
    }
  }
});

test("language packs have different ids", () => {
  const ids = slugs.filter((s) => metas[s].type === "language").map((s) => JSON.parse(read(s, "language.json")).id);
  assert.equal(new Set(ids).size, ids.length);
});

test("every vendored library comes with its licence", () => {
  const dirs = [path.join(GALLERY, "_shared", "vendor"), ...slugs.map((s) => path.join(GALLERY, s, "vendor"))].filter((d) => fs.existsSync(d));
  for (const d of dirs) {
    const files = fs.readdirSync(d);
    const libs = files.filter((f) => f.endsWith(".js"));
    assert.ok(libs.length > 0, `${d} has libraries`);
    assert.ok(files.some((f) => /LICENSE/i.test(f)), `${d} has a licence file`);
    for (const f of libs) assert.doesNotMatch(fs.readFileSync(path.join(d, f), "utf8"), /sourceMappingURL=/, `${f} points at no missing source map`);
  }
});

// ---------------------------------------------------------------- Monarch, the parts it checks when it compiles

/** A regex string as Monarch builds it: @@ is a literal @, @name is the text of the attribute `name`. */
function monarchRegex(lexer, src, where) {
  assert.equal(typeof src, "string", `${where}: a regex is a string`);
  assert.doesNotMatch(src, /\$[sS]\d/, `${where}: no $Sn state references in a regex`);
  let s = src.replace(/@@/g, "\u0001");
  for (let n = 0; n < 5 && /@\w/.test(s); n++) {
    s = s.replace(/@(\w+)/g, (_, a) => {
      assert.equal(typeof lexer[a], "string", `${where}: @${a} must be a string attribute`);
      return lexer[a] ? `(?:${lexer[a]})` : "";
    });
  }
  s = s.replace(/\u0001/g, "@");
  try {
    return new RegExp(`^(?:${s.replace(/^\^/, "")})`, (lexer.ignoreCase ? "i" : "") + (lexer.unicode ? "u" : ""));
  } catch (e) {
    assert.fail(`${where}: ${src} doesn't compile: ${e.message}`);
  }
}

function stateExists(tokenizer, next) {
  let name = next.replace(/^@/, "");
  for (;;) {
    if (Object.prototype.hasOwnProperty.call(tokenizer, name)) return true;
    const dot = name.lastIndexOf(".");
    if (dot < 0) return false;
    name = name.slice(0, dot);
  }
}

function checkNext(tokenizer, next, where) {
  assert.equal(typeof next, "string", `${where}: next is a string`);
  if (/^@(pop|push|popall)$/.test(next)) return;
  if (next.includes("$")) return; // filled in from the match; Monarch checks it while tokenizing
  assert.ok(stateExists(tokenizer, next), `${where}: state ${next} exists`);
}

function checkToken(token, where) {
  assert.equal(typeof token, "string", `${where}: token is a string`);
  assert.ok(token === "" || TOKENS.some((t) => token === t || token.startsWith(`${t}.`)), `${where}: token "${token}" isn't one Crew colours`);
}

function checkAction(lexer, action, where, groups) {
  if (typeof action === "string") return checkToken(action, where);
  if (Array.isArray(action)) {
    assert.equal(action.length, groups, `${where}: one action per regex group`);
    action.forEach((a, i) => checkAction(lexer, a, `${where}[${i}]`, 0));
    return;
  }
  assert.ok(action && typeof action === "object", `${where}: an action is a token, a list or an object`);
  if (action.cases) {
    for (const [guard, a] of Object.entries(action.cases)) {
      const m = /^(?:\$(?:#|\d\d?))?@(\w+)$/.exec(guard);
      if (m && m[1] !== "default" && m[1] !== "eos") assert.ok(Array.isArray(lexer[m[1]]), `${where}: case ${guard} names a word list`);
      checkAction(lexer, a, `${where} case ${guard}`, groups);
    }
    return;
  }
  checkToken(action.token, where);
  if (action.next != null) checkNext(lexer.tokenizer, action.next, where);
  if (action.switchTo != null) checkNext(lexer.tokenizer, action.switchTo, where);
}

function checkGrammar(g) {
  assert.ok(g && typeof g === "object", "a grammar");
  const tok = g.tokenizer;
  assert.ok(tok && typeof tok === "object" && tok.root, "a tokenizer with a root state");
  for (const [state, rules] of Object.entries(tok)) {
    assert.ok(Array.isArray(rules) && rules.length, `state ${state} has rules`);
    rules.forEach((rule, i) => {
      const where = `${state}[${i}]`;
      if (!Array.isArray(rule)) {
        assert.ok(rule && typeof rule.include === "string", `${where}: a rule is a list or an include`);
        assert.ok(Object.prototype.hasOwnProperty.call(tok, rule.include.replace(/^@/, "")), `${where}: include ${rule.include} exists`);
        return;
      }
      assert.ok(rule.length === 2 || rule.length === 3, `${where}: [regex, action] or [regex, action, next]`);
      const re = monarchRegex(g, rule[0], where);
      const groups = new RegExp(`${re.source}|`, re.flags).exec("").length - 1;
      if (rule.length === 3) {
        assert.ok(typeof rule[1] === "string" || (rule[1] && !Array.isArray(rule[1])), `${where}: a next state needs a single action`);
        checkNext(tok, rule[2], where);
      }
      checkAction(g, rule[1], where, groups);
    });
  }
}

function checkConfiguration(c) {
  assert.ok(c && typeof c === "object", "a configuration");
  assert.ok(c.comments && (typeof c.comments.lineComment === "string" || Array.isArray(c.comments.blockComment)), "comments");
  for (const b of c.brackets || []) assert.ok(Array.isArray(b) && b.length === 2 && b.every((x) => typeof x === "string"), "brackets are pairs");
  for (const k of ["autoClosingPairs", "surroundingPairs"]) {
    for (const p of c[k] || []) assert.ok(typeof p.open === "string" && typeof p.close === "string", `${k} are {open, close}`);
  }
  // The code page makes RegExps of these (main.js languageConfig) and of nothing else in a configuration.
  for (const [k, v] of Object.entries(c.indentationRules || {})) {
    assert.equal(typeof v, "string", `indentationRules.${k} is a pattern`);
    assert.doesNotThrow(() => new RegExp(v), `indentationRules.${k} compiles`);
  }
  assert.equal(c.folding?.markers, undefined, "folding markers would reach Monaco as text, not RegExps");
}

test("the grammar check itself catches mistakes", () => {
  const base = (rules, extra) => ({ tokenizer: { root: rules }, ...extra });
  assert.throws(() => checkGrammar(base([["(", "keyword"]])), /doesn't compile/);
  assert.throws(() => checkGrammar(base([["a", "white"]])), /isn't one Crew colours/);
  assert.throws(() => checkGrammar(base([["a", "string", "@nowhere"]])), /exists/);
  assert.throws(() => checkGrammar(base([["@word", "keyword"]])), /string attribute/);
  assert.throws(() => checkGrammar(base([["(a)(b)", ["keyword"]]])), /one action per regex group/);
  assert.throws(() => checkGrammar(base([["(a)(b)", ["keyword", "string"], "@root"]])), /single action/);
  assert.throws(() => checkGrammar(base([["\\w+", { cases: { "@words": "keyword" } }]])), /word list/);
  checkGrammar({
    digits: "\\d+",
    tokenizer: {
      root: [["@@x", "annotation"], ["@digits", "number"], ["(a)(b)", ["keyword", { token: "string", next: "@str.x" }]]],
      str: [["\"", "string", "@pop"]],
    },
  });
});
