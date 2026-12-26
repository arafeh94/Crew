// The .env Editor view's edits (dotenv.js): each one rewrites only its own lines, values keep their quotes and read back
// as typed, comments and blank lines stay where they are. parsers.test.js has the reading itself. Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const D = require(path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery", "env", "dotenv.js"));

const SAMPLE = [
  "# Database",
  "export DB_HOST=localhost",
  "DB_PASS = 's3cr3t'   # local only",
  "",
  'NAME="Crew app" # shown',
  "URL: http://x/#frag",
  "# OLD_KEY=gone",
  "CERT=\"-----BEGIN-----",
  "abc",
  "-----END-----\"",
  "LAST=1",
].join("\r\n") + "\r\n";

const entries = (text) => D.parse(text);
const pair = (text, key) => D.parse(text).find((e) => e.kind === "pair" && e.key === key);
const lines = (text) => text.split("\r\n");
/** Lines that differ between two texts (same count). */
function changed(a, b) {
  const x = lines(a), y = lines(b);
  assert.equal(x.length, y.length, "same number of lines");
  return x.map((l, i) => (l === y[i] ? null : i + 1)).filter(Boolean);
}

test("env edit: renaming a key changes only its name on its line", () => {
  const out = D.setKey(SAMPLE, pair(SAMPLE, "DB_HOST"), "DATABASE_HOST");
  assert.deepEqual(changed(SAMPLE, out), [2]);
  assert.equal(lines(out)[1], "export DATABASE_HOST=localhost", "export kept");
  const spaced = D.setKey(SAMPLE, pair(SAMPLE, "DB_PASS"), "PW");
  assert.equal(lines(spaced)[2], "PW = 's3cr3t'   # local only", "spacing, quotes and comment kept");
  assert.equal(D.setKey(SAMPLE, pair(SAMPLE, "LAST"), "LAST"), SAMPLE, "the same name changes nothing");
});

test("env edit: a value keeps its quotes, spacing and inline comment", () => {
  let out = D.setValue(SAMPLE, pair(SAMPLE, "DB_PASS"), "it's new");
  assert.deepEqual(changed(SAMPLE, out), [3]);
  assert.equal(lines(out)[2], "DB_PASS = 'it\\'s new'   # local only");
  assert.equal(pair(out, "DB_PASS").value, "it's new", "reads back as typed");
  out = D.setValue(SAMPLE, pair(SAMPLE, "NAME"), 'say "hi" \\ bye');
  assert.equal(lines(out)[4], 'NAME="say \\"hi\\" \\\\ bye" # shown');
  assert.equal(pair(out, "NAME").value, 'say "hi" \\ bye');
  out = D.setValue(SAMPLE, pair(SAMPLE, "DB_HOST"), "db.internal");
  assert.equal(lines(out)[1], "export DB_HOST=db.internal", "unquoted stays unquoted");
  assert.equal(D.setValue(SAMPLE, pair(SAMPLE, "NAME"), "Crew app"), SAMPLE, "the same value changes nothing");
});

test("env edit: an unquoted value with a space or # gets double quotes; ': ' and a URL's # stay", () => {
  let out = D.setValue(SAMPLE, pair(SAMPLE, "LAST"), "two words");
  assert.equal(lines(out)[10], 'LAST="two words"');
  out = D.setValue(SAMPLE, pair(SAMPLE, "LAST"), "a#b");
  assert.equal(lines(out)[10], 'LAST="a#b"');
  out = D.setValue(SAMPLE, pair(SAMPLE, "LAST"), '"quoted');
  assert.equal(pair(out, "LAST").value, '"quoted', "a quote at the start is kept as part of the value");
  out = D.setValue(SAMPLE, pair(SAMPLE, "URL"), "https://y/");
  assert.equal(lines(out)[5], "URL: https://y/");
  out = D.setValue(SAMPLE, pair(SAMPLE, "LAST"), "");
  assert.equal(lines(out)[10], "LAST=");
  assert.equal(pair(out, "LAST").empty, true);
});

test("env edit: a value over several lines stays on several; a line break in a one-line value is written \\n", () => {
  let out = D.setValue(SAMPLE, pair(SAMPLE, "CERT"), "-----BEGIN-----\nxyz\nmore\n-----END-----");
  const e = D.parse(out);
  assert.equal(pair(out, "CERT").value, "-----BEGIN-----\nxyz\nmore\n-----END-----");
  assert.equal(pair(out, "LAST").line, 12, "the lines after move down by one");
  assert.equal(e.filter((x) => x.kind === "pair").length, 6);
  out = D.setValue(SAMPLE, pair(SAMPLE, "LAST"), "a\nb");
  assert.equal(lines(out)[10], 'LAST="a\\nb"');
  assert.equal(pair(out, "LAST").value, "a\nb");
});

test("env edit: values round-trip whatever they hold", () => {
  for (const quote of ["", '"', "'", "`"]) {
    for (const v of ["plain", "with space", "#hash", "a\\b", "back\\", "q'uote", 'd"q', "t`ick", "$HOME", "\\n literal", "tab\there", "x\ny"]) {
      const text = `K=${D.encode("seed", quote, false)}\n`;
      const out = D.setValue(text, pair(text, "K"), v);
      assert.equal(pair(out, "K").value, v, `${quote || "none"}: ${JSON.stringify(v)} → ${JSON.stringify(out)}`);
    }
  }
});

