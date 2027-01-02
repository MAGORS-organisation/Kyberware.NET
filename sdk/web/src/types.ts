/**
 * Public type surface of `@magors/kyberware-web`.
 *
 * The wire format of the Kyberware HTTP API is snake_case (`Kyberware.Domain.Contracts.SdkContracts`). The
 * public TypeScript surface is camelCase. The translation between the two happens in `api.ts`
 * and nowhere else, so there is exactly one place to look when the contract changes.
 */

/**
 * How an attribution was established. Mirrors `ResolveResponseDto.match_type`.
 *
 * `probabilistic` is NEVER presented as certain: it is consent-gated, and always carried
 * together with a `confidence` below 1.0. The administrator of Kyberware switches it on, and no
 * option of the SDK switches it off. A value from a newer engine that this SDK version does not
 * know arrives as `none` — "not attributed", never "attributed somehow".
 */
export type MatchType =
  | 'none'
  | 'install_referrer'
  | 'login'
  | 'claim_code'
  | 'probabilistic'
  | 'direct_open';

/** Device platform reported to `/v1/resolve`. Mirrors `Kyberware.Domain.Clients.Platform`. */
export type DevicePlatform = 'ios' | 'android' | 'desktop' | 'other';

/**
 * Canonical channel names. Byte-for-byte identical to `Kyberware.Domain.Routing.ChannelNames`
 * so that a channel detected on the client and a channel detected on the edge are the
 * same string in the clickstream. `app` is what a native SDK reports; a browser never
 * classifies itself as `app`, but the union mirrors the server so the two never drift.
 */
export type Channel =
  | 'browser'
  | 'in_app_fb'
  | 'in_app_ig'
  | 'in_app_tiktok'
  | 'in_app_linkedin'
  | 'in_app_snapchat'
  | 'in_app_x'
  | 'in_app_whatsapp'
  | 'in_app_telegram'
  | 'in_app_pinterest'
  | 'in_app_other'
  | 'crawler'
  | 'app';

/** Event kinds accepted by `POST /v1/events` (`SdkEventNames`). */
export type KyberwareEventType = 'link_open' | 'first_open' | 'session' | 'conversion' | 'custom';

/** Console verbosity. `silent` disables all SDK output. */
export type LogLevel = 'silent' | 'error' | 'warn' | 'info' | 'debug';

/**
 * Consent signal handed to the engine. Both flags default to `false` — the SDK is
 * consent-first, so nothing is collected until the host site's CMP says otherwise
 * (ePrivacy art. 5(3)).
 */
export interface KyberwareConsent {
  /** Permission to report behavioural events (`POST /v1/events`). */
  readonly analytics: boolean;
  /** Permission to link a click to this browser (persistent id, signals, link parameters). */
  readonly attribution: boolean;
  /**
   * ISO-8601 timestamp of the moment consent was captured. Set automatically. A time without `Z` and
   * without an offset is UTC.
   */
  readonly ts?: string;
}

/** A single event queued for `POST /v1/events`. */
export interface KyberwareEvent {
  readonly type: KyberwareEventType;
  /** Free-form event name, required in practice for `conversion` and `custom`. */
  readonly name?: string;
  /** URL the event relates to. */
  readonly url?: string;
  /** Monetary value for `conversion`. */
  readonly value?: number;
  /** ISO-4217 currency code, e.g. `EUR`. */
  readonly currency?: string;
  /**
   * ISO-8601 timestamp. Filled in at enqueue time when omitted. A time without `Z` and without an
   * offset is UTC. The control plane refuses an event that is more than 5 minutes in the future.
   */
  readonly ts?: string;
  /** Flat string properties. Keep them free of personal data. */
  readonly properties?: Readonly<Record<string, string>>;
}

/** The link an attribution resolved to. */
export interface ResolveLink {
  readonly id: string;
  readonly deeplinkPath?: string;
  readonly campaign?: string;
  readonly title?: string;
}

/**
 * Result of `POST /v1/resolve`.
 *
 * `matchType` and `confidence` are always present together. A `probabilistic` match with
 * `confidence` 0.6 is a hint, not a fact — surface it as such in the host application
 * (see `isDeterministic`).
 */
export interface ResolveResult {
  readonly matched: boolean;
  readonly matchType: MatchType;
  /** 0.0 – 1.0. Deterministic matches are 1.0; probabilistic matches never are. */
  readonly confidence: number;
  readonly clickId?: string;
  readonly link?: ResolveLink;
  /** Link parameters (utm_*, custom payload). Always a plain string map. */
  readonly params: Readonly<Record<string, string>>;
  /**
   * For how many seconds this result is valid. `0` means that it stays valid: only new evidence causes a
   * new request, see {@link KyberwareClient.resolve}.
   */
  readonly expiresIn: number;
}

