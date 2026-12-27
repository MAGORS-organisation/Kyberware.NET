import type { Logger } from './log.js';
import { redact } from './log.js';
import { cryptoObject, hex, randomBytes } from './random.js';
import type { KeyValueStore } from './storage.js';

/** Storage key, namespaced by {@link createStore}. */
export const INSTALL_ID_KEY = 'install_id';

const UUID_V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

/**
 * Generate a random UUID v4.
 *
 * This is the only identifier the Web SDK ever creates and it is **random**, never derived.
 * If storage is cleared the user is a new user; that is the intended behaviour, not a defect
 * to be engineered around.
 */
export function generateInstallId(): string {
  const c = cryptoObject();
  if (typeof c?.randomUUID === 'function') {
    try {
      const value = c.randomUUID();
      if (UUID_V4.test(value)) return value;
    } catch {
      /* fall through */
    }
  }
  const b = randomBytes(16);
  // RFC 9562 §5.4: version 4, variant 10xx.
  b[6] = ((b[6] ?? 0) & 0x0f) | 0x40;
  b[8] = ((b[8] ?? 0) & 0x3f) | 0x80;
  const s = hex(b);
  return `${s.slice(0, 8)}-${s.slice(8, 12)}-${s.slice(12, 16)}-${s.slice(16, 20)}-${s.slice(20)}`;
}

export interface InstallIdManager {
  /** Current id, creating one when needed. */
  get(): string;
  /** Current id without creating one. */
  peek(): string | null;
  /** Make the stored id agree with the consent: at the start and with each decision. */
  reconcile(): void;
  /** Forget the temporary id of this page, after a withdrawal of the analytics consent. */
  forget(): void;
  /** Forget the stored id in the memory of this page. The one in the storage stays. */
  forgetStored(): void;
}

export interface InstallIdOptions {
  readonly store: KeyValueStore;
  /**
   * Consent gate. While this returns `false` the id is kept **in memory only** and any
   * previously stored id is deleted: no persistent identifier without attribution consent.
   */
  readonly mayPersist: () => boolean;
  readonly logger?: Logger | undefined;
}

export function createInstallId(options: InstallIdOptions): InstallIdManager {
  const { store, mayPersist, logger } = options;

  /** The id of this page without the attribution consent. */
  let temporary: string | null = null;
  /**
   * The id of this page with that consent. The one in the store wins, because a different tab can have stored it.
   * When the site clears the store, the page goes on with its id: the engine knows its match by this id.
   */
  let lasting: string | null = null;

  const readStored = (): string | null => {
    const raw = store.get(INSTALL_ID_KEY);
    return raw !== null && UUID_V4.test(raw) ? raw : null;
  };

  const write = (id: string): string => {
    store.set(INSTALL_ID_KEY, id);
    logger?.debug('install id stored', redact(id, 8));
    return id;
  };

  return {
    peek: () => (mayPersist() ? (readStored() ?? lasting) : temporary),

    get: () =>
      mayPersist()
        ? (lasting = readStored() ?? write(lasting ?? generateInstallId()))
        : (temporary ??= generateInstallId()),

    reconcile(): void {
      if (!mayPersist()) {
        store.remove(INSTALL_ID_KEY);
        return;
      }
      // The events of this page already have the temporary id. The first consent makes it the lasting one.
      if (temporary !== null && readStored() === null) write(temporary);
      temporary = null;
    },

    forget(): void {
      temporary = null;
    },

    forgetStored(): void {
      lasting = null;
    },
  };
}
