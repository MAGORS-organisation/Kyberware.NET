// What a site with a bundler writes. `npm run consumer` compiles this file against the packed package. It uses each public
// name and member. So one that is gone or that gives a different type is an error, and so is a parameter that does not take
// a readonly list or a part of an object anymore. useTheLeast() leaves out all that a page can leave out, so an option that
// becomes mandatory is an error too. A new name also gets a line here.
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
} from '@magors/kyberware-web';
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
} from '@magors/kyberware-web';

/** Does not compile when one of the values has a different type. */
function expect<T>(...values: T[]): void {
  void values;
}

const strings: Partial<SmartBannerStrings> = { regionLabel: '', tagline: '', open: '', dismiss: '', inAppHint: '' };
const platforms: readonly DevicePlatform[] = ['ios', 'android'];
const banner: SmartBannerOptions = {
  enabled: true, appName: 'Example', openUrl: 'https://go.example.com/aB3xK9pQ', allowInsecureHttp: false,
  iconUrl: 'https://example.com/icon.png', tagline: '', position: 'bottom', showOn: platforms, dismissForDays: 7,
  theme: 'auto', zIndex: 1, strings, onOpen: (url: string) => void url, onDismiss: (reason: DismissReason) => void reason,
};
const config: KyberwareConfig = {
  endpoint: 'https://go.example.com', allowInsecureHttp: false, sdkKey: 'kybsdk_x', consent: { analytics: false },
  probabilisticSignals: false, readUrlParams: true, autoResolve: false, smartBanner: banner, appVersion: '1.0.0',
  platform: 'other', timeoutMs: 4000, logLevel: 'warn', maxQueueSize: 200, flushIntervalMs: 3000, storageNamespace: 'kyberware',
  fetchImpl: fetch,
};

export async function use(): Promise<void> {
  const client: KyberwareClient = createKyberware(config);
  expect<string>(client.version, VERSION);

  const consent: KyberwareConsent = client.setConsent({ analytics: true, attribution: true, ts: '2026-12-26T00:00:00Z' });
  expect<KyberwareConsent>(consent, client.getConsent());
  expect<boolean>(consent.analytics, consent.attribution);
  expect<string | undefined>(consent.ts);

  const options: ResolveOptions = { claimCode: 'ACDEFG', loginKey: 'hash', referrer: 'dl_cid%3Dx', force: false };
  try {
    read(await client.resolve(options));
  } catch (error) {
    if (error instanceof KyberwareError) readError(error);
  }

  const hint: LoginHintOptions = { loginKey: 'hash', clickId: 'x', url: 'https://go.example.com/x', deeplinkPath: '/x' };
  const answer: LoginHintResult = await client.recordLoginHint(hint);
  expect<boolean>(answer.accepted);
  expect<string | undefined>(answer.expiresAt);

  const types: KyberwareEventType[] = ['link_open', 'first_open', 'session', 'conversion', 'custom'];
  const event: KyberwareEvent = {
    type: 'conversion', name: 'purchase', url: '', value: 1, currency: 'EUR', ts: '', properties: { a: 'b' },
  };
  client.track(event);
  const events: readonly KyberwareEvent[] = types.map((type) => ({ type }));
  client.track(events);
  expect<boolean>(await client.flush());
  expect<string | null>(client.getInstallId());

  const info: PlatformInfo = client.getPlatform();
  const hints: PlatformHints = { maxTouchPoints: 0, platform: '' };
  expect<PlatformInfo>(info, detect('', hints));
  expect<DevicePlatform>(info.platform, 'ios', 'android', 'desktop', 'other');
  expect<Channel>(info.channel, ...CHANNELS);
  expect<boolean>(info.isInAppWebView, info.isCrawler, requiresUserTapForAppLink({ channel: 'browser', platform: 'ios' }));
  expect<string | undefined>(info.osVersion);

  const handle: SmartBannerHandle | null = client.showSmartBanner(banner);
  if (handle !== null) {
    expect<HTMLElement>(handle.host);
    expect<ShadowRoot>(handle.shadowRoot);
    for (const reason of ['button', 'escape', 'api'] satisfies DismissReason[]) handle.dismiss(reason);
    handle.destroy();
  }
  client.hideSmartBanner();
  client.destroy();

  expect<SmartBannerStrings>(BANNER_STRINGS);
  expect<LogLevel>('silent', 'error', 'warn', 'info', 'debug');
}

function read(result: ResolveResult): void {
  expect<boolean>(result.matched, isDeterministic({ matched: true, matchType: 'login', confidence: 1 }));
  expect<MatchType>(
    result.matchType, 'none', 'install_referrer', 'login', 'claim_code', 'probabilistic', 'direct_open',
  );
  expect<number>(result.confidence, result.expiresIn);
  expect<string | undefined>(result.clickId);
  expect<Readonly<Record<string, string>>>(result.params);
  const link: ResolveLink | undefined = result.link;
  if (link !== undefined) {
    expect<string>(link.id);
    expect<string | undefined>(link.deeplinkPath, link.campaign, link.title);
  }
}

function readError(error: KyberwareError): void {
  expect<KyberwareErrorCode>(error.code, 'config', 'network', 'timeout', 'http', 'malformed');
  expect<boolean>(error.retriable);
  expect<number | undefined>(error.status, error.retryAfterMs);
  expect<string | undefined>(error.problemType, error.problemCode);
  expect<unknown>(error.cause);
  // For the tests of a site.
  expect<KyberwareError>(
    new KyberwareError('network', 'x'),
    new KyberwareError('timeout', 'x', {}),
    new KyberwareError('http', 'x', { status: 429, problem: error.problem, retryAfterMs: 1, retriable: true, cause: error }),
  );
  const problem: ProblemDocument | undefined = error.problem;
  if (problem !== undefined) {
    expect<string | undefined>(problem.type, problem.title, problem.detail, problem.instance);
    expect<number | undefined>(problem.status);
    expect<unknown>(problem.reason);
  }
  expect<string>(
    PROBLEM_CODES.validationFailed, PROBLEM_CODES.payloadTooLarge, PROBLEM_CODES.rateLimited, PROBLEM_CODES.unauthorized,
    PROBLEM_CODES.forbidden, PROBLEM_CODES.claimCodeInvalid, PROBLEM_CODES.dependencyUnavailable, PROBLEM_CODES.internalError,
  );
}

/** The shortest form of each call. */
export async function useTheLeast(): Promise<void> {
  const client = createKyberware({ endpoint: 'https://go.example.com', sdkKey: 'kybsdk_x' });
  client.setConsent({});
  await client.resolve();
  await client.resolve({});
  await client.recordLoginHint({ loginKey: 'hash' });
  client.track({ type: 'session' });
  client.showSmartBanner({ appName: 'Example', openUrl: 'https://go.example.com/aB3xK9pQ' });
  client.showSmartBanner()?.dismiss();
  detect();
  detect('', {});
}
