#!/usr/bin/env bash
# =============================================================================
# Version files: every file that pins the release must pin the same one.
#
#   bash .github/scripts/version-files.sh <release> <owner> <owner/repo> [<in-progress>]
#
#   <release>     the release without build metadata: 1.0.0-a1, 1.0.0-b1, 1.0.0-RC1, 1.0.0
#   <owner>       the lower-cased owner of the GHCR images (magors-organisation)
#   <owner/repo>  the repository the CHANGELOG links to (MAGORS-organisation/Kyberware.NET)
#   <in-progress> between two releases, the version the sources carry: 1.0.0-a2-dev after 1.0.0-a1. Without
#                 it, the sources carry the release.
#
# Both versions follow the versioning rule in the header of CHANGELOG.md. Another spelling (1.0.0-rc1, 1.0.0-a10) is
# refused, because nobody can rename a published version.
#
# The files are of two kinds. The ones that say what this tree builds (Directory.Build.props, the image
# labels, the SDK sources) carry the in-progress version. The ones that say what to download (compose, Helm, the
# install snippets, the READMEs of the SDKs, the documents that name the release) carry the release, because nothing is
# ever published under a -dev version. For the same reason a -dev version is refused as <release>.
#
# release.yml runs it on a tag ("Version files pin this release"), ci.yml on every pull request and push
# ("Version files agree", with the version of Directory.Build.props). It prints one
# `::error file=<file>::<text>` line per failed rule and exits 1 when any rule failed, 2 on a usage error.
#
# Rule kinds: a fixed line (`grep -xF` after a trailing CR is removed), and pins: every occurrence of a form
# (extracted with `grep -oE`) carries exactly the expected version, compared as a string, and the form occurs at
# least once.
# JSON is read with `node -p` (Node.js is on the GitHub runners; jq and python3 are not everywhere).
# =============================================================================
set -uo pipefail
export LC_ALL=C

if [ "$#" -ne 3 ] && [ "$#" -ne 4 ]; then
  echo "usage: bash .github/scripts/version-files.sh <release> <owner> <owner/repo> [<in-progress>]" >&2
  exit 2
fi
release=$1
owner=$2
repo=$3
source=${4:-$release}
for version in "$release" "$source"; do
  if ! printf '%s' "${version%-dev}" | grep -Eqx '[0-9]+\.[0-9]+\.[0-9]+(-(a|b|RC)[1-9])?'; then
    echo "version-files.sh: '$version' breaks the versioning rule of CHANGELOG.md: X.Y.Z, X.Y.Z-aN, X.Y.Z-bN or" \
      "X.Y.Z-RCN, with N from 1 to 9 and no build metadata" >&2
    exit 2
  fi
done
if [[ $release == *-dev ]]; then
  echo "version-files.sh: '$release' is an in-progress version, which is never released" >&2
  exit 2
fi
if [ "$#" -eq 4 ] && [[ $source != *-dev ]]; then
  echo "version-files.sh: the in-progress version '$source' must end in -dev" >&2
  exit 2
fi

cd "$(dirname "$0")/../.." || exit 1

core="${source%%-*}"
pre="${source#"$core"}"
pre="${pre#-}"
failed=0
# The version the rules below compare with: $source for what this tree builds, $release for what to download.
expected=$release

fail() {
  echo "::error file=$1::$2"
  failed=1
}

missing=" "
present() {
  if [ -f "$1" ]; then return 0; fi
  if [[ $missing != *" $1 "* ]]; then
    fail "$1" "$1 is missing; it must pin $expected"
    missing="$missing$1 "
  fi
  return 1
}

# line <file> <text>: the file has this exact line. grep reads the whole file (no -q): with pipefail, an early grep
# exit would end sed with a broken pipe and fail the rule although the line is there.
line() {
  present "$1" || return 0
  if ! sed 's/\r$//' "$1" | grep -xF -- "$2" > /dev/null; then
    fail "$1" "the line '$2' is missing"
  fi
}

