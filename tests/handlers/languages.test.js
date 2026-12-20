// Runs language packs' grammars over sample text the way Monaco's Monarch does, and checks what each piece is coloured
// as. gallery.test.js checks every grammar compiles; this checks a grammar does what it says. Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");

const GALLERY = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery");
const grammarOf = (slug) => JSON.parse(fs.readFileSync(path.join(GALLERY, slug, "language.json"), "utf8")).grammar;

// ---------------------------------------------------------------- a Monarch tokenizer

/**
 * Monarch as Monaco runs it, the parts Crew's packs use: @attribute regexes, includes, ^ rules, a token per regex
 * group, cases on word lists and on $Sn, next / switchTo / @pop, the default token for a character no rule takes.
 * tokenize(text) gives each line's tokens as [text, token] pairs without the tokenPostfix, neighbours with the same
 * token joined (as Monaco shows them).
 */
function monarch(g) {
  const regex = (src) => {
    let s = src.replace(/@@/g, "\u0001");
    for (let n = 0; n < 5 && /@\w/.test(s); n++) s = s.replace(/@(\w+)/g, (_, a) => `(?:${g[a]})`);
    return new RegExp(`^(?:${s.replace(/\u0001/g, "@")})`, (g.ignoreCase ? "i" : "") + (g.unicode ? "u" : ""));
  };
  const flatten = (state) =>
    g.tokenizer[state].flatMap((r) => {
      if (!Array.isArray(r)) return flatten(r.include.replace(/^@/, ""));
      const [src, action, next] = r;
      const atStart = src.startsWith("^");
      return [{ re: regex(atStart ? src.slice(1) : src), atStart, src, action: next == null ? action : typeof action === "string" ? { token: action, next } : { ...action, next } }];
    });
  const cache = new Map();
  const rulesOf = (state) => {
    let s = state;
    while (!Object.prototype.hasOwnProperty.call(g.tokenizer, s)) {
      const dot = s.lastIndexOf(".");
      if (dot < 0) throw new Error(`no state ${state}`);
      s = s.slice(0, dot);
    }
    if (!cache.has(s)) cache.set(s, flatten(s));
    return cache.get(s);
  };
  const parts = (state) => [state, ...state.split(".")];
  const fill = (s, m, state) => s.replace(/\$(S?)(\d\d?)|\$#/g, (all, S, n) => (all === "$#" ? m[0] : S ? parts(state)[+n] : m[+n]) ?? "");
  const guard = (key, id, state) => {
    if (key === "@default") return true;
    let k = /^@(\w+)$/.exec(key);
    if (k) return g[k[1]].includes(id);
    k = /^\$S(\d\d?)==(\w*)$/.exec(key);
    if (k) return parts(state)[+k[1]] === k[2];
    throw new Error(`case ${key} isn't one this runner knows`);
  };
  const resolve = (action, id, state) => {
    if (typeof action === "string") return { token: action };
    if (action.cases) {
      const hit = Object.entries(action.cases).find(([k]) => guard(k, id, state));
      if (!hit) throw new Error(`no case takes "${id}"`);
      return resolve(hit[1], id, state);
    }
    return action;
  };

  return function tokenize(text) {
    const stack = ["root"];
    const go = (a, m) => {
      const state = stack[stack.length - 1];
      if (a.next != null) {
        const next = a.next.replace(/^@/, "");
        if (next === "pop") {
          if (stack.length < 2) throw new Error("pop from an empty stack");
          stack.pop();
        } else if (next === "popall") stack.length = 1;
        else stack.push(next === "push" ? state : fill(next, m, state));
      }
      if (a.switchTo != null) stack[stack.length - 1] = fill(a.switchTo.replace(/^@/, ""), m, state);
    };
    return text.split(/\r?\n/).map((line) => {
      const out = [];
      const add = (text, token) => {
        if (!text) return;
        const last = out[out.length - 1];
        if (last && last[1] === token) last[0] += text;
        else out.push([text, token]);
      };
      for (let pos = 0; pos < line.length; ) {
        const state = stack[stack.length - 1];
        const rest = line.slice(pos);
        let m = null;
        const rule = rulesOf(state).find((r) => !(r.atStart && pos > 0) && (m = r.re.exec(rest)));
        if (!rule) {
          add(rest[0], g.defaultToken ?? "");
          pos++;
          continue;
        }
        if (Array.isArray(rule.action)) {
          assert.equal(m.length - 1, rule.action.length, `${rule.src}: one token per group`);
          assert.ok(m.slice(1).every((x) => x !== undefined) && m.slice(1).join("") === m[0], `${rule.src}: the groups cover the match`);
          rule.action.forEach((a, i) => {
            const t = resolve(a, m[i + 1], stack[stack.length - 1]);
            add(m[i + 1], t.token);
            go(t, m);
          });
        } else {
          const t = resolve(rule.action, m[0], state);
          if (!m[0] && t.next == null && t.switchTo == null) throw new Error(`${rule.src}: no progress`);
          add(m[0], t.token);
          go(t, m);
        }
        pos += m[0].length;
      }
      return out;
    });
  };
}

/** Each [text, token] comes out, in this order (other tokens may come between). */
function colours(lines, expected) {
  const toks = lines.flat();
  let i = 0;
  for (const [text, token] of expected) {
    while (i < toks.length && toks[i][0] !== text) i++;
    assert.ok(i < toks.length, `"${text}" is a token (in order) in ${JSON.stringify(toks)}`);
    assert.equal(toks[i][1], token, `"${text}" is ${token}`);
    i++;
  }
}

test("the runner does what Monarch does with groups, cases and states", () => {
  const run = monarch({
    words: ["a"],
    tokenizer: {
      root: [["(x)(y)", ["keyword", { token: "string", next: "@s.q" }]], ["\\w", { cases: { "@words": "keyword", "@default": "identifier" } }]],
      s: [["z", { cases: { "$S2==q": { token: "number", next: "@pop" }, "@default": "string" } }]],
    },
  });
  assert.deepEqual(run("xyzab"), [[["x", "keyword"], ["y", "string"], ["z", "number"], ["a", "keyword"], ["b", "identifier"]]]);
  assert.deepEqual(run("-"), [[["-", ""]]], "a character no rule takes gets the default token");
  assert.throws(() => monarch({ tokenizer: { root: [["(a)(b)?", ["keyword", "string"]]] } })("a"), /groups cover/);
});

// ---------------------------------------------------------------- Jinja2

const jinja = monarch(grammarOf("jinja"));

test("jinja: {{ expressions }}, {% statements %} and {# comments #}", () => {
  colours(jinja("{# a note {{ not code }} #}\n{% extends \"base.html\" %}\n<p>{{ user.name }}</p>"), [
    ["{# a note {{ not code }} #}", "comment"],
    ["{%", "metatag"], ["extends", "keyword"], ["\"base.html\"", "string"], ["%}", "metatag"],
    ["<", "delimiter"], ["p", "tag"], [">", "delimiter"],
    ["{{", "metatag"], ["user", "variable"], [".", "delimiter"], ["name", "variable"], ["}}", "metatag"], ["</", "delimiter"],
  ]);
});

test("jinja: whitespace control marks belong to the delimiters", () => {
  colours(jinja("{%- if x -%} {{- y -}} {%+ endif +%} {#- n -#}"), [
    ["{%-", "metatag"], ["if", "keyword"], ["x", "variable"], ["-%}", "metatag"],
    ["{{-", "metatag"], ["y", "variable"], ["-}}", "metatag"],
    ["{%+", "metatag"], ["endif", "keyword"], ["+%}", "metatag"],
    ["{#- n -#}", "comment"],
  ]);
});

test("jinja: statement words, the first word of any tag, and macros", () => {
  for (const w of ["if", "elif", "else", "endif", "for", "endfor", "block", "endblock", "extends", "include", "import", "macro",
    "endmacro", "call", "endcall", "filter", "endfilter", "set", "endset", "with", "endwith", "autoescape", "endautoescape",
    "trans", "endtrans", "my_extension"]) {
    colours(jinja(`{% ${w} %}`), [[w, "keyword"]]);
  }
  colours(jinja("{% for item in items if item.ok recursive %}{% from 'f.html' import field as f with context %}"), [
    ["for", "keyword"], ["item", "variable"], ["in", "keyword"], ["items", "variable"], ["if", "keyword"], ["recursive", "keyword"],
    ["from", "keyword"], ["'f.html'", "string"], ["import", "keyword"], ["field", "variable"], ["as", "keyword"], ["with", "keyword"], ["context", "keyword"],
  ]);
  colours(jinja("{% macro input(name, value='') -%}{{ caller() }}{%- endmacro %}"), [
    ["macro", "keyword"], ["input", "function"], ["(", "delimiter.parenthesis"], ["name", "variable"], ["=", "operator"], ["''", "string"],
    ["caller", "variable.predefined"], ["endmacro", "keyword"],
  ]);
});

test("jinja: filters, tests, loop variables, constants, strings and numbers", () => {
  colours(jinja("{{ name | upper | default('none') }} {{ loop.index }} of {{ loop.length }} {{ loop.foo }}"), [
    ["|", "operator"], ["upper", "function"], ["|", "operator"], ["default", "function"], ["'none'", "string"],
    ["loop", "variable.predefined"], ["index", "variable.predefined"], ["loop", "variable.predefined"], ["length", "variable.predefined"],
    ["loop", "variable.predefined"], ["foo", "variable"],
  ]);
  colours(jinja("{{ x is defined and y is not none or z is divisibleby(3) }}"), [
    ["is", "keyword"], ["defined", "function"], ["and", "keyword"], ["is", "keyword"], ["not", "keyword"], ["none", "constant"],
    ["or", "keyword"], ["is", "keyword"], ["divisibleby", "function"], ["3", "number"],
  ]);
  colours(jinja("{{ true, False, None, self, super(), range(3), 42, 1_000.5e3, 0x1F, 0b101 }}"), [
    ["true", "constant"], ["False", "constant"], ["None", "constant"], ["self", "variable.predefined"], ["super", "variable.predefined"],
    ["range", "predefined"], ["42", "number"], ["1_000.5e3", "number"], ["0x1F", "number"], ["0b101", "number"],
  ]);
  colours(jinja("{{ 'it\\'s' ~ \"a\\\"b\" // 2 ** 3 != a[0] }}"), [
    ["'it", "string"], ["\\'", "string.escape"], ["s'", "string"], ["~", "operator"], ["\"a", "string"], ["\\\"", "string.escape"], ["b\"", "string"],
    ["//", "operator"], ["**", "operator"], ["!=", "operator"], ["[", "delimiter.bracket"], ["0", "number"], ["]", "delimiter.bracket"], ["}}", "metatag"],
  ]);
  colours(jinja("{% filter upper %}x{% endfilter %}"), [["filter", "keyword"], ["upper", "function"], ["endfilter", "keyword"]]);
});

test("jinja: braces and strings inside an expression don't end it", () => {
  // A dict's closing braces right before the end are the dict's, as Jinja reads them.
  colours(jinja("{% set d = {'a': {'b': 1}} %} {{ \"}}\" }} {{ '%}' }}"), [
    ["{", "delimiter.curly"], ["'a'", "string"], ["{", "delimiter.curly"], ["1", "number"], ["}}", "delimiter.curly"], ["%}", "metatag"],
    ["{{", "metatag"], ["\"}}\"", "string"], ["}}", "metatag"], ["{{", "metatag"], ["'%}'", "string"], ["}}", "metatag"],
  ]);
});

test("jinja: {% raw %} … {% endraw %} is plain text, over several lines too", () => {
  const lines = jinja("{%- raw -%}\n{{ kept }} {% if %}\n<b>{# no #}</b>\n{% endraw %} {{ after }}");
  colours([lines[0]], [["{%-", "metatag"], ["raw", "keyword"], ["-%}", "metatag"]]);
  assert.deepEqual(lines[1], [["{{ kept }} {% if %}", ""]]);
  assert.deepEqual(lines[2], [["<b>{# no #}</b>", ""]]);
  colours([lines[3]], [["{%", "metatag"], ["endraw", "keyword"], ["%}", "metatag"], ["{{", "metatag"], ["after", "variable"]]);
});

test("jinja: statements and comments run over several lines", () => {
  const lines = jinja("{% set x = [\n  1, 'two'\n] %}{#\n {{ y }}\n#}<i>");
  colours(lines, [["set", "keyword"], ["1", "number"], ["'two'", "string"], ["]", "delimiter.bracket"], ["%}", "metatag"], ["{#", "comment"]]);
  assert.deepEqual(lines[3], [[" {{ y }}", "comment"]]);
  colours([lines[4]], [["#}", "comment"], ["<", "delimiter"], ["i", "tag"]]);
});

test("jinja: the HTML around it: tags, attributes, values, comments, with Jinja inside them", () => {
  colours(jinja("<!DOCTYPE html>\n<ul class=\"items {{ cls }}\" data-x='{{ n + 1 }}' hidden id=main>\n</ul>"), [
    ["<!DOCTYPE html>", "metatag"],
    ["<", "delimiter"], ["ul", "tag"], ["class", "attribute.name"], ["=", "delimiter"], ["\"items ", "attribute.value"],
    ["{{", "metatag"], ["cls", "variable"], ["}}", "metatag"], ["\"", "attribute.value"],
    ["data-x", "attribute.name"], ["'", "attribute.value"], ["{{", "metatag"], ["+", "operator"], ["}}", "metatag"], ["'", "attribute.value"],
    ["hidden", "attribute.name"], ["id", "attribute.name"], ["main", "attribute.value"], [">", "delimiter"],
    ["</", "delimiter"], ["ul", "tag"], [">", "delimiter"],
  ]);
  colours(jinja("<input {% if v %}value=\"{{ v|e }}\"{% endif %}/>text<!-- c {{ x }} -->"), [
    ["input", "tag"], ["{%", "metatag"], ["if", "keyword"], ["%}", "metatag"], ["value", "attribute.name"], ["\"", "attribute.value"],
    ["e", "function"], ["\"", "attribute.value"], ["endif", "keyword"], ["/>", "delimiter"], ["text", ""],
    ["<!-- c ", "comment"], ["{{", "metatag"], ["x", "variable"], ["}}", "metatag"], [" -->", "comment"],
  ]);
});

test("jinja: <script> and <style> bodies stay plain apart from Jinja", () => {
  const lines = jinja("<script defer>if (a<b) { x = \"{{ v }}\"; }\n</script> <p>");
  colours(lines, [["script", "tag"], ["defer", "attribute.name"], [">", "delimiter"], ["if (a<b) { x = \"", ""], ["{{", "metatag"], ["v", "variable"], ["}}", "metatag"], ["\"; }", ""]]);
  colours([lines[1]], [["</", "delimiter"], ["script", "tag"], [">", "delimiter"], ["<", "delimiter"], ["p", "tag"]]);
  colours(jinja("<style>a > b { color: red }</style>"), [["style", "tag"], ["a > b { color: red }", ""], ["</", "delimiter"], ["style", "tag"]]);
});

test("jinja: text outside the tags is plain, single braces too", () => {
  assert.deepEqual(jinja("a { b } c"), [[["a { b } c", ""]]]);
  assert.deepEqual(jinja("server_name {{ host }};"), [[["server_name ", ""], ["{{", "metatag"], [" ", ""], ["host", "variable"], [" ", ""], ["}}", "metatag"], [";", ""]]]);
});
