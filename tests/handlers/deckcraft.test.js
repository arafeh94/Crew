// The DeckCraft viewer's logic: PowerPoint .pptx files read by its own XML reader (deck-pptx.js) and DeckCraft's
// .deckcraft files, both turned into the design viewer's model (deck-loader.js): slides as frames "1 · <title>",
// placeholders placed and styled from their layout and master, theme colours, pictures, groups, tables and notes.
// Fixtures: deck.deckcraft and deck-icon.deckcraft were saved by DeckCraft; deck-review.pptx was made by python-pptx;
// the small .pptx below is written by hand, part by part. Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const zlib = require("node:zlib");

const GALLERY = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery");
const D = require(path.join(GALLERY, "_shared", "design", "design-core.js"));
const Zip = require(path.join(GALLERY, "_shared", "design", "design-zip.js"));
const Pptx = require(path.join(GALLERY, "deckcraft", "deck-pptx.js"));
const Deck = require(path.join(GALLERY, "deckcraft", "deck-loader.js"));

const fixture = (name) => new Uint8Array(fs.readFileSync(path.join(__dirname, "fixtures", name)));
const near = (a, b, eps = 0.01) => assert.ok(Math.abs(a - b) <= eps, `${a} ≈ ${b}`);
const byName = (model, name) => [...model.nodes.values()].find((n) => n.name === name);
const kids = (model, id) => model.nodes.get(id).children.map((c) => model.nodes.get(c));
const hexOf = (paint) => D.hex(paint.color);
const enc = new TextEncoder();

/** A ZIP of [name, text or bytes, deflate?] entries, in order (stored unless deflated). */
function zipOf(files) {
  const locals = [], centrals = [];
  let offset = 0;
  for (const [name, content, deflate] of files) {
    const data = typeof content === "string" ? enc.encode(content) : content;
    const packed = deflate ? new Uint8Array(zlib.deflateRawSync(data)) : data;
    const n = enc.encode(name);
    const crc = Zip.crc32(data);
    const head = Buffer.alloc(30);
    head.writeUInt32LE(0x04034b50, 0); head.writeUInt16LE(20, 4); head.writeUInt16LE(deflate ? 8 : 0, 8);
    head.writeUInt32LE(crc, 14); head.writeUInt32LE(packed.length, 18); head.writeUInt32LE(data.length, 22); head.writeUInt16LE(n.length, 26);
    const cen = Buffer.alloc(46);
    cen.writeUInt32LE(0x02014b50, 0); cen.writeUInt16LE(20, 4); cen.writeUInt16LE(20, 6); cen.writeUInt16LE(deflate ? 8 : 0, 10);
    cen.writeUInt32LE(crc, 16); cen.writeUInt32LE(packed.length, 20); cen.writeUInt32LE(data.length, 24); cen.writeUInt16LE(n.length, 28);
    cen.writeUInt32LE(offset, 42);
    locals.push(head, n, packed);
    centrals.push(cen, n);
    offset += 30 + n.length + packed.length;
  }
  const cd = Buffer.concat(centrals);
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0); end.writeUInt16LE(files.length, 8); end.writeUInt16LE(files.length, 10);
  end.writeUInt32LE(cd.length, 12); end.writeUInt32LE(offset, 16);
  return new Uint8Array(Buffer.concat([...locals, cd, end]));
}

// ---------------------------------------------------------------- a .pptx written by hand

const NS = 'xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"';
const REL = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
const rels = (list) => `<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">${list.map(([id, type, target]) => `<Relationship Id="${id}" Type="${REL}/${type}" Target="${target}"/>`).join("")}</Relationships>`;
const PNG = Buffer.from("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==", "base64");
const sp = (id, name, inner) => `<p:sp><p:nvSpPr><p:cNvPr id="${id}" name="${name}"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr>${inner}</p:sp>`;
const ph = (id, name, type, idx, spPr, body) => `<p:sp><p:nvSpPr><p:cNvPr id="${id}" name="${name}"/><p:cNvSpPr/><p:nvPr><p:ph type="${type}"${idx != null ? ` idx="${idx}"` : ""}/></p:nvPr></p:nvSpPr><p:spPr>${spPr || ""}</p:spPr>${body || ""}</p:sp>`;
const xfrm = (x, y, w, h) => `<a:xfrm><a:off x="${x}" y="${y}"/><a:ext cx="${w}" cy="${h}"/></a:xfrm>`;
const txt = (...paras) => `<p:txBody><a:bodyPr/><a:lstStyle/>${paras.map((t) => `<a:p><a:r><a:rPr lang="en-US"/><a:t>${t}</a:t></a:r></a:p>`).join("")}</p:txBody>`;
const scheme = (name, hex) => `<a:${name}><a:srgbClr val="${hex}"/></a:${name}>`;

