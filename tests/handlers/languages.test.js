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

// ---------------------------------------------------------------- Pseudocode

const PSU = JSON.parse(fs.readFileSync(path.join(GALLERY, "pseudocode", "language.json"), "utf8"));
const psu = monarch(PSU.grammar);
/** A plain line, coloured from the top state: after anything that ends where it started. */
const AFTER = "after = 1";
const ROOT = [["after", "identifier"], [" ", ""], ["=", "operator"], [" ", ""], ["1", "number"]];
const lastLine = (text) => psu(`${text}\n${AFTER}`).at(-1);

test("pseudocode: the sample plan, Python, JavaScript and BEGIN … END in one file, colours as each reads", () => {
  const lines = psu(`${fs.readFileSync(path.join(__dirname, "fixtures", "plan.psu"), "utf8")}\n${AFTER}`);
  assert.deepEqual(lines.at(-1), ROOT, "every block, comment and string the sample opens, it closes");
  for (const [text, token] of lines.flat()) assert.ok(token !== "" || !text.trim(), `"${text}" has a colour`);
  const from = (start) => lines.slice(lines.findIndex((l) => l.map(([t]) => t).join("").trim().startsWith(start)));
  colours(lines, [
    ["# Checkout rework: the plan for ", "comment"], ["CREW-482", "number.issue"],
    ["// Owner: sara. Walk through it with @devs on Thursday.", "comment"], ["-- SQL people: two dashes start a comment too", "comment"],
    ['"""', "string.doc"], ["TODO", "annotation.todo"], ["OPS-17", "number.issue"], ["QUESTION", "identifier.dunder.question"],
    ["?", "identifier.dunder.question"], ['"""', "string.doc"],
    ["[x]", "string.done"], ["CREW-470", "number.issue"], ["[ ]", "annotation.todo"], ["[ ]", "annotation.todo"], ["←", "operator"],
    ["?", "identifier.dunder.question"],
  ]);
  colours(from("BEGIN"), [
    ["BEGIN", "keyword"], ["Checkout", "function"], ["IF", "keyword"], ["cart", "identifier"], ["IS", "keyword"], ["THEN", "keyword"],
    ["OUTPUT", "keyword"], ['"Your cart is empty"', "string"], ["RETURN", "keyword"], ["ENDIF", "keyword"],
    ["SET", "keyword"], ["←", "operator"], ["0", "number"], ["FOR", "keyword"], ["EACH", "keyword"], ["IN", "keyword"], ["items", "identifier"],
    ["DO", "keyword"], ["×", "operator"], ["NEXT", "keyword"], ["≥", "operator"], ["AND", "keyword"], ["≠", "operator"], ["null", "constant"],
    ["CALL", "keyword"], ["ApplyDiscount", "function"], ["0.1", "number"], ["// 10% off, ", "comment"], ["NOTE", "predefined.note"],
    [": only once", "comment"], ["ELSE", "keyword"], ["PRINT", "keyword"], ["END", "keyword"], ["IF", "keyword"], ["REPEAT", "keyword"],
    ["PollPayment", "function"], ["UNTIL", "keyword"], ['"paid"', "string"], ["OR", "keyword"], ["END", "keyword"],
  ]);
  colours(from("@retry"), [
    ["@retry", "annotation"], ["async", "keyword"], ["def", "keyword"], ["charge", "function"], ["Card", "type.identifier"], ["->", "operator"],
    ["Receipt", "type.identifier"], ["'''Charges the card; ", "string.doc"], ["FIXME", "annotation.todo"], [": idempotency key'''", "string.doc"],
    ["if", "keyword"], ["not", "keyword"], ["valid", "identifier"], ["raise", "keyword"], ["PaymentError", "function"],
    ["f\"card {card.last4} isn't valid\"", "string"], ["await", "keyword"], ["charge", "function"], ['"EUR"', "string"],
    ["return", "keyword"], ["# ", "comment"], ["DONE", "string.done"], ["CREW-471", "number.issue"],
  ]);
  colours(from("function renderReceipt"), [
    ["function", "keyword"], ["renderReceipt", "function"], ["{", "delimiter.curly"], ["const", "keyword"], ["map", "function"],
    ["=>", "operator"], ["`", "string"], ["${", "string.escape"], ["i.name", "identifier"], ["}", "string.escape"], ["===", "operator"],
    ["null", "constant"], ["// shouldn't happen", "comment"], ["!", "annotation.todo"], ["/* ", "comment"], ["TODO", "annotation.todo"],
    ["[ ]", "annotation.todo"], [" ask design for the layout */", "comment"], ["join", "function"], ["\\n", "string.escape"],
    ["??", "operator"], ["'empty'", "string"],
  ]);
  colours(from("while queue"), [
    ["while", "keyword"], ["is", "keyword"], ["not", "keyword"], ["pop", "function"], ["# what if it fails twice", "comment"],
    ["?", "identifier.dunder.question"], [":=", "operator"], ["=>", "operator"], ["->", "operator"], ["⇒", "operator"],
    ["https://example.com/docs/checkout?step=2", "string.link"], ["payments@example.com", "string.link"],
    ["It's", "identifier"], ["users'", "identifier"], ["don't", "identifier"], ["!", "annotation.todo"],
  ]);
});

