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
 * dragging the page has the class `crew-panning` (its cursor is a closed hand everywhere).
 */
export function middlePan(el, get, set) {
  let press = null;
  const root = document.documentElement;
  const end = () => {
    press = null;
    root.classList.remove('crew-panning');
  };
  el.addEventListener('mousedown', (e) => {
    if (e.button !== 1) return;
    e.preventDefault(); // no autoscroll circle, no paste
    e.stopPropagation(); // the editor doesn't take it as a click
    press = { from: { x: e.clientX, y: e.clientY }, start: get() };
    root.classList.add('crew-panning');
  }, true);
  el.addEventListener('auxclick', (e) => { if (e.button === 1) e.preventDefault(); }, true);
  window.addEventListener('mousemove', (e) => {
    if (!press) return;
    if (!(e.buttons & 4)) { end(); return; } // released outside the page
    e.preventDefault();
    set(panned(press.start, press.from, { x: e.clientX, y: e.clientY }));
  }, true);
  window.addEventListener('mouseup', (e) => { if (press && e.button === 1) { e.preventDefault(); end(); } }, true);
  window.addEventListener('blur', end);
}

/** Middle-button panning for a Monaco editor (in a diff, its right side: the left follows it). */
export function panEditor(el, editor) {
  middlePan(el,
    () => ({ left: editor.getScrollLeft(), top: editor.getScrollTop() }),
    (p) => editor.setScrollPosition({ scrollLeft: p.left, scrollTop: p.top }));
}
