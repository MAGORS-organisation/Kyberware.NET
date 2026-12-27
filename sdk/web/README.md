# @kyberware/web

The web SDK for [Kyberware](https://github.com/MAGORS-organisation/Kyberware.NET#readme), the
self-hosted deep-linking and attribution service. It runs in the browser and does five things:
- asks which link brought a visitor;
- records a login hint, so that an app installed later can be matched to the visit;
- batches events, and drops any event tracked while analytics consent is missing;
- keeps the visitor's consent decision;
- optionally shows a smart banner that opens or installs your app.

MIT-licensed. Version `1.0.0-a3`, an alpha.

## Install

Each release from `1.0.0-b1` on has the package as a file. Download it into the folder of your project, and
install it from there:

```sh
curl -fsSLO https://github.com/MAGORS-organisation/Kyberware.NET/releases/download/v1.0.0-a3/kyberware-web-1.0.0-a3.tgz
npm install ./kyberware-web-1.0.0-a3.tgz
```

In Windows PowerShell 5.1, write `curl.exe` instead of `curl`.

Each computer that builds your site needs this file, so add it to your version control. If your `.gitignore`
has the line `*.tgz`, add the line `!kyberware-web-*.tgz` below it.

The package has an ES module, a CommonJS module, and the type declarations. It has no dependencies.

For a site without a bundler, the package also has `dist/kyberware.global.js`, a single file (under 10 kB
gzipped). Copy it from `node_modules/@kyberware/web` to your own server. If you do not use npm, unpack the
package with `tar -xzf`: the file is then in `package/dist`.

The release has a signature for the package.
[SECURITY.md](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/SECURITY.md#verifying-releases)
says how to verify it.

## Use

```ts
import { createKyberware } from '@kyberware/web';

const kyberware = createKyberware({
  endpoint: 'https://go.example.com', // the host that routes /v1/* to Kyberware's control plane
  sdkKey: 'kybsdk_…',                  // an SDK key of this site's app: kyberware apps sdk-keys create <app>
});

// From your consent tool. Events tracked before analytics consent are dropped, not kept.
kyberware.setConsent({ analytics: true, attribution: true });

const result = await kyberware.resolve();
if (result.matched && result.link?.deeplinkPath) {
  // Route to result.link.deeplinkPath. result.params carries the link's UTM parameters.
}

kyberware.track({ type: 'conversion', name: 'signup', value: 0 });
```

- **Endpoint:** with the shipped Compose file and the chart's default values this is your link
  domain; with the chart's production profile it is `ingress.controlHost`. It must be `https:`;
  plain `http:` is accepted only for loopback addresses, unless you set `allowInsecureHttp`.
- **Matching:** a match needs the tenant in consent mode `full`, no stricter consent mode on the domain
  of the link, and the visitor's attribution consent. Otherwise `resolve()` answers without a match.
  Without the attribution consent, it answers at once and sends no request, so call it again after the
  visitor agrees. It also answers without a match when the visitor withdraws this consent while the
  request runs.
- **Errors:** a failed call raises a `KyberwareError`. It carries `code` (`network`, `timeout`, `http`
  and so on), the HTTP `status`, the server's problem document in `problem`, `retryAfterMs`, and
  `retriable`, which says whether to try again.
- **Login hints:** `recordLoginHint({ loginKey })` lets an app installed later recognise the same
  person after they sign in. Use a pseudonymous key such as a hash of the account ID; the server
  re-keys it before storing it. When the server refuses the hint, `accepted` is `false` and
  `expiresAt` is absent.

### Without a bundler

```html
<script src="/vendor/kyberware.global.js"
        data-endpoint="https://go.example.com"
        data-sdk-key="kybsdk_…"
        data-banner='{"appName":"Example","openUrl":"https://go.example.com/aB3xK9pQ"}'></script>
<script>
  // From your consent tool; consent cannot be granted from markup.
  Kyberware.getInstance().setConsent({ analytics: true, attribution: true });
</script>
```

## Privacy

The [consent rules](https://github.com/MAGORS-organisation/Kyberware.NET/blob/master/docs/sdk-consent.md)
are the same in each SDK. They say what the SDK stores, sends, and deletes when the visitor gives or
withdraws a consent.

- **Consent:** analytics and attribution consent are separate and default to `false`. A stored
  decision wins over the `consent` passed to `createKyberware`. The SDK reads the stored decision before
  each use. So a tab that is already open, and a page that the browser shows again from its back/forward
  cache, use a new decision from their next call on. This is true only for a decision from `setConsent()`.
  If you pass the decision only to `createKyberware`, load the page again when the event `pageshow` has
  `persisted: true`.
- **What leaves the browser:** before consent, the SDK sends nothing to Kyberware. `resolve()` and
  `recordLoginHint()` send a request only with attribution consent, and `track()` only with analytics
  consent. The smart banner loads its icon from the address in `iconUrl`, also without consent.
- **Events without consent:** an event tracked without analytics consent is dropped. When the visitor
  withdraws this consent, the SDK deletes the events that it has not sent yet. It also deletes them at
  the start of each page that does not have this consent.
- **Installation ID:** with attribution consent, the SDK creates a random ID and keeps it in the
  browser. When the visitor withdraws this consent, the SDK deletes the ID and the stored answer of
  `resolve()`. It also deletes them at the start of each page that does not have this consent. To erase
  the data on the server too, read `getInstallId()` before the withdrawal. With analytics consent alone,
  the events have a temporary ID that the SDK does not store. It changes at each page load, so the
  statistics count each page load with events as one install. If the visitor gives the attribution
  consent on the same page, this ID becomes the installation ID. After a withdrawal and a new consent,
  the page has a new ID. A click counts for one installation only, so `resolve()` does not give the
  match of this click again.
- **Device signals:** they are attached only when `probabilisticSignals` is enabled and attribution
  consent was given.
- **Consent mode of the tenant:** it decides what the server stores, and whether the server matches an
  installation to a click. It does not limit what the page sends. In `off`, the server stores nothing
  that the page sends, except the installation ID in its rate limits, for one hour at most by default.
  In the other modes, it stores the installation ID, the platform, the app version and the events.
- **Storage:** the SDK uses no cookies. It keeps these entries in the browser. The option
  `storageNamespace` changes the first part of their names.

  | Entry | Storage | When |
  |---|---|---|
  | `kyberware.consent` | `localStorage` | after `setConsent()`: the decision, its time, and how often each consent changed |
  | `kyberware.queue` | `localStorage` | with analytics consent, until the events are sent |
  | `kyberware.install_id` | `localStorage` | with attribution consent |
  | `kyberware.resolve` | `sessionStorage` | with attribution consent: the last answer of `resolve()` |
  | `kyberware.banner.dismissed_until` | `localStorage` | after the visitor closes the smart banner |

  When the browser does not permit this storage or does not keep the data, or when the storage is full,
  the SDK keeps its state in memory until the page closes.

## Develop

```sh
npm ci
npm run lint && npm run typecheck && npm test && npm run build && npm run size
```

`npm pack` makes the package. `npm run consumer -- <package.tgz>` installs it in an empty project and
compiles `consumer/consumer.ts` there, a file that uses each public name.
