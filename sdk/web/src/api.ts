import type { ConsentWire } from './consent.js';
import type { Logger } from './log.js';
import { hex, randomBytes } from './random.js';
import type { DevicePlatform, KyberwareEvent, KyberwareEventType, MatchType, ResolveLink, ResolveResult } from './types.js';

/**
 * The HTTP layer and the one place where camelCase meets snake_case.
 *
 * Every wire interface below lists its members in the property order of
 * `Kyberware.Domain.Contracts.SdkContracts`, and the builders write them in that order, so a
 * serialised body is byte-comparable with the literals in
 * `tests/Kyberware.ContractTests/Wire/SdkWireContractTests.cs`. Absent optional members are
 * omitted, never written as `null` (the server serialises with `WhenWritingNull`).
 */

// ---------------------------------------------------------------------------------------
// Problem types (RFC 9457) — some of the ones that the routes of the SDKs answer with, from ProblemCodes.cs
// ---------------------------------------------------------------------------------------

/**
 * Stable problem codes an integrator may branch on: the last path segment of a problem `type`
 * URI. Compare codes (`KyberwareError.problemCode`), never the whole URI — the host the URIs are
 * published under may change, the codes never do.
 */
export const PROBLEM_CODES = {
  validationFailed: 'validation-failed',
  payloadTooLarge: 'payload-too-large',
  rateLimited: 'rate-limited',
  unauthorized: 'unauthorized',
  forbidden: 'forbidden',
  claimCodeInvalid: 'claim-code-invalid',
  dependencyUnavailable: 'dependency-unavailable',
  internalError: 'internal-error',
} as const;

/**
 * The code of a problem `type` URI — its last path segment — or `undefined`. Never throws: a
 * missing or wrongly typed `type` in a server body is simply no code, as in the native SDKs.
 */
