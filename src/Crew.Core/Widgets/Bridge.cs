using System.Text.Json;

namespace Crew.Core.Widgets;

/// <param name="Args">Always a JSON array (empty when the call had none).</param>
public record BridgeCall(string Id, string Method, JsonElement Args);

/// <summary>
/// The messages between a widget page and Crew: calls {id, method, args} from the page, replies {type: "reply", id,
/// result | error} and events {type: "event", name, payload} back. <see cref="Script"/> is the page side.
/// </summary>
public static class Bridge
{
    public static readonly IReadOnlySet<string> Methods =
        new HashSet<string>
        {
            "context", "jira", "microsoft", "shareFile", "ask", "openIssue", "focusIssue", "clock", "notify", "ready",
            "pickFolder", "folders", "listFiles", "forgetFolder", "storageGet", "storageSet", "storageRemove", "storageKeys",
            "comment", "attachment", "download", "buttons", "tabButtons", "show", "jiraProjects", "reportBug",
            "filesList", "filesGet", "filesSave", "filesRemove", "filesDownload", "filesOpen", "filesReveal", "filesExport",
            "cloudStatus", "cloudList", "cloudGet", "cloudRead", "cloudSave", "cloudRemove",
            "kvStatus", "kvGet", "kvSet", "kvRemove", "kvList", "kvWatch", "kvUnwatch",
            "remindersSet", "remindersRemove", "remindersList",
            "gitBranches", "gitLog",
            "terminalRun", "terminalList", "terminalShow",
        };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonElement NoArgs = JsonDocument.Parse("[]").RootElement.Clone();

