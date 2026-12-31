#!/bin/bash
# Publishes a staged Stem Splitter release through LymeDeploy:
#
#   pack     native/artifacts/release/upload/  ->  native/artifacts/release/StemSplitter.Downloads.<v>.nupkg (verified)
#   push     lymedeploy push-package
#   release  lymedeploy create-release --project stem-splitter-downloads
#   deploy   lymedeploy deploy --environment Production --wait, then verify-published.sh
#
# Adapted from MikeDirStat's scripts/pack-for-lymedeploy.sh, for two DMGs (arm64 and x64) and their two update feeds,
# plus the Windows MSI and its feed (latest-win-x64.json) and the Linux AppImage and its feed (latest-linux-x64.json).
# The project (deploy/deploy.yaml) runs publish-files into C:\WebApps\Downloads\stem-splitter on IADEV-2025: adds
# and replaces, never prunes (older installers stay for rollback), the four feeds and then index.html strictly last
# (they point at the installers), web.config protected, ACLs reset, then a smoke test for the page and each feed.
#
# The pack checks the staged folder again (release_staging.py check-staged: exactly the expected files, the page's
# links, sizes and SHA-256s), the Windows feed against the MSI (URL, size, SHA-256, version, build), the Linux feed
# against the AppImage (the same, plus an Ed25519 signature that verifies the AppImage) and each appcast's newest item
# against its staged DMG (public URL, length, an EdDSA signature that verifies the DMG). A real publish also needs those
# signatures to verify under the PINNED key (native/build/sparkle-public-ed-key.txt):
# a build or feed made with a throwaway STEM_SPARKLE_TEST_KEY is packed and checked by --dry-run but never published.
# After a successful publish the published feeds are copied to deploy/ (the appcasts' earlier items for the next
# release, and the Windows and Linux feeds for stage-release.sh --win-published): commit them.
#
# Run it AFTER stage-release.sh has staged and checked the folder. Only --dry-run is safe without the owner's say-so:
# push, release and deploy publish to a public site.
#
# Usage: native/build/pack-for-lymedeploy.sh [options]
#   --version x.y.z      Release to publish (default: <Version> in native/Directory.Build.props)
#   --upload DIR         Staged folder (default: native/artifacts/release/upload)
#   --out DIR            Where the .nupkg goes (default: native/artifacts/release)
#   --project SLUG       LymeDeploy project (default: stem-splitter-downloads)
#   --environment ENV    Environment (default: Production)
#   --package-version P  Package version (default: <v>). To republish an already
#                        published app version with new content (the Windows
#                        build added, the page or its images changed), use
#                        <v>.<N> (1.1.0.1, then 1.1.0.2): the feed never takes a
#                        changed package under a version it already has, and
#                        <v>.<N> sorts after <v> (<v>-<suffix> would sort before).
#   --release-version V  LymeDeploy release version (default: the package version). Use e.g.
#                        1.1.0.1-r2 to cut a new release of the same package, the
#                        only way a deployment picks up variables added later.
#   --from-pack | --from-push | --from-release | --from-deploy
#                        Resume a publish that stopped partway.
#   --languages LIST     The page languages stage-release.sh rendered (its --languages, e.g. en).
#                        Default: every language in deploy/i18n/languages.json.
#   --wait-timeout MIN   Minutes to wait for the deployment (default 15).
#                        Giving up is not a failure; the deployment carries on.
#   --dry-run            Build and verify the .nupkg, print every LymeDeploy
#                        command, run none of them. Needs no CLI and no network.
#
# The CLI comes from $LYMEDEPLOY_CLI, else `lymedeploy` on PATH. Server and API
# key come from the CLI's own config; this script never reads or prints a key.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=windows/windows-common.sh
source "$SCRIPT_DIR/windows/windows-common.sh"   # release-common.sh plus the Windows names
# shellcheck source=linux/linux-common.sh
source "$SCRIPT_DIR/linux/linux-common.sh"       # and the Linux names
DIST_DIR="$RELEASE_DIR"

