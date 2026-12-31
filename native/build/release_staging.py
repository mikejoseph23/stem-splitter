#!/usr/bin/env python3
"""The download folder's checks, shared by stage-release.sh, pack-for-lymedeploy.sh and verify-published.sh. Standard
library only; run with ``python3 -I``.

Subcommands:
  check-msi       MSI --version V --build N --publisher NAME --feed-url URL
                  the Windows installer is shippable: its build-msi.sh record (MSI.build.json) names this file, its
                  SHA-256 and size match the bytes, it was signed (Authenticode Valid) by the pinned publisher on
                  BEAST, it carries this version, build and the public update feed, and nothing marked it NOT-SHIPPABLE
  win-feed        OUT --msi MSI --base-url URL --version V --build N [--minimum-os 10.0.19041]
                  writes latest-win-x64.json (msi_support.py's feed, the shape FeedUpdates reads) for the MSI
  check-win-feed  FEED --msi MSI --base-url URL --version V --build N
                  the feed names exactly this MSI at its public URL, with its size and SHA-256, version and build
  check-appimage  APPIMAGE --version V --build N --feed-url URL --public-key KEY
                  the Linux AppImage is shippable: its build-appimage.sh record (APPIMAGE.build.json) names this file,
                  its SHA-256 and size match the bytes, it carries this version, build, the public update feed and the
                  pinned update key, nothing marked it NOT-SHIPPABLE, and it is an x86_64 type 2 AppImage
  check-linux-feed FEED --appimage F --base-url URL --version V --build N --public-key KEY
                  latest-linux-x64.json (make-feed.sh) names exactly this AppImage at its public URL, with its size,
                  SHA-256, version and build, and its edSignature verifies the AppImage under KEY
  stamp-page      TEMPLATE OUT --upload DIR --version V --build N --min-macos M --download ID=FILE ...
                  [--i18n DIR] [--base-url URL] [--languages en,fr]
                  deploy/index.html in each language with the version and each download's file name, size and SHA-256
                  filled in: the default language at OUT, every other one at <OUT's folder>/<path>/index.html
  check-i18n      [--i18n DIR] [--template FILE] [--languages en,fr]
                  the page's catalogs: the template's keys are exactly en.json's, and every language has the same keys,
                  {name} placeholders, tags and line breaks as English (with --languages, only those languages:
                  one that is not rendered may have drifted from English since it was translated)
  check-staged    UPLOAD --version V --download ID=FILE ... [--feed NAME ...] [--i18n DIR] [--languages en,fr]
                  the staged folder holds exactly the downloads, the feeds, the page (and one folder per extra
                  language holding only its page), its images and web.config, and every page links each download with
                  its true size and SHA-256; and guide/ holds the user guide and exactly the pictures it shows
  images          [--i18n DIR] [--languages en,fr]
                  the images, clips and demo files the rendered pages show, one per line: icon.png, screenshot-live.png, each
                  language's screenshot, demo-live.mp4, and the File tab's working window, demo-window.js and
                  demo-window.css (stage-release.sh copies them from deploy/)
  guide           [--deploy DIR]
                  the user guide as staged, one path per line: guide/index.html, then each picture it shows
                  (stage-release.sh copies them from deploy/guide/)
  check-page      PAGE --upload DIR [--path fr] --version V --download ID=FILE ... [--i18n DIR]
                  a page as the site serves it at /<path>/ (verify-published.sh): the right <html lang>, hreflang links
                  and switcher for every language staged in DIR, and each download's link, size and SHA-256 equal to the
                  staged file's

A download ID is the page's id suffix: ``download-<ID>`` on the link, ``sha256-<ID>`` on its hash (arm64, x64, win-x64,
linux-x64). In the page template the placeholders are ``{{<KEY>_FILE}}``, ``_BYTES``, ``_SIZE`` and ``_SHA`` with KEY the
ID in capitals and ``-`` as ``_`` (ARM64, X64, WIN_X64, LINUX_X64).

--languages (a comma-separated list of codes from languages.json, the default among them) renders and expects only
those pages: a release can ship English alone while languages.json keeps every language (L4 published only English,
because the live Mac and Windows builds were English only). Without it, every language in languages.json.

The page's copy (deploy/i18n, languages.json lists the languages):
  {{t:key.path}}               the value at key.path in <lang>.json (nested objects, string leaves). Values are HTML:
                               inline tags (strong, a, code) stay in the value so a sentence is never cut in pieces.
                               Inside an attribute the value is escaped.
  {{t:key|size=ARM64_SIZE}}    a lower-case option names the release placeholder for {size} in the value: here
                               {{ARM64_SIZE}}, which the stamp then fills in (one sentence, three buttons)
  {{i18n:lang}}                the language code (<html lang>)
  {{i18n:root}}                "" on the root page, "../" on a language folder's page (images and downloads)
  {{i18n:screenshot}}          the page's screenshot of the app in its language: screenshot.png for the default,
                               screenshot-<path>.png for every other one (deploy/, staged at the folder root)
  {{DEMO_JS_V}}, {{DEMO_CSS_V}}  the versions of demo-window.js and demo-window.css (the start of their SHA-256)
  {{i18n:alternates}}          <link rel="alternate" hreflang> for every language plus x-default (needs --base-url);
                               nothing while there is only one language
  {{i18n:switcher}}            a plain list of links to the other languages, no script; nothing with only one language
Values name release values as ``{name}`` (lower case): {version} is {{VERSION}}, {min_macos} is {{MIN_MACOS}}, and so
on; a translation keeps them as they are. A translator only ever sees {name}, never {{NAME}}.
Translator notes are sibling keys in en.json, "@key": "note" beside "key" at the same level; every "@" key is skipped.
"""

