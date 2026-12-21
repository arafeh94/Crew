// The middle mouse button drags the code, as the designer's canvas does: a hand while it's held, and the text follows
// the pointer up, down and sideways. Chromium's own middle click (the autoscroll circle) never starts.

/** The scroll position after the pointer moved from `from` to `to`, starting at `start`: the content follows it. */
export function panned(start, from, to) {
  return {
    left: Math.max(0, start.left - (to.x - from.x)),
    top: Math.max(0, start.top - (to.y - from.y)),
  };
}

/**
 * Pans with the middle button inside `el`: `get` reads the scroll position ({left, top}), `set` changes it. While
 * dragging the page has the class `crew-panning` (its cursor is a closed hand everywhere). Pointer events, caught
 * before the editor's own (Monaco reads pointerdown: a middle click was its Go to definition, "No definition found").
 */
export function middlePan(el, get, set) {
  let press = null;
  const root = document.documentElement;
  const middle = (e) => e.button === 1;
  // The middle button is ours: nothing under it sees its press, release or click.
  const swallow = (e) => { if (middle(e) || press) { e.preventDefault(); e.stopPropagation(); } };
  const end = (e) => {
    if (!press) return;
    if (e && el.hasPointerCapture && el.hasPointerCapture(press.id)) el.releasePointerCapture(press.id);
    press = null;
    root.classList.remove('crew-panning');
  };
  el.addEventListener('pointerdown', (e) => {
    if (!middle(e)) return;
    e.preventDefault(); // no autoscroll circle, no paste
    e.stopPropagation(); // the editor doesn't take it as a click (Go to definition)
    press = { id: e.pointerId, from: { x: e.clientX, y: e.clientY }, start: get() };
    if (el.setPointerCapture) el.setPointerCapture(e.pointerId); // keeps following outside the editor
    root.classList.add('crew-panning');
  }, true);
  el.addEventListener('pointermove', (e) => {
    if (!press || e.pointerId !== press.id) return;
    if (!(e.buttons & 4)) { end(e); return; } // released where we didn't hear it
    e.preventDefault();
    e.stopPropagation();
    set(panned(press.start, press.from, { x: e.clientX, y: e.clientY }));
  }, true);
  el.addEventListener('pointerup', (e) => { if (press && middle(e)) { swallow(e); end(e); } }, true);
  el.addEventListener('pointercancel', end, true);
  el.addEventListener('lostpointercapture', () => end(), true);
  for (const type of ['mousedown', 'mouseup', 'auxclick']) el.addEventListener(type, swallow, true);
  window.addEventListener('blur', () => end());
}

/** Middle-button panning for a Monaco editor (in a diff, its right side: the left follows it). */
export function panEditor(el, editor) {
  middlePan(el,
    () => ({ left: editor.getScrollLeft(), top: editor.getScrollTop() }),
    (p) => editor.setScrollPosition({ scrollLeft: p.left, scrollTop: p.top }));
}