const THEME = `<?xml version="1.0" encoding="UTF-8"?><a:theme ${NS} name="Office"><a:themeElements><a:clrScheme name="Office">`
  + `<a:dk1><a:sysClr val="windowText" lastClr="000000"/></a:dk1><a:lt1><a:sysClr val="window" lastClr="FFFFFF"/></a:lt1>`
  + scheme("dk2", "1F497D") + scheme("lt2", "EEECE1") + scheme("accent1", "4F81BD") + scheme("accent2", "C0504D") + scheme("accent3", "9BBB59")
  + scheme("accent4", "8064A2") + scheme("accent5", "4BACC6") + scheme("accent6", "F79646") + scheme("hlink", "0000FF") + scheme("folHlink", "800080")
  + `</a:clrScheme><a:fontScheme name="Office"><a:majorFont><a:latin typeface="Calibri Light"/></a:majorFont><a:minorFont><a:latin typeface="Calibri"/></a:minorFont></a:fontScheme>`
  + `<a:fmtScheme name="Office"><a:fillStyleLst><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"><a:tint val="50000"/></a:schemeClr></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:fillStyleLst>`
  + `<a:lnStyleLst><a:ln w="9525"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln><a:ln w="25400"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln><a:ln w="38100"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln></a:lnStyleLst>`
  + `<a:effectStyleLst><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst><a:outerShdw blurRad="40000" dist="23000" dir="5400000"><a:srgbClr val="000000"><a:alpha val="35000"/></a:srgbClr></a:outerShdw></a:effectLst></a:effectStyle></a:effectStyleLst>`
  + `<a:bgFillStyleLst><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:bgFillStyleLst></a:fmtScheme></a:themeElements></a:theme>`;

const MASTER = `<?xml version="1.0" encoding="UTF-8"?><p:sldMaster ${NS}><p:cSld><p:bg><p:bgRef idx="1001"><a:schemeClr val="bg1"/></p:bgRef></p:bg><p:spTree>`
  + `<p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>`
  + ph(2, "Title Placeholder 1", "title", null, xfrm(457200, 205978, 8229600, 857250), txt("Master title"))
  + ph(3, "Text Placeholder 2", "body", 1, xfrm(457200, 1200150, 8229600, 3394472), txt("Master text"))
  + sp(4, "Footer band", `<p:spPr>${xfrm(0, 4943475, 9144000, 200025)}<a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:solidFill><a:schemeClr val="accent1"/></a:solidFill></p:spPr>`)
  + `</p:spTree></p:cSld><p:clrMap bg1="lt1" tx1="dk1" bg2="lt2" tx2="dk2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink"/>`
  + `<p:sldLayoutIdLst><p:sldLayoutId id="2147483649" r:id="rId1"/></p:sldLayoutIdLst><p:txStyles>`
  + `<p:titleStyle><a:lvl1pPr algn="ctr"><a:defRPr sz="4400"><a:solidFill><a:schemeClr val="tx1"/></a:solidFill><a:latin typeface="+mj-lt"/></a:defRPr></a:lvl1pPr></p:titleStyle>`
  + `<p:bodyStyle><a:lvl1pPr marL="342900" indent="-342900"><a:buFont typeface="Arial"/><a:buChar char="•"/><a:defRPr sz="3200"><a:solidFill><a:schemeClr val="tx1"/></a:solidFill><a:latin typeface="+mn-lt"/></a:defRPr></a:lvl1pPr>`
  + `<a:lvl2pPr marL="742950" indent="-285750"><a:buChar char="–"/><a:defRPr sz="2800"><a:solidFill><a:schemeClr val="tx1"/></a:solidFill></a:defRPr></a:lvl2pPr></p:bodyStyle>`
  + `<p:otherStyle><a:lvl1pPr><a:defRPr sz="1800"><a:solidFill><a:schemeClr val="tx1"/></a:solidFill><a:latin typeface="+mn-lt"/></a:defRPr></a:lvl1pPr></p:otherStyle></p:txStyles></p:sldMaster>`;

