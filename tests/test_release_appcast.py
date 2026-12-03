"""The release scripts' appcast writer and checker (native/build/appcast.py): what decides whether an update ships."""

import base64
import importlib.util
import os
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("appcast", REPO / "native" / "build" / "appcast.py")
appcast = importlib.util.module_from_spec(_spec)
sys.modules["appcast"] = appcast  # dataclasses look their module up there
_spec.loader.exec_module(appcast)

SEED = bytes(range(32))
OTHER_SEED = bytes(range(1, 33))
BASE = "https://www.iadev.net/stem-splitter/"


def b64(raw: bytes) -> str:
    return base64.b64encode(raw).decode()


PUB = b64(appcast.public_key_of(SEED))


@pytest.fixture
def dmg(tmp_path):
    path = tmp_path / "StemSplitter-1.0.1-arm64.dmg"
    path.write_bytes(os.urandom(3000))
    return path


def signature_of(path, seed=SEED):
    return b64(appcast.sign(seed, Path(path).read_bytes()))


def write(feed, dmg_path, build, version="1.0.1", url=None, **kw):
    appcast.write_item(
        str(feed), version=version, build=str(build), url=url or BASE + Path(dmg_path).name,
        length=os.path.getsize(dmg_path), signature=kw.pop("signature", None) or signature_of(dmg_path), **kw,
    )


# ---- Ed25519 ----------------------------------------------------------------------------------------------------------

def test_rfc8032_test_vector_1():
    seed = bytes.fromhex("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60")
    pub = bytes.fromhex("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a")
    sig = bytes.fromhex(
        "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b"
    )
    assert appcast.public_key_of(seed) == pub
    assert appcast.sign(seed, b"") == sig
    assert appcast.verify(pub, b"", sig)


def test_verify_rejects_a_tampered_message_signature_or_key(dmg):
    sig = signature_of(dmg)
    assert appcast.verify_file(PUB, str(dmg), sig)
    tampered = bytearray(base64.b64decode(sig))
    tampered[5] ^= 1
    assert not appcast.verify_file(PUB, str(dmg), b64(bytes(tampered)))
    assert not appcast.verify_file(b64(appcast.public_key_of(OTHER_SEED)), str(dmg), sig)
    assert not appcast.verify_file(PUB, str(dmg), "not base64!")
    data = bytearray(dmg.read_bytes())
    data[-1] ^= 1
    dmg.write_bytes(bytes(data))
    assert not appcast.verify_file(PUB, str(dmg), sig)


def test_sparkles_sign_update_agrees_with_this_verifier(tmp_path, dmg):
    sign_update = REPO / "native" / "artifacts" / "sparkle" / "2.10.1" / "bin" / "sign_update"
    if not sign_update.exists():
        pytest.skip("Sparkle is not fetched (native/build/fetch-sparkle.sh)")
    key = tmp_path / "throwaway.key"
    key.write_text(b64(SEED))
    out = subprocess.run([str(sign_update), "--ed-key-file", str(key), "-p", str(dmg)],
                         capture_output=True, text=True, check=True, timeout=60).stdout.strip()
    assert out == signature_of(dmg)  # Ed25519 is deterministic
    assert appcast.verify_file(PUB, str(dmg), out)


# ---- write ------------------------------------------------------------------------------------------------------------

def test_a_new_feed_has_one_item_with_every_field_sparkle_reads(tmp_path, dmg):
    feed = tmp_path / "appcast-osx-arm64.xml"
    write(feed, dmg, 3, link=BASE, pub_date="Wed, 02 Dec 2026 12:00:00 GMT")
    items = appcast.read_items(str(feed))
    assert len(items) == 1
    item = items[0]
    assert (item.build, item.version, item.min_macos) == ("3", "1.0.1", "14.2")
    assert item.url == BASE + dmg.name
    assert item.length == str(dmg.stat().st_size)
    assert item.signature == signature_of(dmg)
    text = feed.read_text()
    assert 'xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle"' in text
    assert "<pubDate>Wed, 02 Dec 2026 12:00:00 GMT</pubDate>" in text
    ET.fromstring(text)


def test_appending_keeps_earlier_items_and_puts_the_new_one_first(tmp_path, dmg):
    feed = tmp_path / "appcast-osx-arm64.xml"
    older = tmp_path / "StemSplitter-1.0.0-arm64.dmg"
    older.write_bytes(os.urandom(1000))
    write(feed, older, 3, version="1.0.0")
    write(feed, dmg, 4, version="1.0.1")
    items = appcast.read_items(str(feed))
    assert [i.build for i in items] == ["4", "3"]
    assert items[1].url == BASE + older.name and items[1].signature == signature_of(older)
    assert appcast.newest(items).version == "1.0.1"


