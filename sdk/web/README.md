# @kyberware/web

The web SDK for [Kyberware](../../README.md), the self-hosted deep-linking and attribution service.
It runs in the browser and does five things:
- asks which link brought a visitor;
- records a login hint, so that an app installed later can be matched to the visit;
- batches events, and drops any event tracked while analytics consent is missing;
- keeps the visitor's consent decision;
- optionally shows a smart banner that opens or installs your app.

MIT-licensed. Version `1.0.0-a3-dev`, an alpha.

## Install

The package is not on npm yet. Build it from this repository and install the tarball; `npm pack`
builds it and writes `kyberware-web-1.0.0-a3-dev.tgz`:

```sh
cd sdk/web
npm ci
npm pack
cd /path/to/your/app
npm install /path/to/kyberware-web-1.0.0-a3-dev.tgz
```

The package ships an ES module, a CommonJS build and type declarations. It also ships
`dist/kyberware.global.js`, a single-file build (under 10 kB gzipped) for sites without a bundler.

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
- **Errors:** a failed call raises a `KyberwareError`. It carries `code` (`network`, `timeout`, `http`
  and so on), the HTTP `status`, the server's problem document in `problem`, `retryAfterMs`, and
  `retriable`, which says whether to try again.
- **Login hints:** `recordLoginHint({ loginKey })` lets an app installed later recognise the same
  person after they sign in. Use a pseudonymous key such as a hash of the account ID; the server
  re-keys it before storing it.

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

- **Consent:** analytics and attribution consent are separate and default to `false`. A stored
  decision wins over the `consent` passed to `createKyberware`.
- **Without consent:** an event tracked without analytics consent is dropped, and withdrawing that
  consent also clears the queue.
- **Device signals:** they are attached only when `probabilisticSignals` is enabled and attribution
  consent was given.
- **Consent mode of the tenant:** it decides what the server stores about a click, and whether the
  server matches an installation to a click. It does not limit what the page sends: in each mode, also
  in `off`, the server stores the installation ID, the platform, the app version and the events.
- **Storage:** the SDK keeps its state (an installation ID, the consent decision and the event queue)
  in `localStorage`, under the namespace `kyberware`.

## Develop

```sh
npm ci
npm run lint && npm run typecheck && npm test && npm run build && npm run size
```
