"""The data of the test installation, what must stay the same, and what is in flight while the release changes."""

from __future__ import annotations

import functools
import json
import re
import time
import traceback
import urllib.parse
import uuid
from pathlib import Path

import rows
from hooks import Receiver, data_of, signature_problem
from installation import Answer, Installation, errors_in, hide, wait_for

IPHONE = (
    "Mozilla/5.0 (iPhone; CPU iPhone OS 18_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) "
    "Version/18.5 Mobile/15E148 Safari/604.1"
)
ANDROID = "Mozilla/5.0 (Linux; Android 16; Pixel 9) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Mobile Safari/537.36"
CRAWLER = "facebookexternalhit/1.1 (+http://www.facebook.com/externalhit_uatext.php)"
DESKTOP = (
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36"
)
VISITORS = {"desktop": DESKTOP, "iphone": IPHONE, "android": ANDROID, "crawler": CRAWLER}
CONSENT = {"analytics": True, "attribution": True}

# What an old release does wrong, and the release whose changelog says so. The check does not run on it.
KNOWN_DEFECTS = {("1.0.0-a1", "replay-dead"): "1.0.0-a2"}

# What the data is made for: the short links that do not redirect a computer, and what each API key gets for the short links,
# the API keys, the tenants, and one short link of the first tenant. Two releases can also give the same wrong answer.
CLOSED = {"later": 404, "archived": 404, "quarantined": 410, "deleted": 404, "suspended tenant": 404}
RIGHTS = {
    "owner": [200, 200, 200, 200],
    "admin": [200, 200, 403, 200],
    "scoped": [403, 403, 403, 403],
    "expired": [401, 401, 401, 401],
    "revoked": [401, 401, 401, 401],
    "other tenant": [200, 200, 403, 404],
    "suspended tenant": [401, 401, 401, 401],
}

# What PostgreSQL says about a connection, not about a release: it starts or stops, or a move stops a pod in the middle of an
# answer. A statement that a service gives up ("canceling statement") is not in this list: it can wait for a migration. "The
# database system is in recovery mode" is not in it either: PostgreSQL says this after a crash.
LOST_CONNECTIONS = (
    "the database system is starting up",
    "the database system is shutting down",
    "connection to client lost",
)

APP_STORE = "https://apps.apple.com/app/id123456789"
GOOGLE_PLAY = "https://play.google.com/store/apps/details?id=com.example.shop"


def app_or_store(path: str) -> list[dict]:
    return [
        {
            "id": "ios",
            "when": {"platform": ["ios"]},
            "then": {"action": "app_or_store", "deeplink_path": path, "store_url": APP_STORE},
        },
        {
            "id": "android",
            "when": {"platform": ["android"]},
            "then": {"action": "app_or_store", "deeplink_path": path, "store_url": GOOGLE_PLAY},
        },
        {"id": "default", "then": {"action": "web", "url": "https://example.com/web" + path}},
    ]


def known_part(now: object, before: object) -> object:
    """An answer without its new members: docs/api-stability.md allows a release to add one."""
    if isinstance(now, dict) and isinstance(before, dict):
        return {name: known_part(now[name], value) for name, value in before.items() if name in now}
    return now


class Checks:
    """The results. A failed check does not stop the test: the list of all failures says more than the first one."""

    def __init__(self) -> None:
        self.phase = ""
        self.results: list[tuple[str, bool, str]] = []

    def __call__(self, good: bool, text: str, detail: object = "") -> bool:
        line = text if good or detail == "" else f"{text}: {str(detail)[:600]}"
        self.results.append((self.phase, bool(good), line))
        print(("   ok    " if good else "   FAIL  ") + line, flush=True)
        return bool(good)

    def same(self, now: object, before: object, text: str) -> bool:
        good = now == before
        if not good and isinstance(now, dict) and isinstance(before, dict):  # only the members that are different
            names = [name for name in {**before, **now} if now.get(name) != before.get(name)]
            now, before = ({name: values.get(name) for name in names} for values in (now, before))
        return self(good, text, "" if good else f"was {before!r}, is {now!r}")

    def group(self, *actions) -> None:
        """Each action does its checks. One that ends early is a failure, and the next one still runs."""
        for action in actions:
            try:
                action()
            except Exception as error:
                name = getattr(action, "func", action).__name__
                place = traceback.extract_tb(error.__traceback__)[-1]
                self(
                    False,
                    name.strip("_").replace("_", " "),
                    f"{type(error).__name__}: {error} ({Path(place.filename).name}, line {place.lineno})",
                )

    @property
    def failed(self) -> list[tuple[str, str]]:
        return [(phase, text) for phase, good, text in self.results if not good]