def test_a_build_that_does_not_rise_is_refused(tmp_path, dmg):
    feed = tmp_path / "f.xml"
    write(feed, dmg, 5)
    other = tmp_path / "StemSplitter-1.0.2-arm64.dmg"
    other.write_bytes(b"x" * 10)
    for build in (5, 4):
        with pytest.raises(appcast.AppcastError, match="must be higher"):
            write(feed, other, build, version="1.0.2")
    assert [i.build for i in appcast.read_items(str(feed))] == ["5"]


def test_a_reused_file_name_is_refused(tmp_path, dmg):
    feed = tmp_path / "f.xml"
    write(feed, dmg, 3)
    with pytest.raises(appcast.AppcastError, match="never reused"):
        write(feed, dmg, 4)


def test_a_non_numeric_build_is_refused(tmp_path, dmg):
    with pytest.raises(appcast.AppcastError, match="whole number"):
        write(tmp_path / "f.xml", dmg, "1.0")


# ---- check ------------------------------------------------------------------------------------------------------------

def check(feed, dmg_path, **kw):
    args = dict(dmg=str(dmg_path), url=BASE + Path(dmg_path).name, public_key=PUB, version="1.0.1", build="3")
    args.update(kw)
    return appcast.check_feed(str(feed), **args)


def test_check_passes_for_the_item_written_for_the_dmg(tmp_path, dmg):
    feed = tmp_path / "f.xml"
    write(feed, dmg, 3)
    assert check(feed, dmg, signature=signature_of(dmg)) == []


@pytest.mark.parametrize(
    "kw, expect",
    [
        (dict(url=BASE + "StemSplitter-1.0.1-x64.dmg"), "URL"),
        (dict(version="1.0.2"), "version"),
        (dict(build="4"), "build"),
        (dict(min_macos="15.0"), "minimumSystemVersion"),
        (dict(public_key=b64(appcast.public_key_of(OTHER_SEED))), "does not verify"),
        (dict(signature="AAAA"), "differs from the signature sign_update made"),
    ],
)
def test_check_rejects_each_kind_of_mismatch(tmp_path, dmg, kw, expect):
    feed = tmp_path / "f.xml"
    write(feed, dmg, 3)
    problems = check(feed, dmg, **kw)
    assert len(problems) == 1 and expect in problems[0], problems


def test_check_rejects_a_dmg_that_changed_after_signing(tmp_path, dmg):
    feed = tmp_path / "f.xml"
    write(feed, dmg, 3)
    dmg.write_bytes(dmg.read_bytes() + b"!")
    problems = check(feed, dmg)
    assert any("length" in p for p in problems) and any("does not verify" in p for p in problems)


def test_check_rejects_an_item_signed_with_another_key(tmp_path, dmg):
    feed = tmp_path / "f.xml"
    write(feed, dmg, 3, signature=signature_of(dmg, OTHER_SEED))
    assert any("does not verify" in p for p in check(feed, dmg))


def test_check_looks_at_the_highest_build_not_the_first_item(tmp_path, dmg):
    feed = tmp_path / "f.xml"
    old = tmp_path / "StemSplitter-1.0.0-arm64.dmg"
    old.write_bytes(b"y" * 50)
    write(feed, old, 3, version="1.0.0")
    write(feed, dmg, 4)
    # Hand-move the newest item to the end: the check must still compare against it, and say it is not first.
    tree = ET.parse(feed)
    channel = tree.getroot().find("channel")
    item = channel.find("item")
    channel.remove(item)
    channel.append(item)
    tree.write(feed)
    assert check(feed, dmg, build="4") == ["the newest item (build 4) is not first in the feed"]


def test_check_reports_an_empty_or_broken_feed(tmp_path, dmg):
    feed = tmp_path / "f.xml"
    feed.write_text('<rss version="2.0"><channel><title>x</title></channel></rss>')
    assert check(feed, dmg) == ["the feed has no items"]
    feed.write_text("<rss><channel>")
    assert "not well-formed" in check(feed, dmg)[0]


def test_command_line_write_then_check(tmp_path, dmg):
    feed = tmp_path / "appcast-osx-arm64.xml"
    sig = signature_of(dmg)
    url = BASE + dmg.name
    assert appcast.main(["write", "--feed", str(feed), "--version", "1.0.1", "--build", "3", "--url", url,
                         "--length", str(dmg.stat().st_size), "--signature", sig]) == 0
    assert appcast.main(["check", "--feed", str(feed), "--dmg", str(dmg), "--url", url, "--public-key", PUB,
                         "--version", "1.0.1", "--build", "3", "--signature", sig]) == 0
    assert appcast.main(["check", "--feed", str(feed), "--dmg", str(dmg), "--url", url + "x", "--public-key", PUB]) == 1
    key = tmp_path / "k"
    key.write_text(b64(SEED))
    assert appcast.main(["public-key", "--key-file", str(key)]) == 0
