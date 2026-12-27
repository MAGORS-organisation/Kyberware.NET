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

/** What the storage holds: the decision, and how many times each of the two consents changed. */
type ConsentRecord = Partial<KyberwareConsent> & { readonly changes?: Changes };

type Changes = readonly [analytics: number, attribution: number];

export interface ConsentManager {
  /** Current consent state. */
  get(): KyberwareConsent;
  /** Merge a partial update and stamp it. {@link save} persists it. */
  set(patch: Partial<KyberwareConsent>): void;
  /** Persist the decision. */
  save(): void;
  /**
   * Read the recorded decision again. Returns `true` when a different page recorded a new one.
   *
   * @param isRestored `true` for a page from the back/forward cache. When nothing is recorded, it uses the config,
   * as a new page does. An open page keeps its decision, because a site can clear the storage, for example at a logout.
   */
  reload(isRestored: boolean): boolean;
  /** How many times each consent changed. A page that repeats the same decision changes nothing. */
  changes(): Changes;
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
  // worse, re-grants) consent. The stored record holds no identifier — only two booleans, a
  // timestamp and two small counters — so keeping it is itself consistent with the "no
  // persistent id without consent" rule.
  const read = (): ConsentRecord | null => readJson<ConsentRecord>(store, CONSENT_KEY);
  let state = DENIED;
  let changes: Changes = [0, 0];
  const use = (recorded: ConsentRecord | null): void => {
    state = normalise(recorded ?? options.initial);
    // 1.0.0-a1 to 1.0.0-a3 did not count.
    changes = [Number(recorded?.changes?.[0]) || 0, Number(recorded?.changes?.[1]) || 0];
  };
  use(read());

  return {
    get: () => state,
    changes: () => changes,

    reload(isRestored: boolean): boolean {
      const recorded = read();
      if (recorded === null && !isRestored) return false;
      // Not the time: a page can repeat a decision, and two decisions can have the same time.
      const key = (): string => JSON.stringify([state.analytics, state.attribution, changes]);
      const before = key();
      use(recorded);
      return key() !== before;
    },

    set(patch: Partial<KyberwareConsent>): void {
      const before = state;
      state = normalise(
        {
          analytics: patch.analytics ?? before.analytics,
          attribution: patch.attribution ?? before.attribution,
          ts: patch.ts,
        },
        now().toISOString(),
      );
      changes = [
        changes[0] + Number(state.analytics !== before.analytics),
        changes[1] + Number(state.attribution !== before.attribution),
      ];
      logger?.debug('consent set', { analytics: state.analytics, attribution: state.attribution });
    },

    save: () => writeJson(store, CONSENT_KEY, { ...state, changes }),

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
