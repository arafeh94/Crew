// Connect's AI search, without the page: a question in plain words becomes the search language (and maybe a time
// range) through Crew's AI (crew.ask, which goes through Relay). Loaded by index.html (window.ConnectAi) and by the
// node tests (module.exports).
(function (root, make) {
  if (typeof module === 'object' && module.exports) module.exports = make();
  else root.ConnectAi = make();
})(typeof self !== 'undefined' ? self : this, function () {
  const PRESETS = ['5m', '15m', '1h', '24h', '7d'];

  const SCHEMA = {
    type: 'object',
    properties: {
      query: { type: 'string', description: 'The search, in the search language. Empty matches everything.' },
      range: { type: 'string', enum: ['keep', ...PRESETS, 'custom'], description: 'keep: the question names no time.' },
      from: { type: 'string', description: 'With range custom: the start, ISO 8601 in UTC.' },
      to: { type: 'string', description: 'With range custom: the end, ISO 8601 in UTC.' },
      summary: { type: 'string', description: 'What the search finds, in a few plain words.' },
    },
    required: ['query', 'range', 'summary'],
  };

  const short = v => { const s = typeof v === 'string' ? v : JSON.stringify(v); return s.length > 40 ? s.slice(0, 40) + '…' : s; };

  /**
   * The fields the loaded events carry, most common first, each with a few of its values, so the model searches
   * fields that exist with values written the way the logs write them.
   */
  function fieldsOf(events, max = 40) {
    const seen = new Map();
    const add = (k, v) => {
      if (v === undefined || v === null || v === '' || typeof v === 'object') return;
      let f = seen.get(k);
      if (!f) { f = { name: k, count: 0, values: new Set() }; seen.set(k, f); }
      f.count++;
      if (f.values.size < 4) f.values.add(short(v));
    };
    for (const ev of events.slice(0, 400)) {
      add('level', ev.level);
      for (const [k, v] of Object.entries(ev.fields || {})) add(k, v);
      for (const [k, v] of Object.entries(ev.json || {})) if (!(ev.fields && k in ev.fields)) add(k, v);
    }
    return [...seen.values()].sort((a, b) => b.count - a.count).slice(0, max).map(f => ({ name: f.name, values: [...f.values] }));
  }

  /** The prompt: the search language, the fields with sample values, the clock, then the question. */
  function prompt({ question, kind, events, now, zone, offset, query }) {
    const fields = fieldsOf(events).map(f => `- ${f.name}: ${f.values.join(', ')}`).join('\n');
    return [
      `You turn a QA tester's question about ${kind} logs into a search for a log viewer. Answer only with the JSON asked for.`,
      '',
      'The search language:',
      '- words are ANDed; OR joins the terms beside it (tenant:46 OR tenant:9 status:5xx is (46 or 9) and 5xx); ( ) groups',
      '- a leading - negates a term: -path:/health',
      '- free text matches anywhere in the line; "a phrase" in quotes',
      '- field:value is exact (case-insensitive); field:* has a value; wildcards: path:/auth/*',
      '- numbers compare: latency:>500 (ms), status:>=400; status:5xx means 500-599',
      '- level is INFO, WARN or ERROR',
      '',
      'Fields in the loaded logs (with some values):',
      fields || '- (none loaded yet)',
      '',
      `Now: ${new Date(now).toISOString()} (UTC). The tester reads times in ${zone} (${offset}); times they name are in that zone.`,
      'range: keep unless the question names a time. Use a preset (5m, 15m, 1h, 24h, 7d) for "last …"; for anything else use custom with from and to in UTC.',
      query ? `The current search is: ${query} (replace it unless the question says to add to it).` : '',
      '',
      `Question: ${question}`,
    ].filter(l => l !== null).join('\n');
  }

  /** The answer as a search: { query, range: null | {preset} | {from, to}, summary }. Throws with a plain reason. */
  function read(reply, compile) {
    if (!reply) throw new Error('The AI gave no answer');
    if (reply.error) throw new Error(reply.error);
    let o = reply.json;
    if (!o && typeof reply.answer === 'string') {
      const m = /\{[\s\S]*\}/.exec(reply.answer);
      try { o = m ? JSON.parse(m[0]) : null; } catch { o = null; }
    }
    if (!o || typeof o !== 'object' || typeof o.query !== 'string') throw new Error("The AI's answer wasn't a search");
    const query = o.query.trim();
    if (compile) {
      try { compile(query); } catch (e) { throw new Error(`The AI wrote a search that doesn't work (${e.message}): ${query}`); }
    }
    let range = null;
    if (PRESETS.includes(o.range)) range = { preset: o.range };
    else if (o.range === 'custom') {
      const from = Date.parse(o.from), to = Date.parse(o.to);
      if (from < to) range = { from, to };
    }
    return { query, range, summary: typeof o.summary === 'string' ? o.summary.trim() : '' };
  }

  return { SCHEMA, PRESETS, fieldsOf, prompt, read };
});
