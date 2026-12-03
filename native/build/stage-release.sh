#!/usr/bin/env bash
# Stages the complete download folder in native/artifacts/release/upload/ (never a delta):
#   StemSplitter-<version>-arm64.dmg   the notarized, stapled Apple Silicon DMG
#   StemSplitter-<version>-x64.dmg     the notarized, stapled Intel DMG
#   index.html                         deploy/index.html with the version, file names, sizes and SHA-256s stamped in
#   screenshot.png, icon.png           deploy/screenshot.png and deploy/icon.png, unchanged (the page's images)
#   web.config                         deploy/web.config, unchanged
#
# Then verifies the staged folder: each download link points at its staged DMG, and the sizes and SHA-256s on the
# page match the DMGs' bytes. Refuses a DMG that is not signed, notarized and stapled, holds the wrong version or
# build, or the wrong architecture (so a --skip-notarize build can never be staged).
#
# Usage: native/build/stage-release.sh
# Takes both DMGs for the version in native/Directory.Build.props from native/artifacts/release/.
# Nothing here contacts any server. Next: native/build/pack-for-lymedeploy.sh --dry-run
set -euo pipefail

source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/release-common.sh"
case "${1:-}" in -h|--help) usage "$0"; exit 0 ;; "") ;; *) echo "Unknown arg: $1 (see --help)" >&2; exit 2 ;; esac

VERSION="$(app_version)"
BUILD="$(app_build)"
[[ -f "$DEPLOY_DIR/index.html" ]] || die "deploy/index.html not found."
[[ -f "$DEPLOY_DIR/web.config" ]] || die "deploy/web.config not found."
for img in screenshot.png icon.png; do [[ -f "$DEPLOY_DIR/$img" ]] || die "deploy/$img not found (the page shows it)."; done

step "Staging $PRODUCT $VERSION (build $BUILD) into ${UPLOAD_DIR#"$REPO_ROOT/"}/"

# ---- each DMG must be what package.sh promised ----
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
for rid in "${RIDS[@]}"; do
  f="$(dmg_filename "$VERSION" "$rid")"
  src="$RELEASE_DIR/$f"
  [[ -f "$src" ]] || die "$src not found. Run native/build/package.sh first."
  codesign --verify --strict "$src" || die "$f is not validly signed."
  xcrun stapler validate -q "$src" || die "$f has no valid stapled notarization ticket."
  spctl --assess --type open --context context:primary-signature "$src" 2>/dev/null || die "Gatekeeper rejects $f."
  mnt="$WORK/mnt-$rid"; mkdir -p "$mnt"
  hdiutil attach "$src" -readonly -nobrowse -noautoopen -mountpoint "$mnt" >/dev/null 2>&1
  cp "$mnt/$PRODUCT.app/Contents/Info.plist" "$WORK/$rid-Info.plist" 2>/dev/null || true
  got_arch="$(lipo -archs "$mnt/$PRODUCT.app/Contents/MacOS/$EXE" 2>/dev/null || true)"
  stapled_app=0; xcrun stapler validate -q "$mnt/$PRODUCT.app" && stapled_app=1
  hdiutil detach "$mnt" -quiet
  [[ -f "$WORK/$rid-Info.plist" ]] || die "no $PRODUCT.app/Contents/Info.plist inside $f."
  [[ "$stapled_app" == 1 ]] || die "the app inside $f carries no stapled ticket."
  [[ "$got_arch" == "$(lipo_arch "$rid")" ]] || die "the app inside $f is '$got_arch', expected $(lipo_arch "$rid")."
  v="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$WORK/$rid-Info.plist")"
  b="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleVersion' "$WORK/$rid-Info.plist")"
  [[ "$v" == "$VERSION" && "$b" == "$BUILD" ]] || die "the app inside $f is $v ($b); Directory.Build.props says $VERSION ($BUILD)."
  say "$f: signed, notarized, stapled (DMG and app), $got_arch, $VERSION (build $BUILD)"
done

# ---- stage ----
rm -rf "$UPLOAD_DIR"
mkdir -p "$UPLOAD_DIR"
for rid in "${RIDS[@]}"; do cp "$RELEASE_DIR/$(dmg_filename "$VERSION" "$rid")" "$UPLOAD_DIR/"; done
cp "$DEPLOY_DIR/web.config" "$UPLOAD_DIR/web.config"
cp "$DEPLOY_DIR/screenshot.png" "$DEPLOY_DIR/icon.png" "$UPLOAD_DIR/"

# ---- Appcast (auto-update): NOT YET. --------------------------------------------------------------------------------
# The Sparkle/NetSparkle work is being prototyped separately. When it lands, this is where it goes: sign each staged
# DMG with the EdDSA key and write one feed per architecture (for example appcast-arm64.xml and appcast-x64.xml, or
# one feed the app filters by architecture), then check each feed's enclosure URL, length and version against its DMG.
# Also add the feed files to ALLOWED below, to pack-for-lymedeploy.sh's required set and checks, to
# verify-published.sh, and to deploy/deploy.yaml's publishLast (ahead of index.html) and smoke tests.
# ---------------------------------------------------------------------------------------------------------------------

