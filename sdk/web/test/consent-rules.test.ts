import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { KyberwareError } from '../src/api';
import { createKyberware } from '../src/index';
import type { KyberwareClient, ResolveResult } from '../src/types';
import { WIRE, createFetchMock, jsonResponse } from './helpers';

/**
 * The consent rules of docs/sdk-consent.md. Each SDK has the same cases, with the same numbers.
 */
const MATCH = JSON.parse(WIRE.RESOLVE_RESPONSE) as Record<string, unknown>;
const NO_MATCH: ResolveResult = { matched: false, matchType: 'none', confidence: 0, params: {}, expiresIn: 2592000 };

describe('consent rules', () => {
  const clients: KyberwareClient[] = [];

  /** A page load. The server has a match and gives it to each request. */
  function start(
    options: Partial<Parameters<typeof createKyberware>[0]> = {},
    answer: () => Response | Promise<Response> = () => jsonResponse(200, MATCH),
  ) {
    const mock = createFetchMock(answer);
    const kyberware = createKyberware({
      endpoint: 'https://links.example.sk',
      sdkKey: 'kybsdk_test',
      fetchImpl: mock.fetch,
      logLevel: 'silent',
      ...options,
    });
    clients.push(kyberware);
    return { kyberware, calls: mock.calls };
  }

  const waiting = (): string | null => localStorage.getItem('kyberware.queue');

  beforeEach(() => {
    localStorage.clear();
    sessionStorage.clear();
    history.replaceState({}, '', '/?dl_cid=aB3xK9pQ');
  });

  afterEach(() => {
    for (const c of clients.splice(0)) c.destroy();
  });

  it('1: without the attribution consent, resolve() gives no match and stores none', async () => {
    const { kyberware } = start();

    expect(await kyberware.resolve()).toEqual(NO_MATCH);

    expect(sessionStorage).toHaveLength(0);
  });

  it('2: without the attribution consent, no evidence leaves the device', async () => {
    const { kyberware, calls } = start({ probabilisticSignals: true });

    await kyberware.resolve({ claimCode: 'ACDEFG', loginKey: 'hashed', referrer: 'dl_cid%3Dx' });
    await kyberware.recordLoginHint({ loginKey: 'hashed' });

    expect(calls).toHaveLength(0);
  });

  it('3: the withdrawal deletes the match and the installation ID before it returns', async () => {
    const { kyberware } = start();
    kyberware.setConsent({ attribution: true });
    expect((await kyberware.resolve()).matched).toBe(true);

    kyberware.setConsent({ attribution: false });

    expect(kyberware.getInstallId()).toBeNull();
    expect(Object.keys(localStorage)).toEqual(['kyberware.consent']);
    expect(sessionStorage).toHaveLength(0);
    expect(await kyberware.resolve()).toEqual(NO_MATCH);
  });

  it.each([
    ['withdrawn', false],
    ['withdrawn and given again', true],
  ])('4: an answer is neither stored nor given out when the consent was %s in the meantime', async (_, givenAgain) => {
    let answer: (response: Response) => void = () => undefined;
    const { kyberware } = start({}, () => new Promise<Response>((resolve) => (answer = resolve)));
    kyberware.setConsent({ attribution: true });
    const running = kyberware.resolve();
    await Promise.resolve();

    kyberware.setConsent({ attribution: false });
    if (givenAgain) kyberware.setConsent({ attribution: true });
    answer(jsonResponse(200, MATCH));

    expect(await running).toEqual(NO_MATCH);
    expect(sessionStorage).toHaveLength(0);
    expect(localStorage.getItem('kyberware.install_id')).toBeNull();
  });

  it('5: a start without the consent deletes what an earlier start stored', async () => {
    // This site passes the decision with the configuration and never calls setConsent().
    const { kyberware } = start({ consent: { analytics: true, attribution: true } });
    await kyberware.resolve();
    kyberware.track({ type: 'session' });
    expect(Object.keys(localStorage).sort()).toEqual(['kyberware.install_id', 'kyberware.queue']);
    expect(sessionStorage).toHaveLength(1);

    start({ consent: { analytics: false, attribution: false } });

    expect(localStorage).toHaveLength(0);
    expect(sessionStorage).toHaveLength(0);
  });

  it('6: after the consent is given again, resolve() asks the server and stores the match', async () => {
    const { kyberware, calls } = start();
    kyberware.setConsent({ attribution: true });
    await kyberware.resolve();
    kyberware.setConsent({ attribution: false });
    await kyberware.resolve();
    kyberware.setConsent({ attribution: true });

    expect((await kyberware.resolve()).matched).toBe(true);

    expect(calls).toHaveLength(2);
    expect(sessionStorage).toHaveLength(1);
  });

  it('7: without the analytics consent no event is kept, and the withdrawal deletes the events that wait', () => {
    const { kyberware } = start();
    kyberware.track({ type: 'session' });
    kyberware.setConsent({ analytics: true });
    expect(waiting()).toBeNull();
    kyberware.track([{ type: 'session' }, { type: 'conversion', name: 'purchase' }]);
    expect(waiting()).not.toBeNull();

    kyberware.setConsent({ analytics: false });

    expect(waiting()).toBeNull();
  });

  it('8: the withdrawal of one consent keeps the data of the other', async () => {
    const { kyberware } = start();
    kyberware.setConsent({ analytics: true, attribution: true });
    await kyberware.resolve();
    kyberware.track({ type: 'session' });

    kyberware.setConsent({ analytics: false });
    expect(sessionStorage.getItem('kyberware.resolve')).not.toBeNull();

    kyberware.setConsent({ analytics: true });
    kyberware.track({ type: 'session' });
    kyberware.setConsent({ attribution: false });
    expect(waiting()).not.toBeNull();
  });

  // The cases below are about the browser only.

  it('a withdrawal deletes the data also when the client was destroyed before', async () => {
    const { kyberware } = start();
    kyberware.setConsent({ analytics: true, attribution: true });
    await kyberware.resolve();
    kyberware.track({ type: 'session' });
    kyberware.destroy();

    kyberware.setConsent({ analytics: false, attribution: false });

    expect(Object.keys(localStorage)).toEqual(['kyberware.consent']);
    expect(sessionStorage).toHaveLength(0);
  });

  it('a withdrawal is not forgotten at the next page load when the storage is full', async () => {
    const { kyberware } = start();
    kyberware.setConsent({ analytics: true, attribution: true });
    await kyberware.resolve();
    kyberware.track({ type: 'session' });
    const full = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('no space', 'QuotaExceededError');
    });

    kyberware.setConsent({ analytics: false, attribution: false });

    full.mockRestore();
    expect(localStorage, 'the old decision is gone too').toHaveLength(0);
    expect(sessionStorage).toHaveLength(0);
    expect(start().kyberware.getConsent()).toMatchObject({ analytics: false, attribution: false });
  });

  it('a batch of a hidden page does not come back when the consent was withdrawn and given again', async () => {
    let fail: (error: Error) => void = () => undefined;
    const { kyberware, calls } = start({}, () => new Promise<Response>((_, reject) => (fail = reject)));
    kyberware.setConsent({ analytics: true });
    kyberware.track({ type: 'session' });
    window.dispatchEvent(new Event('pagehide'));
    expect(calls).toHaveLength(1);

    kyberware.setConsent({ analytics: false });
    kyberware.setConsent({ analytics: true });
    fail(new KyberwareError('network', 'offline', { retriable: true }));
    await new Promise((resolve) => setTimeout(resolve));

    expect(waiting()).toBeNull();
  });
});
