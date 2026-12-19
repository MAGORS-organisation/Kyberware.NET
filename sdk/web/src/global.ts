import { KyberwareError, PROBLEM_CODES, isDeterministic } from './api.js';
import { VERSION, createKyberware } from './index.js';
import { CHANNELS, detect } from './platform.js';
import type { KyberwareClient, SmartBannerOptions } from './types.js';

/**
 * Entry point of `dist/kyberware.global.js`, the build for sites without a bundler:
 *
 * ```html
 * <script src="/vendor/kyberware.global.js"
 *         data-endpoint="https://links.example.com"
 *         data-sdk-key="kybsdk_…"
 *         data-banner='{"appName":"Example","openUrl":"https://links.example.com/aB3xK9pQ"}'></script>
 * ```
 *
 * The script reads its configuration from its own `<script>` tag and exposes the API as
 * `window.Kyberware`. `data-banner="true"` shows the banner for the current page (`document.title`
 * and `location.href`); a JSON object supplies full {@link SmartBannerOptions}. Consent is
 * not configurable from markup on purpose: call `Kyberware.getInstance().setConsent(...)` from your
 * consent tool, so a page cannot claim consent it never asked for.
 *
 * The global surface is deliberately smaller than the ESM one (size budget): bundler users
 * import the full module.
 */
export { CHANNELS, KyberwareError, PROBLEM_CODES, VERSION, createKyberware, detect, isDeterministic };
export type * from './types.js';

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

boot();
