const LOOPBACK_HOSTS = new Set(['localhost', '127.0.0.1', '[::1]', '::1']);

/**
 * Validate a configured HTTP(S) URL.
 *
 * Accepts `https:` URLs without embedded credentials. `http:` is permitted only for loopback hosts
 * in local development unless `allowInsecureHttp` is explicitly set to `true`.
 */
export function isSafeWebUrl(raw: string, allowInsecureHttp = false): boolean {
  if (typeof raw !== 'string' || raw === '' || /\s/.test(raw)) return false;
  let parsed: URL;
  try {
    parsed = new URL(raw);
  } catch {
    return false;
  }
  if (parsed.username !== '' || parsed.password !== '' || parsed.hostname === '') return false;
  if (parsed.protocol === 'https:') return true;
  if (parsed.protocol === 'http:') {
    return allowInsecureHttp || LOOPBACK_HOSTS.has(parsed.hostname.toLowerCase());
  }
  return false;
}

/** The click identifier (`dl_cid`) in the query string of a page URL. */
export function clickIdFromSearch(search: string): string | undefined {
  const clickId = new URLSearchParams(search).get('dl_cid');
  return clickId === null || clickId === '' ? undefined : clickId;
}

/**
 * Build the Install-Referrer-shaped referrer from the page URL: `dl_cid` plus `utm_*`,
 * percent-encoded like the Android referrer (`dl_cid%3D…%26utm_source%3D…`). Nothing else
 * from the query string is read, and nothing at all unless a `dl_cid` is present.
 */
export function referrerFromSearch(search: string): string | undefined {
  const clickId = clickIdFromSearch(search);
  if (clickId === undefined) return undefined;
  const picked = new URLSearchParams({ dl_cid: clickId });
  for (const [key, value] of new URLSearchParams(search)) {
    if (/^utm_[a-z0-9_]+$/i.test(key) && !picked.has(key)) picked.set(key, value);
  }
  return encodeURIComponent(picked.toString());
}
