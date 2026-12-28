import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { createKyberware } from '../src/index';
import type { KyberwareClient, KyberwareConfig, ResolveOptions } from '../src/types';
import { WIRE, createFetchMock, jsonResponse } from './helpers';

const MATCH = JSON.parse(WIRE.RESOLVE_RESPONSE) as Record<string, unknown>;
const NO_MATCH = JSON.parse(WIRE.RESOLVE_RESPONSE_UNMATCHED) as Record<string, unknown>;

/** The click with the match. Each other click has none, for example because a different installation has it. */
const CLICK = 'aB3xK9pQ';

describe('resolve() on the later pages of a tab', () => {
  const clients: KyberwareClient[] = [];
  let isOffline = false;
  /** The control plane made the match, and the installation gets it also without the click. */
  let hasMatch = false;
  const server = createFetchMock((call) => {
    if (isOffline) throw new TypeError('Failed to fetch');
    return jsonResponse(200, hasMatch || String(call.body?.referrer).includes(CLICK) ? MATCH : NO_MATCH);
  });

  /** The visitor opens a page of the site in the tab. */
  function open(address: string, options: Partial<KyberwareConfig> = {}): KyberwareClient {
    history.replaceState({}, '', address);
    const kyberware = createKyberware({
      endpoint: 'https://links.example.sk',
      sdkKey: 'kybsdk_test',
      fetchImpl: server.fetch,
      logLevel: 'silent',
      consent: { attribution: true },
      ...options,
    });
    clients.push(kyberware);
    return kyberware;
  }

  const isMatched = async (address: string, options?: Partial<KyberwareConfig>, call?: ResolveOptions) =>
    (await open(address, options).resolve(call)).matched;

  beforeEach(() => {
    localStorage.clear();
    sessionStorage.clear();
    server.calls.length = 0;
    isOffline = false;
    hasMatch = false;
  });

  afterEach(() => {
    for (const c of clients.splice(0)) c.destroy();
  });

  it('asks for the click of a short link that the visitor opens after an answer without a match', async () => {
    expect(await isMatched('/')).toBe(false);

    expect(await isMatched(`/promo?dl_cid=${CLICK}&utm_source=fb`)).toBe(true);

    expect(server.calls.map((call) => call.body?.referrer)).toEqual([undefined, `dl_cid%3D${CLICK}%26utm_source%3Dfb`]);
    expect(server.calls[1]!.body?.install_id).toBe(server.calls[0]!.body?.install_id);
  });

  it('asks one time for each click, also when the visitor loads its page again or goes back to it', async () => {
    for (const click of ['first', 'first', 'second', 'second', 'first']) {
      expect(await isMatched(`/?dl_cid=${click}`)).toBe(false);
    }
    expect(await isMatched('/')).toBe(false);
    expect(server.calls.map((call) => call.body?.referrer)).toEqual(['dl_cid%3Dfirst', 'dl_cid%3Dsecond']);

    // A page without a click asks for a different reason.
    await isMatched('/', {}, { force: true });
    expect(await isMatched('/?dl_cid=second')).toBe(false);
    expect(server.calls).toHaveLength(3);
  });

  it('asks in the same page too, when its address gets a click', async () => {
    const kyberware = open('/');
    await kyberware.resolve();

    history.replaceState({}, '', `/?dl_cid=${CLICK}`);

    expect((await kyberware.resolve()).matched).toBe(true);
  });

  it('does not ask when the stored answer has a deterministic match', async () => {
    await isMatched(`/?dl_cid=${CLICK}`);

    expect(await isMatched('/?dl_cid=second')).toBe(true);

    expect(server.calls).toHaveLength(1);
  });

  it('does not ask with readUrlParams: false', async () => {
    await isMatched('/', { readUrlParams: false });

    expect(await isMatched(`/?dl_cid=${CLICK}`, { readUrlParams: false })).toBe(false);

    expect(server.calls).toHaveLength(1);
  });

  it('does not ask without the attribution consent, and a withdrawal deletes the click with the answer', async () => {
    const kyberware = open('/?dl_cid=first');
    await kyberware.resolve();
    expect(sessionStorage.getItem('kyberware.resolve')).toContain('first');

    kyberware.setConsent({ attribution: false });

    expect(sessionStorage).toHaveLength(0);
    expect(JSON.stringify(localStorage)).not.toContain('first');
    expect(await isMatched(`/?dl_cid=${CLICK}`)).toBe(false);
    expect(server.calls).toHaveLength(1);
  });

  it('asks for the click in the address when the request before had a different referrer', async () => {
    await isMatched(`/?dl_cid=${CLICK}`, {}, { referrer: 'dl_cid%3Dsecond' });

    expect(await isMatched(`/?dl_cid=${CLICK}`)).toBe(true);
  });

  it('asks again after an error', async () => {
    await isMatched('/');
    isOffline = true;
    await expect(isMatched(`/?dl_cid=${CLICK}`)).rejects.toMatchObject({ code: 'network' });
    isOffline = false;

    expect(await isMatched(`/?dl_cid=${CLICK}`)).toBe(true);
  });

  it('gets the match on a page without the click too, when the answer for the click was lost', async () => {
    await isMatched('/');
    isOffline = true;
    await expect(isMatched(`/?dl_cid=${CLICK}`)).rejects.toMatchObject({ code: 'network' });
    isOffline = false;
    hasMatch = true;

    expect(await isMatched('/cart')).toBe(true);
  });

  it('gets the match on the next page when the visitor leaves the page of the click before the answer', async () => {
    await isMatched('/');
    void open(`/?dl_cid=${CLICK}`, { fetchImpl: () => new Promise(() => undefined) }).resolve();
    hasMatch = true;

    expect(await isMatched('/cart')).toBe(true);
  });

  it('keeps the stored answer when a request with a claim code fails', async () => {
    await isMatched('/');
    isOffline = true;
    await expect(isMatched('/', {}, { claimCode: 'K7M2PX' })).rejects.toMatchObject({ code: 'network' });

    expect(await isMatched('/')).toBe(false);
  });

  it('keeps a stored match when a forced request fails', async () => {
    await isMatched(`/?dl_cid=${CLICK}`);
    isOffline = true;
    await expect(isMatched('/?dl_cid=second', {}, { force: true })).rejects.toMatchObject({ code: 'network' });

    expect(await isMatched('/')).toBe(true);
  });

  describe('two calls at the same time', () => {
    it('send one request for a new click, also when a consent tool repeats the decision between them', async () => {
      await isMatched('/?dl_cid=first');
      const kyberware = open(`/?dl_cid=${CLICK}`, { autoResolve: true });
      kyberware.setConsent({ attribution: true });

      expect((await kyberware.resolve()).matched).toBe(true);

      expect(server.calls.map((call) => call.body?.referrer)).toEqual(['dl_cid%3Dfirst', `dl_cid%3D${CLICK}`]);
    });

    it('store each click for which the SDK asked', async () => {
      for (const click of ['first', 'second', 'first', 'second']) {
        const kyberware = open(`/?dl_cid=${click}`);
        await Promise.all([kyberware.resolve(), kyberware.resolve()]);
      }

      expect(server.calls).toHaveLength(2);
    });

    it('send two requests when only one of them has a claim code', async () => {
      const kyberware = open('/');

      await Promise.all([kyberware.resolve(), kyberware.resolve({ claimCode: 'K7M2PX' })]);

      expect(server.calls.map((call) => call.body?.claim_code)).toEqual([undefined, 'K7M2PX']);
    });

    it('send two requests when the visitor withdrew the consent between them and agreed again', async () => {
      const kyberware = open(`/?dl_cid=${CLICK}`);
      const before = kyberware.resolve();
      kyberware.setConsent({ attribution: false });
      kyberware.setConsent({ attribution: true });

      expect((await kyberware.resolve()).matched).toBe(true);

      expect((await before).matched).toBe(false);
      expect(new Set(server.calls.map((call) => call.body?.install_id)).size).toBe(2);
    });

    it('get the same error, and the next call asks again', async () => {
      const kyberware = open(`/?dl_cid=${CLICK}`);
      isOffline = true;
      const answers = await Promise.allSettled([kyberware.resolve(), kyberware.resolve()]);
      expect(answers.map((answer) => answer.status)).toEqual(['rejected', 'rejected']);
      expect(server.calls).toHaveLength(1);
      isOffline = false;

      expect((await kyberware.resolve()).matched).toBe(true);
    });
  });

  it('asks one time when an older SDK stored the answer, because it did not store the click', async () => {
    await isMatched('/?dl_cid=first');
    const { click_ids, ...entry } = JSON.parse(sessionStorage.getItem('kyberware.resolve')!) as Record<string, unknown>;
    expect(click_ids).toEqual(['first']);
    sessionStorage.setItem('kyberware.resolve', JSON.stringify(entry));

    await isMatched('/?dl_cid=first');
    await isMatched('/?dl_cid=first');

    expect(server.calls).toHaveLength(2);
  });
});
