// The rules main.js applies to a viewer frame's requests before Crew sees them (crew:saveBytes, crew:sidecar): which
// file a frame may write. Crew checks again (GitPage.Viewers, ViewerWrites.Allows). Tested by
// tests/diffview/viewerbridge.test.mjs.

/**
 * Whether a frame may write the file `doc` names (its own bytes, or the file beside it): only a file its own handler
 * shows (the doc's viewer is the frame's), that Crew said it may write (crew:file's write: the meta.json declares
 * "writes"), and that isn't read-only.
 */
export function mayWrite(frameSlug, doc) {
  return !!doc && !!frameSlug && doc.viewer?.slug === frameSlug && !doc.readOnly && !!doc.file?.write;
}
