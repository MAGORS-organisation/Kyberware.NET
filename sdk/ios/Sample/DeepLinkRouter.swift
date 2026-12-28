import Combine
import Foundation
import KyberwareSDK

/// Turns a URL or a deferred link path into a screen — and nothing that is not on the
/// allowlist below becomes anything.
///
/// A link path comes from outside the app: from a URL anyone can craft, or from a short link whose
/// path a person typed into the CLI client. It is validated against a fixed set of shapes and
/// otherwise dropped; it is never interpolated into a query, a file path or a web view URL.
@MainActor
final class DeepLinkRouter: ObservableObject {
    /// Where the app navigated to.
    enum Destination: Equatable {
        case home
        case promo(slug: String)
        case product(id: String)
    }

    /// The current screen.
    @Published private(set) var destination: Destination = .home

    /// A probabilistic hint from the engine, shown as a suggestion and never auto-navigated.
    @Published private(set) var suggestedPromo: String?

    /// The outcome of the deferred resolve, for the demo screen.
    @Published private(set) var resolveSummary = "not resolved yet"

    /// Slugs and identifiers: letters, digits, `-` and `_`, 1 to 64 characters.
    private static let token = try! NSRegularExpression(pattern: "^[A-Za-z0-9_-]{1,64}$")

    /// The note that the app acted on the match of this installation. It has no click identifier, so it can stay after the
    /// user withdraws the consent. An app that uses `UserDefaults` declares it in its privacy manifest.
    private static let matchHandledKey = "kyberware_match_handled"

    /// Hosts the sample application trusts for incoming Universal Links.
    private static let allowedHosts: [String] = ["link.example.com"]

    /// Routes an https URL on an allowed host. Anything else goes home.
    func route(_ url: URL) {
        guard let scheme = url.scheme?.lowercased(), scheme == "https",
              let host = url.host,
              KyberwareLinkPolicy.matches(host: host, patterns: Self.allowedHosts)
        else {
            destination = .home
            return
        }
        route(path: url.path)
    }

    /// Resolves a Universal Link short URL through `POST /v1/resolve-link`, falling back to the
    /// URL's own path when offline or unmatched.
    func route(universalLink url: URL) async {
        guard let scheme = url.scheme?.lowercased(), scheme == "https",
              let host = url.host,
              KyberwareLinkPolicy.matches(host: host, patterns: Self.allowedHosts)
        else {
            destination = .home
            return
        }
        if let kyberware = try? Kyberware.shared,
           let resolved = try? await kyberware.resolveLink(url),
           resolved.matched,
           let path = resolved.deeplinkPath
        {
            route(path: path)
            return
        }
        route(path: url.path)
    }

    /// Routes a path such as `/promo/autumn` or `/p/42`. Anything else goes home.
    func route(path: String) {
        let parts = path.split(separator: "/", omittingEmptySubsequences: true).map(String.init)
        switch parts.count {
        case 2 where parts[0] == "promo" && Self.isToken(parts[1]):
            destination = .promo(slug: parts[1])
        case 2 where parts[0] == "p" && Self.isToken(parts[1]):
            destination = .product(id: parts[1])
        default:
            destination = .home
        }
    }

    /// The once-per-installation resolve. Safe to call on every launch: after the first one the
    /// SDK answers from its persisted state without a request. Call it again when the user gives the
    /// attribution consent: the answer from before has no match. A match comes back on every launch,
    /// and also after the user withdraws the consent and agrees again, so the app keeps a note.
    func resolveDeferredLinkIfNeeded() async {
        guard let kyberware = try? Kyberware.shared else { return }
        // An earlier start acted on a match that is stored already. With an SDK before 1.0.0-b1, it left no note.
        let isStored = kyberware.deferredLink?.matched == true
        do {
            let link = try await kyberware.resolve()
            if link.matched, isStored || UserDefaults.standard.bool(forKey: Self.matchHandledKey) {
                UserDefaults.standard.set(true, forKey: Self.matchHandledKey)
                resolveSummary = "matched=\(link.matched) type=\(link.matchType.rawValue) (already routed)"
            } else {
                apply(link)
            }
        } catch {
            // No connectivity on first launch, or the engine refused. The app continues with
            // its normal onboarding; nothing about this is user-facing.
            resolveSummary = "resolve failed: \(error.localizedDescription)"
        }
    }

    /// Submits the code the user typed from the interstitial page.
    func submit(claimCode: String) async {
        guard let kyberware = try? Kyberware.shared else { return }
        do {
            apply(try await kyberware.submitClaimCode(claimCode))
        } catch KyberwareError.claimCodeMalformed {
            resolveSummary = "that is not a six-character code"
        } catch KyberwareError.claimCodeRejected(let reason, let canReissue) {
            resolveSummary = "code refused (\(reason.rawValue))" + (canReissue ? " — open the link again for a new one" : "")
        } catch {
            resolveSummary = "claim failed: \(error.localizedDescription)"
        }
    }

    private func apply(_ link: DeferredLink) {
        resolveSummary = "matched=\(link.matched) type=\(link.matchType.rawValue) confidence=\(link.confidence)"
        guard link.matched, let path = link.deeplinkPath else { return }
        UserDefaults.standard.set(true, forKey: Self.matchHandledKey)
        // With a direct open, the app has opened the screen of this link already. An installation keeps its first match, so
        // a claim code can get this answer too.
        guard link.matchType != .directOpen else { return }
        if link.isDeterministic {
            route(path: path)
        } else if link.isProbabilisticHint, let slug = Self.promoSlug(in: path) {
            // A statistical match is a suggestion, never a certainty.
            suggestedPromo = slug
        }
    }

    private static func promoSlug(in path: String) -> String? {
        let parts = path.split(separator: "/", omittingEmptySubsequences: true).map(String.init)
        guard parts.count == 2, parts[0] == "promo", isToken(parts[1]) else { return nil }
        return parts[1]
    }

    private static func isToken(_ value: String) -> Bool {
        let range = NSRange(value.startIndex..., in: value)
        return token.firstMatch(in: value, range: range) != nil
    }
}
