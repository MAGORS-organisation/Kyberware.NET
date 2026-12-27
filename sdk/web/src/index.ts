import {
  KyberwareError,
  buildEventBatch,
  buildLoginHintRequest,
  buildResolveRequest,
  collectSignals,
  createApiClient,
  isDeterministic,
  isKnownMatchType,
  parseResolveResponse,
} from './api.js';
import { createConsent } from './consent.js';
import { createInstallId } from './install-id.js';
import { createLogger } from './log.js';
import { detect } from './platform.js';
import { createQueue, isValidEvent } from './queue.js';
import { createSmartBanner } from './smart-banner.js';
import { createStore, createSessionStore, readJson, writeJson } from './storage.js';
import { isSafeWebUrl, referrerFromSearch } from './url.js';
import type {
  DevicePlatform,
  KyberwareClient,
  KyberwareConfig,
  KyberwareEvent,
  LoginHintOptions,
  LoginHintResult,
  ResolveOptions,
  ResolveResult,
  SmartBannerHandle,
  SmartBannerOptions,
} from './types.js';

export type * from './types.js';
export { KyberwareError, PROBLEM_CODES, isDeterministic } from './api.js';
export type { KyberwareErrorCode, ProblemDocument } from './api.js';
export { CHANNELS, detect, requiresUserTapForAppLink } from './platform.js';
export type { PlatformHints } from './platform.js';
export { BANNER_STRINGS } from './smart-banner.js';

/** SDK version. Kept equal to `package.json` by a test. */
export const VERSION = '1.0.0-b1-dev';

const RESOLVE_CACHE_KEY = 'resolve';

/**
 * How long the answer without attribution consent stays valid, in seconds: 30 days, the default of
 * the engine for this case. It is not final, because the visitor can still give the consent.
 */
const CONSENT_RETRY_SECONDS = 2592000;

const PLATFORMS: readonly DevicePlatform[] = ['ios', 'android', 'desktop', 'other'];

/** The answer without attribution consent: nothing is matched, and no match is given out. */
const noMatch = (): ResolveResult => ({
  matched: false,
  matchType: 'none',
  confidence: 0,
  params: {},
  expiresIn: CONSENT_RETRY_SECONDS,
});

interface ResolveCacheEntry {
  readonly install_id: string;
  readonly stored_at: number;
  readonly result: ResolveResult;
}

function validateConfig(config: KyberwareConfig): void {
  if (typeof config.sdkKey !== 'string' || config.sdkKey.trim() === '') {
    throw new KyberwareError('config', 'sdkKey is required');
  }
  if (!isSafeWebUrl(config.endpoint, config.allowInsecureHttp === true)) {
    throw new KyberwareError(
      'config',
      'endpoint must be a valid https:// URL (http:// is allowed only for loopback hosts or with allowInsecureHttp)',
    );
  }
  if (config.platform !== undefined && !PLATFORMS.includes(config.platform)) {
    throw new KyberwareError('config', `platform must be one of ${PLATFORMS.join(', ')}`);
  }
}

