"""Run the packaged desktop operations in disposable workspaces with real Git LFS and optional p4d."""
import argparse
import contextlib
import json
import os
from pathlib import Path
import re
import socket
import struct
import subprocess
import tempfile
import time

from desktop_package import frame


class Client:
    def __init__(self, process, root):
        self.process = process
        self.repo = str(root)
        self.operations = self.send("start")["operations"]

    def send(self, action, **args):
        self.process.stdin.write(frame(dict(action=action, repo=self.repo, **args)))
        self.process.stdin.flush()
        parts = []
        while True:
            length, = struct.unpack("=I", self.process.stdout.read(4))
            part = json.loads(self.process.stdout.read(length))
            parts.append(part["chunk"])
            if part["end"]:
                result = json.loads("".join(parts))
                assert "error" not in result, (action, result)
                return result["data"]

    def run(self, label, value="", other=""):
        name, = [n for n in self.operations if n.split(" | ")[0] == label]
        result = self.send("vcs", name=name, value=value, other=other)
        assert result["code"] == 0, (label, result["output"])
        return result["output"]

    def share(self, provider, destination, branch=""):
        request = dict(provider=provider, destination=destination, branch=branch)
        self.send("policy", update="Strict")
        assert self.send("previewShare", **request)["preview"]["blocked"]
        self.send("policy", update="Standard")
        check = self.send("previewShare", **request)
        assert check["preview"]["needsConfirmation"]
        assert any(item["file"]["path"].endswith("Lead vocal.rpp") for item in check["preview"]["items"])
        result = self.send("publish", ticket=check["ticket"], acknowledge=True)
        assert result["code"] == 0, result


@contextlib.contextmanager
def client(exe, root, env):
    workspace = root / "Session 01"
    workspace.mkdir()
    proc = subprocess.Popen([exe, "chrome-extension://ceomdflcpkjhjldacmmhfaplglodeikb/"],
                            stdin=subprocess.PIPE, stdout=subprocess.PIPE, cwd=workspace, env=env)
    try:
        yield Client(proc, workspace)
    finally:
        proc.stdin.close()
        proc.wait(timeout=20)
        assert proc.returncode == 0


def project(app):
    inputs = []
    for name, volume in (("Base", "0.75"), ("Ours", "0.2"), ("Theirs", "0.3")):
        path = Path(app.repo) / (name + ".rpp")
        path.write_bytes(('<REAPER_PROJECT 0.1 "7.0/win64" 1700000000\n'
                          '  <TRACK {00000000-0000-0000-0000-000000000001}\n'
                          f'    NAME "Drums"\n    VOLPAN {volume} -0.25 1 -1\n  >\n>\n').encode())
        inputs.append(str(path))
    review = app.send("review", paths=inputs)
    conflict, = review["conflicts"]
    path = Path(app.repo) / "Lead vocal.rpp"
    app.send("save", output=str(path), choices={conflict["id"]: "theirs"})
    assert path.read_bytes() == Path(inputs[-1]).read_bytes()
    return path


def git_test(exe, root, env):
    env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=str(root / "gitconfig"),
               GIT_TERMINAL_PROMPT="0")
    remote = root / "shared.git"
    subprocess.run(["git", "init", "--bare", "-b", "main", remote], env=env, check=True)
    with client(exe, root, env) as app:
        app.run("Git · Create repository")
        app.run("Git · Set author name", "Studio Test")
        app.run("Git · Set author email", "studio@example.invalid")
        app.run("Git · Add remote", "origin", str(remote))
        app.run("LFS · Set up repository")
        app.run("LFS · Track", "*.rpp")
        result = app.send("tool", args=["git", "install", "--repo", app.repo])
        assert result["code"] == 0, result
        attributes = Path(app.repo) / ".gitattributes"
        before = attributes.read_bytes()
        app.run("LFS · Preview untracking", "*.rpp")
        assert attributes.read_bytes() == before
        app.run("LFS · Untrack", "*.rpp")
        assert "merge: dawmerge" in app.run("LFS · Effective file rules", "Lead vocal.rpp")
        assert "filter=lfs" not in attributes.read_text()
        app.run("LFS · Track", "*.rpp")
        assert attributes.read_bytes() == before
        path = project(app)
        rules = app.run("LFS · Effective file rules", path.name)
        assert "filter: lfs" in rules and "merge: dawmerge" in rules, rules
        for name in (".gitattributes", path.name):
            app.run("Git · Stage file", name)
        app.run("Git · Save local version (commit)", "Combined take")
        app.share("Git", "origin", "main")
        blob = subprocess.check_output(["git", "show", "main:" + path.name], cwd=remote, env=env)
        assert blob.startswith(b"version https://git-lfs.github.com/spec/v1")
        subprocess.run(["git", "clone", "--no-local", str(remote), "fresh"], cwd=root, env=env, check=True)
        fresh = root / "fresh"
        subprocess.run(["git", "lfs", "install", "--local"], cwd=fresh, env=env, check=True)
        subprocess.run(["git", "lfs", "pull"], cwd=fresh, env=env, check=True)
        assert (fresh / path.name).read_bytes() == path.read_bytes()
    print("Git LFS local remote, policy and fresh clone passed")


def perforce_test(exe, root, env):
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        address = "127.0.0.1:" + str(sock.getsockname()[1])
    depot = root / "depot"
    depot.mkdir()
    env.update(P4PORT=address, P4USER="fixture", P4CLIENT="studio", P4TICKETS=str(root / "tickets"))
    server = subprocess.Popen(["p4d", "-r", depot, "-p", address, "-L", "log", "-J", "journal"],
                              cwd=depot, env=env, stdout=subprocess.DEVNULL)
    try:
        for _ in range(100):
            assert server.poll() is None
            if not subprocess.run(["p4", "info"], cwd=root, env=env, capture_output=True).returncode:
                break
            time.sleep(.1)
        else:
            raise RuntimeError("Disposable Perforce server failed to start")
        # Require the desktop to override the inherited server, username and workspace.
        with client(exe, root, dict(env, P4PORT="127.0.0.1:1", P4USER="other", P4CLIENT="wrong")) as app:
            app.run("Perforce · Choose server", address, "fixture")
            app.run("Perforce · Connection")
            form = app.run("Perforce · Workspace template", "studio")
            form = re.sub(r"(?m)^Root:.*$", lambda _: "Root:\t" + app.repo, form)
            app.run("Perforce · Create or update workspace", form)
            app.run("Perforce · Select workspace", "studio")
            path = project(app)
            app.run("Perforce · Add file", path.name)
            form = app.run("Perforce · New changelist template").replace("<enter description here>", "Combined take")
            created = app.run("Perforce · Create or update changelist", form)
            change = re.search(r"Change (\d+)", created)[1]
            app.share("Perforce", change)
            output = subprocess.check_output(["p4", "print", "-q", "//depot/" + path.name], cwd=app.repo, env=env)
            assert output == path.read_bytes()
        print("Perforce workspace, changelist, policy and exact submitted bytes passed")
    finally:
        server.terminate()
        server.wait(timeout=20)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("executable", type=Path)
    parser.add_argument("--perforce", action="store_true")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as directory:
        folder = Path(directory).resolve()
        directory = str(folder)
        isolated = {k: v for k, v in os.environ.items() if not k.startswith(("P4", "GIT_", "DAWMERGE_"))}
        isolated.update(HOME=directory, XDG_CONFIG_HOME=directory, XDG_DATA_HOME=directory, PWD=directory)
        (perforce_test if args.perforce else git_test)(args.executable.resolve(), folder, isolated)
