# Kyberware iOS SDK

The iOS SDK for [Kyberware](../../README.md), the self-hosted deep-linking and attribution service.
It does three things:
- asks once after an install which link brought the user in;
- reports Universal Link opens;
- batches events.

MIT-licensed. Version `1.0.0-a3`, an alpha. iOS 15 or later, Swift 6.

Xcode 16.4 or later builds the package. The App Store accepts only apps that are built with the iOS 26 SDK or later,
so use Xcode 26 or later for your releases.

## Install

Add the package with Swift Package Manager. In Xcode use **File › Add Package Dependencies…** with
the repository URL and the rule **Exact Version**, or in `Package.swift`:

```swift
.package(url: "https://github.com/MAGORS-organisation/Kyberware.NET", exact: "1.0.0-a3"),
```

Then add the product to your target:

```swift
.product(name: "KyberwareSDK", package: "Kyberware.NET"),
```

The manifest at the repository root builds only the SDK from `sdk/ios`.

Until `1.0.0`, always use `exact:`. Swift Package Manager sorts `1.0.0-RC1` before `1.0.0-b1`, so a
range never gives you the release candidate, and `from: "1.0.0-RC1"` gives you a beta.

## Use

Configure the SDK once at launch:

```swift
import KyberwareSDK

try Kyberware.configure(KyberwareConfig(
    endpoint: URL(string: "https://go.example.com")!,   // the host that routes /v1/* to Kyberware's control plane
    sdkKey: "kybsdk_…",
    linkHosts: ["go.example.com"],   // exactly the hosts of your applinks: entitlement
    consent: .denied(),              // until the user decides
    deferredStrategies: .deterministic))
```

If iOS can start your app before the first unlock after a restart of the device, for example for a VoIP
push, call `configure` again in `applicationProtectedDataDidBecomeAvailable(_:)`. Before the unlock,
nobody can read the installation ID and the stored consent decision, so the SDK permits nothing that
needs a consent. Until you call `configure` again, `resolve()` throws `installIdUnavailable`, and the
events wait.

If an app extension uses the SDK too, give it a `storageNamespace` of its own. With the same one and a
shared Keychain group, the app and the extension replace the installation ID of each other.

Report Universal Link opens and route on the URL the SDK hands back:

```swift
.onOpenURL { url in
    guard let kyberware = try? Kyberware.shared, let routed = kyberware.handle(url: url) else { return }
    router.route(routed)
}
```

After the first launch, ask which link brought the user in. The answer is stored and returned on
every later call without a request, so check whether you have already acted on it, or the app will
route to the same screen on every launch:

```swift
let kyberware = try Kyberware.shared
let alreadyDelivered = kyberware.deferredLink?.matched == true
let link = try await kyberware.resolve()
if !alreadyDelivered, link.isDeterministic, let path = link.link?.deeplinkPath {
    // Route to path. Check it against an allowlist of your own screens first.
}
```

When the user withdraws the attribution consent and agrees again, the SDK gives the same match one more
time, and `deferredLink` is `nil` before it. If your app must not act two times on one match, keep this
check and add a note of your own, as the [sample app](Sample) does. The note alone is not enough: after
an update from an older SDK, the match is stored, but there is no note.

A match needs two things:
- the tenant in consent mode `full`, and no stricter consent mode on the domain of the link;
- the user's attribution consent on the click (the interstitial asks for it) and in the app.

Otherwise `resolve()` answers without a match. Call it again after the user agrees in the app.

### Deferred deep linking on iOS

iOS gives an app no install referrer, so the deterministic match uses a **claim code**:
1. Kyberware's interstitial page shows the user a six-character code before they go to the App Store.
2. After the install, your app asks the user for the attribution consent, and passes the decision to
   `setConsent(_:)`. Without this consent, the SDK does not send the code.
3. Your app asks the user for that code and passes it on: `resolve(claimCode: code)`.

A code is accepted once. A user who signs in can also be matched through a login hint
(`resolve(loginKey:)`) that the web SDK recorded before the install.

Probabilistic matching is off by default. It is enabled through `deferredStrategies` and runs only
after the user has given attribution consent.

### Universal Links

1. Register the app with `kyberware apps add ios <bundle-id> --team-id <team-id>`. Kyberware then
   publishes `/.well-known/apple-app-site-association` on your link domain.
2. Add `applinks:go.example.com` to the app's Associated Domains entitlement.

Apple fetches that file only over HTTPS with a publicly trusted certificate.

## Privacy

The [consent rules](../../docs/sdk-consent.md) are the same in each SDK. They say what the SDK stores, sends,
and deletes when the user gives or withdraws a consent.

- **Consent:** pass each decision of the user to `setConsent(_:)`. When this call returns, the data of a
  withdrawn consent is deleted on the device.
- **Events:** every event other than `link_open` is dropped until analytics consent is given. When the
  user withdraws this consent, the SDK deletes the events that it has not sent yet. This is the default;
  `gateEventsOnAnalyticsConsent: false` turns it off.
- **Universal Link opens:** a `link_open` is reported whatever the consent state, also after a refusal,
  as a first-party measurement of your own link. The server records it as a direct open, unless the
  consent mode of the tenant or of the domain of the link is `off`.
- **Installation ID:** `configure` creates a random installation ID and keeps it in the Keychain,
  whatever the consent state. The SDK sends this ID with its requests.
- **Attribution:** without attribution consent, a resolve is answered without a match, also when the
  server has one. It sends the installation ID, the platform, the versions of the app and of iOS, and
  the consent decision. It does not send a claim code or a login key that you pass. When the user
  withdraws this consent, the SDK deletes the stored match.
- **Nothing before consent:** if you need the consent of the user for the installation ID or for
  `link_open`, call `configure` only after the user agrees, and not at all after a refusal. Until then,
  the SDK stores nothing and sends nothing, and `Kyberware.shared` throws `notConfigured`. Route the
  Universal Links yourself for that time. When the user withdraws this consent, call
  `Kyberware.deleteLocalData()`: it stops the SDK and deletes everything that it keeps on the device,
  also the installation ID in the Keychain. If you set a `storageNamespace`, pass it to this call. An
  instance from before this call stays stopped. It drops each event and does not record a decision, so
  use the one that the next `configure` returns.
- **Consent mode of the tenant:** it decides what the server stores, and whether the server matches an
  installation to a click. It does not limit what the app sends. In `off`, the server stores nothing that
  the app sends, except the installation ID in its rate limits, for one hour at most by default. In the
  other modes, it stores the installation ID, the platform, the app version and the events.
- **Device signals:** attached only when probabilistic matching is enabled and attribution consent
  was given.
- **Privacy manifest:** the package ships `PrivacyInfo.xcprivacy`.

The [sample app](Sample) shows the complete flow.

## Develop

Build and test on macOS with Xcode, against an iOS Simulator, the way
[`.github/workflows/sdk-ios.yml`](../../.github/workflows/sdk-ios.yml) does:

```sh
cd sdk/ios
xcodebuild build -scheme KyberwareSDK -destination 'generic/platform=iOS Simulator'
```

The workflow builds the package with Xcode 16.4 and with Xcode 26.3, and runs the tests with Xcode 26.3 on a simulator;
see it for the exact destination. It also builds [Consumer](Consumer), a package that gets the SDK by a version tag and
uses each public name.