test("env edit: adding a variable puts one line where asked, ending as the file's lines do", () => {
  let out = D.add(SAMPLE, 3, "NEW", "");
  assert.equal(lines(out)[3], "NEW=");
  assert.equal(lines(out).length, lines(SAMPLE).length + 1);
  assert.equal(out.replace("NEW=\r\n", ""), SAMPLE, "nothing else changed");
  out = D.add(SAMPLE, 0, "TOP", "x y");
  assert.equal(lines(out)[0], 'TOP="x y"');
  out = D.add(SAMPLE, 11, "END", "1");
  assert.ok(out.endsWith("LAST=1\r\nEND=1\r\n"));
  assert.equal(D.add("A=1", 1, "B", "2"), "A=1\nB=2", "a file without a final line ending stays without");
  assert.equal(D.add("", 0, "A", "1"), "A=1\n");
});

test("env edit: deleting takes out the row's lines only", () => {
  let out = D.remove(SAMPLE, [pair(SAMPLE, "DB_HOST")]);
  assert.equal(out, SAMPLE.replace("export DB_HOST=localhost\r\n", ""));
  out = D.remove(SAMPLE, [pair(SAMPLE, "CERT")]);
  assert.equal(out, SAMPLE.replace('CERT="-----BEGIN-----\r\nabc\r\n-----END-----"\r\n', ""), "every line of a value over several");
  out = D.remove(SAMPLE, [pair(SAMPLE, "DB_HOST"), pair(SAMPLE, "LAST")]);
  assert.equal(entries(out).filter((e) => e.kind === "pair").length, 4);
  assert.equal(D.remove("A=1\nB=2", [pair("A=1\nB=2", "B")]), "A=1", "the last line taken out: no line ending added or left");
});

test("env edit: Ctrl+/ comments rows out and back in, and a commented variable is still read as one", () => {
  const rows = entries(SAMPLE);
  const host = pair(SAMPLE, "DB_HOST");
  let out = D.toggleComment(SAMPLE, [host]);
  assert.equal(lines(out)[1], "# export DB_HOST=localhost");
  assert.deepEqual(changed(SAMPLE, out), [2]);
  const c = D.parse(out).find((e) => e.line === 2);
  assert.equal(c.kind, "comment");
  assert.equal(c.pair.key, "DB_HOST");
  assert.equal(c.pair.value, "localhost");
  assert.equal(c.pair.commented, true);
  assert.equal(D.toggleComment(out, [c]), SAMPLE, "uncommenting gives the line back");
  // A mix: rows that aren't comments are commented, comments left as they are.
  const mixed = D.toggleComment(SAMPLE, [rows[0], host]);
  assert.equal(lines(mixed)[0], "# Database");
  assert.equal(lines(mixed)[1], "# export DB_HOST=localhost");
  // A value over several lines: every line.
  out = D.toggleComment(SAMPLE, [pair(SAMPLE, "CERT")]);
  assert.deepEqual(lines(out).slice(7, 10), ['# CERT="-----BEGIN-----', "# abc", '# -----END-----"']);
  // An already commented variable comes back; # with no space after it too.
  const old = D.parse(SAMPLE).find((e) => e.line === 7);
  assert.equal(old.pair.key, "OLD_KEY");
  assert.equal(lines(D.toggleComment(SAMPLE, [old]))[6], "OLD_KEY=gone");
  assert.equal(D.toggleComment("#A=1\n", D.parse("#A=1\n")), "A=1\n");
});

test("env edit: a commented variable can be edited in place, staying commented", () => {
  const old = D.parse(SAMPLE).find((e) => e.line === 7);
  let out = D.setKey(SAMPLE, old, "OLDER");
  assert.equal(lines(out)[6], "# OLDER=gone");
  out = D.setValue(SAMPLE, old, "two\nlines");
  assert.equal(lines(out)[6], '# OLD_KEY="two\\nlines"', "a commented value never runs onto the next line");
});

test("env read: a comment is a variable only with = and a proper name", () => {
  const e = D.parse("# Note: read this\n# See https://x\n#  export A_B = 1\n# 1BAD=2\n");
  assert.deepEqual(e.map((x) => (x.pair ? x.pair.key : null)), [null, null, "A_B", null]);
  assert.equal(e[2].pair.exported, true);
});

test("env read: no name or an odd name is still a variable, flagged, and not counted as a duplicate", () => {
  const e = D.parse("=x\n= y\nMY-KEY.1=ok\n1ABC=2\nA B=3\n");
  assert.deepEqual(e.map((x) => [x.kind, x.key, x.noKey, x.badKey]), [
    ["pair", "", true, false], ["pair", "", true, false], ["pair", "MY-KEY.1", false, false], ["pair", "1ABC", false, true], ["invalid", undefined, undefined, undefined],
  ]);
  assert.equal(e[0].duplicate, null);
  assert.equal(D.values(e)[""], undefined, "a program skips a line with no name");
});

test("env copy: the picked rows as they are in the file, a value over several lines whole", () => {
  const text = "\uFEFF# Main\r\nA=1 # one\r\nB=\"x\r\ny\"\r\n# C=3\r\nD=4\r\n";
  assert.deepEqual(D.linesOf(text, [5, 1, 3]), ["# Main", 'B="x', 'y"', "# C=3"]);
});

test("env edit: renaming to an empty name keeps the row, flagged", () => {
  const out = D.setKey(SAMPLE, pair(SAMPLE, "LAST"), "");
  assert.equal(lines(out)[10], "=1");
  const e = D.parse(out).find((x) => x.line === 11);
  assert.equal(e.kind, "pair");
  assert.equal(e.noKey, true);
});

test("env edit: a comment or a line that isn't a variable is rewritten as typed", () => {
  assert.equal(lines(D.setLine(SAMPLE, 1, "# Main database"))[0], "# Main database");
  assert.equal(D.setLine(SAMPLE, 1, "# Database"), SAMPLE);
  assert.equal(D.replaceLines("\uFEFFA=1\nB=2\n", 2, 2, ["C=3"]), "\uFEFFA=1\nC=3\n", "a byte-order mark stays");
});
