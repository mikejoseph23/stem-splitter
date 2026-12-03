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
  stamp-page      TEMPLATE OUT --upload DIR --version V --build N --min-macos M --download ID=FILE ...
                  deploy/index.html with the version and each download's file name, size and SHA-256 filled in
  check-staged    UPLOAD --version V --download ID=FILE ... [--feed NAME ...]
                  the staged folder holds exactly the downloads, the feeds, the page, its images and web.config, and
                  the page links each download with its true size and SHA-256

A download ID is the page's id suffix: ``download-<ID>`` on the link, ``sha256-<ID>`` on its hash (arm64, x64, win-x64).
In the page template the placeholders are ``{{<KEY>_FILE}}``, ``_BYTES``, ``_SIZE`` and ``_SHA`` with KEY the ID in
capitals and ``-`` as ``_`` (ARM64, X64, WIN_X64).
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

IMAGES = ("screenshot.png", "icon.png")
CFB_MAGIC = bytes.fromhex("d0cf11e0a1b11ae1")  # an MSI is an OLE compound file


def _msi_support():
    path = Path(__file__).resolve().parent / "windows" / "msi_support.py"
    spec = importlib.util.spec_from_file_location("msi_support", path)
    mod = importlib.util.module_from_spec(spec)
    sys.modules.setdefault("msi_support", mod)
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


# ---- the page -----------------------------------------------------------------------------------------------------------
def placeholder_key(download_id: str) -> str:
    return download_id.upper().replace("-", "_")


def stamp_page(template: str, *, upload: Path, version: str, build: str, min_macos: str, downloads: dict[str, str]) -> str:
    subs = {"{{VERSION}}": version, "{{VERSION_SHORT}}": ".".join(version.split(".")[:2]), "{{BUILD}}": build,
            "{{MIN_MACOS}}": min_macos}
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
    left = sorted(set(re.findall(r"\{\{[A-Z0-9_]+\}\}", html)))
    if left:
        raise ValueError(f"unreplaced placeholder(s) left in index.html: {', '.join(left)}")
    return html


class _Page(HTMLParser):
    def __init__(self):
        super().__init__()
        self.links: dict[str, tuple[str | None, str | None]] = {}
        self.shas: dict[str, str] = {}
        self._sha: str | None = None

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        i = a.get("id") or ""
        if tag == "a" and i.startswith("download-"):
            self.links[i[len("download-"):]] = (a.get("href"), a.get("data-bytes"))
        if tag == "code" and i.startswith("sha256-"):
            self._sha = i[len("sha256-"):]

    def handle_data(self, d):
        if self._sha:
            self.shas[self._sha] = d.strip()
            self._sha = None


def check_staged(upload: Path, *, version: str, downloads: dict[str, str], feeds: list[str]) -> list[str]:
    """Problems with the staged folder (empty when it is right). Reports, never raises."""
    problems = []
    names = {n for n in os.listdir(upload) if n != ".DS_Store"}
    for n in sorted(names):
        if (upload / n).is_dir():
            problems.append(f"subfolder {n}: the staged folder is flat")
    expected = set(downloads.values()) | set(feeds) | {"index.html", "web.config"} | set(IMAGES)
    if names - expected:
        problems.append(f"unexpected file(s): {', '.join(sorted(names - expected))}")
    if expected - names:
        return problems + [f"missing: {', '.join(sorted(expected - names))}"]
    if any("NOT-SHIPPABLE" in n for n in downloads.values()):
        problems.append("a NOT-SHIPPABLE build is staged")

    text = (upload / "index.html").read_text(encoding="utf-8")
    page = _Page()
    page.feed(text)
    for download_id, name in downloads.items():
        path = upload / name
        size = path.stat().st_size
        href, nbytes = page.links.get(download_id, (None, None))
        if href != name:
            problems.append(f"page link download-{download_id} is {href!r}, expected {name!r}")
        if nbytes != str(size):
            problems.append(f"page says {nbytes} bytes for {name}, the file is {size}")
        if page.shas.get(download_id) != sha256_of(path):
            problems.append(f"page SHA-256 sha256-{download_id} is not {name}'s")
    if set(page.links) - set(downloads):
        problems.append(f"page links downloads that are not staged: {', '.join(sorted(set(page.links) - set(downloads)))}")
    if text.count(version) < 2:
        problems.append(f"page does not show the version {version}")
    if "{{" in text:
        problems.append("page has an unreplaced placeholder")
    for img in IMAGES:
        if f'src="{img}"' not in text:
            problems.append(f"page does not show {img}")
        data = (upload / img).read_bytes()
        if len(data) < 1000 or data[:8] != b"\x89PNG\r\n\x1a\n":
            problems.append(f"{img} is not a real PNG")

    raw = (upload / "web.config").read_text(encoding="utf-8")
    if "<!--" in raw:
        problems.append("web.config must not contain comments (iadev-2025 500s the folder)")
    if "mimeMap" in raw:
        problems.append("web.config must not contain mimeMap (.dmg, .msi and .json are mapped at the server level)")
    try:
        ET.fromstring(raw)
    except ET.ParseError as ex:
        problems.append(f"web.config is not well-formed XML ({ex})")
    return problems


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
    a = sub.add_parser("stamp-page")
    a.add_argument("template", type=Path)
    a.add_argument("out", type=Path)
    a.add_argument("--upload", type=Path, required=True)
    a.add_argument("--version", required=True)
    a.add_argument("--build", required=True)
    a.add_argument("--min-macos", required=True)
    a.add_argument("--download", action="append", default=[])
    a = sub.add_parser("check-staged")
    a.add_argument("upload", type=Path)
    a.add_argument("--version", required=True)
    a.add_argument("--download", action="append", default=[])
    a.add_argument("--feed", action="append", default=[])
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
    if args.cmd == "stamp-page":
        try:
            html = stamp_page(args.template.read_text(encoding="utf-8"), upload=args.upload, version=args.version,
                              build=args.build, min_macos=args.min_macos, downloads=_downloads(args.download))
        except ValueError as ex:
            return _report("index.html", [str(ex)])
        args.out.write_text(html, encoding="utf-8")
        return 0
    if args.cmd == "check-staged":
        return _report(str(args.upload), check_staged(args.upload, version=args.version,
                                                      downloads=_downloads(args.download), feeds=args.feed))
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
