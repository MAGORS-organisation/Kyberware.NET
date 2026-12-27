// What a site with a bundler writes. `npm run consumer` compiles this file against the packed package. It uses each public
// name and member, so one that is gone is an error, and in most cases a different type too. A new name also gets a line here.
import {
  BANNER_STRINGS,
  CHANNELS,
  KyberwareError,
  PROBLEM_CODES,
  VERSION,
  createKyberware,
  detect,
  isDeterministic,
  requiresUserTapForAppLink,
} from '@kyberware/web';
import type {
  Channel,
  DevicePlatform,
  DismissReason,
  KyberwareClient,
  KyberwareConfig,
  KyberwareConsent,
  KyberwareErrorCode,
  KyberwareEvent,
  KyberwareEventType,
  LogLevel,
  LoginHintOptions,
  LoginHintResult,
  MatchType,
  PlatformHints,
  PlatformInfo,
  ProblemDocument,
  ResolveLink,
  ResolveOptions,
  ResolveResult,
  SmartBannerHandle,
  SmartBannerOptions,
  SmartBannerStrings,
} from '@kyberware/web';

const strings: Partial<SmartBannerStrings> = { regionLabel: '', tagline: '', open: '', dismiss: '', inAppHint: '' };
const banner: SmartBannerOptions = {
  enabled: true, appName: 'Example', openUrl: 'https://go.example.com/aB3xK9pQ', allowInsecureHttp: false,
  iconUrl: 'https://example.com/icon.png', tagline: '', position: 'bottom', showOn: ['ios', 'android'], dismissForDays: 7,
  theme: 'auto', zIndex: 1, strings, onOpen: (url: string) => void url, onDismiss: (reason: DismissReason) => void reason,
};
const platforms: DevicePlatform[] = ['ios', 'android', 'desktop', 'other'];
const levels: LogLevel[] = ['silent', 'error', 'warn', 'info', 'debug'];
const events: KyberwareEventType[] = ['link_open', 'first_open', 'session', 'conversion', 'custom'];
const matches: MatchType[] = ['none', 'install_referrer', 'login', 'claim_code', 'probabilistic', 'direct_open'];
const errors: KyberwareErrorCode[] = ['config', 'network', 'timeout', 'http', 'malformed'];
const reasons: DismissReason[] = ['button', 'escape', 'api'];
const problems: string[] = [
  PROBLEM_CODES.validationFailed, PROBLEM_CODES.payloadTooLarge, PROBLEM_CODES.rateLimited, PROBLEM_CODES.unauthorized,
  PROBLEM_CODES.forbidden, PROBLEM_CODES.claimCodeInvalid, PROBLEM_CODES.dependencyUnavailable, PROBLEM_CODES.internalError,
];
const config: KyberwareConfig = {
  endpoint: 'https://go.example.com', allowInsecureHttp: false, sdkKey: 'kybsdk_x', consent: { analytics: false },
  probabilisticSignals: false, readUrlParams: true, autoResolve: false, smartBanner: banner, appVersion: '1.0.0',
  platform: 'other', timeoutMs: 4000, logLevel: 'warn', maxQueueSize: 200, flushIntervalMs: 3000, storageNamespace: 'kyberware',
  fetchImpl: fetch,
};

export async function use(): Promise<void> {
  const client: KyberwareClient = createKyberware(config);
  const version: string = client.version;
  const consent: KyberwareConsent = client.setConsent({ analytics: true, attribution: true, ts: '2026-12-26T00:00:00Z' });
  const current: KyberwareConsent = client.getConsent();
  const options: ResolveOptions = { claimCode: 'ACDEFG', loginKey: 'hash', referrer: 'dl_cid%3Dx', force: false };
  try {
    const result: ResolveResult = await client.resolve(options);
    const match: MatchType = result.matchType;
    const link: ResolveLink | undefined = result.link;
    void [result.matched, matches.includes(match), result.confidence, result.clickId, result.params, result.expiresIn];
    void isDeterministic(result);
    void [link?.id, link?.deeplinkPath, link?.campaign, link?.title];
  } catch (error) {
    if (error instanceof KyberwareError) {
      const problem: ProblemDocument = error.problem ?? {};
      const texts: (string | undefined)[] = [problem.type, problem.title, problem.detail, problem.instance, error.problemType];
      const status: number | undefined = problem.status ?? error.status;
      void [errors.includes(error.code), texts, status, error.retryAfterMs, error.retriable, error.cause, problem.reason];
      void problems.includes(error.problemCode ?? '');
    }
  }
  const hint: LoginHintOptions = { loginKey: 'hash', clickId: 'x', url: 'https://go.example.com/x', deeplinkPath: '/x' };
  const accepted: LoginHintResult = await client.recordLoginHint(hint);
  const event: KyberwareEvent = {
    type: 'conversion', name: 'purchase', url: '', value: 1, currency: 'EUR', ts: '', properties: { a: 'b' },
  };
  client.track(event);
  client.track(events.map((type) => ({ type })));
  const empty: boolean = await client.flush();
  const id: string | null = client.getInstallId();
  const info: PlatformInfo = client.getPlatform();
  const channel: Channel = info.channel;
  const hints: PlatformHints = { maxTouchPoints: 0, platform: '' };
  void [detect('', hints).osVersion, requiresUserTapForAppLink(info), info.isInAppWebView, info.isCrawler];
  void [platforms.includes(info.platform), CHANNELS.includes(channel), levels];
  const handle: SmartBannerHandle | null = client.showSmartBanner(banner);
  for (const reason of reasons) handle?.dismiss(reason);
  handle?.destroy();
  void [handle?.host, handle?.shadowRoot];
  client.hideSmartBanner();
  client.destroy();
  void [version, consent, current, accepted.accepted, accepted.expiresAt, empty, id, BANNER_STRINGS.open, VERSION];
}
