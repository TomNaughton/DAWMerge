"""Exercise the installed desktop window and the framed worker in a fresh package."""
from concurrent.futures import ThreadPoolExecutor
import gzip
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
    def window(_):
        subprocess.run([exe, "--window-check"], cwd=temp, timeout=90, check=True)

    with ThreadPoolExecutor(max_workers=2) as pool:
        list(pool.map(window, range(2)))
    assert subprocess.run([exe, "chrome-extension://invalid/"], timeout=30).returncode == 1
    check_containers(exe, origin, temp)
    stress = "--stress" in sys.argv[2:]
    workloads = (10, 100, 250, 1000, 10000) if stress else (250,)
    results = []
    for count in workloads:
        results.append(exercise(exe, origin, temp, count, 5 if stress else 1))
    return results


def check_containers(exe, origin, temp):
    """Exercise the packaged XML adapters, including a path longer than 260 characters."""
    root = temp / ("Studio session 01 " * 5 + "mix") / ("Session " * 10 + "B") / ("Draft " * 13 + "C")
    root.mkdir(parents=True)
    for extension in ("als", "dawproject"):
        inputs = []
        for side, volume in enumerate(("0.75", "0.2", "0.3")):
            path = root / f"Percussion 音楽 version {side}.{extension}"
            if extension == "als":
                xml = ('<Ableton MajorVersion="5" MinorVersion="12.0.0" Creator="Ableton Live 12.0.2">'
                       '<LiveSet><Tracks><AudioTrack Id="1"><Name><EffectiveName Value="Drums"/></Name>'
                       f'<DeviceChain><Mixer><Volume><Manual Value="{volume}"/></Volume></Mixer>'
                       '</DeviceChain></AudioTrack></Tracks></LiveSet></Ableton>')
                path.write_bytes(gzip.compress(xml.encode(), mtime=0))
            else:
                with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as archive:
                    archive.writestr("metadata.xml", "<MetaData/>")
                    archive.writestr("project.xml", '<Project version="1.0"><Structure>'
                                     '<Track id="t1" name="Drums" contentType="audio">'
                                     '<Channel id="c1" role="regular" audioChannels="2">'
                                     f'<Volume unit="linear" value="{volume}"/></Channel>'
                                     '</Track></Structure></Project>')
            inputs.append(path)
        originals = [p.read_bytes() for p in inputs]
        request = frame(dict(action="review", paths=list(map(str, inputs))))
        def send(data):
            return list(messages(subprocess.run([exe, origin], cwd=temp, input=data,
                                                stdout=subprocess.PIPE, check=True, timeout=60).stdout))
        review, = send(request)
        conflict, = review["conflicts"]
        for choice, expected in (("ours", 1), ("theirs", 2)):
            output = root / f"Combined {choice}.{extension}"
            repeated, saved = send(request + frame(dict(action="save", output=str(output),
                                                      choices={conflict["id"]: choice})))
            assert repeated["conflicts"] == review["conflicts"]
            if extension == "als":
                assert gzip.decompress(output.read_bytes()) == gzip.decompress(originals[expected])
            else:
                with zipfile.ZipFile(output) as actual, zipfile.ZipFile(inputs[expected]) as wanted:
                    assert actual.namelist() == wanted.namelist()
                    for entry in wanted.namelist():
                        assert actual.read(entry) == wanted.read(entry)
            assert [p.read_bytes() for p in inputs] == originals
        # A one-sided edit must bypass container re-encoding altogether.
        unchanged = frame(dict(action="review", paths=[str(inputs[i]) for i in (0, 0, 2)]))
        copy = root / f"Unchanged.{extension}"
        clean, saved = send(unchanged + frame(dict(action="save", output=str(copy), choices={})))
        assert not clean["conflicts"] and copy.read_bytes() == originals[2]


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
        temp = Path(directory).resolve()
        if archive.suffix == ".zip":
            with zipfile.ZipFile(archive) as package:
                package.extractall(temp)
        else:
            subprocess.run(["tar", "-xzf", archive, "-C", temp], check=True)
        results = smoke(temp / rid, temp)
        report = json.dumps(dict(rid=rid, platform=platform.platform(), results=results))
        destination = archive.parent / (rid + "-qualification.json")
        pending = destination.with_suffix(".tmp")
        pending.write_text(report + "\n", encoding="utf-8")
        pending.replace(destination)
        print(report)
