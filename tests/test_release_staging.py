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
    stamp_into(up, rs.I18N_DIR)
    return up


TEMPLATE = (REPO / "deploy" / "index.html").read_text(encoding="utf-8")


def stamp_into(up: Path, i18n: Path) -> None:
    pages = rs.stamp_site(TEMPLATE, i18n=i18n, base_url=BASE, upload=up, version="1.1.0", build="3", min_macos="14.2",
                          downloads=DOWNLOADS)
    for rel, html in pages.items():
        (up / rel).parent.mkdir(parents=True, exist_ok=True)
        (up / rel).write_text(html, encoding="utf-8")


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
        rs.stamp_site(TEMPLATE, i18n=rs.I18N_DIR, base_url=BASE, upload=staged, version="1.1.0", build="3",
                      min_macos="14.2", downloads={k: v for k, v in DOWNLOADS.items() if k != "win-x64"})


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


# ---- the page's languages (deploy/i18n) ------------------------------------------------------------------------------
def test_the_english_catalog_has_exactly_the_keys_the_page_uses_and_notes_only_real_keys():
    assert rs.check_catalogs(rs.I18N_DIR, TEMPLATE) == []
    english = rs.load_catalog(rs.I18N_DIR, "en")
    assert rs.template_keys(TEMPLATE) | {"languages.label"} == set(english)
    assert english["hero.pitch"].startswith("Practice along")  # the owner's US spelling


def test_the_english_page_is_the_old_page_word_for_word(staged, tmp_path):
    html = (staged / "index.html").read_text(encoding="utf-8")
    _, languages = rs.load_languages(rs.I18N_DIR)
    assert '<html lang="en">' in html and 'class="langs"' in html
    for other in languages[1:]:  # the real list: every further language is linked and has its own folder
        assert f'hreflang="{other.code}" href="{BASE}{other.path}/"' in html
        assert f'<html lang="{other.code}">' in (staged / other.path / "index.html").read_text(encoding="utf-8")
    alone = rs.render_site(TEMPLATE, write_i18n(tmp_path / "i18n", [{"code": "en", "name": "English"}], {"en": english_tree()}),
                           BASE)["index.html"]
    assert '<html lang="en">' in alone and "hreflang" not in alone and 'class="langs"' not in alone  # one language: no switcher
    assert "Practice along with any song by splitting it into drums, bass, vocals and other." in html
    assert 'Split so far,<tspan x="204" dy="14">staying ahead</tspan>' in html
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
    """Stamps the staged folder again for another language list, without the real list's language folders."""
    for sub in [d for d in staged.iterdir() if d.is_dir()]:
        shutil.rmtree(sub)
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
    assert 'src="../screenshot.png"' in zh and 'href="../icon.png"' in zh and f'href="../{MSI_NAME}"' in zh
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
    (lambda t: t["hero"].__setitem__("version", "Version {version}"), "hero.version"),              # lost {build}
    (lambda t: t["hero"].__setitem__("version", "Version {version} {build} {min_macos} {x}"), "hero.version"),
    (lambda t: t["modes"]["file"].__setitem__("body", "No strong tag here."), "modes.file.body"),   # lost <strong>
    (lambda t: t["modes"]["file"]["figure"].__setitem__("ahead", "One line"), "figure.ahead"),     # lost the break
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


def test_more_than_one_language_needs_the_public_url_for_hreflang(tmp_path):
    with pytest.raises(ValueError, match="base-url"):
        rs.render_site(TEMPLATE, two_languages(tmp_path))
