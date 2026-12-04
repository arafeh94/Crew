// Connect's saved profiles and AWS keys. A profile is one environment's log group with its viewer kind; keys are
// stored once and shared by the profiles that use them. A secret is kept only encrypted (AES-GCM) with a key the page
// can use but never read out (WebCrypto, non-extractable, kept in the widget's IndexedDB). Loaded by index.html
// (window.ConnectProfiles) and by the node tests (module.exports), which give it an in-memory store.
(function (root, make) {
  if (typeof module === 'object' && module.exports) module.exports = make();
  else root.ConnectProfiles = make();
})(typeof self !== 'undefined' ? self : this, function () {
  const STORE_KEY = 'connect';
  const enc = new TextEncoder();
  const dec = new TextDecoder();
  const b64 = buf => { let s = ''; for (const b of new Uint8Array(buf)) s += String.fromCharCode(b); return btoa(s); };
  const unb64 = s => Uint8Array.from(atob(s), c => c.charCodeAt(0));
  const rid = p => p + '_' + Array.from(globalThis.crypto.getRandomValues(new Uint8Array(6)), b => b.toString(16).padStart(2, '0')).join('');

  const DEFAULTS = () => ({
    version: 1,
    onboarded: false,
    keys: [],          // [{id, keyId, login, account, secret: {iv, data}}]
    profiles: [],      // [{id, env, key, group, kind, region}]
    settings: { profile: null, range: '15m', tz: 'UTC', live: true },
    reports: {},       // eventId → Jira key
    projects: {},      // profile id → Jira project chosen for reports
  });

  /**
   * storage: {get(key), set(key, value)} (crew.storage); vaultKey: {get() → CryptoKey|null, set(CryptoKey)}.
   */
  function Profiles(storage, vaultKey) {
    let data = DEFAULTS();
    let cryptoKey = null;

    async function aes() {
      if (cryptoKey) return cryptoKey;
      cryptoKey = await vaultKey.get();
      if (!cryptoKey) {
        cryptoKey = await globalThis.crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
        await vaultKey.set(cryptoKey);
      }
      return cryptoKey;
    }

    async function seal(text) {
      const iv = globalThis.crypto.getRandomValues(new Uint8Array(12));
      const data = await globalThis.crypto.subtle.encrypt({ name: 'AES-GCM', iv }, await aes(), enc.encode(text));
      return { iv: b64(iv), data: b64(data) };
    }

    async function open(box) {
      try {
        const plain = await globalThis.crypto.subtle.decrypt({ name: 'AES-GCM', iv: unb64(box.iv) }, await aes(), unb64(box.data));
        return dec.decode(plain);
      } catch {
        const e = new Error('The saved secret can no longer be read. Enter it again.');
        e.type = 'SecretLost';
        throw e;
      }
    }

    const save = () => storage.set(STORE_KEY, data);

    const self = {
      get data() { return data; },

      async load() {
        const saved = await storage.get(STORE_KEY);
        data = { ...DEFAULTS(), ...(saved && typeof saved === 'object' ? saved : {}) };
        data.settings = { ...DEFAULTS().settings, ...(data.settings || {}) };
        return data;
      },

      save,

      /** Saves a key (or a new secret for a key already saved). Returns its id. */
      async saveKey({ keyId, secret, login, account }) {
        let k = data.keys.find(x => x.keyId === keyId);
        if (!k) { k = { id: rid('k'), keyId }; data.keys.push(k); }
        if (secret) k.secret = await seal(secret);
        if (login) k.login = login;
        if (account) k.account = account;
        await save();
        return k.id;
      },

      key: id => data.keys.find(k => k.id === id) || null,

      /** The login {accessKeyId, secretAccessKey} for a saved key. */
      async login(keyRef) {
        const k = self.key(keyRef);
        if (!k || !k.secret) { const e = new Error('This profile has no secret. Enter it again.'); e.type = 'SecretLost'; throw e; }
        return { accessKeyId: k.keyId, secretAccessKey: await open(k.secret) };
      },

      /** AKIA••••••••7Q4M */
      masked(keyId) { const s = String(keyId || ''); return s.length > 8 ? s.slice(0, 4) + '•'.repeat(8) + s.slice(-4) : s; },

      async addProfile(p) {
        const profile = { id: rid('p'), region: 'eu-central-1', ...p };
        data.profiles.push(profile);
        if (!data.settings.profile) data.settings.profile = profile.id;
        await save();
        return profile;
      },

      async updateProfile(id, patch) {
        const p = data.profiles.find(x => x.id === id);
        if (!p) return null;
        Object.assign(p, patch);
        await save();
        return p;
      },

      /** Removes a profile, and its key when no other profile uses it. */
      async removeProfile(id) {
        const p = data.profiles.find(x => x.id === id);
        data.profiles = data.profiles.filter(x => x.id !== id);
        if (p && !data.profiles.some(x => x.key === p.key)) data.keys = data.keys.filter(k => k.id !== p.key);
        if (data.settings.profile === id) data.settings.profile = data.profiles.length ? data.profiles[0].id : null;
        delete data.projects[id];
        await save();
      },

      profile: id => data.profiles.find(p => p.id === id) || null,

      async setSettings(patch) { Object.assign(data.settings, patch); await save(); },
      async setOnboarded(v = true) { data.onboarded = v; await save(); },
      async setReport(eventId, key) { data.reports[eventId] = key; const ids = Object.keys(data.reports); if (ids.length > 500) delete data.reports[ids[0]]; await save(); },
      async setProject(profileId, key) { data.projects[profileId] = key; await save(); },
    };
    return self;
  }

  /** The browser's key store: the CryptoKey object in IndexedDB (it can be stored there without being exportable). */
  function IndexedDbKey(name = 'connect-vault') {
    const db = () => new Promise((resolve, reject) => {
      const r = indexedDB.open(name, 1);
      r.onupgradeneeded = () => r.result.createObjectStore('keys');
      r.onsuccess = () => resolve(r.result);
      r.onerror = () => reject(r.error);
    });
    const tx = (mode, fn) => db().then(d => new Promise((resolve, reject) => {
      const t = d.transaction('keys', mode);
      const req = fn(t.objectStore('keys'));
      t.oncomplete = () => resolve(req && req.result);
      t.onerror = () => reject(t.error);
    }));
    return {
      get: () => tx('readonly', s => s.get('aes')).then(v => v || null),
      set: key => tx('readwrite', s => s.put(key, 'aes')),
    };
  }

  return { Profiles, IndexedDbKey, STORE_KEY };
});
