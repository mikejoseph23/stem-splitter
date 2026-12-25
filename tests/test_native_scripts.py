"""Which build scripts mark a release. Only a release moves the songs of older versions by itself."""

from pathlib import Path

BUILD = Path(__file__).resolve().parent.parent / "native"
MARK = "StemReleaseBuild"


def test_only_the_packaging_scripts_make_a_release():
    marked = {p.relative_to(BUILD).as_posix() for p in [*BUILD.glob("*.sh"), *(BUILD / "build").rglob("*.sh")] if MARK in p.read_text()}
    assert marked == {"build/make-app.sh", "build/windows/build-msi.sh", "build/linux/build-appimage.sh"}


def test_an_app_bundle_is_a_release_only_when_asked():
    lines = [line for line in (BUILD / "build" / "make-app.sh").read_text().splitlines() if f"-p:{MARK}=" in line]
    assert len(lines) == 1 and f'-p:{MARK}="$([[ "$release" == 1 ]] && echo true)"' in lines[0]


def test_nothing_else_in_the_build_turns_it_on():
    props = (BUILD / "Directory.Build.props").read_text()
    assert f"<{MARK}>" not in props and f"'$({MARK})' == 'true'" in props
