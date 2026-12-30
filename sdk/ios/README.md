# Kyberware iOS SDK

**Audience:** developers of iOS apps. You do not need experience with Kyberware.
**Purpose:** this guide says how to add the SDK to an app, how to use it, and how to remove it.

License: MIT. Version `1.0.0-a3`, an alpha.

[Kyberware](../../README.md) is a self-hosted engine for deep links and attribution. It makes short links on your own
domain, for example `https://go.example.com/aB3xK9pQ`. The SDK connects your app with these links:

- **Deep link:** a short link opens the installed app. The SDK reports this, and it gives your app the path of the
  screen.
- **Deferred deep link:** a user without the app opens a short link and installs the app. The SDK then finds the short
  link, and your app can open the same screen. On iOS, the user types a claim code for this.
- **Events:** your app reports sessions, conversions, and events of its own. The SDK sends them in batches.

The SDK sends its requests to the control plane, the part of Kyberware with the API. The
[glossary](../../docs/glossary.md) defines the terms. The [sample app](Sample) shows these three parts and the consent.

## Prerequisites

**Your build:**

- iOS 15 or later as the deployment target.
- Xcode 16.4 or later (Swift 6). The App Store accepts only apps that use the iOS 26 SDK or later. Thus use Xcode 26 or
  later for your releases.

**Kyberware:**

- **Custom domain:** the host of your short links, for example `go.example.com`. It must have a publicly trusted
  certificate. Without one, iOS does not open your app with a short link.
- **Endpoint:** the host that sends `/v1/*` to the control plane, for example `https://go.example.com`. With Docker
  Compose and with the default values of the Helm chart, it is the custom domain. With `values-production.yaml`, it is
  the host in `ingress.controlHost`.
- **Access:** the [CLI client](../../docs/cli.md) and an API key with the role `admin`. If you do not have them, give
  the steps below to the administrator of Kyberware.

The endpoint must start with `https://`. Only loopback addresses, for example `localhost`, permit `http://`.

### Prepare Kyberware

1. Find the Team ID of your Apple developer account. It has 10 letters and digits (developer.apple.com › Membership).
2. Register the app: `kyberware apps add ios <bundle-id> --team-id <team-id> --store-id <store-id> --domain <host>`.
   `<store-id>` is the App Store ID (App Store Connect › App Information › Apple ID), and `<host>` is your custom
   domain.
3. Create an SDK key: `kyberware apps sdk-keys create ios:<bundle-id>`. Kyberware shows the key only one time.
4. If you need deferred deep links, run `kyberware workspace edit --consent-mode full`. This command needs the role
   `owner`, and it changes the consent mode of the whole tenant.
5. **Verification:** Run `kyberware domains verify <host>`. The check `Apple file` must say that the association file is
   present. With this file (`/.well-known/apple-app-site-association`), your domain permits your app to open its links.

## Install

Swift Package Manager gets the SDK from the repository of Kyberware. The manifest at the root of the repository builds
only the SDK.

> **NOTICE — Exact Version:** Until `1.0.0`, always use an exact version and no range. Swift Package Manager sorts
> `1.0.0-RC1` before `1.0.0-b1`. Thus a range never gives you the release candidate, and `from: "1.0.0-RC1"` gives you a
> beta.

**In Xcode:**

1. Choose **File › Add Package Dependencies…**.
2. Enter `https://github.com/MAGORS-organisation/Kyberware.NET`.
3. Choose the rule **Exact Version**, and enter the version of this guide.
4. Add the product `KyberwareSDK` to your app target.
5. Write `import KyberwareSDK` into a Swift file of your app.
6. **Verification:** Build your app. The build must end without an error.

**In `Package.swift`:**

1. Add the package to the dependencies:

   ```swift
   .package(url: "https://github.com/MAGORS-organisation/Kyberware.NET", exact: "1.0.0-a3"),
   ```

