#!/usr/bin/env python3
"""Mirror authenticated GitHub Release assets to the existing web server."""
import base64
import datetime as dt
import hashlib
import json
import os
import pathlib
import re
import shutil
import subprocess
import tempfile
import urllib.parse
import urllib.request

ROOT = pathlib.Path(os.environ.get("DEE47_MIRROR_ROOT", "/srv/dee47-windows"))
KEY = pathlib.Path(os.environ.get("DEE47_PUBLIC_KEY", "/etc/dee47-windows/public-key.pem"))
RELEASES = "https://github.com/dima47ulanov-hash/dee47-network-benchmark/releases/download/"
MAX_FILE = 512 * 1024 * 1024
MAX_META = 256 * 1024
HOSTS = {"github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com"}


def allowed(url):
    parsed = urllib.parse.urlsplit(url)
    return parsed.scheme == "https" and parsed.hostname in HOSTS and not parsed.username


class SafeRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, message, headers, url):
        if not allowed(url):
            raise ValueError("unapproved release redirect")
        return super().redirect_request(req, fp, code, message, headers, url)


def download(url):
    if not allowed(url):
        raise ValueError("unapproved release host")
    req = urllib.request.Request(url, headers={"User-Agent": "dee47-windows-mirror"})
    return urllib.request.build_opener(SafeRedirect()).open(req, timeout=25)


def decode(raw, channel):
    envelope = json.loads(raw)
    payload = base64.b64decode(envelope["payload"], validate=True)
    signature = base64.b64decode(envelope["signature"], validate=True)
    with tempfile.TemporaryDirectory() as temporary:
        sig = pathlib.Path(temporary) / "signature"
        sig.write_bytes(signature)
        subprocess.run(["openssl", "dgst", "-sha256", "-verify", str(KEY), "-signature", str(sig)],
                       input=payload, stdout=subprocess.DEVNULL, check=True, timeout=10)
    policy = json.loads(payload)
    version = policy["version"]
    if policy["schema"] != 1 or policy["app"] != "dee47.NetworkBenchmark" or policy["channel"] != channel:
        raise ValueError("unexpected signed release scope")
    if type(policy["serial"]) is not int or policy["serial"] < 1:
        raise ValueError("invalid serial")
    if not re.fullmatch(r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?", version):
        raise ValueError("invalid version")
    if channel == "stable" and "-" in version:
        raise ValueError("prerelease in stable channel")
    return policy, hashlib.sha256(payload).hexdigest()


def mirror(channel):
    with download(f"{RELEASES}update-feeds/{channel}.json") as response:
        raw = response.read(MAX_META + 1)
    if len(raw) > MAX_META:
        raise ValueError("metadata too large")
    policy, digest = decode(raw, channel)
    now = dt.datetime.now(dt.timezone.utc)
    issued = dt.datetime.fromisoformat(policy["issued"])
    expires = dt.datetime.fromisoformat(policy["expires"])
    if not issued <= now + dt.timedelta(minutes=10) or not issued < expires <= issued + dt.timedelta(days=30) or expires <= now:
        raise ValueError("signed policy is expired or has an invalid lifetime")
    folder = ROOT / "feed"
    versions = ROOT / "versions"
    live = folder / f"{channel}.json"
    if live.exists():
        previous, prev_digest = decode(live.read_bytes(), channel)
        if policy["serial"] < previous["serial"] or policy["serial"] == previous["serial"] and digest != prev_digest:
            raise ValueError("signed metadata conflicts with the active feed")
        if digest == prev_digest:
            return

    tag = "v" + policy["version"]
    if policy["withdrawn"]:
        if policy["files"]:
            raise ValueError("withdrawn policy contains files")
    else:
        install_assets(policy, versions, tag)
    with tempfile.NamedTemporaryFile(dir=folder, delete=False) as handle:
        temporary = pathlib.Path(handle.name)
        try:
            handle.write(raw)
            handle.flush()
            os.fsync(handle.fileno())
            temporary.chmod(0o644)
            os.replace(temporary, live)
        finally:
            temporary.unlink(missing_ok=True)
    print(f"{channel}: {tag} serial={policy['serial']}, withdrawn={policy['withdrawn']}", flush=True)


def install_assets(policy, versions, tag):
    files = policy["files"]
    allowed_kinds = {"full", "delta", "installer", "portable", "checksums"}
    if not 3 <= len(files) <= 40 or {x["kind"] for x in files} - allowed_kinds:
        raise ValueError("invalid artifact list")
    for required in ("full", "installer", "portable", "checksums"):
        if sum(asset["kind"] == required for asset in files) != 1:
            raise ValueError("missing or duplicate required artifact")
    if len({x["name"].lower() for x in files}) != len(files):
        raise ValueError("duplicate artifact filename")
    for asset in files:
        if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,150}", asset["name"]):
            raise ValueError("unsafe filename")
        if not 1 <= asset["size"] <= MAX_FILE or not re.fullmatch(r"[0-9a-fA-F]{64}", asset["sha256"]):
            raise ValueError("invalid asset digest or size")
    destination = versions / tag
    if destination.exists():
        for asset in files:
            check_file(destination / asset["name"], asset)
        return
    stage = pathlib.Path(tempfile.mkdtemp(prefix="release-", dir=ROOT / "staging"))
    try:
        for asset in files:
            path = stage / asset["name"]
            with download(f"{RELEASES}{tag}/{asset['name']}") as response, path.open("xb") as writer:
                remaining = asset["size"]
                while chunk := response.read(128 * 1024):
                    remaining -= len(chunk)
                    if remaining < 0:
                        raise ValueError("artifact exceeds signed size")
                    writer.write(chunk)
                writer.flush()
                os.fsync(writer.fileno())
            check_file(path, asset)
            path.chmod(0o644)
        stage.chmod(0o755)
        stage.rename(destination)
    finally:
        if stage.exists():
            shutil.rmtree(stage)


def check_file(path, entry):
    with path.open("rb") as reader:
        if os.fstat(reader.fileno()).st_size != entry["size"]:
            raise ValueError("artifact size differs from signed policy")
        if hashlib.file_digest(reader, "sha256").hexdigest().lower() != entry["sha256"].lower():
            raise ValueError("artifact digest differs from signed policy")


if __name__ == "__main__":
    failed = False
    for channel in ("stable", "beta"):
        try:
            mirror(channel)
        except urllib.error.HTTPError as error:
            if error.code == 404:
                print(f"{channel}: no feed or artifact found on GitHub", flush=True)
                failed |= (ROOT / "feed" / f"{channel}.json").exists()
            else:
                print(f"{channel}: HTTP {error.code}", flush=True)
                failed = True
        except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as error:
            print(f"{channel}: release refresh rejected ({type(error).__name__})", flush=True)
            failed = True
    raise SystemExit(1 if failed else 0)
