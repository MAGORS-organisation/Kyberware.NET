{{/*
=============================================================================
Kyberware — named templates shared by every manifest in this chart.

Naming    kyberware.name, kyberware.fullname, kyberware.chart, kyberware.edge.fullname, kyberware.control.fullname
Labels    kyberware.labels / kyberware.selectorLabels (release-wide) and the per-component variants
          kyberware.edge.*, kyberware.control.*, kyberware.migrate.* (component label added)
Images    kyberware.image.edge, kyberware.image.control — repository:tag, tag defaulting to appVersion
Secrets   kyberware.secretName (existingSecret or the rendered one), kyberware.migrate.secretName
Cache     kyberware.valkey.password — the password of the bundled Valkey, or a message that says what to set
Database  kyberware.postgres.controlKey, .edgeKey — the key with the connection string of each service
Accounts  kyberware.serviceAccountName, kyberware.migrate.serviceAccountName (hook-scoped)
Config    kyberware.env — ONE environment entry from an ASP.NET Core configuration key:
            {{ include "kyberware.env" (dict "key" "Kyberware:Edge:Cache:L1Seconds" "value" 30) }}
          renders   Kyberware__Edge__Cache__L1Seconds: "30"   (colon → double underscore).
          kyberware.envMap — the same for a whole map (config.extra & co.)
GeoIP     kyberware.geoIp.path, kyberware.geoIp.claimName — one file on one volume for edge and control
Network   kyberware.networkPolicy.peers, .postgresPeers, .valkeyPeers, .clickHousePeers
=============================================================================
*/}}

{{/* ---- naming ------------------------------------------------------------------------------ */}}

{{- define "kyberware.name" -}}
{{- default .Chart.Name .Values.nameOverride | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "kyberware.fullname" -}}
{{- if .Values.fullnameOverride -}}
{{- .Values.fullnameOverride | trunc 63 | trimSuffix "-" -}}
{{- else -}}
{{- $name := default .Chart.Name .Values.nameOverride -}}
{{- if contains $name .Release.Name -}}
{{- .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- else -}}
{{- printf "%s-%s" .Release.Name $name | trunc 63 | trimSuffix "-" -}}
{{- end -}}
{{- end -}}
{{- end -}}

{{- define "kyberware.chart" -}}
{{- printf "%s-%s" .Chart.Name .Chart.Version | replace "+" "_" | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "kyberware.edge.fullname" -}}
{{- printf "%s-edge" (include "kyberware.fullname" .) | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "kyberware.control.fullname" -}}
{{- printf "%s-control" (include "kyberware.fullname" .) | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "kyberware.migrate.fullname" -}}
{{- printf "%s-migrate" (include "kyberware.fullname" .) | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "kyberware.serviceAccountName" -}}
{{- if .Values.serviceAccount.create -}}
{{- default (include "kyberware.fullname" .) .Values.serviceAccount.name -}}
{{- else -}}
{{- default "default" .Values.serviceAccount.name -}}
{{- end -}}
{{- end -}}

{{/* ---- labels ------------------------------------------------------------------------------ */}}

