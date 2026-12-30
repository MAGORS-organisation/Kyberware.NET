# Kyberware Android SDK

**Audience:** developers of Android apps. You do not need experience with Kyberware.
**Purpose:** this guide says how to add the SDK to an app, how to use it, and how to remove it.

License: MIT. Version `1.0.0-a3`, an alpha.

[Kyberware](../../README.md) is a self-hosted engine for deep links and attribution. It makes short links on your own
domain, for example `https://go.example.com/aB3xK9pQ`. The SDK connects your app with these links:

- **Deep link:** a short link opens the installed app. The SDK reports this, and it gives your app the path of the
  screen.
- **Deferred deep link:** a user without the app opens a short link and installs the app. The SDK then finds the short
  link, and your app can open the same screen. On Android, the SDK uses the install referrer of Google Play.
- **Events:** your app reports sessions, conversions, and events of its own. The SDK sends them in batches.

The SDK sends its requests to the control plane, the part of Kyberware with the API. The
[glossary](../../docs/glossary.md) defines the terms. The [sample app](sample) shows these three parts and the consent.

## Prerequisites

**Your build:**

- `minSdk` 24 (Android 7.0) or later, and `compileSdk` 35 or later.
- Kotlin 2.4 or later. Android Gradle plugin 9.0 to 9.5 uses Kotlin 2.2.10 by default. With these versions, raise the
  version of the Kotlin plugin that your app already applies, for example the Compose plugin. Without such a plugin, add
  `org.jetbrains.kotlin:kotlin-gradle-plugin` to the `buildscript` classpath of the top-level build file.
- For the examples of this guide, also the libraries `androidx.activity:activity` and
  `androidx.lifecycle:lifecycle-runtime-ktx`.

**Kyberware:**

- **Custom domain:** the host of your short links, for example `go.example.com`. It must have a publicly trusted
  certificate. Without one, Android does not open your app with a short link.
- **Endpoint:** the host that sends `/v1/*` to the control plane, for example `https://go.example.com`. With Docker
  Compose and with the default values of the Helm chart, it is the custom domain. With `values-production.yaml`, it is
  the host in `ingress.controlHost`.
- **Access:** the [CLI client](../../docs/cli.md) and an API key with the role `admin`. If you do not have them, give
  the steps below to the administrator of Kyberware.

The endpoint must start with `https://`. Only `10.0.2.2` and loopback addresses, for example `localhost`, permit
`http://`. `10.0.2.2` is the address of your computer in the emulator. For `http://`, your app also needs a network
security configuration, as the [sample app](sample) has it for debug builds.

### Prepare Kyberware

1. Find the SHA-256 fingerprint of the certificate that signs your app. With Play App Signing, use the app signing key
   (Play Console › Protected with Play › Play app signing). Do not use the upload key.
2. Register the app: `kyberware apps add android <package> --fingerprint <sha256> --domain <host>`. `<host>` is your
   custom domain. For builds from your computer, repeat `--fingerprint` with the fingerprint of their certificate.
3. Create an SDK key: `kyberware apps sdk-keys create android:<package>`. Kyberware shows the key only one time.
4. If you need deferred deep links, run `kyberware workspace edit --consent-mode full`. This command needs the role
   `owner`, and it changes the consent mode of the whole tenant.
5. **Verification:** Run `kyberware domains verify <host>`. The check `Android file` must say that the association file
   is present. With this file (`/.well-known/assetlinks.json`), your domain permits your app to open its links.

## Install

Each release from `1.0.0-b1` on has the library as a signed archive with the layout of a Maven repository. The archive
also has the sources and the documentation.

1. Download the archive into the folder of your project. On Linux and macOS:

   ```sh
   curl -fsSLO https://github.com/MAGORS-organisation/Kyberware.NET/releases/download/v1.0.0-a3/kyberware-sdk-android-1.0.0-a3-maven.zip
   ```

   On Windows, in PowerShell:

   ```powershell
   Invoke-WebRequest https://github.com/MAGORS-organisation/Kyberware.NET/releases/download/v1.0.0-a3/kyberware-sdk-android-1.0.0-a3-maven.zip -OutFile kyberware-sdk-android-1.0.0-a3-maven.zip -UseBasicParsing
   ```

