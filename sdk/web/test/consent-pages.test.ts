import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { KyberwareError } from '../src/api';
import { createKyberware } from '../src/index';
import type { KyberwareClient, KyberwareConfig } from '../src/types';
import { WIRE, createFetchMock, jsonResponse } from './helpers';

/** One decision and several pages: open tabs, the back/forward cache, and a storage that does not keep its data. */
const MATCH = JSON.parse(WIRE.RESOLVE_RESPONSE) as Record<string, unknown>;
const BOTH = { analytics: true, attribution: true };
const NONE = { analytics: false, attribution: false };

describe('consent on several pages', () => {
  const clients: KyberwareClient[] = [];

  /** A page load, or a different tab. In a test, all of them have the same storage. */
  function start(
    answer: () => Response | Promise<Response> = () => jsonResponse(200, MATCH),
    options: Partial<KyberwareConfig> = {},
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

  /** The server answers when the test wants it. */
  function startWaiting(options?: Partial<KyberwareConfig>) {
    const requests: { answer: (response: Response) => void; fail: () => void }[] = [];
    const page = start(
      () =>
        new Promise<Response>((resolve, reject) =>
          requests.push({ answer: resolve, fail: () => reject(new KyberwareError('network', 'offline', { retriable: true })) }),
        ),
      options,
    );
    return { ...page, requests };
  }

  /** The browser shows the page again from its back/forward cache. By the HTML standard, `visibilitychange` comes first. */
  function showAgain(): void {
    document.dispatchEvent(new Event('visibilitychange', { bubbles: true }));
    window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }));
  }

  const waiting = (): string => localStorage.getItem('kyberware.queue') ?? '';
  const settle = () => new Promise((resolve) => setTimeout(resolve));
  const accepted = () => jsonResponse(202, { accepted: 1, rejected: 0 });
  const ids = (calls: readonly { body: Record<string, unknown> | undefined }[]) =>
    new Set(calls.map((call) => call.body?.install_id)).size;

  beforeEach(() => {
    localStorage.clear();
    sessionStorage.clear();
    // A decision must not be found by its time: here, all of them have the same one.
    vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-26T10:00:00Z') });
  });

  afterEach(() => {
    for (const c of clients.splice(0)) c.destroy();
    vi.useRealTimers();
  });

  describe('a match is lost only after a withdrawal', () => {
    it.each([
      ['the site clears the storage', () => localStorage.clear()],
      ['a different tab stores its own ID', () => localStorage.setItem('kyberware.install_id', WIRE.INSTALL_ID)],
      ['a different tab repeats the decision', () => start().kyberware.setConsent(BOTH)],
      ['the visitor withdraws only the analytics consent in a different tab', () => start().kyberware.setConsent({ analytics: false })],
    ])('%s while resolve() runs', async (_, change) => {
      const { kyberware, requests } = startWaiting();
      kyberware.setConsent(BOTH);
      const running = kyberware.resolve();
      await settle();

      change();
      requests[0]!.answer(jsonResponse(200, MATCH));

      expect((await running).matched).toBe(true);
    });

    it.each([
      ['refuses each write', () => { throw new DOMException('no space', 'QuotaExceededError'); }],
      ['ignores each write', () => undefined],
    ])('the storage %s', async (_, setItem) => {
      vi.spyOn(Storage.prototype, 'setItem').mockImplementation(setItem);
      const { kyberware, calls } = start();
      kyberware.setConsent(BOTH);

      expect((await kyberware.resolve()).matched).toBe(true);
      expect((await kyberware.resolve()).matched).toBe(true);
      expect(calls, 'the page keeps the answer').toHaveLength(1);

      kyberware.track({ type: 'session' });
      await kyberware.flush();
      expect(calls).toHaveLength(2);
      expect(ids(calls)).toBe(1);
      const id = kyberware.getInstallId();
      kyberware.setConsent({ attribution: false });
      expect(kyberware.getInstallId()).toBeNull();
      kyberware.setConsent({ attribution: true });
      await kyberware.resolve();
      expect(kyberware.getInstallId()).not.toBe(id);
    });
  });

  it('works for one page when the browser refuses each access to its storage', async () => {
    for (const name of ['localStorage', 'sessionStorage'] as const) {
      vi.spyOn(globalThis, name, 'get').mockImplementation(() => { throw new DOMException('denied', 'SecurityError'); });
    }
    const { kyberware, calls } = start();
    kyberware.setConsent(BOTH);

    expect((await kyberware.resolve()).matched).toBe(true);
    expect((await kyberware.resolve()).matched).toBe(true);

    expect(calls).toHaveLength(1);
    expect(kyberware.getInstallId()).toBe(calls[0]!.body?.install_id);
  });

  describe('a tab that is already open', () => {
    /** A tab with a match and a waiting event. The visitor then makes these decisions in a different tab. */
    async function tabThatMissed(...decisions: (typeof BOTH)[]) {
      const page = start();
      page.kyberware.setConsent(BOTH);
      await page.kyberware.resolve();
      page.kyberware.track({ type: 'session' });
      // Each tab has a sessionStorage of its own, so a different tab cannot delete this entry.
      const answer = sessionStorage.getItem('kyberware.resolve')!;
      const other = start().kyberware;
      for (const decision of decisions) other.setConsent(decision);
      sessionStorage.setItem('kyberware.resolve', answer);
      return page;
    }

    it.each<[string, (kyberware: KyberwareClient) => unknown, unknown]>([
      ['resolve()', (kyberware) => kyberware.resolve({ force: true }), { matched: false }],
      ['recordLoginHint()', (kyberware) => kyberware.recordLoginHint({ loginKey: 'x', clickId: 'aB3xK9pQ' }), { accepted: false }],
      ['track()', (kyberware) => { kyberware.track({ type: 'session' }); return NONE; }, NONE],
      ['flush()', async (kyberware) => ({ isEmpty: await kyberware.flush() }), { isEmpty: true }],
      ['getConsent()', (kyberware) => kyberware.getConsent(), NONE],
      ['getInstallId()', (kyberware) => ({ id: kyberware.getInstallId() }), { id: null }],
    ])('uses the refusal in a different tab when it calls %s, and deletes its own data', async (_, call, result) => {
      const { kyberware, calls } = await tabThatMissed(NONE);

      expect(await call(kyberware)).toMatchObject(result as object);

      expect(calls, 'the one from before the refusal').toHaveLength(1);
      expect(Object.keys(localStorage)).toEqual(['kyberware.consent']);
      expect(sessionStorage).toHaveLength(0);
    });

    it('deletes its own copy of the answer also when the visitor agreed again in the meantime', async () => {
      const { kyberware } = await tabThatMissed(NONE, BOTH);

      expect(kyberware.getConsent()).toMatchObject(BOTH);

      expect(sessionStorage).toHaveLength(0);
    });

    it.each([
      ['withdraws the consent', () => start().kyberware.setConsent(NONE)],
      ['withdraws the consent and agrees again', () => {
        const other = start().kyberware;
        other.setConsent(NONE);
        other.setConsent(BOTH);
      }],
      // The SDKs of 1.0.0-a1 to 1.0.0-a3 store the decision without the counters.
      ['withdraws the consent (older SDK)', () => localStorage.setItem('kyberware.consent', JSON.stringify(NONE))],
    ])('gives no match when the visitor %s in a different tab while resolve() runs', async (_, decide) => {
      const { kyberware, requests } = startWaiting({ consent: BOTH });
      const running = kyberware.resolve();
      await settle();

      decide();
      requests[0]!.answer(jsonResponse(200, MATCH));

      expect((await running).matched).toBe(false);
      expect(sessionStorage).toHaveLength(0);
      expect(kyberware.getInstallId()).toBeNull();
      expect(Object.keys(localStorage)).toEqual(['kyberware.consent']);
    });

    it('ends its temporary ID after a refusal that an older SDK stored', async () => {
      const { kyberware } = start(accepted, { consent: { analytics: true } });
      kyberware.track({ type: 'session' });
      await kyberware.flush();
      expect(kyberware.getInstallId()).not.toBeNull();

      localStorage.setItem('kyberware.consent', JSON.stringify(NONE));

      expect(kyberware.getInstallId()).toBeNull();
    });

    it('sends no further batch after a withdrawal in a different tab', async () => {
      const { kyberware, requests } = startWaiting();
      kyberware.setConsent({ analytics: true });
      kyberware.track(Array.from({ length: 150 }, () => ({ type: 'session' as const })));
      const running = kyberware.flush();
      await settle();

      start().kyberware.setConsent({ analytics: false });
      requests[0]!.answer(accepted());

      await running;
      expect(requests).toHaveLength(1);
      expect(waiting()).toBe('');
    });

    it.each([
      ['withdraws the consent', [false]],
      ['withdraws the consent and agrees again', [false, true]],
    ])('does not store a failed batch again when the visitor %s in a different tab', async (_, decisions) => {
      const { kyberware, requests } = startWaiting();
      kyberware.setConsent({ analytics: true });
      kyberware.track({ type: 'session' });
      window.dispatchEvent(new Event('pagehide'));

      const other = start().kyberware;
      for (const analytics of decisions) other.setConsent({ analytics });
      requests[0]!.fail();
      await settle();

      expect(waiting()).toBe('');
    });

    it('leaves the waiting events of a different tab to that tab', async () => {
      const { kyberware, calls } = start(accepted);
      kyberware.setConsent({ analytics: true });
      kyberware.track({ type: 'custom', name: 'before-the-withdrawal' });
      const other = start(accepted);
      other.kyberware.setConsent({ analytics: false });
      other.kyberware.setConsent({ analytics: true });
      other.kyberware.track({ type: 'custom', name: 'later' });

      await kyberware.flush();
      expect(waiting()).toContain('later');
      await other.kyberware.flush();

      expect(calls).toHaveLength(0);
      expect(other.calls).toHaveLength(1);
      expect(other.calls[0]!.rawBody).toContain('later');
    });

    it('keeps the withdrawal of one consent when the other one is withdrawn in a different tab', () => {
      const first = start().kyberware;
      first.setConsent(BOTH);
      start().kyberware.setConsent({ attribution: false });

      expect(first.setConsent({ analytics: false })).toMatchObject(NONE);

      expect(start().kyberware.getConsent()).toMatchObject(NONE);
    });

    it('keeps the consent and the data that the visitor permitted in a different tab', async () => {
      const first = start().kyberware;
      const second = start().kyberware;
      second.setConsent(BOTH);
      await second.resolve();

      first.setConsent({ analytics: true });

      expect(first.getConsent()).toMatchObject(BOTH);
      expect(localStorage.getItem('kyberware.install_id')).not.toBeNull();
    });

    it('keeps its decision and its ID when the site clears the storage', async () => {
      const { kyberware, calls } = start();
      kyberware.setConsent(BOTH);
      await kyberware.resolve();
      const id = kyberware.getInstallId();

      localStorage.clear();
      // The browser sends this event also after each page load.
      window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: false }));

      expect(kyberware.getConsent()).toMatchObject(BOTH);
      expect(kyberware.getInstallId()).toBe(id);
      // With a new ID, the engine would not give the match again.
      expect((await kyberware.resolve()).matched).toBe(true);
      expect(calls).toHaveLength(1);
      kyberware.track({ type: 'session' });
      expect(waiting()).toContain('session');
      expect(localStorage.getItem('kyberware.install_id')).toBe(id);
    });

    it('does not go on with an ID that the visitor deleted in a different tab', async () => {
      const { kyberware } = await tabThatMissed(NONE, BOTH);

      expect(kyberware.getInstallId()).toBeNull();
    });
  });

  describe('a page from the back/forward cache', () => {
    it('sends nothing with the old consent, also when it uses the SDK before pageshow', async () => {
      // A page can add its listener before the SDK starts.
      const onVisible = () => void clients[0]?.resolve();
      document.addEventListener('visibilitychange', onVisible);
      const { kyberware, calls } = start();
      kyberware.setConsent(BOTH);
      await kyberware.resolve();
      start().kyberware.setConsent(NONE);

      showAgain();
      await settle();

      document.removeEventListener('visibilitychange', onVisible);
      expect(calls).toHaveLength(1);
      expect(localStorage.getItem('kyberware.install_id')).toBeNull();
    });

    it.each([
      ['the SDK', undefined],
      ['the site', '2026-12-26T00:00:00Z'],
    ])('finds a withdrawal and a new consent also when %s gives each decision the same time', (_, ts) => {
      const { kyberware } = start();
      kyberware.setConsent({ ...BOTH, ts });
      kyberware.track({ type: 'custom', name: 'before-the-withdrawal' });
      const other = start().kyberware;
      other.setConsent({ ...NONE, ts });
      other.setConsent({ ...BOTH, ts });

      showAgain();

      kyberware.track({ type: 'custom', name: 'later' });
      expect(waiting()).toContain('later');
      expect(waiting()).not.toContain('before-the-withdrawal');
    });

    it.each([
      ['repeats the same decision', { analytics: true }],
      ['has a new decision about the attribution consent', { attribution: true }],
    ])('keeps a failed batch when a different page %s', async (_, decision) => {
      const { kyberware, calls, requests } = startWaiting();
      kyberware.setConsent({ analytics: true });
      kyberware.track({ type: 'conversion', name: 'purchase' });
      window.dispatchEvent(new Event('pagehide'));
      const id = kyberware.getInstallId();
      vi.setSystemTime(Date.now() + 1000);
      start().kyberware.setConsent(decision);

      showAgain();
      requests[0]!.fail();
      await settle();

      expect(waiting()).toContain('purchase');
      expect(calls[0]!.body?.install_id).toBe(id);
      expect(kyberware.getInstallId(), 'a page has one ID').toBe(id);
    });

    it('drops a failed batch and its temporary ID after a withdrawal on a different page', async () => {
      const { kyberware, requests } = startWaiting();
      kyberware.setConsent({ analytics: true });
      kyberware.track({ type: 'session' });
      window.dispatchEvent(new Event('pagehide'));
      expect(kyberware.getInstallId()).not.toBeNull();
      const other = start().kyberware;
      other.setConsent({ analytics: false });
      other.setConsent({ analytics: true });

      showAgain();
      requests[0]!.fail();
      await settle();

      expect(waiting()).toBe('');
      expect(kyberware.getInstallId()).toBeNull();
    });

    it('does not send an event again that a different page sent', async () => {
      const { kyberware, calls } = start(() => jsonResponse(503));
      kyberware.setConsent({ analytics: true });
      kyberware.track({ type: 'conversion', name: 'purchase' });
      await kyberware.flush();
      const next = start(accepted);
      await next.kyberware.flush();
      expect(next.calls).toHaveLength(1);

      showAgain();
      vi.setSystemTime(Date.now() + 60_000);
      await kyberware.flush();

      expect(calls).toHaveLength(1);
    });

    it('does not send the events of a running request again', async () => {
      const { kyberware, requests } = startWaiting();
      kyberware.setConsent({ analytics: true });
      kyberware.track({ type: 'session' });
      const running = kyberware.flush();
      await settle();

      showAgain();
      requests[0]!.answer(accepted());

      expect(await running).toBe(true);
      expect(requests).toHaveLength(1);
      expect(waiting()).toBe('');
    });

    it('sends the events that a different page left in the storage', async () => {
      const { kyberware, calls } = start(accepted, { flushIntervalMs: 0 });
      kyberware.setConsent({ analytics: true });
      const next = start(accepted).kyberware;
      next.track({ type: 'conversion', name: 'purchase' });
      next.destroy();

      showAgain();
      await settle();

      expect(calls.map((call) => call.rawBody).join()).toContain('purchase');
    });

    it('without the consent, it leaves the events of a newer page alone', async () => {
      // This site gives the decision only in the configuration. The visitor agreed on the second page.
      const { kyberware } = start(undefined, { consent: NONE });
      start(undefined, { consent: BOTH }).kyberware.track({ type: 'session' });

      showAgain();
      await kyberware.flush();

      expect(waiting()).toContain('session');
    });

    it('does not bring back an ID that a page without the consent deleted', async () => {
      // This site gives the decision only in the configuration, so the SDK of this page does not know the refusal.
      const { kyberware } = start(undefined, { consent: BOTH });
      await kyberware.resolve();
      expect(kyberware.getInstallId()).not.toBeNull();
      start(undefined, { consent: NONE });

      showAgain();

      expect(kyberware.getInstallId()).toBeNull();
    });

    it('uses its configuration when no decision is stored anymore, as a new page does', () => {
      const { kyberware } = start(undefined, { consent: NONE });
      kyberware.setConsent(BOTH);
      // A withdrawal on a different page that the browser could not store.
      localStorage.clear();

      showAgain();

      expect(kyberware.getConsent()).toMatchObject(NONE);
    });
  });

  it('a withdrawal is stored also in a full storage, because the deletion makes room for it', () => {
    const map = new Map<string, string>();
    const used = () => [...map].reduce((sum, [key, value]) => sum + key.length + value.length, 0);
    let quota = Infinity;
    vi.stubGlobal('localStorage', {
      getItem: (key: string) => map.get(key) ?? null,
      removeItem: (key: string) => void map.delete(key),
      setItem: (key: string, value: string) => {
        const old = map.has(key) ? key.length + map.get(key)!.length : 0;
        if (used() - old + key.length + value.length > quota) throw new DOMException('no space', 'QuotaExceededError');
        map.set(key, value);
      },
    });
    const { kyberware } = start();
    kyberware.setConsent(BOTH);
    kyberware.track({ type: 'session' });
    quota = used();

    kyberware.setConsent(NONE);

    // The next page has the old decision in its configuration. The stored one wins.
    expect(start(undefined, { consent: BOTH }).kyberware.getConsent()).toMatchObject(NONE);
    expect([...map.keys()]).toEqual(['kyberware.consent']);
  });

  it('a temporary ID that became the installation ID is gone after the withdrawal, and the ID of a different tab stays', async () => {
    const { kyberware, calls } = start(accepted);
    const send = async () => {
      kyberware.track({ type: 'session' });
      await kyberware.flush();
    };
    kyberware.setConsent({ analytics: true });
    await send();
    kyberware.setConsent({ attribution: true });
    kyberware.setConsent({ attribution: false });
    await send();
    expect(ids(calls)).toBe(2);

    localStorage.setItem('kyberware.install_id', WIRE.INSTALL_ID);
    kyberware.setConsent({ attribution: true });

    expect(kyberware.getInstallId()).toBe(WIRE.INSTALL_ID);
  });
});
