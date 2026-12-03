#!/usr/bin/env python3
"""Sparkle appcasts for the release scripts: write or append an item, and check an item against its DMG.

Standard library only (the release scripts run it with ``python3 -I``). The EdDSA check is done here, with the public
key the app carries (``SUPublicEDKey``), the same check Sparkle makes before it installs an update, so a feed signed
with any other key fails before it is staged, packed or trusted as published.

    appcast.py write  --feed F --version V --build N --url U --length BYTES --signature SIG [--min-macos 14.2]
                      [--title T] [--link URL] [--notes FILE] [--pub-date RFC822]
    appcast.py check  --feed F --dmg D --url U --public-key KEY [--version V] [--build N] [--signature SIG]
                      [--min-macos 14.2]
    appcast.py public-key --key-file F     # the public key of a THROWAWAY private key file (tests and dry runs only)

``write`` keeps every earlier item (newest first) and refuses a build number that does not rise above all of them, or
an enclosure URL that is already in the feed (file names are never reused). ``check`` looks at the newest item (the
highest ``sparkle:version``): its enclosure URL, its ``length`` against the DMG's size, its ``sparkle:edSignature``
against the DMG's bytes under the public key, plus the version, build and minimum macOS when given, and that the
feed's builds and URLs are unique. Exit status 0 on success; 1 with one line per problem on stderr otherwise.

Never pass the owner's real private key to ``public-key``: the real key stays in the login keychain and is used only
through ``sign_update --account stem-splitter``.
"""

from __future__ import annotations

import argparse
import base64
import email.utils
import hashlib
import os
import sys
import xml.etree.ElementTree as ET
from dataclasses import dataclass

SPARKLE_NS = "http://www.andymatuschak.org/xml-namespaces/sparkle"
DC_NS = "http://purl.org/dc/elements/1.1/"
S = "{%s}" % SPARKLE_NS
ET.register_namespace("sparkle", SPARKLE_NS)
ET.register_namespace("dc", DC_NS)

