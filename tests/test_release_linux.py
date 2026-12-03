"""The Linux AppImage's helpers (native/build/linux/appimage_support.py): the update.json the AppImage carries, the
signed feed the app checks before it replaces itself, and the .deb unpacking that supplies libICE and libSM."""

import base64
import importlib.util
import io
import json
import lzma
import sys
import tarfile
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("appimage_support", REPO / "native" / "build" / "linux" / "appimage_support.py")
support = importlib.util.module_from_spec(_spec)
sys.modules["appimage_support"] = support
_spec.loader.exec_module(support)

SEED = bytes(range(1, 33))  # the throwaway key Ed25519Tests.cs uses
PUBLIC = "ebVWLo/mVPlAeLES6KmLp5AfhTrmlb7X4OORC60ElmQ="
URL = "https://www.iadev.net/stem-splitter/StemSplitter-1.1.1-x86_64.AppImage"


@pytest.fixture
def appimage(tmp_path):
    p = tmp_path / "StemSplitter-1.1.1-x86_64.AppImage"
    p.write_bytes(bytes((i * 7 + 3) % 256 for i in range(50_000)))
    return p


def _sign(path: Path, seed: bytes = SEED) -> str:
    return base64.b64encode(support.appcast.sign(seed, path.read_bytes())).decode()


def test_the_test_key_matches_the_one_the_app_tests_pin():
    assert base64.b64encode(support.appcast.public_key_of(SEED)).decode() == PUBLIC


def test_a_shippable_channel_pins_the_ed25519_key_and_a_test_one_says_unsigned():
    doc = support.channel("https://www.iadev.net/stem-splitter/latest-linux-x64.json", "1.1.0", 3, PUBLIC, False)
    assert doc == {"format": 1, "feed": "https://www.iadev.net/stem-splitter/latest-linux-x64.json", "version": "1.1.0",
                   "build": 3, "requireSignature": True, "publisher": PUBLIC}
    test = support.channel("http://127.0.0.1:8471/latest-linux-x64.json", "1.1.1", 4, None, True)
    assert test["requireSignature"] is False and "publisher" not in test
    with pytest.raises(SystemExit):
        support.channel("https://x/latest.json", "1.1.0", 3, None, False)       # signed needs a key
    with pytest.raises(SystemExit):
        support.channel("https://x/latest.json", "1.1.0", 3, "AAAA", False)     # not a 32-byte key
    with pytest.raises(SystemExit):
        support.channel("http://www.iadev.net/latest.json", "1.1.0", 3, PUBLIC, False)


def test_the_feed_carries_hash_size_and_signature_and_checks_against_the_key(appimage):
    doc = support.feed(appimage, URL, "1.1.1", 4, _sign(appimage), None, published="2026-12-03T00:00:00Z")
    assert doc["sha256"] == support.sha256_of(appimage) and doc["size"] == 50_000
    assert support.check_feed(doc, appimage, PUBLIC, URL, "1.1.1", 4) == []

    other_key = base64.b64encode(support.appcast.public_key_of(bytes(32))).decode()
    assert any("edSignature does not verify" in p for p in support.check_feed(doc, appimage, other_key))
    stranger = dict(doc, edSignature=_sign(appimage, bytes([9] * 32)))
    assert any("edSignature does not verify" in p for p in support.check_feed(stranger, appimage, PUBLIC))
    assert any("edSignature is missing" in p for p in support.check_feed({k: v for k, v in doc.items() if k != "edSignature"}, appimage, PUBLIC))
    assert any("size" in p for p in support.check_feed(dict(doc, size=1), appimage, PUBLIC))
    assert any("https" in p for p in support.check_feed(dict(doc, url=URL.replace("https", "http")), appimage, PUBLIC))
    appimage.write_bytes(appimage.read_bytes() + b"!")
    problems = support.check_feed(doc, appimage, PUBLIC)
    assert any("sha256" in p for p in problems) and any("edSignature" in p for p in problems)


def test_the_feed_refuses_a_signature_that_is_not_one(appimage):
    with pytest.raises(SystemExit):
        support.feed(appimage, URL, "1.1.1", 4, "c2ln", None)


def test_the_feed_parses_the_way_the_app_reads_it(appimage):
    doc = json.loads(json.dumps(support.feed(appimage, URL, "1.1.1", 4, _sign(appimage), "https://h/notes.html")))
    assert doc["format"] == 1 and isinstance(doc["build"], int) and len(doc["sha256"]) == 64
    assert set(doc) == {"format", "version", "build", "url", "sha256", "size", "edSignature", "notes", "published"}


def test_sign_with_a_throwaway_key_file_matches_sparkles_format(tmp_path, appimage):
    key = tmp_path / "throwaway.key"
    key.write_text(base64.b64encode(SEED).decode())
    assert support.sign_with_test_key(key, appimage) == _sign(appimage)


def _deb(tmp_path: Path, members: dict, links: dict | None = None) -> Path:
    data = io.BytesIO()
    with tarfile.open(fileobj=data, mode="w") as tar:
        for name, body in members.items():
            info = tarfile.TarInfo(name)
            info.size = len(body)
            tar.addfile(info, io.BytesIO(body))
        for name, target in (links or {}).items():
            info = tarfile.TarInfo(name)
            info.type = tarfile.SYMTYPE
            info.linkname = target
            tar.addfile(info)
    xz = lzma.compress(data.getvalue())

    def entry(name: str, body: bytes) -> bytes:
        header = f"{name:<16}{0:<12}{0:<6}{0:<6}{100644:<8}{len(body):<10}`\n".encode()
        return header + body + (b"\n" if len(body) % 2 else b"")

    deb = tmp_path / "pkg.deb"
    deb.write_bytes(b"!<arch>\n" + entry("debian-binary", b"2.0\n") + entry("control.tar.xz", lzma.compress(b""))
                    + entry("data.tar.xz", xz))
    return deb


def test_a_deb_unpacks_without_dpkg_and_keeps_its_same_folder_links(tmp_path):
    deb = _deb(tmp_path, {"./usr/lib/x86_64-linux-gnu/libICE.so.6.3.0": b"ELF", "./usr/share/doc/libice6/copyright": b"X11"},
               {"./usr/lib/x86_64-linux-gnu/libICE.so.6": "libICE.so.6.3.0", "./usr/lib/evil": "/etc/passwd"})
    out = tmp_path / "out"
    support.extract_deb(deb, out)
    lib = out / "usr/lib/x86_64-linux-gnu"
    assert (lib / "libICE.so.6").read_bytes() == b"ELF"
    assert (out / "usr/share/doc/libice6/copyright").read_text() == "X11"
    assert not (out / "usr/lib/evil").exists()  # a link out of the package is skipped


def test_a_deb_member_that_climbs_out_is_refused(tmp_path):
    deb = _deb(tmp_path, {"../outside": b"x"})
    with pytest.raises(SystemExit):
        support.extract_deb(deb, tmp_path / "out")
    assert not (tmp_path / "outside").exists()
