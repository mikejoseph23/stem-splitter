"""The download folder's checks (native/build/release_staging.py): whether the MSI may ship, the Windows feed that
installed copies read, and the page that links every installer with its size and SHA-256."""

import base64
import hashlib
import importlib.util
import json
import re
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


# ---- the Linux AppImage and its feed ---------------------------------------------------------------------------------
APPIMAGE_NAME = "StemSplitter-1.1.0-x86_64.AppImage"
LINUX_FEED_URL = BASE + "latest-linux-x64.json"
SEED = bytes(range(1, 33))  # the throwaway key Ed25519Tests.cs uses
PUBLIC = "ebVWLo/mVPlAeLES6KmLp5AfhTrmlb7X4OORC60ElmQ="
# An x86_64 ELF header with the AppImage type 2 magic at offset 8, then filler.
APPIMAGE_HEAD = b"\x7fELF\x02\x01\x01\x00AI\x02" + bytes(7) + b"\x3e\x00"


def make_appimage(folder: Path, name: str = APPIMAGE_NAME, body: bytes = b"squashfs" * 200, **record) -> Path:
    f = folder / name
    f.write_bytes(APPIMAGE_HEAD + body)
    rec = {"appImage": name, "version": "1.1.0", "build": 3, "commit": "e1a0f1825ccb0bfa72f2f101815f953ae42055c2",
           "sha256": hashlib.sha256(f.read_bytes()).hexdigest(), "size": f.stat().st_size, "feed": LINUX_FEED_URL,
           "publicKey": PUBLIC, "sourceDateEpoch": 1796346951, "notShippable": []}
    rec.update(record)
    (folder / (name + ".build.json")).write_text(json.dumps(rec), encoding="utf-8")
    return f


def check_ai(appimage):
    return rs.check_appimage(appimage, version="1.1.0", build=3, feed_url=LINUX_FEED_URL, public_key=PUBLIC)


def test_an_appimage_whose_record_matches_its_bytes_ships(tmp_path):
    assert check_ai(make_appimage(tmp_path)) == []


@pytest.mark.parametrize("record, says", [
    ({"publicKey": "4AaiNjYt38sFNbeGItOs6L4F2TnrfyfR1+HZ1dJdQDA="}, "publicKey"),   # another key than the check's
    ({"publicKey": None}, "publicKey"),                                            # --unsigned
    ({"version": "1.1.1"}, "version"),
    ({"build": 4}, "build"),
    ({"feed": "http://127.0.0.1:8398/latest-linux-x64.json"}, "feed"),
    ({"notShippable": ["built from a working tree with uncommitted changes"]}, "NOT-SHIPPABLE"),
    ({"appImage": "StemSplitter-1.0.0-x86_64.AppImage"}, "appImage"),
])
def test_an_appimage_record_that_is_not_a_release_build_is_refused(tmp_path, record, says):
    problems = check_ai(make_appimage(tmp_path, **record))
    assert problems and any(says in p for p in problems), problems


def test_an_appimage_rebuilt_after_its_record_or_not_an_appimage_is_refused(tmp_path):
    f = make_appimage(tmp_path)
    f.write_bytes(APPIMAGE_HEAD + b"rebuilt" * 300)
    problems = check_ai(f)
    assert any("SHA-256" in p for p in problems) and any("size" in p for p in problems)
    assert "NOT-SHIPPABLE" in check_ai(make_appimage(tmp_path, name="StemSplitter-1.1.0-x86_64-NOT-SHIPPABLE.AppImage"))[0]
    other = tmp_path / "other"
    other.mkdir()
    g = make_appimage(other)
    g.write_bytes(b"\x7fELF" + bytes(20))  # an ELF file, but no AppImage magic
    assert any("type 2 AppImage" in p for p in check_ai(g))
    lone = tmp_path / "lone"
    lone.mkdir()
    (lone / APPIMAGE_NAME).write_bytes(APPIMAGE_HEAD)
    assert any("build.json" in p for p in check_ai(lone / APPIMAGE_NAME))