const LAYOUT = `<?xml version="1.0" encoding="UTF-8"?><p:sldLayout ${NS} type="title"><p:cSld name="Title Slide"><p:spTree>`
  + `<p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>`
  + ph(2, "Title 1", "ctrTitle", null, xfrm(685800, 1597819, 7772400, 1102519), "")
  + ph(3, "Subtitle 2", "subTitle", 1, xfrm(1371600, 2914650, 6400800, 1314450), `<p:txBody><a:bodyPr/><a:lstStyle><a:lvl1pPr marL="0" indent="0" algn="ctr"><a:buNone/><a:defRPr><a:solidFill><a:schemeClr val="tx1"><a:tint val="75000"/></a:schemeClr></a:solidFill></a:defRPr></a:lvl1pPr></a:lstStyle><a:p><a:endParaRPr lang="en-US"/></a:p></p:txBody>`)
  + `</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>`;

const TABLE = `<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id="8" name="Scores"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr>`
  + `<p:xfrm><a:off x="457200" y="3200400"/><a:ext cx="3657600" cy="741680"/></p:xfrm><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/table">`
  + `<a:tbl><a:tblPr firstRow="1" bandRow="1"><a:tableStyleId>{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}</a:tableStyleId></a:tblPr><a:tblGrid><a:gridCol w="1828800"/><a:gridCol w="1828800"/></a:tblGrid>`
  + ["Team|Score", "North|120"].map((row) => `<a:tr h="370840">${row.split("|").map((t) => `<a:tc><a:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang="en-US"/><a:t>${t}</a:t></a:r></a:p></a:txBody><a:tcPr/></a:tc>`).join("")}</a:tr>`).join("")
  + `</a:tbl></a:graphicData></a:graphic></p:graphicFrame>`;

const SLIDE_A = `<?xml version="1.0" encoding="UTF-8"?><p:sld ${NS}><p:cSld><p:spTree>`
  + `<p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>`
  + ph(2, "Title 1", "ctrTitle", null, "", txt("Hello &amp; welcome"))
  + ph(3, "Subtitle 2", "subTitle", 1, "", txt("Second line"))
  + sp(4, "Accent box", `<p:spPr>${xfrm(914400, 914400, 1828800, 914400)}<a:prstGeom prst="roundRect"><a:avLst/></a:prstGeom><a:solidFill><a:schemeClr val="accent2"><a:lumMod val="75000"/></a:schemeClr></a:solidFill><a:ln w="25400"><a:solidFill><a:srgbClr val="1F1F1F"/></a:solidFill><a:prstDash val="dash"/></a:ln></p:spPr>`
    + `<p:style><a:lnRef idx="1"><a:schemeClr val="accent1"/></a:lnRef><a:fillRef idx="3"><a:schemeClr val="accent1"/></a:fillRef><a:effectRef idx="3"><a:schemeClr val="accent1"/></a:effectRef><a:fontRef idx="minor"><a:schemeClr val="lt1"/></a:fontRef></p:style>`
    + `<p:txBody><a:bodyPr anchor="ctr"/><a:lstStyle/><a:p><a:pPr algn="ctr"/><a:r><a:rPr lang="en-US" b="1"/><a:t>Boxed</a:t></a:r></a:p></p:txBody>`)
  + `<p:pic><p:nvPicPr><p:cNvPr id="5" name="Logo" descr="A dot"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed="rId2"/><a:srcRect l="10000"/><a:stretch><a:fillRect/></a:stretch></p:blipFill>`
    + `<p:spPr>${xfrm(6400800, 457200, 914400, 914400)}<a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr></p:pic>`
  + `<p:grpSp><p:nvGrpSpPr><p:cNvPr id="6" name="Pair"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x="4572000" y="2743200"/><a:ext cx="1828800" cy="914400"/><a:chOff x="0" y="0"/><a:chExt cx="914400" cy="457200"/></a:xfrm></p:grpSpPr>`
    + sp(7, "Green square", `<p:spPr>${xfrm(457200, 0, 457200, 457200)}<a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val="00FF00"/></a:solidFill></p:spPr>`)
    + sp(9, "Blue dot", `<p:spPr>${xfrm(0, 0, 457200, 457200)}<a:prstGeom prst="ellipse"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val="0000FF"/></a:solidFill></p:spPr>`)
  + `</p:grpSp>`
  + TABLE
  + `<p:cxnSp><p:nvCxnSpPr><p:cNvPr id="10" name="Arrow"/><p:cNvCxnSpPr/><p:nvPr/></p:nvCxnSpPr><p:spPr>${xfrm(4572000, 4114800, 1828800, 0)}<a:prstGeom prst="straightConnector1"><a:avLst/></a:prstGeom><a:ln w="19050"><a:solidFill><a:srgbClr val="FF0000"/></a:solidFill><a:tailEnd type="triangle"/></a:ln></p:spPr></p:cxnSp>`
  + sp(11, "Free shape", `<p:spPr>${xfrm(7315200, 2743200, 914400, 914400)}<a:custGeom><a:pathLst><a:path w="100" h="100"><a:moveTo><a:pt x="50" y="0"/></a:moveTo><a:lnTo><a:pt x="100" y="100"/></a:lnTo><a:lnTo><a:pt x="0" y="100"/></a:lnTo><a:close/></a:path></a:pathLst></a:custGeom><a:solidFill><a:srgbClr val="FFAA00"/></a:solidFill></p:spPr>`)
  + `</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>`;

