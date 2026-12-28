import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import {
  KyberwareError,
  PROBLEM_CODES,
  createApiClient,
  createTraceparent,
  parseRetryAfter,
  problemCodeOf,
  toIsoTimestamp,
} from '../src/api';
import { createKyberware } from '../src/index';
import type { Logger } from '../src/log';
import { createFetchMock, jsonResponse } from './helpers';

const SDK_KEY = 'kybsdk_0123456789abcdef_SECRETSECRET';

/** A problem `type` URI. The host is arbitrary on purpose: the SDK must only read the code. */
const problemType = (code: string): string => `https://problems.example/problems/${code}`;

function spyLogger(): { logger: Logger; lines: unknown[][] } {
  const lines: unknown[][] = [];
  const push = (...args: unknown[]): void => {
    lines.push(args);
  };
  const logger: Logger = { level: 'debug', error: push, warn: push, info: push, debug: push, child: () => logger };
  return { logger, lines };
}

describe('api client', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('posts JSON with the bearer key, a traceparent and no credentials', async () => {
    const { fetch, calls } = createFetchMock(() => jsonResponse(202, { accepted: 1, rejected: 0 }));
    const api = createApiClient({ endpoint: 'https://links.example.sk/', sdkKey: SDK_KEY, timeoutMs: 4000, fetchImpl: fetch });

    const ack = await api.sendEvents({ install_id: 'a', events: [{ type: 'session' }] });

    expect(ack).toEqual({ accepted: 1, rejected: 0 });
    expect(calls).toHaveLength(1);
    const call = calls[0]!;
    expect(call.url).toBe('https://links.example.sk/v1/events');
    expect(call.init.method).toBe('POST');
    expect(call.headers.authorization).toBe(`Bearer ${SDK_KEY}`);
    expect(call.headers['content-type']).toBe('application/json');
    expect(call.headers.traceparent).toMatch(/^00-[0-9a-f]{32}-[0-9a-f]{16}-01$/);
    expect(call.init.credentials).toBe('omit');
    expect(call.init.redirect).toBe('error');
    expect(call.init.keepalive).toBe(false);
    expect(call.rawBody).toBe('{"install_id":"a","events":[{"type":"session"}]}');
  });

  it('routes resolve to /v1/resolve and returns the raw body', async () => {
    const { fetch, calls } = createFetchMock(() =>
      jsonResponse(200, { matched: false, match_type: 'none', confidence: 0, params: {}, expires_in: 0 }),
    );
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 4000, fetchImpl: fetch });
    const body = await api.resolve({ install_id: 'a', platform: 'ios' });
    expect(calls[0]!.url).toBe('https://links.example.sk/v1/resolve');
    expect(body).toMatchObject({ match_type: 'none' });
  });

  it('passes keepalive through for unload flushes', async () => {
    const { fetch, calls } = createFetchMock(() => jsonResponse(202, { accepted: 1 }));
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 4000, fetchImpl: fetch });
    await api.sendEvents({ install_id: 'a', events: [{ type: 'session' }] }, { keepalive: true });
    expect(calls[0]!.init.keepalive).toBe(true);
  });

  it('uses a fresh traceparent per request', async () => {
    const { fetch, calls } = createFetchMock(() => jsonResponse(202, { accepted: 1 }));
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 4000, fetchImpl: fetch });
    await api.sendEvents({ install_id: 'a', events: [{ type: 'session' }] });
    await api.sendEvents({ install_id: 'a', events: [{ type: 'session' }] });
    expect(calls[0]!.headers.traceparent).not.toBe(calls[1]!.headers.traceparent);
    expect(createTraceparent()).not.toMatch(/^00-0{32}-/);
  });

  it('turns 429 into a retriable error carrying Retry-After and the problem type', async () => {
    const { fetch } = createFetchMock(() =>
      jsonResponse(
        429,
        { type: problemType(PROBLEM_CODES.rateLimited), title: 'Too many requests', status: 429, detail: 'slow down' },
        { 'retry-after': '30' },
      ),
    );
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 4000, fetchImpl: fetch });
    const error = await api.sendEvents({ install_id: 'a', events: [{ type: 'session' }] }).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(KyberwareError);
    const kyberware = error as KyberwareError;
    expect(kyberware.code).toBe('http');
    expect(kyberware.status).toBe(429);
    expect(kyberware.retriable).toBe(true);
    expect(kyberware.retryAfterMs).toBe(30_000);
    expect(kyberware.problemType).toBe('https://problems.example/problems/rate-limited');
    expect(kyberware.problemCode).toBe(PROBLEM_CODES.rateLimited);
    expect(kyberware.problem?.detail).toBe('slow down');
  });

  it.each([
    [400, PROBLEM_CODES.validationFailed, false],
    [401, PROBLEM_CODES.unauthorized, false],
    [403, PROBLEM_CODES.forbidden, false],
    [413, PROBLEM_CODES.payloadTooLarge, false],
    [408, undefined, true],
    [500, undefined, true],
    [500, PROBLEM_CODES.internalError, true],
    [503, PROBLEM_CODES.dependencyUnavailable, true],
  ])('classifies HTTP %i (retriable: %s)', async (status, code, retriable) => {
    const type = code === undefined ? undefined : problemType(code);
    const { fetch } = createFetchMock(() => jsonResponse(status, type === undefined ? undefined : { type, status }));
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 4000, fetchImpl: fetch });
    const error = (await api.resolve({ install_id: 'a', platform: 'ios' }).catch((e: unknown) => e)) as KyberwareError;
    expect(error.code).toBe('http');
    expect(error.status).toBe(status);
    expect(error.retriable).toBe(retriable);
    expect(error.problemType).toBe(type);
    expect(error.problemCode).toBe(code);
  });

  it('reads the problem code from any host, ignoring query, fragment and a trailing slash', () => {
    expect(problemCodeOf('https://docs.example/problems/rate-limited')).toBe('rate-limited');
    expect(problemCodeOf('https://other.example/errors/rate-limited/?v=2#top')).toBe('rate-limited');
    expect(problemCodeOf('rate-limited')).toBe('rate-limited');
    expect(problemCodeOf('https://docs.example/')).toBe('docs.example');
    expect(problemCodeOf('')).toBeUndefined();
    expect(problemCodeOf(undefined)).toBeUndefined();
    expect(problemCodeOf(null)).toBeUndefined();
    expect(problemCodeOf(123)).toBeUndefined();
    expect(new KyberwareError('http', 'x', { problem: { type: null } as never }).problemCode).toBeUndefined();
  });

  it('reads the problem code in linear time, whatever the server sends', () => {
    const slashes = '/'.repeat(200_000);
    const started = performance.now();
    expect(problemCodeOf(`${slashes}x${slashes}`)).toBe('x');
    expect(problemCodeOf(`${slashes}x`)).toBe('x');
    expect(problemCodeOf(slashes)).toBeUndefined();
    expect(performance.now() - started).toBeLessThan(500);
  });

  it('times out with AbortController and reports a retriable timeout', async () => {
    vi.useFakeTimers();
    const hanging = vi.fn(
      (_input: RequestInfo | URL, init?: RequestInit) =>
        new Promise<Response>((_resolve, reject) => {
          init?.signal?.addEventListener('abort', () => {
            reject(new DOMException('aborted', 'AbortError'));
          });
        }),
    ) as unknown as typeof fetch;
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 1500, fetchImpl: hanging });
    const pending = api.resolve({ install_id: 'a', platform: 'ios' });
    const settled = pending.catch((e: unknown) => e);
    await vi.advanceTimersByTimeAsync(1499);
    await vi.advanceTimersByTimeAsync(2);
    const error = (await settled) as KyberwareError;
    expect(error).toBeInstanceOf(KyberwareError);
    expect(error.code).toBe('timeout');
    expect(error.retriable).toBe(true);
    expect(error.message).toContain('1500');
  });

  it('keeps the timeout running while the body is read', async () => {
    vi.useFakeTimers();
    const stalledBody = vi.fn(
      (_input: RequestInfo | URL, init?: RequestInit) =>
        Promise.resolve({
          ok: true,
          status: 200,
          headers: new Headers(),
          text: () =>
            new Promise<string>((_resolve, reject) => {
              init?.signal?.addEventListener('abort', () => {
                reject(new DOMException('aborted', 'AbortError'));
              });
            }),
        } as unknown as Response),
    ) as unknown as typeof fetch;
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 1500, fetchImpl: stalledBody });
    const settled = api.resolve({ install_id: 'a', platform: 'ios' }).catch((e: unknown) => e);
    await vi.advanceTimersByTimeAsync(1501);
    const error = (await settled) as KyberwareError;
    expect(error).toBeInstanceOf(KyberwareError);
    expect(error.code).toBe('timeout');
    expect(error.retriable).toBe(true);
  });

  it('reports a network failure as retriable', async () => {
    const failing = vi.fn(() => Promise.reject(new TypeError('Failed to fetch'))) as unknown as typeof fetch;
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 4000, fetchImpl: failing });
    const error = (await api.resolve({ install_id: 'a', platform: 'ios' }).catch((e: unknown) => e)) as KyberwareError;
    expect(error.code).toBe('network');
    expect(error.retriable).toBe(true);
    expect(error.cause).toBeInstanceOf(TypeError);
  });

  it('refuses a 2xx without a JSON body', async () => {
    const { fetch } = createFetchMock(() => new Response('<html>', { status: 200, headers: { 'content-type': 'text/html' } }));
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 4000, fetchImpl: fetch });
    const error = (await api.resolve({ install_id: 'a', platform: 'ios' }).catch((e: unknown) => e)) as KyberwareError;
    expect(error.code).toBe('malformed');
    expect(error.retriable).toBe(false);
  });

  it('never writes the SDK key to the console or into an error', async () => {
    const { logger, lines } = spyLogger();
    const { fetch } = createFetchMock(() => jsonResponse(401, { type: problemType(PROBLEM_CODES.unauthorized), title: 'Unauthorized' }));
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 4000, fetchImpl: fetch, logger });
    const error = (await api.resolve({ install_id: 'a', platform: 'ios' }).catch((e: unknown) => e)) as KyberwareError;
    expect(error.message).not.toContain(SDK_KEY);
    expect(JSON.stringify(lines)).not.toContain(SDK_KEY);
    expect(lines.length).toBeGreaterThan(0);
  });

  it('parses Retry-After as seconds or as an HTTP date', () => {
    expect(parseRetryAfter('30')).toBe(30_000);
    expect(parseRetryAfter(null)).toBeUndefined();
    expect(parseRetryAfter('soon')).toBeUndefined();
    const now = Date.parse('2026-09-03T10:00:00Z');
    expect(parseRetryAfter('Thu, 03 Sep 2026 10:00:10 GMT', now)).toBe(10_000);
    expect(parseRetryAfter('Thu, 03 Sep 2026 09:00:00 GMT', now)).toBe(0);
    // At most five minutes, also for a number that JavaScript reads as Infinity.
    expect(parseRetryAfter('Thu, 03 Sep 2026 11:00:00 GMT', now)).toBe(300_000);
    expect(parseRetryAfter('3600')).toBe(300_000);
    expect(parseRetryAfter('9'.repeat(400))).toBe(300_000);
  });

  it('posts login hints to /v1/login-hints via sendLoginHint', async () => {
    const { fetch, calls } = createFetchMock(() =>
      jsonResponse(202, { accepted: true, expires_at: '2026-09-04T10:00:00+00:00' }),
    );
    const api = createApiClient({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, timeoutMs: 4000, fetchImpl: fetch });
    const res = await api.sendLoginHint({
      login_key: 'acct_hash',
      click_id: 'clk_123',
      consent: { analytics: true, attribution: true },
    });
    expect(calls[0]!.url).toBe('https://links.example.sk/v1/login-hints');
    expect(res).toEqual({ accepted: true, expires_at: '2026-09-04T10:00:00+00:00' });
  });

  it('recordLoginHint gates on attribution consent and extracts dl_cid from location.search', async () => {
    const { fetch, calls } = createFetchMock(() =>
      jsonResponse(202, { accepted: true, expires_at: '2026-09-04T10:00:00+00:00' }),
    );
    const originalUrl = window.location.href;
    window.history.replaceState({}, '', '?dl_cid=clk_url_99&utm_source=ig');
    try {
      const kyberware = createKyberware({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, fetchImpl: fetch });
      const denied = await kyberware.recordLoginHint({ loginKey: 'usr_1' });
      expect(denied).toEqual({ accepted: false });
      expect(calls).toHaveLength(0);

      kyberware.setConsent({ attribution: true });
      const accepted = await kyberware.recordLoginHint({ loginKey: 'usr_1', deeplinkPath: '/vip' });
      expect(accepted).toEqual({ accepted: true, expiresAt: '2026-09-04T10:00:00+00:00' });
      expect(calls).toHaveLength(1);
      expect(calls[0]!.body).toMatchObject({
        login_key: 'usr_1',
        click_id: 'clk_url_99',
        deeplink_path: '/vip',
        consent: { attribution: true },
      });

      const byUrl = await kyberware.recordLoginHint({
        loginKey: 'usr_2',
        url: 'https://go.example.sk/autumn',
      });
      expect(byUrl).toEqual({ accepted: true, expiresAt: '2026-09-04T10:00:00+00:00' });
      expect(calls).toHaveLength(2);
      expect(calls[1]!.body).toMatchObject({
        login_key: 'usr_2',
        url: 'https://go.example.sk/autumn',
        consent: { attribution: true },
      });
      expect(calls[1]!.body).not.toHaveProperty('click_id');
      kyberware.destroy();
    } finally {
      window.history.replaceState({}, '', originalUrl);
    }
  });

  it('recordLoginHint gives no expiry when the engine refuses the hint', async () => {
    // For example, the consent mode of the tenant does not permit it. The answer has only this member.
    const { fetch, calls } = createFetchMock(() => jsonResponse(202, { accepted: false }));
    const kyberware = createKyberware({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, fetchImpl: fetch });
    kyberware.setConsent({ attribution: true });
    const refused = await kyberware.recordLoginHint({ loginKey: 'usr_1', clickId: 'clk_123' });
    expect(calls).toHaveLength(1);
    expect(refused).toStrictEqual({ accepted: false, expiresAt: undefined });
    kyberware.destroy();
  });
});

