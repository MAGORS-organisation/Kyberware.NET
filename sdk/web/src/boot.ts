import { createKyberware } from './index.js';
import type { KyberwareClient, SmartBannerOptions } from './types.js';

/**
 * The part of `dist/kyberware.global.js` that reads the `<script>` tag. It is a module of its own, so
 * that a page sees only {@link getInstance} of it.
 */

let instance: KyberwareClient | null = null;

/** The client created from the script tag's attributes, or `null` when there were none. */
export function getInstance(): KyberwareClient | null {
  return instance;
}

function warn(message: string, error?: unknown): void {
  (globalThis as { console?: { warn?: (...a: unknown[]) => void } }).console?.warn?.('[kyberware]', message, error);
}

function parseBanner(raw: string | null, doc: Document): SmartBannerOptions | undefined {
  if (raw === null || raw === '' || raw === 'false') return undefined;
  const defaults: SmartBannerOptions = {
    appName: doc.title,
    openUrl: (globalThis as { location?: { href?: string } }).location?.href ?? '',
  };
  if (raw === 'true') return defaults;
  try {
    const parsed: unknown = JSON.parse(raw);
    if (isRecord(parsed)) {
      const out = { ...defaults, ...(parsed as Partial<SmartBannerOptions>) };
      delete (out as { allowInsecureHttp?: unknown }).allowInsecureHttp;
      return out;
    }
  } catch {
    /* reported below */
  }
  warn('data-banner must be "true" or a JSON object');
  return undefined;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** Create the client from `<script data-endpoint data-sdk-key …>`. Idempotent. */
export function boot(doc: Document | undefined = (globalThis as { document?: Document }).document): KyberwareClient | null {
  if (instance !== null || doc === undefined) return instance;
  const current = doc.currentScript;
  const script = current?.hasAttribute('data-sdk-key') ? current : doc.querySelector('script[data-sdk-key]');
  if (script === null) return null;
  const endpoint = script.getAttribute('data-endpoint');
  const sdkKey = script.getAttribute('data-sdk-key');
  if (endpoint === null || sdkKey === null) return null;
  const smartBanner = parseBanner(script.getAttribute('data-banner'), doc);
  try {
    instance = createKyberware({
      endpoint,
      sdkKey,
      ...(smartBanner === undefined ? {} : { smartBanner }),
    });
  } catch (error) {
    warn('initialisation failed', error instanceof Error ? error.message : error);
  }
  return instance;
}