def linux_feed(appimage: Path, seed: bytes = SEED, **change) -> dict:
    support = rs._appimage_support()
    sig = base64.b64encode(support.appcast.sign(seed, appimage.read_bytes())).decode()
    doc = support.feed(appimage, BASE + appimage.name, "1.1.0", 3, sig, None, published="2026-12-04T00:00:00Z")
    doc.update(change)
    return doc


def check_lf(doc, appimage):
    return rs.check_linux_feed(doc, appimage, base_url=BASE, version="1.1.0", build=3, public_key=PUBLIC)


def test_the_linux_feed_names_the_appimage_at_its_public_url_and_its_signature_verifies(tmp_path):
    f = make_appimage(tmp_path)
    assert check_lf(linux_feed(f), f) == []


@pytest.mark.parametrize("change, says", [
    ({"url": "https://www.iadev.net/stem-splitter/other.AppImage"}, "url"),
    ({"version": "1.1.1"}, "version"),
    ({"build": 4}, "build"),
    ({"size": 1}, "size"),
    ({"sha256": "0" * 64}, "sha256"),
    ({"_comment": "template"}, "template keys"),
])
def test_a_linux_feed_that_does_not_match_the_appimage_is_refused(tmp_path, change, says):
    f = make_appimage(tmp_path)
    assert any(says in p for p in check_lf(linux_feed(f, **change), f))


def test_a_linux_feed_signed_with_another_key_is_refused(tmp_path):
    f = make_appimage(tmp_path)
    assert any("edSignature" in p for p in check_lf(linux_feed(f, seed=bytes([9] * 32)), f))


def test_the_published_windows_feed_in_deploy_names_the_live_msi():
    # The live version and build come from the build props, so the next release does not strand this test.
    props = (REPO / "native" / "Directory.Build.props").read_text(encoding="utf-8")
    version = re.search(r"<Version>([^<]+)</Version>", props).group(1)
    build = int(re.search(r"<StemBuildNumber>(\d+)</StemBuildNumber>", props).group(1))
    doc = json.loads((REPO / "deploy" / "latest-win-x64.json").read_text(encoding="utf-8"))
    assert doc["version"] == version and doc["build"] == build
    assert doc["url"] == f"{BASE}StemSplitter-{version}-x64.msi"
    assert re.fullmatch(r"[0-9a-f]{64}", doc["sha256"]) and doc["size"] > 0


DOWNLOADS = {"arm64": "StemSplitter-1.1.0-arm64.dmg", "x64": "StemSplitter-1.1.0-x64.dmg", "win-x64": MSI_NAME,
             "linux-x64": APPIMAGE_NAME}
FEEDS = ["appcast-osx-arm64.xml", "appcast-osx-x64.xml", "latest-win-x64.json", "latest-linux-x64.json"]
# What ships from 1.2.0 (I3): every language in languages.json (None renders and checks them all). L4 shipped ["en"].
SHIPPED = None


@pytest.fixture
def staged(tmp_path):
    up = tmp_path / "upload"
    up.mkdir()
    for i, name in enumerate(DOWNLOADS.values()):
        (up / name).write_bytes(bytes([i]) * (1000 + i))
    for name in FEEDS:
        (up / name).write_text("feed", encoding="utf-8")
    for img in rs.page_files(rs.load_languages(rs.I18N_DIR)[1]):
        shutil.copy(REPO / "deploy" / img, up / img)
    (up / "guide").mkdir()
    for rel in rs.guide_files(REPO / "deploy"):
        shutil.copy(REPO / "deploy" / rel, up / rel)
    shutil.copy(REPO / "deploy" / "web.config", up / "web.config")
    stamp_into(up, rs.I18N_DIR, SHIPPED)
    return up


TEMPLATE = (REPO / "deploy" / "index.html").read_text(encoding="utf-8")