describe('a time without Z and without an offset is UTC, as in the control plane', () => {
  beforeEach(() => {
    vi.stubEnv('TZ', 'America/New_York');
    expect(new Date(2026, 11, 24).getTimezoneOffset(), 'the browser is not in UTC').toBe(300);
  });

  afterEach(() => {
    vi.unstubAllEnvs();
  });

  it.each([
    ['2026-12-24T18:00:00', '2026-12-24T18:00:00.000Z'],
    ['2026-12-24T18:00', '2026-12-24T18:00:00.000Z'],
    ['2026-12-24T18:00:00.123456', '2026-12-24T18:00:00.123Z'],
    ['2026-12-24t18:00:00', '2026-12-24T18:00:00.000Z'],
    ['2026-12-24 18:00:00', '2026-12-24T18:00:00.000Z'],
    // In New York, the clocks skip this time.
    ['2026-03-08T02:30:00', '2026-03-08T02:30:00.000Z'],
    ['2026-12-24', '2026-12-24T00:00:00.000Z'],
    ['2026-12-24T18:00:00Z', '2026-12-24T18:00:00.000Z'],
    ['2026-12-24T18:00:00+02:00', '2026-12-24T16:00:00.000Z'],
    ['2026-12-24T18:00-05:00', '2026-12-24T23:00:00.000Z'],
    ['Thu Dec 24 2026 18:00:00 GMT+0100 (Central European Standard Time)', '2026-12-24T17:00:00.000Z'],
    ['2026-12-24T25:00:00', undefined],
  ])('%s', (value, instant) => {
    expect(toIsoTimestamp(value)).toBe(instant);
  });

  it('in the ts of a consent and of an event', async () => {
    const { fetch, calls } = createFetchMock(() => jsonResponse(202, { accepted: 1, rejected: 0 }));
    const kyberware = createKyberware({ endpoint: 'https://links.example.sk', sdkKey: SDK_KEY, fetchImpl: fetch });

    expect(kyberware.setConsent({ analytics: true, ts: '2026-12-24T18:00:00' }).ts).toBe('2026-12-24T18:00:00.000Z');
    kyberware.track({ type: 'session', ts: '2026-12-24T18:00:00' });
    await kyberware.flush();

    expect(calls[0]!.body!.events).toEqual([{ type: 'session', ts: '2026-12-24T18:00:00.000Z' }]);
    kyberware.destroy();
  });
});
