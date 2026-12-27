import Foundation

/// The SDK's on-device files: `<Application Support>/KyberwareSDK/<namespace>/`.
///
/// Files rather than `UserDefaults`, on purpose. `UserDefaults` is a required-reason API
/// (`NSPrivacyAccessedAPICategoryUserDefaults`), and touching it here would oblige every
/// integrator to carry the declaration. Plain file reads and writes are not on Apple's list,
/// and the SDK never reads file timestamps (`NSPrivacyAccessedAPICategoryFileTimestamp`), so the
/// package's privacy manifest declares no accessed API at all.
///
/// The directory is excluded from backups: its contents describe one installation on one device,
/// and restoring them onto another device would only produce an installation the engine has
/// never seen.
struct KyberwareStorage: Sendable {
    /// Directory every file of this namespace lives in.
    let directory: URL

    /// Writes one file atomically. A test puts a full disk in its place.
    var writer: @Sendable (Data, URL) throws -> Void = { data, file in
        var options: Data.WritingOptions = [.atomic]
        #if os(iOS) || os(tvOS) || os(watchOS) || os(visionOS)
        options.insert(.completeFileProtectionUntilFirstUserAuthentication)
        #endif
        try data.write(to: file, options: options)
    }

    /// Reads one file, or returns `nil`. A test puts a device before its first unlock in its place.
    var reader: @Sendable (URL) -> Data? = { try? Data(contentsOf: $0) }

    /// The production location for a namespace, or `nil` when the container is unavailable —
    /// the SDK then keeps its state in memory for the lifetime of the process.
    static func standard(namespace: String) -> KyberwareStorage? {
        guard let storage = location(namespace: namespace) else {
            KyberwareLog.warning("no Application Support directory; SDK state will not persist")
            return nil
        }
        do {
            try storage.prepare(root: storage.directory.deletingLastPathComponent())
        } catch {
            KyberwareLog.warning("could not create the SDK state directory; state will not persist")
            return nil
        }
        return storage
    }

    /// The production location for a namespace. Creates nothing.
    static func location(namespace: String) -> KyberwareStorage? {
        guard let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first else { return nil }
        return KyberwareStorage(
            directory: base
                .appendingPathComponent("KyberwareSDK", isDirectory: true)
                .appendingPathComponent(namespace, isDirectory: true))
    }

    /// Creates the directory tree and marks it as not to be backed up.
    private func prepare(root: URL) throws {
        var attributes: [FileAttributeKey: Any] = [:]
        #if os(iOS) || os(tvOS) || os(watchOS) || os(visionOS)
        // Readable after the first unlock following a reboot, so a background flush can read
        // the queue; never readable while the device has not been unlocked at all.
        attributes[.protectionKey] = FileProtectionType.completeUntilFirstUserAuthentication
        #endif
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true, attributes: attributes)

        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        var mutableRoot = root
        try? mutableRoot.setResourceValues(values)
    }

    /// Reads a file, or `nil` when it does not exist or cannot be read.
    func read(_ name: String) -> Data? {
        reader(directory.appendingPathComponent(name, isDirectory: false))
    }

    /// Writes a file atomically.
    func write(_ data: Data, to name: String) throws {
        try writer(data, directory.appendingPathComponent(name, isDirectory: false))
    }

    /// Whether a file exists.
    func exists(_ name: String) -> Bool {
        FileManager.default.fileExists(atPath: directory.appendingPathComponent(name, isDirectory: false).path)
    }

    /// Deletes the directory with every file. The install marker goes first: when the process ends in the middle, the
    /// next start finds no marker and deletes the rest.
    /// - Returns: `false` when something is left.
    func removeAll() -> Bool {
        remove(StateStore.fileName)
        try? FileManager.default.removeItem(at: directory)
        return !FileManager.default.fileExists(atPath: directory.path)
    }

    /// Deletes the content of a file but not the file. This needs no space on the disk.
    func empty(_ name: String) {
        do {
            let file = try FileHandle(forWritingTo: directory.appendingPathComponent(name, isDirectory: false))
            defer { try? file.close() }
            try file.truncate(atOffset: 0)
        } catch {
            remove(name)
        }
    }

    /// Deletes a file, ignoring a missing one.
    func remove(_ name: String) {
        try? FileManager.default.removeItem(at: directory.appendingPathComponent(name, isDirectory: false))
    }
}

/// Decodes one element of an array, yielding `nil` instead of failing the whole array.
struct FailableDecodable<Value: Decodable>: Decodable {
    /// The element, or `nil` when it could not be decoded.
    let value: Value?

    init(from decoder: Decoder) throws {
        value = try? Value(from: decoder)
    }
}