# pins <file> <label> <prefix> <value> <suffix> [optional]: every match of prefix+value+suffix (extended regular
# expressions; prefix and value without groups) carries $expected as its value. Without "optional" the form must
# occur at least once.
pins() {
  local file=$1 label=$2 prefix=$3 value=$4 suffix=$5 optional=${6:-} found=0 wrong="" occurrence
  present "$file" || return 0
  while IFS= read -r occurrence; do
    found=$((found + 1))
    if [[ $occurrence =~ ^${prefix#^}(${value})${suffix}$ ]] && [ "${BASH_REMATCH[1]}" = "$expected" ]; then
      continue
    fi
    wrong="${wrong}${wrong:+, }'${occurrence}'"
  done < <(sed 's/\r$//' "$file" | grep -oE -- "${prefix}${value}${suffix}" || true)
  if [ -n "$wrong" ]; then
    fail "$file" "$label must be $expected: $wrong"
  elif [ "$found" -eq 0 ] && [ "$optional" != "optional" ]; then
    fail "$file" "no $label found; it must pin $expected"
  fi
}

# json <file> <JavaScript expression of the parsed file `j`> <label>: the expression is $expected.
json() {
  local file=$1 expression=$2 label=$3 actual
  present "$file" || return 0
  if ! actual=$(node -p "const j = require('./$file'); String($expression)" 2>&1); then
    fail "$file" "cannot read $label: $actual"
  elif [ "$actual" != "$expected" ]; then
    fail "$file" "$label must be $expected, not $actual"
  fi
}

# ==== What to download: the release ================================================================================

# ---- images and compose (the checks release.yml made before this script) ------------------------------------------
for file in deploy/docker-compose.yml deploy/helm/kyberware/values.yaml; do
  present "$file" || continue
  for image in kyberware-edge kyberware-control; do
    if ! grep -qF "ghcr.io/${owner}/${image}" "$file"; then
      fail "$file" "the default ${image} image must be ghcr.io/${owner}/${image}"
    fi
  done
done
if present deploy/docker-compose.yml; then
  count=$(grep -cF "\${KYBERWARE_VERSION:-$release}" deploy/docker-compose.yml || true)
  images=$(grep -cF '${KYBERWARE_VERSION:-' deploy/docker-compose.yml || true)
  if [ "$count" -eq 0 ] || [ "$count" -ne "$images" ]; then
    fail deploy/docker-compose.yml "every \${KYBERWARE_VERSION:-…} default must be $release ($count of $images are)"
  fi
fi
pins deploy/docker-compose.yml 'release this file ships with (…)' 'release this file ships with [(]' '[^)]*' '[)]'
line deploy/.env.example "KYBERWARE_VERSION=$release"
line deploy/helm/kyberware/Chart.yaml "version: $release"
line deploy/helm/kyberware/Chart.yaml "appVersion: \"$release\""

pins deploy/helm/kyberware/values-production.yaml 'tag: "…"' 'tag:[[:space:]]*"' '[^"]*' '"'

# ---- the SDKs: files of the GitHub release, and the tag that Swift Package Manager fetches -------------------------
# The stage in words, for the guides and for the notice of README.md. A stable release has none.
stage='' notice=''
case $release in
  *-a*) stage=', an alpha' notice=Alpha ;;
  *-b*) stage=', a beta' notice=Beta ;;
  *-RC*) stage=', an RC' notice=RC ;;
esac
for file in sdk/web/README.md sdk/android/README.md sdk/ios/README.md; do
  pins "$file" "Version \`…\`$stage." 'Version[[:space:]]+`' '[^`]*' "\`$stage[.]"
done
for file in sdk/web/README.md sdk/android/README.md; do
  pins "$file" '/releases/download/v<version>/' '/releases/download/v' '[0-9A-Za-z.+-]*' '/'
done
pins sdk/web/README.md 'magors-kyberware-web-….tgz' 'magors-kyberware-web-' '[0-9A-Za-z.+-]*' '[.]tgz'
pins sdk/web/README.md '@magors/kyberware-web@<version>' '@magors/kyberware-web@' '[0-9][0-9A-Za-z.+-]*' '' optional
pins sdk/android/README.md 'kyberware-sdk-android-…-maven.zip' 'kyberware-sdk-android-' '[0-9A-Za-z.+-]*' '-maven[.]zip'
pins sdk/android/README.md 'net.kyberware:kyberware-sdk:…' 'net[.]kyberware:kyberware-sdk:' '[0-9A-Za-z.+-]*' ''
pins sdk/ios/README.md 'exact: "…"' 'exact:[[:space:]]*"' '[^"]*' '"'

# ---- documentation -------------------------------------------------------------------------------------------------
if [[ $release == *-* ]]; then
  # A stable release has neither text. The notice is at the top: "> **NOTICE — Alpha Release (`1.0.0-a1`):**".
  pins README.md "NOTICE — $notice Release (\`…\`)" "^> [*][*]NOTICE [^:\`]*$notice Release[^:\`]*[(]\`" '[^`]*' '`[)]'
  pins SECURITY.md 'pre-release phase (`…`)' 'pre-release phase [(]`' '[^`]*' '`[)]'
