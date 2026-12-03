// Tests for the music widget's logic. Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const dir = path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "music");
const L = require(path.join(dir, "library.js"));
const Tags = require(path.join(dir, "tags.js"));

const file = p => ({ path: p, name: p.split("/").pop(), url: "https://x/" + p, size: 1 });
const folders = [{ id: "a", name: "Quran", path: "C:\\Music\\Quran" }, { id: "b", name: "Focus", path: "D:\\Focus" }];
const files = {
  a: [file("Loose 2.mp3"), file("Loose 10.mp3"), file("Afasy/18 Kahf.mp3"), file("Afasy/Juz/1 Fatiha.mp3"),
    file("Afasy/Juz/Deep/x.mp3"), file("Afasy/Juz/Deep/a.mp3"), file("Empty parent/Child/song.flac")],
  b: [],
};
const tree = () => L.buildTree(folders, id => files[id]);

test("every added folder is a top-level group and every subfolder a nested one, three levels deep", () => {
  const { roots, groups, tracks } = tree();
  assert.deepEqual(roots.map(g => g.name), ["Quran", "Focus"]);
  const quran = roots[0];
  assert.deepEqual(quran.children.map(g => g.name), ["Afasy", "Empty parent"]);
  const deep = groups.get("a:Afasy/Juz/Deep");
  assert.equal(deep.parentId, "a:Afasy/Juz");
  assert.equal(groups.get("a:Afasy/Juz").parentId, "a:Afasy");
  assert.deepEqual(deep.tracks.map(t => t.title), ["a", "x"]);
  assert.equal(deep.path, "C:\\Music\\Quran\\Afasy\\Juz\\Deep");
  assert.equal(tracks.size, 7);
  assert.equal(tracks.get("a:Afasy/18 Kahf.mp3").groupId, "a:Afasy");
});

test("tracks and folders sort by name, numbers in order; titles drop the extension", () => {
  const quran = tree().roots[0];
  assert.deepEqual(quran.tracks.map(t => t.title), ["Loose 2", "Loose 10"]);
});

test("track counts include subfolders", () => {
  const { roots, groups } = tree();
  assert.equal(L.countAll(roots[0]), 7);
  assert.equal(L.countAll(groups.get("a:Afasy")), 4);
  assert.equal(L.countAll(roots[1]), 0);
});

test("Play folder plays the group itself when it has tracks", () => {
  const { groups } = tree();
  assert.equal(L.firstPlayable(groups.get("a:")).id, "a:");
  assert.equal(L.firstPlayable(groups.get("a:Afasy")).id, "a:Afasy");
});

test("Play folder on a parent without tracks plays its first subfolder that has some, depth first", () => {
  const { groups, roots } = tree();
  assert.equal(L.firstPlayable(groups.get("a:Empty parent")).id, "a:Empty parent/Child");
  const only = L.buildTree([folders[0]], () => [file("A/B/C/deep.mp3"), file("Z/z.mp3")]);
  assert.equal(L.firstPlayable(only.roots[0]).id, "a:A/B/C");
  assert.equal(L.firstPlayable(roots[1]), null);
});

test("ancestors run from the top folder down", () => {
  const { groups } = tree();
  assert.deepEqual(L.ancestors(groups, groups.get("a:Afasy/Juz/Deep")).map(g => g.name), ["Quran", "Afasy", "Juz", "Deep"]);
});

test("next and previous wrap around when repeat is on", () => {
  assert.equal(L.stepIndex(2, 3, 1, "group"), 0);
  assert.equal(L.stepIndex(0, 3, -1, "group"), 2);
  assert.equal(L.stepIndex(2, 3, 1, "one"), 0);
  assert.equal(L.stepIndex(1, 3, 1, "group"), 2);
});

test("at the end of the queue with repeat off, playback stops", () => {
  assert.equal(L.stepIndex(2, 3, 1, "off"), null);
  assert.equal(L.stepIndex(0, 3, -1, "off"), null);
  assert.equal(L.stepIndex(0, 3, 1, "off"), 1);
  assert.equal(L.stepIndex(0, 0, 1, "group"), null);
});

test("shuffle keeps every track and puts the picked one first", () => {
  const list = [1, 2, 3, 4, 5, 6];
  for (let i = 0; i < 20; i++) {
    const s = L.shuffled(list, 4);
    assert.equal(s[0], 4);
    assert.deepEqual([...s].sort(), list);
  }
});

const on = { pauseOnClockOut: true, pauseOnBreak: true };

test("clock out and break pause playing music when their setting is on", () => {
  assert.deepEqual(L.presence("clockOut", { ...on, playing: true, pausedBy: null }), { action: "pause", pausedBy: "presence" });
  assert.deepEqual(L.presence("break", { ...on, playing: true, pausedBy: null }), { action: "pause", pausedBy: "presence" });
  assert.equal(L.presence("break", { ...on, pauseOnBreak: false, playing: true, pausedBy: null }).action, null);
  assert.equal(L.presence("clockOut", { ...on, pauseOnClockOut: false, playing: true, pausedBy: null }).action, null);
});

