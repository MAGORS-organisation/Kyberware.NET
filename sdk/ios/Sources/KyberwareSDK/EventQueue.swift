import Foundation

/// Sends one batch. Throws ``KyberwareError``; ``KyberwareError/isRetriable`` decides whether the batch is
/// kept for another attempt or dropped.
typealias EventSender = @Sendable ([KyberwareEvent]) async throws -> Void

/// Tunables of ``EventQueue``.
struct EventQueueOptions: Sendable {
    /// Upper bound of queued events; the oldest are dropped beyond it.
    var maxSize = 200
    /// Debounce before an automatic flush.
    var flushDelay: TimeInterval = 3
    /// Events older than this are discarded (`RecordEvents.PastTolerance` is 30 days).
    var maxAge: TimeInterval = 30 * 24 * 60 * 60
    /// First back-off step.
    var baseBackoff: TimeInterval = 1
    /// Longest back-off step.
    var maxBackoff: TimeInterval = 300
    /// Largest batch (`EventBatchDto.MaxEventsPerBatch`).
    var maxBatch = KyberwareAPI.maxEventsPerBatch
}

/// One queued event plus the identity the queue needs to remove exactly it after a send.
struct QueuedEvent: Codable, Sendable, Hashable {
    /// Random per-entry identifier. Never leaves the device.
    let id: String
    /// The event.
    let event: KyberwareEvent
}

/// Offline event queue with persistence and retry.
///
/// * `enqueue` is synchronous and safe from any thread, so a universal-link callback that has
///   to return a `Bool` to UIKit can report a `link_open` without leaving the call stack.
/// * Every mutation is written through to `queue.json` atomically, so the queue survives being
///   killed and offline spells.
/// * Flushes are debounced and batched, at most 100 events per request, so a burst costs one
///   request rather than one each.
/// * Retriable failures — network, timeout, 408, 429, 5xx — keep the events and back off
///   exponentially with jitter, honouring `Retry-After`. Non-retriable failures (400, 401, 403,
///   413) drop the batch: a body the engine refuses today it will refuse tomorrow.
/// * The queue holds events only, never an identifier; `install_id` is attached at send time.
/// * It holds only events that the consent in force permits: `permits` is asked for each event that is loaded, added or
///   sent, always under the lock of the queue. So an event that is added while the user withdraws the consent is either
///   refused, or found by ``applyConsent()``.
///
/// Concurrency: state lives behind a lock; the only `Task` the queue ever creates is one
/// worker at a time, stored in that state and cancelled by ``shutdown()``. Concurrent flushes
/// are coalesced by ``FlushCoordinator`` rather than run in parallel.
final class EventQueue: Sendable {
    /// File name inside the storage directory.
    static let fileName = "queue.json"

    private struct State {
        var items: [QueuedEvent]
        /// The file exists, but it could not be read yet, see ``StateStore``. ``items`` has only the new events then.
        var isUnread: Bool
        var attempt = 0
        var nextAttemptAt: Date?
        var worker: Task<Void, Never>?
        /// The queue refuses events and sends no further batch.
        var isShutDown = false
        /// `false` when the file belongs to a new queue. This one writes nothing anymore then.
        var ownsFile = true
        /// Why the file could not be written. ``change(_:)`` logs it.
        var failure: (any Error)?
    }

    private let state: Locked<State>
    private let storage: KyberwareStorage?
    private let permits: @Sendable (KyberwareEvent) -> Bool
    private let sender: EventSender
    private let clock: KyberwareClock
    private let random: KyberwareRandomSource
    private let options: EventQueueOptions
    private let isPaused: Bool
    private let flushes = FlushCoordinator()

    /// Creates the queue, loading whatever an earlier process left on disk.
    /// - Parameters:
    ///   - waiting: What the queue that this one replaces gave up, see ``handOver()``.
    ///   - isPaused: `true` for a queue that only stores events. A later one sends them.
    init(
        storage: KyberwareStorage?,
        waiting: [QueuedEvent] = [],
        isPaused: Bool = false,
        permits: @escaping @Sendable (KyberwareEvent) -> Bool = { _ in true },
        sender: @escaping EventSender,
        clock: KyberwareClock,
        random: KyberwareRandomSource,
        options: EventQueueOptions
    ) {
        self.storage = storage
        self.permits = permits
        self.sender = sender
        self.clock = clock
        self.random = random
        self.options = options
        self.isPaused = isPaused
        self.state = Locked(State(items: waiting, isUnread: storage?.exists(Self.fileName) ?? false))
        if !waiting.isEmpty { change { _ = persist(&$0) } }
        applyConsent()
        schedule(after: options.flushDelay)
    }