fi
pins README.md 'charts/kyberware --version …' 'charts/kyberware[[:space:]]+--version[[:space:]]+' '[0-9A-Za-z.+-]*' ''
pins docs/clickhouse-sync.md 'Kyberware deployment (`…`)' 'Kyberware deployment [(]`' '[^`]*' '`[)]'
line docs/cli.md "version=$release"
line docs/cli.md "\$version = '$release'"
for file in docs/cli.md README.md; do
  # Literal versions only: one that starts with a digit (`$version` and `<version>` are not literal).
  pins "$file" 'kyberware-cli-<version>-' 'kyberware-cli-' '[0-9][0-9A-Za-z.+-]*' '-(windows|linux|macos)-' optional
  pins "$file" '/releases/download/v<version>/' '/releases/download/v' '[0-9][0-9A-Za-z.+-]*' '/' optional
done
if present CHANGELOG.md; then
  if ! grep -qE "^## \[${release//./[.]}\] - [0-9]{4}-[0-9]{2}-[0-9]{2}[[:space:]]*$" CHANGELOG.md; then
    fail CHANGELOG.md "no dated section '## [$release] - YYYY-MM-DD'"
  fi
fi
# "Go Back to the Previous Release" says for these two releases whether the old one works with the new database.
# The upgrade test (tests/upgrade) proves the sentence, and nothing else keeps it at the newest release.
if present CHANGELOG.md && present README.md; then
  previous=$(sed -nE 's/^## \[([0-9][^]]*)\] - .*/\1/p' CHANGELOG.md | sed -n 2p)
  if [ -n "$previous" ] && ! grep -qE "\`${previous//./[.]}\` (works|does not work) with the database of \`${release//./[.]}\`" README.md; then
    fail README.md "no sentence '\`$previous\` works with the database of \`$release\`' (or 'does not work')"
  fi
fi
line CHANGELOG.md "[Unreleased]: https://github.com/$repo/compare/v$release...HEAD"
line CHANGELOG.md "[$release]: https://github.com/$repo/releases/tag/v$release"
# A release has the contract of its own interfaces: the next pull requests are compared with its tag. Between two releases,
# the contract tests check the folder.
if [ "$source" = "$release" ]; then
  line tests/Kyberware.ContractTests/Contracts/released/version.txt "$release"
fi

# ==== What this tree builds: the in-progress version, or the release ================================================
expected=$source

if [ "${source%-dev}" = "$release" ] && [ "$source" != "$release" ]; then
  fail Directory.Build.props "$release is already released; the in-progress version must name the next one, not $source"
fi

# ---- Directory.Build.props: VersionPrefix the core, VersionSuffix the pre-release part, none for a plain release ----
if present Directory.Build.props; then
  # [.] rather than \. : bash 5.2+ applies quote removal to the replacement, which eats the backslash.
  if ! grep -qE "^[[:space:]]*<VersionPrefix>${core//./[.]}</VersionPrefix>[[:space:]]*$" Directory.Build.props; then
    fail Directory.Build.props "VersionPrefix must be $core"
  fi
  suffixes=$(grep -c '<VersionSuffix>' Directory.Build.props || true)
  if [ -n "$pre" ]; then
    if [ "$suffixes" -ne 1 ] || ! grep -qE "^[[:space:]]*<VersionSuffix>${pre//./[.]}</VersionSuffix>[[:space:]]*$" Directory.Build.props; then
      fail Directory.Build.props "VersionSuffix must be $pre"
    fi
  elif [ "$suffixes" -ne 0 ]; then
    fail Directory.Build.props "a plain release has no VersionSuffix"
  fi
fi

# ---- images built from source ------------------------------------------------------------------------------------
for file in deploy/docker/Dockerfile.edge deploy/docker/Dockerfile.control; do
  pins "$file" "ARG VERSION=" '^[[:space:]]*ARG[[:space:]]+VERSION=' '[^[:space:]]*' ''
done

# ---- SDKs ----------------------------------------------------------------------------------------------------------
json sdk/web/package.json 'j.version' 'version'
json sdk/web/package-lock.json 'j.version' 'version'
json sdk/web/package-lock.json "j.packages['']?.version" 'packages[""].version'
line sdk/web/src/index.ts "export const VERSION = '$source';"
line sdk/android/gradle.properties "kyberware.sdk.version=$source"
pins sdk/ios/Sources/KyberwareSDK/Kyberware.swift 'public static let version = "…"' \
  'public[[:space:]]+static[[:space:]]+let[[:space:]]+version[[:space:]]*=[[:space:]]*"' '[^"]*' '"'

if [ "$failed" -eq 0 ]; then
  if [ "$source" = "$release" ]; then
    echo "Version files pin $release."
  else
    echo "Version files pin $release; the sources are at $source."
  fi
fi
exit "$failed"
