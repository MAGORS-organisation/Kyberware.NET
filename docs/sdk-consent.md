# Kyberware SDK Consent Rules

**Audience:** developers who add an SDK to an app or to a website, and persons who write its privacy notice.
**Purpose:** this file says what the SDKs store, send, and delete when the user gives or withdraws a consent. The rules
are the same for the Web SDK, the Android SDK, and the iOS SDK. Section 4 gives the differences.

On a website, the user is the visitor, the installation is the browser, and each page load is a start of the SDK. The
guides of the [Web SDK](../sdk/web/README.md), the [Android SDK](../sdk/android/README.md), and the
[iOS SDK](../sdk/ios/README.md) say how to give a decision to the SDK.

---

## 1. The Two Consents

- **Attribution consent:** Kyberware can connect the installation with an earlier click on a short link. `resolve()` can
  then give a match.
- **Analytics consent:** the SDK can store and send the events of your app or page.

The SDK never asks the user. Both consents are `false` until you give the decision of the user to the SDK:

- **With `setConsent()`:** the SDK stores the decision. After a restart, it is in force again, and it wins over the
  configuration.
- **In the configuration:** the SDK does not store the decision, so give it at each start. The iOS SDK does not send a
  refusal from the configuration to the control plane, because this refusal looks like the default. The Android SDK sends
  it only with a time (`timestampMillis`). Thus give a refusal of the user to `setConsent()`. For the control plane, a
  missing decision is the same as a refusal.

If the SDK cannot store a withdrawal, for example because the storage of the device is full, it deletes the stored
decision. The next start then uses the configuration. Thus set a consent in the configuration only when the user gave
it.

iOS can start an app before the first unlock of the device. Nobody can read the stored decision then, and the iOS SDK
permits nothing until the unlock.

## 2. Rules for the Attribution Consent

After a withdrawal, the SDK works as for a user that never agreed.

1. **No match without the consent:** `resolve()` answers without a match, also when the control plane has one. The SDK
   stores no match. The answer is not final (`expiresIn` is not zero), because the user can agree later.
2. **No evidence without the consent:** the SDK sends no install referrer, claim code, login key, device signals, or
   login hint.
3. **Withdrawal:** the SDK deletes the stored match and the install referrer before `setConsent()` returns. The Web SDK
   also deletes the installation ID, and each stored answer with its click identifiers.
4. **Change during a request:** the user can give or withdraw the consent while `resolve()` waits for the control plane.
   `resolve()` then answers without a match, and the SDK does not store the answer. Call it again after the user agrees.
5. **Start without the consent:** the SDK also deletes the data of rule 3 at its start. Thus the rules also apply when
   you give the decision only in the configuration.
6. **Consent after a refusal or a withdrawal:** an answer from a time without the consent does not count anymore. The
   next `resolve()` asks the control plane, and the SDK stores the new answer. The control plane keeps a match until you
   erase it. Thus an app gets the same match one more time after a withdrawal and a new consent. A page does not
   (section 4). If your app must act only one time on a match, store a note of your own. The note needs no click
   identifier, so it can stay after a withdrawal.

`resolveLink()` in the Android SDK and the iOS SDK is not part of these rules. It asks the control plane which screen a
short link opens, and it sends the installation ID. The SDK and the control plane do not store the answer.

## 3. Rules for the Analytics Consent

7. **Events:** without the consent, the SDK drops each event and does not keep it for later. A withdrawal deletes the
   events that wait, before `setConsent()` returns. A start without the consent deletes them too. The SDK cannot stop a
   request that is on its way.
8. **Independence:** the withdrawal of one consent does not delete the data of the other one.

An app can switch rule 7 off: `requireAnalyticsConsentForEvents(false)` in the Android SDK, and
`gateEventsOnAnalyticsConsent: false` in the iOS SDK. Do this only if you do not need the consent for your events.

The Android SDK and the iOS SDK send the event `first_open` one time for each installation. If a withdrawal deletes this
event, the SDK does not send it later. In these cases, the SDK can send it a second time:

- The SDK could not store that it sent the event, for example because the storage of the device was full or the process
  ended.
- An iOS app calls `configure(_:)` again while the first request runs.

## 4. Differences Between the SDKs

| Subject | Web SDK | Android SDK and iOS SDK |
| :--- | :--- | :--- |
| Installation ID | It exists only with the attribution consent. A withdrawal deletes it, and the next consent makes a new one. | The SDK creates it at its first start, also after a refusal. A withdrawal does not change it. |
| Events with the analytics consent alone | They have a temporary installation ID that the SDK does not store. If the visitor gives the attribution consent on the same page, this ID becomes the installation ID. | They have the installation ID. |
| Match after a withdrawal and a new consent | The page has a new installation ID, and a click counts for one installation only. Thus `resolve()` does not give the match of this click again. | `resolve()` gives the same match one more time. |
| `resolve()` without the attribution consent | It sends no request. | It sends the installation ID, the platform, the versions of the app and of the system, and the decision, if `setConsent()` recorded it or if it gives the analytics consent. Usually it does this at most once in 30 days. |
| `link_open` | Rule 7 applies to it. | Rule 7 does not apply to it, because it measures your own short link and not the user. The SDK also sends it without the analytics consent. It has the installation ID. |
| Links of other domains | The SDK reports no link itself. | The SDK reports only an `https` link on one of the `linkHosts` in the configuration. Without `linkHosts`, it reports no link. Write only your custom domain there, because the SDK sends these reports without a consent. |
| Several pages or processes | Before each use, the SDK reads the decision that `setConsent()` stored. Thus an open tab uses the decision of a different page from its next call on. With this call, it also deletes its own copy of the answer of `resolve()`. This is also true for a page from the back/forward cache of the browser. | Each process has its own copy of the decision, and it does not see a withdrawal in a different process. |
| What you must do for this | Use `setConsent()`. If you give the decision only in the configuration, load the page again when the event `pageshow` has `persisted: true`. | Start the Android SDK only in the main process. Give an app extension its own `storageNamespace`, and pass each decision to the app and to the extension. |
| Deletion of all data | Withdraw both consents. The decision stays, and the note that the visitor closed the smart banner. They have no identifier. | Call `Kyberware.deleteLocalData()`. It stops the SDK, and it deletes the installation ID, the decision, and all other data of the SDK on the device. |

