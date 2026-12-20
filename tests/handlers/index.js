// Lets `node --test tests/handlers` run the whole folder (node reads a folder as its index.js).
// `node --test tests/handlers/*.test.js` runs the same tests file by file.
const fs = require("node:fs");
const path = require("node:path");

for (const f of fs.readdirSync(__dirname).filter((n) => n.endsWith(".test.js")).sort()) require(path.join(__dirname, f));
