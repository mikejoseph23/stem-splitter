#!/usr/bin/env python3
"""Helpers for the Linux AppImage and its update feed (L2). Standard library only; run with ``python3 -I``.

Subcommands:
  extract-deb DEB OUT_DIR                 unpack a .deb's files (data.tar.xz) into OUT_DIR, no dpkg needed
  channel    OUT --feed URL --version V --build N (--public-key KEY | --unsigned)
                                          update.json beside the program (UpdateChannel in Core): the publisher is the
                                          base64 Ed25519 public key the feed's signature must verify under
  feed       OUT --appimage F --url URL --version V --build N --signature SIG [--notes URL]
                                          latest-linux-x64.json (UpdateFeedItem in Core), hash and size from the file
  check-feed FEED --appimage F --public-key KEY [--url URL] [--version V] [--build N]
                                          the feed names this file: size, SHA-256, edSignature under KEY, https URLs
  sign       --key-file F FILE            the base64 Ed25519 signature of FILE with a THROWAWAY key (tests, dry runs)

The signature is Sparkle's: Ed25519 over the file's bytes (``sign_update -p`` makes the real one with the
``stem-splitter`` key in the login keychain). The check here is appcast.py's, the same code that checks every Mac
appcast, and the app's own check is Ed25519Trust in Platform/Linux/Updates. Never pass the owner's real private key
to ``sign``: the real key stays in the keychain and is used only through ``sign_update --account stem-splitter``.
"""

from __future__ import annotations

import argparse
import base64
import hashlib
import importlib.util
import io
import json
import lzma
import os
import sys
import tarfile
from datetime import datetime, timezone
from pathlib import Path

_here = Path(__file__).resolve().parent
_spec = importlib.util.spec_from_file_location("appcast", _here.parent / "appcast.py")
appcast = importlib.util.module_from_spec(_spec)
sys.modules.setdefault("appcast", appcast)
_spec.loader.exec_module(appcast)


def _https(url: str, what: str) -> str:
    """https, or http to 127.0.0.1 / localhost for a local test feed (as UpdateFeedItem.IsAllowedUrl)."""
    lower = url.lower()
    if lower.startswith("https://"):
        return url
    if lower.startswith(("http://127.0.0.1:", "http://127.0.0.1/", "http://localhost:", "http://localhost/", "http://[::1]")):
        return url
    raise SystemExit(f"{what} must be https (or http to 127.0.0.1 for a test feed): {url}")