    /// Number of queued events.
    var count: Int {
        change { $0.items.count }
    }

    /// Snapshot of the queued events, oldest first.
    var events: [KyberwareEvent] {
        change { $0.items.map(\.event) }
    }

    /// Appends an event, stamping it with the current time when it has no timestamp, and
    /// schedules a debounced flush.
    /// - Returns: `false` when the queue refuses the event: the consent does not permit it, or the queue is shut down.
    @discardableResult
    func enqueue(_ event: KyberwareEvent) -> Bool {
        var stamped = event
        if stamped.timestamp == nil {
            stamped.timestamp = clock.now
        }
        let entry = QueuedEvent(id: UUID().uuidString, event: stamped)
        var dropped = 0
        let isAccepted = change { s -> Bool in
            guard !s.isShutDown, permits(event) else { return false }
            s.items.append(entry)
            if s.items.count > options.maxSize {
                dropped = s.items.count - options.maxSize
                s.items.removeFirst(dropped)
            }
            persist(&s)
            return true
        }
        guard isAccepted else { return false }
        if dropped > 0 {
            KyberwareLog.warning("event queue full (\(options.maxSize)); dropped \(dropped) oldest event(s)")
        }
        schedule(after: options.flushDelay)
        return true
    }

    /// Removes every queued event that the consent does not permit anymore.
    func applyConsent() {
        removeAll { !permits($0) }
    }

    /// Removes every queued event matching `predicate`.
    func removeAll(where predicate: (KyberwareEvent) -> Bool) {
        _ = change { s in delete(from: &s, where: predicate) }
    }

    /// Schedules an immediate flush without waiting for it.
    func requestFlush() {
        schedule(after: 0)
    }

    /// Sends what is queued. Returns `true` when the queue is empty afterwards.
    @discardableResult
    func flush() async -> Bool {
        if isPaused { return count == 0 }
        let done = await flushes.run { [self] in await self.drain() }
        if !done {
            schedule(after: 0)
        }
        return done
    }

    /// Cancels the worker, refuses further events and sends no further batch. An in-flight request completes.
    func shutdown() {
        let worker: Task<Void, Never>? = state.withLock { (s: inout State) in
            s.isShutDown = true
            let current = s.worker
            s.worker = nil
            return current
        }
        worker?.cancel()
    }

    /// Shuts the queue down for a new one, which goes on with the file.
    /// - Returns: The events that are not in the file, because there is none, or because nobody can use it yet.
    func handOver() -> [QueuedEvent] {
        shutdown()
        return change { s in
            s.ownsFile = false
            return storage == nil || s.isUnread ? s.items : []
        }
    }

    /// Drops every queued event and deletes the file. Call it after ``shutdown()``.
    func discard() {
        state.withLock { s in
            s.items = []
            s.ownsFile = false
            storage?.remove(Self.fileName)
        }
    }

    /// Exponential back-off with equal jitter: half of `base · 2^(attempt−1)` (capped at `cap`)
    /// plus a random share of the other half, so a fleet of devices does not retry in lockstep.
    static func backoffDelay(attempt: Int, base: TimeInterval, cap: TimeInterval, unitRandom: Double) -> TimeInterval {
        let exponent = max(0, min(attempt - 1, 30))
        let raw = min(cap, base * pow(2, Double(exponent)))
        let jitter = min(1, max(0, unitRandom.isFinite ? unitRandom : 0))
        return raw / 2 + raw / 2 * jitter
    }

    // MARK: - Worker

    private func schedule(after delay: TimeInterval) {
        state.withLock { (s: inout State) in
            guard !isPaused, !s.isShutDown, s.worker == nil, !s.items.isEmpty else { return }
            s.worker = Task { [self] in await self.runWorker(initialDelay: delay) }
        }
    }

    private func clearWorker() {
        state.withLock { (s: inout State) in
            s.worker = nil
        }
    }

    private func runWorker(initialDelay: TimeInterval) async {
        let wait: TimeInterval = state.withLock { (s: inout State) in
            let remaining = s.nextAttemptAt.map { $0.timeIntervalSince(clock.now) } ?? 0
            return max(initialDelay, remaining, 0)
        }
        do {
            try await clock.sleep(seconds: wait)
        } catch {
            clearWorker()
            return
        }
        guard !Task.isCancelled else {
            clearWorker()
            return
        }
        let done = await flushes.run { [self] in await self.drain() }
        clearWorker()
        if !done, !Task.isCancelled {
            schedule(after: 0)
        }
    }