TEMPLATE="$DEPLOY_DIR/index.html" OUT="$UPLOAD_DIR/index.html" VERSION="$VERSION" BUILD="$BUILD" MIN_MACOS="$MIN_MACOS" \
ARM64_FILE="$(dmg_filename "$VERSION" osx-arm64)" X64_FILE="$(dmg_filename "$VERSION" osx-x64)" UPLOAD="$UPLOAD_DIR" \
python3 -I - <<'PYEOF'
import hashlib, os
e = os.environ
html = open(e['TEMPLATE'], encoding='utf-8').read()
subs = {'{{VERSION}}': e['VERSION'], '{{VERSION_SHORT}}': '.'.join(e['VERSION'].split('.')[:2]), '{{BUILD}}': e['BUILD'], '{{MIN_MACOS}}': e['MIN_MACOS']}
for key in ('ARM64', 'X64'):
    name = e[key + '_FILE']
    path = os.path.join(e['UPLOAD'], name)
    size = os.path.getsize(path)
    subs.update({
        '{{%s_FILE}}' % key: name,
        '{{%s_BYTES}}' % key: str(size),
        '{{%s_SIZE}}' % key: '%.0f MB' % (size / 1e6),
        '{{%s_SHA}}' % key: hashlib.sha256(open(path, 'rb').read()).hexdigest(),
    })
for k, v in subs.items():
    html = html.replace(k, v)
if '{{' in html:
    raise SystemExit('ERROR: unreplaced placeholder left in index.html')
open(e['OUT'], 'w', encoding='utf-8').write(html)
PYEOF

# ---- verify the staged folder ----
UPLOAD="$UPLOAD_DIR" VERSION="$VERSION" ARM64_FILE="$(dmg_filename "$VERSION" osx-arm64)" X64_FILE="$(dmg_filename "$VERSION" osx-x64)" \
python3 -I - <<'PYEOF'
import hashlib, os, sys
import xml.etree.ElementTree as ET
from html.parser import HTMLParser

e = os.environ
up, version = e['UPLOAD'], e['VERSION']
dmgs = {'arm64': e['ARM64_FILE'], 'x64': e['X64_FILE']}
fail = lambda m: sys.exit('ERROR: ' + m)

IMAGES = {'screenshot.png', 'icon.png'}
ALLOWED = set(dmgs.values()) | {'index.html', 'web.config'} | IMAGES
names = set(os.listdir(up))
if names != ALLOWED:
    fail(f'staged folder has {sorted(names)}; expected {sorted(ALLOWED)}')

class P(HTMLParser):
    def __init__(self):
        super().__init__(); self.links = {}; self.shas = {}; self._sha = None
    def handle_starttag(self, tag, attrs):
        a = dict(attrs); i = a.get('id') or ''
        if tag == 'a' and i.startswith('download-'): self.links[i[9:]] = (a.get('href'), a.get('data-bytes'))
        if tag == 'code' and i.startswith('sha256-'): self._sha = i[7:]
    def handle_data(self, d):
        if self._sha: self.shas[self._sha] = d.strip(); self._sha = None
text = open(os.path.join(up, 'index.html'), encoding='utf-8').read()
p = P(); p.feed(text)
for arch, name in dmgs.items():
    path = os.path.join(up, name)
    size = os.path.getsize(path)
    sha = hashlib.sha256(open(path, 'rb').read()).hexdigest()
    href, nbytes = p.links.get(arch, (None, None))
    if href != name: fail(f'{arch} link is {href!r}, expected {name!r}')
    if nbytes != str(size): fail(f'{arch} link says {nbytes} bytes, the DMG is {size}')
    if p.shas.get(arch) != sha: fail(f'{arch} SHA-256 on the page differs from the DMG')
    print(f'  page {arch}: link, size ({size} bytes) and SHA-256 match {name}')
if text.count(version) < 2: fail('page does not show the version')
for img in sorted(IMAGES):
    if f'src="{img}"' not in text: fail(f'page does not show {img}')
    if os.path.getsize(os.path.join(up, img)) < 1000: fail(f'{img} is empty or tiny')
    if open(os.path.join(up, img), 'rb').read(8) != b'\x89PNG\r\n\x1a\n': fail(f'{img} is not a PNG')
print('  page images present: ' + ', '.join(sorted(IMAGES)))

raw = open(os.path.join(up, 'web.config'), encoding='utf-8').read()
if '<!--' in raw: fail('web.config must not contain comments')
if 'mimeMap' in raw: fail('web.config must not contain mimeMap (.dmg is mapped at the site level)')
ET.fromstring(raw)
print('  web.config is well-formed, comment-free, no mimeMap')
PYEOF

step "Staged"
ls -l "$UPLOAD_DIR" | awk 'NR>1 {printf "  %-40s %s bytes\n", $9, $5}'
say "Next: native/build/pack-for-lymedeploy.sh --dry-run"