VERSION=""; UPLOAD=""; OUT_DIR=""; PROJECT="$LYMEDEPLOY_PROJECT"; ENVIRONMENT="Production"
PKG_VERSION=""; RELEASE_VERSION=""; START_AT="pack"; DRY_RUN=0; WAIT_MIN=15; LANGUAGES=""
while [[ $# -gt 0 ]]; do
    case "$1" in
        --version) VERSION="$2"; shift 2 ;;
        --upload) UPLOAD="$2"; shift 2 ;;
        --out) OUT_DIR="$2"; shift 2 ;;
        --project) PROJECT="$2"; shift 2 ;;
        --environment) ENVIRONMENT="$2"; shift 2 ;;
        --package-version) PKG_VERSION="$2"; shift 2 ;;
        --release-version) RELEASE_VERSION="$2"; shift 2 ;;
        --from-pack) START_AT="pack"; shift ;;
        --from-push) START_AT="push"; shift ;;
        --from-release) START_AT="release"; shift ;;
        --from-deploy) START_AT="deploy"; shift ;;
        --wait-timeout) WAIT_MIN="$2"; shift 2 ;;
        --languages) LANGUAGES="$2"; shift 2 ;;
        --dry-run) DRY_RUN=1; shift ;;
        -h|--help) awk 'NR == 1 && /^#!/ { next } /^#/ { sub(/^# ?/, ""); print; next } { exit }' "$0"; exit 0 ;;
        *) echo "Unknown arg: $1 (see --help)" >&2; exit 2 ;;
    esac
done

[[ -z "$VERSION" ]] && VERSION="$(app_version)"
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "version '$VERSION' is not x.y.z."
[[ -z "$UPLOAD" ]] && UPLOAD="$UPLOAD_DIR"
[[ -z "$OUT_DIR" ]] && OUT_DIR="$DIST_DIR"
[[ -z "$PKG_VERSION" ]] && PKG_VERSION="$VERSION"
[[ "$PKG_VERSION" =~ ^${VERSION//./\\.}(\.[0-9]+|-[0-9A-Za-z.]+)?$ ]] || die "package version '$PKG_VERSION' must be $VERSION, $VERSION.<N> (e.g. $VERSION.1) or $VERSION-<suffix>."
[[ -z "$RELEASE_VERSION" ]] && RELEASE_VERSION="$PKG_VERSION"
NUPKG="$OUT_DIR/$PACKAGE_ID.$PKG_VERSION.nupkg"
ARM64_FILE="$(dmg_filename "$VERSION" osx-arm64)"
X64_FILE="$(dmg_filename "$VERSION" osx-x64)"
MSI_FILE="$(msi_filename "$VERSION")"
WIN_FEED="$(win_feed_filename)"
APPIMAGE_FILE="$(appimage_filename "$VERSION")"
LINUX_FEED="$(linux_feed_filename)"
LANG_ARGS=(); [[ -n "$LANGUAGES" ]] && LANG_ARGS=(--languages "$LANGUAGES")

step_index() { case "$1" in pack) echo 1 ;; push) echo 2 ;; release) echo 3 ;; deploy) echo 4 ;; esac; }
should_run() { [[ "$(step_index "$1")" -ge "$(step_index "$START_AT")" ]]; }
resume_hint() {
    echo "" >&2
    echo "  Resume from this step once it is fixed:" >&2
    echo "    $0 --version $VERSION --package-version $PKG_VERSION --release-version $RELEASE_VERSION${LANGUAGES:+ --languages $LANGUAGES} --from-$1" >&2
    echo "" >&2
}

# ---- 0. CLI first: a missing CLI should cost a second, not a pack ----------------
CLI=""
if [[ -n "${LYMEDEPLOY_CLI:-}" ]]; then
    [[ -x "$LYMEDEPLOY_CLI" ]] || die "\$LYMEDEPLOY_CLI ($LYMEDEPLOY_CLI) is not executable."
    CLI="$LYMEDEPLOY_CLI"
elif command -v lymedeploy >/dev/null 2>&1; then
    CLI="$(command -v lymedeploy)"
elif [[ "$DRY_RUN" == 1 ]]; then
    CLI="lymedeploy"
    echo "  (dry run) the LymeDeploy CLI is not on PATH; a real run needs it." >&2
else
    cat >&2 <<EOF
ERROR: the LymeDeploy CLI was not found. Point \$LYMEDEPLOY_CLI at it or put
'lymedeploy' on PATH. To build it (writes nothing into the lymedeploy repo):

  dotnet publish ~/git/lymedeploy/WebApi/LymeDeploy.Cli/LymeDeploy.Cli.csproj \\
      -c Release --artifacts-path /tmp/lymedeploy-cli-build -o ~/.local/lymedeploy-cli
  ln -sf ~/.local/lymedeploy-cli/lymedeploy ~/.local/bin/lymedeploy