def sha256_of(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def _key(text: str, what: str) -> str:
    text = text.strip()
    try:
        raw = base64.b64decode(text, validate=True)
    except ValueError:
        raw = b""
    if len(raw) != 32:
        raise SystemExit(f"{what} is not a base64 Ed25519 public key: {text!r}")
    return text


def extract_deb(deb: Path, out: Path) -> list[str]:
    """Unpacks a .deb's data archive (an ar archive holding data.tar.xz) into ``out``; returns the member names."""
    data = deb.read_bytes()
    if not data.startswith(b"!<arch>\n"):
        raise SystemExit(f"{deb} is not a .deb (ar) archive")
    pos, payload = 8, None
    while pos + 60 <= len(data):
        header = data[pos:pos + 60]
        name = header[:16].decode("ascii").strip().rstrip("/")
        size = int(header[48:58].decode("ascii").strip())
        body = data[pos + 60:pos + 60 + size]
        if name.startswith("data.tar"):
            if name != "data.tar.xz":
                raise SystemExit(f"{deb}: {name} is not supported (only data.tar.xz)")
            payload = lzma.decompress(body)
        pos += 60 + size + (size % 2)
    if payload is None:
        raise SystemExit(f"{deb} has no data.tar.xz")
    out.mkdir(parents=True, exist_ok=True)
    names = []
    root = out.resolve()
    with tarfile.open(fileobj=io.BytesIO(payload)) as tar:
        for m in tar.getmembers():
            target = (out / m.name).resolve()
            if target != root and root not in target.parents:
                raise SystemExit(f"{deb}: {m.name} would land outside {out}")
            if m.isdev() or (m.islnk()):
                continue
            if m.issym() and (os.path.isabs(m.linkname) or ".." in Path(m.linkname).parts):
                continue  # only the library's own same-folder links are wanted
            tar.extract(m, out, **({"filter": "data"} if hasattr(tarfile, "data_filter") else {}))
            names.append(m.name)
    return names


def channel(feed: str, version: str, build: int, public_key: str | None, unsigned: bool) -> dict:
    """update.json: the feed, this build, and the key the AppImage's signature must verify under."""
    if build <= 0:
        raise SystemExit("--build must be a whole number above zero")
    doc = {"format": 1, "feed": _https(feed, "--feed"), "version": version, "build": build,
           "requireSignature": not unsigned}
    if not unsigned:
        if not public_key:
            raise SystemExit("a signed channel needs --public-key (the pinned Sparkle key, or a throwaway key's)")
        doc["publisher"] = _key(public_key, "--public-key")
    return doc


def feed(appimage: Path, url: str, version: str, build: int, signature: str, notes: str | None,
         published: str | None = None) -> dict:
    """latest-linux-x64.json for ``appimage``: its SHA-256, size and Ed25519 signature."""
    if build <= 0:
        raise SystemExit("--build must be a whole number above zero")
    sig = signature.strip()
    try:
        if len(base64.b64decode(sig, validate=True)) != 64:
            raise ValueError
    except ValueError:
        raise SystemExit("--signature is not a base64 Ed25519 signature (sign_update -p prints one)")
    doc = {
        "format": 1,
        "version": version,
        "build": build,
        "url": _https(url, "--url"),
        "sha256": sha256_of(appimage),
        "size": appimage.stat().st_size,
        "edSignature": sig,
    }
    if notes:
        doc["notes"] = _https(notes, "--notes")
    doc["published"] = published or datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    return doc


def check_feed(doc: dict, appimage: Path, public_key: str, url: str | None = None, version: str | None = None,
               build: int | None = None) -> list[str]:
    """Problems with a feed against the AppImage it should name (empty when it is right)."""
    problems = []
    if doc.get("format") != 1:
        problems.append(f"format is {doc.get('format')!r}, not 1")
    for key in ("url", "notes"):
        value = doc.get(key)
        if value is not None and not str(value).lower().startswith("https://") and not str(value).startswith("http://127.0.0.1"):
            problems.append(f"{key} is not https: {value}")
    if url is not None and doc.get("url") != url:
        problems.append(f"url is {doc.get('url')}, not {url}")
    if version is not None and doc.get("version") != version:
        problems.append(f"version is {doc.get('version')}, not {version}")
    if not isinstance(doc.get("build"), int) or doc["build"] <= 0:
        problems.append("build is not a whole number above zero")
    elif build is not None and doc["build"] != build:
        problems.append(f"build is {doc['build']}, not {build}")
    if doc.get("size") != appimage.stat().st_size:
        problems.append(f"size is {doc.get('size')}, the AppImage has {appimage.stat().st_size} bytes")
    if str(doc.get("sha256", "")).lower() != sha256_of(appimage):
        problems.append("sha256 does not match the AppImage")
    signature = doc.get("edSignature")
    if not signature:
        problems.append("edSignature is missing")
    elif not appcast.verify_file(public_key, str(appimage), signature):
        problems.append("edSignature does not verify under the public key (signed with another key, or another file)")
    return problems


def sign_with_test_key(key_file: Path, file: Path) -> str:
    seed = appcast.read_seed_file(str(key_file))
    return base64.b64encode(appcast.sign(seed, file.read_bytes())).decode()


def _write(path: Path, doc: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    sub = ap.add_subparsers(dest="cmd", required=True)

    a = sub.add_parser("extract-deb")
    a.add_argument("deb", type=Path)
    a.add_argument("out", type=Path)

    a = sub.add_parser("channel")
    a.add_argument("out", type=Path)
    a.add_argument("--feed", required=True)
    a.add_argument("--version", required=True)
    a.add_argument("--build", required=True, type=int)
    g = a.add_mutually_exclusive_group(required=True)
    g.add_argument("--public-key")
    g.add_argument("--unsigned", action="store_true")

    a = sub.add_parser("feed")
    a.add_argument("out", type=Path)
    a.add_argument("--appimage", required=True, type=Path)
    a.add_argument("--url", required=True)
    a.add_argument("--version", required=True)
    a.add_argument("--build", required=True, type=int)
    a.add_argument("--signature", required=True)
    a.add_argument("--notes")

    a = sub.add_parser("check-feed")
    a.add_argument("feed", type=Path)
    a.add_argument("--appimage", required=True, type=Path)
    a.add_argument("--public-key", required=True)
    a.add_argument("--url")
    a.add_argument("--version")
    a.add_argument("--build", type=int)

    a = sub.add_parser("sign")
    a.add_argument("--key-file", required=True, type=Path)
    a.add_argument("file", type=Path)

    args = ap.parse_args(argv)
    if args.cmd == "extract-deb":
        for name in extract_deb(args.deb, args.out):
            print(name)
    elif args.cmd == "channel":
        _write(args.out, channel(args.feed, args.version, args.build, args.public_key, args.unsigned))
    elif args.cmd == "feed":
        _write(args.out, feed(args.appimage, args.url, args.version, args.build, args.signature, args.notes))
    elif args.cmd == "check-feed":
        problems = check_feed(json.loads(args.feed.read_text(encoding="utf-8")), args.appimage, args.public_key,
                              args.url, args.version, args.build)
        for p in problems:
            print(f"ERROR: {args.feed.name}: {p}", file=sys.stderr)
        return 1 if problems else 0
    elif args.cmd == "sign":
        print(sign_with_test_key(args.key_file, args.file))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
