import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { KyberwareError } from '../src/api';
import { createKyberware } from '../src/index';
import type { KyberwareClient, ResolveResult } from '../src/types';
import { WIRE, createFetchMock, jsonResponse } from './helpers';

/**
 * The consent rules of docs/sdk-consent.md. Each SDK has the same cases, with the same numbers. After them come the
 * cases that only a browser has.
 */
const MATCH = JSON.parse(WIRE.RESOLVE_RESPONSE) as Record<string, unknown>;
const FINAL_NO_MATCH = JSON.parse(WIRE.RESOLVE_RESPONSE_UNMATCHED) as Record<string, unknown>;
const NO_MATCH: ResolveResult = { matched: false, matchType: 'none', confidence: 0, params: {}, expiresIn: 2592000 };

describe('consent rules', () => {
  const clients: KyberwareClient[] = [];

  /** A page load. The server has a match and gives it to each request. */
  function start(
    options: Partial<Parameters<typeof createKyberware>[0]> = {},
    answer: Parameters<typeof createFetchMock>[0] = () => jsonResponse(200, MATCH),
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
  const storedId = (): string | null => localStorage.getItem('kyberware.install_id');

  /** A page with both consents that has an ID, a match and an event. */
  async function pageWithData() {
    const page = start();
    page.kyberware.setConsent({ analytics: true, attribution: true });
    await page.kyberware.resolve();
    page.kyberware.track({ type: 'session' });
    expect(Object.keys(localStorage)).toHaveLength(3);
    return page;
  }

  /** The browser refuses each write, but reads and deletes. */
  function fillTheStorage() {
    return vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('no space', 'QuotaExceededError');
    });
  }

  /** The browser shows the page again from its back/forward cache. */
  function showAgain(): void {
    window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }));
  }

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

  it('6: after the consent is given again, resolve() asks the server and stores the answer', async () => {
    // As the control plane does it: a click counts for the first installation that names it.
    let owner: unknown;
    const { kyberware, calls } = start({}, (call) => {
      owner ??= call.body?.install_id;
      return jsonResponse(200, call.body?.install_id === owner ? MATCH : FINAL_NO_MATCH);
    });
    kyberware.setConsent({ attribution: true });
    expect((await kyberware.resolve()).matched).toBe(true);
    kyberware.setConsent({ attribution: false });
    await kyberware.resolve();
    kyberware.setConsent({ attribution: true });

    const answer = await kyberware.resolve();

    expect(answer, 'an app gets its match again, but a page has a new installation ID').toMatchObject({ matched: false, expiresIn: 0 });
    expect(calls).toHaveLength(2);
    expect(sessionStorage).toHaveLength(1);
  });

  it.each([
    ['refused at first', [false]],
    ['agreed, refused', [true, false]],
  ])('6: the server is asked also when the consent comes only with the configuration (%s)', async (_, earlier) => {
    for (const attribution of earlier) {
      const page = start({ consent: { attribution } }, () => jsonResponse(200, FINAL_NO_MATCH));
      expect((await page.kyberware.resolve()).matched).toBe(false);
    }

    const { kyberware } = start({ consent: { attribution: true } });

    expect((await kyberware.resolve()).matched).toBe(true);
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
    expect(storedId()).not.toBeNull();

    kyberware.setConsent({ analytics: true });
    kyberware.track({ type: 'session' });
    kyberware.setConsent({ attribution: false });
    expect(waiting()).not.toBeNull();
  });

  // The cases below are about the browser only.

  it('a withdrawal deletes the data also when the client was destroyed before', async () => {
    const { kyberware } = await pageWithData();
    kyberware.destroy();

    kyberware.setConsent({ analytics: false, attribution: false });

    expect(Object.keys(localStorage)).toEqual(['kyberware.consent']);
    expect(sessionStorage).toHaveLength(0);
  });

  it('destroy() removes each listener', () => {
    const names = (spy: { mock: { calls: unknown[][] } }) => spy.mock.calls.map((call) => call[0]);
    const added = [vi.spyOn(window, 'addEventListener'), vi.spyOn(document, 'addEventListener')];
    const removed = [vi.spyOn(window, 'removeEventListener'), vi.spyOn(document, 'removeEventListener')];

    start().kyberware.destroy();

    expect(added.flatMap(names)).toContain('pageshow');
    expect(removed.flatMap(names).sort()).toEqual(added.flatMap(names).sort());
  });

  it.each([
    ['at the withdrawal', false],
    ['at the page load already', true],
  ])('a withdrawal is not forgotten at the next page load when the storage is full %s', async (_, isNewPage) => {
    let { kyberware } = await pageWithData();
    const full = fillTheStorage();
    if (isNewPage) {
      kyberware.destroy();
      ({ kyberware } = start());
      expect(kyberware.getConsent()).toMatchObject({ analytics: true, attribution: true });
    }

    kyberware.setConsent({ analytics: false, attribution: false });

    full.mockRestore();
    expect(localStorage, 'the old decision is gone too').toHaveLength(0);
    expect(sessionStorage).toHaveLength(0);
    expect(start().kyberware.getConsent()).toMatchObject({ analytics: false, attribution: false });
  });

  it('a refusal deletes the data of a different tab, also when this tab did not know the consent', async () => {
    const thisTab = start();
    await pageWithData();

    thisTab.kyberware.setConsent({ analytics: false, attribution: false });

    expect(Object.keys(localStorage)).toEqual(['kyberware.consent']);
  });

  it('a page from the back/forward cache uses the decision that a different page stored', async () => {
    const { kyberware, calls } = await pageWithData();
    const before = calls.length;
    start().kyberware.setConsent({ analytics: false, attribution: false });

    showAgain();

    expect(kyberware.getConsent()).toMatchObject({ analytics: false, attribution: false });
    kyberware.track({ type: 'session' });
    expect(await kyberware.resolve({ force: true })).toEqual(NO_MATCH);
    await kyberware.flush();
    expect(calls).toHaveLength(before);
    expect(Object.keys(localStorage)).toEqual(['kyberware.consent']);
  });

  it('a page from the back/forward cache uses the stored decision also when it could not store its own one', () => {
    const { kyberware } = start();
    const full = fillTheStorage();
    kyberware.setConsent({ analytics: true, attribution: true });
    full.mockRestore();
    expect(localStorage).toHaveLength(0);
    start().kyberware.setConsent({ analytics: false, attribution: false });

    showAgain();

    expect(kyberware.getConsent()).toMatchObject({ analytics: false, attribution: false });
  });

  it('data that a different page deleted does not come back with a page from the back/forward cache', async () => {
    const { kyberware } = await pageWithData();
    const id = storedId();
    const other = start().kyberware;
    other.setConsent({ analytics: false, attribution: false });
    other.setConsent({ analytics: true, attribution: true });

    showAgain();

    expect(kyberware.getInstallId()).toBeNull();
    await kyberware.resolve();
    expect(storedId()).not.toBeNull();
    expect(storedId()).not.toBe(id);
    kyberware.track({ type: 'custom', name: 'later' });
    expect(waiting()).toContain('later');
    expect(waiting()).not.toContain('session');
  });

  it('a page from the back/forward cache keeps its events when nobody made a decision in the meantime', async () => {
    const { kyberware } = await pageWithData();
    const id = kyberware.getInstallId();

    showAgain();

    expect(kyberware.getInstallId()).toBe(id);
    expect(waiting()).toContain('session');
  });

  it('with the analytics consent alone, one page has one temporary ID, and the attribution consent makes it the lasting one', async () => {
    const { kyberware, calls } = start({}, () => jsonResponse(202, { accepted: 1, rejected: 0 }));
    for (let i = 0; i < 2; i++) {
      // Some consent tools give the same decision more than one time.
      kyberware.setConsent({ analytics: true, attribution: false });
      kyberware.track({ type: 'session' });
      await kyberware.flush();
    }
    const id = kyberware.getInstallId();
    expect(calls.map((call) => call.body?.install_id)).toEqual([id, id]);
    expect(storedId()).toBeNull();

    kyberware.setConsent({ attribution: true });

    expect(storedId()).toBe(id);
  });

  it('the withdrawal of the analytics consent ends the temporary ID', async () => {
    const { kyberware, calls } = start({}, () => jsonResponse(202, { accepted: 1, rejected: 0 }));
    for (let i = 0; i < 2; i++) {
      kyberware.setConsent({ analytics: true });
      kyberware.track({ type: 'session' });
      await kyberware.flush();
      kyberware.setConsent({ analytics: false });
      expect(kyberware.getInstallId()).toBeNull();
    }

    expect(new Set(calls.map((call) => call.body?.install_id)).size).toBe(2);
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