    /// Sends batches until the queue is empty, a back-off starts, or the task is cancelled.
    private func drain() async -> Bool {
        while true {
            if Task.isCancelled { return false }
            let now = clock.now
            var discarded = 0
            let batch = change { s -> [QueuedEvent] in
                if s.isShutDown { return [] }
                if let at = s.nextAttemptAt, at > now { return [] }
                let cutoff = now.addingTimeInterval(-options.maxAge)
                discarded = delete(from: &s) { ($0.timestamp ?? now) < cutoff || !permits($0) }
                return Array(s.items.prefix(options.maxBatch))
            }
            if discarded > 0 {
                KyberwareLog.debug("discarded \(discarded) event(s) that are too old or not permitted anymore")
            }
            if batch.isEmpty {
                return state.current.items.isEmpty
            }
            do {
                try await sender(batch.map(\.event))
                remove(batch)
                state.withLock { (s: inout State) in
                    s.attempt = 0
                    s.nextAttemptAt = nil
                }
                KyberwareLog.debug("flushed \(batch.count) event(s)")
            } catch is CancellationError {
                return false
            } catch let error as KyberwareError where !error.isRetriable {
                KyberwareLog.warning("dropping \(batch.count) event(s): \(error.localizedDescription)")
                remove(batch)
            } catch {
                let retryAfter = (error as? KyberwareError)?.retryAfter
                let delay: TimeInterval = state.withLock { (s: inout State) in
                    s.attempt += 1
                    let computed = retryAfter ?? Self.backoffDelay(
                        attempt: s.attempt, base: options.baseBackoff, cap: options.maxBackoff, unitRandom: random.unitRandom())
                    s.nextAttemptAt = clock.now.addingTimeInterval(computed)
                    return computed
                }
                KyberwareLog.debug("flush failed (\(error.localizedDescription)); retry in \(Int(delay.rounded())) s")
                return false
            }
        }
    }

    private func remove(_ batch: [QueuedEvent]) {
        let ids = Set(batch.map(\.id))
        change { s in
            s.items.removeAll { ids.contains($0.id) }
            persist(&s)
        }
    }

    // MARK: - Persistence

    /// Changes the state under the lock, after it has read a file that could not be read until now. A failed write is
    /// logged after that, because an app can read the state of the SDK in its log sink.
    private func change<R>(_ body: (inout State) -> R) -> R {
        let (result, failure) = state.withLock { s -> (R, (any Error)?) in
            s.failure = nil
            if s.isUnread, let data = storage?.read(Self.fileName) { load(data, into: &s) }
            let result = body(&s)
            return (result, s.failure)
        }
        if let failure {
            KyberwareLog.warning("could not persist the event queue (\(Swift.type(of: failure)))")
        }
        return result
    }

    /// Removes events that must not stay in the file either.
    /// - Returns: How many there were.
    private func delete(from s: inout State, where predicate: (KyberwareEvent) -> Bool) -> Int {
        let before = s.items.count
        s.items.removeAll { predicate($0.event) }
        // A file that cannot be replaced still has these events.
        if s.items.count != before, !persist(&s), !s.isUnread { storage?.remove(Self.fileName) }
        return before - s.items.count
    }

    /// Writes the events through, unless the file belongs to a new queue.
    /// - Returns: `false` when the file could not be written and still has the previous events.
    @discardableResult
    private func persist(_ s: inout State) -> Bool {
        guard let storage, s.ownsFile else { return true }
        if s.items.isEmpty {
            if !s.isUnread { storage.remove(Self.fileName) }
            return true
        }
        do {
            try storage.write(try KyberwareAPI.makeEncoder().encode(s.items), to: Self.fileName)
            s.isUnread = false
            return true
        } catch {
            s.failure = error
            return false
        }
    }

    /// Puts the events of the file before the new ones.
    private func load(_ data: Data, into s: inout State) {
        s.isUnread = false
        guard let decoded = try? KyberwareAPI.makeDecoder().decode([FailableDecodable<QueuedEvent>].self, from: data) else {
            if s.ownsFile { storage?.remove(Self.fileName) }
            return
        }
        let now = clock.now
        let cutoff = now.addingTimeInterval(-options.maxAge)
        let stored = decoded.compactMap(\.value).filter { ($0.event.timestamp ?? now) >= cutoff }
        let hasNew = !s.items.isEmpty
        s.items = Array((stored + s.items).suffix(options.maxSize))
        if hasNew { persist(&s) }
    }
}

/// Serialises flushes: a flush requested while one is running joins it instead of racing it.
actor FlushCoordinator {
    private var current: Task<Bool, Never>?

    /// Runs `body`, or returns the result of the flush already in progress.
    func run(_ body: @escaping @Sendable () async -> Bool) async -> Bool {
        if let current {
            return await current.value
        }
        let task = Task { await body() }
        current = task
        let result = await task.value
        current = nil
        return result
    }
}
