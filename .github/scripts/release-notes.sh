#!/usr/bin/env bash
# Writes the Markdown notes of an AcidBoy release to stdout: the commits since the previous v* tag,
# grouped by their "Area: " subject prefix, then the downloads. Used by .github/workflows/release.yml;
# run it locally to preview:
#
#   .github/scripts/release-notes.sh 1.2.0 [target-ref] [owner/repo]
set -euo pipefail

version="${1:?usage: release-notes.sh <version> [target-ref] [owner/repo]}"
target="${2:-HEAD}"
repo="${3:-${GITHUB_REPOSITORY:-tavobarrientos/AcidBoy}}"
url="https://github.com/$repo"

# The newest v* tag reachable from the target; none on the first release.
previous="$(git describe --tags --abbrev=0 --match 'v*' "$target" 2>/dev/null || true)"
range="$target"
[[ -n "$previous" ]] && range="$previous..$target"

# Friendly headings for the subject prefixes this repo uses, in the order they are shown.
headings=(
  "Desktop|Desktop app"
  "Mobile|Mobile app"
  "Core|Emulation"
  "Link cable|Link cable"
  "Client|Shared app code"
  "Server|AcidBoy Online server"
  "Admin|AcidBoy Online server"
  "Deploy|AcidBoy Online server"
  "Docs|Documentation"
  "Site|Documentation"
  "CI|Behind the scenes"
  "Tests|Behind the scenes"
  "Solution|Behind the scenes"
)

declare -A lines=()
order=()
add() { # heading, line
  [[ -v "lines[$1]" ]] || order+=("$1")
  lines[$1]+="$2"$'\n'
}

while IFS=$'\t' read -r hash subject; do
  [[ -z "$hash" ]] && continue
  heading="Other changes"
  text="$subject"
  if [[ "$subject" == *": "* ]]; then
    prefix="${subject%%: *}"
    for entry in "${headings[@]}"; do
      key="${entry%%|*}"
      if [[ "${prefix,,}" == "${key,,}" ]]; then
        heading="${entry#*|}"
        text="${subject#*: }"
        break
      fi
    done
  fi
  text="${text^}"
  add "$heading" "- $text ([\`$hash\`]($url/commit/$hash))"
done < <(git log "$range" --no-merges --reverse --format='%h%x09%s')

echo "## What's new in AcidBoy $version"
echo
if [[ ${#order[@]} -eq 0 ]]; then
  echo "No changes since $previous."
  echo
fi
# Known headings first, in the table's order, then "Other changes".
shown=()
for entry in "${headings[@]}" "Other|Other changes"; do
  heading="${entry#*|}"
  [[ -v "lines[$heading]" ]] || continue
  [[ " ${shown[*]-} " == *" $heading "* ]] && continue
  shown+=("$heading")
  echo "### $heading"
  echo
  printf '%s' "${lines[$heading]}"
  echo
done

owner="${repo%%/*}"
cat <<EOF
## Downloads

| Platform | File |
| --- | --- |
| Windows (x64) | \`AcidBoy-$version-windows-x64.zip\` |
| macOS (Apple Silicon) | \`AcidBoy-$version-macos-arm64.zip\` |
| macOS (Intel) | \`AcidBoy-$version-macos-x64.zip\` |
| Linux (x64) | \`AcidBoy-$version-linux-x64.tar.gz\` |
| SteamOS / Steam Deck, any x64 Linux | \`AcidBoy-$version-x86_64.AppImage\` |
| Android 8.0+ | \`AcidBoy-$version-android.apk\` |
| iOS 15+ (unsigned, for sideloading) | \`AcidBoy-$version-ios-unsigned.ipa\` |
| Your own AcidBoy Online server | \`acidboy-server-$version-*\` archives, or \`docker pull ghcr.io/${owner,,}/acidboy-server:$version\` |

The macOS apps aren't notarized: the first time, right-click AcidBoy and choose **Open**. The iOS app must be signed
by a sideloading tool such as AltStore or Sideloadly. \`SHA256SUMS.txt\` lists every file's checksum.

EOF
if [[ -n "$previous" ]]; then
  echo "**Full changelog:** [$previous...v$version]($url/compare/$previous...v$version)"
else
  echo "**Full changelog:** [all commits]($url/commits/v$version)"
fi
