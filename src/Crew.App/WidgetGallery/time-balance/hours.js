// Time & Balance's hour math, without the page. Loaded by index.html (window.TBHours) and by the node tests
// (module.exports). Times are milliseconds since 1970, days are local.
(function (root, make) {
  if (typeof module === 'object' && module.exports) module.exports = make();
  else root.TBHours = make();
})(typeof self !== 'undefined' ? self : this, function () {
  const HOUR = 3.6e6;
  const midnight = t => { const d = new Date(t); d.setHours(0, 0, 0, 0); return d.getTime(); };

  /**
   * Hours worked today from Crew's Teams clock. clock: {state, todayHours} as read at readAt; todayHours is the whole
   * day (every session, breaks left out). While clocked in it keeps counting, so the time since the read is added;
   * a read from before midnight counts only today's part. Never less than ownMin, the minutes this widget counted.
   */
  function today(clock, readAt, now, ownMin) {
    let h = 0;
    const running = clock && clock.state === 'in';
    if (clock && readAt && readAt >= midnight(now)) {
      h = +clock.todayHours || 0;
      if (running && now > readAt) h += (now - readAt) / HOUR;
    } else if (running) h = (now - midnight(now)) / HOUR;
    return Math.max(0, h, (+ownMin || 0) / 60);
  }

  /**
   * What today counts towards the target so far: the full target once the day is done (clocked out after working),
   * until then only what's worked, capped at the target, so a day in progress never shows as behind.
   */
  function dueToday(target, open, hours) {
    return !open && hours > 0 ? target : Math.min(target, Math.max(0, hours));
  }

  /** The target for these days: the full target on past workdays, today's share (dueToday) for today. */
  function due(days, { today: todayKey, target, isWorkday, open, hoursToday }) {
    let sum = 0;
    for (const k of days) {
      if (k > todayKey || !isWorkday(k)) continue;
      sum += k === todayKey ? dueToday(target, open, hoursToday) : target;
    }
    return sum;
  }

  return { HOUR, today, dueToday, due };
});