def stamp_into(up: Path, i18n: Path, only: list[str] | None = None) -> None:
    pages = rs.stamp_site(TEMPLATE, i18n=i18n, base_url=BASE, upload=up, version="1.1.0", build="3", min_macos="14.2",
                          downloads=DOWNLOADS, only=only)
    for rel, html in pages.items():
        (up / rel).parent.mkdir(parents=True, exist_ok=True)
        (up / rel).write_text(html, encoding="utf-8")


def test_the_real_page_template_stamps_every_download_and_passes(staged):
    html = (staged / "index.html").read_text(encoding="utf-8")
    for name in DOWNLOADS.values():
        assert f'href="{name}"' in html
    assert hashlib.sha256((staged / MSI_NAME).read_bytes()).hexdigest() in html
    assert "winget install --id Gyan.FFmpeg -e" in html and "Run anyway" in html
    assert "on your Mac" not in html  # the model note and the features speak to every system
    assert f"chmod +x {APPIMAGE_NAME}" in html and "--appimage-extract-and-run" in html and "sudo apt install ffmpeg" in html
    assert 'id="card-linux-x64"' in html and '["linux-x64"]' in html  # a card, and the script marks it on Linux
    assert 'id="help-linux"' in html and 'os = "linux"' in html  # and opens the Linux install steps there
    assert "<svg" not in html  # the page explains itself in sentences, with no diagrams
    assert rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS, only=SHIPPED) == []


def test_a_template_placeholder_without_a_value_is_an_error(staged):
    with pytest.raises(ValueError, match="LINUX_X64_SHA"):
        rs.stamp_site(TEMPLATE, i18n=rs.I18N_DIR, base_url=BASE, upload=staged, version="1.1.0", build="3",
                      min_macos="14.2", downloads={k: v for k, v in DOWNLOADS.items() if k != "linux-x64"}, only=SHIPPED)


def test_a_page_that_lies_about_an_installer_is_refused(staged):
    (staged / MSI_NAME).write_bytes(b"other bytes")  # the MSI changed after the page was stamped
    problems = rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS, only=SHIPPED)
    assert any("bytes" in p for p in problems) and any("sha256-win-x64" in p for p in problems)


def test_the_folder_must_hold_exactly_the_release(staged):
    (staged / "latest-win-x64.json").unlink()
    assert any("missing" in p for p in rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS, only=SHIPPED))
    (staged / "latest-win-x64.json").write_text("feed", encoding="utf-8")
    (staged / "StemSplitter-1.0.0-x64.msi").write_bytes(b"old")
    assert any("unexpected" in p for p in rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS, only=SHIPPED))


def test_web_config_never_carries_comments_or_mime_maps(staged):
    (staged / "web.config").write_text('<configuration><system.webServer><staticContent><mimeMap fileExtension=".msi" '
                                       'mimeType="application/octet-stream" /></staticContent></system.webServer>'
                                       '</configuration>', encoding="utf-8")
    assert any("mimeMap" in p for p in rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS, only=SHIPPED))


def run_pack(*args):
    return subprocess.run([str(REPO / "native" / "build" / "pack-for-lymedeploy.sh"), *args],
                          capture_output=True, text=True, timeout=60, env={"PATH": "/usr/bin:/bin", "HOME": "/tmp"})


def test_pack_takes_a_fourth_number_to_republish_an_app_version_and_refuses_other_shapes(tmp_path):
    missing = str(tmp_path / "nothing")
    ok = run_pack("--version", "1.1.0", "--package-version", "1.1.0.1", "--upload", missing, "--out", str(tmp_path), "--dry-run")
    assert "does not exist" in ok.stderr and "package version" not in ok.stderr
    bad = run_pack("--version", "1.1.0", "--package-version", "1.1.1.1", "--upload", missing, "--dry-run")
    assert bad.returncode != 0 and "package version" in bad.stderr


# ---- the page's languages (deploy/i18n) ------------------------------------------------------------------------------
def test_the_english_catalog_has_exactly_the_keys_the_page_uses_and_notes_only_real_keys():
    assert rs.check_catalogs(rs.I18N_DIR, TEMPLATE, only=SHIPPED) == []
    english = rs.load_catalog(rs.I18N_DIR, "en")
    assert rs.template_keys(TEMPLATE) | {"languages.label"} == set(english)
    assert english["hero.pitch"].startswith("Practice along")  # the owner's US spelling


