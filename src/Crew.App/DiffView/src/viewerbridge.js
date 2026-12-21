// The rules main.js applies to a viewer frame's requests before Crew sees them (crew:saveBytes, crew:sidecar, an
// export): which file a frame may write, and the bytes as base64 for Crew within what one message can carry. Crew
// checks again (GitPage.Viewers, ViewerWrites.Allows). Tested by tests/diffview/viewerbridge.test.mjs.

/** The most a viewer sends in one message (base64 of much more runs past the longest string): ViewerWrites.MaxBytes. */
export const MAX_BYTES = 256 * 1024 * 1024;

/**
 * Whether a frame ({ slug, shown }) may write the file `key` names (`doc`: its own bytes, or the file beside it): only a
 * file this frame was shown and that is still open (frame.shown: main.js adds a file when it shows it there and takes it
 * out when it closes), that its own handler shows (the doc's viewer is the frame's), that Crew said it may write
 * (crew:file's write: the meta.json declares "writes"), and that isn't read-only. Another open file of the same viewer,
 * never shown in this frame, isn't one.
 */
export function mayWrite(frame, key, doc) {
  return !!frame?.slug && !!frame.shown?.has(key) && !!doc && doc.viewer?.slug === frame.slug && !doc.readOnly && !!doc.file?.write;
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