2. Check the signature of the archive, as [SECURITY.md](../../SECURITY.md#verifying-releases) describes. The signature
   is a file with the same address and `.sigstore.json` at its end.
3. Unpack the archive into the folder `libs/kyberware`. On Linux and macOS:

   ```sh
   mkdir -p libs
   unzip kyberware-sdk-android-1.0.0-a3-maven.zip -d libs/kyberware
   ```

   On Windows, in PowerShell:

   ```powershell
   Expand-Archive kyberware-sdk-android-1.0.0-a3-maven.zip -DestinationPath libs/kyberware
   ```

4. Add this folder to the repositories in `settings.gradle.kts`:

   ```kotlin
   dependencyResolutionManagement {
       repositories {
           maven { url = uri("libs/kyberware") }
           google()
           mavenCentral()
       }
   }
   ```

5. Add the library to `app/build.gradle.kts`:

   ```kotlin
   dependencies { implementation("net.kyberware:kyberware-sdk:1.0.0-a3") }
   ```

6. Add the line `libs/kyberware/** -text` at the end of `.gitattributes`.
7. If your `.gitignore` has the line `*.aar` or `*.jar`, add the line `!libs/kyberware/**` below it.

   > **CAUTION — Changed Line Ends:** Without the line of step 6, Git for Windows changes the line ends of two files in
   > this folder. A build that verifies its dependencies then stops. Do step 6 before step 8.

8. Add the folder to your version control. Each computer that builds your app needs it.
9. Write `import net.kyberware.sdk.Kyberware` into a Kotlin file of your app.
10. **Verification:** Build your app. The build must end without an error.

## Start the SDK

`Kyberware.initialize()` starts the SDK. Call it in your `Application` class, because the SDK can then also report the
short link that starts the app.

> **WARNING — Credential Security:** Each person can read a key in an app. With an API key (`kyberware_…`), this person
> has access to your tenant. Use only an SDK key (`kybsdk_…`) in the app.

> **CAUTION — Installation ID Without a Consent:** `initialize()` stores a random installation ID on the device, also
> after a refusal. If you need a consent for this ID, read [Start Only After a Consent](#start-only-after-a-consent)
> first.

> **CAUTION — Links of Other Domains:** The SDK reports each `https` link on the `linkHosts`, also without a consent.
> Write only your custom domain there, and no other host, for example of your website. Without `linkHosts`, the SDK
> reports no link, and your app opens no screen from a short link.

1. Call `Kyberware.initialize()` in your `Application` class:

   ```kotlin
   import android.app.Application
   import net.kyberware.sdk.Kyberware
   import net.kyberware.sdk.KyberwareLogLevel
   import net.kyberware.sdk.kyberwareConfig

   class App : Application() {
       override fun onCreate() {
           super.onCreate()
           Kyberware.initialize(
               this,
               kyberwareConfig("https://go.example.com", "kybsdk_…") {
                   linkHosts(setOf("go.example.com"))   // your custom domain
                   logLevel(KyberwareLogLevel.INFO)     // for your tests; the default is WARN
               },
           )
       }
   }
   ```

2. Name this class in `AndroidManifest.xml`: `<application android:name=".App">`.
3. If your app has more than one process, call `initialize()` only in the main process. Use the condition
   `Application.getProcessName() == packageName` (API 28 or later). Android calls `onCreate()` in each process, but a
   process does not see a withdrawal in a different one.
4. Start the app.
5. **Verification:** Run `adb logcat -d -s Kyberware`. The output must have a line with `initialised v`.

In Java, use `KyberwareConfig.builder()`, and give a `KyberwareCallback` to `resolve()` and `resolveLink()`.

## Deep Links

When the app is on the device, Android opens it directly with the short link. Kyberware gets no request, so only the SDK
can report this. The address of a short link does not name a screen. Thus your app asks the control plane for the path
of the screen with `resolveLink()`. This works in each consent mode, also without a consent of the user.

1. Declare your custom domain in the activity that opens the links, in `AndroidManifest.xml`. `linkHosts` in the
   configuration must have the same domain:

   ```xml
   <activity android:name=".MainActivity" android:exported="true" android:launchMode="singleTop">
       <intent-filter android:autoVerify="true">
           <action android:name="android.intent.action.VIEW" />
           <category android:name="android.intent.category.DEFAULT" />
           <category android:name="android.intent.category.BROWSABLE" />
           <data android:scheme="https" />
           <data android:host="go.example.com" />
       </intent-filter>
   </activity>
   ```

   > **WARNING — Untrusted Links:** Each web page and each app can open your app with a link of its own. Open a screen
   > only when a list of your own has its path, for example a `DeepLinkAllowlist`.

2. Give each intent of this activity to the SDK, and open the screen:

   ```kotlin
   import android.content.Intent
   import android.os.Bundle
   import androidx.activity.ComponentActivity
   import androidx.lifecycle.lifecycleScope
   import kotlinx.coroutines.launch
   import net.kyberware.sdk.DeepLinkAllowlist
   import net.kyberware.sdk.DeferredLink
   import net.kyberware.sdk.Kyberware
   import net.kyberware.sdk.KyberwareException

   class MainActivity : ComponentActivity() {
       private val allowlist = DeepLinkAllowlist.builder()
           .host("go.example.com")
           .pathPrefix("/promo", "/product")
           .build()

       override fun onCreate(savedInstanceState: Bundle?) {
           super.onCreate(savedInstanceState)
           if (savedInstanceState == null) openLink(intent)
       }

       override fun onNewIntent(intent: Intent) {
           super.onNewIntent(intent)
           setIntent(intent)
           openLink(intent)
       }

       private fun openLink(intent: Intent) {
           val open = Kyberware.handleIntent(intent) ?: return
           lifecycleScope.launch {
               try {
                   openScreen(Kyberware.resolveLink(open))
               } catch (e: KyberwareException) {
                   // No answer, for example without a network. Show the start screen.
               }
           }
       }

       private fun openScreen(answer: DeferredLink) {
           val path = allowlist.parsePath(answer.link?.deeplinkPath)?.path ?: return
           // Show the screen for this path.
       }
   }
   ```

3. **Verification:** Do the [test of a deep link](#test-a-deep-link).

The SDK reports each intent one time, also when your app gives it to `handleIntent()` again.

For a link of a different host, for example of your website, `handleIntent()` returns `null`. If your app opens such
links too, read `intent.data` for them, and check it with a `DeepLinkAllowlist`.

## Deferred Deep Links

A match is the connection between an installation and an earlier click on a short link. The control plane stores it as
an attribution. `resolve()` asks the control plane for the match. A deferred deep link gets one only when all of these
are true:

- The consent mode of the tenant is `full`, and your custom domain has no stricter consent mode.
- The user gave the attribution consent for the click. The interstitial, the page before Google Play, asks for it. A
  short link has this page when its routing rule for Android is `app_or_store` without `interstitial: never`.
- The user gave the attribution consent in your app, and your app gave it to the SDK
  ([Consent and Privacy](#consent-and-privacy)).

In each other case, your app starts as usual.

1. Add this function to the first activity of your app. It also needs the line `import net.kyberware.sdk.MatchType`:

   ```kotlin
   private fun openDeferredLink() {
       lifecycleScope.launch {
           try {
               val isOld = Kyberware.shared.cachedLink?.matched == true
               val answer = Kyberware.resolve()
               val isDeferred = answer.isDeterministic && answer.matchType != MatchType.DIRECT_OPEN
               if (isDeferred && !isOld) openScreen(answer)
           } catch (e: KyberwareException) {
               // No answer, for example without a network. The next start asks again.
           }
       }
   }
   ```

2. Call the function in `onCreate()`, and again when the user gives the attribution consent.
3. If your app must act only one time on a match, also store a note of your own. The [sample app](sample) shows this.
4. **Verification:** Do the [test of a deferred deep link](#test-a-deferred-deep-link).

The SDK stores the answer, and each later `resolve()` gives it again. Without the check of `cachedLink`, your app opens
the same screen at each start. The note of step 3 is for a different case: the user withdraws the attribution consent
and agrees again. `resolve()` then gives the match one more time, and `cachedLink` is `null` before it. Do not use the
note alone: after an update from an older SDK, the match is on the device, but there is no note.

The control plane keeps only the first match of an installation. If a short link opened the installed app before, this
match can have the type `DIRECT_OPEN`. Your app opened its screen then ([Deep Links](#deep-links)), so the example
ignores it.

There are more methods for a match:

- **Login:** when the user signs in, call `Kyberware.resolve(ResolveOptions.loginKey(key))`. This finds the click when
  your website recorded a [login hint](../web/README.md#record-a-login-hint) with the same key. The login key is a secret
  of the account. Only your own server makes it, as an HMAC of the user ID with a secret key that is not in your app. Your
  server gives it only to the person who is signed in. A plain hash of an e-mail address or of a user number is not
  sufficient, because each person can calculate it. This person can then connect an installation of the account with a
  different short link. The control plane cannot check this.
- **Claim code:** a page of your own can show a claim code. Your own server gets the code with
  `POST /api/v1/claim-codes` ([management API](../../README.md#management-api-reference)). When the user types it into
  the app, call `Kyberware.resolve(ResolveOptions.claimCode(code))`. This page must not call `resolve()` of the Web SDK.
  A click counts for one installation only, and the browser then gets it.
- **Probabilistic match:** the control plane compares the network, the version of the operating system, and the language
  with the earlier clicks. This is a guess, so `isDeterministic` is `false`. The method works only at the first
  `resolve()` of an installation, so make this first call after the attribution consent. It is off by default, and only
  the administrator of Kyberware can [switch it on](../../README.md#switch-on-the-probabilistic-match).

With `probabilisticSignals(true)`, the SDK also sends the device signals: the language, the screen size, the UTC offset,
and the device model. Of these signals, the control plane compares only the language. The option does not switch the
method off: without it, the control plane compares the network and the version of Android.

## Events

The SDK sends the first two events itself. Your app sends the others:

| Event | When | Call |
|---|---|---|
| `link_open` | A short link opens the app. | – |
| `first_open` | One time, after the first answer of `resolve()`. | – |
| `session` | The user starts to use the app. | `Kyberware.track(KyberwareEvent.session())` |
| `conversion` | The user does something that you count, for example a purchase. | `Kyberware.track(KyberwareEvent.conversion("purchase", 24.9, "EUR"))` |
| `custom` | An event of your own. | `Kyberware.track(KyberwareEvent.custom("search", mapOf("category" to "shoes")))` |

> **CAUTION — Personal Data:** The control plane stores the name and the properties of an event without a change. Do not
> put personal data into them.

- **Consent:** without the analytics consent, the SDK drops each event except `link_open`.
  `requireAnalyticsConsentForEvents(false)` in the configuration switches this rule off. Do this only if you do not need
  the consent for your events.
- **Delivery:** the SDK sends the events some seconds later. Without a network, it keeps up to 500 events for up to 30
  days. When the SDK gets no answer, it can send an event again, and a control plane from `1.0.0-b1` on counts it one
  time.
- **Limit (default):** one installation can send 120 events at once, and then 60 events in one minute. The SDK sends the
  other events later.
- **Wrong values:** `KyberwareEvent` throws an `IllegalArgumentException`, for example for an empty name.

## Consent and Privacy

The SDK never asks the user. Your app asks for two consents, and it gives each decision to the SDK:

- **Attribution consent:** Kyberware can connect the installation with an earlier click on a short link.
- **Analytics consent:** the SDK can store and send the events of your app.

Without a decision, the SDK works as after a refusal. [docs/sdk-consent.md](../../docs/sdk-consent.md) has the rules of
all SDKs, and what the control plane stores.

1. Give the decision of the user to the SDK:

   ```kotlin
   Kyberware.setConsent(KyberwareConsent(analytics = true, attribution = true))
   ```

2. If the user gave the attribution consent, call `openDeferredLink()` again
   ([Deferred Deep Links](#deferred-deep-links)).
3. Add a setting to your app with which the user can withdraw each consent.
4. Give each withdrawal to `setConsent()` too. When this call returns, the data of this consent is not on the device
   anymore.
5. **Verification:** Do the [test of a withdrawal](#test-the-events-and-a-withdrawal).

A withdrawal deletes nothing in the control plane. To delete the data there too,
[erase the data of the installation](../../docs/sdk-consent.md#erase-the-data-of-an-installation).

### What the SDK Stores and Sends

The SDK keeps this data in the private storage of the app:

| Data | When |
|---|---|
| Installation ID | From the first start on, also after a refusal |
| Consent decision | After `setConsent()` |
| Answer of `resolve()` | After `resolve()`. Without the attribution consent, it never has a match. |
| Install referrer | After `resolve()` with the attribution consent |
| Events | Until the SDK sends them |
| Notes without an identifier, for example that the SDK sent `first_open` | From the first start on |

A backup of the app can have this data. After a restore, the SDK deletes it and makes a new installation ID.

The SDK sends this data to the control plane:

| Request | Data |
|---|---|
| `resolve()` | The installation ID, the platform, the versions of the app and of Android, and the consent decision if there is one. With the attribution consent, also the install referrer, the login key, the claim code, and the device signals. |
| `resolveLink()` | The short link without its query, the installation ID, the platform, and the version of the app |
| Events | The events, the installation ID, the platform, and the version of the app |

`link_open` has the short link without its query, and the installation ID. The SDK sends it also after a refusal,
because it measures your own short link and not the user. The SDK sends it only for an `https` link on one of the
`linkHosts`. Thus `linkHosts` must have only your custom domain.

### Start Only After a Consent

Do these steps only if you need a consent for the installation ID or for `link_open`:

1. Call `Kyberware.initialize()` only after the user agrees. Until then, the SDK stores nothing and sends nothing.
2. Store each decision of the user in your app. At each later start, call `initialize()` only if the user agreed.
3. Give the intent that started the app to the SDK after `initialize()`, as in [Deep Links](#deep-links). The SDK then
   reports the short link and finds its screen.
4. Send `Kyberware.installId` to your own server for the
   [erasure](../../docs/sdk-consent.md#erase-the-data-of-an-installation) when the user withdraws this consent.

   > **WARNING — Lost Installation ID:** Step 5 deletes the installation ID. Without the ID, nobody can erase the data
   > of this installation in the control plane. Do step 4 first.

5. Call `Kyberware.deleteLocalData(context)`. It stops the SDK and deletes all data of the SDK on the device.
6. **Verification:** Read `Kyberware.isInitialized`. It must be `false`. The log must have no line with
   `deleteLocalData:`, because this line says that some data is still on the device.

While the SDK does not run, its functions work like this:

| Call | Before the first `initialize()` | After `deleteLocalData()` |
|---|---|---|
| `track()`, `flush()` | Does nothing | Does nothing |
| `handleIntent()` | Returns `null`. Read `intent.data` yourself, and check it with a `DeepLinkAllowlist`. | Returns a link of your `linkHosts`, but does not report it |
| `resolve()`, `resolveLink()`, `setConsent()`, `installId`, `shared` | Throws `KyberwareException.Configuration` | Throws `KyberwareException.Configuration` |

A callback gets this exception too. A `KyberwareClient` from before `deleteLocalData()` stays closed. Use the one that
the next `initialize()` returns.

## Verify on a Device

You need a device with Android 12 or later, `adb`, and a short link that opens your app. The role `editor` is enough for
the command that creates the link:

```sh
kyberware links create https://www.example.com/promo/autumn --app android:com.example.shop --deeplink-path /promo/autumn
```

Use the package name of your app, and a path that your allowlist permits. In Git Bash on Windows, write
`MSYS_NO_PATHCONV=1` before the command. Without it, Git Bash changes the path.

### Test a Deep Link

1. Install the app on the device.
2. Wait for 20 seconds or more. Android reads the association file during this time.
3. Run `adb shell pm get-app-links <package>`. Your custom domain must have the state `verified`.
4. Run `adb shell am start -a android.intent.action.VIEW -c android.intent.category.BROWSABLE -d <short link>`. The app
   must open the correct screen.
5. **Verification:** Run `adb logcat -d -s Kyberware`. The output must have a line with `link_open reported for host`.

### Test a Deferred Deep Link

Google Play gives the install referrer only to an app from Google Play. Thus this test needs a version of your app
there.

1. Remove the app from the device.
2. Open the short link in the browser of the device. The interstitial must open.
3. Tap `Allow attribution for this link`, in the language of the browser. The page then continues to Google Play.
4. Install the app from Google Play.
5. Start the app.
6. Give the attribution consent in the app. The app must open the correct screen.
7. **Verification:** Run `kyberware stats quality --last 1h`. The table `By method` must have the method
   `install referrer`.

### Test the Events and a Withdrawal

1. Run `kyberware watch --last 10m` on your computer.
2. Give both consents in the app.
3. Do something that your app reports as a conversion. After some seconds, `Conversions` must go up by one.
4. Withdraw both consents.
5. Do the same thing again. `Conversions` must not change.
6. **Verification:** Run `adb logcat -d -s Kyberware`. The last line with `consent recorded` must end with
   `analytics=false attribution=false`.

## Troubleshooting

`resolve()` and `resolveLink()` throw a `KyberwareException`. If `isRetriable` is `true`, the same call can work later.
The log has the tag `Kyberware`.

| Symptom | Cause | Remedy |
|---|---|---|
| `get-app-links` does not show `verified`. | The association file does not have the certificate of this build, or the device has an old file. | Run `kyberware domains verify <host>`. Then install the app again. |
| The app opens, but not the screen. | The short link is not active, no routing rule opens the app, or your allowlist does not have the path. | Run `kyberware links test <link> --preset android-chrome`. |
| `handleIntent()` returns `null` for a short link. | `linkHosts` is empty, or it does not have the host of the short link. In the first case, the log has a warning. In the second case, it has a line at the level `DEBUG`. | Set `linkHosts` to your custom domain. |
| `resolve()` gives no match. | One of the conditions in [Deferred Deep Links](#deferred-deep-links) is not true. Or the click is older than 30 days, it already has a match with a different installation, or the browser refuses each consent (`Sec-GPC: 1`). | Do the [test of a deferred deep link](#test-a-deferred-deep-link) with a new click. |
| HTTP `401` | The SDK key is wrong or revoked. | Run `kyberware apps sdk-keys list android:<package>`. |
| HTTP `404` for each request | The endpoint is not the host of the control plane. | Correct the endpoint. |
| HTTP `429` | The installation or its network sent too many requests. By default, one installation can send 5 requests to `/v1/resolve` in one hour. | Wait for up to one hour. For a test, delete the data of the app in the settings of the device. The next start is a new installation. |
| `KyberwareException.Configuration` at the start | A value of the configuration is not valid. | Read the message. It names the value. |

## Update the SDK

From `1.0.0-b1` on, the public classes and functions of the SDK are a stable interface.
[docs/api-stability.md](../../docs/api-stability.md) says how they can change.

1. Read the section of the new release in [CHANGELOG.md](../../CHANGELOG.md).
2. Delete the folder `libs/kyberware`.
3. Do steps 1 to 5, step 8, and step 10 of [Install](#install) with the new version.
4. **Verification:** Start the app. The line with `initialised v` in the log must have the new version.

## Remove the SDK

1. Release a version of your app that calls `Kyberware.deleteLocalData(context)` at its start, and not `initialize()`.
   It deletes the data of the SDK on the devices of your users.
2. Remove the calls, the library, the folder `libs/kyberware`, and the `intent-filter` in a later version.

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

You need JDK 17, the Android SDK (`ANDROID_HOME`), and Gradle 9.9.4, the version in
`gradle/wrapper/gradle-wrapper.properties`. The repository has no `gradlew`.

```sh
gradle --no-daemon :kyberware-sdk:assembleRelease :kyberware-sdk:testDebugUnitTest :sample:assembleDebug
```

`gradle :kyberware-sdk:publishReleasePublicationToFolderRepository` writes the library to `kyberware-sdk/build/maven`,
in the layout of a Maven repository. The folder [consumer](consumer) has an app that uses each public name of this
library.