2. Add the product to your target:

   ```swift
   .product(name: "KyberwareSDK", package: "Kyberware.NET"),
   ```

3. Write `import KyberwareSDK` into a Swift file of this target.
4. **Verification:** Build the package. The build must end without an error.

## Start the SDK

`Kyberware.configure(_:)` starts the SDK. Call it at the start of your app, before each other call.

> **WARNING — Credential Security:** Each person can read a key in an app. With an API key (`kyberware_…`), this person
> has access to your tenant. Use only an SDK key (`kybsdk_…`) in the app.

> **CAUTION — Installation ID Without a Consent:** `configure(_:)` stores a random installation ID on the device, also
> after a refusal. If you need a consent for this ID, read [Start Only After a Consent](#start-only-after-a-consent)
> first.

1. Call `Kyberware.configure(_:)` in the `init()` of your app:

   ```swift
   import KyberwareSDK
   import SwiftUI

   @main
   struct ExampleApp: App {
       init() {
           do {
               try Kyberware.configure(KyberwareConfig(
                   endpoint: URL(string: "https://go.example.com")!,
                   sdkKey: "kybsdk_…",
                   linkHosts: ["go.example.com"],   // your custom domain
                   logLevel: .info))                // for your tests; the default is .warning
           } catch {
               assertionFailure("The configuration of Kyberware is not valid: \(error)")
           }
       }

       var body: some Scene {
           WindowGroup { ContentView() }
       }
   }
   ```

2. If iOS can start your app before the first unlock of the device, also call `configure(_:)` in
   `applicationProtectedDataDidBecomeAvailable(_:)`. An example is an app that gets VoIP pushes.
3. If an app extension uses the SDK too, give it a `storageNamespace` of its own.
4. **Verification:** Start the app from Xcode. The console must have a line with `KyberwareSDK` and `configured`.

Before the first unlock after a restart of the device, nobody can read the installation ID and the consent decision. The
SDK then permits nothing that needs a consent, `resolve()` throws `installIdUnavailable`, and the events wait for the
next `configure(_:)`. If an app and its extension share a Keychain group and a `storageNamespace`, each of them replaces
the installation ID of the other.

## Deep Links

When the app is on the device, iOS opens it directly with the short link. Kyberware gets no request, so only the SDK can
report this. The address of a short link does not name a screen. Thus your app asks the control plane for the path of
the screen with `resolveLink(_:)`. This works in each consent mode, also without a consent of the user.

1. Add the capability **Associated Domains** to your app target (Xcode › Signing & Capabilities).
2. Add the entry `applinks:go.example.com` with your custom domain. `linkHosts` in the configuration must have the same
   domain. Do not add other hosts there, for example of your website, because the SDK reports each link on the
   `linkHosts` without a consent.

   > **WARNING — Untrusted Links:** Each web page and each app can open your app with a link of its own. Open a screen
   > only when a list of your own has its path.

3. Add an object that opens the screens. It gives each link to the SDK:

   ```swift
   import Combine
   import KyberwareSDK
   import SwiftUI

   @MainActor
   final class Router: ObservableObject {
       @Published var screen = "start"

       func open(_ url: URL) async {
           guard let kyberware = try? Kyberware.shared else { return }
           kyberware.handle(url: url)
           if let answer = try? await kyberware.resolveLink(url) { show(answer) }
       }

       func show(_ answer: DeferredLink) {
           let parts = (answer.deeplinkPath ?? "").split(separator: "/")
           guard parts.count == 2, ["promo", "product"].contains(parts[0]) else { return }
           screen = "\(parts[0]) \(parts[1])"
       }
   }
   ```

4. Make this object a `@StateObject` of your app, and give it each URL that iOS opens. In `ExampleApp`, replace `body`
   with these lines:

   ```swift
   @StateObject private var router = Router()

   var body: some Scene {
       WindowGroup {
           ContentView()
               .onOpenURL { url in Task { await router.open(url) } }
       }
   }
   ```

5. **Verification:** Do the [test of a deep link](#test-a-deep-link).

In a UIKit app, give the activity of `scene(_:continue:)` to `handle(_:)`. In `scene(_:willConnectTo:options:)`, give
the activities to `handle(userActivities:)`. Both functions return the URL.

## Deferred Deep Links

A match is the connection between an installation and an earlier click on a short link. The control plane stores it as
an attribution. `resolve()` asks the control plane for the match. A deferred deep link gets one only when all of these
are true:

- The consent mode of the tenant is `full`, and your custom domain has no stricter consent mode.
- The user gave the attribution consent for the click. The interstitial, the page before the App Store, asks for it. A
  short link has this page when its routing rule for iOS is `app_or_store` without `interstitial: never`.
- The user gave the attribution consent in your app, and your app gave it to the SDK
  ([Consent and Privacy](#consent-and-privacy)).
- The user typed the claim code into your app. After the consent, the interstitial shows this code of six characters. It
  works one time, for 60 minutes by default. iOS gives an app no install referrer, so the SDK cannot find the click
  itself.

In each other case, your app starts as usual.

1. Add this function to the object that opens the screens:

   ```swift
   func openDeferredLink(claimCode: String? = nil) async throws {
       let kyberware = try Kyberware.shared
       let isOld = kyberware.deferredLink?.matched == true
       let answer = try await kyberware.resolve(claimCode: claimCode)
       if answer.isDeterministic, answer.matchType != .directOpen, !isOld { show(answer) }
   }
   ```

2. Call the function without a code at the first start. The control plane then counts the installation.
3. Call it again when the user gives the attribution consent.
4. Show a text field for the claim code after the consent. Call the function with the text of this field.
5. If your app must act only one time on a match, also store a note of your own. The [sample app](Sample) shows this.
6. **Verification:** Do the [test of a deferred deep link](#test-a-deferred-deep-link).

The SDK stores the answer, and each later `resolve()` gives it again. Without the check of `deferredLink`, your app
opens the same screen at each start. The note of step 5 is for a different case: the user withdraws the attribution
consent and agrees again. `resolve()` then gives the match one more time, and `deferredLink` is `nil` before it. Do not
use the note alone: after an update from an older SDK, the match is on the device, but there is no note.

The control plane keeps only the first match of an installation. If a short link opened the installed app before, this
match can have the type `directOpen`. Your app opened its screen then ([Deep Links](#deep-links)), so the example
ignores it.

For a text that is not a claim code, `resolve(claimCode:)` throws `claimCodeMalformed` and sends nothing. For a code
that is not valid, it throws `claimCodeRejected`. If `canReissue` is `true`, the user can open the short link again for
a new code.

There are more methods for a match:

- **Login:** when the user signs in, call `resolve(loginKey: key)`. This finds the click when your website recorded a
  [login hint](../web/README.md#record-a-login-hint) with the same key. The login key is a secret
  of the account. Only your own server makes it, as an HMAC of the user ID with a secret key that is not in your app. Your
  server gives it only to the person who is signed in. A plain hash of an e-mail address or of a user number is not
  sufficient, because each person can calculate it. This person can then connect an installation of the account with a
  different short link. The control plane cannot check this.
- **Probabilistic match:** the control plane compares the network, the version of the operating system, and the language
  with the earlier clicks. This is a guess, so `isDeterministic` is `false`. The method works only at the first
  `resolve()` of an installation, so make this first call after the attribution consent. It is off by default, and only
  the administrator of Kyberware can [switch it on](../../README.md#switch-on-the-probabilistic-match).

With `[.claimCode, .login, .probabilistic]` in `deferredStrategies`, the SDK also sends the device signals: the
language, the screen size, the UTC offset, and the device model. Of these signals, the control plane compares only the
language. The option does not switch the method off: without it, the control plane compares the network and the version
of iOS.

## Events

The SDK sends the first two events itself. Your app sends the others:

| Event | When | Call |
|---|---|---|
| `link_open` | A short link opens the app. | – |
| `first_open` | One time, as soon as the SDK has the analytics consent. | – |
| `session` | The user starts to use the app. | `kyberware.track(.session())` |
| `conversion` | The user does something that you count, for example a purchase. | `kyberware.track(.conversion(name: "purchase", value: 24.9, currency: "EUR"))` |
| `custom` | An event of your own. | `kyberware.track(.custom(name: "search", properties: ["category": "shoes"]))` |

`kyberware` is the instance from `try Kyberware.shared`.

> **CAUTION — Personal Data:** The control plane stores the name and the properties of an event without a change. Do not
> put personal data into them.

- **Consent:** without the analytics consent, the SDK drops each event except `link_open`.
  `gateEventsOnAnalyticsConsent: false` in the configuration switches this rule off. Do this only if you do not need the
  consent for your events.
- **Delivery:** the SDK sends the events some seconds later. Without a network, it keeps up to 200 events for up to 30
  days. When the SDK gets no answer, it can send an event again, and a control plane from `1.0.0-b1` on counts it one
  time.
- **Limit (default):** one installation can send 120 events at once, and then 60 events in one minute. The SDK sends the
  other events later.

## Consent and Privacy

The SDK never asks the user. Your app asks for two consents, and it gives each decision to the SDK:

- **Attribution consent:** Kyberware can connect the installation with an earlier click on a short link.
- **Analytics consent:** the SDK can store and send the events of your app.

Without a decision, the SDK works as after a refusal. [docs/sdk-consent.md](../../docs/sdk-consent.md) has the rules of
all SDKs, and what the control plane stores.

1. Give the decision of the user to the SDK:

   ```swift
   kyberware.setConsent(KyberwareConsent(analytics: true, attribution: true))
   ```

2. If the user gave the attribution consent, call `openDeferredLink()` again
   ([Deferred Deep Links](#deferred-deep-links)).
3. Add a setting to your app with which the user can withdraw each consent.
4. Give each withdrawal to `setConsent(_:)` too. When this call returns, the data of this consent is not on the device
   anymore.
5. **Verification:** Do the [test of a withdrawal](#test-the-events-and-a-withdrawal).

A withdrawal deletes nothing in the control plane. To delete the data there too,
[erase the data of the installation](../../docs/sdk-consent.md#erase-the-data-of-an-installation).

### What the SDK Stores and Sends

The SDK keeps the installation ID in the Keychain, and the other data in files of the app. A backup does not bring this
data to a different device.

| Data | When |
|---|---|
| Installation ID | From the first start on, also after a refusal |
| Consent decision | After `setConsent(_:)` |
| Answer of `resolve()` | After `resolve()`. Without the attribution consent, it never has a match. |
| Events | Until the SDK sends them |
| Notes without an identifier, for example that the SDK sent `first_open` | From the first start on |

When the user deletes the app, iOS keeps the entry in the Keychain. After a new installation of the app, the SDK
replaces it with a new installation ID.

The SDK sends this data to the control plane:

| Request | Data |
|---|---|
| `resolve()` | The installation ID, the platform, the versions of the app and of iOS, and the consent decision if there is one. The SDK does not send a refusal that is only in the configuration. With the attribution consent, also the claim code, the login key, and the device signals. |
| `resolveLink(_:)` | The short link without its query, the installation ID, the platform, and the version of the app |
| Events | The events, the installation ID, the platform, and the version of the app |

`link_open` has the short link without its query, and the installation ID. The SDK sends it also after a refusal,
because it measures your own short link and not the user. The SDK sends it only for an `https` link on one of the
`linkHosts`.

The package has a privacy manifest for the App Store (`PrivacyInfo.xcprivacy`), and Xcode puts it into the privacy report
of your app. The manifest names three types of data, and each of them is linked to the user:

- **Device ID:** the installation ID. It identifies one installation for a long time.
- **Product Interaction:** the events. Each event has the installation ID.
- **Other Usage Data:** the device signals. The SDK sends them only with `.probabilistic` in `deferredStrategies` and with
  the attribution consent. The control plane does not store their values. But a probabilistic match keeps, together with
  the installation ID, which of them agreed with the click.

Thus all three are personal data, and Apple counts personal data as linked to the user. Compare the privacy details of
your app in App Store Connect with this report.

The manifest does not name the login key, because the control plane compares this key with the login hints and does not
store it. Only the login hint of your website has a hash of the account, for about two days. After a match, the click
identifier connects this login hint with the installation.

A control plane before `1.0.0-b1` stores a hash of the login key with the installation. Thus update the control plane
before your app. The update does not delete the hashes that are stored already. [CHANGELOG.md](../../CHANGELOG.md) has
the SQL statement that deletes them.

### Start Only After a Consent

Do these steps only if you need a consent for the installation ID or for `link_open`:

1. Call `Kyberware.configure(_:)` only after the user agrees. Until then, the SDK stores nothing and sends nothing.
2. Store each decision of the user in your app. At each later start, call `configure(_:)` only if the user agreed.
3. Keep the URL that started the app, and give it to the SDK after `configure(_:)`, as in [Deep Links](#deep-links). The
   SDK then reports the short link and finds its screen.
4. Send `installId` to your own server for the [erasure](../../docs/sdk-consent.md#erase-the-data-of-an-installation)
   when the user withdraws this consent.

   > **WARNING — Lost Installation ID:** Step 5 deletes the installation ID. Without the ID, nobody can erase the data
   > of this installation in the control plane. Do step 4 first.

5. Call `Kyberware.deleteLocalData()`. It stops the SDK and deletes all data of the SDK on the device. If you set a
   `storageNamespace`, give it to this call.
6. **Verification:** Read `Kyberware.isConfigured`. It must be `false`. The log must have no line with
   `deleteLocalData:`, because this line says that some data is still on the device.

While the SDK does not run, `Kyberware.shared` throws `notConfigured`, and your app must handle each URL itself. An
instance from before `deleteLocalData()` stays stopped: it drops each event, and it does not store a decision. Use the
one that the next `configure(_:)` returns.

## Verify on a Device

You need a device, Xcode, and a short link that opens your app. The role `editor` is enough for the command that creates
the link:

```sh
kyberware links create https://www.example.com/promo/autumn --app ios:com.example.shop --deeplink-path /promo/autumn
```

Use the bundle ID of your app, and a path that your app permits.

### Test a Deep Link

1. Change the entry in **Associated Domains** to `applinks:go.example.com?mode=developer`. iOS then reads the
   association file directly from your domain. In the normal mode, it uses the content delivery network of Apple.
2. Turn on **Associated Domains Development** on the device (Settings › Developer).
3. Start the app from Xcode.
4. Paste the short link into the Notes app, and tap it. The app must open the correct screen. Safari never opens an app
   from an address that you type.
5. **Verification:** Read the console of Xcode. It must have a line with `link_open:` and the short link.

Before a release, remove `?mode=developer` from the entry.

### Test a Deferred Deep Link

1. Remove the app from the device.
2. Tap the short link in the Notes app. Safari must open the interstitial.
3. Tap `Allow attribution for this link`, in the language of the browser. The page must show a claim code.
4. Start the app from Xcode.
5. Give the attribution consent in the app.
6. Type the claim code into the app. The app must open the correct screen.
7. **Verification:** Run `kyberware stats quality --last 1h`. The table `By method` must have the method `claim code`.

### Test the Events and a Withdrawal

1. Run `kyberware watch --last 10m` on your computer.
2. Give both consents in the app.
3. Do something that your app reports as a conversion. After some seconds, `Conversions` must go up by one.
4. Withdraw both consents.
5. Do the same thing again. `Conversions` must not change.
6. **Verification:** Read the console of Xcode. The last line with `consent recorded` must end with
   `analytics=false attribution=false`.

## Troubleshooting

`resolve()` and `resolveLink(_:)` throw a `KyberwareError`. If `isRetriable` is `true`, the same call can work later.

| Symptom | Cause | Remedy |
|---|---|---|
| The short link opens Safari and not the app. | iOS does not have the current association file. The content delivery network of Apple keeps an old file, and a device looks for a new one about one time in a week. | Run `kyberware domains verify <host>`. Then install the app again. |
| The app opens, but not the screen. | The short link is not active, no routing rule opens the app, or your app does not permit the path. | Run `kyberware links test <link> --preset iphone-safari`. |
| The log has `KyberwareConfig.linkHosts is empty`. | The SDK reports no short link. | Set `linkHosts` to your custom domain. |
| `resolve()` gives no match. | One of the conditions in [Deferred Deep Links](#deferred-deep-links) is not true. Or the click already has a match with a different installation, or the browser refuses each consent (`Sec-GPC: 1`). | Do the [test of a deferred deep link](#test-a-deferred-deep-link) with a new click. |
| `installIdUnavailable` | The SDK cannot use the Keychain, for example before the first unlock of the device. | Call `configure(_:)` again after the unlock. |
| HTTP `401` | The SDK key is wrong or revoked. | Run `kyberware apps sdk-keys list ios:<bundle-id>`. |
| HTTP `404` for each request | The endpoint is not the host of the control plane. | Correct the endpoint. |
| HTTP `429` | The installation or its network sent too many requests. By default, one installation can send 5 requests to `/v1/resolve` in one hour. | Wait for up to one hour. For a test, remove the app and install it again. It is then a new installation. |
| `invalidConfiguration` at the start | A value of the configuration is not valid. | Read the message. It names the value. |

## Update the SDK

From `1.0.0-b1` on, the public classes and functions of the SDK are a stable interface.
[docs/api-stability.md](../../docs/api-stability.md) says how they can change.

1. Read the section of the new release in [CHANGELOG.md](../../CHANGELOG.md).
2. Change the exact version of the package in Xcode or in `Package.swift`.
3. **Verification:** Start the app. The line with `configured` in the console must have the new version.

## Remove the SDK

1. Release a version of your app that calls `Kyberware.deleteLocalData()` at its start, and not `configure(_:)`. It
   deletes the data of the SDK on the devices of your users.
2. Remove the calls, the package, and the entry in **Associated Domains** in a later version.

   > **WARNING — Old App Versions:** After step 3, each version of your app with this SDK key gets HTTP `401`, and it
   > opens no screen from a short link. You cannot undo this. Wait until your users have the new version.

3. Revoke the SDK key: `kyberware apps sdk-keys revoke <app> <key>`.

   > **WARNING — Irreversible Data Loss:** Step 4 deletes the app, its installations, and their attributions from the
   > control plane. If you need these numbers, export the statistics first (`kyberware stats export`).

4. If you do not need the app in Kyberware anymore, run `kyberware apps remove <app>`. The control plane keeps the
   events until their retention time ends, 30 days by default.
5. **Verification:** Run `kyberware apps list`. The list must not have the app. If you did not do step 4, run
   `kyberware apps sdk-keys list <app>`. The list must show the key as `revoked`.

## Develop the SDK

You need macOS with Xcode. Build the package for a simulator:

```sh
cd sdk/ios
xcodebuild build -scheme KyberwareSDK -destination 'generic/platform=iOS Simulator'
```

[`.github/workflows/sdk-ios.yml`](../../.github/workflows/sdk-ios.yml) builds the package with Xcode 16.4 and Xcode
26.3, and it runs the tests with Xcode 26.3. It also builds [Consumer](Consumer), a package that gets the SDK by a
version tag and uses each public name.
