// Lets `node --test tests/diffview` run the whole folder (node reads a folder as its index.js).
// `node --test tests/diffview/*.test.mjs` runs the same tests file by file.
const fs = require("node:fs");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

for (const f of fs.readdirSync(__dirname).filter((n) => /\.test\.m?js$/.test(n)).sort()) import(pathToFileURL(path.join(__dirname, f)).href);
