# Kyberware SDK Consent Rules

**Audience:** developers that add an SDK to an app or to a website, and persons that write its privacy notice.
**Purpose:** this file says what the SDKs store, send, and delete when the user gives or withdraws a consent. The rules
are the same for the Web SDK, the Android SDK, and the iOS SDK. Section 4 gives the differences.

---

## 1. The Two Consents

- **Attribution consent:** `resolve()` can connect this installation with the click on a short link that came before
  it.
- **Analytics consent:** the SDK can store and send the events of your app or page.

Both are `false` until you give the decision of the user to the SDK, with `setConsent()` or in the configuration. The
SDK never asks the user. It stores the decision from `setConsent()`. After a restart, this decision is in force again,
and it wins over the configuration.

If the SDK cannot store a withdrawal, for example because the storage of the device is full, it deletes the decision
that it stored before. The next start then uses the configuration. Thus set a consent in the configuration only when
the user gave it.

## 2. Rules for the Attribution Consent

After a withdrawal, the SDK works as for a user that never agreed.

1. **No match without the consent:** without it, `resolve()` answers without a match, and the SDK stores no match.
   This is also true when the server still has one. The answer is not final (`expiresIn` is not zero), because the
   user can agree later.
2. **No evidence without the consent:** the SDK sends no install referrer, claim code, login key, device signals, or
   login hint.
3. **Withdrawal:** the SDK deletes the stored match and the install referrer before `setConsent()` returns. The Web
   SDK also deletes the installation ID, and with it each stored answer.
4. **Change during a request:** the user can give or withdraw the consent while `resolve()` waits for the server. The
   SDK then does not store the answer, and `resolve()` answers without a match. Call it again after the user agrees.
5. **Start without the consent:** the SDK also deletes the data of rule 3 at its start. Thus the rules also apply when
   you give the decision only in the configuration.
6. **Consent given later, or again:** an answer from a time without the consent does not count anymore. Thus the next
   `resolve()` asks the server, and the SDK stores the new answer. The server keeps a match until you erase it, so an
   app gets the same match one more time after a withdrawal and a new consent. If your app must not act two times on
   one match, keep a note of your own. It needs no click identifier, so it can stay after a withdrawal.

`resolveLink()` in the Android SDK and the iOS SDK is not part of these rules. It asks the server which screen a short
link opens, and sends the installation ID. The SDK and the server do not store the answer.

## 3. Rules for the Analytics Consent

7. **Events:** without the consent, the SDK drops each event and does not keep it for later. When the user withdraws
   the consent, the SDK deletes the events that it has not sent yet, before `setConsent()` returns. A start without
   the consent deletes them too. The SDK cannot stop a request that is already on its way.
8. **Independence:** the withdrawal of one consent does not delete the data of the other one.

- The SDK of an app sends the event `first_open` one time for each installation. If a withdrawal deletes this event,
  the SDK does not send it later. The SDK can send it a second time only after a withdrawal that it could not store
  (section 1).
- An app can switch rule 7 off: `requireAnalyticsConsentForEvents(false)` in the Android SDK, and
  `gateEventsOnAnalyticsConsent: false` in the iOS SDK. Do this only if you do not need the consent for your events.

## 4. Differences Between the SDKs

| Subject | Web SDK | Android SDK and iOS SDK |
| :--- | :--- | :--- |
| Installation ID | It exists only with the attribution consent. A withdrawal deletes it, and the next consent makes a new one. With the analytics consent alone, the events have a temporary ID that the SDK does not store. If the visitor gives the attribution consent on the same page, this ID becomes the installation ID. | The SDK creates it at its first start, whatever the consent is. A withdrawal does not change it. |
| `resolve()` without the attribution consent | It sends no request. | It sends the installation ID, the platform, the versions of the app and of the system, and the decision, usually once in 30 days. |
| `link_open` | Rule 7 applies to it. | Rule 7 does not apply to it, because it measures your own short link and not the user. The SDK also sends it without the analytics consent. |
| Several pages | A tab that is already open uses the decision of a different tab only from its next page load. A page that the browser shows again from its back/forward cache uses the stored decision at once. | Not applicable. |
| Deletion of everything | Withdraw both consents. Only the decision and the note that the user closed the smart banner stay, without an identifier. | Call `Kyberware.deleteLocalData()`. It stops the SDK, and deletes the installation ID, the decision, and all other data of the SDK on the device. |

If you need a consent for the installation ID, start the Android SDK or the iOS SDK only after the user agrees. When
the user withdraws this consent, call `deleteLocalData()`, and do not start the SDK again.

## 5. Data on the Server

The consent mode of the tenant and of the domain decides what the server stores, and whether it makes a match. See
[Privacy and Data Lifecycle](../README.md#privacy-and-data-lifecycle).

A withdrawal deletes nothing on the server. An SDK cannot delete data there, because each person can read the SDK key
in an app. To erase the data of an installation:

1. Read the installation ID (`getInstallId()` in the Web SDK, `installId` in the others) and send it to your own
   server. In a page, do this before the withdrawal. In an app, do it before `deleteLocalData()`. After that, the SDK
   does not know the ID anymore.
2. On your server, call `DELETE /api/v1/privacy/installs/{install_id}` with an API key, or use the command
   [`privacy erase`](cli.md#privacy) of the CLI.

From `1.0.0-b1` on, `POST /v1/resolve` gives a stored match only to a request with the attribution consent. Thus an
older SDK gets no match from the server after a withdrawal either. But the match can still be on the device, and only
an update of the SDK in the app deletes it:

- **Android SDK of `1.0.0-a1` to `1.0.0-a3`:** it keeps the match after each withdrawal.
- **iOS SDK of `1.0.0-a1` to `1.0.0-a3`:** it keeps the match when the app gives the decision only in the
  configuration. It deletes the match when the app gives the withdrawal to `setConsent(_:)` or `updateConsent(_:)`.
