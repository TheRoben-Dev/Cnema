#!/usr/bin/env bash
# Adds one platform's builds to a release, creating the release if this platform is the first to finish.
# The platforms run this at the same time, in any order.
#
#   publish-release.sh <owner/repo> <version> <folder with builds> [commit to tag]
set -euo pipefail
repo=$1 tag="v${2#v}" dir=$3 commit=${4:-}

exists() { gh release view "$tag" --repo "$repo" >/dev/null 2>&1; }

if ! exists; then
  # The release notes are this version's section of CHANGELOG.md, the same text the app shows.
  notes=$(mktemp)
  awk -v v="${tag#v}" '$0 == "## " v {on=1; next} /^## / {on=0} on' CHANGELOG.md > "$notes"
  [ -s "$notes" ] || echo "Savefile $tag." > "$notes"
  cat >> "$notes" <<'NOTES'

**Downloads:** each system's build is added here as soon as it's ready. If yours isn't listed yet, check back in a few minutes.

**Installing:** macOS: unzip, move Cnema.app to Applications, then right-click and Open the first time (the app file keeps its old name for now so updates keep working; it shows as Savefile). Windows: run the Savefile setup (choose just you or everyone on the PC; Windows SmartScreen may warn the first time because the installer is not signed: click More info, then Run anyway), or take the zip to run it without installing (portable, e.g. from a USB stick). Linux: needs libvlc5, vlc-plugin-base and ffmpeg from your distribution, plus gpu-screen-recorder for clipping on Wayland or in Steam Game Mode; put the savefile launcher on PATH. Savefile (formerly Cnema) installs later versions by itself.
NOTES
  # Created without files: that is a single request, so when two platforms finish together one wins and the other
  # uses its release (with files, gh makes a draft first and both could end up with their own). It is not "latest"
  # until it holds a build, so the app never sees an empty release.
  args=(--repo "$repo" --title "Savefile $tag" --notes-file "$notes" --latest=false)
  [ -n "$commit" ] && args+=(--target "$commit")
  if ! gh release create "$tag" "${args[@]}"; then
    sleep "${RETRY_DELAY:-5}"
    exists || { echo "Could not create $tag in $repo"; exit 1; }
    echo "Another platform created $tag first; adding to it"
  fi
fi

# A re-run replaces what an earlier attempt left behind.
gh release upload "$tag" "$dir"/* --repo "$repo" --clobber

# Never move "latest" backwards, e.g. when a failed platform of an older version is re-run.
latest=$(gh api "repos/$repo/releases/latest" --jq .tag_name 2>/dev/null) || latest=""
if [ "$latest" = "$tag" ]; then
  echo "$tag is already the latest release"
elif [ -z "$latest" ] || [ "$(printf '%s\n' "$latest" "$tag" | sort -V | tail -1)" = "$tag" ]; then
  gh release edit "$tag" --repo "$repo" --latest
else
  echo "$latest is newer than $tag; left it as the latest release"
fi
