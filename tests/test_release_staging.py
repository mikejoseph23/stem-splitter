"""The download folder's checks (native/build/release_staging.py): whether the MSI may ship, the Windows feed that
installed copies read, and the page that links every installer with its size and SHA-256."""

import hashlib
import importlib.util
import json
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("release_staging", REPO / "native" / "build" / "release_staging.py")
rs = importlib.util.module_from_spec(_spec)
sys.modules["release_staging"] = rs
_spec.loader.exec_module(rs)

BASE = "https://www.iadev.net/stem-splitter/"
FEED_URL = BASE + "latest-win-x64.json"
PUBLISHER = "Interapp Development, Inc."
MSI_NAME = "StemSplitter-1.1.0-x64.msi"


def make_msi(folder: Path, name: str = MSI_NAME, body: bytes = b"payload" * 100, **record) -> Path:
    msi = folder / name
    msi.write_bytes(rs.CFB_MAGIC + body)
    rec = {"msi": name, "version": "1.1.0", "build": 3, "commit": "c710aad19ccfbe02a11fbb192b8ee2d8ec18eb02",
           "sha256": hashlib.sha256(msi.read_bytes()).hexdigest(), "size": msi.stat().st_size, "signature": "Valid",
           "signer": PUBLISHER, "feed": FEED_URL, "notShippable": []}
    rec.update(record)
    (folder / (name + ".build.json")).write_text(json.dumps(rec), encoding="utf-8")
    return msi


def check(msi):
    return rs.check_msi(msi, version="1.1.0", build=3, publisher=PUBLISHER, feed_url=FEED_URL)


def test_a_signed_msi_whose_record_matches_its_bytes_ships(tmp_path):
    assert check(make_msi(tmp_path)) == []


@pytest.mark.parametrize("record, says", [
    ({"signature": "NotSigned", "signer": None}, "signature"),
    ({"signer": "Someone Else"}, "signer"),
    ({"version": "1.1.1"}, "version"),
    ({"build": 4}, "build"),
    ({"feed": "http://127.0.0.1:8765/latest-win-x64.json"}, "feed"),
    ({"notShippable": ["unsigned"]}, "NOT-SHIPPABLE"),
    ({"msi": "StemSplitter-1.0.0-x64.msi"}, "msi"),
])
def test_a_record_that_is_not_a_release_build_is_refused(tmp_path, record, says):
    problems = check(make_msi(tmp_path, **record))
    assert problems and any(says in p for p in problems)


def test_an_msi_rebuilt_after_its_record_is_refused(tmp_path):
    msi = make_msi(tmp_path)
    msi.write_bytes(rs.CFB_MAGIC + b"rebuilt" * 120)  # same name, new bytes, the old record
    problems = check(msi)
    assert any("SHA-256" in p for p in problems) and any("size" in p for p in problems)


def test_a_not_shippable_name_a_missing_record_or_a_non_msi_is_refused(tmp_path):
    assert "NOT-SHIPPABLE" in check(make_msi(tmp_path, name="StemSplitter-1.1.0-x64-NOT-SHIPPABLE.msi"))[0]
    lone = tmp_path / "lone"
    lone.mkdir()
    (lone / MSI_NAME).write_bytes(rs.CFB_MAGIC + b"x")
    assert any("build.json" in p for p in check(lone / MSI_NAME))
    other = tmp_path / "other"
    other.mkdir()
    msi = make_msi(other)
    msi.write_bytes(b"MZ" + msi.read_bytes()[2:])
    assert any("compound-file" in p for p in check(msi))


def test_the_windows_feed_names_the_msi_at_its_public_url_in_the_shape_the_app_reads(tmp_path):
    msi = make_msi(tmp_path)
    doc = rs.win_feed(msi, base_url=BASE, version="1.1.0", build=3, minimum_os="10.0.19041")
    assert set(doc) == {"format", "version", "build", "url", "sha256", "size", "minimumOsVersion", "published"}
    assert doc["url"] == BASE + MSI_NAME and doc["size"] == msi.stat().st_size and doc["build"] == 3
    assert doc["sha256"] == hashlib.sha256(msi.read_bytes()).hexdigest()
    assert rs.check_win_feed(doc, msi, base_url=BASE, version="1.1.0", build=3) == []
    # Every field the template documents, except notes (no notes page is published for Windows).
    template = json.loads((REPO / "deploy" / "latest-win-x64.template.json").read_text())
    assert set(doc) == set(template) - {"_comment", "notes"}


