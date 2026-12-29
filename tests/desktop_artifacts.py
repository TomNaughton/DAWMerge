"""Inspect portable archives on any build host, then inventory local test packages."""
import hashlib
from pathlib import Path
import plistlib
import struct
import tarfile
import xml.etree.ElementTree as ET
import zipfile


ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "artifacts/desktop"
VERSION = ET.parse(ROOT / "Directory.Build.props").findtext(".//Version")


def inspect(rid):
    name = rid + "-standalone"
    binary = "DAWMerge.Desktop"
    if rid == "win-x64":
        archive = OUT / (name + ".zip")
        binary += ".exe"
        with zipfile.ZipFile(archive) as package:
            assert len(package.namelist()) == len(set(package.namelist()))
            files = {key: package.read(key) for key in package.namelist()}
    else:
        archive = OUT / (name + ".tar.gz")
        if rid.startswith("osx"):
            binary = "DAWMerge.app/Contents/MacOS/" + binary
        with tarfile.open(archive) as package:
            files = {}
            for member in package:
                assert member.isfile() and member.name not in files
                assert member.mode == (0o755 if member.name == rid + "/" + binary else 0o644)
                files[member.name] = package.extractfile(member).read()
    payload = files.pop(rid + "/" + binary)
    assert len(payload) > 10_000_000
    if rid.startswith("osx"):
        info = plistlib.loads(files.pop(rid + "/DAWMerge.app/Contents/Info.plist"))
        assert info["CFBundleExecutable"] == Path(binary).name
        assert info["CFBundleShortVersionString"] == VERSION
        magic, arch = struct.unpack_from("<II", payload)
        assert magic == 0xfeedfacf and arch == (0x100000c if rid == "osx-arm64" else 0x1000007)
    elif rid == "win-x64":
        assert payload.startswith(b"MZ")
        offset = struct.unpack_from("<I", payload, 60)[0]
        assert payload[offset:offset + 6] == b"PE\0\0\x64\x86"
    else:
        assert payload.startswith(b"\x7fELF\x02\x01") and payload[18:20] == b"\x3e\0"
    for source in ("LICENSE", "NOTICE", "THIRD_PARTY_NOTICES.md", "docs/DESKTOP.md"):
        assert files.pop(rid + "/" + Path(source).name) == (ROOT / source).read_bytes(), source
    assert not files, list(files)
    print(rid, "payload", hashlib.sha256(payload).hexdigest())
    return archive


if __name__ == "__main__":
    packages = [inspect(rid) for rid in ("win-x64", "linux-x64", "osx-x64", "osx-arm64")]
    packages.extend([OUT / f"DAWMerge-{VERSION}-x64.msi", OUT / f"dawmerge_{VERSION}_amd64.deb"])
    hashes = [hashlib.sha256(p.read_bytes()).hexdigest() + "  " + p.name + "\n" for p in packages]
    temporary = OUT / "SHA256SUMS.tmp"
    temporary.write_bytes("".join(hashes).encode())
    temporary.replace(OUT / "SHA256SUMS")
