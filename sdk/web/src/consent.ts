import { toIsoTimestamp } from './api.js';
import type { KyberwareConsent } from './types.js';
import type { KeyValueStore } from './storage.js';
import { readJson, writeJson } from './storage.js';
import type { Logger } from './log.js';

/** Storage key, namespaced by {@link createStore}. */
export const CONSENT_KEY = 'consent';

/** Consent-first default: nothing is permitted until the host site says so. */
export const DENIED: KyberwareConsent = { analytics: false, attribution: false };

/** Wire shape of `ConsentDto`. */
export interface ConsentWire {
  readonly analytics: boolean;
  readonly attribution: boolean;
  readonly ts?: string;
}

export interface ConsentManager {
  /** Current consent state. */
  get(): KyberwareConsent;
  /** Merge a partial update, stamp it and persist it. */
  set(patch: Partial<KyberwareConsent>): void;
  /** Read the recorded decision again. Returns `true` when a different page recorded a new one. */
  reload(): boolean;
  /** `true` when behavioural events may be reported. */
  canSendEvents(): boolean;
  /** `true` when a persistent identifier may be stored. */
  canPersistInstallId(): boolean;
  /** `true` when link parameters may be read from the URL and sent. */
  canReadLinkParams(): boolean;
  /**
   * `true` only when the operator opted in to probabilistic matching **and** the user
   * granted attribution consent. Both must hold — probabilistic matching is opt-in, off by
   * default and consent-gated.
   */
  canSendDeviceSignals(probabilisticOptIn: boolean): boolean;
  /** Serialise for `ResolveRequestDto.consent`, or `undefined` when nothing was recorded. */
  toWire(): ConsentWire | undefined;
}

export interface ConsentOptions {
  readonly initial?: Partial<KyberwareConsent> | undefined;
  readonly store: KeyValueStore;
  readonly logger?: Logger;
  readonly now?: () => Date;
}

function normalise(value: Partial<KyberwareConsent> | null | undefined, ts?: string): KyberwareConsent {
  const analytics = value?.analytics === true;
  const attribution = value?.attribution === true;
  // `ConsentDto.Ts` is a `DateTimeOffset`: an unreadable value would fail the whole resolve body.
  const stamp = toIsoTimestamp(value?.ts) ?? ts;
  return stamp === undefined ? { analytics, attribution } : { analytics, attribution, ts: stamp };
}

export function createConsent(options: ConsentOptions): ConsentManager {
  const { store, logger } = options;
  const now = options.now ?? ((): Date => new Date());

  // A previously recorded decision wins over the config default: the user's last explicit
  // answer must survive a page reload, otherwise every navigation silently re-denies (or
  // worse, re-grants) consent. The stored record holds no identifier — only two booleans
  // and a timestamp — so keeping it is itself consistent with the "no persistent id
  // without consent" rule.
  const load = (): KyberwareConsent =>
    normalise(readJson<Partial<KyberwareConsent>>(store, CONSENT_KEY) ?? options.initial);
  let state = load();

  return {
    get: () => state,

    reload(): boolean {
      const { ts } = state;
      state = load();
      return state.ts !== ts;
    },

    set(patch: Partial<KyberwareConsent>): void {
      state = normalise(
        {
          analytics: patch.analytics ?? state.analytics,
          attribution: patch.attribution ?? state.attribution,
          ts: patch.ts,
        },
        now().toISOString(),
      );
      writeJson(store, CONSENT_KEY, state);
      logger?.debug('consent set', { analytics: state.analytics, attribution: state.attribution });
    },

    canSendEvents: () => state.analytics,
    canPersistInstallId: () => state.attribution,
    canReadLinkParams: () => state.attribution,
    canSendDeviceSignals: (probabilisticOptIn: boolean) => probabilisticOptIn && state.attribution,

    toWire(): ConsentWire | undefined {
      if (state.ts === undefined && !state.analytics && !state.attribution) {
        // Nothing was ever recorded. Sending `{false,false}` would be indistinguishable
        // from an explicit refusal; the engine must be able to tell the two apart.
        return undefined;
      }
      return state.ts === undefined
        ? { analytics: state.analytics, attribution: state.attribution }
        : { analytics: state.analytics, attribution: state.attribution, ts: state.ts };
    },
  };
}
