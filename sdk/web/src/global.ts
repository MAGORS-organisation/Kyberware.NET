import { KyberwareError, PROBLEM_CODES, isDeterministic } from './api.js';
import { boot, getInstance } from './boot.js';
import { VERSION, createKyberware } from './index.js';
import { CHANNELS, detect } from './platform.js';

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
 * and `location.href`); a JSON object supplies full `SmartBannerOptions`. Consent is
 * not configurable from markup on purpose: call `Kyberware.getInstance().setConsent(...)` from your
 * consent tool, so a page cannot claim consent it never asked for.
 *
 * The global surface is deliberately smaller than the ESM one (size budget): bundler users
 * import the full module.
 */
export { CHANNELS, KyberwareError, PROBLEM_CODES, VERSION, createKyberware, detect, getInstance, isDeterministic };
export type * from './types.js';

boot();
