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
    /// Whether the attribution consent has been in force since the request of ``deferredLink``. `1.0.0-a1` to
    /// `1.0.0-a3` did not note this.
    var hadConsent: Bool?
    /// Whether the `first_open` event has been queued for this installation.
    var firstOpenTracked: Bool = false
    /// The last consent explicitly recorded by the host app.
    var consent: KyberwareConsent?

    private enum CodingKeys: String, CodingKey {
        case schema
        case deferredLink = "deferred_link"
        case resolvedAt = "resolved_at"
        case hadConsent = "had_consent"
        case firstOpenTracked = "first_open_tracked"
        case consent
    }

    /// An empty state.
    init() {}

    /// Forgets the answer, so the next resolve asks the engine again.
    mutating func forgetAnswer() {
        deferredLink = nil
        resolvedAt = nil
        hadConsent = nil
    }

    /// Forgets an answer that does not agree with the attribution consent, at a start and with each decision.
    ///
    /// * Without it, a match goes. An answer without a match stays, because it names no click, and without it the next
    ///   resolve would send one more request.
    /// * With it, an answer from a time without it goes: the engine could not link a click then, not because there was
    ///   none.
    mutating func applyConsent(attribution isGiven: Bool) {
        guard let answer = deferredLink else { return }
        if !isGiven {
            hadConsent = false
            if answer.matched { forgetAnswer() }
        } else if !(hadConsent ?? (answer.matched || answer.isFinal)) {
            // Without the note, a final answer needs no new question: the engine had the consent, or the time for a
            // match was over.
            forgetAnswer()
        }
    }

    /// Decodes leniently; a corrupt member is treated as absent.
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        schema = (try? c.decodeIfPresent(Int.self, forKey: .schema)) ?? nil ?? 1
        deferredLink = (try? c.decodeIfPresent(DeferredLink.self, forKey: .deferredLink)) ?? nil
        if let raw = (try? c.decodeIfPresent(String.self, forKey: .resolvedAt)) ?? nil {
            resolvedAt = KyberwareWireDate.date(from: raw)
        }
        hadConsent = (try? c.decodeIfPresent(Bool.self, forKey: .hadConsent)) ?? nil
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
        try c.encodeIfPresent(hadConsent, forKey: .hadConsent)
        try c.encode(firstOpenTracked, forKey: .firstOpenTracked)
        try c.encodeIfPresent(consent, forKey: .consent)
    }
}

/// Owner of ``PersistedState``: in memory behind a lock, mirrored to `state.json`.
///
/// The presence of the file doubles as the "this app has run before" marker that
/// ``InstallIdStore`` uses to tell an update (file present, Keychain item present) from a
/// reinstall (file gone, Keychain item still there).
///
/// iOS can start an app before the first unlock after a restart of the device, for example for a VoIP push. The file
/// then exists, but nobody can read or write it. So each access first reads a file that could not be read until now, and
/// the SDK never writes an empty state over the stored one.
final class StateStore: Sendable {
    /// File name inside the storage directory.
    static let fileName = "state.json"

    private struct State {
        var value = PersistedState()
        /// The file exists, but it could not be read yet. ``value`` has only what came since the start.
        var isUnread = false
        var isClosed = false
        /// See ``begin(_:)``.
        var decide: (@Sendable (PersistedState) -> Bool)?
        /// Why the file could not be written. ``access(_:)`` logs it.
        var failure: (any Error)?
    }

    private let storage: KyberwareStorage?
    private let state: Locked<State>
    private let existedAtLaunch: Bool

    /// Starts with the state in `storage`, or empty.
    init(storage: KyberwareStorage?) {
        self.storage = storage
        let existed = storage?.exists(Self.fileName) ?? false
        self.existedAtLaunch = existed
        self.state = Locked(State(isUnread: existed))
    }

    /// `false` while the file exists, but nobody can read it.
    var isReadable: Bool {
        access { !$0.isUnread }
    }

