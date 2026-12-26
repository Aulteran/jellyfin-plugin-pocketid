#!/usr/bin/env python3
"""A throwaway Jellyfin and Pocket ID on localhost, for developing the plugin.

    export POCKETID_LAB=/path/to/lab        # or pass --lab; keep it outside the repository
    python3 scripts/lab.py all              # build, reset, start, seed, load the plugin, check health
    python3 scripts/lab.py --jellyfin 12.0,12.4 verify      # every test, on both versions at once

See docs/LAB.md. Needs Python 3.9 or later, `lsof` and `openssl`; uses only the standard library.
"""

import argparse
import contextlib
import datetime
import hashlib
import json
import os
import platform
import re
import secrets
import shutil
import signal
import socket
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ElementTree
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import package  # noqa: E402
import release  # noqa: E402

REPO = Path(__file__).resolve().parent.parent
SOLUTION = REPO / "Jellyfin.Plugin.PocketId.slnx"
TESTS = REPO / "tests"
MARKER = ".pocketid-lab-data"
PROBE = "Jellyfin.Plugin.PocketId.Probe"
PROBE_GUID = "57ef9b76-80a5-486b-85da-e410c4c489c7"

# Not the default ports, so the lab can never be confused with a real server on this machine.
# These are for instance 1. Every further instance adds PORT_STEP.
JELLYFIN_PORT = int(os.environ.get("POCKETID_LAB_JELLYFIN_PORT", "18096"))
POCKETID_PORT = int(os.environ.get("POCKETID_LAB_POCKETID_PORT", "18411"))
CLUSTER_PORT = int(os.environ.get("POCKETID_LAB_CLUSTER_PORT", "18414"))
HTTPS_PORT = int(os.environ.get("POCKETID_LAB_HTTPS_PORT", "18443"))
CATALOGUE_PORT = int(os.environ.get("POCKETID_LAB_CATALOGUE_PORT", "18480"))
PORT_STEP = 1000
MAX_INSTANCES = 4

# Hashes for the macOS arm64 files. "published" was compared with a checksum the project publishes.
# "recorded" is only what we saw: it detects a changed file but does not prove where it came from.
DOWNLOADS = {
    "dotnet-sdk-10.0.405-osx-arm64.tar.gz": (
        "sha512",
        "4930fde3d05c805ea811953d18fdad639dc5b06d865a24a5cbfa19552ec136b5"
        "cd30795d73c9cac5df4ec7e3f8c9236df154d2edb3ee3adbee0156f674cf4543",
        "published",
    ),
    "pocket-id_darwin_arm64": (
        "sha256", "beb6ef538d96b70342511bed6cc949cf8a4d75217f2f386fed585e8572af042d", "published"),
    "jellyfin_12.0-arm64.tar.xz": (
        "sha256", "1e9c8c1c6150959e606969c90354a5eb0600508e17a96c4118f497ecd5e8622f", "recorded"),
    "jellyfin_12.4-arm64.tar.xz": (
        "sha256", "c107d4e0d85e8ba12924c9114d2a8ad43e9d83540a67923dbef788b93311fe2d", "recorded"),
    "jellyfin-ffmpeg_7.1.4-3_portable_macarm64-gpl.tar.xz": (
        "sha256", "99d689816a41075574928a0b3059101fd454fc58f465c99105a73b5c415ac86d", "recorded"),
}


SERVERS = ("pocket-id", "jellyfin", "https-proxy")


class LabError(Exception):
    """Something the person running the lab has to fix."""


def say(text):
    print(f"[lab] {text}", flush=True)


# ---------------------------------------------------------------------------- folders and secrets


class Lab:
    """One pair of servers. Instances share the tools and nothing else: each has its own ports and data."""

    def __init__(self, root, version, instance=1, data_version=None):
        """`data_version` is the Jellyfin that made the data, if another one now runs on it."""
        self.root = Path(root).expanduser().resolve()
        if not self.root.is_dir():
            raise LabError(f"The lab folder does not exist: {self.root}")
        if self.root == REPO or REPO in self.root.parents:
            raise LabError("Keep the lab outside the repository: it holds generated passwords.")
        if not version.replace(".", "").isdigit():
            raise LabError(f"Not a Jellyfin version: {version}")
        if instance not in range(1, MAX_INSTANCES + 1):
            raise LabError(f"The instance must be a number from 1 to {MAX_INSTANCES}.")
        self.version = version
        self.data_version = data_version or version
        self.instance = instance
        self.package = None  # A finished zip to test, in place of the one that was just built.
        offset = (instance - 1) * PORT_STEP
        self.jellyfin_port = JELLYFIN_PORT + offset
        self.pocketid_port = POCKETID_PORT + offset
        self.cluster_port = CLUSTER_PORT + offset
        self.https_port = HTTPS_PORT + offset
        self.catalogue_port = CATALOGUE_PORT + offset
        self.jellyfin_url = f"http://localhost:{self.jellyfin_port}"
        self.https_url = f"https://localhost:{self.https_port}"
        self.pocketid_url = f"http://localhost:{self.pocketid_port}"
        self.data_name = "data" if instance == 1 else f"data-{instance}"
        self.data = self.root / self.data_name
        self.jellyfin_data = self.data / f"jellyfin-{self.data_version}"
        self.pocketid_data = self.data / "pocket-id"
        self.credentials_file = self.data / "credentials.json"
        self.dotnet = self.root / "dotnet" / "dotnet"
        self.jellyfin = self.root / f"jellyfin-{version}" / "jellyfin" / "jellyfin"
        self.ffmpeg = self.root / "ffmpeg" / "ffmpeg"
        self.pocketid = self.root / "pocket-id" / "pocket-id"

    def prepare_data(self):
        if self.data.is_symlink():
            raise LabError("The lab data folder must not be a symbolic link.")
        if self.data.exists() and not (self.data / MARKER).is_file():
            raise LabError(f"{self.data} exists but this script did not create it.")
        self.data.mkdir(mode=0o700, exist_ok=True)
        (self.data / MARKER).touch()
        (self.data / "run").mkdir(exist_ok=True)

    def credentials(self):
        if self.credentials_file.is_file():
            return json.loads(self.credentials_file.read_text(encoding="utf-8"))
        return {}

    def save_credentials(self, credentials):
        temporary = self.credentials_file.with_suffix(".tmp")
        handle = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
        with os.fdopen(handle, "w", encoding="utf-8") as file:
            json.dump(credentials, file, indent=2)
        os.replace(temporary, self.credentials_file)

    def jellyfin_credentials(self):
        return self.credentials().get("jellyfin", {}).get(self.data_version)


def reset(lab):
    """Delete the lab's data folder and nothing else."""
    if not os.path.lexists(lab.data):
        say("Nothing to reset.")
        return
    if lab.data.is_symlink():
        raise LabError("Refusing to reset: the data folder is a symbolic link.")
    if lab.data.resolve() != lab.root / lab.data_name:
        raise LabError("Refusing to reset: the data folder is not directly inside the lab folder.")
    if not (lab.data / MARKER).is_file():
        raise LabError(f"Refusing to reset: {lab.data} was not created by this script.")
    running = [name for name in SERVERS if running_pid(lab, name)]
    if running:
        raise LabError(f"Refusing to reset while running: {', '.join(running)}. Run `stop` first.")
    # rmtree removes symbolic links inside the folder without following them.
    shutil.rmtree(lab.data)
    say("Deleted the lab data folder.")


