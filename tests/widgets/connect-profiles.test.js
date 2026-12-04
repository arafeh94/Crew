// Tests for Connect's profiles and encrypted keys. Run: node --test tests/widgets
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const { Profiles } = require(path.join(__dirname, "..", "..", "src", "Crew.App", "WidgetGallery", "connect", "profiles.js"));

function memory() {
  const kv = {};
  let key = null;
  return {
    storage: { get: async k => (k in kv ? JSON.parse(JSON.stringify(kv[k])) : null), set: async (k, v) => { kv[k] = JSON.parse(JSON.stringify(v)); } },
    vault: { get: async () => key, set: async k => { key = k; } },
    kv,
    lose: () => { key = null; },
  };
}

test("a secret is stored only encrypted and comes back for calls", async () => {
  const m = memory();
  const p = Profiles(m.storage, m.vault);
  await p.load();
  const ref = await p.saveKey({ keyId: "AKIAABCDEFGH7Q4M", secret: "wJalr/SECRET", login: "uat-log-reader", account: "412654396288" });
  assert.ok(!JSON.stringify(m.kv).includes("wJalr/SECRET"));
  const again = Profiles(m.storage, m.vault);
  await again.load();
  assert.deepEqual(await again.login(ref), { accessKeyId: "AKIAABCDEFGH7Q4M", secretAccessKey: "wJalr/SECRET" });
  assert.equal(again.masked("AKIAABCDEFGH7Q4M"), "AKIA••••••••7Q4M");
});

test("a lost vault key asks for the secret again", async () => {
  const m = memory();
  const p = Profiles(m.storage, m.vault);
  await p.load();
  const ref = await p.saveKey({ keyId: "AKIA1", secret: "s" });
  m.lose();
  const fresh = Profiles(m.storage, m.vault);
  await fresh.load();
  await assert.rejects(fresh.login(ref), e => e.type === "SecretLost");
});

test("profiles share keys; removing the last user of a key removes it; the default moves on", async () => {
  const m = memory();
  const p = Profiles(m.storage, m.vault);
  await p.load();
  const ref = await p.saveKey({ keyId: "AKIA1", secret: "s" });
  assert.equal(await p.saveKey({ keyId: "AKIA1", secret: "s2" }), ref);
  const a = await p.addProfile({ env: "Staging", key: ref, group: "/ecs/x/backend", kind: "backend" });
  const b = await p.addProfile({ env: "Staging", key: ref, group: "/ecs/x/celery-worker", kind: "celery" });
  assert.equal(p.data.settings.profile, a.id);
  assert.equal(a.region, "eu-central-1");
  await p.removeProfile(a.id);
  assert.equal(p.data.keys.length, 1);
  assert.equal(p.data.settings.profile, b.id);
  await p.removeProfile(b.id);
  assert.equal(p.data.keys.length, 0);
  assert.equal(p.data.settings.profile, null);
});