const SLIDE_B = `<?xml version="1.0" encoding="UTF-8"?><p:sld ${NS} show="0"><p:cSld><p:bg><p:bgPr><a:solidFill><a:srgbClr val="112233"/></a:solidFill><a:effectLst/></p:bgPr></p:bg><p:spTree>`
  + `<p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>`
  + ph(2, "Title 1", "title", null, "", txt("Second <![CDATA[slide]]>"))
  + `<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id="3" name="Sales chart"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x="0" y="0"/><a:ext cx="914400" cy="914400"/></p:xfrm><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/chart"><c:chart xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" r:id="rId9"/></a:graphicData></a:graphic></p:graphicFrame>`
  + `</p:spTree></p:cSld></p:sld>`;

const NOTES = `<?xml version="1.0" encoding="UTF-8"?><p:notes ${NS}><p:cSld><p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>`
  + ph(2, "Notes Placeholder 2", "body", 1, "", txt("Speak slowly.")) + `</p:spTree></p:cSld></p:notes>`;

function handPptx() {
  return zipOf([
    ["[Content_Types].xml", `<?xml version="1.0"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml"/></Types>`],
    ["_rels/.rels", rels([["rId1", "officeDocument", "ppt/presentation.xml"]])],
    ["ppt/presentation.xml", `<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\r\n<!-- written by hand --><p:presentation ${NS}><p:sldMasterIdLst><p:sldMasterId id="2147483648" r:id="rId1"/></p:sldMasterIdLst>`
      + `<p:sldIdLst><p:sldId id="256" r:id="rId3"/><p:sldId id="257" r:id="rId2"/></p:sldIdLst><p:sldSz cx="9144000" cy="5143500"/><p:notesSz cx="6858000" cy="9144000"/></p:presentation>`, true],
    ["ppt/_rels/presentation.xml.rels", rels([["rId1", "slideMaster", "slideMasters/slideMaster1.xml"], ["rId2", "slide", "slides/slide1.xml"], ["rId3", "slide", "slides/slide2.xml"], ["rId4", "theme", "theme/theme1.xml"]])],
    ["ppt/theme/theme1.xml", THEME, true],
    ["ppt/slideMasters/slideMaster1.xml", MASTER, true],
    ["ppt/slideMasters/_rels/slideMaster1.xml.rels", rels([["rId1", "slideLayout", "../slideLayouts/slideLayout1.xml"], ["rId2", "theme", "../theme/theme1.xml"]])],
    ["ppt/slideLayouts/slideLayout1.xml", LAYOUT, true],
    ["ppt/slideLayouts/_rels/slideLayout1.xml.rels", rels([["rId1", "slideMaster", "../slideMasters/slideMaster1.xml"]])],
    // The first slide in the deck's order is slide2.xml: order comes from sldIdLst, not from the part names.
    ["ppt/slides/slide2.xml", SLIDE_A, true],
    ["ppt/slides/_rels/slide2.xml.rels", rels([["rId1", "slideLayout", "../slideLayouts/slideLayout1.xml"], ["rId2", "image", "../media/image1.png"], ["rId3", "notesSlide", "../notesSlides/notesSlide1.xml"]])],
    ["ppt/slides/slide1.xml", SLIDE_B, true],
    ["ppt/slides/_rels/slide1.xml.rels", rels([["rId1", "slideLayout", "../slideLayouts/slideLayout1.xml"]])],
    ["ppt/notesSlides/notesSlide1.xml", NOTES],
    ["ppt/media/image1.png", PNG],
  ]);
}

// ---------------------------------------------------------------- XML