Packing alone still works: $0 --version $VERSION --dry-run
EOF
    exit 1
fi
# An x64 CLI under Rosetta reads DOTNET_ROOT_X64 before DOTNET_ROOT; with only DOTNET_ROOT set to the arm64 SDK it
# fails to load hostfxr ("incompatible architecture"). Point it at the x64 runtime when there is one.
if [[ -z "${DOTNET_ROOT_X64:-}" && -d /usr/local/share/dotnet/x64/host/fxr ]]; then
    export DOTNET_ROOT_X64=/usr/local/share/dotnet/x64
fi

run() { # echo, then run unless --dry-run
    say "\$ $*"
    [[ "$DRY_RUN" == 1 ]] && return 0
    "$@"
}

echo ""
hr
echo "  Publishing $PRODUCT $VERSION through LymeDeploy"
hr
say "staged     $UPLOAD"
say "package    $PACKAGE_ID $PKG_VERSION  ->  $NUPKG"
say "project    $PROJECT  ->  $ENVIRONMENT   (release $RELEASE_VERSION)"
say "public     $PUBLIC_BASE_URL"
say "languages  ${LANGUAGES:-every language in deploy/i18n/languages.json}"
say "CLI        $CLI"
[[ "$START_AT" != pack ]] && say "starting at  $START_AT (earlier steps skipped)"
[[ "$DRY_RUN" == 1 ]] && say "DRY RUN: nothing is pushed, released or deployed"