# ------------------------------------------------------------------------------------- processes


def process_identity(pid):
    """Start time and command of a process, so that a reused process ID is never mistaken for ours."""
    result = subprocess.run(
        ["ps", "-ww", "-o", "stat=,lstart=,command=", "-p", str(pid)],
        capture_output=True, text=True, check=False, env={**os.environ, "LC_ALL": "C"})
    line = result.stdout.strip()
    if not line or line.startswith("Z"):
        return None
    return line.split(None, 1)[1]


def record_path(lab, name):
    return lab.data / "run" / f"{name}.json"


def running_pid(lab, name):
    path = record_path(lab, name)
    if not path.is_file():
        return None
    record = json.loads(path.read_text(encoding="utf-8"))
    return record["pid"] if process_identity(record["pid"]) == record["identity"] else None


def port_is_free(port):
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
        probe.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        try:
            probe.bind(("127.0.0.1", port))
        except OSError:
            return False
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
        probe.settimeout(1)
        return probe.connect_ex(("127.0.0.1", port)) != 0


def server_environment(home, extra):
    """A clean environment. The dead proxy keeps the servers' web requests on localhost."""
    home.mkdir(parents=True, exist_ok=True)
    environment = {
        "PATH": "/usr/bin:/bin",
        "HOME": str(home),
        "TMPDIR": os.environ.get("TMPDIR", "/tmp"),
        "NO_PROXY": "localhost,127.0.0.1,::1",
    }
    for name in ("HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY"):
        environment[name] = "http://127.0.0.1:9"
    environment.update(extra)
    return environment


def start_process(lab, name, command, port, environment, cwd, sign=None):
    """Start a server. `sign` is a part of its command that shows that it runs, by default its program."""
    if running_pid(lab, name):
        say(f"{name} is already running.")
        return None
    if not port_is_free(port):
        raise LabError(f"Port {port} is in use by something else, so {name} was not started.")
    if not Path(command[0]).is_file():
        raise LabError(f"Missing tool: {command[0]}. See docs/LAB.md.")
    cwd.mkdir(parents=True, exist_ok=True)
    with open(lab.data / "run" / f"{name}.log", "ab") as log:
        process = subprocess.Popen(
            [str(part) for part in command], cwd=str(cwd), env=environment,
            stdin=subprocess.DEVNULL, stdout=log, stderr=log, start_new_session=True)
    # The identity is stable only once the new program has replaced the forked Python process.
    for _ in range(50):
        identity = process_identity(process.pid)
        if identity and (sign or str(command[0])) in identity:
            break
        time.sleep(0.05)
    else:
        process.kill()
        raise LabError(f"{name} stopped at once. See {lab.data / 'run' / (name + '.log')}")
    record_process(lab, name, process.pid, identity)
    say(f"Started {name} (process {process.pid}).")
    return process.pid


def record_process(lab, name, pid, identity):
    record_path(lab, name).write_text(json.dumps({"pid": pid, "identity": identity}), encoding="utf-8")


def stop_process(lab, name):
    path = record_path(lab, name)
    pid = running_pid(lab, name)
    if pid is None:
        path.unlink(missing_ok=True)
        return
    identity = process_identity(pid)
    for number, seconds in ((signal.SIGTERM, 40), (signal.SIGKILL, 10)):
        os.kill(pid, number)
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            try:
                os.waitpid(pid, os.WNOHANG)  # Only matters if this same script started it.
            except ChildProcessError:
                pass
            if process_identity(pid) != identity:
                path.unlink(missing_ok=True)
                say(f"Stopped {name}.")
                return
            time.sleep(0.2)
    raise LabError(f"Could not stop {name} (process {pid}).")


def parse_listeners(output):
    """Read the listening addresses out of `lsof -FnPT` output."""
    listeners, protocol, address = [], "", ""
    for line in output.splitlines():
        kind, value = line[:1], line[1:]
        if kind == "P":
            protocol = value
        elif kind == "n":
            address = value
            if protocol == "UDP" and "->" not in address:
                listeners.append(address)
        elif kind == "T" and value == "ST=LISTEN":
            listeners.append(address)
    return sorted(set(listeners))


def assert_loopback_only(lab, name):
    """Fail, and stop the server, if it listens on anything but this machine's loopback address."""
    pid = running_pid(lab, name)
    result = subprocess.run(
        ["lsof", "-nP", "-a", "-p", str(pid), "-i", "-FnPT"],
        capture_output=True, text=True, check=False)
    listeners = parse_listeners(result.stdout)
    if not listeners:
        raise LabError(f"lsof found no listening address for {name}.")
    exposed = [a for a in listeners if not a.startswith(("127.0.0.1:", "[::1]:"))]
    if exposed:
        stop_process(lab, name)
        raise LabError(f"{name} listened outside localhost and was stopped: {exposed}")
    say(f"{name} listens on localhost only: {', '.join(listeners)}")


# ------------------------------------------------------------------------------------------ HTTP


class HttpFailure(LabError):
    def __init__(self, method, url, status, body):
        super().__init__(f"{method} {url} returned {status}: {body[:300]}")
        self.status = status


OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def http(method, url, body=None, headers=None, raw=False):
    host = urllib.parse.urlsplit(url).hostname
    if host != "localhost":
        raise LabError(f"The lab only talks to localhost, not {host}.")
    data = None if body is None else json.dumps(body).encode()
    request = urllib.request.Request(url, data=data, method=method, headers=headers or {})
    if data is not None:
        request.add_header("Content-Type", "application/json")
    try:
        with OPENER.open(request, timeout=60) as response:
            content = response.read()
    except urllib.error.HTTPError as error:
        raise HttpFailure(method, url, error.code, error.read().decode(errors="replace")) from None
    if raw:
        return content
    try:
        return json.loads(content) if content else None
    except ValueError:
        return content.decode(errors="replace")


def wait_until(description, check, seconds=120):
    deadline = time.monotonic() + seconds
    last = None
    while time.monotonic() < deadline:
        try:
            result = check()
            if result:
                return result
        except (LabError, OSError) as error:
            last = error
        time.sleep(0.5)
    raise LabError(f"Timed out waiting for {description}. Last error: {last}")


def pocketid_api(lab, method, path, body=None):
    key = lab.credentials()["pocketId"]["apiKey"]
    return http(method, f"{lab.pocketid_url}/api{path}", body, {"X-API-Key": key})


def jellyfin_api(lab, method, path, body=None, token=None):
    header = 'MediaBrowser Client="PocketIdLab", Device="Lab", DeviceId="pocketid-lab", Version="1"'
    if token:
        header += f', Token="{token}"'
    return http(method, lab.jellyfin_url + path, body, {"Authorization": header})


def jellyfin_login(lab, name, password):
    return jellyfin_api(lab, "POST", "/Users/AuthenticateByName", {"Username": name, "Pw": password})