def test_the_english_page_is_the_old_page_word_for_word(staged, tmp_path):
    html = (staged / "index.html").read_text(encoding="utf-8")
    assert '<html lang="en">' in html
    # Six languages ship: the root page links the other five, each in its own folder.
    assert 'class="langs"' in html and html.count('<link rel="alternate" hreflang=') == 7
    assert sorted(d.name for d in staged.iterdir() if d.is_dir()) == ["de", "es", "fr", "guide", "ja", "zh-hans"]
    alone = rs.render_site(TEMPLATE, write_i18n(tmp_path / "i18n", [{"code": "en", "name": "English"}], {"en": english_tree()}),
                           BASE)["index.html"]
    assert '<html lang="en">' in alone and "hreflang" not in alone and 'class="langs"' not in alone  # one language: no switcher
    assert "Practice along with any song, stream or app. Split into drums, bass, vocals and other." in html
    # Two views behind a Live and File switch with no script: File is the one selected.
    assert '<input type="radio" name="shot" id="shot-file" checked>' in html and html.count(' name="shot" ') == 2
    assert html.count(" checked>") == 1 and 'src="screenshot-live.png"' in html
    # Live plays a silent loop with its still as the poster, and the still stays for reduced motion.
    assert 'poster="screenshot-live.png"' in html and '<source src="demo-live.mp4" type="video/mp4">' in html
    # File shows its screenshot in plain HTML, and the script puts the demo in its place.
    assert '<img class="still" src="screenshot.png"' in html and "demo-file.mp4" not in html
    assert html.count("<video autoplay muted loop playsinline") == 1 and "prefers-reduced-motion: reduce" in html
    assert ">Version 1.1.0 (build 3)<" in html.replace("· ", ">")  # the footer's version line
    assert '>Download (' in html and "{{" not in html and "i18n:" not in html


def write_i18n(folder: Path, languages: list[dict], catalogs: dict[str, dict]) -> Path:
    folder.mkdir(exist_ok=True)
    (folder / "languages.json").write_text(json.dumps({"default": "en", "languages": languages}), encoding="utf-8")
    for code, cat in catalogs.items():
        (folder / f"{code}.json").write_text(json.dumps(cat), encoding="utf-8")
    return folder


def english_tree() -> dict:
    return json.loads((rs.I18N_DIR / "en.json").read_text(encoding="utf-8"))


def restamp(staged: Path, i18n: Path) -> None:
    """Stamps the staged folder again for another language list, without the real list's language folders (the guide
    stays: it is the same for every list)."""
    for sub in [d for d in staged.iterdir() if d.is_dir() and d.name != rs.GUIDE_DIR]:
        shutil.rmtree(sub)
    keep = set(rs.page_images(rs.load_languages(i18n)[1]))
    for png in staged.glob("screenshot*.png"):
        if png.name not in keep:
            png.unlink()  # a screenshot only the real list's languages show
    stamp_into(staged, i18n)


def two_languages(tmp_path: Path, second: dict | None = None) -> Path:
    other = second if second is not None else english_tree()
    return write_i18n(tmp_path / "i18n", [{"code": "en", "name": "English"}, {"code": "zh-Hans", "name": "中文"}],
                      {"en": english_tree(), "zh-Hans": other})