export function problemCodeOf(type: unknown): string | undefined {
  if (typeof type !== 'string') return undefined;
  // Linear on purpose: the input comes from a server body, so no backtracking regex.
  const cut = type.search(/[?#]/);
  let end = cut === -1 ? type.length : cut;
  while (end > 0 && type.charCodeAt(end - 1) === 0x2f /* '/' */) end -= 1;
  const path = type.slice(0, end);
  const code = path.slice(path.lastIndexOf('/') + 1);
  return code.length > 0 ? code : undefined;
}

/** An RFC 9457 problem document as the engine sends it. */
export interface ProblemDocument {
  readonly type?: string;
  readonly title?: string;
  readonly status?: number;
  readonly detail?: string;
  readonly instance?: string;
  /** Extension members (`errors`, `reason`, `can_reissue`, …). */
  readonly [extension: string]: unknown;
}

export type KyberwareErrorCode = 'config' | 'network' | 'timeout' | 'http' | 'malformed';

/** Every failure the SDK surfaces. `retriable` tells the queue whether to keep the events. */
export class KyberwareError extends Error {
  readonly code: KyberwareErrorCode;
  readonly status: number | undefined;
  readonly problem: ProblemDocument | undefined;
  /** Server-provided back-off from `Retry-After`, in milliseconds. */
  readonly retryAfterMs: number | undefined;
  readonly retriable: boolean;
  readonly cause: unknown;

  constructor(
    code: KyberwareErrorCode,
    message: string,
    extra: {
      status?: number;
      problem?: ProblemDocument;
      retryAfterMs?: number;
      retriable?: boolean;
      cause?: unknown;
    } = {},
  ) {
    super(message);
    this.name = 'KyberwareError';
    this.code = code;
    this.status = extra.status;
    this.problem = extra.problem;
    this.retryAfterMs = extra.retryAfterMs;
    this.retriable = extra.retriable ?? false;
    this.cause = extra.cause;
  }

  /** The problem `type` URI, when the server answered with a problem document. */
  get problemType(): string | undefined {
    return this.problem?.type;
  }

  /** The problem code (see {@link PROBLEM_CODES}), the stable part of {@link problemType}. */
  get problemCode(): string | undefined {
    return problemCodeOf(this.problem?.type);
  }
}

// ---------------------------------------------------------------------------------------
// Wire shapes
// ---------------------------------------------------------------------------------------

/** `DeviceSignalsDto`. Coarse by design; never a stable identifier. */
export interface DeviceSignalsWire {
  readonly language?: string;
  readonly screen?: string;
  readonly tz_offset?: number;
  readonly device_model?: string;
}

/** `ResolveRequestDto`. */
export interface ResolveRequestWire {
  readonly install_id: string;
  readonly platform: DevicePlatform;
  readonly app_version?: string;
  readonly os_version?: string;
  readonly referrer?: string;
  readonly claim_code?: string;
  readonly login_key?: string;
  readonly signals?: DeviceSignalsWire;
  readonly consent?: ConsentWire;
}

/** `EventDto`. */
export interface EventWire {
  readonly type: KyberwareEventType;
  readonly name?: string;
  readonly url?: string;
  readonly value?: number;
  readonly currency?: string;
  readonly ts?: string;
  readonly properties?: Readonly<Record<string, string>>;
}

/** `EventBatchDto`. */
export interface EventBatchWire {
  readonly install_id: string;
  readonly platform?: DevicePlatform;
  readonly app_version?: string;
  readonly events: readonly EventWire[];
}

/** `EventBatchAcceptedDto`. */
export interface EventBatchAcceptedWire {
  readonly accepted: number;
  readonly rejected: number;
}

/** `EventBatchDto.MaxEventsPerBatch`. */
export const MAX_EVENTS_PER_BATCH = 100;

/** `InstallReferrerParser.MaxReferrerLength`. */
export const MAX_REFERRER_LENGTH = 1024;

const MATCH_TYPES: readonly string[] = ['none', 'install_referrer', 'login', 'claim_code', 'probabilistic', 'direct_open'];

/** The match types that identify the click exactly. An allowlist, so nothing unknown slips in. */
const DETERMINISTIC_MATCH_TYPES: readonly string[] = ['install_referrer', 'login', 'claim_code', 'direct_open'];

/** `true` for a `match_type` this SDK version knows. */
export function isKnownMatchType(value: string): value is MatchType {
  return MATCH_TYPES.includes(value);
}

// ---------------------------------------------------------------------------------------
// Builders (pure)
// ---------------------------------------------------------------------------------------

/**
 * Remove `undefined` members so an absent value is absent, not present-but-empty. Member
 * order is insertion order, which is why every literal below is written in contract order.
 */
function compact<T extends object>(value: T): T {
  return Object.fromEntries(Object.entries(value).filter(([, v]) => v !== undefined)) as T;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function stringMap(value: unknown): Record<string, string> {
  const out = Object.create(null) as Record<string, string>;
  if (isRecord(value)) {
    for (const key of Object.keys(value)) {
      if (key === '__proto__' || key === 'constructor' || key === 'prototype') continue;
      const item = value[key];
      if (typeof item === 'string') out[key] = item;
    }
  }
  return out;
}

export interface ResolveRequestInput {
  readonly installId: string;
  readonly platform: DevicePlatform;
  readonly appVersion?: string | undefined;
  readonly osVersion?: string | undefined;
  readonly referrer?: string | undefined;
  readonly claimCode?: string | undefined;
  readonly loginKey?: string | undefined;
  /** Already consent-gated by the caller: `undefined` means the member is omitted entirely. */
  readonly signals?: DeviceSignalsWire | undefined;
  readonly consent?: ConsentWire | undefined;
}

/** Build a `ResolveRequestDto` body. Members appear in contract order; absent ones are omitted. */
export function buildResolveRequest(input: ResolveRequestInput): ResolveRequestWire {
  return compact({
    install_id: input.installId,
    platform: input.platform,
    app_version: input.appVersion,
    os_version: input.osVersion,
    referrer: input.referrer?.slice(0, MAX_REFERRER_LENGTH),
    claim_code: input.claimCode,
    login_key: input.loginKey,
    signals: input.signals,
    consent: input.consent,
  });
}

export interface LoginHintRequestInput {
  readonly loginKey: string;
  readonly clickId?: string | undefined;
  readonly url?: string | undefined;
  readonly deeplinkPath?: string | undefined;
  readonly consent?: ConsentWire | undefined;
}

/** Build a `LoginHintRequestDto` body in contract order. */
export function buildLoginHintRequest(input: LoginHintRequestInput): LoginHintRequestWire {
  return compact({
    login_key: input.loginKey,
    click_id: input.clickId,
    url: input.url,
    deeplink_path: input.deeplinkPath,
    consent: input.consent,
  });
}

/**
 * `value` as an ISO-8601 UTC timestamp the server's `DateTimeOffset` reader accepts, or
 * `undefined` when it is not a date. One unreadable `ts` would otherwise fail the whole body.
 */
export function toIsoTimestamp(value: unknown): string | undefined {
  if (typeof value !== 'string') return undefined;
  const at = Date.parse(value);
  if (!Number.isFinite(at)) return undefined;
  const iso = new Date(at).toISOString();
  // Years outside 0000-9999 come out as `+275760-…`, which the server cannot read.
  return /^\d{4}-/.test(iso) ? iso : undefined;
}

/** Largest event value accepted by the server (`RecordEvents.MaxEventValue`). */
const MAX_EVENT_VALUE = 1e12;

/** Translate one public event into an `EventDto`, in contract member order. */
export function toEventWire(event: KyberwareEvent): EventWire {
  return compact({
    type: event.type,
    name: event.name,
    url: event.url,
    value:
      event.value !== undefined && Number.isFinite(event.value) && Math.abs(event.value) < MAX_EVENT_VALUE
        ? event.value
        : undefined,
    currency: event.currency,
    ts: event.ts,
    properties: event.properties === undefined ? undefined : stringMap(event.properties),
  });
}

/** Build an `EventBatchDto` body. Throws when the batch exceeds the server's maximum. */
export function buildEventBatch(
  installId: string,
  events: readonly KyberwareEvent[],
  meta: { readonly platform?: DevicePlatform | undefined; readonly appVersion?: string | undefined } = {},
): EventBatchWire {
  if (events.length === 0 || events.length > MAX_EVENTS_PER_BATCH) {
    throw new KyberwareError('config', `a batch carries 1 to ${MAX_EVENTS_PER_BATCH} events, not ${events.length}`);
  }
  return compact({
    install_id: installId,
    platform: meta.platform,
    app_version: meta.appVersion,
    events: events.map(toEventWire),
  });
}

/**
 * Collect the coarse device signals of `DeviceSignalsDto`.
 *
 * Three values, each of which millions of devices share: the UI language, the physical
 * screen size and the UTC offset. Nothing is hashed, nothing is combined, and the caller
 * only invokes this when the operator opted in AND the user granted attribution consent.
 * `tz_offset` is the offset *from* UTC in minutes (UTC+2 → 120), which is the negation of
 * `Date.prototype.getTimezoneOffset()`.
 */
export interface SignalsView {
  readonly language?: string | undefined;
  readonly width?: number | undefined;
  readonly height?: number | undefined;
  readonly pixelRatio?: number | undefined;
  readonly timezoneOffset?: number | undefined;
}

export function collectSignals(view: SignalsView = currentView()): DeviceSignalsWire {
  const { language, width, height, timezoneOffset } = view;
  const ratio = view.pixelRatio !== undefined && view.pixelRatio > 0 ? view.pixelRatio : 1;
  const sized = width !== undefined && height !== undefined && width > 0 && height > 0;
  return compact({
    language: language === '' ? undefined : language,
    screen: sized ? `${Math.round(width * ratio)}x${Math.round(height * ratio)}` : undefined,
    tz_offset: timezoneOffset !== undefined && Number.isFinite(timezoneOffset) ? -timezoneOffset : undefined,
  });
}

function currentView(): SignalsView {
  const g = globalThis as {
    navigator?: { language?: string };
    screen?: { width?: number; height?: number };
    devicePixelRatio?: number;
  };
  return {
    language: g.navigator?.language,
    width: g.screen?.width,
    height: g.screen?.height,
    pixelRatio: g.devicePixelRatio,
    timezoneOffset: new Date().getTimezoneOffset(),
  };
}

// ---------------------------------------------------------------------------------------
// Response parsing
// ---------------------------------------------------------------------------------------

/**
 * Parse a `ResolveResponseDto`.
 *
 * The two members that carry the meaning of an attribution — `match_type` and `confidence`
 * — are mandatory. A body without them is refused rather than guessed at, because a guess
 * is exactly how a probabilistic hint ends up displayed as a certainty.
 *
 * A `match_type` this SDK version does not know — a strategy a newer engine added — is read as
 * `none`: "not attributed", never "attributed somehow". The rest of the answer is kept, so an
 * application built against this version keeps working, and `onUnknownMatchType` receives the
 * raw value so it can be logged.
 */
export function parseResolveResponse(
  value: unknown,
  onUnknownMatchType?: (raw: string) => void,
): ResolveResult {
  if (!isRecord(value)) throw new KyberwareError('malformed', 'resolve response is not a JSON object');
  const rawMatchType = value.match_type;
  if (typeof rawMatchType !== 'string') {
    throw new KyberwareError('malformed', 'resolve response has no valid match_type');
  }
  let matchType: MatchType = 'none';
  if (isKnownMatchType(rawMatchType)) {
    matchType = rawMatchType;
  } else {
    onUnknownMatchType?.(rawMatchType);
  }
  const confidence = value.confidence;
  if (typeof confidence !== 'number' || !Number.isFinite(confidence)) {
    throw new KyberwareError('malformed', 'resolve response has no valid confidence');
  }
  const link = value.link;
  const expiresIn = value.expires_in;
  const str = (v: unknown): string | undefined => (typeof v === 'string' ? v : undefined);
  return compact({
    matched: value.matched === true,
    matchType,
    confidence: Math.min(1, Math.max(0, confidence)),
    clickId: str(value.click_id),
    link:
      isRecord(link) && typeof link.id === 'string'
        ? compact<ResolveLink>({
            id: link.id,
            deeplinkPath: str(link.deeplink_path),
            campaign: str(link.campaign),
            title: str(link.title),
          })
        : undefined,
    params: stringMap(value.params),
    expiresIn: typeof expiresIn === 'number' && expiresIn > 0 ? Math.floor(expiresIn) : 0,
  });
}

/**
 * `true` only for a match the engine established deterministically with full confidence.
 * Use it before treating a resolve result as fact; a `probabilistic` match is a hint.
 */
export function isDeterministic(result: Pick<ResolveResult, 'matched' | 'matchType' | 'confidence'>): boolean {
  return result.matched && DETERMINISTIC_MATCH_TYPES.includes(result.matchType) && result.confidence >= 1;
}

// ---------------------------------------------------------------------------------------
// Trace context: one W3C `traceparent` per request so the SDK span and the server
// span it caused belong to one trace. Random ids, never derived from anything.
// ---------------------------------------------------------------------------------------

/** A fresh `traceparent` header value (version 00, sampled). */
export function createTraceparent(): string {
  return `00-${hex(randomBytes(16))}-${hex(randomBytes(8))}-01`;
}

// ---------------------------------------------------------------------------------------
// HTTP client
// ---------------------------------------------------------------------------------------

export interface ApiClientOptions {
  readonly endpoint: string;
  readonly sdkKey: string;
  readonly timeoutMs: number;
  readonly fetchImpl?: typeof fetch | undefined;
  readonly logger?: Logger | undefined;
}

export interface SendOptions {
  /**
   * Let the request outlive the page (`fetch` `keepalive`). Used on `pagehide`. The
   * `navigator.sendBeacon` API cannot carry the `Authorization` header this endpoint
   * requires (`KyberwareKeyCredentialReader` reads headers only), so a beacon would be refused
   * with 401 — `fetch` with `keepalive` is the only unload-safe transport that authenticates.
   */
  readonly keepalive?: boolean;
}

/** `LoginHintRequestDto`. */
export interface LoginHintRequestWire {
  readonly login_key: string;
  readonly click_id?: string;
  readonly url?: string;
  readonly deeplink_path?: string;
  readonly consent?: ConsentWire;
}

/** `LoginHintResponseDto`. */
export interface LoginHintAcceptedWire {
  readonly accepted: boolean;
  readonly expires_at?: string;
}

export interface ApiClient {
  /** `POST /v1/resolve`. Returns the parsed body; the caller validates it. */
  resolve(body: ResolveRequestWire): Promise<unknown>;
  /** `POST /v1/login-hints`. Resolves on 202. */
  sendLoginHint(body: LoginHintRequestWire): Promise<LoginHintAcceptedWire>;
  /** `POST /v1/events`. Resolves on 202. */
  sendEvents(body: EventBatchWire, options?: SendOptions): Promise<EventBatchAcceptedWire>;
}

/** Upper bound for parsed `Retry-After` delays so 32-bit `setTimeout` never overflows. */
const MAX_RETRY_AFTER_MS = 5 * 60 * 1000;

/** Parse `Retry-After` (delay-seconds or HTTP-date) into milliseconds, clamped to 5 minutes. */
export function parseRetryAfter(header: string | null, now: number = Date.now()): number | undefined {
  if (header === null || header === '') return undefined;
  const trimmed = header.trim();
  if (/^\d+$/.test(trimmed)) {
    const seconds = Number(trimmed);
    if (!Number.isFinite(seconds)) return MAX_RETRY_AFTER_MS;
    return Math.min(MAX_RETRY_AFTER_MS, Math.max(0, seconds * 1000));
  }
  const at = Date.parse(trimmed);
  return Number.isNaN(at) ? undefined : Math.min(MAX_RETRY_AFTER_MS, Math.max(0, at - now));
}

/**
 * Drop trailing slashes from a URL the host application supplied. A loop rather than `/\/+$/`:
 * that expression backtracks quadratically on a long run of slashes that is not at the end of
 * the string, and the endpoint is host-application input (CodeQL js/polynomial-redos).
 */
export function stripTrailingSlashes(value: string): string {
  let end = value.length;
  while (end > 0 && value.charCodeAt(end - 1) === 47 /* '/' */) end--;
  return value.slice(0, end);
}

export function createApiClient(options: ApiClientOptions): ApiClient {
  const base = stripTrailingSlashes(options.endpoint);
  const fetchImpl = options.fetchImpl ?? (globalThis as { fetch?: typeof fetch }).fetch;

  async function post(path: string, body: unknown, keepalive: boolean): Promise<unknown> {
    if (typeof fetchImpl !== 'function') {
      throw new KyberwareError('network', 'fetch is not available', { retriable: true });
    }
    const controller = typeof AbortController === 'function' ? new AbortController() : undefined;
    // The timeout covers the body as well as the headers: a body that stalls must not leave
    // the caller (or the queue's in-flight flush) pending forever.
    const timer = controller && setTimeout(() => controller.abort(), options.timeoutMs);
    const aborted = (): boolean => controller?.signal.aborted === true;
    const timedOut = (cause: unknown): KyberwareError =>
      new KyberwareError('timeout', `request timed out after ${options.timeoutMs} ms`, { retriable: true, cause });
    try {
      let response: Response;
      try {
        response = await fetchImpl(base + path, {
          method: 'POST',
          headers: {
            'content-type': 'application/json',
            accept: 'application/json, application/problem+json',
            authorization: `Bearer ${options.sdkKey}`,
            traceparent: createTraceparent(),
          },
          body: JSON.stringify(body),
          credentials: 'omit',
          cache: 'no-store',
          // A bearer key must never be replayed to wherever a misconfigured proxy points.
          redirect: 'error',
          keepalive,
          signal: controller?.signal,
        });
      } catch (cause) {
        if (aborted()) throw timedOut(cause);
        throw new KyberwareError('network', 'network request failed', { retriable: true, cause });
      }

      let json: unknown;
      try {
        const text = await response.text();
        json = text === '' ? undefined : JSON.parse(text);
      } catch (cause) {
        if (aborted()) throw timedOut(cause);
        json = undefined;
      }

      const status = response.status;
      if (response.ok) {
        if (json === undefined) throw new KyberwareError('malformed', `HTTP ${status} without a JSON body`);
        return json;
      }
      const problem = isRecord(json) ? (json as ProblemDocument) : undefined;
      // Status codes only — the key, the body and the problem detail never reach the console.
      options.logger?.debug(`POST ${path} -> ${status}`);
      throw new KyberwareError('http', problem?.title ?? `HTTP ${status}`, {
        status,
        problem,
        retryAfterMs: parseRetryAfter(response.headers.get('retry-after')),
        retriable: status === 429 || status === 408 || status >= 500,
      });
    } finally {
      clearTimeout(timer);
    }
  }

  return {
    resolve: (body) => post('/v1/resolve', body, false),
    sendLoginHint: async (body) => {
      const json = await post('/v1/login-hints', body, false);
      return {
        accepted: isRecord(json) && json.accepted === true,
        expires_at: isRecord(json) && typeof json.expires_at === 'string' ? json.expires_at : undefined,
      };
    },
    sendEvents: async (body, sendOptions = {}) => {
      const json = await post('/v1/events', body, sendOptions.keepalive === true);
      const n = (k: string): number => {
        const v = isRecord(json) ? json[k] : undefined;
        return typeof v === 'number' ? v : 0;
      };
      return { accepted: n('accepted'), rejected: n('rejected') };
    },
  };
}