def admin_token(lab):
    credentials = lab.jellyfin_credentials()
    if not credentials:
        raise LabError("Jellyfin has not been seeded. Run `seed` first.")
    # The recovery administrator, because their password works in every password mode.
    admin = credentials["users"]["recovery"]
    return jellyfin_login(lab, admin["name"], admin["password"])["AccessToken"]


# --------------------------------------------------------------------------------------- servers


# Jellyfin still listens on localhost only. With localhost as a known proxy, a test can say with
# X-Forwarded-For that it comes from somewhere else, which is how remote access is tested.
NETWORK_XML = """<?xml version="1.0" encoding="utf-8"?>
<NetworkConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <InternalHttpPort>{port}</InternalHttpPort>
  <PublicHttpPort>{port}</PublicHttpPort>
  <AutoDiscovery>false</AutoDiscovery>
  <EnableUPnP>false</EnableUPnP>
  <EnableIPv4>true</EnableIPv4>
  <EnableIPv6>false</EnableIPv6>
  <EnableRemoteAccess>true</EnableRemoteAccess>
  <KnownProxies>
    <string>127.0.0.1</string>
  </KnownProxies>
  <LocalNetworkAddresses>
    <string>127.0.0.1</string>
  </LocalNetworkAddresses>
</NetworkConfiguration>
"""


# Everything the plugin and its libraries can say goes to the log, and so does the address of every
# request, so that the search for secrets in the logs means something.
LOGGING = {"Serilog": {"MinimumLevel": {"Override": {
    "Jellyfin.Plugin.PocketId": "Verbose",
    "Duende": "Verbose",
    "Microsoft.IdentityModel": "Verbose",
    "Jellyfin.Api.Middleware.ResponseTimeMiddleware": "Debug",
}}}}

BASE_PATH = "/lab-base"


def start_pocketid(lab):
    credentials = lab.credentials()
    if "pocketId" not in credentials:
        credentials["pocketId"] = {
            "url": lab.pocketid_url,
            "apiKey": secrets.token_urlsafe(32),
            "encryptionKey": secrets.token_urlsafe(32),
        }
        lab.save_credentials(credentials)
    folder = lab.pocketid_data
    environment = server_environment(folder / "home", {
        "APP_URL": lab.pocketid_url,
        "HOST": "127.0.0.1",
        "PORT": str(lab.pocketid_port),
        "CLUSTER_ADDRESS": "127.0.0.1",
        "CLUSTER_PORT": str(lab.cluster_port),
        "ENCRYPTION_KEY": credentials["pocketId"]["encryptionKey"],
        "STATIC_API_KEY": credentials["pocketId"]["apiKey"],
        "DISABLE_RATE_LIMITING": "true",
        "ANALYTICS_DISABLED": "true",
        "VERSION_CHECK_DISABLED": "true",
        "ICON_LIBRARY_URL": "disabled",
        "FIDO_MDS_URL": "disabled",
        "FIDO_CMDS_URL": "disabled",
    })
    # Pocket ID keeps its database and files relative to its working folder.
    start_process(lab, "pocket-id", [lab.pocketid], lab.pocketid_port, environment, folder)
    wait_until("Pocket ID", lambda: running_pid(lab, "pocket-id") and
               http("GET", f"{lab.pocketid_url}/.well-known/openid-configuration"))
    assert_loopback_only(lab, "pocket-id")


def start_jellyfin(lab):
    folder = lab.jellyfin_data
    if not (folder / "config" / "network.xml").exists():
        (folder / "config").mkdir(parents=True, exist_ok=True)
        (folder / "config" / "network.xml").write_text(
            NETWORK_XML.format(port=lab.jellyfin_port), encoding="utf-8")
        (folder / "config" / "logging.json").write_text(json.dumps(LOGGING), encoding="utf-8")
    command = [
        lab.jellyfin, "--datadir", folder / "data", "--configdir", folder / "config",
        "--cachedir", folder / "cache", "--logdir", folder / "log",
        "--webdir", lab.jellyfin.parent / "jellyfin-web", "--ffmpeg", lab.ffmpeg,
    ]
    environment = server_environment(folder / "home", {"DOTNET_EnableDiagnostics": "0"})
    start_process(lab, "jellyfin", command, lab.jellyfin_port, environment, folder)
    wait_until("Jellyfin", lambda: running_pid(lab, "jellyfin") and
               http("GET", f"{lab.jellyfin_url}/health") == "Healthy")
    assert_loopback_only(lab, "jellyfin")
    credentials = lab.credentials()
    credentials["activeJellyfin"] = lab.data_version
    lab.save_credentials(credentials)


def start_https(lab):
    """Put HTTPS in front of Jellyfin, with a certificate that nothing but the lab's test browser trusts."""
    certificate, key = lab.data / "run" / "https.crt", lab.data / "run" / "https.key"
    if not certificate.is_file():
        made = subprocess.run(
            ["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "365", "-subj", "/CN=localhost",
             "-addext", "subjectAltName=DNS:localhost", "-keyout", str(key), "-out", str(certificate)],
            capture_output=True, text=True, check=False)
        if made.returncode != 0:
            raise LabError(f"openssl could not make a certificate: {made.stderr[-300:]}")
        key.chmod(0o600)
    script = REPO / "scripts" / "https_proxy.py"
    pid = start_process(
        lab, "https-proxy", [sys.executable, script, "--port", lab.https_port, "--target", lab.jellyfin_port,
                             "--certificate", certificate, "--key", key],
        lab.https_port, server_environment(lab.data / "run" / "home", {}), lab.data / "run", sign=str(script))
    if pid:
        wait_until("the HTTPS proxy", lambda: not port_is_free(lab.https_port), 20)
        # Some Pythons replace themselves with another program once more while they start.
        record_process(lab, "https-proxy", pid, process_identity(pid))
    assert_loopback_only(lab, "https-proxy")


def start(lab):
    lab.prepare_data()
    start_pocketid(lab)
    start_jellyfin(lab)
    start_https(lab)


def restart_jellyfin(lab, base_path=None):
    """Restart Jellyfin, optionally below another base path ("" for none)."""
    stop_process(lab, "jellyfin")
    if base_path is not None:
        file = lab.jellyfin_data / "config" / "network.xml"
        tree = ElementTree.parse(file)
        element = tree.getroot().find("BaseUrl")
        if element is None:
            element = ElementTree.SubElement(tree.getroot(), "BaseUrl")
        element.text = base_path
        tree.write(file, encoding="utf-8", xml_declaration=True)
    start_jellyfin(lab)


def stop(lab):
    if (lab.data / "run").is_dir():
        for name in reversed(SERVERS):
            stop_process(lab, name)


# --------------------------------------------------------------------------------------- seeding


