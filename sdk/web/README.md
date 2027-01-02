# Kyberware Web SDK

**Audience:** developers of websites. You do not need experience with Kyberware.
**Purpose:** this guide says how to add the SDK (`@magors/kyberware-web`) to a website, how to use it, and how to remove it.

License: MIT. Version `1.0.0-a3`, an alpha.

[Kyberware](https://github.com/MAGORS-organisation/Kyberware.NET#readme) is a self-hosted engine for deep links and
attribution. It makes short links on your own domain, for example `https://go.example.com/aB3xK9pQ`. The SDK connects
your website with these links:

- **Deep link:** a smart banner on your page opens your app. If the app is not on the phone, the visitor can install it.
- **Match:** the SDK finds the short link that brought a visitor to your page.
- **Deferred deep link:** the SDK records a login hint. With this hint, your app finds the short link when the visitor
  installs the app later and signs in.
- **Events:** your page reports sessions, conversions, and events of its own. The SDK sends them in batches.

The SDK sends its requests to the control plane, the part of Kyberware with the API. The
[glossary](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/docs/glossary.md) defines the terms.

## Prerequisites

**Your website:**

- The browsers of your visitors must support ES2020.
- With a bundler, you need Node.js 18 or later, and npm. The package has an ES module, a CommonJS module, and the type
  declarations. It has no dependencies.
- Without a bundler, you use one file of the package, `kyberware.global.js` (less than 10 kB with gzip).
- If your pages have a Content Security Policy, `connect-src` must permit the endpoint. For the smart banner,
  `style-src` must permit `'unsafe-inline'`, and `img-src` must permit the address of the icon.

**Kyberware:**

- **Endpoint:** the host that sends `/v1/*` to the control plane, for example `https://go.example.com`. With Docker
  Compose and with the default values of the Helm chart, it is the custom domain of your short links. With
  `values-production.yaml`, it is the host in `ingress.controlHost`.
- **Access:** the [CLI client](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/docs/cli.md) and an API
  key with the role `admin`. If you do not have them, give the steps below to the administrator of Kyberware.

The endpoint must start with `https://`. Only loopback addresses, for example `localhost`, permit `http://`. For a
different test host, set `allowInsecureHttp: true`.

### Prepare Kyberware

1. Find the app that belongs to your website: `kyberware apps list`. Each SDK key belongs to an iOS app or an Android
   app. The installations and the events of your website then belong to this app. If the list does not have your app,
   register it first
   ([Android](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/sdk/android/README.md#prepare-kyberware),
   [iOS](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/sdk/ios/README.md#prepare-kyberware)).
2. Create an SDK key of its own for the website: `kyberware apps sdk-keys create <app>`. Kyberware shows the key only
   one time.
3. If your page finds the short link of a visitor or records login hints, run
   `kyberware workspace edit --consent-mode full`. This command needs the role `owner`, and it changes the consent mode
   of the whole tenant.
4. **Verification:** Run `kyberware apps sdk-keys list <app>`. The list must have the new key.

A website needs no association file. For the smart banner, your app must open short links. The guides of the
[Android SDK](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/sdk/android/README.md#deep-links) and of
the [iOS SDK](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/sdk/ios/README.md#deep-links) describe
this.

## Install

The package is not on npm yet. Each release from `1.0.0-b1` on has it as a file.

1. Download the package into the folder of your project. In Windows PowerShell 5.1, write `curl.exe` in place of `curl`.

   ```sh
   curl -fsSLO https://github.com/MAGORS-organisation/Kyberware.NET/releases/download/v1.0.0-a3/magors-kyberware-web-1.0.0-a3.tgz
   ```

2. Check the signature of the package, as
   [SECURITY.md](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/SECURITY.md#verifying-releases)
   describes. The signature is a file with the same address and `.sigstore.json` at its end.

**With a bundler,** continue with these steps:

1. Install the package:

   ```sh
   npm install ./magors-kyberware-web-1.0.0-a3.tgz
   ```

2. If your `.gitignore` has the line `*.tgz`, add the line `!magors-kyberware-web-*.tgz` below it.
3. Add the file to your version control. Each computer that builds your site needs it.
4. **Verification:** Run `npm ls @magors/kyberware-web`. The output must have the version of this guide.

**Without a bundler,** continue with these steps:

1. Unpack the package:

   ```sh
   tar -xzf magors-kyberware-web-1.0.0-a3.tgz
   ```

2. Copy the file `package/dist/kyberware.global.js` to your own server.
3. **Verification:** Open the address of this file in a browser. The browser must show the code.

## Start the SDK

The SDK sends nothing to Kyberware before the visitor gives a consent.

> **WARNING — Credential Security:** Each person can read a key in a page. With an API key (`kyberware_…`), this person
> has access to your tenant. Use only an SDK key (`kybsdk_…`) in the page.

1. Create the client in a module of your site, for example `kyberware.ts`:

   ```ts
   import { createKyberware } from '@magors/kyberware-web';

   export const kyberware = createKyberware({
     endpoint: 'https://go.example.com',
     sdkKey: 'kybsdk_…',
   });
   ```

2. Import this module in the script of each page: `import './kyberware';`.
3. Write `console.log(kyberware.version);` into the module for a moment.
4. **Verification:** Open a page. The console of the browser must show the version of this guide, and no warning of
   Kyberware.

**Without a bundler,** add these lines to your pages in place of steps 1 and 2. Write the line of step 3 into the second
script:

```html
<script src="/vendor/kyberware.global.js"
        data-endpoint="https://go.example.com"
        data-sdk-key="kybsdk_…"></script>
<script>
  const kyberware = Kyberware.getInstance();
</script>
```

The SDK reads the attributes only from the script element that runs. An element of the page with other values has no
effect.

- **`async` and `defer`:** you can use them. The second script can then run before the SDK, so call
  `Kyberware.getInstance()` in the `load` event of the page.
- **`type="module"`:** do not use it. The browser then does not tell the SDK which script runs, and the page does not get
  the object `Kyberware`. The SDK starts nothing, and the console shows one warning.
- **Tag manager:** some tag managers remove the attributes of a script. In this case, let the tag manager run this code:

  ```js
  const script = document.createElement('script');
  script.src = '/vendor/kyberware.global.js';
  script.dataset.endpoint = 'https://go.example.com';
  script.dataset.sdkKey = 'kybsdk_…';
  script.onload = () => console.log(Kyberware.getInstance().version);
  document.head.append(script);
  ```

The object `Kyberware` also has the names that the examples import, for example `Kyberware.isDeterministic()`. No
attribute of the script gives a consent. Use `setConsent()` for this ([Consent and Privacy](#consent-and-privacy)).

The verification does not check the endpoint and the SDK key. The first request checks them, for example in the
[test of a match](#test-a-match).

## Deep Links

On a phone, the smart banner opens your app from your page. Its button is a short link. If the app is not on the phone,
the short link leads to the app store.

1. Create a short link that opens your app. The role `editor` is enough for this command:

   ```sh
   kyberware links create https://www.example.com/promo/autumn --app com.example.shop --deeplink-path /promo/autumn
   ```

   In Git Bash on Windows, write `MSYS_NO_PATHCONV=1` before the command. Without it, Git Bash changes the path.

2. Show the smart banner with this short link:

   ```ts
   kyberware.showSmartBanner({
     appName: 'Example',
     openUrl: 'https://go.example.com/aB3xK9pQ',
     iconUrl: 'https://www.example.com/icon.png',
   });
   ```

3. **Verification:** Do the [test of a deep link](#test-a-deep-link).

- Without a bundler, you can use an attribute of the first script in place of step 2:
  `data-banner='{"appName":"Example","openUrl":"https://go.example.com/aB3xK9pQ"}'`.
- The smart banner is only for iOS and Android. After the visitor closes it, it does not open again for 7 days. The type
  `SmartBannerOptions` has options for this, and for the texts and the colors. A screen reader speaks your own texts in
  the language of the page, so set `lang` of `<html>`.
- `iconUrl` must start with `https://` or `data:image/`. The browser loads the icon also without a consent.
- If the visitor gave both consents on your page, add `?dl_consent=all` to `openUrl`. The interstitial, the page before
  the app store, then does not ask for the consent again.

## Matches and Deferred Deep Links

### Find the Short Link of a Visitor

A match is the connection between an installation and an earlier click on a short link. The control plane stores it as
an attribution. On a website, the installation is the browser of the visitor. `resolve()` asks the control plane for the
match. The answer has one only when all of these are true:

- The consent mode of the tenant is `full`, and the custom domain of the short link has no stricter consent mode.
- The visitor gave the attribution consent for the click. A short link that goes directly to a web page does not ask for
  it. In this case, add `?dl_consent=all` to the short link, but only for a visitor who gave both consents before.
- The visitor gave the attribution consent on your page, and your page gave it to the SDK
  ([Consent and Privacy](#consent-and-privacy)).

When the first two conditions are true, the address of your page has the parameter `dl_cid`. The SDK reads the click
from it.

1. Add this function to your site, for example in `short-link.ts`:

   ```ts
   import { KyberwareError, isDeterministic } from '@magors/kyberware-web';
   import { kyberware } from './kyberware';

   export async function findShortLink(): Promise<void> {
     try {
       const answer = await kyberware.resolve();
       if (isDeterministic(answer)) {
         // Use answer.link?.deeplinkPath, answer.link?.campaign, and answer.params (the UTM parameters).
       }
     } catch (error) {
       if (!(error instanceof KyberwareError)) throw error;
       // No answer, for example without a network.
     }
   }
   ```

2. Call the function on the page that the short link opens. Only the address of this page has `dl_cid`.
3. Call it again when the visitor gives the attribution consent.
4. If your page must act only one time on a match, store a note of your own.
5. **Verification:** Do the [test of a match](#test-a-match).

The answer can take up to two seconds. The edge node stores a click only after the redirect, and the control plane waits
for it.

The SDK keeps each answer for the tab, also an answer without a match. A new `dl_cid` in the address causes a new
request, if the stored answer has no deterministic match. After an answer, the SDK does not ask again for this click,
also when the visitor loads the page again. After an error, the next call asks again, also on a page without `dl_cid`.
Two equal calls at the same time share one request.

The control plane keeps the first match of an installation. Thus `resolve()` gives this match again at each later visit,
also after a click on a different short link.

Without `dl_cid`, a probabilistic match is possible. The control plane compares the network, the version of the
operating system, and the language with the earlier clicks. This is a guess, so `isDeterministic()` is `false`. The
method works only at the first `resolve()` of an installation. It is off by default, and only the administrator of
Kyberware can
[switch it on](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/README.md#switch-on-the-probabilistic-match).

With the option `probabilisticSignals: true`, the SDK also sends the device signals: the language, the screen size, and
the UTC offset. Of these signals, the control plane compares only the language. The option does not switch the method
off: without it, the control plane compares the network and the version of the operating system.

### Record a Login Hint

A login hint connects a click with an account. When the same user signs in to your app later, the app finds the short
link with it.

> **WARNING — Wrong Match:** The login key is a secret of the account. A person who can calculate it can connect an
> installation of this account with a different short link. A plain hash of an e-mail address or of a user number is not
> sufficient, because each person can calculate it. The control plane cannot check this. Make the key only on your
> server, as an HMAC of the user ID. The secret key of the HMAC must be in no app and on no page.

> **CAUTION — Personal Data:** The SDK sends the login key to the control plane. Never use an e-mail address or a user
> ID as the key.

1. Calculate the login key of the account on your own server. Give it only to the person who is signed in. Your app needs
   the same key later.

   > **CAUTION — Lost Match:** A click counts for one installation only, and the browser of the visitor is an
   > installation too. If your page calls `resolve()`, the browser gets the click of `dl_cid`, and your app gets no match
   > for it. Then give the address of the short link in step 2, as in the example.

2. Record the login hint when the visitor signs in. `url` is the address of the short link that leads to this page:

   ```ts
   const { accepted } = await kyberware.recordLoginHint({
     loginKey,
     url: 'https://go.example.com/aB3xK9pQ',
   });
   ```

3. Read `accepted`. It must be `true`.
4. **Verification:** Install your app on a device, and sign in with the same account. Then run
   `kyberware stats quality --last 1h`. The table `By method` must have the method `login`.

The SDK needs the attribution consent for this. If your page never calls `resolve()`, you can omit `url`. The SDK then
reads the click from `dl_cid` in the address of the page. But always give `url` when your page records the login hint
immediately after it opens, for example for a visitor who is signed in already. The edge node stores the click only after
the redirect. Until then, the control plane refuses a login hint without `url` if one of your custom domains has a
stricter consent mode.

A login hint is valid for 24 hours by default. If `accepted` is `false`, the control plane did not store the login hint,
and the answer has no `expiresAt`.

## Events

The SDK sends no event itself. Your page sends each event:

| Event | When | Call |
|---|---|---|
| `session` | The visitor starts to use the page. | `kyberware.track({ type: 'session' })` |
| `conversion` | The visitor does something that you count, for example a purchase. | `kyberware.track({ type: 'conversion', name: 'purchase', value: 24.9, currency: 'EUR' })` |
| `custom` | An event of your own. | `kyberware.track({ type: 'custom', name: 'search', properties: { category: 'shoes' } })` |

> **CAUTION — Personal Data:** The control plane stores the name and the properties of an event without a change. Do not
> put personal data into them.

- **Consent:** without the analytics consent, the SDK drops each event.
- **Delivery:** the SDK sends the events some seconds later, or when the visitor leaves the page. Without a network, it
  keeps up to 200 events for up to 30 days. When the SDK gets no answer, it can send an event again, and a control plane
  from `1.0.0-b1` on counts it one time. With the analytics consent alone, this is true only on the same page. Each page
  load then has a different installation ID, so an event that a later page sends again counts one more time.
- **Limit (default):** one installation can send 120 events at once, and then 60 events in one minute. The SDK sends the
  other events later.

## Consent and Privacy

The SDK never asks the visitor. Your consent tool asks for two consents, and your page gives each decision to the SDK:

- **Attribution consent:** Kyberware can connect the browser with an earlier click on a short link.
- **Analytics consent:** the SDK can store and send the events of your page.

Without a decision, the SDK works as after a refusal.
[docs/sdk-consent.md](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/docs/sdk-consent.md) has the
rules of all SDKs, and what the control plane stores.

> **WARNING — Lost Installation ID:** When the visitor withdraws the attribution consent, `setConsent()` deletes the
> installation ID. Without the ID, nobody can erase the data of this installation in the control plane. If you must
> erase it, first send the ID to your own server, at the place that the example shows.

1. Let your consent tool call this function after each decision of the visitor, also after a withdrawal:

   ```ts
   import { kyberware } from './kyberware';
   import { findShortLink } from './short-link';

   export function onDecision(analytics: boolean, attribution: boolean): void {
     const installId = kyberware.getInstallId();
     if (!attribution && installId !== null) {
       // Send installId to your own server here.
     }
     kyberware.setConsent({ analytics, attribution });
     if (attribution) void findShortLink();
   }
   ```

   When `setConsent()` returns, the data of a missing consent is not in the browser anymore.

2. **Verification:** Do the [test of a withdrawal](#test-the-events-and-a-withdrawal).

A withdrawal deletes nothing in the control plane. To delete the data there too,
[erase the data of the installation](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/docs/sdk-consent.md#erase-the-data-of-an-installation).

`createKyberware()` also has the option `consent`. A stored decision from `setConsent()` has priority over this option,
and other open tabs do not see a decision that is only in this option. Thus use `setConsent()`.

### What the SDK Stores and Sends

The SDK uses no cookies. It keeps this data in the browser. The option `storageNamespace` changes the first part of the
names.

| Entry | Storage | When |
|---|---|---|
| `kyberware.consent` | `localStorage` | After `setConsent()`: the decision, its time, and how often each consent changed |
| `kyberware.install_id` | `localStorage` | With the attribution consent: a random installation ID |
| `kyberware.resolve` | `sessionStorage` | With the attribution consent: the last answer of `resolve()`, and the click identifiers (`dl_cid`) for which the SDK asked in this tab |
| `kyberware.queue` | `localStorage` | With the analytics consent: the events, until the SDK sends them |
| `kyberware.banner.dismissed_until` | `localStorage` | After the visitor closes the smart banner |

A browser can refuse this storage or ignore what the SDK writes, and the storage can be full. The SDK then keeps the
data in memory until the page closes.

The SDK sends this data to the control plane:

| Request | Data |
|---|---|
| `resolve()` | Only with the attribution consent: the installation ID, the platform, the version of the system, and the consent decision. Also `dl_cid` and the UTM parameters of the address. If your page uses them, also `appVersion`, a login key, a claim code, and the device signals. |
| `recordLoginHint()` | Only with the attribution consent: the login key, `dl_cid` or the short link, and the consent decision. If your page uses it, also `deeplinkPath`. |
| Events | Only with the analytics consent: the events, the installation ID, and the platform. If your page uses it, also `appVersion`. |

The control plane stores `dl_cid` and the UTM parameters with the installation. Do not put personal data into UTM
parameters.

With the analytics consent alone, the events have a temporary installation ID that the SDK does not store. It changes at
each page load. Thus the statistics count each page load with events as one install.

## Verify on a Device

You need a phone with your app for the first test, and a browser with developer tools for the others.

### Test a Deep Link

1. Open your page in the browser of the phone. The smart banner must be at the bottom of the page.
2. **Verification:** Tap `Open`. The app must open the correct screen.

### Test a Match

1. Create a short link to a page with the SDK, for example `kyberware links create https://www.example.com/autumn`.
2. Open a private window of the browser.
3. Show the network requests in the developer tools of this window.
4. Open the short link with `?dl_consent=all` at its end. The address of your page must have the parameter `dl_cid`.
5. Give the attribution consent on your page.
6. **Verification:** Read the answer of the request to `/v1/resolve`. It must have `"matched":true`.

### Test the Events and a Withdrawal

1. Run `kyberware watch --last 10m` on your computer.
2. Give both consents on your page.
3. Do something that your page reports as a conversion. After some seconds, `Conversions` must go up by one.
4. Withdraw both consents.
5. **Verification:** Look at the storage of your site in the developer tools. Of the entries of Kyberware, only
   `kyberware.consent` can be there, and `kyberware.banner.dismissed_until` if you closed the smart banner.

## Troubleshooting

A failed call throws a `KyberwareError`. Its `code` is `config`, `network`, `timeout`, `http`, or `malformed`. If
`retriable` is `true`, the same call can work later. An error with the code `http` also has `status` and `problem`, and
it can have `retryAfterMs`.

| Symptom | Cause | Remedy |
|---|---|---|
| `network` for each request | The endpoint is not the host of the control plane, or your Content Security Policy does not permit it. | Correct the endpoint, or add it to `connect-src`. |
| `config` at the start | A value of the configuration is not valid. | Read the message. It names the value. |
| `resolve()` gives no match. | One of the conditions in [Find the Short Link of a Visitor](#find-the-short-link-of-a-visitor) is not true. Or the click is older than 30 days, it already has a match with a different installation, or the browser refuses each consent (`Sec-GPC: 1`). | Do the [test of a match](#test-a-match) with a new click. |
| The smart banner does not open. | The browser is not on iOS or Android, the visitor closed the smart banner before, or a value is not valid. | Read the console. Delete the entry `kyberware.banner.dismissed_until`. |
| HTTP `401` | The SDK key is wrong or revoked. | Run `kyberware apps sdk-keys list <app>`. |
| HTTP `429` | The installation or its network sent too many requests. By default, one installation can send 5 requests to `/v1/resolve` in one hour. | Wait for up to one hour. For a test, open a new private window. It is a new installation. |

## Update the SDK

From `1.0.0-b1` on, the public classes and functions of the SDK are a stable interface.
[docs/api-stability.md](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/docs/api-stability.md) says how
they can change.

1. Read the section of the new release in
   [CHANGELOG.md](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/CHANGELOG.md).
2. Delete the old file from your project.
3. Do the steps of [Install](#install) with the new version.
4. **Verification:** Read `kyberware.version` in a page. It must be the new version.

## Remove the SDK

1. Remove the calls, the package, and its file from your site.
2. Add this script to your pages. It deletes the data of the SDK in the browsers of your visitors:

   ```html
   <script>
     for (const name of ['consent', 'install_id', 'queue', 'banner.dismissed_until']) {
       localStorage.removeItem('kyberware.' + name);
     }
     sessionStorage.removeItem('kyberware.resolve');
   </script>
   ```

   > **WARNING — Other Pages:** After step 3, each page and each app with this SDK key gets HTTP `401`. You cannot undo
   > this. Make sure that nobody uses the key anymore.

3. Revoke the SDK key: `kyberware apps sdk-keys revoke <app> <key>`.
4. **Verification:** Run `kyberware apps sdk-keys list <app>`. The list must show the key as `revoked`.

The control plane deletes the events of your website when their retention time ends, 30 days by default. It keeps the
installations and their attributions until you
[erase them](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/docs/sdk-consent.md#erase-the-data-of-an-installation)
or remove the app.

## Develop the SDK

You need Node.js 22 or later.

```sh
npm ci
npm run lint && npm run typecheck && npm test && npm run build && npm run size
```

`npm pack` makes the package. `npm run consumer -- <package.tgz>` installs it in an empty project and compiles
`consumer/consumer.ts` there, a file that uses each public name.
