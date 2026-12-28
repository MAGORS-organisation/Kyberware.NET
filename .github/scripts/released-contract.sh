#!/usr/bin/env bash
# =============================================================================
# The contract of the last release, for the contract tests in CI.
#
#   bash .github/scripts/released-contract.sh <folder> [<repository>]
#
#   <folder>      gets the files of tests/Kyberware.ContractTests/Contracts/released from the tag of the last release. The
#                 script does not make it when no release has a contract.
#   <repository>  where the tags are. A fork does not have them, so the default is the repository of the project.
#
# The contract tests compare the interfaces of the source tree with this folder (KYBERWARE_RELEASED_CONTRACT) and not with
# the one of the source tree. A pull request can change both the source tree and its folder, for example the one that makes a
# release, but it cannot change a tag. So it cannot hide a break.
#
# The last release is the newest section of CHANGELOG.md that has a tag: a release gets its section before its tag.
# =============================================================================
set -euo pipefail

if [ "$#" -ne 1 ] && [ "$#" -ne 2 ]; then
  echo "usage: bash .github/scripts/released-contract.sh <folder> [<repository>]" >&2
  exit 2
fi
target=$1
repository=${2:-https://github.com/MAGORS-organisation/Kyberware.NET.git}
contract=tests/Kyberware.ContractTests/Contracts/released

cd "$(dirname "$0")/../.."

tags=$(git ls-remote --tags "$repository")
release=
while IFS= read -r version; do
  if grep -qE "refs/tags/v${version//./[.]}\$" <<< "$tags"; then
    release=$version
    break
  fi
done < <(sed -nE 's/^## \[([0-9][^]]*)\] - .*/\1/p' CHANGELOG.md)

if [ -z "$release" ]; then
  echo "::error file=CHANGELOG.md::No release of CHANGELOG.md has a tag in $repository" >&2
  exit 1
fi

# The first stable release is 1.0.0-b1. The one before it has no contract. Each later one must have it, thus a folder that
# somebody moves is an error and not a reason to compare nothing.
if [ "$release" = 1.0.0-a3 ]; then
  echo "The last release is $release, which has no contract."
  exit 0
fi

# In a repository of its own, because a fetch with a depth would cut the history of a complete clone.
clone=$(mktemp -d)
trap 'rm -rf "$clone"' EXIT
git init --quiet "$clone"
git -C "$clone" fetch --quiet --depth=1 "$repository" "refs/tags/v$release"
mkdir -p "$target"
git -C "$clone" archive FETCH_HEAD "$contract" | tar -x -C "$target" --strip-components=4
echo "The contract tests compare with the contract of $release."