test("the XML reader keeps names, attributes, entities, CDATA and text, and skips comments and declarations", () => {
  const x = Pptx.parseXml('\ufeff<?xml version="1.0"?><!DOCTYPE x [<!ENTITY y "z">]><!-- c --><a:root xmlns:a="u" a:k="1 &lt; 2"><a:t>Tom &amp; Jerry &#x2713;&#65;</a:t><b/><a:t><![CDATA[<raw>]]></a:t></a:root>');
  assert.equal(x.n, "root");
  assert.equal(x.q, "a:root");
  assert.equal(x.a["a:k"], "1 < 2");
  assert.deepEqual(x.c.map((c) => c.n), ["t", "b", "t"]);
  assert.equal(x.c[0].t, "Tom & Jerry ✓A");
  assert.equal(x.c[2].t, "<raw>");
  assert.equal(Pptx.kid(x, "b").c.length, 0);
  assert.throws(() => Pptx.parseXml('<a x="1></a>'), /damaged/);
  assert.throws(() => Pptx.parseXml("just text"), /no root element/);
});

test("relationship targets resolve against their part", () => {
  assert.equal(Pptx.resolveTarget("ppt/slides/slide1.xml", "../media/image1.png"), "ppt/media/image1.png");
  assert.equal(Pptx.resolveTarget("ppt/presentation.xml", "slides/slide1.xml"), "ppt/slides/slide1.xml");
  assert.equal(Pptx.resolveTarget("ppt/slides/slide1.xml", "/ppt/media/a%20b.png"), "ppt/media/a b.png");
});

test("colour transforms follow DrawingML (lumMod, lumOff, tint, shade, alpha)", () => {
  const ctx = { theme: { colors: { colors: Array.from({ length: 12 }, () => ({ r: 0, g: 0, b: 0, a: 255 })) } }, colorMap: [] };
  ctx.theme.colors.colors[4] = { r: 0x4f, g: 0x81, b: 0xbd, a: 255 }; // accent1
  const c = (mods) => D.hex(Deck.colorOf({ base: { kind: "scheme", slot: "accent1" }, mods }, ctx));
  assert.equal(c([]), "#4F81BD");
  assert.equal(c([{ op: "lumMod", val: 20000 }, { op: "lumOff", val: 80000 }]), "#DCE6F2"); // PowerPoint's "Lighter 80%"
  assert.equal(c([{ op: "lumMod", val: 50000 }]), "#254061"); // "Darker 50%"
  assert.equal(D.hex(Deck.colorOf({ base: { kind: "rgb", rgb: { r: 255, g: 255, b: 255, a: 255 } }, mods: [{ op: "shade", val: 0 }] }, ctx)), "#000000");
  near(Deck.colorOf({ base: { kind: "scheme", slot: "accent1" }, mods: [{ op: "alpha", val: 40000 }] }, ctx).a, 0.4);
  // bg1 / tx1 go through the colour map: the default (bg1 → lt1), or the slide's own.
  ctx.theme.colors.colors[1] = { r: 255, g: 255, b: 255, a: 255 };
  assert.equal(D.hex(Deck.colorOf({ base: { kind: "scheme", slot: "bg1" } }, ctx)), "#FFFFFF");
  assert.equal(D.hex(Deck.colorOf({ base: { kind: "scheme", slot: "bg1" } }, { ...ctx, colorMap: [["bg1", "dk1"]] })), "#000000");
});

// ---------------------------------------------------------------- .pptx

test("a .pptx: slides in the deck's order as frames named by their titles, sized from sldSz", async () => {
  const { model, kind } = await Deck.load(handPptx());
  assert.equal(kind, "pptx");
  assert.equal(model.pages.length, 1);
  const frames = model.slides.map((id) => model.nodes.get(id));
  assert.deepEqual(frames.map((f) => f.name), ["1 · Hello & welcome", "2 · Second slide (hidden)"]);
  for (const f of frames) {
    assert.equal(f.type, "frame");
    near(f.width, 960); // 9144000 EMU / 9525
    near(f.height, 540);
    assert.ok(f.clip);
  }
  assert.ok(frames[1].transform[5] > frames[0].transform[5] + 540, "stacked top to bottom with a gap");
  assert.deepEqual([...model.pages[0].children].reverse(), model.slides, "the Layers panel lists slide 1 first");
  assert.equal(hexOf(frames[0].fills[0]), "#FFFFFF", "the master's background: bgRef 1001 with bg1");
  assert.equal(hexOf(frames[1].fills[0]), "#112233", "the slide's own background");
});

