#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
workflow="$root/.github/workflows/release-gui.yml"

job() {
  awk -v name="$1" '
    { sub(/\r$/, "") }
    /^  [a-zA-Z0-9_-]+:[[:space:]]*$/ { active = ($1 == name ":") }
    active
  ' "$workflow"
}

for name in build msi snap release; do
  if ! grep -Fq 'ref: ${{ needs.resolve.outputs.commit }}' <<< "$(job "$name")"; then
    echo "$name must check out the resolved release commit" >&2
    exit 1
  fi
done

props="$root/samples/OnvifLib.Gui/ffmpeg.props"
for rid in linux-x64 win-x64; do
  read -r url sha < <(job build | awk -v rid="$rid" '
    $1 == "-" && $2 == "rid:" { active = ($3 == rid) }
    active && $1 == "ffmpeg_url:" { url = $2 }
    active && $1 == "ffmpeg_sha:" { sha = $2 }
    END { print url, sha }
  ')
  archive=${url##*/}
  if [[ ! "$sha" =~ ^[0-9a-f]{64}$ || ! "$archive" =~ ^ffmpeg-n8\.1\.([0-9]+)- ]]; then
    echo "$rid requires a reviewed FFmpeg 8.1 archive and a SHA-256 digest" >&2
    exit 1
  fi
  patch=${BASH_REMATCH[1]}
  # This retained 8.1.3 build already includes the RTSP backport e600aca961.
  if (( 10#$patch < 4 )) && [[ "$archive" != ffmpeg-n8.1.3-1018-g945159fc5b-* ]]; then
    echo "$rid pins FFmpeg 8.1.$patch without a verified backport of the 8.1.4 RTSP fix" >&2
    exit 1
  fi
  if [[ "$rid" == win-x64 ]]; then
    grep -Fq "<FfmpegWinX64Url>$url</FfmpegWinX64Url>" "$props" &&
      grep -Fq "<FfmpegWinX64Sha256>$sha</FfmpegWinX64Sha256>" "$props" || {
        echo "Windows publish, MSI, and release ZIP must use the same FFmpeg pin" >&2
        exit 1
      }
  fi
done
if ! grep -Eq '<FfmpegWinX64ExeSha256>[0-9a-f]{64}</FfmpegWinX64ExeSha256>' "$props"; then
  echo "Windows packaging requires a SHA-256 digest for the bundled ffmpeg.exe" >&2
  exit 1
fi

release=$(job release)
grep -Fq "if: needs.resolve.outputs.tag != ''" <<< "$release"
grep -Fq 'tag_name: ${{ needs.resolve.outputs.tag }}' <<< "$release"
grep -Fq 'target_commitish: ${{ needs.resolve.outputs.commit }}' <<< "$release"
grep -Fq "if: needs.resolve.outputs.publish_snap == 'true'" <<< "$(job snap)"

# Give the dispatcher a newer branch and real tags on the earlier revision.
# All fixture objects and refs live in a disposable repository.
tmp_root=$(cd "${TMPDIR:-/tmp}" && pwd -P)
scratch=$(mktemp -d "$tmp_root/onviflib-release.XXXXXXXX")
trap 'cd "$root" && [[ "$scratch" == "$tmp_root"/onviflib-release.* ]] && rm -rf -- "$scratch"' EXIT
export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1 GIT_ALLOW_PROTOCOL=file
export GIT_AUTHOR_NAME=Fixture GIT_AUTHOR_EMAIL=fixture@example.invalid
export GIT_COMMITTER_NAME="$GIT_AUTHOR_NAME" GIT_COMMITTER_EMAIL="$GIT_AUTHOR_EMAIL"
git init --quiet --bare "$scratch/origin.git"
cd "$scratch/origin.git"
tree=$(git mktree </dev/null)
tagged=$(git commit-tree "$tree" -m "Tagged release")
dispatch=$(git commit-tree "$tree" -p "$tagged" -m "Later dispatch branch")
git update-ref refs/heads/main "$dispatch"
git update-ref refs/heads/gui-2.0 "$dispatch"
git symbolic-ref HEAD refs/heads/main
git tag gui-1.2 "$tagged"
git tag 1.2.3 "$tagged"
git tag -a gui-1.2.3 "$tagged" -m "Annotated release"
git tag gui-1.2.3-preview "$tagged"
git clone --quiet . "$scratch/work"
cd "$scratch/work"

# Exercise the inline Actions steps with the same variables GitHub supplies.
step_script() {
  job "$1" | awk -v marker="$2" '
    index($0, marker) { found = 1 }
    found && /^        run: \|[[:space:]]*$/ { script = 1; next }
    script && /^          / { print substr($0, 11); next }
    script && /[^[:space:]]/ { exit }
  '
}
step_script resolve 'id: source' > "$scratch/resolve.sh"
test -s "$scratch/resolve.sh"
export GITHUB_OUTPUT="$scratch/output"
resolve() {
  : > "$GITHUB_OUTPUT"
  git update-ref --no-deref HEAD "$2"
  GITHUB_REF="$1" GITHUB_SHA="$2" TAG_INPUT="$3" bash "$scratch/resolve.sh"
}

expect() {
  grep -Fxq "$1=$2" "$GITHUB_OUTPUT" || {
    echo "Expected $1=$2 in resolver output" >&2
    cat "$GITHUB_OUTPUT" >&2
    exit 1
  }
}

for tag in gui-1.2 gui-1.2.3 1.2.3; do
  resolve refs/heads/main "$dispatch" "$tag"
  expect tag "$tag"
  expect commit "$tagged"
  expect msi_version "${tag#gui-}"
  expect snap_version "${tag#gui-}"
  expect publish_snap true
done

resolve refs/tags/gui-1.2.3 "$tagged" ""
expect commit "$tagged"
expect tag gui-1.2.3
expect publish_snap true

resolve refs/heads/main "$dispatch" ""
expect commit "$dispatch"
expect tag ""
expect publish_snap false
expect msi_version "0.0.0"
expect snap_version "0.0.0+git${dispatch:0:7}"

resolve refs/heads/gui-2.0 "$dispatch" ""
expect tag ""
expect publish_snap false

resolve refs/heads/main "$dispatch" gui-1.2.3-preview
expect commit "$tagged"
expect tag gui-1.2.3-preview
expect publish_snap false

if resolve refs/heads/main "$dispatch" gui-2.0; then
  echo "A branch with the requested name was accepted as a release tag" >&2
  exit 1
fi
if resolve refs/heads/main "$dispatch" 'gui-1.2~1'; then
  echo "A Git revision expression was accepted as a tag" >&2
  exit 1
fi
if resolve refs/tags/gui-1.2 "$dispatch" ""; then
  echo "A tag pointing away from the event commit was accepted" >&2
  exit 1
fi

# Both publishers run the same check before making their artifacts public.
[[ "$(job snap)" == *'&verify_release_tag'*'uses: snapcore/action-publish@'* ]]
[[ "$release" == *'*verify_release_tag'*'uses: softprops/action-gh-release@'* ]]
step_script snap '&verify_release_tag' > "$scratch/verify.sh"
test -s "$scratch/verify.sh"
export TAG=gui-1.2.3 COMMIT="$tagged"
bash "$scratch/verify.sh"
git --git-dir="$scratch/origin.git" update-ref "refs/tags/$TAG" "$dispatch"
if bash "$scratch/verify.sh"; then
  echo "Publication with a moved tag was accepted" >&2
  exit 1
fi
git --git-dir="$scratch/origin.git" update-ref -d "refs/tags/$TAG"
if bash "$scratch/verify.sh"; then
  echo "Publication with a deleted tag was accepted" >&2
  exit 1
fi
