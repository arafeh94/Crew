// Connect's AWS calls, straight from the page: no AWS CLI, no connect.sh. Requests are signed with AWS Signature
// Version 4 in the browser's own crypto (WebCrypto); CloudWatch Logs answers browsers (it sends CORS headers).
// Loaded by index.html (window.ConnectAws) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === 'object' && module.exports) module.exports = make();
  else root.ConnectAws = make();
})(typeof self !== 'undefined' ? self : this, function () {
  const enc = new TextEncoder();
  const subtle = () => globalThis.crypto.subtle;
  const hex = buf => Array.from(new Uint8Array(buf), b => b.toString(16).padStart(2, '0')).join('');
  const bytes = v => (typeof v === 'string' ? enc.encode(v) : v);

  async function sha256Hex(data) { return hex(await subtle().digest('SHA-256', bytes(data))); }

  async function hmac(key, data) {
    const k = await subtle().importKey('raw', bytes(key), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
    return new Uint8Array(await subtle().sign('HMAC', k, bytes(data)));
  }

  /** 2015-08-30T12:36:00.000Z → 20150830T123600Z */
  const amzDate = d => d.toISOString().replace(/[-:]|\.\d{3}/g, '');

  /**
   * Signs a request (SigV4, signed headers in the Authorization header). Returns the headers to send: the given ones
   * lower-cased, plus host, x-amz-date, x-amz-security-token (temporary logins) and authorization.
   */
  async function sign({ method, host, path = '/', query = '', headers = {}, body = '', region, service,
    accessKeyId, secretAccessKey, sessionToken, date = new Date() }) {
    const t = amzDate(date), day = t.slice(0, 8);
    const h = {};
    for (const [k, v] of Object.entries(headers)) h[k.toLowerCase()] = String(v);
    h.host = host;
    h['x-amz-date'] = t;
    if (sessionToken) h['x-amz-security-token'] = sessionToken;
    const names = Object.keys(h).sort();
    const canonical = [
      method, path, query,
      names.map(n => `${n}:${h[n].trim().replace(/\s+/g, ' ')}\n`).join(''),
      names.join(';'),
      await sha256Hex(body),
    ].join('\n');
    const scope = `${day}/${region}/${service}/aws4_request`;
    const toSign = ['AWS4-HMAC-SHA256', t, scope, await sha256Hex(canonical)].join('\n');
    let key = await hmac('AWS4' + secretAccessKey, day);
    key = await hmac(key, region);
    key = await hmac(key, service);
    key = await hmac(key, 'aws4_request');
    const signature = hex(await hmac(key, toSign));
    h.authorization = `AWS4-HMAC-SHA256 Credential=${accessKeyId}/${scope}, SignedHeaders=${names.join(';')}, Signature=${signature}`;
    return h;
  }

  /** An AWS error: type is AWS's short name (AccessDeniedException, ThrottlingException …), or NetworkError. */
  function AwsError(type, message, status) {
    const e = new Error(message || type);
    e.type = type;
    e.status = status || 0;
    return e;
  }

  /**
   * One CloudWatch Logs action (FilterLogEvents, DescribeLogStreams …) with a login {accessKeyId, secretAccessKey,
   * sessionToken?}. Resolves AWS's JSON answer; rejects with an AwsError. A call with no answer after timeoutMs
   * rejects with type Timeout: calls run one at a time, so one that hangs would hold up every call after it.
   */
  async function logs(login, action, payload, { region, fetch: f = globalThis.fetch, date, signal, timeoutMs = 30000 } = {}) {
    const host = `logs.${region}.amazonaws.com`;
    const body = JSON.stringify(payload);
    const headers = await sign({
      method: 'POST', host, body, region, service: 'logs', date, ...login,
      headers: { 'content-type': 'application/x-amz-json-1.1', 'x-amz-target': 'Logs_20140328.' + action },
    });
    delete headers.host; // the browser sets it (and refuses it from a page)
    let res;
    if (signal && signal.aborted) throw AwsError('AbortError', 'Stopped.');
    const ctl = typeof AbortController === 'function' ? new AbortController() : null;
    const stop = () => ctl.abort();
    if (ctl && signal) signal.addEventListener('abort', stop, { once: true });
    let late = false;
    const timer = ctl && timeoutMs ? setTimeout(() => { late = true; ctl.abort(); }, timeoutMs) : null;
    let text;
    try {
      res = await f(`https://${host}/`, { method: 'POST', headers, body, ...(ctl ? { signal: ctl.signal } : signal ? { signal } : {}) });
      text = await res.text();
    } catch (e) {
      if (late) throw AwsError('Timeout', "AWS didn't answer in time.");
      if (e && e.name === 'AbortError') throw AwsError('AbortError', 'Stopped.');
      throw AwsError('NetworkError', "Can't reach AWS. Check the internet connection.");
    } finally {
      if (timer) clearTimeout(timer);
      if (ctl && signal) signal.removeEventListener('abort', stop);
    }
    let json = {};
    try { json = text ? JSON.parse(text) : {}; } catch { /* not JSON */ }
    if (!res.ok) {
      const raw = json.__type || (res.headers && res.headers.get && res.headers.get('x-amzn-ErrorType')) || 'HTTP' + res.status;
      throw AwsError(raw.split('#').pop().split(':')[0], json.message || json.Message || text, res.status);
    }
    return json;
  }

  /**
   * Who a login is: {account, arn, login} from STS GetCallerIdentity, which needs no permission, so it checks the
   * key and secret themselves.
   */
  async function identity(login, { region, fetch: f = globalThis.fetch, date } = {}) {
    const host = `sts.${region}.amazonaws.com`;
    const body = 'Action=GetCallerIdentity&Version=2011-06-15';
    const headers = await sign({
      method: 'POST', host, body, region, service: 'sts', date, ...login,
      headers: { 'content-type': 'application/x-www-form-urlencoded; charset=utf-8' },
    });
    delete headers.host;
    headers.accept = 'application/json';
    let res;
    try { res = await f(`https://${host}/`, { method: 'POST', headers, body }); }
    catch (e) { throw AwsError('NetworkError', "Can't reach AWS. Check the internet connection."); }
    const text = await res.text();
    let json = {};
    try { json = text ? JSON.parse(text) : {}; } catch { /* XML or nothing */ }
    if (!res.ok) {
      const err = (json.Error) || (json.ErrorResponse && json.ErrorResponse.Error) || {};
      const xml = /<Code>([^<]+)<\/Code>[\s\S]*?<Message>([^<]*)<\/Message>/.exec(text) || [];
      throw AwsError(err.Code || xml[1] || 'HTTP' + res.status, err.Message || xml[2] || text, res.status);
    }
    const r = (json.GetCallerIdentityResponse && json.GetCallerIdentityResponse.GetCallerIdentityResult) || {};
    const arn = r.Arn || '';
    return { account: r.Account || '', arn, login: arn.split(/[/:]/).pop() || arn };
  }

  /** Every log group name the login may list (all pages, at most `max`). */
  async function logGroups(login, opts = {}, max = 1000) {
    const names = [];
    let nextToken;
    do {
      const r = await logs(login, 'DescribeLogGroups', { limit: 50, ...(nextToken ? { nextToken } : {}) }, opts);
      for (const g of r.logGroups || []) names.push(g.logGroupName);
      nextToken = r.nextToken;
    } while (nextToken && names.length < max);
    return names;
  }

  /** Whether the login can read a log group: one FilterLogEvents call for a single line of the last day. */
  async function canRead(login, group, opts = {}) {
    try {
      await logs(login, 'FilterLogEvents', { logGroupName: group, startTime: Date.now() - 864e5, limit: 1 }, opts);
      return true;
    } catch (e) {
      if (/AccessDenied|NotAuthorized|ResourceNotFound/.test(e.type)) return false;
      throw e;
    }
  }

  return { sign, logs, identity, logGroups, canRead, AwsError, amzDate };
});