{{- define "kyberware.labels" -}}
helm.sh/chart: {{ include "kyberware.chart" . }}
app.kubernetes.io/name: {{ include "kyberware.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- if .Chart.AppVersion }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
{{- end }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
app.kubernetes.io/part-of: kyberware
{{- with .Values.commonLabels }}
{{ toYaml . }}
{{- end }}
{{- end -}}

{{- define "kyberware.selectorLabels" -}}
app.kubernetes.io/name: {{ include "kyberware.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "kyberware.edge.labels" -}}
{{ include "kyberware.labels" . }}
app.kubernetes.io/component: edge
{{- end -}}

{{- define "kyberware.edge.selectorLabels" -}}
{{ include "kyberware.selectorLabels" . }}
app.kubernetes.io/component: edge
{{- end -}}

{{- define "kyberware.control.labels" -}}
{{ include "kyberware.labels" . }}
app.kubernetes.io/component: control
{{- end -}}

{{- define "kyberware.control.selectorLabels" -}}
{{ include "kyberware.selectorLabels" . }}
app.kubernetes.io/component: control
{{- end -}}

{{- define "kyberware.migrate.labels" -}}
{{ include "kyberware.labels" . }}
app.kubernetes.io/component: migrate
{{- end -}}

{{- define "kyberware.migrate.selectorLabels" -}}
{{ include "kyberware.selectorLabels" . }}
app.kubernetes.io/component: migrate
{{- end -}}

{{/* ---- images ------------------------------------------------------------------------------ */}}

{{- define "kyberware.image.edge" -}}
{{- printf "%s:%s" .Values.image.edge.repository (default .Chart.AppVersion .Values.image.edge.tag) -}}
{{- end -}}

{{- define "kyberware.image.control" -}}
{{- printf "%s:%s" .Values.image.control.repository (default .Chart.AppVersion .Values.image.control.tag) -}}
{{- end -}}

{{/* ---- secrets ----------------------------------------------------------------------------- */}}

{{/* The Secret the deployments read: the operator's own, or the one rendered by secret.yaml. */}}
{{- define "kyberware.secretName" -}}
{{- default (include "kyberware.fullname" .) .Values.secrets.existingSecret -}}
{{- end -}}

{{/*
The Secret the migration hook reads. Pre-install hooks run before regular resources exist, so
without an existingSecret the hook reads a hook-scoped copy (secret.yaml renders both).
*/}}
{{- define "kyberware.migrate.secretName" -}}
{{- default (include "kyberware.migrate.fullname" .) .Values.secrets.existingSecret -}}
{{- end -}}

{{/*
The ServiceAccount the migration hook runs under, and the same problem as the Secret above: the
kubelet refuses to create a pod whose ServiceAccount does not exist yet, and a pre-install hook
runs before the chart's own ServiceAccount does. So when the chart creates that account the hook
gets a copy of it (serviceaccount.yaml renders both, with the same annotations, because those are
what carry a cloud identity). An account the chart did not create already exists, and is named.
*/}}
{{- define "kyberware.migrate.serviceAccountName" -}}
{{- if .Values.serviceAccount.create -}}
{{- include "kyberware.migrate.fullname" . -}}
{{- else -}}
{{- include "kyberware.serviceAccountName" . -}}
{{- end -}}
{{- end -}}

{{/* Hook events for the migration Job (values.migrate.hooks, with the documented default). */}}
{{- define "kyberware.migrate.hooks" -}}
{{- if .Values.migrate.hooks -}}
{{- .Values.migrate.hooks -}}
{{- else if .Values.postgresql.enabled -}}
post-install,post-upgrade
{{- else -}}
pre-install,pre-upgrade
{{- end -}}
{{- end -}}

{{/* Bundled-subchart service names, as documented in values.yaml. */}}
{{- define "kyberware.postgresql.primaryHost" -}}
{{- if eq (toString .Values.postgresql.architecture) "replication" -}}
{{- printf "%s-postgresql-primary" .Release.Name -}}
{{- else -}}
{{- printf "%s-postgresql" .Release.Name -}}
{{- end -}}
{{- end -}}

{{- define "kyberware.postgresql.readHost" -}}
{{- if eq (toString .Values.postgresql.architecture) "replication" -}}
{{- printf "%s-postgresql-read" .Release.Name -}}
{{- end -}}
{{- end -}}

{{- define "kyberware.valkey.host" -}}
{{- printf "%s-valkey-primary" .Release.Name -}}
{{- end -}}

{{/* Connection strings, exactly the shape docker-compose.yml builds (Npgsql / StackExchange.Redis). */}}
{{- define "kyberware.postgres.connectionString" -}}
{{- if .Values.postgresql.enabled -}}
{{- /* Assigned, not printed: `required` returns its value, which would otherwise land in front of Host=. */ -}}
{{- $_ := required "postgresql.auth.password is required when postgresql.enabled=true (or set secrets.existingSecret)" .Values.postgresql.auth.password -}}
{{- printf "Host=%s;Port=5432;Database=%s;Username=%s;Password=%s" (include "kyberware.postgresql.primaryHost" .) .Values.postgresql.auth.database .Values.postgresql.auth.username .Values.postgresql.auth.password -}}
{{- else -}}
{{- required "externalPostgres.connectionString is required (or postgresql.enabled=true, or secrets.existingSecret)" .Values.externalPostgres.connectionString -}}
{{- end -}}
{{- end -}}

{{/*
Roles of the two services. Empty: the service uses the connection string above, thus the role that owns the tables.
With the bundled PostgreSQL, postgres-roles-secret.yaml creates the two roles. A value can also be absent, for example
with null in a values file. Without a default, `include` then returns the text "<no value>", which is not empty.
*/}}
{{- define "kyberware.postgres.controlConnectionString" -}}
{{- if .Values.postgresql.enabled -}}
{{- with .Values.postgresql.auth.controlPassword -}}
{{- printf "Host=%s;Port=5432;Database=%s;Username=kyberware_control;Password=%s" (include "kyberware.postgresql.primaryHost" $) $.Values.postgresql.auth.database . -}}
{{- end -}}
{{- else -}}
{{- default "" .Values.externalPostgres.controlConnectionString -}}
{{- end -}}
{{- end -}}

{{- define "kyberware.postgres.edgeConnectionString" -}}
{{- if .Values.postgresql.enabled -}}
{{- with .Values.postgresql.auth.edgePassword -}}
{{- printf "Host=%s;Port=5432;Database=%s;Username=kyberware_edge;Password=%s" (include "kyberware.postgresql.primaryHost" $) $.Values.postgresql.auth.database . -}}
{{- end -}}
{{- else -}}
{{- default "" .Values.externalPostgres.edgeConnectionString -}}
{{- end -}}
{{- end -}}

{{- define "kyberware.postgres.readConnectionString" -}}
{{- if .Values.postgresql.enabled -}}
{{- $auth := .Values.postgresql.auth -}}
{{- with (include "kyberware.postgresql.readHost" .) -}}
{{- printf "Host=%s;Port=5432;Database=%s;Username=%s;Password=%s" . $auth.database (ternary "kyberware_edge" $auth.username (not (empty $auth.edgePassword))) (default $auth.password $auth.edgePassword) -}}
{{- end -}}
{{- else -}}
{{- .Values.externalPostgres.readConnectionString -}}
{{- end -}}
{{- end -}}

{{/*
kyberware.postgres.controlKey, kyberware.postgres.edgeKey — the key of the Secret from which a service gets its
connection string. The chart cannot look into an existing Secret, so there the values name the keys. Without a name, a
service gets the role that owns the tables. This must not happen silently when the values also have its own role.
*/}}
{{- define "kyberware.postgres.controlKey" -}}
{{- $keys := .Values.secrets.keys -}}
{{- $own := include "kyberware.postgres.controlConnectionString" . -}}
{{- if .Values.secrets.existingSecret -}}
{{- if and $own (not $keys.postgresControlConnectionString) -}}
{{- fail "secrets.existingSecret is set, so the chart does not use externalPostgres.controlConnectionString or postgresql.auth.controlPassword: put this connection string into the Secret, and set secrets.keys.postgresControlConnectionString to the name of its key" -}}
{{- end -}}
{{- default $keys.postgresConnectionString $keys.postgresControlConnectionString -}}
{{- else if $own -}}
{{- default "postgres-control-connection-string" $keys.postgresControlConnectionString -}}
{{- else -}}
{{- $keys.postgresConnectionString -}}
{{- end -}}
{{- end -}}

{{- define "kyberware.postgres.edgeKey" -}}
{{- $keys := .Values.secrets.keys -}}
{{- $own := include "kyberware.postgres.edgeConnectionString" . -}}
{{- if .Values.secrets.existingSecret -}}
{{- if and $own (not $keys.postgresEdgeConnectionString) -}}
{{- fail "secrets.existingSecret is set, so the chart does not use externalPostgres.edgeConnectionString or postgresql.auth.edgePassword: put this connection string into the Secret, and set secrets.keys.postgresEdgeConnectionString to the name of its key" -}}
{{- end -}}
{{- default $keys.postgresConnectionString $keys.postgresEdgeConnectionString -}}
{{- else if $own -}}
{{- default "postgres-edge-connection-string" $keys.postgresEdgeConnectionString -}}
{{- else -}}
{{- $keys.postgresConnectionString -}}
{{- end -}}
{{- end -}}

{{/*
kyberware.valkey.password — the password of the bundled Valkey. Without one, the subchart makes a random password, and no
service could sign in. The chart cannot look into an existing Secret. Therefore it stops when it cannot be sure that Valkey
and the services have the same password. secret.yaml always calls this. The subchart prefers global.valkey.password.
*/}}
{{- define "kyberware.valkey.password" -}}
{{- $auth := .Values.valkey.auth -}}
{{- $own := .Values.secrets.existingSecret -}}
{{- $password := default $auth.password (dig "valkey" "password" "" (default dict .Values.global)) -}}
{{- $elsewhere := "" -}}
{{- if $own -}}
{{- $elsewhere = printf ". Also put it into the connection string in the Secret %s, key %s: %s:6379,password=<the same password>" $own .Values.secrets.keys.valkeyConnectionString (include "kyberware.valkey.host" .) -}}
{{- end -}}
{{- if and $auth.existingSecret (not $own) -}}
{{- fail "valkey.auth.existingSecret needs secrets.existingSecret, because the chart cannot read the password for the connection string: set valkey.auth.password instead, or put the connection string into a Secret of your own" -}}
{{- end -}}
{{- if not (or $password $auth.existingSecret) -}}
{{- fail (printf "valkey.auth.password is required when valkey.enabled=true, for example the output of: openssl rand -hex 24%s" $elsewhere) -}}
{{- end -}}
{{- if regexMatch "[,\\s]" (toString $password) -}}
{{- fail "valkey.auth.password has a comma or white space, and the connection string of Valkey cannot have them in a password" -}}
{{- end -}}
{{- $password -}}
{{- end -}}

{{- define "kyberware.valkey.connectionString" -}}
{{- if .Values.valkey.enabled -}}
{{- if .Values.valkey.auth.enabled -}}
{{- printf "%s:6379,password=%s" (include "kyberware.valkey.host" .) (include "kyberware.valkey.password" .) -}}
{{- else -}}
{{- printf "%s:6379" (include "kyberware.valkey.host" .) -}}
{{- end -}}
{{- else -}}
{{- .Values.externalValkey.connectionString -}}
{{- end -}}
{{- end -}}

{{/* The data block shared by the release Secret and its hook-scoped copy. */}}
{{- define "kyberware.secretData" -}}
{{ .Values.secrets.keys.masterSecret }}: {{ required "secrets.masterSecret is required (at least 32 characters) unless secrets.existingSecret is set" .Values.secrets.masterSecret | quote }}
{{ .Values.secrets.keys.edgeSecret }}: {{ required "secrets.edgeSecret is required (at least 32 characters, different from masterSecret) unless secrets.existingSecret is set" .Values.secrets.edgeSecret | quote }}
{{ .Values.secrets.keys.postgresConnectionString }}: {{ include "kyberware.postgres.connectionString" . | quote }}
{{- with (include "kyberware.postgres.controlConnectionString" .) }}
{{ include "kyberware.postgres.controlKey" $ }}: {{ . | quote }}
{{- end }}
{{- with (include "kyberware.postgres.edgeConnectionString" .) }}
{{ include "kyberware.postgres.edgeKey" $ }}: {{ . | quote }}
{{- end }}
{{- with (include "kyberware.postgres.readConnectionString" .) }}
{{ $.Values.secrets.keys.postgresReadConnectionString }}: {{ . | quote }}
{{- end }}
{{- with (include "kyberware.valkey.connectionString" .) }}
{{ $.Values.secrets.keys.valkeyConnectionString }}: {{ . | quote }}
{{- end }}
{{- with .Values.externalClickHouse.connectionString }}
{{ $.Values.secrets.keys.clickHouseConnectionString }}: {{ . | quote }}
{{- end }}
{{- with .Values.secrets.metricsScrapeToken }}
{{ $.Values.secrets.keys.metricsScrapeToken }}: {{ . | quote }}
{{- end }}
{{- with .Values.secrets.bootstrapOwnerKey }}
{{ $.Values.secrets.keys.bootstrapOwnerKey }}: {{ . | quote }}
{{- end }}
{{- if and .Values.geoIpUpdate.enabled .Values.geoIpUpdate.accountId }}
{{ .Values.secrets.keys.geoIpLicenseKey }}: {{ required "secrets.geoIpLicenseKey is required with geoIpUpdate.accountId unless secrets.existingSecret is set" .Values.secrets.geoIpLicenseKey | quote }}
{{- end }}
{{- end -}}

{{/*
kyberware.metricsEnv — pod `env` entries for GET /metrics. The chart turns the endpoint on only for its
own ServiceMonitor, and the token comes from the Secret. Under the monitor the key is mandatory:
a Secret without it stops the pod (CreateContainerConfigError) instead of serving an anonymous
/metrics through the Ingress. Without the monitor the key stays optional. Pod `env` takes
precedence over the ConfigMap, so config.extra cannot switch the endpoint off under the monitor.
*/}}
{{- define "kyberware.metricsEnv" -}}
{{- if .Values.serviceMonitor.enabled }}
- name: Kyberware__Telemetry__ExposePrometheusMetrics
  value: "true"
{{- end }}
- name: Kyberware__Telemetry__PrometheusScrapeToken
  valueFrom:
    secretKeyRef:
      name: {{ include "kyberware.secretName" . }}
      key: {{ .Values.secrets.keys.metricsScrapeToken }}
      optional: {{ not .Values.serviceMonitor.enabled }}
{{- end -}}

{{/* ---- configuration → environment --------------------------------------------------------- */}}

{{/*
kyberware.env — one `NAME: "value"` line (with its own leading newline and indent, default 2) from a
Kyberware:* configuration key. Empty strings and nil render NOTHING so that the image's
appsettings.json default stays in force; booleans and numbers always render (false and 0 are
meaningful). Integral floats print without an exponent (YAML numbers arrive as float64).
*/}}
{{- define "kyberware.env" -}}
{{- $s := "" -}}
{{- if kindIs "bool" .value -}}
{{- $s = toString .value -}}
{{- else if kindIs "float64" .value -}}
{{- $s = ternary (toString (int64 .value)) (toString .value) (eq (floor .value) .value) -}}
{{- else if or (kindIs "int" .value) (kindIs "int64" .value) -}}
{{- $s = toString .value -}}
{{- else if .value -}}
{{- $s = toString .value -}}
{{- end -}}
{{- if $s -}}
{{- printf "\n%s%s: %s" (repeat (int (default 2 .indent)) " ") (replace ":" "__" .key) (quote $s) -}}
{{- end -}}
{{- end -}}

{{/* kyberware.envMap — kyberware.env for every entry of a map; keys may use either Kyberware:X or Kyberware__X. */}}
{{- define "kyberware.envMap" -}}
{{- $indent := .indent -}}
{{- range $k, $v := .map -}}
{{- include "kyberware.env" (dict "key" $k "value" $v "indent" $indent) -}}
{{- end -}}
{{- end -}}

{{/* Environment shared by edge and control (Kyberware:Telemetry, config.extra). */}}
{{- define "kyberware.sharedEnv" -}}
{{- include "kyberware.env" (dict "key" "Kyberware:Telemetry:OtlpEndpoint" "value" .Values.config.telemetry.otlpEndpoint) -}}
{{- include "kyberware.envMap" (dict "map" .Values.config.extra) -}}
{{- end -}}

{{/* ---- GeoIP database ---------------------------------------------------------------------- */}}

{{/*
kyberware.geoIp.path — the database file, the same one for both services: the edge reads it and, with
geoIpUpdate.enabled, the control plane writes it. The refresh always has a file, so an empty path gets a
default there; without the refresh, empty means "no GeoIP".
*/}}
{{- define "kyberware.geoIp.path" -}}
{{- $geoIp := .Values.edge.config.geoIp -}}
{{- if .Values.geoIpUpdate.enabled -}}
{{- $directory := printf "%s/" (trimSuffix "/" $geoIp.mountPath) -}}
{{- $path := default (printf "%sgeoip.mmdb" $directory) $geoIp.path -}}
{{- if or (not (hasPrefix $directory $path)) (hasSuffix "/" $path) -}}
{{- fail "edge.config.geoIp.path must be a file below edge.config.geoIp.mountPath when geoIpUpdate.enabled=true" -}}
{{- end -}}
{{- $path -}}
{{- else -}}
{{- $geoIp.path -}}
{{- end -}}
{{- end -}}

{{/*
kyberware.geoIp.claimName — the claim with this file: the operator's own, or the one geoip-pvc.yaml renders
for the refresh. Renders nothing when there is no such volume.
*/}}
{{- define "kyberware.geoIp.claimName" -}}
{{- if .Values.edge.config.geoIp.existingClaim -}}
{{- .Values.edge.config.geoIp.existingClaim -}}
{{- else if .Values.geoIpUpdate.enabled -}}
{{- printf "%s-geoip" (include "kyberware.fullname" .) | trunc 63 | trimSuffix "-" -}}
{{- end -}}
{{- end -}}

{{/* ---- network policy peers ---------------------------------------------------------------- */}}

{{/*
kyberware.networkPolicy.peers — a list of NetworkPolicyPeer entries from {cidrs, namespaceSelector,
podSelector}. CIDRs take precedence. Only the selectors that are set are emitted: an empty
`namespaceSelector: {}` would mean "every namespace", which is not what an omitted one means.
Renders nothing when nothing is configured (callers omit the rule unless allowUnscopedDataStoreEgress is true).
*/}}
{{- define "kyberware.networkPolicy.peers" -}}
{{- if .cidrs -}}
{{- range .cidrs }}
- ipBlock:
    cidr: {{ . }}
{{- end }}
{{- else if or .namespaceSelector .podSelector -}}
{{- $peer := dict -}}
{{- with .namespaceSelector }}{{ $_ := set $peer "namespaceSelector" . }}{{ end -}}
{{- with .podSelector }}{{ $_ := set $peer "podSelector" . }}{{ end }}
- {{ toYaml $peer | nindent 2 | trim }}
{{- end -}}
{{- end -}}

{{/* PostgreSQL peers: configured CIDRs/selectors, else the bundled subchart's pods, else nothing. */}}
{{- define "kyberware.networkPolicy.postgresPeers" -}}
{{- $p := .Values.networkPolicy.postgres -}}
{{- if or $p.cidrs $p.namespaceSelector $p.podSelector -}}
{{- include "kyberware.networkPolicy.peers" (dict "cidrs" $p.cidrs "namespaceSelector" $p.namespaceSelector "podSelector" $p.podSelector) -}}
{{- else if .Values.postgresql.enabled }}
- podSelector:
    matchLabels:
      app.kubernetes.io/name: postgresql
      app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}
{{- end -}}

{{- define "kyberware.networkPolicy.valkeyPeers" -}}
{{- $p := .Values.networkPolicy.valkey -}}
{{- if or $p.cidrs $p.namespaceSelector $p.podSelector -}}
{{- include "kyberware.networkPolicy.peers" (dict "cidrs" $p.cidrs "namespaceSelector" $p.namespaceSelector "podSelector" $p.podSelector) -}}
{{- else if .Values.valkey.enabled }}
- podSelector:
    matchLabels:
      app.kubernetes.io/name: valkey
      app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}
{{- end -}}

{{- define "kyberware.networkPolicy.clickHousePeers" -}}
{{- $p := .Values.networkPolicy.clickhouse -}}
{{- include "kyberware.networkPolicy.peers" (dict "cidrs" $p.cidrs "namespaceSelector" $p.namespaceSelector "podSelector" $p.podSelector) -}}
{{- end -}}

{{/* ---- ingress ----------------------------------------------------------------------------- */}}

{{- define "kyberware.tlsSecretName" -}}
{{- default (printf "%s-tls" (include "kyberware.fullname" .)) .Values.ingress.tls.secretName -}}
{{- end -}}

{{/* cert-manager annotations, rendered on ONE Ingress per Secret (see ingress.yaml). */}}
{{- define "kyberware.certManagerAnnotations" -}}
{{- with .Values.ingress.tls.certManager.clusterIssuer }}
cert-manager.io/cluster-issuer: {{ . | quote }}
{{- end }}
{{- with .Values.ingress.tls.certManager.issuer }}
cert-manager.io/issuer: {{ . | quote }}
{{- end }}
{{- end -}}