test("pseudocode: the classic words are keywords in capitals, Title case and small letters", () => {
  for (const w of ["BEGIN", "END", "IF", "THEN", "ELSE", "ENDIF", "FOR", "EACH", "TO", "STEP", "NEXT", "WHILE", "ENDWHILE", "DO",
    "REPEAT", "UNTIL", "LOOP", "FUNCTION", "PROCEDURE", "CALL", "RETURN", "INPUT", "OUTPUT", "PRINT", "READ", "WRITE", "SET", "LET",
    "INCREMENT", "DECREMENT", "GIVEN", "WHEN", "OTHERWISE"]) {
    for (const form of [w, w[0] + w.slice(1).toLowerCase(), w.toLowerCase()]) colours(psu(`${form} x`), [[form, "keyword"]]);
  }
  colours(psu("END IF\nEnd If\nend if\nEndIf"), [
    ["END", "keyword"], ["IF", "keyword"], ["End", "keyword"], ["If", "keyword"], ["end", "keyword"], ["if", "keyword"], ["EndIf", "keyword"],
  ]);
  colours(psu("Given a cart When I pay Then it works"), [["Given", "keyword"], ["When", "keyword"], ["Then", "keyword"]]);
});

test("pseudocode: JavaScript and Python words, their constants, self and this", () => {
  for (const w of ["if", "elif", "else", "for", "while", "do", "in", "of", "return", "def", "function", "func", "fn", "class", "async",
    "await", "try", "except", "catch", "finally", "raise", "throw", "with", "yield", "import", "from", "export", "let", "const", "var",
    "new", "lambda", "pass", "break", "continue", "switch", "case", "match", "and", "or", "not", "is"]) {
    colours(psu(`${w} x`), [[w, "keyword"]]);
  }
  for (const w of ["None", "null", "undefined", "True", "False", "true", "false"]) colours(psu(`x = ${w}`), [[w, "constant"]]);
  for (const w of ["self", "this"]) colours(psu(`${w}.x`), [[w, "variable.predefined"]]);
});

test("pseudocode: calls, capitalised names, decorators, and a name after a dot is never a keyword", () => {
  colours(psu("total = sum(items) + Order.load(id)"), [["sum", "function"], ["Order", "type.identifier"], ["load", "function"]]);
  colours(psu("x = new Set()  print(x)  print x"), [["Set", "function"], ["print", "function"], ["print", "keyword"]]);
  colours(psu("IF (ready) THEN"), [["IF", "keyword"], ["ready", "identifier"], ["THEN", "keyword"]]);
  colours(psu("user.next and item.set and obj.TODO"), [["next", "identifier"], ["set", "identifier"], ["TODO", "identifier"]]);
  colours(psu('@app.route("/x")\n@retry'), [["@app.route", "annotation"], ['"/x"', "string"], ["@retry", "annotation"]]);
  colours(psu("PROCEDURE Greet\nCALL Greet\ndef run:"), [
    ["PROCEDURE", "keyword"], ["Greet", "function"], ["CALL", "keyword"], ["Greet", "function"], ["def", "keyword"], ["run", "function"],
  ]);
});

test("pseudocode: //, #, --, /* */, \"\"\" and ''' comments; the block ones over several lines", () => {
  for (const c of ["// a note", "# a note", "-- a note"]) {
    assert.deepEqual(psu(`${c}\n${AFTER}`), [[[c, "comment"]], ROOT]);
    colours(psu(`x = 1  ${c}`), [["x", "identifier"], ["1", "number"], [c, "comment"]]);
  }
  const block = psu("/* one\n   two */ after = 1");
  colours(block, [["/* one", "comment"], ["   two */", "comment"], ["after", "identifier"], ["1", "number"]]);
  for (const q of ['"""', "'''"]) {
    const doc = psu(`${q}\nA note, TODO: more\n${q}\n${AFTER}`);
    colours(doc, [[q, "string.doc"], ["A note, ", "string.doc"], ["TODO", "annotation.todo"], [q, "string.doc"]]);
    assert.deepEqual(doc.at(-1), ROOT);
  }
  // What isn't one: decrements, flags and arrows, C#, an issue number, a URL's slashes.
  colours(psu("i-- and --flag and a --> b"), [["--", "operator"], ["--", "operator"], ["-->", "operator"]]);
  colours(psu("C# costs #3 now"), [["C", "identifier"], ["costs", "identifier"], ["3", "number"], ["now", "identifier"]]);
  colours(psu("see http://example.com/a//b then"), [["http://example.com/a//b", "string.link"], ["then", "keyword"]]);
});