def test_a_second_language_gets_its_own_folder_with_lang_hreflang_a_switcher_and_working_links(staged, tmp_path):
    i18n = two_languages(tmp_path)
    restamp(staged, i18n)
    root = (staged / "index.html").read_text(encoding="utf-8")
    zh = (staged / "zh-hans" / "index.html").read_text(encoding="utf-8")
    assert '<html lang="zh-Hans">' in zh and '<html lang="en">' in root
    for page in (root, zh):
        assert f'<link rel="alternate" hreflang="en" href="{BASE}">' in page
        assert f'<link rel="alternate" hreflang="zh-Hans" href="{BASE}zh-hans/">' in page
        assert f'<link rel="alternate" hreflang="x-default" href="{BASE}">' in page
    assert '<a href="zh-hans/" hreflang="zh-Hans" lang="zh-Hans">中文</a>' in root
    assert '<a href="../" hreflang="en" lang="en">English</a>' in zh and 'aria-current="page">中文</strong>' in zh
    assert 'src="../screenshot-zh-hans.png"' in zh and 'href="../icon.png"' in zh and f'href="../{MSI_NAME}"' in zh
    assert rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS, i18n=i18n) == []
    # With an English-only list a language folder is not part of the release.
    english_only = write_i18n(tmp_path / "en-only", [{"code": "en", "name": "English"}], {"en": english_tree()})
    assert any("subfolder zh-hans" in p
               for p in rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS, i18n=english_only))


def test_a_language_page_that_links_downloads_from_its_own_folder_is_refused(staged, tmp_path):
    i18n = two_languages(tmp_path)
    restamp(staged, i18n)
    zh = staged / "zh-hans" / "index.html"
    zh.write_text(zh.read_text(encoding="utf-8").replace(f'href="../{MSI_NAME}"', f'href="{MSI_NAME}"'), encoding="utf-8")
    problems = rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS, i18n=i18n)
    assert any("zh-hans/index.html link download-win-x64" in p for p in problems)


def test_a_key_missing_from_a_catalog_fails_loudly(tmp_path, staged):
    tree = english_tree()
    del tree["download"]["button"]
    i18n = write_i18n(tmp_path / "i18n", [{"code": "en", "name": "English"}], {"en": tree})
    with pytest.raises(ValueError, match="download.button"):
        stamp_into(staged, i18n)
    en = rs.Language("en", "English", "")
    with pytest.raises(ValueError, match="download.button"):
        rs.render_language(TEMPLATE, rs.load_catalog(i18n, "en"), lang=en, languages=[en])


def test_notes_are_at_keys_beside_their_key_and_never_rendered_and_copy_uses_name_placeholders(tmp_path, staged):
    tree = english_tree()
    assert tree["download"]["@button"].startswith("The download button")
    assert tree["download"]["button"] == "Download ({size})" and "{{" not in json.dumps(tree)
    html = (staged / "index.html").read_text(encoding="utf-8")
    assert "The download button" not in html and "{size}" not in html
    tree["hero"]["@gone"] = "a note beside nothing"
    tree["hero"]["pitch"] = "Version {{VERSION}}"
    problems = rs.check_catalogs(write_i18n(tmp_path / "i18n", [{"code": "en", "name": "English"}], {"en": tree}), TEMPLATE)
    assert any("hero.@gone" in p for p in problems) and any("write {name}" in p for p in problems)


def test_an_english_key_the_page_never_uses_is_reported(tmp_path):
    tree = english_tree()
    tree["hero"]["leftover"] = "Nobody shows this"
    i18n = write_i18n(tmp_path / "i18n", [{"code": "en", "name": "English"}], {"en": tree})
    assert any("hero.leftover" in p for p in rs.check_catalogs(i18n, TEMPLATE))


@pytest.mark.parametrize("change, says", [
    (lambda t: t["footer"].__setitem__("version", "Version {version}"), "footer.version"),          # lost {build}
    (lambda t: t["footer"].__setitem__("version", "Version {version} {build} {x}"), "footer.version"),
    (lambda t: t["model"].__setitem__("note", "No strong tag here."), "model.note"),                # lost <strong>
    (lambda t: t["hero"].__setitem__("pitch", "Two\nlines"), "hero.pitch"),                         # gained a line break
    (lambda t: t["hero"].pop("pitch"), "lacks: hero.pitch"),
    (lambda t: t.__setitem__("extra", "x"), "keys English does not"),
])
def test_a_translation_must_keep_englishs_keys_placeholders_tags_and_line_breaks(tmp_path, change, says):
    other = english_tree()
    change(other)
    problems = rs.check_catalogs(two_languages(tmp_path, other), TEMPLATE)
    assert any(says in p for p in problems), problems