# ---- 1. Pack ----------------------------------------------------------------------
if should_run pack; then
    step "1. Pack: check the staged folder, build and verify the .nupkg"
    [[ -d "$UPLOAD" ]] || { echo "ERROR: $UPLOAD does not exist. Run native/build/stage-release.sh first." >&2; exit 1; }
    mkdir -p "$OUT_DIR"
    rm -f "$NUPKG"
    # The update feeds: the key their signatures must verify under. Publishing needs the pinned key; a dry run also
    # accepts a throwaway STEM_SPARKLE_TEST_KEY and says the result can never be published.
    CHECK_KEY="$(pinned_public_key)"
    if using_test_key; then
        [[ "$DRY_RUN" == 1 ]] || die "STEM_SPARKLE_TEST_KEY is set: a feed signed with a throwaway key is never published. Unset it and stage with the real key."
        CHECK_KEY="$(release_public_key)" || die "could not read STEM_SPARKLE_TEST_KEY."
        say "update key THROWAWAY TEST KEY $CHECK_KEY: this package is checked but can NEVER be published"
    elif [[ -z "$CHECK_KEY" ]]; then
        echo "ERROR: no pinned update key (${SPARKLE_PUBLIC_KEY_FILE#"$REPO_ROOT/"}), so the feeds' signatures cannot be checked." >&2
        key_owner_step
        exit 1
    else
        say "update key $CHECK_KEY (pinned)"
    fi
    for rid in "${RIDS[@]}"; do
        dmg_name="$(dmg_filename "$VERSION" "$rid")"; feed_name="$(feed_filename "$rid")"
        [[ -f "$UPLOAD/$feed_name" ]] || { echo "ERROR: $UPLOAD/$feed_name is missing. Run stage-release.sh." >&2; resume_hint pack; exit 1; }
        [[ -f "$UPLOAD/$dmg_name" ]] || { echo "ERROR: $UPLOAD/$dmg_name is missing. Run stage-release.sh." >&2; resume_hint pack; exit 1; }
        python3 -I "$APPCAST_PY" check --feed "$UPLOAD/$feed_name" --dmg "$UPLOAD/$dmg_name" --url "$PUBLIC_BASE_URL$dmg_name" \
            --public-key "$CHECK_KEY" --version "$VERSION" --min-macos "$MIN_MACOS" \
            || { echo "ERROR: $feed_name does not match $dmg_name under the update key; re-run stage-release.sh." >&2; resume_hint pack; exit 1; }
        say "feed       $feed_name: newest item is $dmg_name (URL, length, signature verified)"
    done
    for f in "$MSI_FILE" "$WIN_FEED"; do
        [[ -f "$UPLOAD/$f" ]] || { echo "ERROR: $UPLOAD/$f is missing. Run stage-release.sh." >&2; resume_hint pack; exit 1; }
    done
    python3 -I "$STAGING_PY" check-win-feed "$UPLOAD/$WIN_FEED" --msi "$UPLOAD/$MSI_FILE" --base-url "$PUBLIC_BASE_URL" \
        --version "$VERSION" --build "$(app_build)" \
        || { echo "ERROR: $WIN_FEED does not match $MSI_FILE; re-run stage-release.sh." >&2; resume_hint pack; exit 1; }
    say "feed       $WIN_FEED: names $MSI_FILE (URL, size, SHA-256, version, build verified)"
    for f in "$APPIMAGE_FILE" "$LINUX_FEED"; do
        [[ -f "$UPLOAD/$f" ]] || { echo "ERROR: $UPLOAD/$f is missing. Run stage-release.sh." >&2; resume_hint pack; exit 1; }
    done
    [[ "$APPIMAGE_FILE" != *NOT-SHIPPABLE* ]] || die "a NOT-SHIPPABLE AppImage is never published."
    python3 -I "$STAGING_PY" check-linux-feed "$UPLOAD/$LINUX_FEED" --appimage "$UPLOAD/$APPIMAGE_FILE" --base-url "$PUBLIC_BASE_URL" \
        --version "$VERSION" --build "$(app_build)" --public-key "$CHECK_KEY" \
        || { echo "ERROR: $LINUX_FEED does not match $APPIMAGE_FILE under the update key; re-run make-feed.sh and stage-release.sh." >&2; resume_hint pack; exit 1; }
    say "feed       $LINUX_FEED: names $APPIMAGE_FILE (URL, size, SHA-256, version, build, signature verified)"
    python3 -I "$STAGING_PY" check-staged "$UPLOAD" --version "$VERSION" "${LANG_ARGS[@]+"${LANG_ARGS[@]}"}" \
        --download "arm64=$ARM64_FILE" --download "x64=$X64_FILE" --download "win-x64=$MSI_FILE" \
        --download "linux-x64=$APPIMAGE_FILE" \
        --feed "$(feed_filename osx-arm64)" --feed "$(feed_filename osx-x64)" --feed "$WIN_FEED" --feed "$LINUX_FEED" \
        || { echo "ERROR: the staged folder is not right; re-run stage-release.sh (and pass the same --languages)." >&2; resume_hint pack; exit 1; }
    say "page       links, sizes and SHA-256s match the DMGs, the MSI and the AppImage; the folder holds exactly the release"
    # A .nupkg is a zip with a .nuspec; LymeDeploy reads the identity from the
    # .nuspec and publishes the archive root into the target folder. Stored, not
    # deflated: the DMG and the MSI are already compressed.
    PACKAGE_ID="$PACKAGE_ID" VERSION="$VERSION" PKG_VERSION="$PKG_VERSION" SRC="$UPLOAD" NUPKG="$NUPKG" \
    INSTALLERS="$ARM64_FILE $X64_FILE $MSI_FILE $APPIMAGE_FILE" FEEDS="$(feed_filename osx-arm64) $(feed_filename osx-x64) $WIN_FEED $LINUX_FEED" \
    BASE_URL="$PUBLIC_BASE_URL" python3 -I - <<'PYEOF' || { resume_hint pack; exit 1; }
import hashlib, os, re, sys, zipfile
e = os.environ
pid, ver, src, out = e['PACKAGE_ID'], e['VERSION'], e['SRC'], e['NUPKG']
pkgver = e['PKG_VERSION']
installers, feeds = e['INSTALLERS'].split(), e['FEEDS'].split()
# check-staged has vouched for the folder: flat, plus one folder per extra page language holding its index.html
# and guide/ (the user guide and its pictures).
# Paths in the package use '/', as LymeDeploy matches them (fr/index.html).
names = sorted(os.path.relpath(os.path.join(d, f), src).replace(os.sep, '/')
               for d, _, files in os.walk(src) for f in files if f != '.DS_Store')
shas = {n: hashlib.sha256(open(os.path.join(src, n), 'rb').read()).hexdigest() for n in installers}

