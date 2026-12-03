"""The remote-lane lock (native/build/lane-lock.sh): one holder per machine, a second run waits its turn, a dead holder's
lock is taken over, and a script nested inside a holder does not wait for itself."""

import subprocess
import time
from pathlib import Path

LOCK = Path(__file__).resolve().parents[1] / "native" / "build" / "lane-lock.sh"


def run(lock_dir, body, *, wait=None, env_extra=None):
    env = {"PATH": "/usr/bin:/bin", "HOME": str(lock_dir), "STEM_LANE_LOCK_DIR": str(lock_dir / "locks"), "STEM_LANE_LOCK_POLL": "1"}
    if wait is not None:
        env["STEM_LANE_LOCK_WAIT"] = str(wait)
    env.update(env_extra or {})
    return subprocess.Popen(["bash", "-c", f"source '{LOCK}'; {body}"], env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)


def test_a_second_run_waits_until_the_first_one_exits(tmp_path):
    first = run(tmp_path, "lane_lock u@h first; echo held; sleep 4")
    assert first.stdout.readline().strip() == "held"
    started = time.monotonic()
    second = run(tmp_path, "lane_lock u@h second; echo got-it")
    out, err = second.communicate(timeout=60)
    assert out.strip() == "got-it"
    assert time.monotonic() - started >= 2, "the second run did not wait"
    assert "waiting" in err and "first" in err
    first.communicate()
    assert not list((tmp_path / "locks").iterdir()), "the lock is released at exit"


def test_it_gives_up_with_75_when_the_machine_stays_busy(tmp_path):
    first = run(tmp_path, "lane_lock u@h first; echo held; sleep 8")
    assert first.stdout.readline().strip() == "held"
    second = run(tmp_path, "lane_lock u@h second || exit $?; echo got-it", wait=2)
    second.communicate(timeout=60)
    assert second.returncode == 75
    first.kill()
    first.wait()


def test_a_dead_holders_lock_is_taken_over(tmp_path):
    lock = tmp_path / "locks" / "u_h.lock"
    lock.mkdir(parents=True)
    (lock / "owner").write_text("999999\nolder run\n")
    out, err = run(tmp_path, "lane_lock u@h me; echo got-it").communicate(timeout=60)
    assert out.strip() == "got-it" and "taking over" in err


def test_different_machines_do_not_block_each_other(tmp_path):
    first = run(tmp_path, "lane_lock u@beast first; echo held; sleep 3")
    assert first.stdout.readline().strip() == "held"
    out, _ = run(tmp_path, "lane_lock u@devbox second; echo got-it").communicate(timeout=60)
    assert out.strip() == "got-it"
    first.communicate()


def test_a_script_started_by_the_holder_does_not_wait_for_it(tmp_path):
    body = f"lane_lock u@h outer; bash -c \"source '{LOCK}'; lane_lock u@h inner && echo nested-ok\""
    out, _ = run(tmp_path, body).communicate(timeout=30)
    assert out.strip() == "nested-ok"
