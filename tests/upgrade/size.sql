-- Data of production size, in the schema of 1.0.0-a1 (the migration 20261115134631_AddDomainOwnershipAndLoginHints).
-- upgrade.py size runs it: psql -v links=1000000 -v clicks=5000000 -v days=30. It has no random secret and no real person.
\set ON_ERROR_STOP on
\timing on
SET synchronous_commit = off;
SET work_mem = '256MB';
SET maintenance_work_mem = '1GB';
SET max_parallel_maintenance_workers = 4;

INSERT INTO tenants (id, slug, name, consent_mode)
SELECT md5('tenant' || t)::uuid, 'size-' || t, 'Size ' || t, (ARRAY['full','aggregate_only','off'])[1 + t % 3]
FROM generate_series(1, 100) t;

INSERT INTO domains (id, tenant_id, host, is_default)
SELECT md5('domain' || d)::uuid, md5('tenant' || (1 + d % 100))::uuid, 'go' || d || '.example.test', d <= 100
FROM generate_series(1, 500) d;

INSERT INTO campaigns (id, tenant_id, name)
SELECT md5('campaign' || c)::uuid, md5('tenant' || (1 + c % 100))::uuid, 'Campaign ' || c
FROM generate_series(1, 2000) c;

INSERT INTO apps (id, tenant_id, platform, bundle_id, team_id, cert_fingerprints, store_url, custom_scheme)
SELECT md5('app' || a)::uuid, md5('tenant' || (1 + a % 100))::uuid, (ARRAY['ios','android'])[1 + a % 2],
       'com.example.size' || a, CASE WHEN a % 2 = 0 THEN 'ABCDE12345' END, '{}', NULL, 'size' || a
FROM generate_series(1, 200) a;

INSERT INTO app_domains (app_id, domain_id)
SELECT a.id, d.id FROM apps a JOIN domains d ON d.tenant_id = a.tenant_id WHERE a.bundle_id LIKE 'com.example.size%';

INSERT INTO links (id, tenant_id, domain_id, slug, title, target_url, deeplink_path, routing_rules, og_meta, utm,
                   campaign_id, tags, is_active, expires_at, quarantined_at, created_at, updated_at)
SELECT 8000000000000000 + n,
       md5('tenant' || (1 + (1 + n % 500) % 100))::uuid,
       md5('domain' || (1 + n % 500))::uuid,
       'k' || lpad(to_hex(n), 7, '0'),
       'Link ' || n,
       'https://www.example.com/products/' || n || '?ref=size',
       '/products/' || n,
       CASE WHEN n % 3 = 0
            THEN format('[{"id":"ios","when":{"platform":["ios"]},"then":{"action":"app_or_store","deeplink_path":"/products/%1$s","store_url":"https://apps.apple.com/app/id123456789"}},{"id":"android","when":{"platform":["android"]},"then":{"action":"app_or_store","deeplink_path":"/products/%1$s","store_url":"https://play.google.com/store/apps/details?id=com.example"}},{"id":"default","then":{"action":"web","url":"https://www.example.com/products/%1$s"}}]', n)::jsonb
            ELSE '[]'::jsonb END,
       CASE WHEN n % 5 = 0 THEN format('{"title":"Product %s","description":"A product","image_url":"https://www.example.com/p/%s.png"}', n, n)::jsonb ELSE '{}'::jsonb END,
       '{"source":"newsletter","medium":"email"}'::jsonb,
       CASE WHEN n % 4 = 0 THEN md5('campaign' || (1 + n % 2000))::uuid END,
       ARRAY['size', 'group-' || n % 50],
       n % 20 <> 0,
       CASE WHEN n % 10 = 0 THEN now() + interval '1 year' END,
       CASE WHEN n % 1000 = 0 THEN now() - interval '1 day' END,
       now() - (n % 180) * interval '1 day', now() - (n % 180) * interval '1 day'
FROM generate_series(1, :links) n;

INSERT INTO link_versions (link_id, version, snapshot, changed_at)
SELECT l.id, 1,
       jsonb_build_object('id', l.id, 'tenant_id', l.tenant_id, 'domain_id', l.domain_id, 'slug', l.slug, 'title', l.title,
                          'target_url', l.target_url, 'deeplink_path', l.deeplink_path, 'routing_rules', l.routing_rules::text,
                          'og_meta', l.og_meta::text, 'utm', l.utm::text, 'campaign_id', l.campaign_id, 'tags', l.tags,
                          'is_active', l.is_active, 'created_at', l.created_at, 'updated_at', l.updated_at, 'version', 1),
       l.created_at
FROM links l WHERE l.id > 8000000000000000;

