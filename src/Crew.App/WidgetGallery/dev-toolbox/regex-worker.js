// Runs a regex away from the page: a pattern that never finishes is stopped by ending this worker.
// {pattern, flags, text} → {matches: [{at, end, groups: [[name, value]]}], more} or {error}.
const MOST = 1000;
function run({ pattern, flags, text }) {
  try {
    const re = new RegExp(pattern, flags), all = re.global || re.sticky, matches = [];
    let m, more = false;
    while ((m = re.exec(text))) {
      if (matches.length === MOST) { more = true; break; }
      const names = Object.entries(m.groups || {});
      matches.push({ at: m.index, end: m.index + m[0].length, groups: [...m.slice(1).map((v, i) => [String(i + 1), v ?? null]), ...names.map(([k, v]) => [k, v ?? null])] });
      if (!all) break;
      if (m[0] === "") re.lastIndex += (re.unicode || re.unicodeSets) && text.codePointAt(re.lastIndex) > 0xffff ? 2 : 1;
    }
    return { matches, more };
  } catch (e) { return { error: String(e.message).replace(/^Invalid regular expression: /, "") }; }
}
if (typeof module === "object" && module.exports) module.exports = { run };
else self.onmessage = e => self.postMessage({ id: e.data.id, ...run(e.data) });