    /// Snapshot of the current state.
    var current: PersistedState {
        access { $0.value }
    }

    /// The persisted resolve result, if any.
    var deferredLink: DeferredLink? {
        access { $0.value.deferredLink }
    }

    /// Puts a decision in force: now, or as soon as the file can be read. An answer that does not agree with it goes,
    /// because the app can give a decision only in its configuration, and then nothing else reports the change. When
    /// everything agrees, this writes no file: the file is also the install marker.
    /// - Parameter decide: Takes the decision from the stored state. Returns whether it permits the attribution.
    func begin(_ decide: @escaping @Sendable (PersistedState) -> Bool) {
        // A file that can be read only now must not meet the decision of an earlier instance.
        state.withLock { $0.decide = decide }
        access { s in
            if !s.isUnread { applyDecision(&s, stored: s.value) }
        }
    }

    /// Mutates the state and writes it through.
    /// - Returns: `false` when the file could not be written, for example on a full disk. It then still has the old
    ///   state, and the next process reads the file.
    @discardableResult
    func update(_ body: (inout PersistedState) -> Void) -> Bool {
        access { s in
            body(&s.value)
            return save(&s)
        }
    }

    /// Empties a file that could not be written, and tries once more, because there can be room for it now. The empty
    /// file reads as an empty state, and it stays as the install marker.
    /// - Returns: `false` when the state is not in the file.
    func replaceFile() -> Bool {
        access { s in
            if !s.isClosed { storage?.empty(Self.fileName) }
            return save(&s)
        }
    }

    /// Forgets everything and writes nothing anymore. Used before the files are deleted.
    func close() {
        state.withLock { $0 = State(isClosed: true) }
    }

    /// Runs `body` under the lock, after it has read a file that could not be read until now. A failed write is logged
    /// after that, because an app can read the state of the SDK in its log sink.
    private func access<R>(_ body: (inout State) -> R) -> R {
        let (result, failure) = state.withLock { s -> (R, (any Error)?) in
            s.failure = nil
            if s.isUnread, let data = storage?.read(Self.fileName) { load(data, into: &s) }
            let result = body(&s)
            return (result, s.failure)
        }
        if let failure {
            KyberwareLog.warning("could not persist SDK state (\(Swift.type(of: failure)))")
        }
        return result
    }

    private func load(_ data: Data, into s: inout State) {
        let stored = (try? KyberwareAPI.makeDecoder().decode(PersistedState.self, from: data)) ?? PersistedState()
        // A decision that the app gave in the meantime is newer than the stored one.
        let decision = s.value.consent ?? stored.consent
        s.value = stored
        s.value.consent = decision
        s.isUnread = false
        applyDecision(&s, stored: stored)
    }

    private func applyDecision(_ s: inout State, stored: PersistedState) {
        let isPermitted = s.decide?(s.value)
        if let isPermitted { s.value.applyConsent(attribution: isPermitted) }
        guard s.value != stored, !save(&s) else { return }
        // On a full disk, the file still has the match that must go. A stored decision is worth more than that: with it,
        // no later start gives the match out, and the next write that works removes it.
        guard isPermitted == false, s.value.consent == nil else { return }
        storage?.empty(Self.fileName)
        s.failure = nil
        save(&s)
    }

    /// Before the first unlock, this fails, as reading does. A file that nobody can read for a different reason is damaged,
    /// and this replaces it.
    /// - Returns: `false` when the file could not be written.
    @discardableResult
    private func save(_ s: inout State) -> Bool {
        guard let storage, !s.isClosed else { return true }
        do {
            try storage.write(try KyberwareAPI.makeEncoder().encode(s.value), to: Self.fileName)
            s.isUnread = false
            return true
        } catch {
            s.failure = error
            return false
        }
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
        update { s in
            // A new installation has nothing but the decision that the app gave before the Keychain could be used.
            let decision = s.consent
            s = PersistedState()
            s.consent = decision
        }
    }
}
