"""Exercise the installed desktop window and the framed worker in a fresh package."""
import hashlib
import json
import math
from pathlib import Path
import platform
import statistics
import struct
import subprocess
import sys
import tempfile
import time
import zipfile


def frame(message):
    payload = json.dumps(message).encode()
    return struct.pack("=I", len(payload)) + payload


def messages(payload):
    parts = []
    while payload:
        size, = struct.unpack("=I", payload[:4])
        assert 0 < size < 1024 * 1024
        chunk = json.loads(payload[4:4 + size])
        payload = payload[4 + size:]
        parts.append(chunk["chunk"])
        if chunk["end"]:
            result = json.loads("".join(parts))
            assert "error" not in result, result.get("error")
            yield result["data"]
            parts.clear()
    assert not parts


def smoke(root, temp):
    assert not (root / "ui").exists()
    origin = "chrome-extension://ceomdflcpkjhjldacmmhfaplglodeikb/"
    if sys.platform == "darwin":
        assert (root / "DAWMerge.app/Contents/Info.plist").is_file()
        root = root / "DAWMerge.app/Contents/MacOS"
    exe = root / ("DAWMerge.Desktop.exe" if sys.platform == "win32" else "DAWMerge.Desktop")
    subprocess.run([exe, "--window-check"], cwd=temp, timeout=60, check=True)
    assert subprocess.run([exe, "chrome-extension://invalid/"], timeout=30).returncode == 1
    stress = "--stress" in sys.argv[2:]
    workloads = (10, 100, 250, 1000, 10000) if stress else (250,)
    results = []
    for count in workloads:
        results.append(exercise(exe, origin, temp, count, 5 if stress else 1))
    return results


def exercise(exe, origin, temp, count, repetitions):
    paths = []
    for side, volume in enumerate(("0.75", "0.2", "0.3")):
        path = temp / f"音楽 take {side}.rpp"
        tracks = "".join(
            f'  <TRACK {{00000000-0000-0000-0000-{i:012}}}\n    NAME "Track {i}"\n'
            f'    VOLPAN {volume} -0.25 1 -1\n  >\n' for i in range(1, count + 1))
        path.write_bytes(('<REAPER_PROJECT 0.1 "7.0/win64" 1700000000\n' + tracks + '>\n').encode())
        paths.append(str(path))
    originals = [Path(p).read_bytes() for p in paths]
    review = frame(dict(action="review", paths=paths))

    def send(payload):
        return list(messages(subprocess.run([exe, origin], cwd=temp, input=payload,
                                            stdout=subprocess.PIPE, check=True, timeout=300).stdout))

    start, first = send(frame(dict(action="start")) + review)
    assert start["version"] and start["tools"] and start["operations"]
    choices = {item["id"]: "theirs" for item in first["conflicts"]}
    assert len(choices) == count == len(first["conflicts"])
    elapsed = []
    for run in range(repetitions):
        output = temp / f"combined {count}-{run}.rpp"
        started = time.perf_counter()
        second, saved = send(review + frame(dict(action="save", choices=choices, output=str(output))))
        elapsed.append(round(time.perf_counter() - started, 3))
        assert second["conflicts"] == first["conflicts"]
        assert output.read_bytes() == originals[-1]
        assert [Path(p).read_bytes() for p in paths] == originals
    return dict(version=start["version"], conflicts=count, input_bytes=list(map(len, originals)),
                ids_sha256=hashlib.sha256(json.dumps(sorted(choices)).encode()).hexdigest(),
                output_sha256=hashlib.sha256(originals[-1]).hexdigest(), review_save_seconds=elapsed,
                median=statistics.median(elapsed), p95=sorted(elapsed)[math.ceil(.95 * len(elapsed)) - 1])


if __name__ == "__main__":
    rid = sys.argv[1]
    archive = Path("artifacts/desktop") / (rid + ("-standalone.zip" if rid.startswith("win-") else "-standalone.tar.gz"))
    with tempfile.TemporaryDirectory() as directory:
        temp = Path(directory)
        if archive.suffix == ".zip":
            with zipfile.ZipFile(archive) as package:
                package.extractall(temp)
        else:
            subprocess.run(["tar", "-xzf", archive, "-C", temp], check=True)
        results = smoke(temp / rid, temp)
        print(json.dumps(dict(rid=rid, platform=platform.platform(), results=results)))