test("pseudocode: planning marks stand out in code, comments and doc blocks", () => {
  const marks = [["TODO", "annotation.todo"], ["FIXME", "annotation.todo"], ["NOTE", "predefined.note"],
    ["QUESTION", "identifier.dunder.question"], ["DONE", "string.done"], ["ABC-123", "number.issue"]];
  for (const [w, token] of marks) {
    for (const line of [`${w}: x`, `// ${w}: x`, `# ${w}: x`, `-- ${w}: x`, `/* ${w}: x */`, `"""${w}: x"""`]) colours(psu(line), [[w, token]]);
  }
  colours(psu("Todo: a\nNote: b\nDone: c\nQuestion: d"), [
    ["Todo", "annotation.todo"], ["Note", "predefined.note"], ["Done", "string.done"], ["Question", "identifier.dunder.question"],
  ]);
  colours(psu("Do we cache it?\n// is this right?\n? who owns this\n! careful\nship it!"), [
    ["?", "identifier.dunder.question"], ["?", "identifier.dunder.question"], ["?", "identifier.dunder.question"], ["!", "annotation.todo"],
    ["!", "annotation.todo"],
  ]);
  colours(psu("- [ ] open\n- [x] closed\n1. [X] done\n[ ] bare\n// [ ] in a comment\n/* [x] in a block */"), [
    ["[ ]", "annotation.todo"], ["[x]", "string.done"], ["[X]", "string.done"], ["[ ]", "annotation.todo"], ["[ ]", "annotation.todo"],
    ["[x]", "string.done"],
  ]);
  // What isn't one: a ternary, a not, an index, a word that holds TODO, an object's keys.
  colours(psu("a = x ? y : z\nif !ok and a[x] and MYTODO and TODOs\nx = { done: true, note: 1 }"), [
    ["?", "operator"], ["!", "operator"], ["[", "delimiter.bracket"], ["x", "identifier"], ["MYTODO", "identifier"],
    ["TODOs", "type.identifier"], ["done", "identifier"], ["note", "identifier"],
  ]);
});

test("pseudocode: strings in ' \" and `, with escapes, Python's prefixes and ${…}", () => {
  colours(psu('a = "x\\"y" + \'it\\\'s\' + `n = ${n}`'), [
    ['"x', "string"], ['\\"', "string.escape"], ['y"', "string"], ["'it", "string"], ["\\'", "string.escape"], ["s'", "string"],
    ["`n = ", "string"], ["${", "string.escape"], ["n", "identifier"], ["}", "string.escape"], ["`", "string"],
  ]);
  colours(psu("f\"{x}\" + b'raw' + u\"z\""), [['f"{x}"', "string"], ["b'raw'", "string"], ['u"z"', "string"]]);
});

test("pseudocode: numbers, and each operator, arrows and maths signs too, as one token", () => {
  colours(psu("0x1F 0b101 1_000.5e3 30s 10% .5 3.14"), [
    ["0x1F", "number"], ["0b101", "number"], ["1_000.5e3", "number"], ["30s", "number"], ["10%", "number"], [".5", "number"], ["3.14", "number"],
  ]);
  for (const op of ["→", "->", "=>", "←", "<-", "⇒", "≠", "≤", "≥", "==", "!=", ":=", "...", "×", "÷"]) {
    assert.deepEqual(psu(`a ${op} b`)[0][2], [op, "operator"], op);
  }
});

