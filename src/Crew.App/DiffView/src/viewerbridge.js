// The rules main.js applies to a viewer frame's requests before Crew sees them (crew:saveBytes, crew:sidecar, an
// export): which file a frame may write, and the bytes as base64 for Crew within what one message can carry. Crew
// checks again (GitPage.Viewers, ViewerWrites.Allows). Tested by tests/diffview/viewerbridge.test.mjs.

/** The most a viewer sends in one message (base64 of much more runs past the longest string): ViewerWrites.MaxBytes. */
export const MAX_BYTES = 256 * 1024 * 1024;

/**
 * Whether a frame ({ slug, doc, inflight }) may write the file `key` names (`doc`: its own bytes, or the file beside
 * it): only the file it shows now (frame.doc), or one it has a write in flight for that it sent while showing it
 * (frame.inflight: writeSent / writeAnswered), that its own handler shows (the doc's viewer is the frame's), that Crew
 * said it may write (crew:file's write: the meta.json declares "writes"), and that isn't read-only. A file it showed
 * earlier, still open in another tab, isn't one.
 */
export function mayWrite(frame, key, doc) {
  const its = !!frame?.slug && (frame.doc === key || (frame.inflight?.get(key) ?? 0) > 0);
  return its && !!doc && doc.viewer?.slug === frame.slug && !doc.readOnly && !!doc.file?.write;
}

/**
 * A write passed on to Crew for `key`: counted in flight when the frame shows that file now (a write for the file it
 * showed before only while one sent then is still unanswered). Returns the key to hand to writeAnswered, or null.
 */
export function writeSent(frame, key) {
  if (frame.doc !== key) return null;
  frame.inflight.set(key, (frame.inflight.get(key) ?? 0) + 1);
  return key;
}

/** Crew answered a write writeSent counted. */
export function writeAnswered(frame, key) {
  const n = (frame.inflight.get(key) ?? 0) - 1;
  if (n > 0) frame.inflight.set(key, n);
  else frame.inflight.delete(key);
}

/** A file renamed: the frame showing it, and its writes in flight, follow it. True when the frame shows it. */
export function followRename(frame, from, to) {
  const n = frame.inflight.get(from);
  if (n) {
    frame.inflight.delete(from);
    frame.inflight.set(to, (frame.inflight.get(to) ?? 0) + n);
  }
  if (frame.doc !== from) return false;
  frame.doc = to;
  return true;
}

/** Bytes as base64 for Crew, or null when there are too many (over `max`, or past the longest string the engine builds). */
export function base64(bytes, max = MAX_BYTES) {
  if (!(bytes instanceof Uint8Array) || bytes.length > max) return null;
  try {
    let s = '';
    for (let i = 0; i < bytes.length; i += 0x8000) s += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
    return btoa(s);
  } catch {
    return null;
  }
}