@pytest.mark.parametrize("change, says", [
    ({"url": "https://iadev.net/stem-splitter/" + MSI_NAME}, "url"),
    ({"version": "1.1.1"}, "version"),
    ({"build": 4}, "build"),
    ({"size": 1}, "size"),
    ({"sha256": "0" * 64}, "sha256"),
])
def test_a_windows_feed_that_does_not_match_the_msi_is_refused(tmp_path, change, says):
    msi = make_msi(tmp_path)
    doc = dict(rs.win_feed(msi, base_url=BASE, version="1.1.0", build=3, minimum_os=None), **change)
    assert any(says in p for p in rs.check_win_feed(doc, msi, base_url=BASE, version="1.1.0", build=3))


DOWNLOADS = {"arm64": "StemSplitter-1.1.0-arm64.dmg", "x64": "StemSplitter-1.1.0-x64.dmg", "win-x64": MSI_NAME}
FEEDS = ["appcast-osx-arm64.xml", "appcast-osx-x64.xml", "latest-win-x64.json"]


@pytest.fixture
def staged(tmp_path):
    up = tmp_path / "upload"
    up.mkdir()
    for i, name in enumerate(DOWNLOADS.values()):
        (up / name).write_bytes(bytes([i]) * (1000 + i))
    for name in FEEDS:
        (up / name).write_text("feed", encoding="utf-8")
    for img in rs.IMAGES:
        shutil.copy(REPO / "deploy" / img, up / img)
    shutil.copy(REPO / "deploy" / "web.config", up / "web.config")
    html = rs.stamp_page((REPO / "deploy" / "index.html").read_text(encoding="utf-8"), upload=up, version="1.1.0",
                         build="3", min_macos="14.2", downloads=DOWNLOADS)
    (up / "index.html").write_text(html, encoding="utf-8")
    return up


def test_the_real_page_template_stamps_every_download_and_passes(staged):
    html = (staged / "index.html").read_text(encoding="utf-8")
    for name in DOWNLOADS.values():
        assert f'href="{name}"' in html
    assert hashlib.sha256((staged / MSI_NAME).read_bytes()).hexdigest() in html
    assert "winget install --id Gyan.FFmpeg -e" in html and "Run anyway" in html
    assert "on your Mac" not in html  # the model note and the features speak to both systems
    assert rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS) == []


def test_a_template_placeholder_without_a_value_is_an_error(staged):
    with pytest.raises(ValueError, match="WIN_X64_SHA"):
        rs.stamp_page((REPO / "deploy" / "index.html").read_text(encoding="utf-8"), upload=staged, version="1.1.0",
                      build="3", min_macos="14.2", downloads={k: v for k, v in DOWNLOADS.items() if k != "win-x64"})


def test_a_page_that_lies_about_an_installer_is_refused(staged):
    (staged / MSI_NAME).write_bytes(b"other bytes")  # the MSI changed after the page was stamped
    problems = rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS)
    assert any("bytes" in p for p in problems) and any("sha256-win-x64" in p for p in problems)


def test_the_folder_must_hold_exactly_the_release(staged):
    (staged / "latest-win-x64.json").unlink()
    assert any("missing" in p for p in rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS))
    (staged / "latest-win-x64.json").write_text("feed", encoding="utf-8")
    (staged / "StemSplitter-1.0.0-x64.msi").write_bytes(b"old")
    assert any("unexpected" in p for p in rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS))


def test_web_config_never_carries_comments_or_mime_maps(staged):
    (staged / "web.config").write_text('<configuration><system.webServer><staticContent><mimeMap fileExtension=".msi" '
                                       'mimeType="application/octet-stream" /></staticContent></system.webServer>'
                                       '</configuration>', encoding="utf-8")
    assert any("mimeMap" in p for p in rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS))


def run_pack(*args):
    return subprocess.run([str(REPO / "native" / "build" / "pack-for-lymedeploy.sh"), *args],
                          capture_output=True, text=True, timeout=60, env={"PATH": "/usr/bin:/bin", "HOME": "/tmp"})


def test_pack_takes_a_fourth_number_to_republish_an_app_version_and_refuses_other_shapes(tmp_path):
    missing = str(tmp_path / "nothing")
    ok = run_pack("--version", "1.1.0", "--package-version", "1.1.0.1", "--upload", missing, "--out", str(tmp_path), "--dry-run")
    assert "does not exist" in ok.stderr and "package version" not in ok.stderr
    bad = run_pack("--version", "1.1.0", "--package-version", "1.1.1.1", "--upload", missing, "--dry-run")
    assert bad.returncode != 0 and "package version" in bad.stderr