    public static BridgeCall? Parse(string json, out string? error)
    {
        error = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) { error = "a call is a JSON object"; return null; }
            string? Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var (id, method) = (Str("id"), Str("method"));
            if (id is null || method is null) { error = "a call needs id and method"; return null; }
            var args = r.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array ? a.Clone() : NoArgs;
            return new BridgeCall(id, method, args);
        }
        catch (JsonException ex)
        {
            error = "not JSON: " + ex.Message;
            return null;
        }
    }

    public static string Reply(string id, object? result) => JsonSerializer.Serialize(new { type = "reply", id, result }, Json);

    public static string Error(string id, string message) => JsonSerializer.Serialize(new { type = "reply", id, error = message }, Json);

    public static string Event(string name, object? payload) => JsonSerializer.Serialize(new { type = "event", name, payload }, Json);

    public const string Script = """
        (() => {
          if (window.crew || window !== window.top || !window.chrome || !window.chrome.webview) return;
          const pending = new Map();
          const handlers = new Map();
          let next = 0;
          const call = (method, ...args) => new Promise((resolve, reject) => {
            const id = String(++next);
            pending.set(id, { resolve, reject });
            window.chrome.webview.postMessage(JSON.stringify({ id, method, args }));
          });
          // crew.cloud's data both ways: a Blob, ArrayBuffer or typed array goes over as a data URL; text and JSON as they are.
          const toCloud = d => new Promise((resolve, reject) => {
            if (d === undefined || d === null) return resolve('');
            if (d instanceof ArrayBuffer || ArrayBuffer.isView(d)) d = new Blob([d]);
            if (!(d instanceof Blob)) return resolve(d);
            const r = new FileReader();
            r.onload = () => resolve(r.result);
            r.onerror = () => reject(r.error);
            r.readAsDataURL(d);
          });
          const fromCloud = (got, as) => {
            if (!got) return null;
            if (as === 'dataUrl') return got.data;
            const comma = got.data.indexOf(',');
            const bin = atob(got.data.slice(comma + 1));
            const bytes = new Uint8Array(bin.length);
            for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
            if (as === 'blob') return new Blob([bytes], { type: got.file.type || 'application/octet-stream' });
            if (as === 'bytes') return bytes;
            const text = new TextDecoder().decode(bytes);
            return as === 'json' ? JSON.parse(text) : text;
          };
          window.chrome.webview.addEventListener('message', e => {
            let m = e.data;
            if (typeof m === 'string') { try { m = JSON.parse(m); } catch { return; } }
            if (!m) return;
            if (m.type === 'reply') {
              const p = pending.get(m.id);
              if (!p) return;
              pending.delete(m.id);
              if (m.error != null) p.reject(new Error(m.error)); else p.resolve(m.result);
            } else if (m.type === 'event') {
              if (m.name === 'themeChanged' && m.payload && m.payload.css) {
                let s = document.getElementById('crew-theme');
                if (!s) { s = document.createElement('style'); s.id = 'crew-theme'; (document.head || document.documentElement).appendChild(s); }
                s.textContent = m.payload.css;
              }
              for (const fn of [...(handlers.get(m.name) || [])]) { try { fn(m.payload); } catch (err) { console.error(err); } }
            }
          });
          window.crew = Object.freeze({
            context: () => call('context'),
            jira: (method, path, body) => call('jira', method, path, body === undefined ? null : body),
            microsoft: (method, path, body, options) => call('microsoft', method, path, body === undefined ? null : body, options || {}),
            shareFile: (name, text, people) => call('shareFile', name, text, people || []),
            ask: (prompt, options) => call('ask', prompt, options || {}),
            openIssue: key => call('openIssue', key),
            focusIssue: key => call('focusIssue', key),
            clock: state => call('clock', state),
            notify: (title, text) => call('notify', title, text || ''),
            ready: () => call('ready'),
            pickFolder: () => call('pickFolder'),
            folders: () => call('folders'),
            listFiles: (folderId, options) => call('listFiles', folderId, options || {}),
            forgetFolder: folderId => call('forgetFolder', folderId),
            comment: (key, text, options) => call('comment', key, text || '', options || {}),
            attachment: id => call('attachment', id),
            download: (id, name) => call('download', id, name || ''),
            jiraProjects: () => call('jiraProjects'),
            reportBug: report => call('reportBug', report || {}),
            buttons: list => call('buttons', list || []),
            show: () => call('show'),
            tabButtons: list => call('tabButtons', list || []),
            storage: Object.freeze({
              get: key => call('storageGet', key),
              set: (key, value) => call('storageSet', key, value === undefined ? null : value),
              remove: key => call('storageRemove', key),
              keys: () => call('storageKeys'),
            }),
            git: Object.freeze({
              branches: (repo, options) => call('gitBranches', String(repo || ''), options || {}),
              log: (repo, options) => call('gitLog', String(repo || ''), options || {}),
            }),
            terminal: Object.freeze({
              run: (command, options) => call('terminalRun', String(command || ''), options || {}),
              list: () => call('terminalList'),
              show: id => call('terminalShow', String(id || '')),
            }),
            reminders: Object.freeze({
              set: (id, reminder) => call('remindersSet', String(id), Object.assign({}, reminder || {}, { at: reminder && reminder.at instanceof Date ? reminder.at.getTime() : reminder && reminder.at, until: reminder && reminder.until instanceof Date ? reminder.until.getTime() : reminder && reminder.until })),
              remove: id => call('remindersRemove', String(id)),
              list: () => call('remindersList'),
            }),
            cloud: Object.freeze({
              status: () => call('cloudStatus'),
              list: folder => call('cloudList', folder || ''),
              get: name => call('cloudGet', name),
              read: (name, as) => call('cloudRead', name).then(got => fromCloud(got, as || 'text')),
              save: (name, data, options) => toCloud(data).then(d => call('cloudSave', name, d, options || {})),
              remove: name => call('cloudRemove', name),
            }),
            kv: Object.freeze({
              status: () => call('kvStatus'),
              get: (name, as) => call('kvGet', name).then(got => fromCloud(got, as || 'json')),
              set: (name, value, options) => toCloud(value === undefined ? null : value).then(d => call('kvSet', name, d, options || {})),
              remove: name => call('kvRemove', name),
              list: prefix => call('kvList', prefix || ''),
              // Listens before it asks, so the first event can't be missed; resolves to the function that stops it.
              watch: (prefix, fn) => {
                const id = 'w' + (++next);
                const on = e => { if (e && e.watch === id) fn({ kind: e.kind, name: e.name }); };
                if (!handlers.has('kv')) handlers.set('kv', new Set());
                handlers.get('kv').add(on);
                const drop = () => handlers.get('kv').delete(on);
                return call('kvWatch', id, prefix || '').then(() => () => { drop(); return call('kvUnwatch', id); }, e => { drop(); throw e; });
              },
            }),
            files: Object.freeze({
              list: folder => call('filesList', folder || ''),
              get: name => call('filesGet', name),
              save: (name, data) => call('filesSave', name, data === undefined ? '' : data),
              remove: name => call('filesRemove', name),
              download: (attachmentId, name) => call('filesDownload', attachmentId, name),
              open: name => call('filesOpen', name),
              reveal: name => call('filesReveal', name),
              export: name => call('filesExport', name),
            }),
            on: (name, fn) => { if (!handlers.has(name)) handlers.set(name, new Set()); handlers.get(name).add(fn); },
            off: (name, fn) => { const s = handlers.get(name); if (s) s.delete(fn); },
          });
        })();
        """;
}