nuspec = f'''<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
  <metadata>
    <id>{pid}</id>
    <version>{pkgver}</version>
    <authors>Interapp Development, Inc.</authors>
    <description>Stem Splitter {ver} (arm64 and x64 DMGs, the x64 Windows MSI, the x86_64 Linux AppImage and their update feeds), published to {e['BASE_URL']} by LymeDeploy.</description>
  </metadata>
</package>
'''
content_types = '''<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="nuspec" ContentType="application/octet" />
  <Default Extension="dmg" ContentType="application/octet-stream" />
  <Default Extension="msi" ContentType="application/octet-stream" />
  <Default Extension="AppImage" ContentType="application/octet-stream" />
  <Default Extension="json" ContentType="application/json" />
  <Default Extension="html" ContentType="text/html" />
  <Default Extension="config" ContentType="application/xml" />
  <Default Extension="xml" ContentType="application/xml" />
  <Default Extension="png" ContentType="image/png" />
  <Default Extension="mp4" ContentType="video/mp4" />
  <Default Extension="js" ContentType="text/javascript" />
  <Default Extension="css" ContentType="text/css" />
</Types>
'''
with zipfile.ZipFile(out, 'w', zipfile.ZIP_STORED) as z:
    z.writestr(f'{pid}.nuspec', nuspec)
    z.writestr('[Content_Types].xml', content_types)
    for n in names:
        z.write(os.path.join(src, n), n)

# Round trip: readable, exactly the folder's files at their sizes, same bytes.
with zipfile.ZipFile(out) as z:
    if z.testzip():
        raise SystemExit(f'ERROR: {out} is corrupt.')
    infos = {i.filename: i for i in z.infolist() if i.filename not in (f'{pid}.nuspec', '[Content_Types].xml')}
    want = {n: os.path.getsize(os.path.join(src, n)) for n in names}
    if {k: v.file_size for k, v in infos.items()} != want:
        raise SystemExit(f'ERROR: package contents differ from {src}.')
    for n in installers:
        if hashlib.sha256(z.read(n)).hexdigest() != shas[n]:
            raise SystemExit(f'ERROR: {n} inside the package differs from the staged file.')
    for feed in feeds:
        if z.read(feed) != open(os.path.join(src, feed), 'rb').read():
            raise SystemExit(f'ERROR: {feed} inside the package differs from the staged feed.')
    if not re.search(rf'<id>{re.escape(pid)}</id>\s*<version>{re.escape(pkgver)}</version>', z.read(f'{pid}.nuspec').decode()):
        raise SystemExit('ERROR: nuspec id/version wrong.')
    print(f'  packed {len(infos)} files, {sum(want.values())/1048576:.1f} MB, verified:')
    for n in sorted(infos):
        print(f'    {n}  ({infos[n].file_size} bytes)')
PYEOF
    say "wrote $NUPKG ($(du -h "$NUPKG" | cut -f1))"
fi

# ---- 2. Push ----------------------------------------------------------------------
if should_run push; then
    step "2. Push $PACKAGE_ID $PKG_VERSION to the LymeDeploy feed"
    [[ "$DRY_RUN" == 1 || -f "$NUPKG" ]] || { echo "ERROR: $NUPKG not found (run from --from-pack)." >&2; exit 1; }
    set +e
    run "$CLI" push-package "$NUPKG"
    RC=$?
    set -e
    if [[ "$RC" != 0 ]]; then
        echo "  push failed (exit $RC); NOT creating a release." >&2
        [[ "$RC" == 4 ]] && echo "  Exit 4 is Conflict: $PACKAGE_ID $PKG_VERSION is already on the feed. If it is this exact package, resume with --from-release; if only the page or images changed, use --package-version $VERSION-site.<N>; otherwise ship a new version." >&2
        [[ "$RC" == 5 ]] && echo "  Exit 5 is Unauthorized: the API key was rejected (lymedeploy login / apikey create)." >&2
        resume_hint push; exit 1
    fi
fi