test("pseudocode: a half-written line never colours the lines after it", () => {
  for (const line of ['x = "unclosed', "y = 'unclosed", "z = `unclosed", "users' data", "it's", "'", '"', "`", "`${", '"\\', "\\",
    "// ends in \\", '# a "quote', "-- a 'quote", "@", "#", "--", "---", "[ ]", "[x", "ABC-", "0x", "1e", "→", "${x}", "{{", "日本語 ✓",
    "x = a ?", 'print("a\\', "f'", 'r"', "```js", "```"]) {
    assert.deepEqual(lastLine(line), ROOT, `after ${JSON.stringify(line)}`);
  }
  // Random lines of what opens and closes things; only /* and triple quotes go on to the next line, on purpose.
  let seed = 7;
  const rand = (n) => (seed = (Math.imul(seed, 1103515245) + 12345) >>> 0) % n;
  const bits = ['"', "'", "`", "/", "*", "#", "-", "!", "?", "[", "]", "(", ")", "{", "}", "$", "\\", " ", "x", "TODO", "AB-1", ":", "→", "@", "e", "0", ".", "f"];
  const line = () => Array.from({ length: rand(24) }, () => bits[rand(bits.length)]).join("");
  for (let i = 0; i < 3000; i++) {
    const l = line();
    if (/\/\*|"""|'''/.test(l)) continue;
    assert.deepEqual(lastLine(l), ROOT, `after ${JSON.stringify(l)}`);
  }
  for (let i = 0; i < 300; i++) assert.doesNotThrow(() => psu(Array.from({ length: 8 }, line).join("\n")));
});

test("pseudocode: Ctrl+/ writes //, brackets and quotes close, blocks indent and fold by indentation", () => {
  const c = PSU.configuration;
  assert.equal(c.comments.lineComment, "//");
  assert.deepEqual(c.comments.blockComment, ["/*", "*/"]);
  assert.deepEqual(c.brackets, [["{", "}"], ["[", "]"], ["(", ")"]]);
  assert.deepEqual(c.autoClosingPairs.map((p) => p.open + p.close), ["{}", "[]", "()", '""', "''", "``"]);
  assert.equal(c.folding.offSide, true, "Python's blocks and braces' blocks both fold by their indentation");
  // RegExps as the code page makes them (main.js languageConfig): Monaco indents after a line that matches the first and
  // takes a level off a line typed to match the second.
  const indent = new RegExp(c.indentationRules.increaseIndentPattern);
  const outdent = new RegExp(c.indentationRules.decreaseIndentPattern);
  for (const s of ["if x:", "IF x THEN", "while (x) {", "BEGIN", "for each u in users do", "REPEAT", "ELSE", "Steps:", "foo(",
    "function f() {  // c", "WHILE x DO  # c", "if x then", "} else {", "ELSE IF y THEN"]) assert.match(s, indent);
  for (const s of ["things to do", "x = 1", "END", "return x", "or something else", "x = [1, 2]"]) assert.doesNotMatch(s, indent);
  for (const s of ["}", "  ]", "END", "END IF", "ENDIF", "End If", "end while", "EndIf", "ELSE", "else:", "elif x > 1:",
    "except ValueError as e:", "finally:", "} else {", "UNTIL x > 3", "NEXT i", "Otherwise", "until done"]) assert.match(s, outdent);
  // A variable named end, next or exception keeps its place.
  for (const s of ["end = mid - 1", "next = head.next", "next_node = x", "exception = e", "Next steps:", "elsewhere()", "ENDPOINT = 1",
    "End result"]) assert.doesNotMatch(s, outdent);
});

test("pseudocode: each word once in its keyword list (what suggestions read); other cases only colour", () => {
  const g = PSU.grammar;
  assert.equal(new Set(g.keywords).size, g.keywords.length, "no word twice");
  for (const w of ["if", "def", "function", "await", "BEGIN", "ENDIF", "REPEAT", "UNTIL", "OTHERWISE"]) assert.ok(g.keywords.includes(w), w);
  for (const w of [...g.pseudoTitle, ...g.pseudoLower]) assert.ok(g.keywords.includes(w.toUpperCase()), `${w} is a form of a listed word`);
});

test("pseudocode: Kotlin, TypeScript, TSX and JSON read as they do in their own files", () => {
  colours(psu("data class User(val id: Int, val name: String?)"), [["data", "keyword"], ["class", "keyword"], ["User", "type.identifier"], ["val", "keyword"], ["id", "identifier"], ["Int", "type.identifier"], ["String", "type.identifier"]]);
  colours(psu("fun greet(hi: str): Unit"), [["fun", "keyword"], ["greet", "function"], ["hi", "identifier"], ["str", "type"], ["Unit", "type.identifier"]]);
  colours(psu("def charge(order, card: Card) -> Receipt:"), [["def", "keyword"], ["charge", "function"], ["Card", "type.identifier"], ["->", "operator"], ["Receipt", "type.identifier"]]);
  colours(psu("interface Cart { total: number; items: Item[] }"), [["interface", "keyword"], ["Cart", "type.identifier"], ["total", "identifier"], ["number", "type"], ["Item", "type.identifier"]]);
  colours(psu('{ "id": 7, "tags": ["a"] }'), [['"id"', "key"], ["7", "number"], ['"tags"', "key"], ['"a"', "string"]]);
  colours(psu("  <Checkout cart={cart} />\n  </Checkout>"), [["Checkout", "tag"], ["Checkout", "tag"]]);
  colours(psu("when (state) { is Paid -> done() }"), [["when", "keyword"], ["is", "keyword"], ["->", "operator"]]);
  colours(psu("TODO: confirm the limits"), [["TODO", "annotation.todo"]]);
});
