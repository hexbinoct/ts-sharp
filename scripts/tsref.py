"""Shared helpers for ts-sharp scripts: locate the repository and the reference TypeScript checkout.

Reference resolution order (same as tests/TsSharp.Baselines ReferenceLocator):
  1. an explicit --reference path;
  2. <repo>/external/TypeScript;
  3. <main checkout>/external/TypeScript, where the main checkout is the parent of
     `git rev-parse --path-format=absolute --git-common-dir` (so git worktrees, which do not
     contain the git-ignored external/ folder, find the main checkout's copy).
"""
import pathlib
import subprocess

REPO = pathlib.Path(__file__).resolve().parent.parent


def _is_reference(path: pathlib.Path) -> bool:
    return (path / "tsc" / "go.mod").is_file()


def find_reference(explicit: str | None = None) -> pathlib.Path:
    if explicit:
        p = pathlib.Path(explicit).resolve()
        if not _is_reference(p):
            raise SystemExit(f"--reference {p} does not look like a TypeScript checkout (no tsc/go.mod)")
        return p
    local = REPO / "external" / "TypeScript"
    if _is_reference(local):
        return local
    try:
        common = subprocess.run(
            ["git", "-C", str(REPO), "rev-parse", "--path-format=absolute", "--git-common-dir"],
            capture_output=True, text=True, check=True).stdout.strip()
    except (OSError, subprocess.CalledProcessError) as e:
        raise SystemExit(f"cannot locate the reference checkout: {e}")
    main = pathlib.Path(common).resolve().parent / "external" / "TypeScript"
    if _is_reference(main):
        return main
    raise SystemExit(f"reference checkout not found at {local} or {main}; run scripts/fetch_reference.py")