def test_release_placeholders_survive_rendering_and_a_value_in_an_attribute_is_escaped(tmp_path):
    other = english_tree()
    other["screenshot"]["alt"] = 'La fenêtre "Stem Splitter" <b>'
    i18n = two_languages(tmp_path, other)
    _, langs = rs.load_languages(i18n)
    html = rs.render_language(TEMPLATE, rs.load_catalog(i18n, "zh-Hans"), lang=langs[1], languages=langs, base_url=BASE)
    assert 'alt="La fenêtre &quot;Stem Splitter&quot; &lt;b&gt;"' in html
    for p in ("{{VERSION}}", "{{BUILD}}", "{{MIN_MACOS}}", "{{ARM64_SIZE}}", "{{WIN_X64_SHA}}", "{{X64_FILE}}"):
        assert p in html
    assert "{{SIZE}}" not in html and "{{t:" not in html and "{{i18n:" not in html


def test_languages_picks_the_pages_to_render_and_must_name_the_default(tmp_path):
    i18n = two_languages(tmp_path)
    assert list(rs.render_site(TEMPLATE, i18n, BASE, only=["en"])) == ["index.html"]
    assert list(rs.render_site(TEMPLATE, i18n, BASE)) == ["index.html", "zh-hans/index.html"]
    with pytest.raises(ValueError, match="default"):
        rs.load_languages(i18n, ["zh-Hans"])
    with pytest.raises(ValueError, match="xx"):
        rs.load_languages(i18n, ["en", "xx"])


def test_a_language_left_out_of_this_release_may_have_drifted_but_a_rendered_one_may_not(tmp_path):
    other = english_tree()
    other["hero"].pop("pitch")                       # English gained a key since the translation
    other["footer"]["version"] = "Version {version}"  # and changed one
    i18n = two_languages(tmp_path, other)
    assert rs.check_catalogs(i18n, TEMPLATE, only=["en"]) == []
    assert len(rs.check_catalogs(i18n, TEMPLATE)) == 2
    with pytest.raises(ValueError, match="hero.pitch"):
        rs.render_site(TEMPLATE, i18n, BASE)


def test_more_than_one_language_needs_the_public_url_for_hreflang(tmp_path):
    with pytest.raises(ValueError, match="base-url"):
        rs.render_site(TEMPLATE, two_languages(tmp_path))


def test_every_language_ships_complete_with_its_own_page():
    langs = [lang.code for lang in rs.load_languages(rs.I18N_DIR)[1]]
    assert langs == ["en", "fr", "de", "es", "ja", "zh-Hans"]
    assert rs.check_catalogs(rs.I18N_DIR, TEMPLATE) == []  # no drift from English in any language


def served(staged: Path, tmp_path: Path, rel: str) -> Path:
    """A copy of a staged page as the site would serve it."""
    page = tmp_path / "served.html"
    shutil.copy(staged / rel, page)
    return page


@pytest.mark.parametrize("path, lang", [("", "en"), ("fr", "fr"), ("ja", "ja"), ("zh-hans", "zh-Hans")])
def test_a_served_language_page_says_its_language_and_links_the_staged_downloads(staged, tmp_path, path, lang):
    rel = f"{path}/index.html" if path else "index.html"
    page = served(staged, tmp_path, rel)
    assert f'<html lang="{lang}">' in page.read_text(encoding="utf-8")
    assert rs.check_served_page(page, staged, path=path, version="1.1.0", downloads=DOWNLOADS) == []


