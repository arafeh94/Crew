// Decides when a loading indicator shows, so quick loads never flash it and slow ones don't flicker.
// - Loading that ends within `delay` ms: the loader never shows.
// - Once shown, it stays at least `minShow` ms, even if loading ends sooner.
// start() begins a load (and cancels any earlier one); finish(done) ends it and calls done() once the loader may go.
// Timers are injectable for tests. Used by index.html; tested by tests/widgets/delayed-loading.test.mjs.
(function (root) {
  function delayedLoading(options) {
    const o = Object.assign({ delay: 300, minShow: 600, onChange() {}, setTimeout, clearTimeout, now: () => Date.now() }, options);
    // Called unbound: browsers refuse setTimeout called as a method of another object ("Illegal invocation").
    const later = o.setTimeout, cancel = o.clearTimeout;
    let timer = null, shown = false, shownAt = 0, run = 0;
    const clear = () => { if (timer !== null) { cancel(timer); timer = null; } };
    const set = value => { if (shown !== value) { shown = value; o.onChange(value); } };
    return {
      get shown() { return shown; },
      start() {
        clear();
        const id = ++run;
        set(false);
        timer = later(() => { timer = null; if (id === run) { shownAt = o.now(); set(true); } }, o.delay);
        return id;
      },
      finish(done) {
        clear();
        const id = run;
        if (!shown) { if (done) done(false); return; }
        const wait = Math.max(0, o.minShow - (o.now() - shownAt));
        timer = later(() => { timer = null; if (id !== run) return; set(false); if (done) done(true); }, wait);
      },
      // Stops everything without calling back (the view went away or a newer load took over).
      dispose() { clear(); run++; set(false); },
    };
  }
  if (typeof module !== "undefined" && module.exports) module.exports = { delayedLoading };
  else root.delayedLoading = delayedLoading;
})(typeof window !== "undefined" ? window : globalThis);