def make_media(lab):
    """Generate a few seconds of test pattern per file. Nothing here is anyone's copyright."""
    media = lab.data / "media"
    files = {
        "Movies/Lab Colour Bars (2001)/Lab Colour Bars (2001).mp4": ("smptebars", 440),
        "Movies/Lab Test Pattern (2002)/Lab Test Pattern (2002).mp4": ("testsrc", 550),
        "Shows/Lab Series/Season 01/Lab Series S01E01.mp4": ("testsrc2", 660),
    }
    for relative, (pattern, tone) in files.items():
        target = media / relative
        if target.exists():
            continue
        target.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run(
            [str(lab.ffmpeg), "-nostdin", "-loglevel", "error",
             "-f", "lavfi", "-i", f"{pattern}=size=320x180:rate=24:duration=5",
             "-f", "lavfi", "-i", f"sine=frequency={tone}:duration=5",
             "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", str(target)],
            check=True, stdin=subprocess.DEVNULL)
    return media


def new_user(name):
    return {"name": name, "password": secrets.token_urlsafe(18)}


def seed_jellyfin(lab):
    if lab.jellyfin_credentials():
        say("Jellyfin is already seeded.")
        return
    users = {key: new_user(name) for key, name in (
        ("admin", "lab-admin"), ("recovery", "lab-recovery"),
        ("viewer", "lab-viewer"), ("local", "lab-local"))}

    # The same calls, in the same order, as the setup wizard. Reading the first user creates it.
    jellyfin_api(lab, "POST", "/Startup/Configuration", {
        "ServerName": "Pocket ID lab", "UICulture": "en-US",
        "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"})
    jellyfin_api(lab, "GET", "/Startup/User")
    jellyfin_api(lab, "POST", "/Startup/User", {
        "Name": users["admin"]["name"], "Password": users["admin"]["password"]})
    jellyfin_api(lab, "POST", "/Startup/RemoteAccess", {"EnableRemoteAccess": True})
    jellyfin_api(lab, "POST", "/Startup/Complete")

    login = jellyfin_login(lab, users["admin"]["name"], users["admin"]["password"])
    token = login["AccessToken"]
    users["admin"]["id"] = login["User"]["Id"]

    configuration = jellyfin_api(lab, "GET", "/System/Configuration", token=token)
    configuration["PluginRepositories"] = []
    configuration["EnableSlowResponseWarning"] = True
    configuration["SlowResponseThresholdMs"] = 0
    jellyfin_api(lab, "POST", "/System/Configuration", configuration, token)

    for key in ("recovery", "viewer", "local"):
        created = jellyfin_api(lab, "POST", "/Users/New", {
            "Name": users[key]["name"], "Password": users[key]["password"]}, token)
        users[key]["id"] = created["Id"]
        if key == "recovery":
            policy = {**created["Policy"], "IsAdministrator": True}
            jellyfin_api(lab, "POST", f"/Users/{created['Id']}/Policy", policy, token)

    media = make_media(lab)
    for name, kind, types in (("Movies", "movies", ["Movie"]),
                              ("Shows", "tvshows", ["Series", "Season", "Episode"])):
        query = urllib.parse.urlencode({
            "name": name, "collectionType": kind, "paths": str(media / name),
            "refreshLibrary": "false"})
        options = {
            "EnableInternetProviders": False,
            "PathInfos": [{"Path": str(media / name)}],
            "TypeOptions": [{"Type": t, "MetadataFetchers": [], "ImageFetchers": []} for t in types],
        }
        jellyfin_api(lab, "POST", f"/Library/VirtualFolders?{query}", {"LibraryOptions": options}, token)
    # One scan, queued after both are added. The scan that `refreshLibrary` asks for is skipped when
    # another is running, and then these libraries would stay empty.
    jellyfin_api(lab, "POST", "/Library/Refresh", token=token)

    def library_is_scanned():
        counts = jellyfin_api(lab, "GET", "/Items/Counts", token=token)
        return counts["MovieCount"] == 2 and counts["EpisodeCount"] == 1

    wait_until("the library scan", library_is_scanned)
    credentials = lab.credentials()
    credentials.setdefault("jellyfin", {})[lab.data_version] = {"url": lab.jellyfin_url, "users": users}
    lab.save_credentials(credentials)
    say("Seeded Jellyfin: 4 users, 2 movies, 1 episode.")


def seed_pocketid(lab):
    credentials = lab.credentials()
    if "client" in credentials["pocketId"]:
        say("Pocket ID is already seeded.")
        return
    users = {}
    for key, admin in (("admin", True), ("alice", False), ("bob", False), ("outsider", False)):
        users[key] = pocketid_api(lab, "POST", "/admin/users", {
            "username": f"lab-{key}", "email": f"{key}@example.com", "emailVerified": True,
            "firstName": key.capitalize(), "lastName": "Example",
            "displayName": f"{key.capitalize()} Example", "isAdmin": admin})["id"]
    group = pocketid_api(lab, "POST", "/admin/user-groups", {
        "name": "jellyfin-users", "friendlyName": "Jellyfin users"})["id"]
    pocketid_api(lab, "PUT", f"/admin/user-groups/{group}/users", {
        "userIds": [users["alice"], users["bob"]]})
    client = pocketid_api(lab, "POST", "/admin/clients", {
        "name": "Jellyfin lab", "callbackURLs": [
            f"{url}{path}/PocketId/callback" for url in (lab.jellyfin_url, lab.https_url) for path in ("", BASE_PATH)],
        "backchannelLogoutURL": f"{lab.jellyfin_url}/PocketId/backchannel-logout",
        "isPublic": False, "pkceEnabled": True, "skipConsent": True, "isGroupRestricted": True})
    pocketid_api(lab, "PUT", f"/admin/clients/{client['id']}/allowed-user-groups", {
        "userGroupIds": [group]})
    # Pocket ID may already return a first secret when it creates the client.
    secret = client.get("createdSecret") or pocketid_api(
        lab, "POST", f"/admin/clients/{client['id']}/secrets", {})
    credentials["httpsUrl"] = lab.https_url
    credentials["pocketId"].update({
        "users": users, "groupId": group,
        "client": {"id": client["id"], "secret": secret["secret"]}})
    lab.save_credentials(credentials)
    say("Seeded Pocket ID: 4 users, 1 group, 1 OIDC client.")


def seed(lab):
    seed_pocketid(lab)
    seed_jellyfin(lab)


# ------------------------------------------------------------------------------ build and plugins


DOTNET_LIMIT = 20 * 60


def dotnet(lab, *arguments):
    """Run the lab's .NET SDK with all of its state inside the lab folder."""
    if not lab.dotnet.is_file():
        raise LabError(f"Missing tool: {lab.dotnet}. See docs/LAB.md.")
    home = lab.root / "dotnet-home"
    home.mkdir(exist_ok=True)
    environment = {
        **os.environ,
        "HOME": str(home),
        "DOTNET_ROOT": str(lab.dotnet.parent),
        "DOTNET_CLI_HOME": str(home),
        "NUGET_PACKAGES": str(lab.root / "nuget-packages"),
        "NUGET_HTTP_CACHE_PATH": str(lab.root / "nuget-http-cache"),
        "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
        "DOTNET_NOLOGO": "1",
        "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false",
        # Without these the SDK leaves build servers running after it exits.
        "MSBUILDDISABLENODEREUSE": "1",
        "DOTNET_CLI_USE_MSBUILD_SERVER": "0",
        "UseSharedCompilation": "false",
        "POCKETID_LAB": str(lab.root),
        "POCKETID_LAB_DATA": lab.data_name,
    }
    try:
        result = subprocess.run(
            [str(lab.dotnet), *arguments], cwd=str(REPO), env=environment, check=False, timeout=DOTNET_LIMIT)
    except subprocess.TimeoutExpired:
        raise LabError(f"dotnet {arguments[0]} took more than {DOTNET_LIMIT // 60} minutes.") from None
    if result.returncode:
        raise LabError(f"dotnet {arguments[0]} failed with exit code {result.returncode}.")