test("a .pptx: a title placeholder takes its place from the layout and its style from the master", async () => {
  const { model } = await Deck.load(handPptx());
  const title = byName(model, "Hello & welcome");
  assert.equal(title.type, "text");
  assert.equal(title.parent, "slide-1");
  near(title.transform[4], 685800 / 9525 + 7.2 * (4 / 3)); // the layout's x and the default inset
  near(title.transform[5], 1597819 / 9525 + 3.6 * (4 / 3));
  near(title.width, 7772400 / 9525 - 14.4 * (4 / 3));
  assert.equal(title.text.characters, "Hello & welcome");
  near(title.text.style.size, 44 * (4 / 3)); // the master's titleStyle, 44 pt
  assert.equal(title.text.style.family, "Calibri Light"); // +mj-lt from the theme
  assert.equal(title.text.alignH, "center");
  assert.equal(hexOf(title.fills[0]), "#000000");
  // The subtitle: the layout's list style (centred, no bullet, tx1 at 75% tint) over the master's body style.
  const sub = byName(model, "Second line");
  near(sub.text.style.size, 32 * (4 / 3));
  assert.equal(sub.text.alignH, "center");
  assert.equal(sub.text.characters, "Second line", "buNone: no bullet");
  assert.equal(hexOf(sub.fills[0]), D.hex(Deck.colorOf({ base: { kind: "rgb", rgb: { r: 0, g: 0, b: 0, a: 255 } }, mods: [{ op: "tint", val: 75000 }] }, {})));
  // The master's own shape is drawn on the slide; its placeholders aren't.
  const master = kids(model, "slide-1").find((n) => n.name === "Master");
  assert.equal(master.type, "group");
  assert.deepEqual(kids(model, master.id).map((n) => n.name), ["Footer band"]);
  assert.equal(hexOf(kids(model, master.id)[0].fills[0]), "#4F81BD");
  assert.ok(!byName(model, "Master title"));
});

test("a .pptx: a shape with a theme colour, its outline, shadow and centred text", async () => {
  const { model } = await Deck.load(handPptx());
  const box = byName(model, "Accent box");
  assert.equal(box.type, "rectangle");
  near(box.transform[4], 96);
  near(box.width, 192);
  const expect = D.hex(Deck.colorOf({ base: { kind: "rgb", rgb: { r: 0xc0, g: 0x50, b: 0x4d, a: 255 } }, mods: [{ op: "lumMod", val: 75000 }] }, {}));
  assert.equal(hexOf(box.fills[0]), expect, "accent2 at 75% luminance, not the style's accent1");
  // PowerPoint's "Red, Accent 2, Darker 25%" is #943634: the same within a step of rounding per channel.
  [0x94, 0x36, 0x34].forEach((v, k) => near(parseInt(expect.slice(1 + 2 * k, 3 + 2 * k), 16), v, 1));
  near(box.radii[0], 96 * 0.16667, 0.05); // roundRect's default corner
  assert.equal(hexOf(box.strokes[0]), "#1F1F1F");
  near(box.stroke.weight, 2 * (4 / 3));
  assert.deepEqual(box.stroke.dashes.map((d) => Math.round(d * 100) / 100), [10.67, 8]);
  assert.equal(box.effects[0].type, "dropShadow", "effectRef 3: the theme's outer shadow");
  near(box.effects[0].color.a, 0.35);
  const label = byName(model, "Boxed");
  assert.equal(label.text.alignH, "center");
  assert.equal(label.text.alignV, "center");
  assert.equal(label.text.style.styleName, "Bold");
  assert.equal(hexOf(label.fills[0]), "#FFFFFF", "the style's fontRef colour (lt1)");
});

