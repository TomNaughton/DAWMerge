"""Require matching native conflict sets and merged outputs across all release targets."""
import json
from pathlib import Path
import sys


def evidence(report, rid):
    if report["rid"] != rid:
        raise ValueError(f"Wrong runtime in {rid} report")
    rows = report["results"]
    counts = [row["conflicts"] for row in rows]
    if counts not in ([250], [10, 100, 250, 1000, 10000]):
        raise ValueError(f"Incomplete workloads on {rid}: {counts}")
    repeats = 1 if len(rows) == 1 else 5
    for row in rows:
        if len(row["review_save_seconds"]) != repeats:
            raise ValueError(f"Missing trial on {rid}")
    return [(r["version"], r["conflicts"], r["ids_sha256"], r["output_sha256"]) for r in rows]


if __name__ == "__main__":
    expected = None
    for target in ("win-x64", "linux-x64", "osx-arm64", "osx-x64"):
        path = Path(sys.argv[1]) / (target + "-qualification.json")
        actual = evidence(json.loads(path.read_text(encoding="utf-8")), target)
        if expected is not None and actual != expected:
            raise SystemExit(f"Review or saved output on {target} differs from win-x64")
        expected = actual
        print(target, "passed", [row[1] for row in actual])