/** Per-call overrides for {@link KyberwareClient.resolve}. */
export interface ResolveOptions {
  /** One-time code the user pasted or typed. Never transported over a custom URI scheme. */
  readonly claimCode?: string;
  /** Login key of the account, the same as in {@link LoginHintOptions.loginKey}. */
  readonly loginKey?: string;
  /**
   * Explicit referrer string in Install-Referrer form (`dl_cid=…&utm_source=…`, percent
   * encoded). Overrides the value derived from `location.search`. The SDK never reads
   * `document.referrer`.
   */
  readonly referrer?: string;
  /** Skip the per-tab cache and hit the network again. Use sparingly: 5 calls/hour. */
  readonly force?: boolean;
}

/**
 * Strings rendered by the smart banner. Supply overrides to match your product voice. A screen reader
 * speaks your own strings in the language of the page, so set `lang` of `<html>`.
 */
export interface SmartBannerStrings {
  /** Accessible name of the banner landmark. */
  readonly regionLabel: string;
  /** Secondary line under the app name. */
  readonly tagline: string;
  /** Label of the call-to-action anchor. */
  readonly open: string;
  /** Accessible name of the dismiss button. */
  readonly dismiss: string;
  /** Shown only inside in-app browsers, where only a real tap opens the app. */
  readonly inAppHint: string;
}

/** Smart app banner configuration. */
export interface SmartBannerOptions {
  /** Set to `false` to skip the banner entirely. Default `true`. */
  readonly enabled?: boolean;
  /** App name shown as the banner headline. */
  readonly appName: string;
  /**
   * Destination of the call-to-action. MUST be an `https:` URL (`http:` is permitted only for
   * loopback hosts or when `allowInsecureHttp` is explicitly enabled). A custom URI scheme is
   * rejected: never transport codes or tokens over one.
   */
  readonly openUrl: string;
  /**
   * Allow plain `http:` for {@link openUrl} on non-loopback hosts in local testing environments.
   * Defaults to `false`.
   */
  readonly allowInsecureHttp?: boolean;
  /** Optional app icon. Only `https:` and `data:image/*` sources are accepted. */
  readonly iconUrl?: string;
  /** Secondary line under the app name. Default: the built-in English tagline. */
  readonly tagline?: string;
  /** Where the banner sticks. Default `bottom`. */
  readonly position?: 'top' | 'bottom';
  /** Platforms the banner is shown on. Default `['ios', 'android']`. */
  readonly showOn?: readonly DevicePlatform[];
  /** How long a dismissal is remembered, in days. Default 7. */
  readonly dismissForDays?: number;
  /** Force a colour scheme. Default `auto` (follows `prefers-color-scheme`). */
  readonly theme?: 'auto' | 'light' | 'dark';
  /** Stacking context. Default 2147483000 (below the browser UI, above typical page chrome). */
  readonly zIndex?: number;
  /** Per-string overrides, merged over the built-in English strings. */
  readonly strings?: Partial<SmartBannerStrings>;
  /** Called after the user activates the call-to-action. */
  readonly onOpen?: (url: string) => void;
  /** Called after the banner is dismissed, with how the dismissal happened. */
  readonly onDismiss?: (reason: DismissReason) => void;
}

/** How a smart banner was dismissed. */
export type DismissReason = 'button' | 'escape' | 'api';

/** Handle returned by {@link KyberwareClient.showSmartBanner}. */
export interface SmartBannerHandle {
  /** The element hosting the shadow root. */
  readonly host: HTMLElement;
  /** The banner's shadow root (open, so host pages and tests can inspect it). */
  readonly shadowRoot: ShadowRoot;
  /** Dismiss and remember the dismissal. */
  dismiss(reason?: DismissReason): void;
  /** Remove the banner from the DOM without recording a dismissal. */
  destroy(): void;
}

/** SDK configuration passed to `createKyberware`. */
export interface KyberwareConfig {
  /** Base URL of the Kyberware SDK plane (`kyberware-control`, default port 8081). Must use `https:` (or loopback `http:`). */
  readonly endpoint: string;
  /**
   * Allow plain `http:` for {@link endpoint} on non-loopback hosts in local testing environments.
   * Defaults to `false`.
   */
  readonly allowInsecureHttp?: boolean;
  /**
   * Publishable SDK key, sent as `Authorization: Bearer <sdkKey>`. It is embedded in page
   * source by design and is not a secret; server-side authorisation is what protects data.
   */
  readonly sdkKey: string;
  /** Initial consent state. Anything omitted is `false`. A stored decision wins over this. */
  readonly consent?: Partial<KyberwareConsent>;
  /**
   * Whether the SDK sends coarse device signals (language, screen, timezone offset) for the
   * probabilistic match of the engine. Default `false`, and additionally gated on
   * `consent.attribution` at call time. Never a fingerprint hash. Only the administrator of
   * Kyberware switches the match itself on or off: without this option, the engine can still
   * compare the network and the version of the operating system.
   */
  readonly probabilisticSignals?: boolean;
  /**
   * Read allow-listed link parameters (`dl_cid`, `utm_*`) from `location.search` and pass
   * them to `/v1/resolve` as the referrer. Default `true`, still gated on
   * `consent.attribution`, and only when a `dl_cid` is actually present.
   */
  readonly readUrlParams?: boolean;
  /**
   * Call {@link KyberwareClient.resolve} once during `createKyberware`. Default `false`. It has an
   * effect only when the attribution consent is already given at that moment.
   */
  readonly autoResolve?: boolean;
  /** Smart banner configuration. Omit to skip the banner entirely. */
  readonly smartBanner?: SmartBannerOptions;
  /** Host application version, reported as `app_version`. */
  readonly appVersion?: string;
  /** Override the detected platform sent to `/v1/resolve`. */
  readonly platform?: DevicePlatform;
  /** Per-request timeout in milliseconds. Default 4000. */
  readonly timeoutMs?: number;
  /** Console log level. Default `warn`. */
  readonly logLevel?: LogLevel;
  /** Maximum number of buffered events before the oldest are dropped. Default 200. */
  readonly maxQueueSize?: number;
  /**
   * Debounce before an automatic flush, in milliseconds. Default 3000. Keeps the SDK
   * inside the documented `/v1/events` budget of 60 events per minute.
   */
  readonly flushIntervalMs?: number;
  /** Storage key namespace. Default `kyberware`. */
  readonly storageNamespace?: string;
  /** Inject a `fetch` implementation (tests, non-browser hosts). */
  readonly fetchImpl?: typeof fetch;
}