test("a .pptx: a picture, a group scaled from its child space, a table, a connector, a custom shape and notes", async () => {
  const { model } = await Deck.load(handPptx());
  const pic = byName(model, "Logo");
  assert.equal(D.iconKind(pic), "image");
  assert.equal(pic.fills[0].type, "image");
  assert.equal(pic.fills[0].image.key, "ppt/media/image1.png");
  assert.equal(pic.fills[0].image.mode, "crop");
  near(pic.fills[0].image.transform[4], 0.1);
  near(pic.fills[0].image.transform[0], 0.9);
  assert.deepEqual([...(await model.images("ppt/media/image1.png"))], [...PNG]);

  const group = byName(model, "Pair");
  assert.equal(group.type, "group");
  near(group.transform[4], 480);
  near(group.transform[5], 288);
  const [green, blue] = kids(model, group.id);
  assert.equal(green.name, "Green square");
  near(green.transform[4], 96, 0.01); // 457200 EMU in a child space scaled twice
  near(green.width, 96);
  assert.equal(blue.type, "ellipse");
  near(D.bounds(model, green.id)[0], 576);

  const table = byName(model, "Scores");
  assert.equal(table.type, "group");
  const cells = kids(model, table.id);
  assert.deepEqual(cells.filter((n) => n.type === "text").map((n) => n.text.characters), ["Team", "Score", "North", "120"]);
  const header = cells.find((n) => n.name === "Cell 1, 1");
  assert.equal(hexOf(header.fills[0]), "#4F81BD", "Medium Style 2: the header row in accent1");
  const headText = cells.find((n) => n.name === "Team");
  assert.equal(headText.text.style.styleName, "Bold");
  assert.equal(hexOf(headText.fills[0]), "#FFFFFF");
  const body = cells.find((n) => n.name === "Cell 2, 1");
  assert.notEqual(hexOf(body.fills[0]), "#4F81BD");
  near(cells.find((n) => n.name === "North").text.style.size, 18 * (4 / 3), 0.01); // the master's otherStyle

  const arrow = byName(model, "Arrow");
  assert.equal(arrow.type, "vector");
  assert.equal(hexOf(arrow.strokes[0]), "#FF0000");
  assert.equal(arrow.shape.paths.fills.length, 1, "the tail's arrowhead");
  assert.equal(hexOf(arrow.fills[0]), "#FF0000");

  const free = byName(model, "Free shape");
  assert.equal(free.type, "vector");
  const b = D.pathBounds(free.shape.paths.fills[0].path);
  near(b[2], 96);
  near(b[3], 96);

  const notes = kids(model, "slide-1").find((n) => /^Notes:/.test(n.name));
  assert.equal(notes.visible, false);
  assert.equal(notes.text.characters, "Speak slowly.");
  assert.ok(model.warnings.some((w) => /chart is shown as a labelled box/.test(w)), model.warnings.join(" | "));
  assert.ok(byName(model, "Sales chart"), "the chart keeps its name and place");
});

test("a deck made by python-pptx: layouts, bullets, a picture, a table, shapes and notes", async () => {
  const { model } = await Deck.load(fixture("deck-review.pptx"));
  assert.deepEqual(model.slides.map((id) => model.nodes.get(id).name), ["1 · Quarterly Review", "2 · Agenda", "3 · A picture", "4 · Table", "5 · Theme colour"]);
  near(model.nodes.get("slide-1").width, 1280);
  const bullets = kids(model, "slide-2").find((n) => n.type === "text" && /Results/.test(n.text.characters));
  assert.match(bullets.text.characters, /^•\s+Results for the quarter\n\s+–\s+Revenue up 12%/);
  const lines = bullets.text.characters.split("\n");
  assert.equal(lines.length, 6);
  assert.ok(kids(model, "slide-3").some((n) => n.fills.some((p) => p.type === "image" && p.image.key === "ppt/media/image1.png")));
  const red = kids(model, "slide-3").find((n) => n.type === "text" && /Bold red/.test(n.text.characters));
  assert.equal(hexOf(red.text.runs[0].style.fills[0]), "#C02020");
  assert.equal(red.text.runs[0].style.styleName, "Bold");
  assert.ok(red.text.runs.some((r) => r.style.styleName === "Italic"));
  assert.ok(kids(model, "slide-4").some((n) => n.type === "group" && kids(model, n.id).some((c) => c.type === "text" && c.text.characters === "143")));
  const oval = byName(model, "Oval 2");
  assert.equal(oval.type, "ellipse");
  assert.equal(hexOf(oval.fills[0]), "#D99694", "accent2 lighter 40%");
  const star = byName(model, "5-Point Star 8");
  assert.equal(model.nodes.get(star.parent).name, "Group of two");
  assert.ok(kids(model, "slide-1").some((n) => !n.visible && /Welcome everyone/.test(n.text ? n.text.characters : "")));
  assert.deepEqual(model.warnings, []);
});

test("Ask Claude names the file as a DeckCraft file, not a FigCraft one", () => {
  assert.match(D.askText({ format: "DeckCraft", path: "talks/q1.pptx", page: "Slides", node: { id: "slide-2", name: "2 · Agenda" } }),
    /^In the DeckCraft file talks\/q1\.pptx, page "Slides", layer "2 · Agenda" \(id slide-2\): $/);
});

// ---------------------------------------------------------------- .deckcraft