If you need a consent for the installation ID, start the Android SDK or the iOS SDK only after the user agrees. When the
user withdraws this consent, call `deleteLocalData()`, and do not start the SDK again. The guides describe this.

## 5. Data in the Control Plane

The consent mode of the tenant decides what the control plane stores, and if it makes a match. It does not limit what
the SDK sends. A custom domain can have a stricter consent mode than its tenant.

| Consent mode | Data of the SDK in the control plane |
| :--- | :--- |
| `off` | None in the database. The rate limits keep the installation ID, the network of the request, and the unknown slugs, for one hour at most by default. |
| `aggregate_only` (default) | The installation ID, the platform, the version of the app, the time of the first request, and the events. Also that there is no match, or which short link opened the app after a `link_open`. |
| `full` | The same as in `aggregate_only`. With the attribution consent, also the match, the install referrer, and each login hint. A website has no install referrer: the control plane stores `dl_cid` and the UTM parameters of the address in its place. |

**Login key:** a login hint has only a hash of the login key, for [about two days](../README.md#lifetime-of-the-data).
The control plane compares the login key of `resolve()` with the login hints. It does not store this key, and also no
hash of it. After a match, the click identifier connects the installation with each login hint of the same click.

The login key is a secret of the account. Only your server makes it, as an HMAC with a secret key that is in no app and
on no page. Your server gives it only to the person who is signed in. A plain hash of an e-mail address or of a user
number is not sufficient, because each person can calculate it. The control plane cannot check this.

**Probabilistic match:** in the consent mode `full`, the administrator can switch on a comparison with earlier clicks.
The control plane then compares the network, the version of the operating system, and the language, but only with the
attribution consent. No option of an SDK switches this method off
([Switch On the Probabilistic Match](../README.md#switch-on-the-probabilistic-match)).

If only the custom domain has the consent mode `off`, the control plane does not store a `link_open` with a URL on this
domain. [Privacy and Data Lifecycle](../README.md#privacy-and-data-lifecycle) says how long the control plane keeps the
data.

### Erase the Data of an Installation

A withdrawal deletes nothing in the control plane. The SDK cannot delete data there, because each person can read the
SDK key in an app or a page. Your server erases the data.

**Prerequisites:** a server of your own, the host of the management API, and an API key with the role `owner`. If the
key has scopes, it needs `keys:write`. By default, the host is your custom domain. With `values-production.yaml` of the
Helm chart, it is the host in `ingress.controlHost`.

1. Read the installation ID in the app or the page. Use `getInstallId()` in the Web SDK, and `installId` in the others.
2. Send the installation ID to your server.

   > **WARNING — Lost Installation ID:** Step 3 deletes the installation ID on the device. Without the ID, nobody can
   > erase the data of this installation in the control plane. Do step 2 first.

3. Delete the data on the device. In an app, call `deleteLocalData()`. In a page, withdraw both consents. If you do not
   do this, the SDK sends the installation ID again, and the control plane stores it again.

   > **WARNING — Irreversible Data Loss:** Step 4 deletes the installation, its attributions, and its events. You
   > cannot get them back. First make sure that the installation ID belongs to this user.

4. Send this request from your server to the control plane. As an alternative, use the command
   [`privacy erase`](cli.md#privacy) of the CLI client:

   ```sh
   curl -X DELETE -H "Authorization: Bearer $KYBERWARE_API_KEY" https://go.example.com/api/v1/privacy/installs/<install-id>
   ```

   In the answer, `erased_installs`, `erased_attributions`, or `erased_sdk_events` must be more than `0`. If all three
   are `0`, the installation ID is wrong, or the control plane has no data for it.
5. **Verification:** Send the same request again. This time, all three numbers must be `0`.

Some data stays, because it has no installation ID, or because it is a copy outside PostgreSQL, for example in your
webhook endpoints. [`privacy`](cli.md#privacy) has the list.

## 6. Older SDKs

From `1.0.0-b1` on, `POST /v1/resolve` gives a stored match only to a request with the attribution consent. Thus an SDK
of `1.0.0-a1` to `1.0.0-a3` also gets no match from the control plane after a withdrawal. But the match can still be on
the device. Only an update of the SDK in the app deletes it:

- **Android SDK of `1.0.0-a1` to `1.0.0-a3`:** it keeps the match after each withdrawal. Without `linkHosts` in the
  configuration, it also reports each `http(s)` link that opens the app, also of other domains and without a consent.
- **iOS SDK of `1.0.0-a1` to `1.0.0-a3`:** it keeps the match when the app gives the decision only in the configuration.
  It deletes the match when the app gives the withdrawal to `setConsent(_:)` or `updateConsent(_:)`.