/** The object returned by `createKyberware`. */
export interface KyberwareClient {
  /** SDK version string. */
  readonly version: string;
  /**
   * Ask the engine which link brought this browser here. Without attribution consent it answers at
   * once without a match and sends nothing: call it again after the visitor agrees. It also answers
   * without a match when the visitor withdraws this consent while the request runs.
   *
   * The SDK keeps the answer for the tab. New evidence causes a new request, unless this answer has a
   * deterministic match. New evidence is a claim code, a login key, a referrer, or a click identifier
   * (`dl_cid`) that is new in the page URL. After an error, the same call asks again. Two calls at the
   * same time with the same evidence share one request.
   */
  resolve(options?: ResolveOptions): Promise<ResolveResult>;
  /** Register an indexed S2 login hint for O(1) reconciliation after install. */
  recordLoginHint(options: LoginHintOptions): Promise<LoginHintResult>;
  /** Queue an event. Dropped without a network call when analytics consent is absent. */
  track(event: KyberwareEvent | readonly KyberwareEvent[]): void;
  /** Flush the queue now. Resolves to `true` when the queue is empty afterwards. */
  flush(): Promise<boolean>;
  /**
   * Replace part of the consent state and apply it at once. A consent that you do not name keeps its
   * newest decision, also one from a different tab. When this call returns, the data of a missing
   * consent is deleted, also when a different page stored it: the events that wait (`analytics`), or
   * the install id and the stored answer of {@link resolve} (`attribution`). It works also after
   * {@link destroy}.
   */
  setConsent(consent: Partial<KyberwareConsent>): KyberwareConsent;
  /** Read the current consent state. */
  getConsent(): KyberwareConsent;
  /**
   * The install id, or `null` when there is none. With the attribution consent, it is the stored id. With
   * the analytics consent alone, it is the temporary id that the events of this page have.
   */
  getInstallId(): string | null;
  /** Detected platform and channel for this browser. */
  getPlatform(): PlatformInfo;
  /** Render the smart banner. Returns `null` when it is suppressed. */
  showSmartBanner(options?: SmartBannerOptions): SmartBannerHandle | null;
  /** Remove the banner without recording a dismissal. */
  hideSmartBanner(): void;
  /**
   * Detach every listener and timer, and remove the smart banner. After it, {@link resolve} fails, and the
   * client drops each event. {@link setConsent} still works, so that a withdrawal deletes the data.
   */
  destroy(): void;
}

/** Result of user-agent classification. */
export interface PlatformInfo {
  readonly platform: DevicePlatform;
  readonly channel: Channel;
  /** True for every `in_app_*` channel. */
  readonly isInAppWebView: boolean;
  /** True for social crawlers and search bots. */
  readonly isCrawler: boolean;
  /** Coarse OS version, e.g. `17.5` or `14`. Absent when the UA does not state one. */
  readonly osVersion?: string;
}

/** Options for `recordLoginHint` (`POST /v1/login-hints`). */
export interface LoginHintOptions {
  /**
   * Login key: a secret of the account. Only your server makes it, as an HMAC with a secret key that is in no app and on
   * no page, and gives it only to the person who is signed in. A plain hash of an e-mail address or of a user number is not
   * sufficient, because each person can calculate it. This person can then connect an installation of the account with a
   * different link. The control plane cannot check this.
   */
  readonly loginKey: string;
  /** Public click identifier (`dl_cid`), auto-extracted from the page URL when omitted. */
  readonly clickId?: string;
  /** Short link URL fallback when `clickId` is absent. */
  readonly url?: string;
  /** Optional deep-link path override. */
  readonly deeplinkPath?: string;
}

/** Result of `recordLoginHint`. */
export interface LoginHintResult {
  readonly accepted: boolean;
  /** When the hint stops to count, as an ISO 8601 time. Absent when `accepted` is `false`. */
  readonly expiresAt?: string;
}
