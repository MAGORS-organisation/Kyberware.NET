# Kyberware Android SDK

The Android SDK for [Kyberware](../../README.md), the self-hosted deep-linking and attribution service.
It does three things:
- asks once after an install which link brought the user in, using the Google Play install
  referrer;
- reports App Link opens;
- batches events.

MIT-licensed. Version `1.0.0-a3`, an alpha. Requires Android 7.0 (API 24) or later, and Kotlin 2.4
or later in your app. Android Gradle plugin 9.0 to 9.5 uses Kotlin 2.2.10 by default. With these
versions, use a newer Kotlin version: raise the version of the Kotlin plugin that your app already
applies (for example the Compose plugin), or add `org.jetbrains.kotlin:kotlin-gradle-plugin` to the
`buildscript` classpath of the top-level build file.

## Install

The library is not on Maven Central yet. Each release from `1.0.0-b1` on has it as an archive in the
layout of a Maven repository, with the sources and the documentation. Unpack the archive into a folder
of your project. On Linux and macOS:

```sh
curl -fsSLO https://github.com/MAGORS-organisation/Kyberware.NET/releases/download/v1.0.0-a3/kyberware-sdk-android-1.0.0-a3-maven.zip
mkdir -p libs
unzip kyberware-sdk-android-1.0.0-a3-maven.zip -d libs/kyberware
```

On Windows, in PowerShell:

```powershell
Invoke-WebRequest https://github.com/MAGORS-organisation/Kyberware.NET/releases/download/v1.0.0-a3/kyberware-sdk-android-1.0.0-a3-maven.zip -OutFile kyberware-sdk-android-1.0.0-a3-maven.zip -UseBasicParsing
Expand-Archive kyberware-sdk-android-1.0.0-a3-maven.zip -DestinationPath libs/kyberware
```

Then add the folder and the library to your build:

```kotlin
// settings.gradle.kts
dependencyResolutionManagement {
    repositories {
        maven { url = uri("libs/kyberware") }
        google()
        mavenCentral()
    }
}

// app/build.gradle.kts
dependencies { implementation("net.kyberware:kyberware-sdk:1.0.0-a3") }
```

Each computer that builds your app needs the folder, so add it to your version control. With Git, first
add the line `libs/kyberware/** -text` at the end of your `.gitattributes`. Without this line, Git for
Windows changes the line ends of two files, and a build that verifies its dependencies stops. If your
`.gitignore` has the line `*.aar` or `*.jar`, add the line `!libs/kyberware/**` below it.