def build(lab):
    dotnet(lab, "restore", str(SOLUTION), "--locked-mode")
    dotnet(lab, "build", str(SOLUTION), "--no-restore", "-c", "Release")
    published = REPO / "artifacts" / "publish"
    shutil.rmtree(published, ignore_errors=True)
    dotnet(lab, "publish", str(package.PROJECT), "--no-build", "-c", "Release", "-o", str(published))
    target = package.build_package(published, REPO / "artifacts")
    say(f"Built {target.relative_to(REPO)}.")
    return target


def built_package(lab):
    """The zip to test: the one that was named, or the one of the last build."""
    archive = lab.package or REPO / "artifacts" / f"pocketid_{package.read_meta()['version']}.zip"
    if not archive.is_file():
        raise LabError(f"There is no package {archive}. Run `build` first.")
    return archive


def plugin_folder(lab, prefix, version):
    return lab.jellyfin_data / "data" / "plugins" / f"{prefix}_{version}"


def remove_plugin(lab, folder):
    """Remove a whole plugin folder. Jellyfin writes state into meta.json, so old files must go."""
    if lab.data not in folder.resolve().parents:
        raise LabError(f"Refusing to remove a folder outside the lab data: {folder}")
    if folder.exists():
        shutil.rmtree(folder)


def load_plugin(lab, archive=None):
    archive = archive or lab.package or build(lab)
    if not lab.jellyfin_credentials():
        raise LabError("Jellyfin has not been seeded. Run `start` and `seed` first.")
    stop_process(lab, "jellyfin")
    folder = plugin_folder(lab, "PocketId", package.read_meta()["version"])
    remove_plugin(lab, folder)
    with zipfile.ZipFile(archive) as zipped:
        zipped.extractall(folder)
    start_jellyfin(lab)
    health(lab)


def unload_plugin(lab):
    """Run Jellyfin without the plugin. Its data stays."""
    stop_process(lab, "jellyfin")
    remove_plugin(lab, plugin_folder(lab, "PocketId", package.read_meta()["version"]))
    start_jellyfin(lab)


def enable_plugin(lab, enabled):
    """Enable or disable the plugin as on Jellyfin's plugin page, and restart, which Jellyfin needs for it."""
    meta = package.read_meta()
    jellyfin_api(lab, "POST", f"/Plugins/{meta['guid']}/{meta['version']}/{'Enable' if enabled else 'Disable'}",
                 token=admin_token(lab))
    restart_jellyfin(lab)


def set_up_plugin(lab):
    """Give the plugin its settings, as an administrator would."""
    client = lab.credentials()["pocketId"]["client"]
    jellyfin_api(lab, "PUT", "/PocketId/admin/settings", {
        "publicUrl": lab.jellyfin_url,
        "issuerUrl": lab.pocketid_url,
        "clientId": client["id"],
        "clientSecret": client["secret"],
        "groupName": "jellyfin-users",
        "scimGroupId": lab.credentials()["pocketId"]["groupId"],
        "recoveryAdminId": lab.jellyfin_credentials()["users"]["recovery"]["id"],
    }, admin_token(lab))
    say("Set up the plugin.")


def load_probe(lab):
    """Install the test-only probe plugin next to the real one."""
    built = TESTS / PROBE / "bin" / "Release" / "net10.0"
    meta = package.read_meta()
    assemblies = [f"{PROBE}.dll" if a == "Jellyfin.Plugin.PocketId.dll" else a
                  for a in meta["assemblies"]]
    meta.update({"guid": PROBE_GUID, "name": "Pocket ID lab probe", "assemblies": assemblies})
    stop_process(lab, "jellyfin")
    folder = plugin_folder(lab, "PocketIdProbe", meta["version"])
    remove_plugin(lab, folder)
    folder.mkdir(parents=True)
    for name in assemblies:
        shutil.copy2(built / name, folder / name)
    (folder / "meta.json").write_text(json.dumps(meta), encoding="utf-8")
    start_jellyfin(lab)


def unload_probe(lab):
    stop_process(lab, "jellyfin")
    remove_plugin(lab, plugin_folder(lab, "PocketIdProbe", package.read_meta()["version"]))
    start_jellyfin(lab)


def health(lab, plugin_version=None):
    """Check the servers and that Jellyfin really accepted the plugin, not only that it is up."""
    plugin_version = plugin_version or package.read_meta()["version"]
    for name in SERVERS:
        if not running_pid(lab, name):
            raise LabError(f"{name} is not running.")
        assert_loopback_only(lab, name)
    if http("GET", f"{lab.jellyfin_url}/health") != "Healthy":
        raise LabError("Jellyfin is not healthy.")
    version = http("GET", f"{lab.jellyfin_url}/System/Info/Public")["Version"]
    if not version.startswith(lab.version + "."):
        raise LabError(f"Expected Jellyfin {lab.version}, found {version}.")
    http("GET", f"{lab.pocketid_url}/healthz")

    meta = package.read_meta()
    plugins = jellyfin_api(lab, "GET", "/Plugins", token=admin_token(lab))
    ours = [p for p in plugins if p["Id"].replace("-", "") == meta["guid"].replace("-", "")]
    if len(ours) != 1 or ours[0]["Status"] != "Active" or ours[0]["Version"] != plugin_version:
        raise LabError(f"The plugin is not active in Jellyfin: {ours}")
    say(f"HEALTHY: Jellyfin {version}, Pocket ID, plugin {plugin_version} is Active.")


def check_tools(lab):
    failed = False
    if platform.system() == "Darwin" and platform.machine() == "arm64":
        for name, (algorithm, expected, kind) in DOWNLOADS.items():
            file = lab.root / "downloads" / name
            if not file.is_file():
                say(f"not present  {name}")
                continue
            digest = hashlib.new(algorithm)
            with open(file, "rb") as stream:
                for block in iter(lambda: stream.read(1 << 20), b""):
                    digest.update(block)
            matches = digest.hexdigest() == expected
            failed |= not matches
            note = "matches the published checksum" if kind == "published" else (
                "matches the hash recorded by this project; NO published checksum was found")
            say(f"{'ok' if matches else 'MISMATCH'}  {name}: {note if matches else 'different file'}")
    else:
        say("The recorded hashes are for macOS arm64. Check your own downloads by hand.")
    for tool in (lab.dotnet, lab.jellyfin, lab.ffmpeg, lab.pocketid):
        present = tool.is_file() and os.access(tool, os.X_OK)
        failed |= not present
        say(f"{'ok' if present else 'MISSING'}  {tool.relative_to(lab.root)}")
    if failed:
        raise LabError("Some tools are missing or have changed. See docs/LAB.md.")