from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import os
import re
import sys
import xml.etree.ElementTree as ET
from html.parser import HTMLParser
from pathlib import Path

IMAGES = ("screenshot.png", "icon.png")  # the default language's page; every other language has its own screenshot
REPO_ROOT = Path(__file__).resolve().parents[2]
I18N_DIR = REPO_ROOT / "deploy" / "i18n"
CFB_MAGIC = bytes.fromhex("d0cf11e0a1b11ae1")  # an MSI is an OLE compound file


def _msi_support():
    path = Path(__file__).resolve().parent / "windows" / "msi_support.py"
    spec = importlib.util.spec_from_file_location("msi_support", path)
    mod = importlib.util.module_from_spec(spec)
    sys.modules.setdefault("msi_support", mod)
    spec.loader.exec_module(mod)
    return mod


def _appimage_support():
    path = Path(__file__).resolve().parent / "linux" / "appimage_support.py"
    spec = importlib.util.spec_from_file_location("appimage_support", path)
    mod = importlib.util.module_from_spec(spec)
    sys.modules.setdefault("appimage_support", mod)
    spec.loader.exec_module(mod)
    return mod


def sha256_of(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


# ---- the Windows installer --------------------------------------------------------------------------------------------
def check_msi(msi: Path, *, version: str, build: int, publisher: str, feed_url: str) -> list[str]:
    """Problems that make the MSI unshippable (empty when it is fine).

    The Authenticode check runs on BEAST (Get-AuthenticodeSignature, in build-msi.sh), where Windows can verify it; this
    Mac has no tool for it. Its result is in the record, and the record is tied to these bytes by SHA-256 and size."""
    problems = []
    name = msi.name
    if "NOT-SHIPPABLE" in name:
        return [f"{name} is a NOT-SHIPPABLE build (unsigned, dirty tree, or another version, build or feed)"]
    if not msi.is_file():
        return [f"{msi} not found; build it with native/build/windows/build-msi.sh"]
    with open(msi, "rb") as f:
        if f.read(8) != CFB_MAGIC:
            problems.append(f"{name} is not an MSI (no compound-file header)")
    record_path = msi.with_name(name + ".build.json")
    if not record_path.is_file():
        return problems + [f"{record_path.name} not found: build-msi.sh writes it beside every MSI it accepts"]
    try:
        rec = json.loads(record_path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as ex:
        return problems + [f"{record_path.name} is not readable JSON ({ex})"]
    want = {"msi": name, "version": version, "build": build, "signature": "Valid", "signer": publisher, "feed": feed_url}
    for key, value in want.items():
        if rec.get(key) != value:
            problems.append(f"the record's {key} is {rec.get(key)!r}, expected {value!r}")
    if rec.get("notShippable"):
        problems.append(f"the record marks it NOT-SHIPPABLE: {'; '.join(rec['notShippable'])}")
    size = msi.stat().st_size
    if rec.get("size") != size:
        problems.append(f"the record's size is {rec.get('size')!r}, the file is {size} bytes (rebuilt or truncated?)")
    if rec.get("sha256") != sha256_of(msi):
        problems.append("the record's SHA-256 is not the file's: these are not the bytes build-msi.sh checked")
    return problems


def win_feed(msi: Path, *, base_url: str, version: str, build: int, minimum_os: str | None) -> dict:
    return _msi_support().feed(msi, base_url + msi.name, version, build, None, minimum_os)


def check_win_feed(doc: dict, msi: Path, *, base_url: str, version: str, build: int) -> list[str]:
    problems = list(_msi_support().check_feed(doc, msi))
    if doc.get("url") != base_url + msi.name:
        problems.append(f"url is {doc.get('url')!r}, expected {base_url + msi.name!r}")
    if doc.get("version") != version:
        problems.append(f"version is {doc.get('version')!r}, expected {version!r}")
    if doc.get("build") != build:
        problems.append(f"build is {doc.get('build')!r}, expected {build}")
    return problems


# ---- the Linux AppImage -------------------------------------------------------------------------------------------------
ELF_MAGIC = b"\x7fELF"
APPIMAGE_TYPE2 = b"AI\x02"  # at offset 8: the AppImage type 2 runtime's magic


def check_appimage(appimage: Path, *, version: str, build: int, feed_url: str, public_key: str) -> list[str]:
    """Problems that make the AppImage unshippable (empty when it is fine).

    build-appimage.sh packs it on the Linux builder and checks inside the image (both native libraries present, no
    weights, no unresolved libraries) before it writes the record; the record is tied to these bytes by SHA-256 and
    size. The update key the app inside will trust must be the pinned one, or no installed copy could update."""
    problems = []
    name = appimage.name
    if "NOT-SHIPPABLE" in name:
        return [f"{name} is a NOT-SHIPPABLE build (dirty tree, another version, build, feed or update key)"]
    if not appimage.is_file():
        return [f"{appimage} not found; build it with native/build/linux/build-appimage.sh"]
    with open(appimage, "rb") as f:
        head = f.read(20)
    if head[:4] != ELF_MAGIC or head[8:11] != APPIMAGE_TYPE2:
        problems.append(f"{name} is not a type 2 AppImage (no ELF header with the AI\\x02 magic)")
    elif head[18:20] != b"\x3e\x00":
        problems.append(f"{name} is not an x86_64 executable")
    record_path = appimage.with_name(name + ".build.json")
    if not record_path.is_file():
        return problems + [f"{record_path.name} not found: build-appimage.sh writes it beside every AppImage it packs"]
    try:
        rec = json.loads(record_path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as ex:
        return problems + [f"{record_path.name} is not readable JSON ({ex})"]
    want = {"appImage": name, "version": version, "build": build, "feed": feed_url, "publicKey": public_key}
    for key, value in want.items():
        if rec.get(key) != value:
            problems.append(f"the record's {key} is {rec.get(key)!r}, expected {value!r}")
    if rec.get("notShippable"):
        problems.append(f"the record marks it NOT-SHIPPABLE: {'; '.join(rec['notShippable'])}")
    size = appimage.stat().st_size
    if rec.get("size") != size:
        problems.append(f"the record's size is {rec.get('size')!r}, the file is {size} bytes (rebuilt or truncated?)")
    if rec.get("sha256") != sha256_of(appimage):
        problems.append("the record's SHA-256 is not the file's: these are not the bytes build-appimage.sh checked")
    return problems


def check_linux_feed(doc: dict, appimage: Path, *, base_url: str, version: str, build: int, public_key: str) -> list[str]:
    """Problems with latest-linux-x64.json against the AppImage it must name (the app's own checks, plus the public URL)."""
    problems = list(_appimage_support().check_feed(doc, appimage, public_key, base_url + appimage.name, version, build))
    stray = sorted(k for k in doc if k.startswith("_"))
    if stray:
        problems.append(f"has template keys {', '.join(stray)}: write the feed with make-feed.sh")
    return problems


# ---- the page's languages -----------------------------------------------------------------------------------------------
_T_MARKER = re.compile(r"\{\{t:([A-Za-z0-9_.]+)((?:\|[A-Za-z0-9_-]+=[^|}]*)*)\}\}")
_I18N_MARKER = re.compile(r"\{\{i18n:([a-z]+)\}\}")
_RELEASE_PLACEHOLDER = re.compile(r"\{\{[A-Z0-9_]+\}\}")
_VALUE_PLACEHOLDER = re.compile(r"\{([a-z_][a-z0-9_]*)\}")
_TAG = re.compile(r"</?([a-zA-Z][a-zA-Z0-9]*)")


LIVE_SCREENSHOT = "screenshot-live.png"
# The short silent loop behind the page's Live tab (the still is its poster), shown by every language's page.
PAGE_CLIPS = ("demo-live.mp4",)
# The working copy of the window behind the File tab, written by scripts/build-web-demo.mjs. The names never change, so the
# page asks for them with ?v=<the start of their SHA-256>: a changed file has a new address, and no cache can serve the old.
PAGE_DEMO = {"js": "demo-window.js", "css": "demo-window.css"}


# The user guide: one page (English) and its screenshots in a folder of its own, deploy/guide/, published as it is at
# <folder>/guide/. The app's Help menu and every language's page link it.
GUIDE_DIR = "guide"
_IMG_SRC = re.compile(r'<img\b[^>]*?\bsrc="([^"]+)"')


def _guide_pictures(text: str) -> list[str]:
    """The pictures a guide page shows from its own folder, in page order (../icon.png belongs to the download page)."""
    seen: list[str] = []
    for src in _IMG_SRC.findall(text):
        if "/" not in src and src not in seen:
            seen.append(src)
    return seen


def guide_files(deploy: Path) -> list[str]:
    """The guide as staged, paths from the folder root: guide/index.html, then every picture it shows."""
    text = (deploy / GUIDE_DIR / "index.html").read_text(encoding="utf-8")
    return [f"{GUIDE_DIR}/index.html"] + [f"{GUIDE_DIR}/{name}" for name in _guide_pictures(text)]


def check_guide(upload: Path) -> list[str]:
    """Problems with the staged guide: its page is there and links back to the download page, every picture it shows
    is a real PNG beside it, and the folder holds nothing else."""
    folder = upload / GUIDE_DIR
    page = folder / "index.html"
    if not page.is_file():
        return [f"missing: {GUIDE_DIR}/index.html (the user guide)"]
    text = page.read_text(encoding="utf-8")
    problems = []
    if "{{" in text:
        problems.append(f"{GUIDE_DIR}/index.html has an unreplaced placeholder")
    if 'href="../"' not in text:
        problems.append(f"{GUIDE_DIR}/index.html does not link back to the download page")
    shown = set(_guide_pictures(text))
    inside = {n for n in os.listdir(folder) if n not in (".DS_Store", "index.html")}
    for name in sorted(shown - inside):
        problems.append(f"{GUIDE_DIR}/index.html shows {name}, which is not staged")
    for name in sorted(inside - shown):
        problems.append(f"{GUIDE_DIR}/{name} is not shown by the guide")
    for name in sorted(shown & inside):
        data = (folder / name).read_bytes()
        if len(data) < 1000 or data[:8] != b"\x89PNG\r\n\x1a\n":
            problems.append(f"{GUIDE_DIR}/{name} is not a real PNG")
    return problems


class Language:
    def __init__(self, code: str, name: str, path: str):
        self.code, self.name, self.path = code, name, path

    def __repr__(self):
        return f"Language({self.code!r})"

    @property
    def screenshot(self) -> str:
        """The page's screenshot of the app in this language: screenshot.png for the default, screenshot-<path>.png
        (beside it at the folder root) for every other language."""
        return f"screenshot-{self.path}.png" if self.path else "screenshot.png"


def page_images(languages: list[Language]) -> list[str]:
    """The images the pages of these languages show, all at the folder root: the icon, the screenshot of listening live
    (one, shown by every language's page) and one screenshot of a song file each."""
    return ["icon.png", LIVE_SCREENSHOT] + [lang.screenshot for lang in languages]


def page_files(languages: list[Language]) -> list[str]:
    """Everything besides the pages that they show, all at the folder root: the images, then the clips, then
    the demo."""
    return page_images(languages) + list(PAGE_CLIPS) + list(PAGE_DEMO.values())


def demo_version(path: Path) -> str:
    return sha256_of(path)[:12]


def parse_languages(text: str | None) -> list[str] | None:
    """--languages: "en,fr" as a list, or None (every language) for an empty value."""
    if not text:
        return None
    return [c.strip() for c in text.split(",") if c.strip()]


def load_languages(i18n: Path, only: list[str] | None = None) -> tuple[Language, list[Language]]:
    """The default language and every language (the default first), from languages.json; with ``only``, just those."""
    doc = json.loads((i18n / "languages.json").read_text(encoding="utf-8"))
    default = doc["default"]
    langs = []
    for entry in doc["languages"]:
        code = entry["code"]
        path = "" if code == default else entry.get("path", code.lower())
        if code != default and not re.fullmatch(r"[a-z0-9-]+", path):
            raise ValueError(f"languages.json: {code}'s path {path!r} is not a plain folder name")
        langs.append(Language(code, entry["name"], path))
    langs.sort(key=lambda lang: lang.code != default)
    if not langs or langs[0].code != default:
        raise ValueError(f"languages.json: the default {default!r} is not in the list")
    if len({lang.code for lang in langs}) != len(langs) or len({lang.path for lang in langs}) != len(langs):
        raise ValueError("languages.json: a language or a path is listed twice")
    if only is not None:
        unknown = sorted(set(only) - {lang.code for lang in langs})
        if unknown:
            raise ValueError(f"--languages: {', '.join(unknown)} not in languages.json")
        if default not in only:
            raise ValueError(f"--languages must include the default language {default!r} (the page at the folder root)")
        langs = [lang for lang in langs if lang.code in only]
    return langs[0], langs


def _flatten(tree: dict, prefix: str, out: dict[str, str], where: str) -> None:
    for k, v in tree.items():
        if k.startswith("@"):
            continue  # a translator note on the key beside it; never rendered
        key = f"{prefix}{k}"
        if isinstance(v, dict):
            _flatten(v, key + ".", out, where)
        elif isinstance(v, str):
            out[key] = v
        else:
            raise ValueError(f"{where}: {key} is not a string")


def _orphan_notes(tree: dict, prefix: str) -> list[str]:
    """"@key" notes with no "key" beside them."""
    out = []
    for k, v in tree.items():
        if k.startswith("@"):
            if k[1:] not in tree:
                out.append(prefix + k)
        elif isinstance(v, dict):
            out += _orphan_notes(v, f"{prefix}{k}.")
    return out


def load_catalog(i18n: Path, code: str) -> dict[str, str]:
    """<code>.json as flat dotted keys."""
    path = i18n / f"{code}.json"
    if not path.is_file():
        raise ValueError(f"{path.name} not found: every language in languages.json needs one")
    out: dict[str, str] = {}
    _flatten(json.loads(path.read_text(encoding="utf-8")), "", out, path.name)
    return out


def template_keys(template: str) -> set[str]:
    return {m.group(1) for m in _T_MARKER.finditer(template)}


def _page_href(from_lang: Language, to_lang: Language) -> str:
    return ("../" if from_lang.path else "") + (to_lang.path + "/" if to_lang.path else "")


def render_language(template: str, catalog: dict[str, str], *, lang: Language, languages: list[Language],
                    base_url: str | None = None) -> str:
    """The template in one language: copy from the catalog, the language's markers filled in. Release placeholders are
    left for stamp_page. Raises ValueError on a key the catalog does not have or a marker left over."""
    def text(m: re.Match) -> str:
        key, opts = m.group(1), m.group(2)
        if key not in catalog:
            raise ValueError(f"index.html uses {key}, which {lang.code}.json does not have")
        value = catalog[key]
        renames: dict[str, str] = {}
        for opt in filter(None, opts.split("|")):
            name, arg = opt.split("=", 1)
            if re.fullmatch(r"[a-z_][a-z0-9_]*", name) and re.fullmatch(r"[A-Z0-9_]+", arg):
                renames[name] = arg
            else:
                raise ValueError(f"index.html: unknown option {name!r} on {key}")
        # {name} in a value is the release placeholder {{NAME}} (or the one an option names), which stamp_page fills.
        value = _VALUE_PLACEHOLDER.sub(lambda p: "{{%s}}" % renames.get(p.group(1), p.group(1).upper()), value)
        if "\n" in value:
            raise ValueError(f"{lang.code}.json: {key} has a line break, but the page has no room for one there")
        if m.string[max(0, m.start() - 2):m.start()] == '="':
            value = value.replace("&", "&amp;").replace('"', "&quot;").replace("<", "&lt;").replace(">", "&gt;")
        return value

    html = _T_MARKER.sub(text, template)
    root = "../" if lang.path else ""
    alternates = switcher = ""
    if len(languages) > 1:
        if not base_url:
            raise ValueError("the page has more than one language: --base-url is needed for its hreflang links")
        base = base_url.rstrip("/") + "/"
        alternates = "".join(f'<link rel="alternate" hreflang="{o.code}" href="{base}{o.path + "/" if o.path else ""}">\n'
                             for o in languages)
        alternates += f'<link rel="alternate" hreflang="x-default" href="{base}">\n'
        items = []
        for o in languages:
            if o.code == lang.code:
                items.append(f'<strong lang="{o.code}" aria-current="page">{o.name}</strong>')
            else:
                items.append(f'<a href="{_page_href(lang, o)}" hreflang="{o.code}" lang="{o.code}">{o.name}</a>')
        label = catalog.get("languages.label", "Language").replace('"', "&quot;")
        switcher = f'  <nav class="langs" aria-label="{label}">{"".join(items)}</nav>\n'
    values = {"lang": lang.code, "root": root, "alternates": alternates, "switcher": switcher,
              "screenshot": lang.screenshot}

    def marker(m: re.Match) -> str:
        if m.group(1) not in values:
            raise ValueError(f"index.html: unknown marker {{{{i18n:{m.group(1)}}}}}")
        return values[m.group(1)]

    html = _I18N_MARKER.sub(marker, html)
    left = sorted(set(re.findall(r"\{\{(?:t|i18n):[^}]*\}\}", html)))
    if left:
        raise ValueError(f"unrendered marker(s) left in index.html: {', '.join(left)}")
    return html


def check_catalogs(i18n: Path, template: str, only: list[str] | None = None) -> list[str]:
    """Problems with the page's catalogs (empty when they are right). en.json (the default's catalog) must have exactly
    the template's keys; every other language exactly English's keys, with the same {name} placeholders, tags and line
    breaks in each value; every "@key" note sits beside a key. With ``only``, a language outside it is not rendered and
    not checked: English may have gained or changed keys since its translation (drift, which /iadev:localize finds and
    translates later)."""
    problems = []
    try:
        default, languages = load_languages(i18n)
        rendered = {lang.code for lang in load_languages(i18n, only)[1]}
        english = load_catalog(i18n, default.code)
    except (OSError, ValueError, KeyError) as ex:
        return [f"languages.json or the default catalog cannot be read ({ex})"]
    used = template_keys(template)
    if used - set(english):
        problems.append(f"{default.code}.json lacks key(s) the page uses: {', '.join(sorted(used - set(english)))}")
    unused = set(english) - used - {"languages.label"}
    if unused:
        problems.append(f"{default.code}.json has key(s) the page never uses: {', '.join(sorted(unused))}")
    orphans = _orphan_notes(json.loads((i18n / f"{default.code}.json").read_text(encoding="utf-8")), "")
    if orphans:
        problems.append(f"{default.code}.json has note(s) beside no key: {', '.join(orphans)}")
    stray = sorted(k for k, v in english.items() if _RELEASE_PLACEHOLDER.search(v))
    if stray:
        problems.append(f"{default.code}.json uses {{{{NAME}}}} in {', '.join(stray)}: write {{name}} in copy")

    def shape(value: str) -> tuple:
        return (sorted(_VALUE_PLACEHOLDER.findall(value)), sorted(t.lower() for t in _TAG.findall(value)),
                value.count("\n"))

    for lang in languages[1:]:
        if lang.code not in rendered:
            continue  # not shipped this time: its drift is for /iadev:localize, not a reason to stop a release
        try:
            cat = load_catalog(i18n, lang.code)
        except (OSError, ValueError) as ex:
            problems.append(str(ex))
            continue
        if set(english) - set(cat):
            problems.append(f"{lang.code}.json lacks: {', '.join(sorted(set(english) - set(cat)))}")
        if set(cat) - set(english):
            problems.append(f"{lang.code}.json has keys English does not: {', '.join(sorted(set(cat) - set(english)))}")
        for key in sorted(set(cat) & set(english)):
            if shape(cat[key]) != shape(english[key]):
                problems.append(f"{lang.code}.json {key}: placeholders, tags or line breaks differ from English")
    return problems


def render_site(template: str, i18n: Path, base_url: str | None = None, only: list[str] | None = None) -> dict[str, str]:
    """Every language's page (or those in ``only``), unstamped, by its path in the upload folder ('index.html',
    'fr/index.html')."""
    problems = check_catalogs(i18n, template, only)
    if problems:
        raise ValueError("; ".join(problems))
    _, languages = load_languages(i18n, only)
    pages = {}
    for lang in languages:
        html = render_language(template, load_catalog(i18n, lang.code), lang=lang, languages=languages,
                               base_url=base_url)
        pages[f"{lang.path}/index.html" if lang.path else "index.html"] = html
    return pages


# ---- the page -----------------------------------------------------------------------------------------------------------
def placeholder_key(download_id: str) -> str:
    return download_id.upper().replace("-", "_")


def stamp_page(template: str, *, upload: Path, version: str, build: str, min_macos: str, downloads: dict[str, str]) -> str:
    subs = {"{{VERSION}}": version, "{{VERSION_SHORT}}": ".".join(version.split(".")[:2]), "{{BUILD}}": build,
            "{{MIN_MACOS}}": min_macos}
    for kind, name in PAGE_DEMO.items():
        subs["{{DEMO_%s_V}}" % kind.upper()] = demo_version(upload / name)
    for download_id, name in downloads.items():
        key = placeholder_key(download_id)
        path = upload / name
        size = path.stat().st_size
        subs.update({
            "{{%s_FILE}}" % key: name,
            "{{%s_BYTES}}" % key: str(size),
            "{{%s_SIZE}}" % key: "%.0f MB" % (size / 1e6),
            "{{%s_SHA}}" % key: sha256_of(path),
        })
    html = template
    for k, v in subs.items():
        html = html.replace(k, v)
    left = sorted(set(re.findall(r"\{\{[^}]*\}\}", html)))
    if left:
        raise ValueError(f"unreplaced placeholder(s) left in index.html: {', '.join(left)}")
    return html


def stamp_site(template: str, *, i18n: Path, base_url: str | None, upload: Path, version: str, build: str,
               min_macos: str, downloads: dict[str, str], only: list[str] | None = None) -> dict[str, str]:
    """Every language's page (or those in ``only``), rendered and stamped, by its path in the upload folder."""
    return {path: stamp_page(html, upload=upload, version=version, build=build, min_macos=min_macos, downloads=downloads)
            for path, html in render_site(template, i18n, base_url, only).items()}


class _Page(HTMLParser):
    def __init__(self):
        super().__init__()
        self.links: dict[str, tuple[str | None, str | None]] = {}
        self.shas: dict[str, str] = {}
        self.lang: str | None = None
        self.alternates: dict[str, str] = {}
        self.switcher: dict[str, str] = {}
        self._sha: str | None = None
        self._nav = False

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        i = a.get("id") or ""
        if tag == "html":
            self.lang = a.get("lang")
        if tag == "link" and a.get("rel") == "alternate" and a.get("hreflang"):
            self.alternates[a["hreflang"]] = a.get("href") or ""
        if tag == "nav" and "langs" in (a.get("class") or "").split():
            self._nav = True
        if self._nav and tag == "a" and a.get("hreflang"):
            self.switcher[a["hreflang"]] = a.get("href") or ""
        if tag == "a" and i.startswith("download-"):
            self.links[i[len("download-"):]] = (a.get("href"), a.get("data-bytes"))
        if tag == "code" and i.startswith("sha256-"):
            self._sha = i[len("sha256-"):]

    def handle_endtag(self, tag):
        if tag == "nav":
            self._nav = False

    def handle_data(self, d):
        if self._sha:
            self.shas[self._sha] = d.strip()
            self._sha = None


def _check_page(upload: Path, rel: str, *, lang: Language, languages: list[Language], version: str,
                downloads: dict[str, str], text: str | None = None) -> list[str]:
    """Problems with one language's page (rel is its path in the folder): the staged copy, or ``text`` (a served copy)
    checked against the staged downloads."""
    problems = []
    if text is None:
        text = (upload / rel).read_text(encoding="utf-8")
    root = "../" if lang.path else ""
    page = _Page()
    page.feed(text)
    for download_id, name in downloads.items():
        path = upload / name
        size = path.stat().st_size
        href, nbytes = page.links.get(download_id, (None, None))
        if href != root + name:
            problems.append(f"{rel} link download-{download_id} is {href!r}, expected {root + name!r}")
        if nbytes != str(size):
            problems.append(f"{rel} says {nbytes} bytes for {name}, the file is {size}")
        if page.shas.get(download_id) != sha256_of(path):
            problems.append(f"{rel} SHA-256 sha256-{download_id} is not {name}'s")
    if set(page.links) - set(downloads):
        problems.append(f"{rel} links downloads that are not staged: {', '.join(sorted(set(page.links) - set(downloads)))}")
    if text.count(version) < 2:
        problems.append(f"{rel} does not show the version {version}")
    if "{{" in text:
        problems.append(f"{rel} has an unreplaced placeholder")
    for img in ("icon.png", LIVE_SCREENSHOT, lang.screenshot, *PAGE_CLIPS):
        if f'src="{root}{img}"' not in text:
            problems.append(f"{rel} does not show {img}")
    for kind, name in PAGE_DEMO.items():
        if f'data-{kind}="{root}{name}?v={demo_version(upload / name)}"' not in text:
            problems.append(f"{rel} does not load {name} by its version (?v= and the start of its SHA-256)")
    if f'href="{root}{GUIDE_DIR}/"' not in text:
        problems.append(f"{rel} does not link the guide ({root}{GUIDE_DIR}/)")
    if page.lang != lang.code:
        problems.append(f"{rel} says <html lang={page.lang!r}>, expected {lang.code!r}")
    if len(languages) > 1:
        want = {o.code for o in languages} | {"x-default"}
        if set(page.alternates) != want:
            problems.append(f"{rel} hreflang links are for {sorted(page.alternates)}, expected {sorted(want)}")
        others = {o.code: _page_href(lang, o) for o in languages if o.code != lang.code}
        if page.switcher != others:
            problems.append(f"{rel} language links are {page.switcher}, expected {others}")
    return problems


def check_staged(upload: Path, *, version: str, downloads: dict[str, str], feeds: list[str],
                 i18n: Path = I18N_DIR, only: list[str] | None = None) -> list[str]:
    """Problems with the staged folder (empty when it is right). Reports, never raises."""
    problems = []
    try:
        _, languages = load_languages(i18n, only)
    except (OSError, ValueError, KeyError) as ex:
        return [f"{i18n / 'languages.json'} cannot be read ({ex})"]
    folders = {lang.path for lang in languages if lang.path}
    names = {n for n in os.listdir(upload) if n != ".DS_Store"}
    for n in sorted(names):
        if (upload / n).is_dir():
            if n == GUIDE_DIR:
                continue  # checked below (check_guide)
            if n not in folders:
                problems.append(f"subfolder {n}: only {GUIDE_DIR}/ and the page's language folders ({', '.join(sorted(folders)) or 'none'}) may be staged")
                continue
            inside = {m for m in os.listdir(upload / n) if m != ".DS_Store"}
            if inside != {"index.html"}:
                problems.append(f"{n}/ must hold only index.html, holds {', '.join(sorted(inside)) or 'nothing'}")
    images = page_images(languages)
    expected = set(downloads.values()) | set(feeds) | {"index.html", "web.config"} | set(page_files(languages)) | folders | {GUIDE_DIR}
    if names - expected:
        problems.append(f"unexpected file(s): {', '.join(sorted(names - expected))}")
    if expected - names:
        return problems + [f"missing: {', '.join(sorted(expected - names))}"]
    if problems:
        return problems
    if any("NOT-SHIPPABLE" in n for n in downloads.values()):
        problems.append("a NOT-SHIPPABLE build is staged")

    for lang in languages:
        rel = f"{lang.path}/index.html" if lang.path else "index.html"
        problems += _check_page(upload, rel, lang=lang, languages=languages, version=version, downloads=downloads)
    problems += check_guide(upload)
    for img in images:
        data = (upload / img).read_bytes()
        if len(data) < 1000 or data[:8] != b"\x89PNG\r\n\x1a\n":
            problems.append(f"{img} is not a real PNG")
    for clip in PAGE_CLIPS:
        data = (upload / clip).read_bytes()
        if len(data) < 1000 or data[4:8] != b"ftyp":
            problems.append(f"{clip} is not a real MP4")
    for name in PAGE_DEMO.values():
        if not (upload / name).read_bytes().startswith(b"/* Stem Splitter "):
            problems.append(f"{name} is not what scripts/build-web-demo.mjs writes")

    raw = (upload / "web.config").read_text(encoding="utf-8")
    if "<!--" in raw:
        problems.append("web.config must not contain comments (iadev-2025 500s the folder)")
    if "mimeMap" in raw:
        problems.append("web.config must not contain mimeMap (.dmg, .msi, .AppImage and .json are mapped at the server level)")
    try:
        ET.fromstring(raw)
    except ET.ParseError as ex:
        problems.append(f"web.config is not well-formed XML ({ex})")
    return problems


def check_served_page(page: Path, upload: Path, *, path: str, version: str, downloads: dict[str, str],
                      i18n: Path = I18N_DIR) -> list[str]:
    """Problems with a page as the site serves it at /<path>/ ("" for the root): the language at that path, its
    <html lang>, the hreflang set and the switcher for every language staged in ``upload``, and each download's link,
    size and SHA-256 equal to the staged file's. Reports, never raises."""
    try:
        _, everyone = load_languages(i18n)
        staged = [lang.code for lang in everyone if not lang.path or (upload / lang.path / "index.html").is_file()]
        _, languages = load_languages(i18n, staged)
        text = page.read_text(encoding="utf-8")
    except (OSError, ValueError, KeyError) as ex:
        return [f"cannot check the page ({ex})"]
    lang = next((lang for lang in languages if lang.path == path), None)
    if lang is None:
        return [f"no staged language is rendered at /{path + '/' if path else ''}"]
    rel = f"{path}/index.html" if path else "index.html"
    return _check_page(upload, rel, lang=lang, languages=languages, version=version, downloads=downloads, text=text)


# ---- command line -------------------------------------------------------------------------------------------------------
def _downloads(pairs: list[str]) -> dict[str, str]:
    out = {}
    for p in pairs:
        if "=" not in p:
            raise SystemExit(f"--download wants ID=FILE, got {p!r}")
        k, v = p.split("=", 1)
        out[k] = v
    return out


def _report(what: str, problems: list[str]) -> int:
    for p in problems:
        print(f"ERROR: {what}: {p}", file=sys.stderr)
    return 1 if problems else 0


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    a = sub.add_parser("check-msi")
    a.add_argument("msi", type=Path)
    a.add_argument("--version", required=True)
    a.add_argument("--build", type=int, required=True)
    a.add_argument("--publisher", required=True)
    a.add_argument("--feed-url", required=True)
    for name in ("win-feed", "check-win-feed"):
        a = sub.add_parser(name)
        a.add_argument("feed", type=Path)
        a.add_argument("--msi", type=Path, required=True)
        a.add_argument("--base-url", required=True)
        a.add_argument("--version", required=True)
        a.add_argument("--build", type=int, required=True)
        if name == "win-feed":
            a.add_argument("--minimum-os")
    a = sub.add_parser("check-appimage")
    a.add_argument("appimage", type=Path)
    a.add_argument("--version", required=True)
    a.add_argument("--build", type=int, required=True)
    a.add_argument("--feed-url", required=True)
    a.add_argument("--public-key", required=True)
    a = sub.add_parser("check-linux-feed")
    a.add_argument("feed", type=Path)
    a.add_argument("--appimage", type=Path, required=True)
    a.add_argument("--base-url", required=True)
    a.add_argument("--version", required=True)
    a.add_argument("--build", type=int, required=True)
    a.add_argument("--public-key", required=True)
    a = sub.add_parser("stamp-page")
    a.add_argument("template", type=Path)
    a.add_argument("out", type=Path)
    a.add_argument("--upload", type=Path, required=True)
    a.add_argument("--version", required=True)
    a.add_argument("--build", required=True)
    a.add_argument("--min-macos", required=True)
    a.add_argument("--download", action="append", default=[])
    a.add_argument("--i18n", type=Path, default=I18N_DIR)
    a.add_argument("--base-url")
    a.add_argument("--languages")
    a = sub.add_parser("check-i18n")
    a.add_argument("--i18n", type=Path, default=I18N_DIR)
    a.add_argument("--template", type=Path, default=REPO_ROOT / "deploy" / "index.html")
    a.add_argument("--languages")
    a = sub.add_parser("check-staged")
    a.add_argument("upload", type=Path)
    a.add_argument("--version", required=True)
    a.add_argument("--download", action="append", default=[])
    a.add_argument("--feed", action="append", default=[])
    a.add_argument("--i18n", type=Path, default=I18N_DIR)
    a.add_argument("--languages")
    a = sub.add_parser("images")
    a.add_argument("--i18n", type=Path, default=I18N_DIR)
    a.add_argument("--languages")
    a = sub.add_parser("guide")
    a.add_argument("--deploy", type=Path, default=REPO_ROOT / "deploy")
    a = sub.add_parser("check-page")
    a.add_argument("page", type=Path)
    a.add_argument("--upload", type=Path, required=True)
    a.add_argument("--path", default="")
    a.add_argument("--version", required=True)
    a.add_argument("--download", action="append", default=[])
    a.add_argument("--i18n", type=Path, default=I18N_DIR)
    args = ap.parse_args(argv)

    if args.cmd == "check-msi":
        return _report(args.msi.name, check_msi(args.msi, version=args.version, build=args.build,
                                                publisher=args.publisher, feed_url=args.feed_url))
    if args.cmd == "win-feed":
        doc = win_feed(args.msi, base_url=args.base_url, version=args.version, build=args.build,
                       minimum_os=args.minimum_os)
        args.feed.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
        return 0
    if args.cmd == "check-win-feed":
        try:
            doc = json.loads(args.feed.read_text(encoding="utf-8"))
        except (OSError, ValueError) as ex:
            return _report(args.feed.name, [f"not readable JSON ({ex})"])
        if not isinstance(doc, dict):
            return _report(args.feed.name, ["not a JSON object"])
        return _report(args.feed.name, check_win_feed(doc, args.msi, base_url=args.base_url, version=args.version,
                                                      build=args.build))
    if args.cmd == "check-appimage":
        return _report(args.appimage.name, check_appimage(args.appimage, version=args.version, build=args.build,
                                                          feed_url=args.feed_url, public_key=args.public_key))
    if args.cmd == "check-linux-feed":
        try:
            doc = json.loads(args.feed.read_text(encoding="utf-8"))
        except (OSError, ValueError) as ex:
            return _report(args.feed.name, [f"not readable JSON ({ex})"])
        if not isinstance(doc, dict):
            return _report(args.feed.name, ["not a JSON object"])
        return _report(args.feed.name, check_linux_feed(doc, args.appimage, base_url=args.base_url, version=args.version,
                                                        build=args.build, public_key=args.public_key))
    if args.cmd == "stamp-page":
        try:
            pages = stamp_site(args.template.read_text(encoding="utf-8"), i18n=args.i18n, base_url=args.base_url,
                               upload=args.upload, version=args.version, build=args.build, min_macos=args.min_macos,
                               downloads=_downloads(args.download), only=parse_languages(args.languages))
        except ValueError as ex:
            return _report("index.html", [str(ex)])
        for rel, html in pages.items():
            out = args.out if rel == "index.html" else args.out.parent / rel
            out.parent.mkdir(parents=True, exist_ok=True)
            out.write_text(html, encoding="utf-8")
        return 0
    if args.cmd == "check-i18n":
        try:
            only = parse_languages(args.languages)
            load_languages(args.i18n, only)
        except (OSError, ValueError, KeyError) as ex:
            return _report(str(args.i18n), [str(ex)])
        return _report(str(args.i18n), check_catalogs(args.i18n, args.template.read_text(encoding="utf-8"), only))
    if args.cmd == "check-staged":
        return _report(str(args.upload), check_staged(args.upload, version=args.version,
                                                      downloads=_downloads(args.download), feeds=args.feed,
                                                      i18n=args.i18n, only=parse_languages(args.languages)))
    if args.cmd == "images":
        try:
            _, languages = load_languages(args.i18n, parse_languages(args.languages))
        except (OSError, ValueError, KeyError) as ex:
            return _report(str(args.i18n), [str(ex)])
        print("\n".join(page_files(languages)))
        return 0
    if args.cmd == "guide":
        try:
            print("\n".join(guide_files(args.deploy)))
        except OSError as ex:
            return _report(str(args.deploy / GUIDE_DIR), [f"the guide cannot be read ({ex})"])
        return 0
    if args.cmd == "check-page":
        return _report(f"/{args.path + '/' if args.path else ''}", check_served_page(
            args.page, args.upload, path=args.path, version=args.version, downloads=_downloads(args.download),
            i18n=args.i18n))
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
