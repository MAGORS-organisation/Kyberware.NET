import { isRecord } from './api.js';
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

function warn(message: string, ...details: unknown[]): void {
  (globalThis as { console?: { warn?: (...a: unknown[]) => void } }).console?.warn?.('[kyberware]', message, ...details);
}

function parseBanner(raw: string | null, doc: Document): SmartBannerOptions | undefined {
  if (raw === null || raw === '' || raw === 'false') return undefined;
  // An element with the name `title` takes the place of the text.
  const title: unknown = doc.title;
  const defaults: SmartBannerOptions = {
    appName: typeof title === 'string' ? title : '',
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

/**
 * Create the client from the attributes of the script element that runs,
 * `<script data-endpoint data-sdk-key …>`. Idempotent.
 */
export function boot(doc: Document | undefined = (globalThis as { document?: Document }).document): KyberwareClient | null {
  if (instance !== null || doc === undefined) return instance;
  // The getter of the prototype: `doc.currentScript` can be an element of the page with this name.
  const script = Reflect.get(Document.prototype, 'currentScript', doc) as Element | null;
  // Not `instanceof`: a page can create the element and add it to a frame, which has classes of its own.
  if (script?.localName !== 'script') {
    warn('not started: no script element runs, for example with type="module"');
    return null;
  }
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