def test_a_served_page_with_the_wrong_language_or_a_stale_download_is_refused(staged, tmp_path):
    # The German page served at /fr/ (a misrouted folder) is not the French page.
    wrong = rs.check_served_page(served(staged, tmp_path, "de/index.html"), staged, path="fr", version="1.1.0",
                                 downloads=DOWNLOADS)
    assert any("expected 'fr'" in p for p in wrong)
    # A page from an earlier release links another MSI than the staged one.
    stale = served(staged, tmp_path, "es/index.html")
    (staged / MSI_NAME).write_bytes(b"a newer msi")
    problems = rs.check_served_page(stale, staged, path="es", version="1.1.0", downloads=DOWNLOADS)
    assert any("sha256-win-x64" in p for p in problems)
    # A page missing a language's hreflang link.
    page = served(staged, tmp_path, "ja/index.html")
    page.write_text(page.read_text(encoding="utf-8").replace('hreflang="de"', 'hreflang="xx"', 1), encoding="utf-8")
    assert any("hreflang" in p for p in rs.check_served_page(page, staged, path="ja", version="1.1.0",
                                                             downloads=DOWNLOADS))


def test_a_served_page_is_checked_against_the_languages_actually_staged(staged, tmp_path):
    shutil.rmtree(staged / "de")  # a release that leaves German out: the others must not expect a German link
    assert rs.check_served_page(served(staged, tmp_path, "fr/index.html"), staged, path="fr", version="1.1.0",
                                downloads=DOWNLOADS) != []  # this French page still links German
    assert any("no staged language" in p for p in rs.check_served_page(
        served(staged, tmp_path, "fr/index.html"), staged, path="de", version="1.1.0", downloads=DOWNLOADS))


def test_each_language_page_shows_the_app_in_its_own_language(staged):
    languages = rs.load_languages(rs.I18N_DIR)[1]
    assert rs.page_images(languages) == ["icon.png", "screenshot-live.png", "screenshot.png", "screenshot-fr.png",
                                         "screenshot-de.png", "screenshot-es.png", "screenshot-ja.png",
                                         "screenshot-zh-hans.png"]
    for lang in languages:
        rel = f"{lang.path}/index.html" if lang.path else "index.html"
        html = (staged / rel).read_text(encoding="utf-8")
        root = "../" if lang.path else ""
        assert f'<img class="still" src="{root}{lang.screenshot}"' in html
        assert f'<img class="still" src="{root}screenshot-live.png"' in html
        png = REPO / "deploy" / lang.screenshot
        assert png.read_bytes()[:8] == b"\x89PNG\r\n\x1a\n" and png.stat().st_size < 1_000_000
        assert png.read_bytes()[16:24] == (2400).to_bytes(4, "big") + (1500).to_bytes(4, "big")  # 2400x1500, like before


def test_a_language_page_with_the_english_screenshot_or_a_missing_screenshot_is_refused(staged):
    de = staged / "de" / "index.html"
    de.write_text(de.read_text(encoding="utf-8").replace("../screenshot-de.png", "../screenshot.png"), encoding="utf-8")
    problems = rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS)
    assert any("de/index.html does not show screenshot-de.png" in p for p in problems)
    (staged / "screenshot-ja.png").unlink()
    assert any("screenshot-ja.png" in p and "missing" in p
               for p in rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS))


def test_an_english_only_release_stages_only_the_english_screenshot(tmp_path):
    out = subprocess.run([sys.executable, "-I", str(REPO / "native" / "build" / "release_staging.py"), "images",
                          "--languages", "en"], capture_output=True, text=True, check=True).stdout.split()
    assert out == ["icon.png", "screenshot-live.png", "screenshot.png", "demo-live.mp4", "demo-window.js",
                   "demo-window.css"]


def test_the_live_clip_is_a_small_silent_mp4_and_a_missing_or_fake_one_is_refused(staged):
    for clip in rs.PAGE_CLIPS:
        data = (REPO / "deploy" / clip).read_bytes()
        assert data[4:8] == b"ftyp" and len(data) < 1_500_000
        assert b"soun" not in data[:data.find(b"mdat")] if b"mdat" in data else True  # no audio track
    (staged / "demo-live.mp4").write_bytes(b"\x89PNG\r\n\x1a\n" + bytes(2000))
    assert "demo-live.mp4 is not a real MP4" in rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS)
    (staged / "demo-live.mp4").unlink()
    assert any("demo-live.mp4" in p and "missing" in p
               for p in rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS))


