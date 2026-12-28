import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { KyberwareError } from '../src/api';
import { QUEUE_KEY, createQueue } from '../src/queue';
import { createMemoryStore } from '../src/storage';
import type { KeyValueStore } from '../src/storage';
import type { KyberwareEvent } from '../src/types';
import { createFakeTarget } from './helpers';

interface Sent {
  readonly events: readonly KyberwareEvent[];
  readonly keepalive: boolean;
}

function harness(
  store: KeyValueStore = createMemoryStore('t'),
  responder: (call: Sent, index: number) => Promise<void> = () => Promise.resolve(),
  extra: Partial<Parameters<typeof createQueue>[0]> = {},
) {
  const sent: Sent[] = [];
  const win = createFakeTarget();
  const doc = createFakeTarget();
  const queue = createQueue({
    store,
    mayFlush: () => true,
    flushIntervalMs: 1000,
    send: (events, keepalive) => {
      const call = { events, keepalive };
      sent.push(call);
      return responder(call, sent.length - 1);
    },
    window: win,
    document: doc,
    ...extra,
  });
  return { queue, sent, win, doc, store };
}

const http = (status: number, retryAfterMs?: number) =>
  new KyberwareError('http', `HTTP ${status}`, { status, retriable: status === 429 || status >= 500, retryAfterMs });