The release has a signature for the archive.
[SECURITY.md](../../SECURITY.md#verifying-releases) says how to verify it.

## Use

Initialise the SDK in your `Application`. That lets it see the very first activity, so an App Link
that cold-starts the app is reported as an open.

If your app has more than one process, Android calls `Application.onCreate` in each of them. Start the SDK
only in the main process, for example with `if (Application.getProcessName() == packageName)` (API 28 or
later). Each process would have its own copy of the consent decision, and would not see a withdrawal in
a different one.

```kotlin
class App : Application() {
    override fun onCreate() {
        super.onCreate()
        Kyberware.initialize(
            this,
            // The endpoint is the host that routes /v1/* to Kyberware's control plane: your link
            // domain with the shipped Compose file and default chart values.
            kyberwareConfig("https://go.example.com", "kybsdk_…") {
                consent(KyberwareConsent.denied())   // until the user decides
            },
        )
    }
}
```

After the first launch, ask which link brought the user in. The first answer is cached and returned
on every later call, so check whether you have already acted on it, or the app will route to the
same screen on every launch:

```kotlin
lifecycleScope.launch {
    val alreadyDelivered = Kyberware.shared.cachedLink?.matched == true
    val link = Kyberware.resolve()
    if (!alreadyDelivered && link.isDeterministic) {
        // Route to link.link?.deeplinkPath. Check it against an allowlist of your own screens first.
    }
}
```

When the user withdraws the attribution consent and agrees again, the SDK gives the same match one more
time, and `cachedLink` is `null` before it. If your app must not act two times on one match, keep this
check and add a note of your own, as the [sample app](sample) does. The note alone is not enough: after
an update from an older SDK, the match is stored, but there is no note.

A match needs two things:
- the tenant in consent mode `full`, and no stricter consent mode on the domain of the link;
- the user's attribution consent on the click (the interstitial asks for it) and in the app.

Otherwise `resolve()` answers without a match. Call it again after the user agrees in the app.

Hand App Link intents to the SDK, so that it can report them and give you the URL:

```kotlin
override fun onNewIntent(intent: Intent) {
    super.onNewIntent(intent)
    Kyberware.handleIntent(intent)?.let { open -> /* route on open */ }
}
```

The [sample app](sample) shows the complete flow, including consent and an allowlist for deep-link
paths.

### App Links

1. Register the app with its package name and the SHA-256 fingerprint of its signing certificate:
   `kyberware apps add android <package> --fingerprint <sha256>`. With Play App Signing, that is the
   app signing key's certificate (Play Console › Test and release › App integrity), not the upload
   key's.
2. Kyberware then publishes `/.well-known/assetlinks.json` on your link domain.
3. Declare the domain in an `intent-filter` with `android:autoVerify="true"`.

## Privacy

The [consent rules](../../docs/sdk-consent.md) are the same in each SDK. They say what the SDK stores, sends,
and deletes when the user gives or withdraws a consent.

- **Consent:** pass each decision of the user to `Kyberware.setConsent(...)`. When this call returns, the
  data of a withdrawn consent is deleted on the device.
- **Events:** every event other than `link_open` is dropped at `track` time until analytics consent
  is given (`KyberwareConsent`). When the user withdraws this consent, the SDK deletes the events that it
  has not sent yet. This is the default; `requireAnalyticsConsentForEvents(false)` turns it off.
- **App Link opens:** a `link_open` is reported whatever the consent state, also after a refusal, as a
  first-party measurement of your own link. The server records it as a direct open, unless the consent
  mode of the tenant or of the domain of the link is `off`.
- **Installation ID:** `initialize` creates a random installation ID and keeps it in the private storage
  of the app, whatever the consent state. The SDK sends this ID with its requests.
- **Attribution:** without attribution consent, a resolve is answered without a match, also when the
  server has one. It sends the installation ID, the platform, the versions of the app and of Android,
  and the consent decision. It does not send a claim code or a login key that you pass. When the user
  withdraws this consent, the SDK deletes the stored match and the install referrer.
- **Nothing before consent:** if you need the consent of the user for the installation ID or for
  `link_open`, call `initialize` only after the user agrees, and not at all after a refusal. Until then,
  the SDK stores nothing and sends nothing. An App Link that started the app before is reported when you
  pass its intent to `handleIntent` after `initialize`. When the user withdraws this consent, call
  `Kyberware.deleteLocalData(context)`: it stops the SDK and deletes everything that it keeps on the
  device, also the installation ID.
- **Calls while the SDK does not run:** before `initialize` and after `deleteLocalData`,
  `Kyberware.isInitialized` is `false`. `Kyberware.track()` and `Kyberware.flush()` then do nothing.
  After `deleteLocalData`, `Kyberware.handleIntent()` returns a link of your `linkHosts` but does not
  report it. Before the first `initialize` of a process, it returns `null`: read `intent.data` yourself,
  and check it with a `DeepLinkAllowlist`. `resolve()`, `resolveLink()`, `setConsent()`, `installId` and
  `shared` throw a `KyberwareException.Configuration`. If you pass a callback, it gets this exception. A
  `KyberwareClient` from before `deleteLocalData` stays closed, so use the one that the next
  `initialize` returns.
- **Consent mode of the tenant:** it decides what the server stores, and whether the server matches an
  installation to a click. It does not limit what the app sends. In `off`, the server stores nothing that
  the app sends, except the installation ID in its rate limits, for one hour at most by default. In the
  other modes, it stores the installation ID, the platform, the app version and the events.
- **Device signals:** they are attached only when `probabilisticSignals(true)` is set and attribution
  consent was given.
- **Install referrer:** read through Google Play's Install Referrer library, and only with attribution
  consent.

## Develop

You need JDK 17, the Android SDK (`ANDROID_HOME`), and Gradle 9.9.4, the version that
`gradle/wrapper/gradle-wrapper.properties` names. The repository ships no `gradlew`.

```sh
gradle --no-daemon :kyberware-sdk:assembleRelease :kyberware-sdk:testDebugUnitTest :sample:assembleDebug
```

`gradle :kyberware-sdk:publishReleasePublicationToFolderRepository` writes the library to
`kyberware-sdk/build/maven`, in the layout of a Maven repository. The folder [consumer](consumer) has an
app that uses each public name of this library.
