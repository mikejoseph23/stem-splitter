"""The reference template filler (scripts/fill_template.py) against the committed model-template golden files."""

import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))

import fill_template  # noqa: E402

GOLDEN = ROOT / "native" / "golden" / "model-template"


def test_the_golden_files_are_what_the_generator_writes():
    result = subprocess.run([sys.executable, "-I", str(ROOT / "scripts" / "make_golden_template.py"), "--check"],
                            capture_output=True, text=True)
    assert result.returncode == 0, result.stderr


def test_the_reference_fill_gives_the_expected_tree_hash(tmp_path):
    mapping = json.loads((GOLDEN / "mapping.json").read_text())
    package = fill_template.fill(GOLDEN / "template.zip", mapping, GOLDEN / "checkpoint.th", tmp_path)
    expected = json.loads((GOLDEN / "expected.json").read_text())
    assert fill_template.tree_sha256(package) == expected["tree_sha256"]


def test_a_template_region_that_is_not_zero_is_refused(tmp_path):
    mapping = json.loads((GOLDEN / "mapping.json").read_text())
    region = mapping["regions"][0]
    region["offset"] = 64  # the first blob's metadata record (its 0xDEADBEEF sentinel), not zero
    try:
        fill_template.fill(GOLDEN / "template.zip", mapping, GOLDEN / "checkpoint.th", tmp_path)
    except ValueError as e:
        assert "not zero" in str(e)
    else:
        raise AssertionError("the fill should have refused a region that is not zero in the template")
