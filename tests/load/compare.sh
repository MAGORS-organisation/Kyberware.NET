#!/usr/bin/env bash
# =============================================================================
# Compares the edge node of this tree with the one of the previous release. compare.mjs says what it compares, and how.
#
# Each of the two is a complete Compose stack from its own files and images, because a release can change the database
# schema, the API that the seeder uses, and deploy/docker-compose.yml. Both stay up, and the visits go to them in turn.
#
#   KYBERWARE_EDGE_IMAGE=<this tree> KYBERWARE_CONTROL_IMAGE=<this tree> bash tests/load/compare.sh [output-dir]
#
# Optional: KYBERWARE_COMPARE_BASE, a version such as 1.0.0-b1. The default is the newest release in CHANGELOG.md that is
# not the version of this tree. The script gets the tag of this release from origin when the clone does not have it. It
# needs Docker with Compose, git, Node 22, curl, jq and openssl. The output directory (default compare-out) receives
# compare.md and compare.json.
#
# Exit status: 0 no regression, 1 regression, 2 the comparison was not possible.
# =============================================================================
set -euo pipefail

out=${1:-compare-out}
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/../.." && pwd)
host=link.kyberware.test
work=$(mktemp -d)

die() { echo "compare: $*" >&2; exit 2; }

files() { if [ "$1" = base ]; then echo "$work/base"; else echo "$root"; fi; }

# Runs Docker Compose for one side. Each side ignores the variables that its own files do not know, so a new variable of
# this tree goes here too.
compose() {
  (
    side=$1; shift
    export POSTGRES_PASSWORD=$secret VALKEY_PASSWORD=$secret KYBERWARE_DOMAIN=localhost KYBERWARE_TLS=internal
    export KYBERWARE_MASTER_SECRET=master-$secret KYBERWARE_EDGE_SECRET=edge-$secret KYBERWARE_BOOTSTRAP_INITIAL_API_KEY=$key
    if [ "$side" = base ]; then
      unset KYBERWARE_EDGE_IMAGE KYBERWARE_CONTROL_IMAGE # the images of the release, from its own Compose file
      export KYBERWARE_VERSION=$base KYBERWARE_NETWORK_SUBNET=172.28.16.0/24
    else
      export KYBERWARE_NETWORK_SUBNET=172.28.17.0/24
    fi
    docker compose -p "kyberware-compare-$side" --env-file /dev/null \
      -f "$(files "$side")/deploy/docker-compose.yml" -f "$here/compose.compare.yml" "$@"
  ) || return # to the caller, whose line the trap below names
}
down() { for side in base head; do compose "$side" down --volumes --remove-orphans >/dev/null 2>&1 || true; done; }

finish() {
  status=$?
  trap - ERR
  [ ! -d "$work/base" ] || down
  rm -rf "$work" || true
  # Only a result says that the two were compared. A script or a program that stops too early can end with 0 or 1 too.
  [ -s "$out/compare.json" ] || { echo "compare: there is no result" >&2; status=2; }
  exit "$status"
}
trap finish EXIT
trap 'die "stopped at line $LINENO"' ERR
rm -f "$out/compare.md" "$out/compare.json"

[ -n "${KYBERWARE_EDGE_IMAGE:-}" ] && [ -n "${KYBERWARE_CONTROL_IMAGE:-}" ] ||
  die "KYBERWARE_EDGE_IMAGE and KYBERWARE_CONTROL_IMAGE must name the images of this tree"
for tool in docker git node curl jq openssl; do
  command -v "$tool" >/dev/null || die "$tool is required"
done

# 1. The files of the base. CHANGELOG.md has a heading for each release, the newest one first. On a release branch and on
# its tag, the first one is this version.
base=${KYBERWARE_COMPARE_BASE:-}
if [ -z "$base" ]; then
  version=$(sed -nE 's#.*<Version(Prefix|Suffix)>([^<]+)</.*#\2#p' "$root/Directory.Build.props" | paste -sd- -)
  [ -n "$version" ] || die "Directory.Build.props has no version"
  base=$(awk -F '[][]' -v version="$version" '/^## \[[0-9]/ && $2 != version { print $2; exit }' "$root/CHANGELOG.md")
  [ -n "$base" ] || die "CHANGELOG.md has no release before $version"
fi
base=${base#v}
echo "base: $base"
git -C "$root" rev-parse -q --verify "refs/tags/v$base" >/dev/null || # no --depth: it would cut the history of a clone
  git -C "$root" fetch -q --no-tags origin "refs/tags/v$base:refs/tags/v$base" || die "there is no tag v$base"
mkdir "$work/base"
git -C "$root" archive "v$base" deploy tests/load | tar -x -C "$work/base"

# 2. Two stacks with the same links. The secrets are random and end with the stacks.
secret=$(openssl rand -hex 24)
key="kyberware_$(openssl rand -hex 4)_$(openssl rand -hex 22 | cut -c1-43)"
[ -z "${GITHUB_ACTIONS:-}" ] || printf '::add-mask::%s\n' "$secret" "$key"
down # an interrupted run can have left them
arguments=()
for side in base head; do
  compose "$side" up -d --no-build --wait --wait-timeout 300 --quiet-pull kyberware-control kyberware-edge ||
    { compose "$side" logs --no-color --tail 100 || true; die "the stack of $side did not start"; }
  control=http://$(compose "$side" port kyberware-control 8081)
  domain=$(curl -fsS -H "Authorization: Bearer $key" -H 'Content-Type: application/json' \
    --data "{\"host\": \"$host\"}" "$control/api/v1/domains" | jq -er .id)
  node "$(files "$side")/tests/load/seed.js" --control "$control" --api-key "$key" --domain-id "$domain" --host "$host" \
    --total 2000 --hot 20 --out "$work/$side.json"

  # The control plane has no part in a visit, but its workers read PostgreSQL on a clock. ANALYZE gives both databases the
  # same knowledge about the links, so that a query has the same plan.
  compose "$side" stop kyberware-control
  compose "$side" exec -T postgres sh -c 'psql -q -U "$POSTGRES_USER" -d "$POSTGRES_DB" -c "VACUUM (ANALYZE)"'

  arguments+=("--$side-url" "http://$(compose "$side" port kyberware-edge 8080)" "--$side-corpus" "$work/$side.json")
  for service in edge:kyberware-edge valkey:valkey postgres:postgres; do
    arguments+=("--$side-${service%%:*}" "$(compose "$side" ps -q "${service##*:}")")
  done
done

# 3. The comparison.
trap - ERR
status=0
node "$here/compare.mjs" "${arguments[@]}" --version "$base" --out "$out" || status=$?
if [ "$status" -gt 1 ]; then # a wrong answer or none: the log of the node says why
  for side in base head; do compose "$side" logs --no-color --tail 50 kyberware-edge || true; done
fi
exit "$status"
