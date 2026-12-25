#!/usr/bin/env python3
"""Turn-taking for several people or agents who work on one machine (Linux and macOS).

    python3 scripts/turns.py work  CMD...   builds and tests: a few at a time, never while a measurement runs
    python3 scripts/turns.py bench CMD...   measurements: waits until nothing else runs, then runs alone

Take the lock once for each step, not around a whole script: a work step should need 5 minutes at most, a bench step 10. A bench that
waits keeps new work out, but not for longer than TURNS_CLOSED seconds (360) at a time, so one long job cannot stop everybody.
Used inside a command that already has the lock, it just runs the command. `bench` inside `work` is refused.

TURNS_DIR: where the lock files are (default: a folder in the temporary directory). TURNS_SLOTS: how many work commands at a time
(default: a quarter of the logical processors, at least 2). The exit code is that of the command.
"""
import fcntl
import os
import subprocess
import sys
import tempfile
import time
from pathlib import Path

CLOSED = float(os.environ.get("TURNS_CLOSED", 360))
OPEN = float(os.environ.get("TURNS_OPEN", 15))


def lock(file, kind: int, seconds: float | None = None) -> bool:
    """Waits for the lock, at most this long. The files are not inherited by the command, so nothing it leaves behind holds a lock."""
    if seconds is None:
        fcntl.flock(file, kind)
        return True
    end = time.monotonic() + seconds
    while True:
        try:
            fcntl.flock(file, kind | fcntl.LOCK_NB)
            return True
        except BlockingIOError:
            if time.monotonic() >= end:
                return False
            time.sleep(0.1)


def main() -> int:
    if len(sys.argv) < 3 or sys.argv[1] not in ("work", "bench"):
        print(__doc__, file=sys.stderr)
        return 2
    mode, command = sys.argv[1], sys.argv[2:]
    held = os.environ.get("TURNS_HELD")
    if held:
        if mode == "bench" and held == "work":
            print("turns: a bench inside of work would not run alone", file=sys.stderr)
            return 2
        return subprocess.run(command).returncode

    folder = Path(os.environ.get("TURNS_DIR") or Path(tempfile.gettempdir()) / "ts-sharp-turns")
    folder.mkdir(parents=True, exist_ok=True)
    slots = int(os.environ.get("TURNS_SLOTS") or max(2, (os.cpu_count() or 4) // 4))
    door, machine = open(folder / "door", "w"), open(folder / "machine", "w")
    queue = open(folder / (mode + "-queue"), "w")
    lock(queue, fcntl.LOCK_EX)  # one at a time, more or less in the order of arrival
    slot = None
    if mode == "bench":
        while True:
            lock(door, fcntl.LOCK_EX)
            if lock(machine, fcntl.LOCK_EX, CLOSED):
                break
            fcntl.flock(door, fcntl.LOCK_UN)
            time.sleep(OPEN)
        fcntl.flock(queue, fcntl.LOCK_UN)
    else:
        files = [open(folder / f"slot{i}", "w") for i in range(slots)]
        while slot is None:
            slot = next((f for f in files if lock(f, fcntl.LOCK_EX, 0)), None)
            if slot is None:
                time.sleep(0.5)
        fcntl.flock(queue, fcntl.LOCK_UN)
        lock(door, fcntl.LOCK_EX)
        lock(machine, fcntl.LOCK_SH)
        fcntl.flock(door, fcntl.LOCK_UN)

    environment = {**os.environ, "TURNS_HELD": mode}
    if mode == "work":  # no build servers that go on after the command
        environment |= {"MSBUILDDISABLENODEREUSE": "1", "DOTNET_CLI_USE_MSBUILD_SERVER": "0", "UseSharedCompilation": "false"}
    code = subprocess.run(command, env=environment).returncode
    return code if code >= 0 else 128 - code


if __name__ == "__main__":
    sys.exit(main())
