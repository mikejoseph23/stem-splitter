"""The Windows installer's helpers (native/build/windows/msi_support.py): the per-user component layout Windows
Installer checks, the update.json a build carries, and the feed that decides whether an update ships."""

import importlib.util
import json
import re
import struct
import sys
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("msi_support", REPO / "native" / "build" / "windows" / "msi_support.py")
msi = importlib.util.module_from_spec(_spec)
sys.modules["msi_support"] = msi
_spec.loader.exec_module(msi)

NS = {"w": "http://wixtoolset.org/schemas/v4/wxs"}


@pytest.fixture
def publish(tmp_path):
    root = tmp_path / "payload"
    for rel in ["StemSplitter.App.exe", "update.json", "templates/htdemucs.net.onnxpackage.zip",
                "templates/htdemucs.net.onnxpackage.mapping.json", "de/Some.resources.dll", "a b/c-d/e.txt"]:
        p = root / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(b"x")
    return root


def test_every_file_is_in_one_component_per_folder_keyed_by_an_hkcu_value(publish):
    doc = ET.fromstring(msi.files_wxs(publish))
    comps = doc.findall(".//w:ComponentGroup[@Id='ProductFiles']/w:Component", NS)
    files = [f.get("Source") for c in comps for f in c.findall("w:File", NS)]
    assert sorted(files) == sorted("$(var.PublishDir)\\" + str(p.relative_to(publish)).replace("/", "\\")
                                   for p in publish.rglob("*") if p.is_file())
    # ICE38 and ICE64: each component's key path is an HKCU value and each folder is removed on uninstall.
    for c in comps:
        reg = c.find("w:RegistryValue", NS)
        assert reg.get("Root") == "HKCU" and reg.get("KeyPath") == "yes"
        assert c.find("w:RemoveFolder", NS).get("On") == "uninstall"
        assert all(f.get("KeyPath") is None for f in c.findall("w:File", NS))
    # One component per folder, including "a b" which holds only a folder.
    assert len(comps) == 5
    names = [c.find("w:RegistryValue", NS).get("Name") for c in comps]
    assert len(set(names)) == len(names) and "a b" in names and "a b\\c-d" in names and "." in names


def test_folders_nest_under_the_install_folder_and_ids_are_valid_and_unique(publish):
    text = msi.files_wxs(publish)
    doc = ET.fromstring(text)
    top = doc.find(".//w:DirectoryRef[@Id='INSTALLFOLDER']", NS)
    assert sorted(d.get("Name") for d in top.findall("w:Directory", NS)) == ["a b", "de", "templates"]
    assert top.find("w:Directory[@Name='a b']/w:Directory[@Name='c-d']", NS) is not None
    ids = re.findall(r' Id="([^"]+)"', text)
    assert len(ids) == len(set(ids))
    assert all(re.fullmatch(r"[A-Za-z_][A-Za-z0-9_.]{0,71}", i) for i in ids)


def test_component_guids_do_not_change_between_releases(publish, tmp_path):
    other = tmp_path / "other"
    (other / "templates").mkdir(parents=True)
    (other / "templates" / "new-file.bin").write_bytes(b"y")
    (other / "x.dll").write_bytes(b"y")
    def guid(text, name):
        for c in ET.fromstring(text).findall(".//w:Component", NS):
            if c.find("w:RegistryValue", NS).get("Name") == name:
                return c.get("Guid")
        return None
    a, b = msi.files_wxs(publish), msi.files_wxs(other)
    assert guid(a, "templates") == guid(b, "templates") == msi.component_guid("templates")
    assert guid(a, ".") == guid(b, ".")


