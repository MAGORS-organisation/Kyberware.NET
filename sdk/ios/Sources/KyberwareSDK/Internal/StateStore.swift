import Foundation

/// The little that must survive relaunches and app updates: whether this installation has
/// already called `POST /v1/resolve`, and what the engine answered.
struct PersistedState: Codable, Sendable, Equatable {
    /// Layout version of the file.
    var schema: Int = 1
    /// The engine's once-per-installation answer, when it has been obtained.
    var deferredLink: DeferredLink?
    /// When ``deferredLink`` was obtained.
    var resolvedAt: Date?
    /// Whether the `first_open` event has been queued for this installation.
    var firstOpenTracked: Bool = false
    /// The last consent explicitly recorded by the host app.
    var consent: KyberwareConsent?

    private enum CodingKeys: String, CodingKey {
        case schema
        case deferredLink = "deferred_link"
        case resolvedAt = "resolved_at"
        case firstOpenTracked = "first_open_tracked"
        case consent
    }

    /// An empty state.
    init() {}

    /// Forgets the answer, so the next resolve asks the engine again.
    mutating func forgetAnswer() {
        deferredLink = nil
        resolvedAt = nil
    }

    /// Forgets what the attribution consent permitted: a match. An answer without a match stays, because it names no
    /// click, and without it the next resolve would send one more request.
    mutating func forgetMatch() {
        if deferredLink?.matched == true { forgetAnswer() }
    }

    /// Decodes leniently; a corrupt member is treated as absent.
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        schema = (try? c.decodeIfPresent(Int.self, forKey: .schema)) ?? nil ?? 1
        deferredLink = (try? c.decodeIfPresent(DeferredLink.self, forKey: .deferredLink)) ?? nil
        if let raw = (try? c.decodeIfPresent(String.self, forKey: .resolvedAt)) ?? nil {
            resolvedAt = KyberwareWireDate.date(from: raw)
        }
        firstOpenTracked = (try? c.decodeIfPresent(Bool.self, forKey: .firstOpenTracked)) ?? nil ?? false
        consent = (try? c.decodeIfPresent(KyberwareConsent.self, forKey: .consent)) ?? nil
    }

    func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(schema, forKey: .schema)
        try c.encodeIfPresent(deferredLink, forKey: .deferredLink)
        if let resolvedAt {
            try c.encode(KyberwareWireDate.string(from: resolvedAt), forKey: .resolvedAt)
        }
        try c.encode(firstOpenTracked, forKey: .firstOpenTracked)
        try c.encodeIfPresent(consent, forKey: .consent)
    }
}

/// Owner of ``PersistedState``: in memory behind a lock, mirrored to `state.json`.
///
/// The presence of the file doubles as the "this app has run before" marker that
/// ``InstallIdStore`` uses to tell an update (file present, Keychain item present) from a
/// reinstall (file gone, Keychain item still there).
final class StateStore: Sendable {
    /// File name inside the storage directory.
    static let fileName = "state.json"

    private struct State {
        var value: PersistedState
        var isClosed = false
    }

    private let storage: KyberwareStorage?
    private let state: Locked<State>
    private let existedAtLaunch: Bool

    /// Loads the state from `storage`, or starts empty.
    init(storage: KyberwareStorage?) {
        self.storage = storage
        let existed = storage?.exists(Self.fileName) ?? false
        self.existedAtLaunch = existed
        var loaded = PersistedState()
        if existed, let data = storage?.read(Self.fileName),
           let decoded = try? KyberwareAPI.makeDecoder().decode(PersistedState.self, from: data)
        {
            loaded = decoded
        }
        self.state = Locked(State(value: loaded))
    }

    /// Snapshot of the current state.
    var current: PersistedState {
        state.current.value
    }

    /// The persisted resolve result, if any.
    var deferredLink: DeferredLink? {
        state.current.value.deferredLink
    }

    /// Reads the state while nothing can change it.
    func read<R>(_ body: (PersistedState) -> R) -> R {
        state.withLock { body($0.value) }
    }

    /// Mutates the state and writes it through.
    /// - Returns: `false` when the file could not be written, for example on a full disk. It then still has the old
    ///   state, and the next process reads the file.
    @discardableResult
    func update(_ body: (inout PersistedState) -> Void) -> Bool {
        report(state.withLock { s in
            body(&s.value)
            return save(s)
        })
    }

    /// Deletes a file that could not be written, and tries once more, because there can be room for it now.
    /// - Returns: `false` when there is no file.
    func replaceFile() -> Bool {
        report(state.withLock { s in
            if !s.isClosed { storage?.remove(Self.fileName) }
            return save(s)
        })
    }

    /// Replaces the state with an empty one and writes it through, which also creates the
    /// install marker.
    func reset() {
        update { $0 = PersistedState() }
    }

    /// Forgets everything and writes nothing anymore. Used before the files are deleted.
    func close() {
        state.withLock { $0 = State(value: PersistedState(), isClosed: true) }
    }

    /// - Returns: Why the file could not be written, or `nil`.
    private func save(_ s: State) -> (any Error)? {
        guard let storage, !s.isClosed else { return nil }
        do {
            try storage.write(try KyberwareAPI.makeEncoder().encode(s.value), to: Self.fileName)
            return nil
        } catch {
            return error
        }
    }

    /// Logs a failure outside of the lock, because an app can read the state of the SDK in its log sink.
    /// - Returns: `true` when there is none.
    private func report(_ failure: (any Error)?) -> Bool {
        guard let failure else { return true }
        KyberwareLog.warning("could not persist SDK state (\(Swift.type(of: failure)))")
        return false
    }
}

extension StateStore: InstallMarker {
    var isAvailable: Bool {
        storage != nil
    }

    func exists() -> Bool {
        existedAtLaunch
    }

    func write() {
        reset()
    }
}