def status(lab):
    for name in SERVERS:
        pid = running_pid(lab, name)
        say(f"{name}: {'running, process ' + str(pid) if pid else 'stopped'}")


# --------------------------------------------------------------------------------- one-shot runs


def everything(lab, archive=None):
    """Build, start two clean servers, load the plugin and check it. Leaves the servers running."""
    archive = archive or lab.package or build(lab)  # First, so that a broken build does not cost the existing lab data.
    stop(lab)
    reset(lab)
    start(lab)
    seed(lab)
    load_plugin(lab, archive)
    set_up_plugin(lab)


# `dotnet test` succeeds when a filter matches nothing, unless it is told not to.
FAIL_WITHOUT_TESTS = ["--", "RunConfiguration.TreatNoTestsAsError=true"]


def lab_tests(lab, trait):
    dotnet(lab, "test", str(TESTS / "Jellyfin.Plugin.PocketId.LabTests"), "--no-build",
           "-c", "Release", "--filter", f"Lab={trait}", "--logger", "console;verbosity=detailed",
           *FAIL_WITHOUT_TESTS)


def check_empty_rounds_fail(lab):
    """Prove that a round without tests cannot pass, for example after a trait was renamed."""
    say("The next run has no tests and must fail.")
    try:
        lab_tests(lab, "NoSuchRound")
    except LabError:
        return
    raise LabError("A test round without tests passed.")


def unit_tests(lab):
    dotnet(lab, "test", str(TESTS / "Jellyfin.Plugin.PocketId.Tests"), "--no-build", "-c", "Release",
           "--logger", "console;verbosity=detailed", *FAIL_WITHOUT_TESTS)


def rounds(lab):
    """Run every lab round on this instance, from clean data. Needs a finished build. Always stops the servers."""
    try:
        archive = built_package(lab)
        everything(lab, archive)
        check_empty_rounds_fail(lab)
        lab_tests(lab, "Plugin")
        restart_jellyfin(lab)
        lab_tests(lab, "AfterRestart")
        restart_jellyfin(lab, BASE_PATH)
        lab_tests(lab, "BasePath")
        restart_jellyfin(lab, "")
        load_probe(lab)
        lab_tests(lab, "Probe")
        unload_probe(lab)
        lab_tests(lab, "ProbeRemoved")
        lab_tests(lab, "Scim")
        lab_tests(lab, "NewAccounts")
        lab_tests(lab, "SignOut")
        lab_tests(lab, "Passwords")
        lab_tests(lab, "BeforeStop")
        restart_jellyfin(lab)
        lab_tests(lab, "PasswordsRestarted")
        enable_plugin(lab, False)
        lab_tests(lab, "Disabled")
        enable_plugin(lab, True)
        health(lab)
        lab_tests(lab, "PasswordsRestarted")
        unload_plugin(lab)
        lab_tests(lab, "Stopped")
        load_plugin(lab, archive)
        lab_tests(lab, "AfterStop")
        lab_tests(lab, "Logs")
        health(lab)
    finally:
        stop(lab)


# ----------------------------------------------------------------------------- installing and updating


CATALOGUE_PATH = "/releases/latest/download/repository.json"