# ---------------------------------------------------------------------------------------------------------------------
# Ed25519 (RFC 8032, section 6's reference code). Verification is what matters here; signing and key derivation are for
# throwaway keys in tests and dry runs. Not constant time, which is irrelevant for checking public data.
# ---------------------------------------------------------------------------------------------------------------------
_P = 2**255 - 19
_Q = 2**252 + 27742317777372353535851937790883648493
_D = -121665 * pow(121666, _P - 2, _P) % _P
_SQRT_M1 = pow(2, (_P - 1) // 4, _P)


def _add(a, b):
    x1, y1, z1, t1 = a
    x2, y2, z2, t2 = b
    pa, pb = (y1 - x1) * (y2 - x2) % _P, (y1 + x1) * (y2 + x2) % _P
    pc, pd = 2 * t1 * t2 * _D % _P, 2 * z1 * z2 % _P
    e, f, g, h = pb - pa, pd - pc, pd + pc, pb + pa
    return (e * f % _P, g * h % _P, f * g % _P, e * h % _P)


def _mul(s, pt):
    acc = (0, 1, 1, 0)
    while s > 0:
        if s & 1:
            acc = _add(acc, pt)
        pt = _add(pt, pt)
        s >>= 1
    return acc


def _equal(a, b):
    return (a[0] * b[2] - b[0] * a[2]) % _P == 0 and (a[1] * b[2] - b[1] * a[2]) % _P == 0


def _recover_x(y, sign):
    if y >= _P:
        return None
    x2 = (y * y - 1) * pow(_D * y * y + 1, _P - 2, _P)
    if x2 == 0:
        return None if sign else 0
    x = pow(x2, (_P + 3) // 8, _P)
    if (x * x - x2) % _P != 0:
        x = x * _SQRT_M1 % _P
    if (x * x - x2) % _P != 0:
        return None
    if (x & 1) != sign:
        x = _P - x
    return x


_GY = 4 * pow(5, _P - 2, _P) % _P
_GX = _recover_x(_GY, 0)
_G = (_GX, _GY, 1, _GX * _GY % _P)


def _compress(pt):
    zinv = pow(pt[2], _P - 2, _P)
    x, y = pt[0] * zinv % _P, pt[1] * zinv % _P
    return (y | ((x & 1) << 255)).to_bytes(32, "little")


def _decompress(raw):
    if len(raw) != 32:
        return None
    y = int.from_bytes(raw, "little")
    sign = y >> 255
    y &= (1 << 255) - 1
    x = _recover_x(y, sign)
    return None if x is None else (x, y, 1, x * y % _P)


def _expand(seed):
    if len(seed) != 32:
        raise ValueError("an Ed25519 private key (seed) is 32 bytes")
    h = hashlib.sha512(seed).digest()
    a = int.from_bytes(h[:32], "little")
    a &= (1 << 254) - 8
    a |= 1 << 254
    return a, h[32:]


def public_key_of(seed: bytes) -> bytes:
    """The 32-byte public key of a 32-byte seed."""
    a, _ = _expand(seed)
    return _compress(_mul(a, _G))


def sign(seed: bytes, message: bytes) -> bytes:
    """A 64-byte Ed25519 signature (tests and throwaway keys only)."""
    a, prefix = _expand(seed)
    pub = _compress(_mul(a, _G))
    r = int.from_bytes(hashlib.sha512(prefix + message).digest(), "little") % _Q
    rs = _compress(_mul(r, _G))
    h = int.from_bytes(hashlib.sha512(rs + pub + message).digest(), "little") % _Q
    return rs + ((r + h * a) % _Q).to_bytes(32, "little")


def verify_chunks(public: bytes, chunks, signature: bytes) -> bool:
    """Whether ``signature`` is a valid Ed25519 signature of the concatenated ``chunks`` under ``public``."""
    if len(public) != 32 or len(signature) != 64:
        return False
    big_a = _decompress(public)
    rs = signature[:32]
    big_r = _decompress(rs)
    if big_a is None or big_r is None:
        return False
    s = int.from_bytes(signature[32:], "little")
    if s >= _Q:
        return False
    hasher = hashlib.sha512(rs + public)
    for chunk in chunks:
        hasher.update(chunk)
    h = int.from_bytes(hasher.digest(), "little") % _Q
    return _equal(_mul(s, _G), _add(big_r, _mul(h, big_a)))


def verify(public: bytes, message: bytes, signature: bytes) -> bool:
    return verify_chunks(public, [message], signature)


def _file_chunks(path, size=1 << 20):
    with open(path, "rb") as f:
        while True:
            block = f.read(size)
            if not block:
                return
            yield block


def verify_file(public_b64: str, path: str, signature_b64: str) -> bool:
    """Sparkle's check: the base64 ``sparkle:edSignature`` over the file's bytes, under the base64 ``SUPublicEDKey``."""
    try:
        public = base64.b64decode(public_b64.strip(), validate=True)
        signature = base64.b64decode(signature_b64.strip(), validate=True)
    except ValueError:  # binascii.Error is a ValueError
        return False
    return verify_chunks(public, _file_chunks(path), signature)


def read_seed_file(path: str) -> bytes:
    """A private key file in Sparkle's format (base64 of the 32-byte seed; a 64-byte seed+public form is accepted)."""
    raw = base64.b64decode(open(path, encoding="ascii").read().strip(), validate=True)
    if len(raw) == 64:
        raw = raw[:32]
    if len(raw) != 32:
        raise ValueError(f"{path} does not hold a base64 Ed25519 private key")
    return raw


# ---------------------------------------------------------------------------------------------------------------------
# Appcast items
# ---------------------------------------------------------------------------------------------------------------------
@dataclass
class Item:
    build: str
    version: str
    url: str
    length: str
    signature: str
    min_macos: str


class AppcastError(Exception):
    pass


def _text(el, tag):
    found = el.find(tag)
    return (found.text or "").strip() if found is not None else ""


def read_items(feed_path: str) -> list[Item]:
    """Every item in the feed, in file order."""
    try:
        root = ET.parse(feed_path).getroot()
    except ET.ParseError as ex:
        raise AppcastError(f"{feed_path} is not well-formed XML: {ex}") from ex
    channel = root.find("channel")
    if root.tag != "rss" or channel is None:
        raise AppcastError(f"{feed_path} is not an RSS feed with a channel")
    items = []
    for el in channel.findall("item"):
        enc = el.find("enclosure")
        if enc is None:
            raise AppcastError(f"an item in {feed_path} has no enclosure")
        items.append(
            Item(
                build=_text(el, S + "version") or enc.get(S + "version", ""),
                version=_text(el, S + "shortVersionString") or enc.get(S + "shortVersionString", ""),
                url=enc.get("url", ""),
                length=enc.get("length", ""),
                signature=enc.get(S + "edSignature", ""),
                min_macos=_text(el, S + "minimumSystemVersion"),
            )
        )
    return items


def _build_key(build: str):
    # CFBundleVersion here is a whole number (StemBuildNumber); compare numerically.
    if not build.isdigit():
        raise AppcastError(f"build number {build!r} is not a whole number")
    return int(build)


def newest(items: list[Item]) -> Item:
    if not items:
        raise AppcastError("the feed has no items")
    return max(items, key=lambda i: _build_key(i.build))


def write_item(
    feed_path: str,
    *,
    version: str,
    build: str,
    url: str,
    length: int,
    signature: str,
    min_macos: str = "14.2",
    title: str = "Stem Splitter",
    link: str = "",
    notes_html: str | None = None,
    pub_date: str | None = None,
) -> None:
    """Writes ``feed_path`` with the new item first, keeping every earlier item from an existing file there."""
    _build_key(build)
    if length <= 0:
        raise AppcastError("the enclosure length must be positive")
    base64.b64decode(signature, validate=True)

    if os.path.exists(feed_path):
        tree = ET.parse(feed_path)
        root = tree.getroot()
        channel = root.find("channel")
        if root.tag != "rss" or channel is None:
            raise AppcastError(f"{feed_path} is not an RSS feed with a channel")
        for old in read_items(feed_path):
            if _build_key(old.build) >= _build_key(build):
                raise AppcastError(
                    f"the feed already has build {old.build} ({old.version}); a new item's build must be higher than {old.build}"
                )
            if old.url == url:
                raise AppcastError(f"the feed already has an item for {url}; release file names are never reused")
    else:
        root = ET.Element("rss", {"version": "2.0"})
        channel = ET.SubElement(root, "channel")
        ET.SubElement(channel, "title").text = title
        if link:
            ET.SubElement(channel, "link").text = link
        ET.SubElement(channel, "description").text = f"{title} updates"
        ET.SubElement(channel, "language").text = "en"
        tree = ET.ElementTree(root)

    item = ET.Element("item")
    ET.SubElement(item, "title").text = f"Version {version}"
    ET.SubElement(item, "pubDate").text = pub_date or email.utils.formatdate(usegmt=True)
    ET.SubElement(item, S + "version").text = build
    ET.SubElement(item, S + "shortVersionString").text = version
    ET.SubElement(item, S + "minimumSystemVersion").text = min_macos
    if notes_html:
        ET.SubElement(item, "description").text = notes_html
    ET.SubElement(
        item,
        "enclosure",
        {"url": url, "length": str(length), "type": "application/octet-stream", S + "edSignature": signature},
    )

    # Newest first: in front of the first existing item, after the channel's own elements.
    children = list(channel)
    first_item = next((i for i, c in enumerate(children) if c.tag == "item"), len(children))
    channel.insert(first_item, item)
    ET.indent(tree, space="  ")
    tmp = feed_path + ".tmp"
    tree.write(tmp, encoding="utf-8", xml_declaration=True)
    with open(tmp, "a", encoding="utf-8") as f:
        f.write("\n")
    os.replace(tmp, feed_path)


def check_feed(
    feed_path: str,
    *,
    dmg: str,
    url: str,
    public_key: str,
    version: str | None = None,
    build: str | None = None,
    signature: str | None = None,
    min_macos: str | None = "14.2",
) -> list[str]:
    """Problems with the feed's newest item against the DMG it must describe; an empty list means it passes."""
    try:
        items = read_items(feed_path)
        top = newest(items)
    except AppcastError as ex:
        return [str(ex)]
    problems = []
    builds = [i.build for i in items]
    if len(set(builds)) != len(builds):
        problems.append(f"the feed repeats a build number ({', '.join(builds)})")
    urls = [i.url for i in items]
    if len(set(urls)) != len(urls):
        problems.append("the feed repeats an enclosure URL")
    if items[0] is not top:
        problems.append(f"the newest item (build {top.build}) is not first in the feed")
    if top.url != url:
        problems.append(f"newest item URL is {top.url!r}, expected {url!r}")
    size = os.path.getsize(dmg)
    if top.length != str(size):
        problems.append(f"newest item length is {top.length!r}, the DMG is {size} bytes")
    if version is not None and top.version != version:
        problems.append(f"newest item version is {top.version!r}, expected {version!r}")
    if build is not None and top.build != build:
        problems.append(f"newest item build is {top.build!r}, expected {build!r}")
    if min_macos is not None and top.min_macos != min_macos:
        problems.append(f"newest item minimumSystemVersion is {top.min_macos!r}, expected {min_macos!r}")
    if signature is not None and top.signature != signature.strip():
        problems.append("newest item edSignature differs from the signature sign_update made for the DMG")
    if not top.signature:
        problems.append("newest item has no sparkle:edSignature")
    elif not verify_file(public_key, dmg, top.signature):
        problems.append("newest item edSignature does not verify the DMG under the public key the app carries")
    return problems


# ---------------------------------------------------------------------------------------------------------------------
def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    sub = ap.add_subparsers(dest="cmd", required=True)

    w = sub.add_parser("write")
    w.add_argument("--feed", required=True)
    w.add_argument("--version", required=True)
    w.add_argument("--build", required=True)
    w.add_argument("--url", required=True)
    w.add_argument("--length", required=True, type=int)
    w.add_argument("--signature", required=True)
    w.add_argument("--min-macos", default="14.2")
    w.add_argument("--title", default="Stem Splitter")
    w.add_argument("--link", default="")
    w.add_argument("--notes")
    w.add_argument("--pub-date")

    c = sub.add_parser("check")
    c.add_argument("--feed", required=True)
    c.add_argument("--dmg", required=True)
    c.add_argument("--url", required=True)
    c.add_argument("--public-key", required=True)
    c.add_argument("--version")
    c.add_argument("--build")
    c.add_argument("--signature")
    c.add_argument("--min-macos", default="14.2")

    k = sub.add_parser("public-key")
    k.add_argument("--key-file", required=True)

    a = ap.parse_args(argv)
    try:
        if a.cmd == "write":
            notes = open(a.notes, encoding="utf-8").read() if a.notes else None
            write_item(
                a.feed, version=a.version, build=a.build, url=a.url, length=a.length, signature=a.signature,
                min_macos=a.min_macos, title=a.title, link=a.link, notes_html=notes, pub_date=a.pub_date,
            )
            return 0
        if a.cmd == "check":
            problems = check_feed(
                a.feed, dmg=a.dmg, url=a.url, public_key=a.public_key, version=a.version, build=a.build,
                signature=a.signature, min_macos=a.min_macos,
            )
            for p in problems:
                print(f"ERROR: {os.path.basename(a.feed)}: {p}", file=sys.stderr)
            return 1 if problems else 0
        if a.cmd == "public-key":
            print(base64.b64encode(public_key_of(read_seed_file(a.key_file))).decode())
            return 0
    except (AppcastError, ValueError, OSError) as ex:
        print(f"ERROR: {ex}", file=sys.stderr)
        return 1
    return 2


if __name__ == "__main__":
    sys.exit(main())