test("DeckCraft's own files load: a title placeholder from its layout, a chart as a labelled box", async () => {
  const { model, kind } = await Deck.load(fixture("deck.deckcraft"));
  assert.equal(kind, "deckcraft");
  assert.deepEqual(model.slides.map((id) => model.nodes.get(id).name), ["1 · Golden «deck» ✓"]);
  near(model.nodes.get("slide-1").width, 1280);
  const title = byName(model, "Golden «deck» ✓");
  near(title.transform[4], 120 * (4 / 3) + 7.2 * (4 / 3)); // the layout's ctrTitle at x 120 pt
  near(title.text.style.size, 80); // 60 pt in the layout's list style
  assert.equal(title.text.alignH, "center");
  assert.equal(title.text.alignV, "bottom");
  assert.equal(title.text.style.family, "Inter");
  const chart = byName(model, "Bar chart");
  assert.equal(chart.type, "rectangle");
  assert.deepEqual(model.warnings, ["1 bar chart is shown as a labelled box (Crew draws only its frame)."]);

  const icon = (await Deck.load(fixture("deck-icon.deckcraft"))).model;
  const frame = icon.nodes.get("slide-1");
  near(frame.width, 512 * (4 / 3));
  assert.equal(frame.fills[0].color.a, 0, "a transparent background");
  const tile = byName(icon, "Rectangle 1");
  assert.equal(hexOf(tile.fills[0]), "#F26B1D");
  near(tile.radii[0], 640 * 0.233);
  assert.equal(byName(icon, "Oval 9").type, "ellipse");
  assert.equal(kids(icon, "slide-1").length, 9);
});

test("the skill's minimal .deckcraft example opens as written", async () => {
  const skill = fs.readFileSync(path.join(GALLERY, "deckcraft", "skill.md"), "utf8");
  const json = /```json\r?\n([\s\S]*?)```/.exec(skill)[1];
  const file = zipOf([["mimetype", "application/vnd.storyteller.deckcraft+zip"], ["presentation.json", json, true]]);
  const { model } = await Deck.load(file);
  assert.deepEqual(model.warnings, []);
  assert.deepEqual(model.slides.map((id) => model.nodes.get(id).name), ["1 · Hello from Crew"]);
  const title = byName(model, "Hello from Crew");
  near(title.text.style.size, 40 * (4 / 3));
  assert.equal(title.text.style.styleName, "Bold");
  assert.equal(hexOf(byName(model, "Accent bar").fills[0]), "#F26B1D", "accent2 of the example's theme");
  assert.ok(kids(model, "slide-1").some((n) => !n.visible && n.text && n.text.characters === "Say hello."));
  // The skill's Python adds a picture as media/<id>: the same shape here loads as an image layer.
  const doc = JSON.parse(json);
  doc.presentation.media.push({ id: 6, name: "dot.png", contentType: "image/png" });
  doc.presentation.slides[0].shapes.push({ id: 7, name: "Photo", xfrm: { x: 520, y: 180, w: 360, h: 240 }, kind: { type: "picture", fill: { media: 6, crop: [0, 0, 0, 0], mode: { kind: "stretch" } } }, geom: { kind: "preset", name: "rect" } });
  const withPic = (await Deck.load(zipOf([["mimetype", "application/vnd.storyteller.deckcraft+zip"], ["presentation.json", JSON.stringify(doc), true], ["media/6", PNG]]))).model;
  assert.equal(byName(withPic, "Photo").fills[0].image.key, "media/6");
  // A picture whose bytes aren't in the file is a grey box, and the file's notes say so.
  const lost = (await Deck.load(zipOf([["mimetype", "application/vnd.storyteller.deckcraft+zip"], ["presentation.json", JSON.stringify(doc), true]]))).model;
  assert.equal(byName(lost, "Photo").fills[0].type, "solid");
  assert.ok(lost.warnings.some((w) => /missing from the file/.test(w)));
});

test("a broken file says what's wrong", async () => {
  await assert.rejects(Deck.load(enc.encode("not a zip at all")), /isn't a presentation: a \.pptx or \.deckcraft file is a ZIP/);
  await assert.rejects(Deck.load(zipOf([["readme.txt", "hi"]])), /neither presentation\.json \(DeckCraft\) nor ppt\/presentation\.xml \(PowerPoint\)/);
  await assert.rejects(Deck.load(zipOf([["mimetype", "application/vnd.storyteller.deckcraft+zip"], ["presentation.json", "{nope"]])), /presentation\.json isn't valid JSON/);
  await assert.rejects(Deck.load(zipOf([["presentation.json", "{}"]])), /no "presentation"/);
  await assert.rejects(Deck.load(zipOf([["[Content_Types].xml", "<Types/>"]])), /no ppt\/presentation\.xml/);
  const cut = handPptx();
  await assert.rejects(Deck.load(cut.slice(0, cut.length - 30)), /damaged/);
  await assert.rejects(Deck.load(zipOf([["ppt/presentation.xml", "<p:presentation><p:sldIdLst>"]])),
    /damaged: ppt\/presentation\.xml isn't valid XML \(<p:sldIdLst> isn't closed/);
  await assert.rejects(Deck.load(zipOf([["ppt/presentation.xml", "<p:sld/>"]])), /isn't a presentation/);
});