test("coming back resumes only what auto-pause stopped", () => {
  assert.deepEqual(L.presence("clockIn", { ...on, playing: false, pausedBy: "presence" }), { action: "resume", pausedBy: null });
  assert.deepEqual(L.presence("clockIn", { ...on, playing: false, pausedBy: "user" }), { action: null, pausedBy: "user" });
  assert.deepEqual(L.presence("clockIn", { ...on, playing: false, pausedBy: null }), { action: null, pausedBy: null });
});

test("a pause the user made survives a break: clocking in doesn't start the music", () => {
  let s = { ...on, playing: false, pausedBy: "user" };
  s = { ...s, ...L.presence("break", s) };
  assert.equal(s.pausedBy, "user");
  assert.equal(L.presence("clockIn", s).action, null);
});

test("time reads m:ss, and h:mm:ss past an hour", () => {
  assert.equal(L.time(65), "1:05");
  assert.equal(L.time(3725), "1:02:05");
  assert.equal(L.time(null), "");
});

// ---------- tags ----------
const bytes = (...parts) => new Uint8Array(parts.flatMap(p => typeof p === "string" ? [...Buffer.from(p, "latin1")] : Array.isArray(p) ? p : [...p]));
const be32 = n => [n >>> 24 & 255, n >>> 16 & 255, n >>> 8 & 255, n & 255];
const ss = n => [n >> 21 & 127, n >> 14 & 127, n >> 7 & 127, n & 127];
const le = n => [n & 255, n >> 8 & 255, n >> 16 & 255, n >>> 24 & 255];
const PNG = [0x89, 0x50, 0x4e, 0x47, 1, 2, 3];

function id3v3() {
  const frame = (id, body) => bytes(id, be32(body.length), [0, 0], body);
  const body = bytes(
    frame("TIT2", bytes([0], "Al-Kahf")),
    frame("TPE1", bytes([1, 0xff, 0xfe], Buffer.from("Afasy", "utf16le"), [0, 0])),
    frame("APIC", bytes([0], "image/png", [0], [3], "cover", [0], PNG)),
    [0, 0, 0, 0]);
  return bytes("ID3", [3, 0, 0], ss(body.length), body, "audio...");
}

test("ID3v2.3: title, UTF-16 artist and the embedded cover", () => {
  const b = id3v3();
  assert.equal(Tags.tagLength(b), b.length - "audio...".length);
  const t = Tags.parse(b);
  assert.equal(t.title, "Al-Kahf");
  assert.equal(t.artist, "Afasy");
  assert.equal(t.picture.mime, "image/png");
  assert.deepEqual([...t.picture.bytes], PNG);
});

test("ID3v2.4: UTF-8 text and syncsafe frame sizes", () => {
  const frame = (id, body) => bytes(id, ss(body.length), [0, 0], body);
  const body = bytes(frame("TIT2", bytes([3], Buffer.from("سورة الكهف", "utf8"))));
  const t = Tags.parse(bytes("ID3", [4, 0, 0], ss(body.length), body));
  assert.equal(t.title, "سورة الكهف");
  assert.equal(t.picture, null);
});

function flacFile() {
  const comments = ["TITLE=Deep Focus", "artist=Someone"].map(s => Buffer.from(s, "utf8"));
  const vorbis = bytes(le(3), "lib", le(comments.length), ...comments.map(c => bytes(le(c.length), c)));
  const pic = bytes(be32(3), be32(10), "image/jpeg", be32(0), be32(1), be32(1), be32(24), be32(0), be32(PNG.length), PNG);
  const block = (type, last, body) => bytes([(last ? 0x80 : 0) | type, body.length >> 16 & 255, body.length >> 8 & 255, body.length & 255], body);
  const meta = bytes("fLaC", block(0, false, new Uint8Array(34)), block(4, false, vorbis), block(6, true, pic));
  return { meta, file: bytes(meta, "frames...") };
}

test("FLAC: Vorbis comments (any case) and the PICTURE block", () => {
  const t = Tags.parse(flacFile().file);
  assert.equal(t.title, "Deep Focus");
  assert.equal(t.artist, "Someone");
  assert.equal(t.picture.mime, "image/jpeg");
  assert.deepEqual([...t.picture.bytes], PNG);
});

test("FLAC: reading stops at the end of the last metadata block, asking for more until it sees it", () => {
  const { meta, file } = flacFile();
  assert.equal(Tags.tagLength(file), meta.length);
  assert.ok(Tags.tagLength(file.subarray(0, 20)) > 20);
});

test("files without tags read nothing and parse to empty", () => {
  const b = bytes([0xff, 0xfb, 0x90, 0x64], new Uint8Array(20));
  assert.equal(Tags.tagLength(b), 0);
  assert.deepEqual(Tags.parse(b), { title: "", artist: "", picture: null });
});
