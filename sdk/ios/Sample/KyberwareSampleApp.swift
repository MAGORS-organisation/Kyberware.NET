import Foundation
import SwiftUI
import KyberwareSDK

/// The smallest complete integration: configure once, resolve once, route every open.
///
/// Add this file, `ContentView.swift` and `DeepLinkRouter.swift` to an iOS app target that
/// depends on the `KyberwareSDK` package (Xcode: Add Package Dependencies, Add Local, `sdk/ios`).
/// This file declares `@main`, so remove or merge the target's own `App`. Then:
///
/// 1. Register the app with the CLI client:
///    `kyberware apps add ios <bundle-id> --team-id <team-id> --domain <your link host>`.
///    The edge then serves `/.well-known/apple-app-site-association` on that host;
///    until Apple's CDN has fetched it, taps open Safari instead of the app.
/// 2. Signing & Capabilities, + Capability, Associated Domains: add `applinks:<your link host>`
///    (here `applinks:link.example.com`). `applinks:<host>?mode=developer` bypasses Apple's CDN
///    during development and must be removed before App Store submission.
/// 3. Below, replace the endpoint with your `kyberware-control` host, `kybsdk_replace_me` with the
///    app's publishable SDK key (`kyberware apps sdk-keys create ios:<bundle-id>`), and list
///    the hosts of your short links in `linkHosts`. Do not add your other `applinks:` hosts, for
///    example the one of your website: the SDK reports each link on these hosts without a consent.
@main
struct KyberwareSampleApp: App {
    @StateObject private var router = DeepLinkRouter()

    init() {
        do {
            try Kyberware.configure(KyberwareConfig(
                endpoint: URL(string: "https://link.example.com")!,
                sdkKey: "kybsdk_replace_me",
                // The hosts of your short links. Only https URLs on these hosts are reported as
                // link_open; everything else is returned unreported.
                linkHosts: ["link.example.com"],
                // Consent starts denied. Give each decision of the user to `setConsent(_:)`.
                consent: .denied(),
                // The SDK sends no device signals. To send them for the probabilistic match, use this line:
                // deferredStrategies: [.claimCode, .login, .probabilistic]
                deferredStrategies: .deterministic,
                logLevel: .info))
        } catch {
            // A configuration error is a programming error; surface it during development.
            assertionFailure("KyberwareSDK configuration failed: \(error)")
        }
    }

    var body: some Scene {
        WindowGroup {
            ContentView()
                .environmentObject(router)
                // Universal Links and custom-scheme URLs both arrive here. The SDK reports the
                // link_open for its own hosts and hands the URL back for routing.
                .onOpenURL { url in
                    guard let kyberware = try? Kyberware.shared, let routed = kyberware.handle(url: url) else { return }
                    Task { await router.route(universalLink: routed) }
                }
                // First launch after install: ask the engine once which link led here.
                .task {
                    await router.resolveDeferredLinkIfNeeded()
                }
        }
    }
}