-- One partition for each day of the period. The migration made only yesterday and the next seven days.
SELECT format('CREATE TABLE IF NOT EXISTS %1$s_p%2$s PARTITION OF %1$s FOR VALUES FROM (%3$L) TO (%4$L)',
              s, to_char(d, 'YYYYMMDD'), d::timestamp AT TIME ZONE 'UTC', (d + 1)::timestamp AT TIME ZONE 'UTC')
FROM unnest(ARRAY['click_events', 'sdk_events']) s,
     LATERAL (SELECT ((now() AT TIME ZONE 'UTC')::date - g)::date AS d FROM generate_series(2, :days) g) x
\gexec

-- A few links get most of the clicks: the cube of an even distribution.
INSERT INTO click_events (occurred_at, tenant_id, link_id, click_id, ip_hash, ua_family, os_family, os_version, device_class,
                          country, language, referrer_host, channel, decision, consent_mode, is_bot, latency_ms, extra)
SELECT date_trunc('day', now(), 'UTC') - interval '1 minute' - (c::double precision / :clicks) * (:days - 1) * interval '1 day',
       md5('tenant' || (1 + (1 + n % 500) % 100))::uuid,
       8000000000000000 + n,
       'size' || lpad(to_hex(c), 18, '0'),
       decode(md5(c::text) || md5(n::text), 'hex'),
       (ARRAY['Chrome','Mobile Safari','Firefox','Edge'])[1 + c % 4],
       (ARRAY['Windows','iOS','Android','Mac OS X'])[1 + c % 4], '17.2',
       (ARRAY['desktop','mobile','mobile','desktop'])[1 + c % 4],
       (ARRAY['SK','CZ','DE','AT','FR','US'])[1 + c % 6], 'sk', 'www.example.org',
       (ARRAY['browser','facebook','instagram','qr'])[1 + c % 4], 'web_redirect', 'aggregate_only', c % 50 = 0, 3,
       '{}'::jsonb
FROM (SELECT c, 1 + floor(:links * power(random(), 3))::bigint AS n FROM generate_series(1, :clicks) c) s;

INSERT INTO installs (id, tenant_id, app_id, install_id, first_open_at, platform, app_version)
SELECT md5('install' || i)::uuid, md5('tenant' || (1 + (1 + i % 200) % 100))::uuid, md5('app' || (1 + i % 200))::uuid,
       'install-' || i, now() - (i % 30) * interval '1 day' - interval '1 hour', (ARRAY['ios','android'])[1 + (1 + i % 200) % 2], '1.0'
FROM generate_series(1, 300000) i;

INSERT INTO attributions (tenant_id, install_id, click_id, link_id, match_type, confidence, matched_at)
SELECT i.tenant_id, i.id, 'size' || lpad(to_hex(row_number() OVER ()), 18, '0'), 8000000000000000 + row_number() OVER (),
       'install_referrer', 1.00, i.first_open_at
FROM installs i WHERE i.install_id LIKE 'install-%' LIMIT 200000;

INSERT INTO sdk_events (occurred_at, tenant_id, app_id, install_id, event_type, event_name, event_value, currency, properties)
SELECT date_trunc('day', now(), 'UTC') - interval '1 minute' - (e::double precision / 1000000) * (:days - 1) * interval '1 day',
       md5('tenant' || (1 + (1 + i % 200) % 100))::uuid, md5('app' || (1 + i % 200))::uuid, 'install-' || i,
       (ARRAY['session','conversion','custom'])[1 + e % 3], 'purchase', 12.5, 'EUR', '{"plan":"pro"}'::jsonb
FROM (SELECT e, 1 + e % 300000 AS i FROM generate_series(1, 1000000) e) s;

INSERT INTO webhook_subscriptions (id, tenant_id, url, secret_encrypted, event_types)
SELECT md5('hook' || h)::uuid, md5('tenant' || (1 + h % 100))::uuid, 'https://hook.invalid/' || h, '\x00', ARRAY['link.created']
FROM generate_series(1, 100) h;

INSERT INTO webhook_deliveries (tenant_id, subscription_id, event_type, payload, attempt, status, created_at, delivered_at)
SELECT s.tenant_id, s.id, 'link.created', jsonb_build_object('id', w, 'data', jsonb_build_object('link_id', w::text)), 1,
       'delivered', now() - (w % 60) * interval '1 day', now()
FROM generate_series(1, 5000) w, webhook_subscriptions s;

INSERT INTO audit_log (tenant_id, actor_type, action, subject_type, subject_id, metadata, occurred_at)
SELECT md5('tenant' || (1 + a % 100))::uuid, 'api_key', 'link.created', 'link', (8000000000000000 + a)::text, '{}'::jsonb,
       now() - (a % 180) * interval '1 day'
FROM generate_series(1, :links) a;

ANALYZE;