# ---- 3. Release -------------------------------------------------------------------
if should_run release; then
    step "3. Create release $RELEASE_VERSION in $PROJECT"
    set +e
    run "$CLI" create-release --project "$PROJECT" --version "$RELEASE_VERSION" \
        --package "$PACKAGE_ID=$PKG_VERSION" --notes "$PRODUCT $VERSION (package $PKG_VERSION)"
    RC=$?
    set -e
    if [[ "$RC" == 4 ]]; then
        say "release $RELEASE_VERSION already exists; continuing to the deploy."
    elif [[ "$RC" != 0 ]]; then
        echo "  create-release failed (exit $RC)." >&2
        [[ "$RC" == 3 ]] && echo "  Exit 3 is NotFound: does project '$PROJECT' exist? (lymedeploy apply -f $DEPLOY_DIR/deploy.yaml)" >&2
        [[ "$RC" == 5 ]] && echo "  Exit 5 is Unauthorized: the API key was rejected." >&2
        resume_hint release; exit 1
    fi
fi

# ---- 4. Deploy, wait, verify --------------------------------------------------------
if should_run deploy; then
    step "4. Deploy $RELEASE_VERSION to $ENVIRONMENT and wait"
    set +e
    run "$CLI" deploy --project "$PROJECT" --version "$RELEASE_VERSION" --environment "$ENVIRONMENT" \
        --wait --wait-timeout "$WAIT_MIN"
    RC=$?
    set -e
    case "$RC" in
        0) [[ "$DRY_RUN" == 1 ]] || say "deployment succeeded." ;;
        9)  echo "  The deployment FAILED or was cancelled. $PRODUCT $VERSION is NOT published." >&2
            echo "  Step logs: $DASHBOARD_URL ($PROJECT -> $ENVIRONMENT -> $RELEASE_VERSION)." >&2
            resume_hint deploy; exit 1 ;;
        10) echo "  Gave up waiting after $WAIT_MIN min. Not a failure: the deployment is probably still running." >&2
            echo "  Check: $CLI status --project $PROJECT --version $RELEASE_VERSION   or $DASHBOARD_URL" >&2
            echo "  When it shows succeeded: $SCRIPT_DIR/verify-published.sh $VERSION" >&2
            exit 1 ;;
        4)  echo "  Exit 4 is Conflict: a deployment of $PROJECT to $ENVIRONMENT is already running. Wait for it." >&2
            resume_hint deploy; exit 1 ;;
        *)  echo "  deploy failed (exit $RC). A 400 usually means the environment progression is not Production-only." >&2
            resume_hint deploy; exit 1 ;;
    esac

    step "5. Verify what the internet sees"
    if [[ "$DRY_RUN" == 1 ]]; then
        say "\$ $SCRIPT_DIR/verify-published.sh $VERSION"
    elif ! "$SCRIPT_DIR/verify-published.sh" "$VERSION" --upload "$UPLOAD"; then
        echo "" >&2
        echo "  The deployment succeeded but verification failed. If the page is stale (an old" >&2
        echo "  version), purge Cloudflare for the page (apex and www) and re-run:" >&2
        echo "    $SCRIPT_DIR/verify-published.sh $VERSION --upload $UPLOAD" >&2
        exit 1
    fi
fi

if [[ "$DRY_RUN" == 1 ]]; then
    step "Dry run complete: package built and verified, nothing pushed or deployed"
    if using_test_key; then
        say "The feeds are signed with a THROWAWAY test key: this package can never be published."
    else
        say "To publish (owner's go only; re-apply deploy/deploy.yaml first if it changed):"
        say "  $0 --version $VERSION --package-version $PKG_VERSION --release-version $RELEASE_VERSION${LANGUAGES:+ --languages $LANGUAGES}"
    fi
    exit 0
fi
step "Published $PRODUCT $VERSION"
# The published feeds become the next release's earlier items (stage-release.sh reads them from deploy/), and the Windows
# and Linux feeds what --win-published restages byte for byte.
for rid in "${RIDS[@]}"; do cp "$UPLOAD/$(feed_filename "$rid")" "$DEPLOY_DIR/$(feed_filename "$rid")"; done
cp "$UPLOAD/$WIN_FEED" "$DEPLOY_DIR/$WIN_FEED"
cp "$UPLOAD/$LINUX_FEED" "$DEPLOY_DIR/$LINUX_FEED"
say "Copied the published feeds to deploy/ ($(feed_filename osx-arm64), $(feed_filename osx-x64), $WIN_FEED, $LINUX_FEED):"
say "commit them, so the next release keeps these items."
say "Still yours: tag v$VERSION and push; if the Cloudflare purge step is still disabled in"
say "$PROJECT, purge the page and the four feeds by hand (apex and www): no installed copy may read a stale feed."