describe('offline event queue', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-09-03T10:00:00Z'));
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it('timestamps events, persists them and flushes after the debounce', async () => {
    const { queue, sent, store } = harness();
    queue.enqueue({ type: 'session' });
    expect(queue.size()).toBe(1);
    expect(JSON.parse(store.get(QUEUE_KEY)!)).toEqual([{ type: 'session', ts: '2026-09-03T10:00:00.000Z' }]);
    expect(sent).toHaveLength(0);

    await vi.advanceTimersByTimeAsync(1000);

    expect(sent).toHaveLength(1);
    expect(sent[0]!.keepalive).toBe(false);
    expect(queue.size()).toBe(0);
    expect(store.get(QUEUE_KEY)).toBeNull();
  });

  it('keeps the instant of an explicit ts, in the ISO form the server reads', () => {
    const { queue, store } = harness();
    queue.enqueue({ type: 'link_open', ts: '2026-09-03T11:00:00+02:00' });
    queue.enqueue({ type: 'session', ts: 'Thu Sep 03 2026 09:30:00 GMT+0000' });
    const stored = JSON.parse(store.get(QUEUE_KEY)!) as KyberwareEvent[];
    expect(stored.map((e) => e.ts)).toEqual(['2026-09-03T09:00:00.000Z', '2026-09-03T09:30:00.000Z']);
  });

  it('replaces a ts that is not a date with the enqueue time instead of sending it', () => {
    const { queue, store } = harness();
    queue.enqueue({ type: 'custom', name: 'a', ts: 'yesterday' });
    queue.enqueue({ type: 'custom', name: 'b', ts: '+275760-09-13T00:00:00.000Z' });
    const stored = JSON.parse(store.get(QUEUE_KEY)!) as KyberwareEvent[];
    expect(stored.map((e) => e.ts)).toEqual(['2026-09-03T10:00:00.000Z', '2026-09-03T10:00:00.000Z']);
  });

  it('halves the batch after a 429, so a burst limit below 100 still drains', async () => {
    const { queue, sent } = harness(
      undefined,
      (call) => (call.events.length > 30 ? Promise.reject(http(429, 1000)) : Promise.resolve()),
      { maxSize: 1000 },
    );
    for (let i = 0; i < 100; i += 1) queue.enqueue({ type: 'session' });
    await vi.advanceTimersByTimeAsync(1000); // 100 -> 429
    await vi.advanceTimersByTimeAsync(1000); // 50 -> 429
    await vi.advanceTimersByTimeAsync(1000); // 25 x 4 -> 202
    expect(sent.map((s) => s.events.length)).toEqual([100, 50, 25, 25, 25, 25]);
    expect(queue.size()).toBe(0);
  });

  it('splits into batches of at most 100 in order', async () => {
    const { queue, sent } = harness(undefined, undefined, { maxSize: 1000 });
    for (let i = 0; i < 250; i += 1) queue.enqueue({ type: 'custom', name: String(i) });
    expect(await queue.flush()).toBe(true);
    expect(sent.map((s) => s.events.length)).toEqual([100, 100, 50]);
    expect(sent[0]!.events[0]!.name).toBe('0');
    expect(sent[2]!.events[49]!.name).toBe('249');
  });

  it('keeps events on a retriable failure and retries with exponential back-off', async () => {
    let failures = 2;
    const { queue, sent } = harness(undefined, () => (failures-- > 0 ? Promise.reject(http(503)) : Promise.resolve()));
    queue.enqueue({ type: 'session' });

    await vi.advanceTimersByTimeAsync(1000); // debounce -> attempt 1 fails
    expect(sent).toHaveLength(1);
    expect(queue.size()).toBe(1);

    await vi.advanceTimersByTimeAsync(999);
    expect(sent).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(1); // +1 s -> attempt 2 fails
    expect(sent).toHaveLength(2);

    await vi.advanceTimersByTimeAsync(1999);
    expect(sent).toHaveLength(2);
    await vi.advanceTimersByTimeAsync(1); // +2 s -> attempt 3 succeeds
    expect(sent).toHaveLength(3);
    expect(queue.size()).toBe(0);
  });

  it('honours Retry-After from a 429', async () => {
    let first = true;
    const { queue, sent } = harness(undefined, () => {
      if (first) {
        first = false;
        return Promise.reject(http(429, 30_000));
      }
      return Promise.resolve();
    });
    queue.enqueue({ type: 'session' });
    await vi.advanceTimersByTimeAsync(1000);
    expect(sent).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(29_000);
    expect(sent).toHaveLength(1);
    await queue.flush(); // an explicit flush inside the back-off window does not send either
    expect(sent).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(1000);
    expect(sent).toHaveLength(2);
    expect(queue.size()).toBe(0);
  });

  it('drops a batch the server refuses permanently and continues with the next', async () => {
    const { queue, sent } = harness(undefined, (_call, index) => (index === 0 ? Promise.reject(http(400)) : Promise.resolve()));
    for (let i = 0; i < 150; i += 1) queue.enqueue({ type: 'session' });
    expect(await queue.flush()).toBe(true);
    expect(sent).toHaveLength(2);
    expect(queue.size()).toBe(0);
  });

  it('flushes one keepalive batch on pagehide and empties it optimistically', async () => {
    const { queue, sent, win, store } = harness();
    for (let i = 0; i < 120; i += 1) queue.enqueue({ type: 'session' });

    win.dispatch('pagehide');
    await Promise.resolve();

    expect(sent).toHaveLength(1);
    expect(sent[0]!.keepalive).toBe(true);
    expect(sent[0]!.events).toHaveLength(100);
    // The remainder stays persisted for the next page load.
    expect(queue.size()).toBe(20);
    expect(JSON.parse(store.get(QUEUE_KEY)!)).toHaveLength(20);
  });

  it('keeps a keepalive batch under the 64 KiB body cap', async () => {
    const { queue, sent, win } = harness();
    const url = `https://example.sk/${'x'.repeat(1000)}`;
    for (let i = 0; i < 100; i += 1) queue.enqueue({ type: 'link_open', url });

    win.dispatch('pagehide');
    await Promise.resolve();

    const bytes = JSON.stringify(sent[0]!.events).length;
    expect(sent[0]!.events.length).toBeLessThan(100);
    expect(bytes).toBeLessThanOrEqual(60_000);
    expect(queue.size()).toBe(100 - sent[0]!.events.length);
  });

  it('puts a keepalive batch back when the request fails and the page is still alive', async () => {
    const { queue, sent, doc, store } = harness(undefined, (call) =>
      call.keepalive ? Promise.reject(new KyberwareError('network', 'network request failed', { retriable: true })) : Promise.resolve(),
    );
    queue.enqueue({ type: 'session' });
    doc.visibilityState = 'hidden';
    doc.dispatch('visibilitychange');
    await vi.advanceTimersByTimeAsync(0);

    expect(sent[0]!.keepalive).toBe(true);
    expect(queue.size()).toBe(1);
    expect(JSON.parse(store.get(QUEUE_KEY)!)).toHaveLength(1);

    await vi.advanceTimersByTimeAsync(1000);
    expect(sent).toHaveLength(2);
    expect(sent[1]!.keepalive).toBe(false);
    expect(queue.size()).toBe(0);
  });

  it('treats a hidden tab like pagehide', async () => {
    const { queue, sent, doc } = harness();
    queue.enqueue({ type: 'session' });
    doc.visibilityState = 'hidden';
    doc.dispatch('visibilitychange');
    await Promise.resolve();
    expect(sent).toHaveLength(1);
    expect(sent[0]!.keepalive).toBe(true);
  });

  it('restores a persisted queue on the next load and flushes it', async () => {
    const store = createMemoryStore('t');
    const first = harness(store);
    first.queue.enqueue({ type: 'conversion', name: 'purchase', value: 24.9, currency: 'EUR' });
    first.queue.destroy();

    const second = harness(store);
    expect(second.queue.size()).toBe(1);
    await vi.advanceTimersByTimeAsync(1000);
    expect(second.sent).toHaveLength(1);
    expect(second.sent[0]!.events[0]).toMatchObject({ type: 'conversion', name: 'purchase', value: 24.9 });
  });

  it('prunes events the server would reject as stale (30 days) and garbage', () => {
    const store = createMemoryStore('t');
    store.set(
      QUEUE_KEY,
      JSON.stringify([
        { type: 'session', ts: '2026-08-03T09:00:00Z' }, // 31 days old
        { type: 'session', ts: '2026-08-06T10:00:00Z' }, // 28 days old
        { type: 'bogus', ts: '2026-09-03T09:00:00Z' },
        { type: 'session', ts: 'yesterday' },
        'not an event',
      ]),
    );
    const { queue } = harness(store);
    expect(queue.size()).toBe(1);
    expect(JSON.parse(store.get(QUEUE_KEY)!)).toEqual([{ type: 'session', ts: '2026-08-06T10:00:00Z' }]);
  });

  it('drops the oldest events beyond maxSize', () => {
    const { queue } = harness(undefined, undefined, { maxSize: 3 });
    for (let i = 0; i < 5; i += 1) queue.enqueue({ type: 'custom', name: String(i) });
    expect(queue.size()).toBe(3);
  });

  it('discards the queue instead of flushing when consent is withdrawn', async () => {
    let allowed = true;
    const { queue, sent, store } = harness(undefined, undefined, { mayFlush: () => allowed });
    queue.enqueue({ type: 'session' });
    allowed = false;
    expect(await queue.flush()).toBe(true);
    expect(sent).toHaveLength(0);
    expect(queue.size()).toBe(0);
    expect(store.get(QUEUE_KEY)).toBeNull();
  });

  it('waits while offline and sends when the browser comes back online', async () => {
    const { queue, sent, win } = harness();
    win.navigator.onLine = false;
    queue.enqueue({ type: 'session' });
    await vi.advanceTimersByTimeAsync(1000);
    expect(sent).toHaveLength(0);
    expect(queue.size()).toBe(1);

    win.navigator.onLine = true;
    win.dispatch('online');
    await vi.advanceTimersByTimeAsync(0);
    expect(sent).toHaveLength(1);
  });

  it('coalesces concurrent flushes into one in-flight request', async () => {
    let release: () => void = () => undefined;
    const { queue, sent } = harness(undefined, () => new Promise<void>((resolve) => (release = resolve)));
    queue.enqueue({ type: 'session' });
    const a = queue.flush();
    const b = queue.flush();
    expect(sent).toHaveLength(1);
    release();
    expect(await Promise.all([a, b])).toEqual([true, true]);
  });

  it('destroy() removes listeners and stops the timer', async () => {
    const { queue, sent, win, doc } = harness();
    queue.enqueue({ type: 'session' });
    queue.destroy();
    await vi.advanceTimersByTimeAsync(5000);
    win.dispatch('pagehide');
    expect(sent).toHaveLength(0);
    expect(win.count('pagehide')).toBe(0);
    expect(win.count('online')).toBe(0);
    expect(doc.count('visibilitychange')).toBe(0);
  });
});