def test_every_page_loads_the_demo_by_the_version_of_its_bytes(staged):
    for rel, root in (("index.html", ""), ("ja/index.html", "../")):
        html = (staged / rel).read_text(encoding="utf-8")
        for name in ("demo-window.js", "demo-window.css"):
            version = hashlib.sha256((staged / name).read_bytes()).hexdigest()[:12]
            assert f'"{root}{name}?v={version}"' in html
    # A demo that changed after the page was stamped would be served stale from the edge.
    with open(staged / "demo-window.js", "a", encoding="utf-8") as f:
        f.write("// newer\n")
    problems = staged_problems(staged)
    assert any("ja/index.html does not load demo-window.js" in p for p in problems)
    assert not any("demo-window.css" in p for p in problems)
    (staged / "demo-window.css").write_text("<html>404</html>", encoding="utf-8")
    assert any("demo-window.css is not what" in p for p in staged_problems(staged))


def test_the_deploy_checks_and_purges_every_file_the_pages_show():
    text = (REPO / "deploy" / "deploy.yaml").read_text(encoding="utf-8")
    for name in rs.page_files(rs.load_languages(rs.I18N_DIR)[1]):
        assert name == "icon.png" or f"url: {BASE}{name}\n" in text, name
        for host in ("www.iadev.net", "iadev.net"):
            assert f'"https://{host}/stem-splitter/{name}"' in text, name


# ---- the user guide (deploy/guide) -----------------------------------------------------------------------------------
def staged_problems(staged):
    return rs.check_staged(staged, version="1.1.0", downloads=DOWNLOADS, feeds=FEEDS, only=SHIPPED)


def test_the_guide_is_staged_with_exactly_the_pictures_it_shows_and_every_page_links_it(staged):
    files = rs.guide_files(REPO / "deploy")
    assert files[0] == "guide/index.html" and len(files) > 5
    for rel in files[1:]:
        png = REPO / "deploy" / rel
        assert png.read_bytes()[:8] == b"\x89PNG\r\n\x1a\n" and png.stat().st_size < 400_000
    guide = (staged / "guide" / "index.html").read_text(encoding="utf-8")
    assert '<html lang="en">' in guide and 'href="../"' in guide and "{{" not in guide
    assert "github.com/mikejoseph23/stem-splitter/issues" in guide  # where a reader reports a problem
    assert 'href="guide/"' in (staged / "index.html").read_text(encoding="utf-8")
    assert 'href="../guide/"' in (staged / "fr" / "index.html").read_text(encoding="utf-8")  # one guide, every language
    assert staged_problems(staged) == []


def test_a_guide_with_a_missing_stray_or_fake_picture_or_no_page_is_refused(staged):
    shown = rs.guide_files(REPO / "deploy")[1]
    (staged / shown).rename(staged / "guide" / "draft.png")
    problems = staged_problems(staged)
    assert any("which is not staged" in p for p in problems) and "guide/draft.png is not shown by the guide" in problems
    (staged / "guide" / "draft.png").unlink()
    (staged / shown).write_bytes(b"GIF89a" + bytes(2000))
    assert f"{shown} is not a real PNG" in staged_problems(staged)
    shutil.rmtree(staged / "guide")
    assert any("missing" in p and "guide" in p for p in staged_problems(staged))


def test_a_page_that_does_not_link_the_guide_is_refused(staged):
    page = staged / "index.html"
    page.write_text(page.read_text(encoding="utf-8").replace('href="guide/"', 'href="#"'), encoding="utf-8")
    assert any("index.html does not link the guide" in p for p in staged_problems(staged))


def test_the_guide_command_lists_what_staging_copies():
    out = subprocess.run([sys.executable, "-I", str(REPO / "native" / "build" / "release_staging.py"), "guide"],
                         capture_output=True, text=True, check=True).stdout.split()
    assert out == rs.guide_files(REPO / "deploy") and out[0] == "guide/index.html"