class Data:
    def __init__(self, installation: Installation, receiver: Receiver, checks: Checks) -> None:
        self.on = installation
        self.receiver = receiver
        self.check = checks
        self.keys: dict[str, str] = {"owner": installation.owner_key}
        self.links: dict[str, dict] = {}
        self.before: dict[str, object] = {}
        self.flying: dict[str, object] = {}
        self.valkey = ""
        self.run = 0

    # ---- calls ---------------------------------------------------------------------------------

    def api(
        self,
        method: str,
        path: str,
        body: object = None,
        *,
        key: str = "owner",
        expect: tuple[int, ...] = (200, 201, 202, 204),
        headers: dict[str, str] | None = None,
    ) -> Answer:
        content = None if body is None else json.dumps(body, ensure_ascii=False).encode()
        answer = self.on.request(
            method,
            path,
            body=content,
            headers={
                **({"Authorization": f"Bearer {self.keys[key]}"} if key else {}),
                **({"Content-Type": "application/json"} if content is not None else {}),
                **(headers or {}),
            },
        )
        if expect and answer.status not in expect:
            raise AssertionError(f"{method} {path} answers {answer.status}: {answer.text[:600]}")
        return answer

    def visit(self, slug: str, agent: str = DESKTOP, query: str = "") -> Answer:
        return self.on.request("GET", f"/{slug}{query}", headers={"User-Agent": agent, "Accept-Language": "en"})

    def click(self) -> str:
        """The identifier of a new click whose visitor agreed. It is in the address to which the edge node redirects."""
        location = self.visit(self.links["generated"]["slug"], query="?dl_consent=all").headers["location"]
        click = urllib.parse.parse_qs(urllib.parse.urlsplit(location).query)["dl_cid"][0]
        wait_for(
            lambda: self.on.sql(f"select count(*) from click_events where click_id = '{click}'"),
            lambda count: count == "1",
            20,
            f"the click {click} is not stored",
        )
        return click

    def resolve(self, install: str, **given: str) -> dict:
        return self.api(
            "POST",
            "/v1/resolve",
            {
                "install_id": install,
                "platform": "android",
                "app_version": "1.0",
                "os_version": "16",
                "consent": CONSENT,
                **given,
            },
            key="sdk",
        ).json

    def claim_code_page(self, answer: Answer) -> str | None:
        found = re.search(r'class="kyberware-code"[^>]*>([A-Z0-9]{6})<', answer.text)
        return found[1] if found else None

    # ---- the old release -----------------------------------------------------------------------

    def seed(self, release: str) -> None:
        on, api = self.on, self.api
        address = self.receiver.start(on.host_address())
        localhost = api("POST", "/api/v1/domains", {"host": "localhost", "is_default": True}).json["id"]
        silent = api("POST", "/api/v1/domains", {"host": "silent.example.com", "consent_mode_override": "off"}).json[
            "id"
        ]
        counted = api(
            "POST", "/api/v1/domains", {"host": "counted.example.com", "consent_mode_override": "aggregate_only"}
        ).json["id"]
        unused = api("POST", "/api/v1/domains", {"host": "unused.example.com"}).json["id"]
        api("PATCH", f"/api/v1/domains/{unused}", {"is_active": False})
        api("PATCH", f"/api/v1/domains/{counted}", {"default_og": {"title": "Shop", "site_name": "Example"}})
        api("POST", f"/api/v1/domains/{localhost}/verify")

        # 1.0.0-b1 gives the templates a new route and does not know min_app_version anymore (docs/api-stability.md, 4.1). The
        # releases before it have both, so an upgrade has to keep what they stored.
        frozen = api("GET", "/api/v1/campaigns", expect=()).status == 200
        campaign = api(
            "POST",
            "/api/v1/campaigns" if frozen else "/api/v1/links/templates",
            {"name": "Zľava – jar", "utm": {"utm_source": "newsletter"}, "tags": ["spring"]},
        ).json["id"]
        ios = api(
            "POST",
            "/api/v1/apps",
            {
                "platform": "ios",
                "bundle_id": "com.example.shop",
                "team_id": "ABCDE12345",
                "store_id": "123456789",
                "custom_scheme": "shop",
                "domain_ids": [localhost, counted],
                **({} if frozen else {"min_app_version": "2.0"}),
            },
        ).json["id"]
        android = api(
            "POST",
            "/api/v1/apps",
            {
                "platform": "android",
                "bundle_id": "com.example.shop",
                "custom_scheme": "shop",
                "cert_fingerprints": [":".join(["AB"] * 32)],
                "domain_ids": [localhost],
            },
        ).json["id"]
        self.keys["sdk"] = api("POST", f"/api/v1/apps/{android}/sdk-keys").json["secret"]
        removed = api("POST", f"/api/v1/apps/{ios}/sdk-keys").json
        self.keys["revoked sdk"] = removed["secret"]
        api("DELETE", f"/api/v1/apps/{ios}/sdk-keys/{removed['id']}")

        bodies = {
            "custom": {
                "slug": "promo",
                "target_url": "https://example.com/promo?a=1&b=%C5%BE",
                "title": "Jar – výpredaj 50 %",
                "description": "Popis",
                "tags": ["spring", "zľava"],
                "utm": {"utm_source": "newsletter", "utm_medium": "email"},
                "campaign_id": campaign,
                "og": {"title": "Jar", "description": "Popis", "image_url": "https://example.com/jar.png"},
            },
            "generated": {"target_url": "https://example.com/generated", "deeplink_path": "/product/42"},
            "app": {
                "slug": "app",
                "target_url": "https://example.com/app",
                "deeplink_path": "/product/7",
                "routing_rules": app_or_store("/product/7"),
            },
            "rules": {
                "slug": "rules",
                "target_url": "https://example.com/rules",
                "routing_rules": [
                    {"id": "blocked", "when": {"language": ["xx"]}, "then": {"action": "block"}},
                    {
                        "id": "split",
                        "when": {
                            "platform": ["android"],
                            "ab": [{"variant": "a", "percent": 50}, {"variant": "b", "percent": 50}],
                        },
                        "then": {"action": "web", "url": "https://example.com/split"},
                    },
                    {
                        "id": "window",
                        "when": {"time_window": {"from": "2020-01-01T00:00:00Z", "to": "2020-02-01T00:00:00Z"}},
                        "then": {"action": "web", "url": "https://example.com/window"},
                    },
                    {"id": "default", "then": {"action": "web", "url": "https://example.com/rules"}},
                ],
            },
            "expiring": {
                "slug": "until-2099",
                "target_url": "https://example.com/until",
                "expires_at": "2099-01-01T00:00:00Z",
                "expired_url": "https://example.com/over",
            },
            "expired": {
                "slug": "over",
                "target_url": "https://example.com/until",
                "starts_at": "2020-01-01T00:00:00Z",
                "expires_at": "2021-01-01T00:00:00Z",
                "expired_url": "https://example.com/over",
            },
            "later": {"slug": "later", "target_url": "https://example.com/later", "starts_at": "2099-01-01T00:00:00Z"},
            "edited": {"slug": "edited", "target_url": "https://example.com/first"},
            "archived": {
                "slug": "switched-off",  # 1.0.0-a1 and a2 refuse a slug of 8 letters
                "target_url": "https://example.com/archived",
            },
            "quarantined": {"slug": "quarantined", "target_url": "https://example.com/quarantined"},
            "deleted": {"slug": "deleted", "target_url": "https://example.com/deleted"},
            "longest": {"slug": "l" * 64, "target_url": "https://example.com/longest"},
            "silent": {"slug": "silent", "domain_id": silent, "target_url": "https://example.com/silent"},
            "counted": {"slug": "counted", "domain_id": counted, "target_url": "https://example.com/counted"},
        }
        for name, body in bodies.items():
            self.links[name] = api("POST", "/api/v1/links", {"domain_id": localhost, **body}).json
        edited, quarantined = self.links["edited"]["id"], self.links["quarantined"]["id"]
        for number in (2, 3):
            api(
                "PATCH",
                f"/api/v1/links/{edited}",
                {"target_url": f"https://example.com/version-{number}", "change_note": f"Zmena {number}"},
            )
        api("POST", f"/api/v1/links/{self.links['archived']['id']}/archive")
        report = {
            "url": "https://localhost/quarantined",
            "reason": "phishing",
            "details": "It asks for a password.",
            "reporter_email": "reporter@example.com",
        }
        api("POST", "/abuse-reports", report, key="")
        api("POST", f"/api/v1/admin/links/{quarantined}/quarantine", {"reason": "phishing"})
        api("DELETE", f"/api/v1/links/{self.links['deleted']['id']}")
        many = "".join(
            json.dumps(
                {
                    "ref": str(n),
                    "link": {"domain_id": localhost, "target_url": f"https://example.com/many/{n}", "tags": ["many"]},
                }
            )
            + "\n"
            for n in range(300)
        )
        answer = on.request(
            "POST",
            "/api/v1/links/bulk",
            body=many.encode(),
            headers={"Authorization": f"Bearer {self.keys['owner']}", "Content-Type": "application/x-ndjson"},
        )
        created = [json.loads(line) for line in answer.text.splitlines()]
        assert len(created) == 300 and all(line["ok"] for line in created), answer.text[:600]

        # After the import, so that its 300 short links make no deliveries.
        self.hooks = {
            "accepted": api(
                "POST",
                "/api/v1/webhooks",
                {"url": f"{address}/accepted", "event_types": ["link.created", "attribution.created"]},
            ).json,
            "refused": api(
                "POST", "/api/v1/webhooks", {"url": f"{address}/refused", "event_types": ["link.created"]}
            ).json,
        }
        self.receiver.answers["/refused"] = 410
        for number in range(3):
            api(
                "POST",
                "/api/v1/links",
                {"domain_id": localhost, "target_url": f"https://example.com/announced/{number}"},
            )

        self._seed_keys_and_tenants()
        hide(*self.keys.values(), *(hook["secret"] for hook in self.hooks.values()))
        self._seed_installs()
        self._seed_old_clicks(localhost)
        if release not in ("1.0.0-a1", "1.0.0-a2"):
            self._rotate_the_signing_key()

        # The start of the control plane runs each worker once: the rollups count the clicks of all months.
        on.restart_control()
        wait_for(
            lambda: on.sql("select coalesce(sum(clicks), 0) from click_rollup_daily"),
            lambda total: int(total) >= 1200,
            90,
            "the rollups do not count the old clicks",
        )
        wait_for(
            lambda: on.sql("select count(*) from webhook_deliveries where status = 'dead'"),
            lambda count: int(count) > 0,
            60,
            "no delivery is dead",
        )
        self.before = self._read()
        self.on.save("before.json", json.dumps(self.before, indent=1, ensure_ascii=False))
        self._is_as_planned(self.before)

    def _seed_keys_and_tenants(self) -> None:
        api, sql = self.api, self.on.sql
        for name, body in {
            "admin": {"name": "CI", "role": "admin"},
            "scoped": {"name": "Reports", "role": "viewer", "scopes": ["analytics:read"]},
            "expired": {"name": "Old", "role": "owner", "expires_at": "2099-01-01T00:00:00Z"},
            "revoked": {"name": "Leaked", "role": "owner"},
            "other tenant": {"name": "Other", "role": "owner"},
            "suspended tenant": {"name": "Suspended", "role": "owner"},
        }.items():
            answer = api("POST", "/api/v1/api-keys", body).json
            self.keys[name] = answer["secret"]
            if name == "revoked":
                api("DELETE", f"/api/v1/api-keys/{answer['id']}")
            if name == "expired":
                sql(f"update api_keys set expires_at = now() - interval '1 day' where id = '{answer['id']}'")
            if name.endswith("tenant"):
                # Only single sign-on gives a second tenant its first key, so this key moves to it.
                tenant = api(
                    "POST",
                    "/api/v1/tenants",
                    {"slug": name.replace(" ", "-"), "name": name, "consent_mode": "aggregate_only"},
                ).json["id"]
                sql(f"update api_keys set tenant_id = '{tenant}' where id = '{answer['id']}'")
                domain = api("POST", "/api/v1/domains", {"host": f"{name.split()[0]}.example.com"}, key=name).json["id"]
                self.links[name] = api(
                    "POST",
                    "/api/v1/links",
                    {"domain_id": domain, "slug": "theirs", "target_url": "https://example.com/theirs"},
                    key=name,
                ).json
                if name.startswith("suspended"):
                    api("PATCH", f"/api/v1/tenants/{tenant}", {"status": "suspended"})
        deleted = api("POST", "/api/v1/tenants", {"slug": "deleted-tenant", "name": "Deleted"}).json["id"]
        api("DELETE", f"/api/v1/tenants/{deleted}")

    def _seed_installs(self) -> None:
        click = self.click()
        first = self.resolve("install-referrer", referrer=f"utm_source=google-play&dl_cid={click}")
        assert first["match_type"] == "install_referrer", first
        assert self.resolve("install-organic", referrer="utm_source=google-play")["matched"] is False
        opened = self.api(
            "POST",
            "/v1/events",
            {
                "install_id": "install-direct",
                "platform": "ios",
                "events": [
                    {"type": "link_open", "url": f"https://localhost/{self.links['generated']['slug']}"},
                    {
                        "type": "conversion",
                        "name": "purchase",
                        "value": 12.5,
                        "currency": "EUR",
                        "properties": {"plan": "pro"},
                    },
                ],
            },
            key="sdk",
        ).json
        assert opened["accepted"] == 2, opened
        self.resolve("install-erased", referrer="utm_source=google-play")
        self.api("DELETE", "/api/v1/privacy/installs/install-erased")

    def _seed_old_clicks(self, domain: str) -> None:
        """1,200 clicks in 120 days, in daily partitions. Only an installation with its own RawDays keeps them."""
        self.on.sql("""
            DO $$
            DECLARE d date;
            BEGIN
              -- As the owner of the table: a migration that changes click_events needs the rights on each partition.
              EXECUTE format('SET LOCAL ROLE %I', (SELECT tableowner FROM pg_tables WHERE schemaname = 'public' AND tablename = 'click_events'));
              FOR d IN SELECT ((now() AT TIME ZONE 'UTC')::date - g)::date FROM generate_series(2, 121) g LOOP
                EXECUTE format('CREATE TABLE IF NOT EXISTS click_events_p%s PARTITION OF click_events FOR VALUES FROM (%L) TO (%L)',
                               to_char(d, 'YYYYMMDD'), d::timestamp AT TIME ZONE 'UTC', (d + 1)::timestamp AT TIME ZONE 'UTC');
              END LOOP;
            END $$;
            INSERT INTO click_events (occurred_at, tenant_id, link_id, click_id, ip_hash, ua_family, os_family, device_class, country, language, channel, decision, consent_mode)
            SELECT date_trunc('day', now(), 'UTC') - make_interval(days => 2 + n % 119, hours => n % 24), l.tenant_id, l.id, 'old-' || n, decode(md5(n::text), 'hex'),
                   'Chrome', 'Windows', 'desktop', 'SK', 'sk', 'browser', 'web_redirect', 'aggregate_only'
              FROM generate_series(1, 1200) n, links l WHERE l.slug = 'promo';
            -- The first pass of the rollups is over. Without its watermark, the next one starts at the oldest click.
            DELETE FROM analytics_rollup_state;""")

    def _rotate_the_signing_key(self) -> None:
        """A key that the rotation made: with a period of one day, the second pass stores it. Then its day is over."""
        self.on.set_rotation_days(1)
        wait_for(
            lambda: self.on.sql("select count(*) from signing_keys where purpose = 'webhook'"),
            lambda count: int(count) >= 2,
            200,
            "the rotation stores no key",
        )
        self.on.set_rotation_days(90)
        self.on.sql(
            "update signing_keys set not_before = not_before - interval '25 hours', not_after = not_after - interval '25 hours' where purpose = 'webhook'"
        )

    # ---- what must stay the same ---------------------------------------------------------------

    def _read(self) -> dict[str, object]:
        """What visitors, apps, receivers and clients of the API get. Values that belong to one request are masked."""
        seen: dict[str, object] = {}
        for name, link in self.links.items():
            host = link["host"]
            for visitor, agent in VISITORS.items():
                path = f"/{link['slug']}?_dl=preview"
                answer = (
                    self.on.request("GET", path, headers={"User-Agent": agent, "Accept-Language": "en"})
                    if host == "localhost"
                    else self.on.on_edge(host, path, {"User-Agent": agent, "Accept-Language": "en"})
                )
                seen[f"short link {name}, {visitor}"] = self._essence(answer)
        aasa = {
            "localhost": self.on.request("GET", "/.well-known/apple-app-site-association").json,
            "counted.example.com": self.on.on_edge(
                "counted.example.com", "/.well-known/apple-app-site-association"
            ).json,
        }
        seen["apps in the association files for iOS"] = {
            host: [detail["appIDs"] for detail in file["applinks"]["details"]] for host, file in aasa.items()
        }
        seen["paths that no app opens"] = sorted(
            {
                part.get("/", "#" + part.get("#", ""))
                for file in aasa.values()
                for detail in file["applinks"]["details"]
                for part in detail["components"]
                if part.get("exclude")
            }
        )
        seen["apps in the association file for Android"] = [
            entry["target"] for entry in self.on.request("GET", "/.well-known/assetlinks.json").json
        ]
        for name in self.keys:
            if not name.endswith("sdk"):
                seen[f"API key {name}"] = {
                    path: self.api("GET", path, key=name, expect=()).status
                    for path in (
                        "/api/v1/links?limit=1",
                        "/api/v1/api-keys",
                        "/api/v1/tenants",
                        f"/api/v1/links/{self.links['custom']['id']}",
                    )
                }
        # A release that reads a column which is gone answers 500 on the routes of this table, and only there.
        seen["routes of the API"] = {
            path: self.api("GET", path, expect=()).status
            for path in (
                "/api/v1/abuse-reports",
                "/api/v1/apps",
                "/api/v1/domains",
                "/api/v1/tenants/me",
                "/api/v1/webhooks",
                "/api/v1/webhooks/deliveries",
                f"/api/v1/links/{self.links['edited']['id']}/versions",
            )
        }
        for name in ("sdk", "revoked sdk"):
            seen[f"SDK key {name}"] = self.api(
                "POST", "/v1/resolve-link", {"url": "https://localhost/app", "platform": "ios"}, key=name, expect=()
            ).status
        for install in ("install-referrer", "install-organic"):
            answer = self.resolve(install)
            seen[f"install {install}"] = [
                answer["matched"],
                answer["match_type"],
                answer.get("click_id"),
                answer.get("link", {}).get("id"),
            ]
        seen["direct open"] = self.api(
            "POST", "/v1/resolve-link", {"url": "https://localhost/app", "platform": "ios"}, key="sdk"
        ).json["link"]
        seen["keys of the webhooks"] = sorted(
            key["kid"] for key in self.on.request("GET", "/.well-known/jwks.json").json["keys"]
        )
        seen["key that signs the webhooks"] = self.api(
            "POST", f"/api/v1/webhooks/{self.hooks['accepted']['id']}/test"
        ).json.get("signing_key_id")
        seen["clicks of the last months"] = self._old_clicks()
        seen["short links in the list"] = sorted(link["id"] for link in self._all_links())
        return seen

    @staticmethod
    def _essence(answer: Answer) -> list:
        mask = lambda text: re.sub(r"dl_cid(=|%3D)[^&\"'%]+", r"dl_cid\1…", text)
        addresses = (
            sorted(set(re.findall(r'(?:href|content)="((?:https?|shop|itms-apps|intent|market)[^"]*)"', answer.text)))
            if answer.status == 200
            else []
        )
        return [answer.status, mask(answer.headers.get("location", "")), [mask(address) for address in addresses]]

    def _old_clicks(self) -> int:
        end = time.strftime("%Y-%m-%dT00:00:00Z", time.gmtime(time.time() - 86400))
        start = time.strftime("%Y-%m-%dT00:00:00Z", time.gmtime(time.time() - 125 * 86400))
        for path in (
            "/api/v1/analytics/timeseries",
            "/api/v1/analytics/clicks",
        ):  # the name from 1.0.0-b1, and the one before
            answer = self.api("GET", f"{path}?from={start}&to={end}&grain=day", expect=())
            if answer.status == 200:
                return sum(point["clicks"] for point in answer.json["points"])
        raise AssertionError(f"the statistics answer {answer.status}: {answer.text[:300]}")

    def _all_links(self) -> list[dict]:
        found, cursor = [], ""
        while True:
            page = self.api("GET", f"/api/v1/links?limit=100{cursor}").json
            found += page["items"]
            if not page.get("next_cursor"):
                assert len({link["id"] for link in found}) == len(found), "the list has a short link two times"
                return found
            cursor = "&cursor=" + urllib.parse.quote(page["next_cursor"])

    def _is_as_planned(self, seen: dict[str, object]) -> None:
        """The comparisons say only "the same". So the answers of the start must be the ones for which the data is made."""
        assert set(CLOSED) <= set(self.links), "a closed short link is not in the data"
        links = {name: seen[f"short link {name}, desktop"][0] for name in self.links}
        assert links == {name: CLOSED.get(name, 302) for name in self.links}, f"the short links answer {links}"
        rights = {name: list(seen[f"API key {name}"].values()) for name in RIGHTS}
        assert rights == RIGHTS, f"the API keys get {rights}"
        assert set(seen["routes of the API"].values()) == {200}, seen["routes of the API"]
        assert [seen["SDK key sdk"], seen["SDK key revoked sdk"]] == [200, 401], "an SDK key has other rights"
        assert seen["clicks of the last months"] == 1200, f"the statistics have {seen['clicks of the last months']} clicks"
        assert seen["paths that no app opens"] and seen["keys of the webhooks"], "a list is empty"

    # ---- before a move -------------------------------------------------------------------------

    def prepare_move(self) -> None:
        """Things that one release starts and the next one ends. Each of them is used once."""
        self.run += 1
        self.receiver.answers["/accepted"] = 503  # its deliveries wait
        key = f"idempotency-{uuid.uuid4()}"
        body = {
            "domain_id": self.links["custom"]["domain_id"],
            "target_url": f"https://example.com/in-flight/{self.run}",
        }
        page = self.visit("app", IPHONE)
        token = re.search(r'name="token" value="([^"]+)"', page.text)
        code = self.claim_code_page(self.visit("app", IPHONE, "?dl_consent=all"))
        assert token and code, page.text[:2000]
        # One for the check with the entries of Valkey, and one for the check without them.
        hints = [
            {"login_key": f"user-{self.run}-{number}@example.com", "click_id": self.click(), "consent": CONSENT}
            for number in (1, 2)
        ]
        for hint in hints:
            assert self.api("POST", "/v1/login-hints", hint, key="sdk").json["accepted"] is True
        self.flying = {
            "claim code": code,
            "token": token[1].replace("&#x2B;", "+").replace("&amp;", "&"),
            "click": self.click(),
            "logins": hints,
            "key": key,
            "body": body,
            "link": self.api("POST", "/api/v1/links", body, headers={"Idempotency-Key": key}).json["id"],
        }
        self.valkey = self.on.start_of_valkey()
        self.tables = rows.take(self.on.sql)

    # ---- after a move --------------------------------------------------------------------------

    def after_move(self, started: float) -> None:
        self.started = started
        self.check.group(
            self._entries_of_valkey,
            self.stored_values,
            self.same_answers,
            self.settings_of_the_operator,
            self.database_roles,
            self._tokens_in_flight,
            self._consent_form_in_flight,
            self._request_in_flight,
            self._deliveries_in_flight,
            self._new_data,
            self._consent_modes,
            self._no_service_ended,  # before the next check starts the edge nodes again
            self._from_the_database,
        )

    def _entries_of_valkey(self) -> None:
        """A move does not empty Valkey, so the first answers come from entries of the release before, and they show that this
        release can read them. Only when a new Compose file changes the service `valkey`, its container is new."""
        if self.on.start_of_valkey() != self.valkey:
            print("   --    the old entries of Valkey: not checked, because this move started Valkey again", flush=True)

    def _from_the_database(self) -> None:
        """The same questions without a cache. Some minutes after a move, the entries of the release before are gone. A release
        that reads the old rows of PostgreSQL in a wrong way does its harm only then."""
        self.on.empty_the_caches()
        source = ", from the database"
        self.check.group(
            functools.partial(self.same_answers, source),
            functools.partial(self._login_hint, 2, source),
            functools.partial(self._consent_modes, source),
        )

    def stored_values(self) -> None:
        differences = rows.compare(self.on.sql, self.tables)
        self.check(
            not differences, "each stored value of the release before is still there", "; ".join(map(str, differences))
        )

    def same_answers(self, source: str = "") -> None:
        check, now = self.check, self._read()
        for name, before in self.before.items():
            if name in ("keys of the webhooks", "paths that no app opens", "short links in the list"):  # it can have more
                check(
                    set(before) <= set(now[name]),
                    f"{name}: all {len(before)} are still there{source}",
                    f"missing {sorted(set(before) - set(now[name]))}",
                )
            else:
                check.same(known_part(now[name], before), before, f"{name}{source}")

    def settings_of_the_operator(self) -> None:
        partitions = int(self.on.sql("select count(*) from pg_inherits where inhparent = 'click_events'::regclass"))
        self.check(
            partitions >= 120, "RawDays of the operator counts: the partitions of four months are there", partitions
        )
        status = self.on.inside(
            "control", ["curl", "-s", "-o", "/dev/null", "-w", "%{http_code}", "http://127.0.0.1:8081/metrics"]
        )
        self.check.same(status, "200", "ExposePrometheusMetrics of the operator counts")

    def database_roles(self) -> None:
        """With the role that owns the tables, a service has no error, but it also has too many rights."""
        for node in (1, 2):
            self.on.on_edge("localhost", "/readyz", node=node)  # it asks PostgreSQL, so each edge node has a connection
        wrong = self.on.wrong_roles(
            self.on.sql(
                "SELECT DISTINCT usename, application_name FROM pg_stat_activity WHERE application_name LIKE 'kyberware-%'"
            )
        )
        roles = " and ".join(sorted(set(self.on.roles().values())))
        self.check(not wrong, f"the services sign in to PostgreSQL with {roles}", ", ".join(wrong))

    def _no_service_ended(self) -> None:
        """Docker and Kubernetes start a service again that ends by itself, and it is healthy some seconds later. Without an
        exception, for example at the memory limit, its log says nothing."""
        ended = self.on.restarts()
        self.check(not ended, "no service ended by itself", "; ".join(ended))

    def logs(self) -> None:
        """The last check of a move: it also sees the errors that the checks before it made, and the clients."""
        self._no_service_ended()
        for service in ("edge", "control"):
            bad = errors_in(self.on.logs(service, self.started))
            self.check(not bad, f"the log of {service} has no error", bad)
        if self.on.migrated:
            # The migration bundle writes no levels. This is its last word when each migration is applied.
            log = self.on.logs("migrate", self.started).strip()
            self.check(log.endswith("\nDone."), "the log of migrate ends with Done.", log[-600:])
        self.on.sql(f"do $$ begin raise log 'upgrade test, move {self.run}'; end $$")
        lines = self.on.logs("postgres", self.started).splitlines()
        assert any(f"LOG:  upgrade test, move {self.run}" in line for line in lines), "PostgreSQL has a different log"
        bad = {line[:300] for line in lines if re.search(r"\b(ERROR|FATAL|PANIC): |was terminated by signal", line)}
        bad = sorted(line for line in bad if not any(text in line for text in LOST_CONNECTIONS))
        self.check(not bad, "PostgreSQL reports no error", bad)

    def _tokens_in_flight(self) -> None:
        check, flying, run = self.check, self.flying, self.run
        answer = self.resolve(f"install-code-{run}", claim_code=flying["claim code"])
        check(
            answer["match_type"] == "claim_code" and answer["link"]["deeplink_path"] == "/product/7",
            "a claim code of the release before finds its click",
            answer,
        )
        again = self.api(
            "POST",
            "/v1/resolve",
            {
                "install_id": f"install-code-again-{run}",
                "platform": "ios",
                "claim_code": flying["claim code"],
                "consent": CONSENT,
            },
            key="sdk",
            expect=(),
        )
        check(
            again.status == 400 and again.json.get("reason") == "consumed",
            "the same claim code does not work twice",
            again.text,
        )
        answer = self.resolve(f"install-click-{run}", referrer=f"dl_cid={flying['click']}")
        check(
            answer["match_type"] == "install_referrer" and answer.get("click_id") == flying["click"],
            "an install referrer of the release before finds its click",
            answer,
        )
        self._login_hint(1)

    def _login_hint(self, number: int, source: str = "") -> None:
        hint = self.flying["logins"][number - 1]
        answer = self.resolve(f"install-login-{self.run}-{number}", login_key=hint["login_key"])
        self.check(
            answer["match_type"] == "login" and answer.get("click_id") == hint["click_id"],
            f"a login hint of the release before finds its click{source}",
            answer,
        )

    def _consent_form_in_flight(self) -> None:
        check, flying = self.check, self.flying
        form = {
            "headers": {"User-Agent": IPHONE, "Content-Type": "application/x-www-form-urlencoded"},
            "body": urllib.parse.urlencode({"token": flying["token"]}).encode(),
        }
        page = self.on.request("POST", "/_dl/consent", **form)
        check(
            page.status == 200 and self.claim_code_page(page) is not None,
            "the consent form of an open page of the release before is accepted",
            page.status,
        )
        check.same(
            self.on.request("POST", "/_dl/consent", **form).status, 404, "the same consent form is not accepted twice"
        )

    def _request_in_flight(self) -> None:
        flying = self.flying
        answer = self.api(
            "POST", "/api/v1/links", flying["body"], headers={"Idempotency-Key": flying["key"]}, expect=()
        )
        self.check(
            answer.status == 201 and answer.json["id"] == flying["link"],
            "a repeated request with its Idempotency-Key makes no second short link",
            answer.text,
        )

    def _deliveries_in_flight(self) -> None:
        check, flying = self.check, self.flying
        self.receiver.deliveries.clear()
        self.receiver.answers.pop("/accepted", None)
        waiting = wait_for(
            lambda: [item for item in list(self.receiver.deliveries) if data_of(item).get("link_id") == flying["link"]],
            lambda found: found,
            120,
            f"no delivery for the short link {flying['link']}",
        )
        key_set = self.on.request("GET", "/.well-known/jwks.json").json
        problem = signature_problem(waiting[0], self.hooks["accepted"]["secret"], key_set)
        check(problem is None, "a webhook delivery that waited arrives, and both signatures are correct", problem)

        if corrected := KNOWN_DEFECTS.get((self.on.release, "replay-dead")):
            print(f"   --    replay-dead: not checked, {corrected} corrects it", flush=True)
            return
        dead = int(self.on.sql("select count(*) from webhook_deliveries where status = 'dead'"))
        self.receiver.answers.pop("/refused", None)
        count = self.api("POST", "/api/v1/webhooks/deliveries/replay-dead").json["replayed_count"]
        left = wait_for(
            lambda: self.on.sql("select count(*) from webhook_deliveries where status <> 'delivered'"),
            lambda number: number == "0",
            120,
            "deliveries are not sent",
        )
        self.receiver.answers["/refused"] = 410
        check(count == dead > 0 and left == "0", f"replay-dead sends {dead} dead deliveries again", count)

    def _new_data(self) -> None:
        check, run = self.check, self.run
        known = {link["slug"] for link in self._all_links()}
        link = self.api(
            "POST",
            "/api/v1/links",
            {"domain_id": self.links["custom"]["domain_id"], "target_url": f"https://example.com/new/{run}"},
        ).json

        def addresses() -> set[str]:
            """What each edge node answers by itself. The first answer also puts the short link into its memory."""
            return {
                self.on.on_edge("localhost", f"/{link['slug']}", node=node).headers.get("location", "").split("?")[0]
                for node in (1, 2)
            }

        found = addresses()
        check(
            link["slug"] not in known and found == {f"https://example.com/new/{run}"},
            f"a new short link /{link['slug']} works on each edge node",
            found,
        )
        target = f"https://example.com/changed/{run}"
        changed = self.api("PATCH", f"/api/v1/links/{link['id']}", {"target_url": target}).json
        wait_for(addresses, lambda now: now == {target}, 15, "a change does not reach each edge node")
        check(changed["version"] == 2, "a change reaches each edge node", changed["version"])
        entries = int(self.on.sql(f"select count(*) from audit_log where subject_id = '{link['id']}'"))
        check(entries >= 2, "the audit log has the new changes", entries)
        wait_for(
            lambda: self.on.sql("select count(*) from webhook_deliveries where status = 'dead'"),
            lambda count: int(count) > 0,
            60,
            "no new delivery is dead",
        )

    def _consent_modes(self, source: str = "") -> None:
        """What a click event has, in the consent mode of its domain."""
        for name, wanted in {"silent": "off|t|t", "counted": "aggregate_only|f|f"}.items():
            link = self.links[name]
            count = int(self.on.sql(f"select count(*) from click_events where link_id = {link['id']}"))
            self.on.on_edge(link["host"], f"/{link['slug']}?dl_consent=all")
            row = wait_for(
                lambda: (
                    self.on.sql(
                        f"select consent_mode, ip_hash is null, coalesce(ua_family, '') = '' from click_events where link_id = {link['id']} order by occurred_at desc limit 1"
                    )
                    if int(self.on.sql(f"select count(*) from click_events where link_id = {link['id']}")) > count
                    else ""
                ),
                bool,
                20,
                f"no click of {name}",
            )
            self.check.same(row, wanted, f"the consent mode of the domain {link['host']} counts{source}")

    # ---- the test of the test ------------------------------------------------------------------

    def the_comparison_finds_a_loss(self) -> None:
        """Spoils the installation at the end, and expects that the comparison names each loss."""
        losses = {
            "links: description changed": "update links set description = null where slug = 'promo'",
            "link_versions: 1 rows are lost": "delete from link_versions where id = (select min(id::text)::uuid from link_versions)",
            "click_events: ": "do $$ begin execute (select format('drop table %I', relname) from pg_class where relname like 'click_events_p%' order by relname limit 1); end $$",
            "domains: consent_mode_override changed": "update domains set consent_mode_override = null where host = 'silent.example.com'",
            "webhook_subscriptions: secret_encrypted changed": "update webhook_subscriptions set secret_encrypted = '\\x00'",
            "apps: the column team_id does not exist": "alter table apps drop column team_id",
            "campaigns: the table does not exist": "alter table campaigns rename to campaigns_new",
        }
        tables = rows.take(self.on.sql)
        self.on.sql(";\n".join(losses.values()) + ";")
        found = [str(difference) for difference in rows.compare(self.on.sql, tables)]
        for loss in losses:
            self.check(
                any(text.startswith(loss) for text in found),
                f"the comparison reports: {next((text for text in found if text.startswith(loss)), loss)}",
                found,
            )
        self.check(len(found) == len(losses), "the comparison reports nothing else", found)
