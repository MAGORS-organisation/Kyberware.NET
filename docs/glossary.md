# Kyberware Glossary

**Audience:** software developers, system administrators, technical writers, and AI agents (MCP).  
**Standards compliance:** STN ISO 704, ASD-STE100, STN EN IEC/IEEE 82079-1, and STN 01 6910  

This document defines the approved technical terms for Kyberware. Use these exact terms in all code, CLI help texts, MCP tool schemas, and user documentation. Do not use deprecated synonyms.

---

## 1. Architecture Components

| Approved Term (EN) | Slovak Equivalent (SK) | Definition (ASD-STE100 & ISO 704) | Deprecated Synonyms |
| :--- | :--- | :--- | :--- |
| **Control plane** | Riadiaca rovina | A backend service (`kyberware-control`) that manages configuration, API keys, SDK event ingestion, background workers, and attribution matching. | Admin server, management backend |
| **Edge node** | Hraničný uzol | A stateless backend service (`kyberware-edge`) that resolves short links, serves association files, and redirects visitors with minimal latency. | Redirect server, worker node |
| **Tenant** | Nájomca | An isolated organizational workspace inside Kyberware that owns its domains, mobile apps, short links, and analytics data. The CLI client calls it a workspace. | Organization, workspace (in the API), account |
| **Instance operator** | Prevádzkovateľ inštancie | The owners of the tenant that administers the whole instance. They manage all tenants and decide abuse reports. | Superuser, root admin |
| **CLI client** | Príkazový klient | A standalone cross-platform executable (`kyberware`) that sends administrative commands to the control plane over HTTPS. | Console tool, admin script |
| **MCP server** | Server MCP | A Model Context Protocol interface that exposes Kyberware management and analytical tools to AI agents. | AI plugin, agent bridge |

---

## 2. Links & Platform Routing

| Approved Term (EN) | Slovak Equivalent (SK) | Definition (ASD-STE100 & ISO 704) | Deprecated Synonyms |
| :--- | :--- | :--- | :--- |
| **Short link** | Krátky odkaz | A compact URL on a registered domain that routes a visitor to a web target, a mobile app, or an app store. | Vanity URL, shortened link, alias |
| **Slug** | Identifikátor odkazu | The unique path segment at the end of a short link that identifies a specific routing rule. | Short code, hash, path ID |
| **Campaign** | Kampaň | A named set of values, for example UTM parameters and routing rules, that the control plane copies into a new short link. The CLI client calls it a template. | Link template (in the API) |
| **App** | Aplikácia | A mobile app of a tenant that is registered in Kyberware with its bundle ID or its package name. The management API calls it an application. | Application (outside of the API) |
| **A/B bucket** | Skupina testu A/B | A number from 0 to 99 that Kyberware calculates from the click identifier. The percentages of an A/B test divide these numbers among its variants. | A/B variant (for the number) |
| **Deep link** | Hlboký odkaz | A URI scheme or universal path that opens a specific screen or content item inside an installed mobile app. | In-app link, app route |
| **Deferred deep link** | Odložený hlboký odkaz | A deep link that opens a specific screen inside a mobile app after the visitor installs and opens the app for the first time. | Post-install link, delayed link |
| **Interstitial** | Prechodová stránka | An intermediate web page that Kyberware shows to mobile visitors to open the installed app or direct them to the app store. | Splash page, landing page |
| **Association file** | Asociačný súbor | A JSON metadata file (`apple-app-site-association` or `assetlinks.json`) that proves domain ownership to iOS or Android. | Verification file, well-known config |
| **Custom domain** | Vlastná doména | A domain name owned by a tenant that points to an edge node through a DNS `CNAME` record. | Branded domain, white-label host |

---

## 3. Attribution & Privacy

| Approved Term (EN) | Slovak Equivalent (SK) | Definition (ASD-STE100 & ISO 704) | Deprecated Synonyms |
| :--- | :--- | :--- | :--- |
| **Attribution** | Atribúcia | The process that connects a mobile app install or conversion event to the specific short link click that preceded it. | Install tracking, conversion matching |
| **App installation** | Inštalácia aplikácie | One copy of a mobile app on one device, or one browser that uses the Web SDK. The statistics and the CLI client call it an install. | App instance |
| **Match** | Zhoda | The connection that the control plane finds between one app installation and one earlier click on a short link. The control plane stores it as an attribution. | Hit |
| **Claim code** | Nárokovací kód | A short-lived alphanumeric token on an iOS interstitial that deterministically links a click to a post-install app session. | Match token, iOS pin |
| **Install referrer** | Odkazovač inštalácie | A signed metadata string from Google Play that deterministically identifies the click that initiated an Android app install. | Play referrer, store token |
| **Login hint** | Prihlasovacia nápoveda | A temporary identifier recorded by the web SDK before user registration that matches a web click to a subsequent app sign-in. | Auth hint, user match key |
| **Probabilistic match** | Pravdepodobnostné párovanie | A heuristic attribution method that connects a click to an install through shared device signals when deterministic tokens are absent. | Fingerprinting, heuristic match |
| **Consent mode** | Režim súhlasu | A tenant privacy setting (`off`, `aggregate_only`, or `full`) that controls which data about visitors and app installations Kyberware stores, and whether it matches a click to an installation. | Privacy level, GDPR mode |
| **Attribution consent** | Súhlas s atribúciou | The decision of a user that Kyberware can connect the installation with an earlier click on a short link. | Tracking consent |
| **Analytics consent** | Súhlas s analytikou | The decision of a user that an SDK can store and send the events of an app or a page. | Statistics consent |
| **Installation ID** | Identifikátor inštalácie | A random UUID (`install_id`) that an SDK creates for one installation of an app or for one browser. | Device ID, user ID |

---

## 4. Security & Credentials

| Approved Term (EN) | Slovak Equivalent (SK) | Definition (ASD-STE100 & ISO 704) | Deprecated Synonyms |
| :--- | :--- | :--- | :--- |
| **API key** | Kľúč API | A secret credential hashed with Argon2id that authenticates administrative requests from the CLI client or external backend systems. | Auth token, admin secret |
| **SDK key** | Kľúč SDK | A restricted credential embedded in client apps that grants write access only to public SDK ingestion routes (`/v1/*`). | Public key, client token |
| **Bootstrap owner key** | Zavádzací kľúč vlastníka | An initial owner API key (`KYBERWARE_BOOTSTRAP_INITIAL_API_KEY`) that provisions the first tenant on an empty database. | Root key, initial secret |
| **Database role** | Databázová rola | A role of the PostgreSQL server with which a service or the database migration signs in. It is not the role of an API key, for example `owner`. | Database user, DB account |
| **Master secret** | Hlavný tajný kľúč | A high-entropy cryptographic key (`KYBERWARE_MASTER_SECRET`) that derives deterministic slug permutations and internal signatures. | Root secret, encryption key |
| **Webhook signing key** | Podpisový kľúč webhookov | A key pair of the instance that signs webhook deliveries, by default with Ed25519. The control plane publishes the public key at `/.well-known/jwks.json` and replaces the pair regularly. | Webhook certificate, JWKS key |
| **Outbox** | Odosielacia fronta | A transactional database table that stores domain events before background workers deliver them as signed webhooks. | Event queue, webhook buffer |
