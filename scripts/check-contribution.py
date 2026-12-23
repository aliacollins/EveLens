"""Check a fork's Git metadata from the trusted base, without checking out the fork."""
import re
import subprocess
import sys


def git(*args):
    return subprocess.check_output(["git", "--no-replace-objects", *args])


def allowed(path, change, mode):
    if mode != b"100644" or change not in (b"A", b"M"):
        return False
    if path == "CHANGELOG.md":
        return change == b"M"
    parts = path.split("/")
    if any(
        not re.fullmatch(r"[A-Za-z0-9_][A-Za-z0-9_.-]*", p)
        or p.endswith(".")
        or p.lower() in ("bin", "obj", "testresults", "architecture")
        for p in parts
    ):
        return False
    if path.startswith("src/"):
        return path.endswith((".cs", ".axaml"))
    # Tests may be added in separate files. Existing tests and their infrastructure
    # are maintained in the base repository, including this check.
    return (
        path.startswith("tests/EveLens.Tests/")
        and path.endswith(".cs")
        and change == b"A"
    )


def check(base, head):
    if not all(re.fullmatch(r"[0-9a-f]{40}", ref) for ref in (base, head)):
        raise ValueError("Expected full Git commit IDs")
    ancestor = git("merge-base", base, head).decode("ascii").strip()
    raw = git("diff", "--raw", "-z", "--no-abbrev", "--no-renames",
              "--no-ext-diff", "--no-textconv", ancestor, head, "--")
    if not raw or not raw.endswith(b"\0"):
        raise ValueError("Expected a nonempty Git diff")
    rows = raw[:-1].split(b"\0")
    if len(rows) % 2:
        raise ValueError("Incomplete diff")
    existing = {p.decode("utf-8").casefold() for p in
                git("ls-tree", "-r", "--name-only", "-z", base).split(b"\0")}
    rejected = 0
    for i in range(0, len(rows), 2):
        _, mode, _, _, change = rows[i].split()
        path = rows[i+1].decode("utf-8")
        if not allowed(path, change, mode) or (change == b"A" and path.casefold() in existing):
            # Avoid rendering attacker-supplied filenames as runner commands.
            print("Protected change", ascii(path))
            rejected += 1
        existing.add(path.casefold())
    if rejected:
        raise SystemExit(f"{rejected} protected change(s). See CONTRIBUTING.md.")
    print(f"File scope passed for {head}. Code review and testing are still required.")


if __name__ == "__main__":
    check(*sys.argv[1:])