def test_a_shippable_channel_pins_the_publisher_and_a_test_one_says_unsigned():
    doc = msi.channel("https://www.iadev.net/stem-splitter/latest-win-x64.json", "1.1.0", 3, "Interapp Development, Inc.", False)
    assert doc == {"format": 1, "feed": "https://www.iadev.net/stem-splitter/latest-win-x64.json", "version": "1.1.0",
                   "build": 3, "requireSignature": True, "publisher": "Interapp Development, Inc."}
    test = msi.channel("http://127.0.0.1:8765/latest-win-x64.json", "1.1.1", 4, None, True)
    assert test["requireSignature"] is False and "publisher" not in test
    with pytest.raises(SystemExit):
        msi.channel("https://x/latest.json", "1.1.0", 3, None, False)
    with pytest.raises(SystemExit):
        msi.channel("http://www.iadev.net/latest.json", "1.1.0", 3, "P", False)


def test_the_feed_carries_the_installers_hash_and_size_and_checks_against_it(tmp_path):
    installer = tmp_path / "StemSplitter-1.1.1-x64.msi"
    installer.write_bytes(b"msi" * 1000)
    when = datetime(2026, 12, 3, 18, 0, tzinfo=timezone.utc)
    doc = msi.feed(installer, "https://www.iadev.net/stem-splitter/StemSplitter-1.1.1-x64.msi", "1.1.1", 4,
                   "https://www.iadev.net/stem-splitter/release-notes-1.1.1.html", "10.0.19041", when)
    assert doc["size"] == 3000 and doc["sha256"] == msi.sha256_of(installer)
    assert doc["published"] == "2026-12-03T18:00:00Z" and doc["minimumOsVersion"] == "10.0.19041"
    assert msi.check_feed(doc, installer) == []

    installer.write_bytes(b"other")
    problems = msi.check_feed(doc, installer)
    assert any("size" in p for p in problems) and any("sha256" in p for p in problems)
    assert any("names" in p for p in msi.check_feed(dict(doc, url="https://x/Other.msi"), installer))
    assert any("https" in p for p in msi.check_feed(dict(doc, url="http://www.iadev.net/StemSplitter-1.1.1-x64.msi"), installer))
    assert any("build" in p for p in msi.check_feed(dict(doc, build=0), installer))


def test_the_feed_and_channel_parse_the_way_the_app_reads_them(tmp_path):
    # Same field names and types as UpdateChannel.Parse and UpdateFeedItem.Parse in Core (UpdateFeedTests covers those).
    installer = tmp_path / "a.msi"
    installer.write_bytes(b"1")
    feed = json.loads(json.dumps(msi.feed(installer, "https://h/a.msi", "1.1.1", 4, None, None)))
    assert set(feed) == {"format", "version", "build", "url", "sha256", "size", "published"}
    assert isinstance(feed["build"], int) and len(feed["sha256"]) == 64
    template = json.loads((REPO / "deploy" / "latest-win-x64.template.json").read_text())
    assert set(template) - {"_comment"} == {"format", "version", "build", "url", "sha256", "size", "notes", "minimumOsVersion", "published"}


def test_the_icon_holds_each_png_with_its_size(tmp_path):
    def png(size):
        p = tmp_path / f"{size}.png"
        p.write_bytes(b"\x89PNG\r\n\x1a\n" + struct.pack(">I", 13) + b"IHDR" + struct.pack(">II", size, size) + b"\x08\x06\x00\x00\x00")
        return p
    data = msi.ico([png(256), png(16)])
    reserved, kind, count = struct.unpack("<HHH", data[:6])
    assert (reserved, kind, count) == (0, 1, 2)
    first = struct.unpack("<BBBBHHII", data[6:22])
    second = struct.unpack("<BBBBHHII", data[22:38])
    assert first[0] == 16 and second[0] == 0  # 256 is written as 0
    assert data[first[7]:first[7] + 8] == b"\x89PNG\r\n\x1a\n"


def test_the_committed_installer_sources_are_ascii_where_windows_powershell_reads_them():
    # A scheduled task runs these under Windows PowerShell 5.1, which reads a BOM-less file as cp1252.
    for name in ["build-msi.ps1", "sign-artifact.ps1", "run-stem-splitter-msi-build.ps1"]:
        (REPO / "native" / "build" / "windows" / name).read_bytes().decode("ascii")
