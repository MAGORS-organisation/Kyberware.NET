import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { createKyberware, isDeterministic } from '../src/index';
import type { KyberwareClient } from '../src/types';
import { WIRE, createFetchMock, jsonResponse } from './helpers';

const UNMATCHED = JSON.parse(WIRE.RESOLVE_RESPONSE_UNMATCHED) as Record<string, unknown>;

const UUID_V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

describe('consent gates', () => {
  const clients: KyberwareClient[] = [];

  function client(extra: Partial<Parameters<typeof createKyberware>[0]> = {}, responder = () => jsonResponse(200, UNMATCHED)) {
    const mock = createFetchMock(responder);
    const kyberware = createKyberware({
      endpoint: 'https://links.example.sk',
      sdkKey: 'kybsdk_test',
      platform: 'android',
      appVersion: '3.4.1',
      fetchImpl: mock.fetch,
      logLevel: 'silent',
      ...extra,
    });
    clients.push(kyberware);
    return { kyberware, calls: mock.calls };
  }

  beforeEach(() => {
    localStorage.clear();
    sessionStorage.clear();
    history.replaceState({}, '', '/');
  });

  afterEach(() => {
    for (const c of clients.splice(0)) c.destroy();
  });

  it('starts fully denied and with no identifier at all', () => {
    const { kyberware } = client();
    expect(kyberware.getConsent()).toEqual({ analytics: false, attribution: false });
    expect(kyberware.getInstallId()).toBeNull();
    expect(localStorage.length).toBe(0);
  });

  it('without attribution consent resolve() answers here: no request, no id, nothing stored', async () => {
    const { kyberware, calls } = client({ probabilisticSignals: true });
    kyberware.setConsent({ analytics: true, attribution: false });

    const result = await kyberware.resolve({ claimCode: 'K7M2PX', loginKey: 'hashed-user', force: true });

    // Not final: the visitor can still consent.
    expect(result).toEqual({ matched: false, matchType: 'none', confidence: 0, params: {}, expiresIn: 2592000 });
    expect(calls).toHaveLength(0);
    expect(kyberware.getInstallId()).toBeNull();
    expect(Object.keys(localStorage)).toEqual(['kyberware.consent']);
    expect(sessionStorage).toHaveLength(0);
  });

  it('asks the engine on the first resolve() after the consent', async () => {
    const { kyberware, calls } = client();
    await kyberware.resolve();
    expect(calls).toHaveLength(0);

    kyberware.setConsent({ attribution: true });
    await kyberware.resolve();

    expect(calls).toHaveLength(1);
    expect(calls[0]!.body!.consent).toMatchObject({ analytics: false, attribution: true });
  });

  it.each([
    ['withdrawn', false],
    ['withdrawn and given again', true],
  ])('keeps no answer for the deleted id when the consent was %s in the meantime', async (_, givenAgain) => {
    let answer: (response: Response) => void = () => undefined;
    const { kyberware, calls } = client({}, () => new Promise<Response>((resolve) => (answer = resolve)) as never);
    kyberware.setConsent({ attribution: true });
    const running = kyberware.resolve();
    await Promise.resolve();
    kyberware.setConsent({ attribution: false });
    if (givenAgain) kyberware.setConsent({ attribution: true });
    answer(jsonResponse(200, UNMATCHED));
    await running;

    expect(calls).toHaveLength(1);
    expect(sessionStorage).toHaveLength(0);
    expect(localStorage.getItem('kyberware.install_id')).toBeNull();
  });

  it.each([
    ['the consent tool of the site reports a refusal', { consent: { analytics: false, attribution: false } }],
    ['no decision is known yet', {}],
  ])('deletes the id and the answer of an earlier page at the start when %s', async (_, options) => {
    // This site passes the decision on each page and never calls setConsent(), so no decision is stored.
    const earlier = client({ consent: { attribution: true } });
    await earlier.kyberware.resolve();
    expect(Object.keys(localStorage)).toEqual(['kyberware.install_id']);
    expect(Object.keys(sessionStorage)).toEqual(['kyberware.resolve']);

    const { kyberware, calls } = client(options);

    expect(kyberware.getInstallId()).toBeNull();
    expect(localStorage).toHaveLength(0);
    expect(sessionStorage).toHaveLength(0);
    expect(calls).toHaveLength(0);
  });

  it('deletes an id at the start that a second tab stored again after the withdrawal', async () => {
    const first = client();
    first.kyberware.setConsent({ attribution: true });
    const second = client();
    await second.kyberware.resolve();
    first.kyberware.setConsent({ attribution: false });
    // The second tab still has the old decision in memory.
    await second.kyberware.resolve();
    expect(localStorage.getItem('kyberware.install_id')).not.toBeNull();

    client();

    expect(Object.keys(localStorage)).toEqual(['kyberware.consent']);
    expect(sessionStorage).toHaveLength(0);
  });

  it('with analytics consent alone, events carry an id that lives only in this page', async () => {
    const { kyberware, calls } = client({}, () => jsonResponse(202, { accepted: 1, rejected: 0 }));
    kyberware.setConsent({ analytics: true });
    kyberware.track({ type: 'session' });
    await kyberware.flush();

    expect(calls[0]!.body!.install_id).toMatch(UUID_V4);
    expect(localStorage.getItem('kyberware.install_id')).toBeNull();
  });

  it('with attribution consent true and the opt-in, coarse signals are sent and the id persists', async () => {
    const { kyberware, calls } = client({ probabilisticSignals: true });
    kyberware.setConsent({ attribution: true });

    await kyberware.resolve();

    const body = calls[0]!.body!;
    const signals = body.signals as Record<string, unknown>;
    expect(signals).toBeDefined();
    expect(Object.keys(signals).every((k) => ['language', 'screen', 'tz_offset'].includes(k))).toBe(true);
    expect('device_model' in signals).toBe(false);
    expect(localStorage.getItem('kyberware.install_id')).toBe(body.install_id);
    expect(kyberware.getInstallId()).toBe(body.install_id);
  });

  it('with attribution consent true but without the operator opt-in, no signals are sent', async () => {
    const { kyberware, calls } = client();
    kyberware.setConsent({ attribution: true });
    await kyberware.resolve();
    expect('signals' in calls[0]!.body!).toBe(false);
  });

  it('revoking attribution consent deletes the stored identifier and the cached result', async () => {
    const { kyberware } = client();
    kyberware.setConsent({ attribution: true });
    await kyberware.resolve();
    expect(localStorage.getItem('kyberware.install_id')).not.toBeNull();
    expect(sessionStorage.getItem('kyberware.resolve')).not.toBeNull();

    kyberware.setConsent({ attribution: false });

    expect(localStorage.getItem('kyberware.install_id')).toBeNull();
    expect(sessionStorage.getItem('kyberware.resolve')).toBeNull();
  });

  it('remembers a recorded decision across page loads and over the config default', () => {
    const first = client({ consent: { analytics: false } });
    first.kyberware.setConsent({ analytics: true, attribution: true });
    const second = client({ consent: { analytics: false, attribution: false } });
    expect(second.kyberware.getConsent()).toMatchObject({ analytics: true, attribution: true });
  });

  it('without analytics consent track() sends nothing, not even after flush', async () => {
    const { kyberware, calls } = client();
    kyberware.track({ type: 'session' });
    kyberware.track([{ type: 'custom', name: 'x' }]);
    expect(await kyberware.flush()).toBe(true);
    expect(calls).toHaveLength(0);
    expect(localStorage.getItem('kyberware.queue')).toBeNull();
  });

  it('with analytics consent track() reaches /v1/events in one batch', async () => {
    const { kyberware, calls } = client({}, () => jsonResponse(202, { accepted: 2, rejected: 0 }));
    kyberware.setConsent({ analytics: true });
    kyberware.track([{ type: 'link_open', url: 'https://link.example.sk/aB3xK9pQ' }, { type: 'session' }]);
    expect(await kyberware.flush()).toBe(true);
    expect(calls).toHaveLength(1);
    expect(calls[0]!.url).toBe('https://links.example.sk/v1/events');
    const body = calls[0]!.body!;
    expect(body).toMatchObject({ platform: 'android', app_version: '3.4.1' });
    expect(body.events).toHaveLength(2);
  });

  it('revoking analytics consent discards what is still queued', async () => {
    const { kyberware, calls } = client();
    kyberware.setConsent({ analytics: true });
    kyberware.track({ type: 'session' });
    expect(localStorage.getItem('kyberware.queue')).not.toBeNull();
    kyberware.setConsent({ analytics: false });
    expect(localStorage.getItem('kyberware.queue')).toBeNull();
    await kyberware.flush();
    expect(calls).toHaveLength(0);
  });

  it('reads dl_cid and utm_* from the URL only with attribution consent', async () => {
    history.replaceState({}, '', '/landing?dl_cid=aB3xK9pQ&utm_source=fb&session=secret');
    const denied = client();
    await denied.kyberware.resolve();
    expect(denied.calls).toHaveLength(0);

    sessionStorage.clear();
    const granted = client();
    granted.kyberware.setConsent({ attribution: true });
    await granted.kyberware.resolve();
    expect(granted.calls[0]!.body!.referrer).toBe('dl_cid%3DaB3xK9pQ%26utm_source%3Dfb');
    expect(granted.calls[0]!.rawBody).not.toContain('secret');
  });

  it('passes claim code and login key through under their wire names', async () => {
    const { kyberware, calls } = client();
    kyberware.setConsent({ attribution: true });
    await kyberware.resolve({ claimCode: 'K7M2PX', loginKey: 'hashed-user' });
    expect(calls[0]!.body).toMatchObject({ claim_code: 'K7M2PX', login_key: 'hashed-user', platform: 'android', app_version: '3.4.1' });
  });

  it('caches a final result per tab and re-requests only with force', async () => {
    const { kyberware, calls } = client();
    kyberware.setConsent({ attribution: true });
    const first = await kyberware.resolve();
    const second = await kyberware.resolve();
    expect(second).toEqual(first);
    expect(calls).toHaveLength(1);
    await kyberware.resolve({ force: true });
    expect(calls).toHaveLength(2);
  });

  it('surfaces a probabilistic match with its confidence, never as certain', async () => {
    const { kyberware } = client({}, () =>
      jsonResponse(200, { matched: true, match_type: 'probabilistic', confidence: 0.62, click_id: 'x', params: {}, expires_in: 3600 }),
    );
    kyberware.setConsent({ attribution: true });
    const result = await kyberware.resolve();
    expect(result.matchType).toBe('probabilistic');
    expect(result.confidence).toBe(0.62);
    expect(result.expiresIn).toBe(3600);
    expect(isDeterministic(result)).toBe(false);
  });

  it('refuses a malformed, non-https, credentialed, or missing-key endpoint at construction', () => {
    expect(() => createKyberware({ endpoint: 'links.example.sk', sdkKey: 'k' })).toThrow(/endpoint/);
    expect(() => createKyberware({ endpoint: 'http://links.example.sk', sdkKey: 'k' })).toThrow(/endpoint/);
    expect(() => createKyberware({ endpoint: 'https://user:pass@links.example.sk', sdkKey: 'k' })).toThrow(/endpoint/);
    expect(() => createKyberware({ endpoint: 'http://localhost:8081', sdkKey: 'k' })).not.toThrow();
    expect(() => createKyberware({ endpoint: 'http://127.0.0.1:8081', sdkKey: 'k' })).not.toThrow();
    expect(() => createKyberware({ endpoint: 'http://links.example.sk', sdkKey: 'k', allowInsecureHttp: true })).not.toThrow();
    expect(() => createKyberware({ endpoint: 'https://links.example.sk', sdkKey: '' })).toThrow(/sdkKey/);
  });
});