@contextlib.contextmanager
def catalogue(lab):
    """A plugin repository on localhost. It answers as GitHub does for the files of a release: with a redirect, and
    without saying that the file is JSON. Yields the files that it serves, by path."""
    files = {}

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            stored = self.path[len("/stored"):] if self.path.startswith("/stored/") else None
            content = files.get(stored or self.path)
            self.send_response(404 if content is None else 200 if stored else 302)
            if content is not None and not stored:
                self.send_header("Location", f"/stored{self.path}")
            body = content if content is not None and stored else b""
            self.send_header("Content-Type", "application/octet-stream")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *arguments):
            pass

    if not port_is_free(lab.catalogue_port):
        raise LabError(f"Port {lab.catalogue_port} is in use by something else.")
    server = ThreadingHTTPServer(("127.0.0.1", lab.catalogue_port), Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    try:
        yield files
    finally:
        server.shutdown()
        server.server_close()


def package_meta(archive):
    with zipfile.ZipFile(archive) as zipped:
        return json.loads(zipped.read("meta.json"))


def older_package(lab, archive):
    """The same plugin with a lower version, for trying an update when no older package is given."""
    target = lab.data / "run" / "pocketid_0.9.0.0.zip"
    with zipfile.ZipFile(archive) as source, zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as copy:
        for name in source.namelist():
            content = source.read(name)
            if name == "meta.json":
                content = json.dumps({**json.loads(content), "version": "0.9.0.0"}).encode()
            copy.writestr(name, content)
    return target


def offer(lab, files, archive, older=None):
    """Put a package into the catalogue, as at a release. Jellyfin reads the file that scripts/release.py makes."""
    base = f"http://localhost:{lab.catalogue_port}/releases"
    picture = f"http://localhost:{lab.catalogue_port}/docs/assets/logo.png"
    files[urllib.parse.urlsplit(picture).path] = package.LOGO.read_bytes()
    if older is None:
        url = f"{base}/download/current/{archive.name}"
        content = release.repository(archive, url, picture)
    else:
        url = f"{base}/download/older/{older.name}"
        [entry] = release.repository(archive, f"{base}/download/current/{archive.name}", picture)
        old = {**entry["versions"][0], "version": package_meta(older)["version"], "sourceUrl": url, "checksum": package.md5(older)}
        content = [{**entry, "versions": [old]}]
    files[urllib.parse.urlsplit(url).path] = (older or archive).read_bytes()
    files[CATALOGUE_PATH] = json.dumps(content).encode()
    return content


def add_repository(lab):
    """What the page "Repositories" does."""
    jellyfin_api(lab, "POST", "/Repositories", [{
        "Name": "Pocket ID", "Url": f"http://localhost:{lab.catalogue_port}{CATALOGUE_PATH}", "Enabled": True}], admin_token(lab))


def install_from_catalogue(lab):
    """Click "Install" on the plugin's page. Return its version. Jellyfin uses it after a restart."""
    token, guid = admin_token(lab), package.read_meta()["guid"]
    [offered] = [p for p in jellyfin_api(lab, "GET", "/Packages", token=token) if p["guid"].replace("-", "") == guid.replace("-", "")]
    query = urllib.parse.urlencode({
        "assemblyGuid": guid, "version": offered["versions"][0]["version"], "repositoryUrl": offered["versions"][0]["repositoryUrl"]})
    jellyfin_api(lab, "POST", f"/Packages/Installed/{urllib.parse.quote(offered['name'])}?{query}", token=token)
    return offered["versions"][0]["version"]


def expect_picture(lab, version):
    """The catalogue names a picture, and Jellyfin has one for the installed plugin."""
    token, guid = admin_token(lab), package.read_meta()["guid"].replace("-", "")
    [offered] = [p for p in jellyfin_api(lab, "GET", "/Packages", token=token) if p["guid"].replace("-", "") == guid]
    if offered.get("imageUrl") != f"http://localhost:{lab.catalogue_port}/docs/assets/logo.png":
        raise LabError(f"The catalogue has not the picture's address: {offered.get('imageUrl')}")
    [installed] = [p for p in jellyfin_api(lab, "GET", "/Plugins", token=token)
                   if p["Id"].replace("-", "") == guid and p["Version"] == version]
    if not installed["HasImage"]:
        raise LabError("Jellyfin says that the plugin has no picture.")
    # Without a token: Jellyfin's pages load the picture as any image.
    if http("GET", f"{lab.jellyfin_url}/Plugins/{installed['Id']}/{version}/Image", raw=True) != package.LOGO.read_bytes():
        raise LabError("Jellyfin's picture of the plugin is not logo.png.")
    say(f"The catalogue and the installed plugin {version} have the picture.")


def plugin_folders(lab):
    """The names of all folders in Jellyfin's plugins folder that hold this plugin, in any version."""
    folder = lab.jellyfin_data / "data" / "plugins"
    return sorted(f.parent.name for f in folder.glob("*/meta.json")
                  if json.loads(f.read_text(encoding="utf-8"))["guid"] == package.read_meta()["guid"])


def expect_folders(lab, *versions):
    expected = sorted(f"{package.read_meta()['name']}_{version}" for version in versions)
    if plugin_folders(lab) != expected:
        raise LabError(f"Expected the plugin in {expected}, found {plugin_folders(lab)}.")


def run_task(lab, key):
    """Run one of Jellyfin's scheduled tasks and wait for its end."""
    token = admin_token(lab)

    def task():
        return next(t for t in jellyfin_api(lab, "GET", "/ScheduledTasks", token=token) if t["Key"] == key)

    before = (task().get("LastExecutionResult") or {}).get("EndTimeUtc")
    jellyfin_api(lab, "POST", f"/ScheduledTasks/Running/{task()['Id']}", token=token)
    wait_until(f"the task {key}", lambda: task()["State"] == "Idle"
               and (task().get("LastExecutionResult") or {}).get("EndTimeUtc") != before, 60)


def timed(what, action):
    started = time.monotonic()
    result = action()
    say(f"TIME {what}: {time.monotonic() - started:.1f} seconds")
    return result


def install_test(lab, older=None):
    """Install the plugin from a catalogue on localhost, then update an older version of it. Always stops the servers."""
    archive = built_package(lab)
    current = package_meta(archive)["version"]
    try:
        with catalogue(lab) as files:
            stop(lab)
            reset(lab)
            start(lab)
            seed(lab)

            # A package that is not the one in the repository file is not installed.
            wrong = offer(lab, files, archive)
            wrong[0]["versions"][0]["checksum"] = "0" * 32
            files[CATALOGUE_PATH] = json.dumps(wrong).encode()
            add_repository(lab)
            try:
                install_from_catalogue(lab)
            except HttpFailure:
                pass
            expect_folders(lab)
            say("A package with a wrong checksum was refused.")

            offer(lab, files, archive)
            timed("installing from the catalogue", lambda: install_from_catalogue(lab))
            expect_folders(lab, current)
            timed("restarting Jellyfin", lambda: restart_jellyfin(lab))
            health(lab, current)
            expect_picture(lab, current)
            set_up_plugin(lab)
            lab_tests(lab, "Installed")

            # Now somebody who has an older version.
            stop(lab)
            reset(lab)
            start(lab)
            seed(lab)
            # The page takes the version from the DLL, and only a package that is really older has another one there.
            shown = package_meta(older)["version"] if older else current
            older = older or older_package(lab, archive)
            before = package_meta(older)["version"]
            offer(lab, files, archive, older)
            add_repository(lab)
            install_from_catalogue(lab)
            restart_jellyfin(lab)
            expect_folders(lab, before)
            health(lab, shown)
            set_up_plugin(lab)
            lab_tests(lab, "BeforeUpdate")

            offer(lab, files, archive)
            timed("updating with Jellyfin's task", lambda: run_task(lab, "PluginUpdates"))
            expect_folders(lab, before, current)
            since = log_time()
            timed("restarting Jellyfin", lambda: restart_jellyfin(lab))
            health(lab, current)
            expect_folders(lab, current)
            expect_picture(lab, current)
            lab_tests(lab, "AfterUpdate")
            check_log(lab, since)
        say(f"INSTALLED {current} from the catalogue, and UPDATED {before} to {current}, on Jellyfin {lab.version}.")
    finally:
        stop(lab)


LOG_ENTRY = re.compile(r"^\[([\d-]+ [\d:]+)\.\d+ [+-][\d:]+\] \[(ERR|FTL)\] \[\d+\] (\S+): (.*)$")


def log_time():
    """Now, as Jellyfin writes it in its log."""
    return datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S")


def check_log(lab, since):
    """Fail if Jellyfin logged a fatal error since then, or an error that is not just the refusal of a request."""
    entries = []
    for file in sorted((lab.jellyfin_data / "log").glob("log_*.log")):
        with open(file, encoding="utf-8", errors="replace") as lines:
            entries += [match.groups()[1:] for match in map(LOG_ENTRY.match, lines) if match and match[1] >= since]
    # Jellyfin logs a request that it refuses, such as a wrong password, as an error of this part.
    other = [entry for entry in entries if entry[0] == "FTL" or entry[1] != "Jellyfin.Api.Middleware.ExceptionMiddleware"]
    for level, source, text in other:
        say(f"{level} {source}: {text[:200]}")
    if other:
        raise LabError(f"Jellyfin logged {len(other)} errors.")
    say(f"The log has no fatal error, and no error but {len(entries)} refused requests.")


def update_test(lab, version):
    """Move a Jellyfin with its data to another version, and back with a backup. Always stops the servers."""
    newer = Lab(lab.root, version, lab.instance, data_version=lab.data_version)
    # Not in lab.data, where the tests expect to find only one server's files.
    backup = lab.root / f"{lab.data_name}-backup"
    try:
        everything(lab, built_package(lab))
        lab_tests(lab, "BeforeUpdate")
        stop_process(lab, "jellyfin")
        remove_backup(lab, backup)
        timed("backing up", lambda: shutil.copytree(lab.jellyfin_data, backup, symlinks=True))
        (backup / MARKER).touch()

        since = log_time()
        timed(f"starting Jellyfin {newer.version} on the data of {lab.version}", lambda: start_jellyfin(newer))
        health(newer)
        lab_tests(newer, "AfterUpdate")
        check_log(newer, since)
        say(f"UPDATED Jellyfin {lab.version} to {newer.version}.")

        # As if something had gone wrong: the old version again, with the backup in the same place.
        stop_process(newer, "jellyfin")
        shutil.rmtree(lab.jellyfin_data)
        timed("restoring", lambda: shutil.copytree(backup, lab.jellyfin_data, symlinks=True))
        (lab.jellyfin_data / MARKER).unlink()
        since = log_time()
        start_jellyfin(lab)
        health(lab)
        lab_tests(lab, "AfterRestore")
        check_log(lab, since)
        say(f"RESTORED Jellyfin {lab.version}.")
        remove_backup(lab, backup)
    finally:
        stop(lab)


def remove_backup(lab, backup):
    if backup.is_symlink() or (backup.exists() and not (backup / MARKER).is_file()):
        raise LabError(f"{backup} exists but this script did not create it.")
    if backup.exists():
        shutil.rmtree(backup)


PART_LIMIT = 45 * 60


def run_parts(parts, serial=False):
    """Run independent commands, at the same time unless told otherwise. Every part runs to its end,
    also after another has failed, so that nothing is left half done. Fails if any part failed."""
    results = {}

    def run(name, command):
        process = subprocess.Popen(
            [str(part) for part in command], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
        # SIGINT and not SIGKILL: a part that takes too long still has to stop its servers.
        limit = threading.Timer(PART_LIMIT, process.send_signal, [signal.SIGINT])
        limit.daemon = True
        limit.start()
        try:
            for line in process.stdout:
                print(f"[{name}] {line.rstrip()}", flush=True)
            results[name] = process.wait()
        finally:
            limit.cancel()

    threads = [threading.Thread(target=run, args=part, name=part[0]) for part in parts.items()]
    for thread in threads:
        thread.start()
        if serial:
            thread.join()
    for thread in threads:
        thread.join()
    failed = [name for name in parts if results.get(name) != 0]
    for name in parts:
        say(f"{'FAILED' if name in failed else 'passed'}  {name}")
    if failed:
        raise LabError(f"Failed: {', '.join(failed)}.")


def verify(labs, serial=False):
    """Build once, then run the script tests, the unit tests and the lab rounds of each Jellyfin version.
    After that install and update the plugin in each version and, with two versions, update Jellyfin itself."""
    for lab in labs:
        stop(lab)
    build(labs[0])
    script = [sys.executable, REPO / "scripts" / "lab.py", "--lab", labs[0].root]
    parts = {
        "scripts": [sys.executable, REPO / "scripts" / "test_scripts.py", "-v"],
        "unit": [*script, "unit-tests"],
    }
    for lab in labs:
        parts[f"jellyfin {lab.version}"] = [
            *script, "--jellyfin", lab.version, "--instance", str(lab.instance), "rounds"]
    run_parts(parts, serial)

    parts = {}
    for lab in labs:
        parts[f"install {lab.version}"] = [
            *script, "--jellyfin", lab.version, "--instance", str(lab.instance), "install-test"]
    if len(labs) > 1 and labs[-1].instance < MAX_INSTANCES:
        parts[f"update {labs[0].version} to {labs[-1].version}"] = [
            *script, "--jellyfin", f"{labs[0].version},{labs[-1].version}", "--instance", str(labs[-1].instance + 1),
            "update-test"]
    run_parts(parts, serial)
    say("VERIFIED")


COMMANDS = {
    "all": (everything, "build, reset, start, seed, load the plugin and check health"),
    "verify": (verify, "build, then every test from a clean start; takes several versions"),
    "rounds": (rounds, "the lab rounds of `verify` for one version, without building"),
    "unit-tests": (unit_tests, "the unit tests, without building"),
    "install-test": (install_test, "install the plugin from a catalogue and update an older version, without building"),
    "update-test": (update_test, "move Jellyfin with its data to a newer version and back; takes two versions"),
    "start": (start, "start both servers"),
    "stop": (stop, "stop the servers this script started"),
    "status": (status, "show what is running"),
    "reset": (reset, "delete the lab's data folder"),
    "seed": (seed, "finish both setup wizards and create users, media and an OIDC client"),
    "build": (build, "build and package the plugin"),
    "load-plugin": (load_plugin, "build, install into Jellyfin, restart it and check health"),
    "load-probe": (load_probe, "install the test-only probe plugin"),
    "unload-probe": (unload_probe, "remove the probe plugin"),
    "health": (health, "check the servers and the plugin"),
    "check-tools": (check_tools, "check the downloaded tools and their hashes"),
}


def main(argv=None):
    parser = argparse.ArgumentParser(
        description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="commands:\n" + "\n".join(f"  {n:<13}{h}" for n, (_, h) in COMMANDS.items())
        + "\n  dotnet ...   run the lab's .NET SDK, for example: dotnet build")
    parser.add_argument("--lab", default=os.environ.get("POCKETID_LAB"),
                        help="lab folder (default: $POCKETID_LAB)")
    parser.add_argument("--jellyfin", default=os.environ.get("POCKETID_LAB_JELLYFIN", "12.0"),
                        metavar="VERSION", help="Jellyfin version to run (default: 12.0). "
                        "`verify` takes several, such as 12.0,12.4, and runs them side by side. "
                        "`update-test` takes the old and the new one")
    parser.add_argument("--instance", type=int, default=1, metavar="N",
                        help=f"which pair of servers, 1 to {MAX_INSTANCES} (default: 1). Each has its own "
                        "ports and data folder")
    parser.add_argument("--package", metavar="ZIP", help="test this finished package and do not build one")
    parser.add_argument("--older-package", metavar="ZIP",
                        help="the package that `install-test` updates (default: the same plugin with a lower version)")
    parser.add_argument("--serial", action="store_true", help="make `verify` run one part after another")
    parser.add_argument("command", choices=[*COMMANDS, "dotnet"], metavar="command")
    parser.add_argument("arguments", nargs=argparse.REMAINDER, help=argparse.SUPPRESS)
    options = parser.parse_args(argv)
    try:
        if not options.lab:
            raise LabError("Set POCKETID_LAB or pass --lab. See docs/LAB.md.")
        versions = options.jellyfin.split(",") if options.command in ("verify", "update-test") else [options.jellyfin]
        if len(set(versions)) != len(versions):
            raise LabError("Name each Jellyfin version once.")
        # The two versions of update-test take turns on the same data.
        step = 0 if options.command == "update-test" else 1
        labs = [Lab(options.lab, version, options.instance + i * step) for i, version in enumerate(versions)]
        lab = labs[0]
        for each in labs:
            if options.package:
                each.package = Path(options.package).resolve()
                built_package(each)
        if options.command == "dotnet":
            dotnet(lab, *options.arguments)
        elif options.arguments:
            raise LabError(f"Unexpected arguments: {options.arguments}")
        elif options.command == "verify":
            if options.package:
                raise LabError("`verify` builds its own package. Use --package with `rounds` or `install-test`.")
            verify(labs, options.serial)
        elif options.command == "update-test":
            if len(labs) != 2:
                raise LabError("Name two versions, the old one first: --jellyfin 12.0,12.4 update-test")
            update_test(lab, labs[1].version)
        elif options.command == "install-test":
            install_test(lab, Path(options.older_package).resolve() if options.older_package else None)
        else:
            COMMANDS[options.command][0](lab)
    except (LabError, package.PackageError) as error:
        sys.exit(f"[lab] error: {error}")
    except KeyboardInterrupt:
        sys.exit("[lab] interrupted")
    except subprocess.CalledProcessError as error:
        sys.exit(f"[lab] error: {Path(error.cmd[0]).name} failed with exit code {error.returncode}")


if __name__ == "__main__":
    main()