/** Create an SDK client. It sends no request to the engine before consent allows it. */
export function createKyberware(config: KyberwareConfig): KyberwareClient {
  validateConfig(config);

  const logger = createLogger(config.logLevel ?? 'warn');
  const namespace = config.storageNamespace ?? 'kyberware';
  const store = createStore(namespace);
  const session = createSessionStore(namespace);
  const timeoutMs = config.timeoutMs ?? 4000;

  const consent = createConsent({ initial: config.consent, store, logger });
  const installId = createInstallId({ store, mayPersist: () => consent.canPersistInstallId(), logger });

  const detected = detect();
  const platformInfo = config.platform === undefined ? detected : { ...detected, platform: config.platform };

  const api = createApiClient({
    endpoint: config.endpoint,
    sdkKey: config.sdkKey,
    timeoutMs,
    fetchImpl: config.fetchImpl,
    logger: logger.child('api'),
  });

  const queue = createQueue({
    store,
    mayFlush: () => {
      sync();
      return consent.canSendEvents();
    },
    maxSize: config.maxQueueSize,
    flushIntervalMs: config.flushIntervalMs,
    logger: logger.child('queue'),
    send: async (events, keepalive) => {
      await api.sendEvents(
        buildEventBatch(installId.get(), events, { platform: platformInfo.platform, appVersion: config.appVersion }),
        { keepalive },
      );
    },
  });

  let banner: SmartBannerHandle | null = null;
  let destroyed = false;

  /** The changes of the decision that this page applied last. */
  let applied = consent.changes();

  /**
   * Delete what the consent in force does not permit. A different page can have stored it, so this runs
   * also when the decision is not new for this page. After a change, what this page has in memory goes too:
   * it can be from before a withdrawal, also when the visitor agreed again.
   */
  const applyConsent = (): void => {
    const changes = consent.changes();
    if (!consent.canSendEvents() || changes[0] !== applied[0]) {
      queue.forget();
      installId.forget();
    }
    if (!consent.canPersistInstallId() || changes[1] !== applied[1]) {
      session.remove(RESOLVE_CACHE_KEY);
      installId.forgetStored();
    }
    applied = changes;
    if (!consent.canSendEvents()) queue.clear();
    installId.reconcile();
  };
  applyConsent();

  /**
   * Apply a decision that a different page recorded. This runs before each use of the consent. No event of the
   * browser is early enough for that: a page from the back/forward cache can use the SDK before `pageshow`.
   */
  const sync = (isRestored = false): void => {
    if (consent.reload(isRestored)) applyConsent();
  };

  // The browser shows this page again from its back/forward cache, without a page load. The page in between can have
  // sent the events that still wait in the memory of this one, or deleted the id.
  const onPageShow = (event: Event): void => {
    if (!(event as PageTransitionEvent).persisted) return;
    installId.forgetStored();
    sync(true);
    if (consent.canSendEvents()) queue.reload();
  };
  const page = globalThis as Partial<Pick<Window, 'addEventListener' | 'removeEventListener'>>;
  page.addEventListener?.('pageshow', onPageShow);

  const readCache = (id: string): ResolveResult | null => {
    const entry = readJson<ResolveCacheEntry>(session, RESOLVE_CACHE_KEY);
    if (entry?.install_id !== id) return null;
    const { expiresIn } = entry.result;
    if (expiresIn > 0 && entry.stored_at + expiresIn * 1000 <= Date.now()) {
      session.remove(RESOLVE_CACHE_KEY);
      return null;
    }
    // A newer SDK on the same origin may have stored a match type this version does not know.
    return isKnownMatchType(entry.result.matchType) ? entry.result : { ...entry.result, matchType: 'none' };
  };

  const isDestroyed = (): boolean => destroyed;

  async function resolve(options: ResolveOptions = {}): Promise<ResolveResult> {
    if (isDestroyed()) throw new KyberwareError('config', 'client has been destroyed');
    sync();
    // Without attribution consent the engine matches nothing, and it does not know the temporary id
    // of this page view. So the answer is known here, and nothing leaves the browser.
    if (!consent.canPersistInstallId()) return noMatch();
    const id = installId.get();
    const [, changes] = consent.changes();
    if (options.force !== true) {
      const cached = readCache(id);
      // New evidence (a claim code, a login key, an explicit referrer) is worth a request
      // unless the cached answer is already deterministic, as in the iOS and Android SDKs.
      const given = (value: string | undefined): boolean => value !== undefined && value.trim() !== '';
      const evidence = given(options.claimCode) || given(options.loginKey) || given(options.referrer);
      if (cached !== null && !(evidence && !isDeterministic(cached))) return cached;
    }

    const search = (globalThis as { location?: { search?: string } }).location?.search;
    const referrer =
      options.referrer ??
      (config.readUrlParams !== false && typeof search === 'string' ? referrerFromSearch(search) : undefined);

    // Without the opt-in: no `signals` member at all — not an empty object.
    const signals = consent.canSendDeviceSignals(config.probabilisticSignals === true) ? collectSignals() : undefined;

    const body = buildResolveRequest({
      installId: id,
      platform: platformInfo.platform,
      appVersion: config.appVersion,
      osVersion: platformInfo.osVersion,
      referrer,
      claimCode: options.claimCode,
      loginKey: options.loginKey,
      signals,
      consent: consent.toWire(),
    });

    const result = parseResolveResponse(await api.resolve(body), (raw) =>
      logger.warn(`unknown match_type '${raw}' from the engine, treated as none; update the SDK`),
    );
    // The visitor can withdraw the consent while the request runs. The answer is then neither kept nor given out,
    // also when the visitor agrees again in the meantime. A new id in the storage is no withdrawal: a different tab
    // can store its own one, and the site can clear the storage. The engine credits a click only one time, so an
    // answer that is dropped without a withdrawal is lost.
    sync();
    if (!consent.canPersistInstallId() || consent.changes()[1] !== changes) return noMatch();
    if (!isDestroyed()) {
      const entry: ResolveCacheEntry = { install_id: id, stored_at: Date.now(), result };
      writeJson(session, RESOLVE_CACHE_KEY, entry);
    }
    logger.debug('resolved', result.matchType, result.confidence);
    return result;
  }

  function clickIdFromLocation(): string | undefined {
    const search = (globalThis as { location?: { search?: string } }).location?.search;
    if (typeof search !== 'string' || search === '' || search === '?') return undefined;
    try {
      const cid = new URLSearchParams(search).get('dl_cid');
      return cid !== null && cid !== '' ? cid : undefined;
    } catch {
      return undefined;
    }
  }

  async function recordLoginHint(options: LoginHintOptions): Promise<LoginHintResult> {
    sync();
    if (destroyed || !consent.canReadLinkParams()) return { accepted: false };
    const loginKey = typeof options.loginKey === 'string' ? options.loginKey.trim() : '';
    if (loginKey === '' || loginKey.length > 256) return { accepted: false };
    const explicitClickId =
      typeof options.clickId === 'string' && options.clickId.trim() !== '' ? options.clickId.trim() : undefined;
    const url = typeof options.url === 'string' && options.url.trim() !== '' ? options.url.trim() : undefined;
    const clickId =
      explicitClickId ?? (url === undefined && config.readUrlParams !== false ? clickIdFromLocation() : undefined);
    if (clickId === undefined && url === undefined) return { accepted: false };
    const res = await api.sendLoginHint(
      buildLoginHintRequest({
        loginKey,
        clickId,
        url,
        deeplinkPath: options.deeplinkPath,
        consent: consent.toWire(),
      }),
    );
    return { accepted: res.accepted, expiresAt: res.expires_at };
  }

  function track(input: KyberwareEvent | readonly KyberwareEvent[]): void {
    if (destroyed) return;
    const events = Array.isArray(input) ? (input as readonly KyberwareEvent[]) : [input as KyberwareEvent];
    sync();
    if (!consent.canSendEvents()) {
      logger.debug(`dropped ${events.length} event(s): no analytics consent`);
      return;
    }
    for (const event of events) {
      if (!isValidEvent(event)) {
        logger.warn('dropped event with unknown type', (event as { type?: unknown }).type);
        continue;
      }
      queue.enqueue(event);
    }
  }

  function showSmartBanner(options: SmartBannerOptions | undefined = config.smartBanner): SmartBannerHandle | null {
    if (destroyed || options === undefined) return null;
    if (banner !== null) banner.destroy();
    banner = createSmartBanner(options, {
      store,
      platform: platformInfo,
      logger: logger.child('banner'),
    });
    return banner;
  }

  function hideSmartBanner(): void {
    banner?.destroy();
    banner = null;
  }

  const client: KyberwareClient = {
    version: VERSION,
    resolve,
    recordLoginHint,
    track,
    flush: () => queue.flush(),
    // Works also after destroy(): a withdrawal must still delete the data.
    setConsent(patch) {
      // A different tab can have a newer decision about the consent that the patch does not name.
      sync();
      consent.set(patch);
      // The deletion comes first, because it makes room for the decision in a full storage.
      applyConsent();
      consent.save();
      return consent.get();
    },
    getConsent() {
      sync();
      return consent.get();
    },
    getInstallId() {
      sync();
      return installId.peek();
    },
    getPlatform: () => platformInfo,
    showSmartBanner,
    hideSmartBanner,
    destroy() {
      destroyed = true;
      page.removeEventListener?.('pageshow', onPageShow);
      queue.destroy();
      hideSmartBanner();
    },
  };

  if (config.smartBanner !== undefined) {
    // `document.body` is null while a script in <head> runs; lib.dom types it as always present.
    const doc = (globalThis as { document?: { body: HTMLElement | null } & Pick<Document, 'addEventListener'> })
      .document;
    if (doc?.body === null) {
      doc.addEventListener('DOMContentLoaded', () => showSmartBanner(), { once: true });
    } else {
      showSmartBanner();
    }
  }

  if (config.autoResolve === true) {
    resolve().catch((error: unknown) => {
      logger.warn('auto resolve failed', error instanceof Error ? error.message : error);
    });
  }

  return client;
}
