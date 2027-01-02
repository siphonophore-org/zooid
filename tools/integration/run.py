#!/usr/bin/env python3
"""Integration tests for Zooid against a three server Jellyfin pool in Docker.

Usage:
  run.py test        build the plugin, start the pool, seed it, connect it, run every scenario
  run.py up          build, start, and seed only, leaving the pool running for manual use
  run.py down        stop the pool, keeping its state
  run.py reset       stop the pool and delete all state, media, and credentials
  run.py scenarios   run the scenarios against an already seeded pool

Only the standard library is used. Docker and the dotnet SDK must be on the path.
"""
import datetime
import functools
import hashlib
import json
import re
import os
import shutil
import struct
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
STATE = os.path.join(HERE, ".state")
PLUGIN_DIR = os.path.join(HERE, ".plugin")
PUBLISH_DIR = os.path.join(HERE, ".publish")
CREDS = os.path.join(STATE, "credentials.json")
IMAGE = os.environ.get("JELLYFIN_IMAGE", "jellyfin/jellyfin:12.4.20261026-211555")
PLUGIN_GUID = "d25d4326-c40f-450a-95d1-377254a318ac"

PLUGIN_VERSION = next(
    line.split(":", 1)[1].strip().strip('"')
    for line in open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "build.yaml"))
    if line.startswith("version:"))

SERVERS = {
    "source-a": {"port": 8111, "internal": "http://source-a:8096", "role": "source"},
    "source-b": {"port": 8112, "internal": "http://source-b:8096", "role": "source"},
    "local": {"port": 8113, "internal": "http://local:8096", "role": "local"},
}

# Each server's libraries, by name: the collection type and the files it holds as (relative path,
# seconds). Source A holds movies only. Source B holds movies and a show, so sync is exercised per
# type. The shared movie differs in length per server so the winning copy is recognizable by size.
LIBRARIES = {
    "source-a": {
        "Movies": ("movies", [("Shared Movie (2020)/Shared Movie (2020).mp4", 2), ("Only A (2021)/Only A (2021).mp4", 2)]),
    },
    "source-b": {
        "Movies": ("movies", [("Shared Movie (2020)/Shared Movie (2020).mp4", 3), ("Only B (2022)/Only B (2022).mp4", 2)]),
        "Shows": ("tvshows", [
            ("Test Show (2023)/Season 01/Test Show (2023) - S01E01 - Pilot.mp4", 2),
            ("Test Show (2023)/Season 01/Test Show (2023) - S01E02 - Second.mp4", 2),
        ]),
    },
    "local": {"Movies": ("movies", []), "Shows": ("tvshows", [])},
}

# Metadata seeded on the sources after their scans, so every module has something to carry over.
ONLY_A_METADATA = {
    "Overview": "A film that exists only on source A.",
    "Genres": ["Drama", "Testing"],
    "Tags": ["zooid"],
    "Studios": [{"Name": "Test Studio"}],
    "People": [{"Name": "Alice Actor", "Type": "Actor", "Role": "Lead"}, {"Name": "Bob Director", "Type": "Director"}],
}
PILOT_METADATA = {
    "Overview": "The pilot episode, which exists only on source B.",
    "People": [{"Name": "Carol Actor", "Type": "Actor", "Role": "Guest"}],
}
ALICE_BIO = "Alice Actor was born to star in integration tests."

LIBRARY_OPTIONS = {
    "LibraryOptions": {
        "EnableInternetProviders": False,
        "EnableRealtimeMonitor": False,
        "EnableChapterImageExtraction": False,
        "EnableTrickplayImageExtraction": False,
        "ExtractTrickplayImagesDuringLibraryScan": False,
        "SaveLocalMetadata": False,
        "TypeOptions": [{"Type": "Movie", "MetadataFetchers": [], "MetadataFetcherOrder": [], "ImageFetchers": [], "ImageFetcherOrder": []}],
    }
}


# --------------------------------------------------------------------------------------------------
# Small helpers
# --------------------------------------------------------------------------------------------------

def log(msg):
    """Prints a line and flushes it."""
    print(msg, flush=True)


def run(cmd, cwd=None, check=True, capture=False):
    """Runs a command, and exits with its output when it fails and check is set."""
    result = subprocess.run(cmd, cwd=cwd or HERE, check=False, text=True, capture_output=capture)
    if check and result.returncode != 0:
        raise SystemExit(f"command failed ({result.returncode}): {' '.join(cmd)}\n{result.stdout if capture else ''}{result.stderr if capture else ''}")
    return result


def read_build_yaml():
    """Reads the plugin name, version, target ABI, and artifacts from build.yaml."""
    info = {"artifacts": []}
    in_artifacts = False
    with open(os.path.join(REPO, "build.yaml"), encoding="utf-8") as f:
        for raw in f:
            line = raw.rstrip("\n")
            if line.startswith("artifacts:"):
                in_artifacts = True
                continue
            if in_artifacts:
                if line.startswith("- "):
                    info["artifacts"].append(line[2:].strip().strip('"'))
                    continue
                if line and not line.startswith(" "):
                    in_artifacts = False
            for key in ("name", "guid", "version", "targetAbi"):
                if line.startswith(key + ":"):
                    info[key] = line.split(":", 1)[1].strip().strip('"')
    return info


class Api:
    """Minimal Jellyfin client over urllib, one per server."""

    def __init__(self, name, port, device):
        """Initializes a client for one server."""
        self.name = name
        self.base = f"http://127.0.0.1:{port}"
        self.device = device
        self.token = None
        self.version = PLUGIN_VERSION
        self.protocol = "1"

    def _headers(self):
        """Returns the authorization and protocol headers for a request."""
        auth = f'MediaBrowser Client="ZooidIT", Device="runner", DeviceId="{self.device}", Version="1.0"'
        if self.token:
            auth += f', Token="{self.token}"'
        return {"Authorization": auth, "Content-Type": "application/json", "Accept": "application/json", "X-Zooid-Version": self.version, "X-Zooid-Protocol": self.protocol, "X-Zooid-Min-Protocol": self.protocol}

    def call(self, method, path, body=None, expect=None, raw=False, timeout=60):
        """Sends a request and returns the status and parsed body, retrying a dropped connection."""
        data = None if body is None else json.dumps(body).encode()
        # A server that just started answers its public info endpoint a moment before it accepts
        # other requests, so a dropped connection is retried a few times before it counts.
        for attempt in range(6):
            req = urllib.request.Request(self.base + path, data=data, method=method, headers=self._headers())
            try:
                with urllib.request.urlopen(req, timeout=timeout) as resp:
                    content = resp.read()
                    status = resp.status
                break
            except urllib.error.HTTPError as e:
                content = e.read()
                status = e.code
                break
            except (urllib.error.URLError, ConnectionError, TimeoutError, OSError):
                if attempt == 5:
                    raise
                time.sleep(3)
        if expect is not None and status != expect:
            raise AssertionError(f"{self.name}: {method} {path} returned {status}: {content[:300]!r}")
        if raw:
            return status, content
        if not content:
            return status, None
        try:
            return status, json.loads(content)
        except ValueError:
            return status, content

    def get(self, path, expect=200):
        """Sends a GET and returns the parsed body."""
        return self.call("GET", path, expect=expect)[1]

    def post(self, path, body=None, expect=None):
        """Sends a POST and returns the status and parsed body."""
        return self.call("POST", path, body, expect=expect)

    def wait_ready(self, timeout=240):
        """Waits until the server answers its public info route."""
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            try:
                status, info = self.call("GET", "/System/Info/Public")
                if status == 200 and info:
                    # The public route answers while startup runs, and other routes answer 503 until it ends.
                    branding, _ = self.call("GET", "/Branding/Configuration")
                    if branding == 200:
                        return info
            except (urllib.error.URLError, ConnectionError, TimeoutError, OSError):
                pass
            time.sleep(2)
        raise SystemExit(f"{self.name} did not come up within {timeout}s")


# --------------------------------------------------------------------------------------------------
# Build and pool lifecycle
# --------------------------------------------------------------------------------------------------

def build_plugin():
    """Publishes the plugin and copies it into the folder the containers mount, returning that folder's name."""
    info = read_build_yaml()
    folder = f"{info['name']}_{info['version']}"
    log(f"== building plugin {info['version']} for ABI {info['targetAbi']}")
    project = os.path.join(REPO, "Jellyfin.Plugin.Zooid", "Jellyfin.Plugin.Zooid.csproj")
    shutil.rmtree(PUBLISH_DIR, ignore_errors=True)
    run(["dotnet", "publish", project, "-c", "Release", "-o", PUBLISH_DIR, f"-p:Version={info['version']}", "--nologo", "-v", "quiet"], cwd=REPO)
    shutil.rmtree(PLUGIN_DIR, ignore_errors=True)
    os.makedirs(PLUGIN_DIR)
    for artifact in info["artifacts"]:
        shutil.copy(os.path.join(PUBLISH_DIR, artifact), PLUGIN_DIR)
    logo = os.path.join(REPO, "Jellyfin.Plugin.Zooid", "Assets", "Logo.png")
    if os.path.exists(logo):
        shutil.copy(logo, os.path.join(PLUGIN_DIR, "Logo.png"))
    meta = {
        "guid": info["guid"],
        "name": info["name"],
        "version": info["version"],
        "targetAbi": info["targetAbi"],
        "timestamp": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "status": "Active",
        "autoUpdate": True,
        "imagePath": "Logo.png",
        "assemblies": [a for a in info["artifacts"] if a.endswith(".dll")],
    }
    with open(os.path.join(PLUGIN_DIR, "meta.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, indent=2)
    return folder


def compose(*args, folder=None):
    """Runs docker compose for the pool with the image and plugin folder set."""
    env = dict(os.environ, JELLYFIN_IMAGE=IMAGE)
    if folder:
        env["PLUGIN_FOLDER"] = folder
    elif os.path.exists(os.path.join(PLUGIN_DIR, "meta.json")):
        with open(os.path.join(PLUGIN_DIR, "meta.json"), encoding="utf-8") as f:
            m = json.load(f)
        env["PLUGIN_FOLDER"] = f"{m['name']}_{m['version']}"
    # A fixed project name keeps every run on the same containers, whatever folder or shell starts it.
    subprocess.run(["docker", "compose", "-p", "zooidpool", *args], cwd=HERE, check=True, env=env)


def ffmpeg(out_dir, *args):
    """Runs the ffmpeg inside the Jellyfin image with out_dir mounted at /out, so the host needs nothing."""
    cmd = [
        "docker", "run", "--rm", "-v", f"{out_dir}:/out", "--entrypoint", "/usr/lib/jellyfin-ffmpeg/ffmpeg", IMAGE,
        "-loglevel", "error", "-y", *args,
    ]
    # A folder emptied a moment ago can reach the container as a stale mount, so a failed write is tried again.
    for _ in range(2):
        os.makedirs(out_dir, exist_ok=True)
        if run(cmd, check=False).returncode == 0:
            return
        time.sleep(2)
    run(cmd)


def seed_media():
    """Generates every library's files and a few solid color images for image sync."""
    media_root = os.path.join(STATE, "media")
    for server, libraries in LIBRARIES.items():
        for library, (_, files) in libraries.items():
            os.makedirs(os.path.join(media_root, server, library), exist_ok=True)
            os.makedirs(os.path.join(media_root, "source-b-copies"), exist_ok=True)
            for relative, seconds in files:
                target = os.path.join(media_root, server, library, relative)
                if os.path.exists(target):
                    continue
                folder = os.path.dirname(target)
                os.makedirs(folder, exist_ok=True)
                log(f"   generating {server}/{library}/{relative} ({seconds}s)")
                ffmpeg(folder,
                       "-f", "lavfi", "-i", f"testsrc=duration={seconds}:size=64x64:rate=10",
                       "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono", "-t", str(seconds),
                       "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{os.path.basename(target)}")
    # An external subtitle, so companion downloads and the API tests have one to fetch.
    subtitle = os.path.join(media_root, "source-a", "Movies", "Only A (2021)", "Only A (2021).en.srt")
    if not os.path.exists(subtitle):
        with open(subtitle, "w", encoding="utf-8") as f:
            f.write("1\n00:00:00,000 --> 00:00:01,000\nOnly A\n")
    images = os.path.join(STATE, "images")
    os.makedirs(images, exist_ok=True)
    for color in ("red", "blue", "green"):
        if not os.path.exists(os.path.join(images, f"{color}.png")):
            ffmpeg(images, "-f", "lavfi", "-i", f"color=c={color}:s=96x144", "-frames:v", "1", f"/out/{color}.png")


def image_base64(color):
    """Returns a test image as base64."""
    import base64
    with open(os.path.join(STATE, "images", f"{color}.png"), "rb") as f:
        return base64.b64encode(f.read()).decode()


def load_creds():
    """Loads the saved credentials, or makes a new password when there are none."""
    if os.path.exists(CREDS):
        with open(CREDS, encoding="utf-8") as f:
            return json.load(f)
    return {"password": uuid.uuid4().hex[:16], "servers": {}}


def save_creds(creds):
    """Saves the credentials file."""
    os.makedirs(STATE, exist_ok=True)
    with open(CREDS, "w", encoding="utf-8") as f:
        json.dump(creds, f, indent=2)


def connect(name):
    """Returns an Api for one server in the pool."""
    return Api(name, SERVERS[name]["port"], f"it-{name}")


def setup_pool():
    """Completes each wizard once, creates the libraries and the viewer, connects the pool, and records everything."""
    creds = load_creds()
    apis = {}
    for name, spec in SERVERS.items():
        api = connect(name)
        info = api.wait_ready()
        entry = creds["servers"].setdefault(name, {})
        if not info.get("StartupWizardCompleted"):
            log(f"== {name}: completing startup wizard")
            api.post("/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"}, expect=204)
            api.get("/Startup/User")
            api.post("/Startup/User", {"Name": "admin", "Password": creds["password"]}, expect=204)
            api.post("/Startup/RemoteAccess", {"EnableRemoteAccess": True, "EnableAutomaticPortMapping": False}, expect=204)
            api.post("/Startup/Complete", expect=204)
            time.sleep(2)
        status, auth = api.post("/Users/AuthenticateByName", {"Username": "admin", "Pw": creds["password"]}, expect=200)
        api.token = auth["AccessToken"]
        entry["userId"] = auth["User"]["Id"]
        sysconfig = api.get("/System/Configuration")
        if sysconfig.get("ServerName") != name:
            sysconfig["ServerName"] = name
            api.post("/System/Configuration", sysconfig, expect=204)
        entry["libraries"] = {}
        for library, (kind, _) in LIBRARIES[name].items():
            folders = api.get("/Library/VirtualFolders")
            found = next((v for v in folders if v["Name"] == library), None)
            if found is None:
                log(f"== {name}: creating {library} library")
                options = json.loads(json.dumps(LIBRARY_OPTIONS))
                options["LibraryOptions"]["TypeOptions"] = [{"Type": t, "MetadataFetchers": [], "MetadataFetcherOrder": [], "ImageFetchers": [], "ImageFetcherOrder": []} for t in ("Movie", "Series", "Season", "Episode")]
                api.post(f"/Library/VirtualFolders?name={library}&collectionType={kind}&refreshLibrary=false&paths=%2Fmedia%2F{library}", options, expect=204)
                folders = api.get("/Library/VirtualFolders")
                found = next(v for v in folders if v["Name"] == library)
            entry["libraries"][library] = found["ItemId"]
        api.post("/Library/Refresh", None, expect=204)
        viewer = next((u for u in api.get("/Users") if u["Name"] == "viewer"), None)
        if viewer is None:
            log(f"== {name}: creating viewer user")
            status, viewer = api.post("/Users/New", {"Name": "viewer"}, expect=200)
        entry["viewerId"] = viewer["Id"]
        apis[name] = api
    save_creds(creds)
    connect_pool(creds, apis, list(SERVERS))
    for name, libraries in LIBRARIES.items():
        for library, (kind, files) in libraries.items():
            if files:
                wait_items(apis[name], "Movie" if kind == "movies" else "Episode", len(files))
    seed_metadata(creds, apis)
    return creds, apis


def overview_of(api):
    """Returns a server's Connections overview."""
    return api.get("/Zooid/Connections")


def join(apis, host, joiner, accept_on_use=True):
    """Connects two servers: the host makes a join code for its own address and the joiner uses it. Returns the join's answer."""
    _, made = apis[host].post("/Zooid/Connections/Codes", {"Url": SERVERS[host]["internal"], "AcceptOnUse": accept_on_use}, expect=200)
    assert made["Status"] == 200, f"{host} could not make a join code: {made['Message']}"
    _, joined = apis[joiner].post("/Zooid/Connections/Join", {"Code": made["Message"], "AllowPrivateNetwork": True}, expect=200)
    return dict(joined, Code=made["Message"])


def connect_pool(creds, apis, names):
    """Sets each server's own address and Plays as, then joins every pair that is not connected yet."""
    for name in names:
        api = apis[name]
        config = plugin_config(api)
        config["OwnUrls"] = [SERVERS[name]["internal"]]
        config["PlaysAsUserId"] = creds["servers"][name]["userId"]
        config["BlockedServerIds"] = []
        api.post(f"/Plugins/{PLUGIN_GUID}/Configuration", config, expect=204)
        creds["servers"][name]["zooidId"] = overview_of(api)["ServerId"]
    save_creds(creds)
    for i, host in enumerate(names):
        for joiner in names[i + 1:]:
            if entry_of(plugin_config(apis[host]), creds, joiner) and entry_of(plugin_config(apis[joiner]), creds, host):
                continue
            log(f"== joining {joiner} to {host}")
            joined = join(apis, host, joiner)
            assert joined["Status"] == 200, f"{joiner} could not join {host}: {joined['Message']}"
    for name in names:
        reset_connections(creds, apis[name], name)


def wait_items(api, item_type, count, timeout=180):
    """Waits for a library to list the expected items, kicking a fresh scan if the first one was skipped."""
    deadline = time.monotonic() + timeout
    next_kick = time.monotonic() + 30
    while time.monotonic() < deadline:
        result = api.get(f"/Items?IncludeItemTypes={item_type}&Recursive=true")
        if result.get("TotalRecordCount", 0) >= count:
            return
        if time.monotonic() > next_kick:
            api.post("/Library/Refresh", None, expect=204)
            next_kick = time.monotonic() + 30
        time.sleep(2)
    raise AssertionError(f"{api.name}: library did not reach {count} items of type {item_type}")


def find_item(api, item_type, needle):
    """Finds an item whose name starts with the needle, or whose path contains it."""
    items = api.get(f"/Items?IncludeItemTypes={item_type}&Recursive=true&Fields=Overview,Genres,Tags,Studios,People,Path")["Items"]
    return next((i for i in items if (i.get("Name") or "").startswith(needle) or needle in (i.get("Path") or "")), None)


def update_item(api, item, changes):
    """Edits an item the way the dashboard does: fetch the full DTO, change fields, post it back."""
    dto = api.get(f"/Items/{item['Id']}")
    dto.update(changes)
    api.post(f"/Items/{item['Id']}", dto, expect=204)


def upload_image(api, path, color):
    """Uploads a test image to a Jellyfin image route."""
    data = image_base64(color).encode()
    req = urllib.request.Request(api.base + path, data=data, method="POST", headers={**api._headers(), "Content-Type": "image/png"})
    with urllib.request.urlopen(req, timeout=60) as resp:
        assert resp.status in (200, 204), f"image upload to {path} returned {resp.status}"


def seed_metadata(creds, apis):
    """Gives the sources metadata, people, and images worth syncing, and lets the viewer download. Safe to repeat."""
    a, b = apis["source-a"], apis["source-b"]
    only_a = find_item(a, "Movie", "Only A")
    if only_a and only_a.get("Overview") != ONLY_A_METADATA["Overview"]:
        log("== source-a: seeding metadata, people, and an image on Only A")
        update_item(a, only_a, ONLY_A_METADATA)
        upload_image(a, f"/Items/{only_a['Id']}/Images/Primary", "red")
    alice = find_item(a, "Person", "Alice Actor")
    if alice and alice.get("Overview") != ALICE_BIO:
        log("== source-a: seeding Alice Actor's bio and image")
        update_item(a, alice, {"Overview": ALICE_BIO})
        upload_image(a, f"/Items/{alice['Id']}/Images/Primary", "blue")
    pilot = find_item(b, "Episode", "Pilot")
    if pilot and pilot.get("Overview") != PILOT_METADATA["Overview"]:
        log("== source-b: seeding metadata and people on the pilot episode")
        update_item(b, pilot, PILOT_METADATA)
    viewer_id = creds["servers"]["source-a"]["viewerId"]
    viewer = a.get(f"/Users/{viewer_id}")
    if not viewer["Policy"].get("EnableContentDownloading"):
        log("== source-a: letting the viewer user download")
        policy = viewer["Policy"]
        policy["EnableContentDownloading"] = True
        a.post(f"/Users/{viewer_id}/Policy", policy, expect=204)


# --------------------------------------------------------------------------------------------------
# Plugin driving
# --------------------------------------------------------------------------------------------------

def plugin_config(api):
    """Returns a server's plugin configuration."""
    return api.get(f"/Plugins/{PLUGIN_GUID}/Configuration")


# Every server in the pool once the scenarios run, so a configuration change on one can be announced to the rest.
POOL_APIS = {}


def save_plugin_config(api, config):
    """Saves a server's plugin configuration and asks every pool server to re-read what its peers accept."""
    api.post(f"/Plugins/{PLUGIN_GUID}/Configuration", config, expect=204)
    # A sender re-reads what a peer accepts once a minute. The scenarios change modules far faster than
    # that, so every server is asked to re-read now, the way Run now on the dashboard does.
    for other in POOL_APIS.values():
        try:
            other.post("/Zooid/Hints/Run", None, expect=204)
        except Exception:
            pass


def name_of(creds, entry):
    """Returns the pool name of the server a connection entry stands for, or None."""
    peer = (entry.get("Identity") or {}).get("ServerId")
    return next((n for n, e in creds["servers"].items() if e.get("zooidId") and e.get("zooidId") == peer), None)


def entry_of(config, creds, name):
    """Returns the connection entry a configuration keeps for a pool server, or None."""
    return next((s for s in config.get("Servers", []) if name_of(creds, s) == name), None)


def mappings(creds, me, peer):
    """Maps every library the peer holds onto the library of the same name here, path for path."""
    theirs, mine = creds["servers"][peer], creds["servers"][me]
    return [{
        "SourceLibraryId": lib_id, "SourceLibraryName": library, "SourceRootPath": f"/media/{library}",
        "LocalLibraryId": mine["libraries"][library], "LocalLibraryName": library, "LocalRootPath": f"/media/{library}",
        "IsEnabled": True, "FilterMode": "AllowAll", "FilteredItems": [],
    } for library, lib_id in theirs["libraries"].items() if library in mine["libraries"]]


def reset_entry(creds, me, entry, mode, maps):
    """Puts one connection back to the pool's defaults: every library offered, the given direction and mappings, and no link or Plays as choices."""
    name = name_of(creds, entry)
    entry.update({
        "Name": name, "IsEnabled": True, "Mode": mode, "AllowPrivateNetwork": True, "AlternativeUrls": [], "AddressLock": [],
        "Url": SERVERS[name]["internal"],
        "OfferDefaultLibraries": False, "OfferedLibraryIds": list(creds["servers"][me]["libraries"].values()),
        "LibraryMappings": mappings(creds, me, name) if maps else [],
        "AllowLinking": False, "LinkMaxStreams": 0, "LinkTakeMaxStreams": 0,
        "LinkHonorBitrateLimit": False, "LinkStreamSpeedMbps": 0, "LinkScheduledStreamSpeedMbps": 0,
        "PlaysAsUserId": "", "ReaderRating": "Medium", "SyncContent": True, "SyncMetadata": True, "SyncPeople": True,
        "HistoryUserIds": [], "HistoryMatches": [],
    })


def configure_server(creds, api, local, order, modes=None, **flags):
    """Sets one server's connections: those in order, ranked in that order, pull or send as modes says; every other one only serves."""
    modes = modes or {}
    config = plugin_config(api)
    entries = [s for s in config.get("Servers", []) if name_of(creds, s)]
    by_name = {name_of(creds, s): s for s in entries}
    missing = [n for n in order if n not in by_name]
    assert not missing, f"{local} is not connected to {missing}"
    for n, entry in by_name.items():
        mode = modes.get(n, "Pull") if n in order else "Pull"
        # A connection left out neither pulls nor sends: it pulls with no mappings and still serves its libraries.
        reset_entry(creds, local, entry, mode, n in order and mode in ("Pull", "Sync"))
    config["Servers"] = [by_name[n] for n in order] + [s for s in entries if name_of(creds, s) not in order]
    config.update({
        "EnableContentSync": False, "EnableMetadataSync": False, "EnablePeopleSync": False, "EnableHistorySync": False, "HistorySyncFavorites": False,
        "ConvertDownloads": False, "ConvertMaxStreams": 2, "ConversionUse": "Downloads", "ConversionFallback": "Closest", "ConversionMaxHeight": 0, "ConversionMaxBitrateMbps": 0, "ConversionMaxChannels": 0,
        "ConversionMusicFormats": [], "ConversionMusicBitrateKbps": 0, **video_profile("Original"),
        # Changes are sent once an object has gone untouched this long. The pool keeps it short.
        "HintDebounceSeconds": 5,
        "PlaysAsUserId": creds["servers"][local]["userId"],
    })
    config.update(flags)
    # A cache size alone sets a fixed cache, or turns the cache off at 0.
    if "LinkCacheSizeGb" in flags and "LinkCacheSizing" not in flags:
        config["LinkCacheSizing"] = "Fixed" if flags["LinkCacheSizeGb"] > 0 else "Off"
    save_plugin_config(api, config)
    stored = plugin_config(api)
    assert [name_of(creds, s) for s in stored["Servers"]][:len(order)] == list(order), "connection order did not persist"


def configure_local(creds, api, order, **flags):
    """Sets local to pull content from the given servers in rank order."""
    configure_server(creds, api, "local", order, {n: "Pull" for n in order}, **{
        "EnableContentSync": True, "DownloadNewContentMode": "Enabled", "ReplaceExistingContentMode": "Enabled",
        "MinimumFreeDiskSpaceGb": 0, **flags})


def reset_connections(creds, api, name):
    """Puts every connection a server keeps back to serving only."""
    configure_server(creds, api, name, [])


def run_task(api, key, timeout=300):
    """Runs a scheduled task by key and waits for it to finish."""
    tasks = api.get("/ScheduledTasks")
    task = next(t for t in tasks if t["Key"] == key)
    api.post(f"/ScheduledTasks/Running/{task['Id']}", expect=204)
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        time.sleep(1)
        state = api.get(f"/ScheduledTasks/{task['Id']}")
        if state["State"] == "Idle":
            result = state.get("LastExecutionResult") or {}
            if result.get("Status") not in ("Completed", None):
                raise AssertionError(f"task {key} ended {result.get('Status')}: {result.get('ErrorMessage')}")
            return
    raise AssertionError(f"task {key} did not finish within {timeout}s")


def all_rows(api):
    """Every content sync row, read a page at a time, since the route answers at most 200 per request and a reused pool can hold more."""
    rows, skip = [], 0
    while True:
        page = api.get(f"/Zooid/Sync/Content/Items?skip={skip}&take=200")["Items"]
        rows.extend(page)
        if len(page) < 200:
            return rows
        skip += 200


def content_rows(api):
    """Returns the content sync rows by source file name."""
    return {os.path.basename(r["SourcePath"]): r for r in all_rows(api)}


def local_files():
    """Returns the mp4 files local holds, by file name."""
    out = {}
    root = os.path.join(STATE, "media", "local")
    for dirpath, _, files in os.walk(root):
        for f in files:
            if f.endswith(".mp4"):
                out[f] = os.path.getsize(os.path.join(dirpath, f))
    return out


def user_data(api, user_id, item_id):
    """Returns a user's data for an item."""
    return api.get(f"/Items/{item_id}?userId={user_id}")["UserData"]


def movie_id(api, title):
    """Returns the id of the movie whose name starts with the title."""
    items = api.get("/Items?IncludeItemTypes=Movie&Recursive=true")["Items"]
    return next(i["Id"] for i in items if i["Name"].startswith(title.split(" (")[0]))


# --------------------------------------------------------------------------------------------------
# Scenarios
# --------------------------------------------------------------------------------------------------

def scenario_content_priority(creds, apis):
    """Checks that a title both sources hold comes from the first server in the list."""
    local = apis["local"]
    configure_local(creds, local, ["source-a", "source-b"])
    run_task(local, "ZooidUpdateTables")
    rows = content_rows(local)
    expect(rows["Shared Movie (2020).mp4"]["ServerName"] == "source-a", "shared title comes from the first server")
    expect(rows["Only A (2021).mp4"]["ServerName"] == "source-a", "unique title from A is tracked")
    expect(rows["Only B (2022).mp4"]["ServerName"] == "source-b", "unique title from B is tracked")
    expect(rows["Test Show (2023) - S01E01 - Pilot.mp4"]["ServerName"] == "source-b", "the show's episodes come from B")
    expected = {"Shared Movie (2020).mp4", "Only A (2021).mp4", "Only B (2022).mp4",
                "Test Show (2023) - S01E01 - Pilot.mp4", "Test Show (2023) - S01E02 - Second.mp4"}
    # A reused pool may also carry the film the content hint scenario adds, so the check is a superset.
    expect(expected <= set(rows), f"the five seeded files are tracked, got {len(rows)} rows")
    run_task(local, "ZooidDownloadContent")
    files = local_files()
    expect(expected <= set(files), "all five seeded files downloaded")
    expect(os.path.exists(os.path.join(STATE, "media", "local", "Shows", "Test Show (2023)", "Season 01", "Test Show (2023) - S01E01 - Pilot.mp4")),
           "episodes landed under the Shows library in the series and season folders")
    size_a = os.path.getsize(os.path.join(STATE, "media", "source-a", "Movies", "Shared Movie (2020)", "Shared Movie (2020).mp4"))
    expect(files["Shared Movie (2020).mp4"] == size_a, "the shared file is A's copy")
    run_task(local, "ZooidUpdateTables")
    rows = content_rows(local)
    # A reused pool may carry rows other scenarios left, such as a film deleted here by hand, so only the seeded rows count.
    expect(all(rows[name]["Status"] == "Synced" for name in expected), f"a second refresh leaves every seeded row Synced ({[(n, rows[n]['Status']) for n in expected if rows[n]['Status'] != 'Synced']})")
    wait_items(local, "Movie", 3)
    wait_items(local, "Episode", 2)
    expect(local.get("/Items?IncludeItemTypes=Series&Recursive=true")["TotalRecordCount"] == 1, "local recognizes the series")
    expect(local.get("/Items?IncludeItemTypes=Episode&Recursive=true")["TotalRecordCount"] == 2, "local recognizes both episodes")


def scenario_reorder_keeps_held(creds, apis):
    """Checks that ranking the other server first keeps the copy already held, since an equal offer never replaces it."""
    local = apis["local"]
    size_a = os.path.getsize(os.path.join(STATE, "media", "source-a", "Movies", "Shared Movie (2020)", "Shared Movie (2020).mp4"))
    configure_local(creds, local, ["source-b", "source-a"])
    run_task(local, "ZooidUpdateTables")
    rows = content_rows(local)
    expect(rows["Shared Movie (2020).mp4"]["ServerName"] == "source-a", "the shared title stays with the server whose copy is held")
    expect(rows["Shared Movie (2020).mp4"]["Status"] == "Synced", "the held copy is not queued for replacement")
    expect(all(r.get("PendingType") != "Deletion" and r["Status"] != "Deleting" for r in rows.values()), "no row is scheduled for deletion")
    expect(rows["Only A (2021).mp4"]["Status"] == "Synced" and rows["Only B (2022).mp4"]["Status"] == "Synced", "unique titles untouched")
    expect(all(rows[k]["Status"] == "Synced" for k in rows if "Test Show" in k), "episodes untouched")
    run_task(local, "ZooidDownloadContent")
    expect(local_files()["Shared Movie (2020).mp4"] == size_a, "the shared file is still A's copy")
    configure_local(creds, local, ["source-a", "source-b"])


def restamp_seeds(apis):
    """Saves the seeded values again on the sources, so each carries an edit newer than any local edit an earlier run left behind."""
    a, b = apis["source-a"], apis["source-b"]
    for api, kind, needle, values in ((a, "Movie", "Only A", ONLY_A_METADATA), (a, "Person", "Alice Actor", {"Overview": ALICE_BIO}), (b, "Episode", "Pilot", PILOT_METADATA)):
        item = find_item(api, kind, needle)
        if item:
            update_item(api, item, values)


def scenario_metadata_by_type(creds, apis):
    """Checks that Metadata sync brings each metadata type, its people, and its images from the source that holds them."""
    local = apis["local"]
    restamp_seeds(apis)
    configure_local(creds, local, ["source-a", "source-b"], EnableMetadataSync=True, MetadataSyncMetadata=True, MetadataSyncGenres=True,
                    MetadataSyncTags=True, MetadataSyncStudios=True, MetadataSyncPeople=True, MetadataSyncImages=True)
    run_task(local, "ZooidRefreshMetadataTable")
    run_task(local, "ZooidMissingMetadata")
    movie = find_item(local, "Movie", "Only A")
    expect(movie is not None and movie.get("Overview") == ONLY_A_METADATA["Overview"], "movie overview arrived from A")
    expect(movie is not None and set(movie.get("Genres") or []) == set(ONLY_A_METADATA["Genres"]), "movie genres arrived")
    expect(movie is not None and set(movie.get("Tags") or []) == set(ONLY_A_METADATA["Tags"]), "movie tags arrived")
    expect(movie is not None and [s["Name"] for s in movie.get("Studios") or []] == ["Test Studio"], "movie studio arrived")
    expect(movie is not None and {p["Name"] for p in movie.get("People") or []} == {"Alice Actor", "Bob Director"}, "movie cast and crew arrived")
    expect(movie is not None and "Primary" in (movie.get("ImageTags") or {}), "movie primary image arrived")
    pilot = find_item(local, "Episode", "Pilot")
    expect(pilot is not None and pilot.get("Overview") == PILOT_METADATA["Overview"], "episode overview arrived from B")
    expect(pilot is not None and {p["Name"] for p in pilot.get("People") or []} == {"Carol Actor"}, "episode guest cast arrived")


def scenario_people_sync(creds, apis):
    """Checks that People sync brings a person's bio and image from the source."""
    local = apis["local"]
    restamp_seeds(apis)
    configure_local(creds, local, ["source-a", "source-b"], EnablePeopleSync=True, PeopleSyncImages=True)
    run_task(local, "ZooidRefreshPeopleTable")
    run_task(local, "ZooidMissingPeople")
    alice = find_item(local, "Person", "Alice Actor")
    expect(alice is not None, "Alice Actor exists locally after the people pass")
    expect(alice is not None and alice.get("Overview") == ALICE_BIO, "Alice's bio arrived from A")
    expect(alice is not None and "Primary" in (alice.get("ImageTags") or {}), "Alice's image arrived from A")


def hints(api):
    """Returns a server's hint overview with its queue rows by lane: Gathering, Outbound, and Inbound, with the
    parked inbound rows split out. Each row also carries its lane ID as Id, its status as State, and its title as Key."""
    overview = api.get("/Zooid/Hints")
    rows, skip = [], 0
    while True:
        page = api.get(f"/Zooid/Hints/Rows?skip={skip}&take=200")
        rows += page["Items"]
        skip += len(page["Items"])
        if not page["Items"] or skip >= page["TotalCount"]:
            break

    def lane(name):
        return [dict(r, Id=r.get("RowId"), State=r.get("Status"), Key=r.get("Title")) for r in rows if r.get("Lane") == name]

    inbound = lane("Inbound")
    overview["Gathering"] = lane("Gathering")
    overview["Outbound"] = lane("Outbound")
    overview["Parked"] = [r for r in inbound if r.get("Parked")]
    overview["Inbound"] = [r for r in inbound if not r.get("Parked")]
    return overview


def wait_until(check, timeout, message):
    """Polls a condition for up to timeout seconds and records it as one expectation."""
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            if check():
                expect(True, message)
                return True
        except AssertionError:
            raise
        except Exception:
            pass
        time.sleep(1)
    expect(False, message + f" (within {timeout}s)")
    return False


INFO_FLAGS = dict(EnableMetadataSync=True, MetadataSyncMetadata=True, MetadataSyncGenres=True, MetadataSyncTags=True,
                  MetadataSyncStudios=True, MetadataSyncPeople=True, MetadataSyncImages=True,
                  EnablePeopleSync=True, PeopleSyncImages=True)


def overview(api, item_type, needle):
    """Returns an item's overview, or None when the item is missing."""
    item = find_item(api, item_type, needle)
    return item.get("Overview") if item else None


def set_overview(api, item_type, needle, text):
    """Sets an item's overview."""
    item = find_item(api, item_type, needle)
    assert item is not None, f"{api.name} has no {item_type} matching {needle}"
    update_item(api, item, {"Overview": text})


def scenario_item_hints(creds, apis):
    """Metadata and people edits travel as hints, the newest edit wins across the pool, and a full scan against a peer that carries versions keeps a newer local edit instead of taking the peer's."""
    names = ["source-a", "source-b", "local"]
    both = {n: "Sync" for n in names}
    for n in names:
        configure_server(creds, apis[n], n, [p for p in names if p != n], both, **INFO_FLAGS)

    def queues_empty():
        """Returns whether no server has a hint waiting, sent, or pending."""
        return all(not hints(apis[n])["Outbound"] and not hints(apis[n])["Inbound"] and hints(apis[n])["Pending"] == 0 for n in names)

    wait_until(queues_empty, 60, "the pool is quiet before the test")

    # An overview edit on source-a reaches local, which holds the same film. Source-b has no copy and parks it.
    set_overview(apis["source-a"], "Movie", "Only A", "Edited on source-a")
    wait_until(lambda: overview(apis["local"], "Movie", "Only A") == "Edited on source-a", 60, "a metadata edit on source-a reached local without a scan")
    wait_until(queues_empty, 60, "every queue drained after the metadata edit")
    only_a = find_item(apis["local"], "Movie", "Only A")
    status, version = apis["local"].call("GET", f"/Zooid/Hints/Version?kind=Metadata&localItemId={only_a['Id']}")
    expect(status == 200 and version and version["ServerId"] == creds["servers"]["source-a"]["zooidId"] and not version["IsThisServer"],
           "local records source-a as the editor of the hinted overview")

    # The newest edit wins everywhere, whichever server made it.
    set_overview(apis["local"], "Movie", "Shared Movie", "First, from local")
    wait_until(lambda: all(overview(apis[n], "Movie", "Shared Movie") == "First, from local" for n in ("source-a", "source-b")), 60, "an edit on local reached both sources")
    shared = find_item(apis["local"], "Movie", "Shared Movie")
    status, version = apis["local"].call("GET", f"/Zooid/Hints/Version?kind=Metadata&localItemId={shared['Id']}")
    expect(status == 200 and version and version["IsThisServer"], "local records itself as the editor of its own overview")
    status, version = apis["source-a"].call("GET", f"/Zooid/Hints/Version?kind=Metadata&localItemId={find_item(apis['source-a'], 'Movie', 'Shared Movie')['Id']}")
    expect(status == 200 and version and version["ServerId"] == creds["servers"]["local"]["zooidId"], "source-a records local as the editor of the copy it pulled")
    wait_until(queues_empty, 60, "every queue drained after the first shared edit")
    set_overview(apis["source-b"], "Movie", "Shared Movie", "Second, from source-b")
    wait_until(lambda: all(overview(apis[n], "Movie", "Shared Movie") == "Second, from source-b" for n in ("source-a", "local")), 60, "a later edit on source-b replaced it on the other two")
    wait_until(queues_empty, 60, "every queue drained after the second shared edit")
    time.sleep(8)
    expect(queues_empty() and all(overview(apis[n], "Movie", "Shared Movie") == "Second, from source-b" for n in names), "the pool is quiet and agrees on the newest overview")

    # A person's bio edited on local reaches source-a, which knows Alice. Source-b never cast her and drops it.
    set_overview(apis["local"], "Person", "Alice Actor", "Alice, edited on local")
    wait_until(lambda: overview(apis["source-a"], "Person", "Alice Actor") == "Alice, edited on local", 60, "a people edit on local reached source-a without a scan")
    wait_until(queues_empty, 60, "every queue drained after the people edit")

    # The full scan against a peer that carries versions keeps a newer local edit. Source-b is silenced
    # so its older edit only becomes visible through local's scan, and source-b is put first so the
    # shared film's row comes from it.
    configure_server(creds, apis["source-b"], "source-b", [])
    configure_server(creds, apis["source-a"], "source-a", ["local"], {"local": "Sync"}, **INFO_FLAGS)
    configure_server(creds, apis["local"], "local", ["source-b", "source-a"], {"source-b": "Pull", "source-a": "Sync"}, **INFO_FLAGS)
    set_overview(apis["source-b"], "Movie", "Shared Movie", "Older, on source-b")
    time.sleep(2)
    set_overview(apis["local"], "Movie", "Shared Movie", "Newer, on local")
    wait_until(lambda: overview(apis["source-a"], "Movie", "Shared Movie") == "Newer, on local", 60, "the newer local edit reached source-a by hint")
    run_task(apis["local"], "ZooidRefreshMetadataTable")
    run_task(apis["local"], "ZooidMissingMetadata")
    expect(overview(apis["local"], "Movie", "Shared Movie") == "Newer, on local", "the scan kept the newer local overview instead of taking source-b's older one")
    expect(overview(apis["source-a"], "Movie", "Shared Movie") == "Newer, on local", "source-a still holds the newer overview after the scan")

    for n in ("source-a", "source-b"):
        configure_server(creds, apis[n], n, [])
    configure_local(creds, apis["local"], ["source-a", "source-b"])


def scenario_content_hints(creds, apis):
    """A file that appears on a source is downloaded by local on a hint."""
    configure_server(creds, apis["local"], "local", ["source-a", "source-b"], {"source-a": "Sync", "source-b": "Sync"},
                     EnableContentSync=True, DownloadNewContentMode="Enabled", ReplaceExistingContentMode="Enabled",
                     MinimumFreeDiskSpaceGb=0)
    configure_server(creds, apis["source-a"], "source-a", ["local"], {"local": "Sync"})
    configure_server(creds, apis["source-b"], "source-b", ["local"], {"local": "Sync"})
    names = ["source-a", "source-b", "local"]

    def queues_empty():
        """Returns whether no server has a hint waiting, sent, or pending."""
        return all(not hints(apis[n])["Outbound"] and not hints(apis[n])["Inbound"] and hints(apis[n])["Pending"] == 0 for n in names)

    wait_until(queues_empty, 60, "the pool is quiet before the test")

    # A new film lands on source-a. Its library scan raises the hint and local downloads it with no task run.
    title = "Only A Two (2024)"
    folder = os.path.join(STATE, "media", "source-a", "Movies", title)
    os.makedirs(folder, exist_ok=True)
    ffmpeg(folder, "-f", "lavfi", "-i", "testsrc=duration=2:size=64x64:rate=10", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
           "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{title}.mp4")
    apis["source-a"].post("/Library/Refresh", None, expect=204)
    target = os.path.join(STATE, "media", "local", "Movies", title, f"{title}.mp4")
    wait_until(lambda: os.path.exists(target) and os.path.getsize(target) == os.path.getsize(os.path.join(folder, f"{title}.mp4")),
               150, "a file added on source-a was downloaded by local on a hint alone")
    wait_until(queues_empty, 60, "every queue drained after the download")
    wait_until(lambda: find_item(apis["local"], "Movie", "Only A Two") is not None, 120, "local's library picked the new film up through the queued scan")

    for n in ("source-a", "source-b"):
        configure_server(creds, apis[n], n, [])
    configure_local(creds, apis["local"], ["source-a", "source-b"])


POOL_NAMES = ["source-a", "source-b", "local"]
POOL_FLAGS = dict(
                  # Every choice at its default, so one scenario's choice never carries into the next.
                  MetadataSyncPrecedence="Newest", PeopleSyncPrecedence="Newest", **INFO_FLAGS)


def pool_shape(creds, apis, links, **flags):
    """Sets who syncs with whom."""
    for n in POOL_NAMES:
        peers = links.get(n, [])
        # POOL_EXTRA holds settings to try a scenario under, as JSON, such as {"MetadataSyncPrecedence": "Rank"}.
        extra = json.loads(os.environ.get("POOL_EXTRA") or "{}")
        configure_server(creds, apis[n], n, peers, {p: "Sync" for p in peers}, **{**POOL_FLAGS, **flags, **extra})


def pool_seed(creds, apis):
    """The pool scenarios work on films every server holds."""
    local = apis["local"]
    if find_item(local, "Movie", "Shared Movie") is not None and find_item(local, "Movie", "Only A") is not None:
        return
    configure_local(creds, local, ["source-a", "source-b"])
    run_task(local, "ZooidUpdateTables")
    run_task(local, "ZooidDownloadContent")
    wait_items(local, "Movie", 3)


def pool_quiet(apis):
    """Returns whether no pool server has a hint waiting, sent, or pending."""
    return all(not hints(apis[n])["Outbound"] and not hints(apis[n])["Inbound"] and hints(apis[n])["Pending"] == 0 for n in POOL_NAMES)


def pool_scan(apis, names, rounds=1):
    """Runs the scheduled comparison on each server in turn, which is the safety net under live changes."""
    for _ in range(rounds):
        for n in names:
            run_task(apis[n], "ZooidInformation")


def pool_restore(creds, apis):
    """Puts the pool's precedence settings and server lists back to their starting state."""
    for n in POOL_NAMES:
        config = plugin_config(apis[n])
        config.update(MetadataSyncPrecedence="Newest", PeopleSyncPrecedence="Newest")
        save_plugin_config(apis[n], config)
    for n in ("source-a", "source-b"):
        configure_server(creds, apis[n], n, [])
    configure_local(creds, apis["local"], ["source-a", "source-b"])


class PoolProbe:
    """Reads and changes the shared film's overview on any server of the pool."""

    def __init__(self, creds, apis, title):
        """Initializes the probe and seeds the pool."""
        pool_seed(creds, apis)
        self.creds, self.apis, self.title = creds, apis, title
        self.film = {n: movie_id(apis[n], "Shared Movie") for n in POOL_NAMES}

    def overview(self, n):
        """Returns the shared film's overview on a server."""
        return overview(self.apis[n], "Movie", "Shared Movie")

    def set_overview(self, n, text):
        """Sets the shared film's overview on a server."""
        set_overview(self.apis[n], "Movie", "Shared Movie", text)

    def editor(self, n):
        """Returns the server that last edited the shared film's metadata."""
        status, version = self.apis[n].call("GET", f"/Zooid/Hints/Version?kind=Metadata&localItemId={self.film[n]}")
        return (version or {}).get("ServerId") if status == 200 else None


def scenario_pool_chain(creds, apis):
    """Source-a and source-b each sync with local and do not know each other."""
    probe = PoolProbe(creds, apis, "IT Chain " + uuid.uuid4().hex[:6])
    pool_shape(creds, apis, {"source-a": ["local"], "source-b": ["local"], "local": ["source-a", "source-b"]})
    wait_until(lambda: pool_quiet(apis), 90, "the chain is quiet before the test")
    pool_scan(apis, POOL_NAMES)
    wait_until(lambda: pool_quiet(apis), 90, "the chain is quiet after a first scan of every server")
    a_id = creds["servers"]["source-a"]["zooidId"]

    # Metadata: one hop live, the second by scan, and the editor's name travels with it.
    text = f"{probe.title}, written on source-a"
    probe.set_overview("source-a", text)
    wait_until(lambda: probe.overview("local") == text, 60, "metadata: an edit on source-a reached local, its partner, as it happened")
    wait_until(lambda: pool_quiet(apis), 60, "metadata: every queue drained")
    time.sleep(8)
    expect(probe.overview("source-b") != text, "metadata: it does not travel a second hop on its own")
    pool_scan(apis, ["source-b"])
    expect(probe.overview("source-b") == text, f"metadata: source-b took it from local on its next scan ({probe.overview('source-b')!r})")
    expect(probe.editor("source-b") == a_id, "metadata: source-b records source-a, a server it does not know, as the editor")

    # Nothing goes round again: more scans change nothing, and the server that made the change keeps it.
    wait_until(lambda: pool_quiet(apis), 90, "every queue drained before the chain is left to settle")
    pool_scan(apis, POOL_NAMES, rounds=2)
    wait_until(lambda: pool_quiet(apis), 90, "every queue drained after two more scans of every server")
    time.sleep(12)
    expect(pool_quiet(apis), "settled: nothing is raised once the chain agrees")
    expect(all(probe.overview(n) == text for n in POOL_NAMES), f"settled: every server holds source-a's overview ({[probe.overview(n) for n in POOL_NAMES]})")

    wait_until(lambda: pool_quiet(apis), 90, "every queue drained before the chain is taken apart")
    pool_restore(creds, apis)


def scenario_pool_ring_missed(creds, apis):
    """Three equals, each syncing with the other two."""
    probe = PoolProbe(creds, apis, "IT Ring " + uuid.uuid4().hex[:6])
    ring = {"local": ["source-a", "source-b"], "source-a": ["local", "source-b"], "source-b": ["local", "source-a"]}
    pool_shape(creds, apis, ring)
    wait_until(lambda: pool_quiet(apis), 90, "the ring is quiet before the test")
    pool_scan(apis, POOL_NAMES)
    wait_until(lambda: pool_quiet(apis), 90, "the ring is quiet after a first scan of every server")

    # Source-b is cut off, changes the overview, and is restarted so nothing it gathered survives.
    pool_shape(creds, apis, {"local": ring["local"], "source-a": ring["source-a"], "source-b": []})
    text = f"{probe.title}, written on source-b"
    probe.set_overview("source-b", text)
    time.sleep(8)
    restart_container("source-b", apis["source-b"])
    pool_shape(creds, apis, ring)
    wait_until(lambda: pool_quiet(apis), 90, "the ring is quiet once source-b is back")
    time.sleep(8)
    expect(probe.overview("local") != text and probe.overview("source-a") != text, "nothing source-b changed was announced, so only a scan can carry it")

    pool_scan(apis, ["local", "source-a", "source-b"], rounds=2)
    wait_until(lambda: pool_quiet(apis), 90, "every queue drained after two scans of every server")
    for n in ("local", "source-a"):
        expect(probe.overview(n) == text, f"metadata: {n} took the edit from source-b, the partner it ranks last ({probe.overview(n)!r})")
    expect(probe.overview("source-b") == text, f"source-b kept the change it made ({probe.overview('source-b')!r})")

    # Two servers change the same thing within moments of each other. Every server ends on the later one.
    wait_until(lambda: pool_quiet(apis), 90, "the ring is quiet before two servers edit at once")
    first, second = f"{probe.title}, first on source-a", f"{probe.title}, second on source-b"
    probe.set_overview("source-a", first)
    time.sleep(1.5)
    probe.set_overview("source-b", second)
    wait_until(lambda: all(probe.overview(n) == second for n in POOL_NAMES), 90, "metadata: two edits a moment apart end on the later one everywhere")
    wait_until(lambda: pool_quiet(apis), 90, "every queue drained after the two edits")
    pool_scan(apis, POOL_NAMES)
    wait_until(lambda: pool_quiet(apis), 90, "every queue drained after one more scan of every server")
    time.sleep(12)
    expect(pool_quiet(apis), "settled: nothing is raised once the ring agrees")
    expect(all(probe.overview(n) == second for n in POOL_NAMES), f"settled: a scan did not bring the earlier edit back ({[probe.overview(n) for n in POOL_NAMES]})")

    wait_until(lambda: pool_quiet(apis), 90, "every queue drained before the ring is taken apart")
    pool_restore(creds, apis)


def scenario_pool_rank(creds, apis):
    """With Precedence set to Ranked, a scan hears only the highest ranked server that holds a thing."""
    probe = PoolProbe(creds, apis, "IT Rank " + uuid.uuid4().hex[:6])
    by_rank = dict(MetadataSyncPrecedence="Rank", PeopleSyncPrecedence="Rank")
    ring = {"local": ["source-a", "source-b"], "source-a": ["local", "source-b"], "source-b": ["local", "source-a"]}
    pool_shape(creds, apis, ring, **by_rank)
    wait_until(lambda: pool_quiet(apis), 90, "the ring is quiet before the test")
    pool_scan(apis, POOL_NAMES)
    wait_until(lambda: pool_quiet(apis), 90, "the ring is quiet after a first scan of every server")

    def unannounced(name, text):
        """Changes the overview on one server while it announces nothing."""
        pool_shape(creds, apis, {**ring, name: []}, **by_rank)
        probe.set_overview(name, text)
        time.sleep(8)
        restart_container(name, apis[name])
        pool_shape(creds, apis, ring, **by_rank)
        wait_until(lambda: pool_quiet(apis), 90, f"the ring is quiet once {name} is back")

    low = f"{probe.title}, written on the server ranked last"
    unannounced("source-b", low)
    pool_scan(apis, ["local"], rounds=2)
    expect(probe.overview("local") != low, f"metadata: by rank, local does not take the edit from the server it ranks last ({probe.overview('local')!r})")

    high = f"{probe.title}, written on the server ranked first"
    unannounced("source-a", high)
    pool_scan(apis, ["local"], rounds=2)
    expect(probe.overview("local") == high, f"metadata: by rank, local takes the edit from the server it ranks first ({probe.overview('local')!r})")

    wait_until(lambda: pool_quiet(apis), 90, "every queue drained before the ring is taken apart")
    pool_restore(creds, apis)



def activity(api, needle, limit=40):
    """Zooid activity log entries whose name contains the needle, newest first."""
    items = api.get(f"/System/ActivityLog/Entries?limit={limit}")["Items"]
    return [e for e in items if (e.get("Type") or "").startswith("Zooid")
            and needle.lower() in (e["Name"] + " " + (e.get("ShortOverview") or "")).lower()]


def restart_container(name, api):
    """Restarts one pool container, which clears paused peers held in memory."""
    run(["docker", "restart", f"zooid-it-{name}"])
    api.wait_ready(180)
    time.sleep(6)


def scenario_restart_keeps_failed_scan(creds, apis):
    """A restart after a scan that could reach no server keeps every connection and the failure the scan recorded."""
    api = apis["source-b"]
    configure_server(creds, api, "source-b", ["local", "source-a"], EnableContentSync=True)
    config = plugin_config(api)
    before = sorted(n for n in (name_of(creds, s) for s in config.get("Servers", [])) if n)
    urls = {s["Key"]: s["Url"] for s in config["Servers"]}
    for entry in config["Servers"]:
        entry["Url"] = "http://" + entry["Url"].split("//", 1)[1].split(":", 1)[0] + ":1"
    save_plugin_config(api, config)
    try:
        run_task(api, "ZooidUpdateTables")
        failures = plugin_config(api).get("LastRunFailures", [])
        expect(any(f.get("Reason", "").startswith("\ue000") for f in failures), f"the scan records why it failed as text read in each language ({failures[:1]})")
    finally:
        config = plugin_config(api)
        for entry in config["Servers"]:
            entry["Url"] = urls.get(entry["Key"], entry["Url"])
        save_plugin_config(api, config)

    restart_container("source-b", api)
    after = plugin_config(api)
    expect(sorted(n for n in (name_of(creds, s) for s in after.get("Servers", [])) if n) == before, f"source-b keeps every connection across the restart ({before})")
    expect(after.get("LastRunFailures"), "the failure it recorded is still there")
    run_task(api, "ZooidUpdateTables")
    key = entry_of(plugin_config(apis["local"]), creds, "source-b")["Key"]
    check = apis["local"].post("/Zooid/Hints/CheckPeer", {"ServerKey": key}, expect=200)[1]
    expect(check.get("Reachable") and check.get("Compatible"), f"local still reaches source-b after its restart ({check})")


def scenario_peer_endpoint_auth(creds, apis):
    """Operator routes sit behind Jellyfin's own authentication and need an administrator, while peer routes take only a call signed by a connected server, whatever token it carries."""
    local = apis["local"]
    anon = Api("local", SERVERS["local"]["port"], "it-anon")
    operator = (("GET", "/Zooid/Connections"), ("POST", "/Zooid/Connections/Codes"), ("POST", "/Zooid/Connections/Join"),
                ("POST", "/Zooid/Connections/Introduce"), ("POST", "/Zooid/Connections/x/Disconnect"), ("POST", "/Zooid/Connections/Identity/Renew"),
                ("GET", "/Zooid/Hints"), ("GET", "/Zooid/Hints/Rows"), ("POST", "/Zooid/Hints/Run"), ("POST", "/Zooid/Hints/CheckPeer"),
                ("GET", "/Zooid/Hints/Version?kind=People&name=x"), ("DELETE", "/Zooid/Hints/Outbound/1"), ("DELETE", "/Zooid/Hints/Inbound/1"),
                ("GET", "/Zooid/Connections/Rows"), ("POST", "/Zooid/Connections/x/Block"), ("POST", "/Zooid/Connections/Outgoing/x/Retry"),
                ("DELETE", "/Zooid/Connections/Outgoing/x"), ("GET", "/Zooid/Sync/Content/Items"), ("GET", "/Zooid/Config/Image?itemId=00000000000000000000000000000000"),
                ("GET", "/Zooid/Sync/Metadata/Items"), ("GET", "/Zooid/Sync/People/Items"), ("POST", "/Zooid/Config/Tasks/ZooidDownloadContent/Run"), ("POST", "/Zooid/Config/Tables/All/Reset"))
    peer = (("GET", "/Zooid/Peer/Capabilities"), ("POST", "/Zooid/Peer/Queue"), ("POST", "/Zooid/Peer/Complete"), ("GET", "/Zooid/Peer/Status"),
            ("POST", "/Zooid/Peer/Versions"), ("GET", "/Zooid/Peer/Interest"), ("POST", "/Zooid/Peer/Lookup"), ("GET", "/Zooid/Peer/Links"),
            ("GET", "/Zooid/Peer/Changes"), ("GET", "/Zooid/Peer/Catalog/Libraries"), ("POST", "/Zooid/Peer/Catalog/Items"),
            ("GET", "/Zooid/Peer/Items/00000000000000000000000000000000/File"), ("GET", "/Zooid/Peer/Items/00000000000000000000000000000000/Pieces"),
            ("GET", "/Zooid/Peer/Items/00000000000000000000000000000000/Images"), ("POST", "/Zooid/Peer/Connect/IntroduceAsk"), ("POST", "/Zooid/Peer/Connect/Introduce"))
    refused = [f"{m} {p} answered {anon.call(m, p, {} if m == 'POST' else None)[0]}" for m, p in operator]
    refused = [r for r in refused if not r.endswith(" 401")]
    expect(not refused, f"every operator route refuses a caller with no token ({refused[:3]})")
    _, auth = local.post("/Users/AuthenticateByName", {"Username": "viewer", "Pw": ""}, expect=200)
    viewer = Api("local", SERVERS["local"]["port"], "it-viewer")
    viewer.token = auth["AccessToken"]
    for method, path in (("GET", "/Zooid/Connections"), ("POST", "/Zooid/Connections/Codes"), ("GET", "/Zooid/Hints")):
        status, _ = viewer.call(method, path, {} if method == "POST" else None)
        expect(status == 403, f"{method} {path} with a standard user's token is refused ({status})")
    for caller, label in ((anon, "no token"), (local, "an administrator's token")):
        wrong = [f"{m} {p} {caller.call(m, p, {} if m == 'POST' else None)[0]}" for m, p in peer]
        wrong = [w for w in wrong if not w.endswith(" 403")]
        expect(not wrong, f"every peer route refuses an unsigned call with {label} ({wrong[:3]})")
    forged = dict(local._headers(), **{"X-Zooid-From": creds["servers"]["source-a"]["zooidId"], "X-Zooid-To": creds["servers"]["local"]["zooidId"],
                                      "X-Zooid-Nonce": uuid.uuid4().hex, "X-Zooid-Time": str(int(time.time())), "X-Zooid-Sig": "AAAA"})
    status, _, _ = http(local, "GET", "/Zooid/Peer/Capabilities", forged)
    expect(status == 403, f"a call that names a connected server with a forged signature is refused ({status})")
    status, _ = local.call("POST", "/Zooid/Connections/" + "0" * 32 + "/Disconnect", {})
    expect(status == 404, f"cutting a server that is not connected answers 404 ({status})")
    status, _ = anon.call("POST", "/Zooid/Peer/Connect/Join", {"CodeId": "nope", "ServerId": "x"})
    expect(status == 403, f"a join with a code this server never made is refused ({status})")
    _, made = local.post("/Zooid/Connections/Join", {"Code": "not a code", "AllowPrivateNetwork": True}, expect=200)
    expect(made["Status"] != 200 and "not a join code" in made["Message"], f"using text that is not a join code says so ({made})")


def scenario_push_responses(creds, apis):
    """Every answer a peer can give to a push is handled: a peer whose side does not pull is sent nothing, a peer that turned the connection off pauses with the reason and an activity entry, and a receiver with the module off declines and the sender drops the row."""
    local = apis["local"]
    # Source-b's side of the connection only sends, so it asks for nothing. Source-a turned its side off, so it answers 403.
    configure_server(creds, apis["source-b"], "source-b", ["local"], {"local": "Push"}, **INFO_FLAGS)
    configure_server(creds, apis["source-a"], "source-a", ["local"], {"local": "Sync"},
                     EnableMetadataSync=False, EnablePeopleSync=True, PeopleSyncImages=True)
    configure_server(creds, local, "local", ["source-a", "source-b"], {"source-a": "Sync", "source-b": "Sync"}, **INFO_FLAGS)
    config = plugin_config(apis["source-a"])
    entry_of(config, creds, "local")["IsEnabled"] = False
    save_plugin_config(apis["source-a"], config)

    set_overview(local, "Movie", "Shared Movie", f"Push response test {time.strftime('%H:%M:%S')}")
    local.post("/Zooid/Hints/Run", None, expect=204)
    time.sleep(8)
    local.post("/Zooid/Hints/Run", None, expect=204)
    h = hints(local)
    peers = {p["Name"]: p for p in h["Peers"]}
    expect(not [r for r in h["Outbound"] if r["PeerName"] == "source-b"] and not peers.get("source-b", {}).get("Reason"),
           f"a peer whose side does not pull is sent nothing and is not paused ({peers.get('source-b', {}).get('Reason')})")
    expect("refused this server's connection" in (peers.get("source-a", {}).get("Reason") or ""), f"a peer that turned the connection off pauses with that reason (403: {peers.get('source-a', {}).get('Reason')})")
    paused_rows = [r for r in h["Outbound"] if r["PeerName"] == "source-a"]
    expect(paused_rows and all(r["State"] == "Pending" and r["Attempts"] >= 1 for r in paused_rows), "paused rows stay pending with an attempt recorded, nothing is lost")
    expect(activity(local, "changes paused"), "the pause wrote an activity entry")

    # Clear the pauses, turn source-a's side back on, let source-b pull, and send a metadata hint that
    # source-a declines because its metadata module is off while source-b applies it.
    restart_container("local", local)
    configure_server(creds, apis["source-a"], "source-a", ["local"], {"local": "Sync"},
                     EnableMetadataSync=False, EnablePeopleSync=True, PeopleSyncImages=True)
    configure_server(creds, apis["source-b"], "source-b", ["local"], {"local": "Sync"}, **INFO_FLAGS)
    configure_server(creds, local, "local", ["source-a", "source-b"], {"source-a": "Sync", "source-b": "Sync"}, **INFO_FLAGS)
    # The rows deferred by the pauses above wait fifteen minutes; discard them so only the new hint counts.
    for r in hints(local)["Outbound"]:
        local.call("DELETE", f"/Zooid/Hints/Outbound/{r['Id']}", expect=204)
    declined = f"Declined test {time.strftime('%H:%M:%S')}"
    set_overview(local, "Movie", "Shared Movie", declined)
    wait_until(lambda: not [r for r in hints(local)["Outbound"] if r["PeerName"] == "source-a"], 60, "a hint for a module the receiver has off is never owed to it, or is dropped once it declines")
    wait_until(lambda: not hints(local)["Outbound"], 60, "the same hint was accepted and completed by the peer whose module is on")
    wait_until(lambda: overview(apis["source-b"], "Movie", "Shared Movie") == declined, 60, "the peer whose module is on applied it")
    time.sleep(20)
    expect(overview(apis["source-a"], "Movie", "Shared Movie") != declined, "the declining receiver applied nothing")

    for n in ("source-a", "source-b"):
        reset_connections(creds, apis[n], n)
    configure_local(creds, local, ["source-a", "source-b"])


def scenario_queue_failed_rows(creds, apis):
    """Retry failed and Dismiss failed on the Queue act on every failed change at once, received and sent: a received change whose apply keeps failing, and a sent change that was given up on."""
    local, a = apis["local"], apis["source-a"]

    def failing():
        """Returns how many inbound changes are failing."""
        return local.get("/Zooid/Hints").get("InboundFailingCount", 0)

    def failed():
        """Returns how many outbound changes failed."""
        return (local.get("/Zooid/Hints").get("OutboundCounts") or {}).get("Failed", 0)

    def cut_off(**flags):
        """Forbids private network addresses for source-a on local and sets the given flags."""
        config = plugin_config(local)
        for srv in config["Servers"]:
            if srv["Name"] == "source-a":
                srv["AllowPrivateNetwork"] = False
        config.update(flags)
        save_plugin_config(local, config)

    configure_server(creds, a, "source-a", ["local"], {"local": "Sync"}, **INFO_FLAGS)
    configure_server(creds, local, "local", ["source-a"], {"source-a": "Sync"}, **INFO_FLAGS)
    set_overview(a, "Movie", "Shared Movie", f"Queue test one {time.strftime('%H:%M:%S')}")
    a.post("/Zooid/Hints/Run", None, expect=204)
    wait_until(lambda: not hints(a)["Outbound"] and not hints(local)["Inbound"], 90, "a change from source-a is applied while local can reach it")

    # Received: local still accepts source-a's changes, and can no longer reach it to pull them.
    cut_off()
    set_overview(a, "Movie", "Shared Movie", f"Queue test two {time.strftime('%H:%M:%S')}")
    a.post("/Zooid/Hints/Run", None, expect=204)
    wait_until(lambda: failing() >= 1, 90, "a received change that cannot be applied is counted as failing")
    status, body = local.call("POST", "/Zooid/Hints/Failed/Retry")
    expect(status == 200 and body and body.get("Inbound", 0) >= 1, f"Retry failed tries the received change again ({status}, {body})")
    wait_until(lambda: failing() >= 1, 60, "the change fails again while the server is still out of reach, and is counted again")
    status, body = local.call("DELETE", "/Zooid/Hints/Failed")
    expect(status == 200 and body and body.get("Inbound", 0) >= 1, f"Dismiss failed discards the received change ({status}, {body})")
    expect(failing() == 0 and not hints(local)["Inbound"], "no received change is left failing")

    # Sent: with one try allowed, a change local cannot deliver is given up on.
    cut_off(HintMaxRetries=1, HintRefusedMaxRetries=1)
    set_overview(local, "Movie", "Shared Movie", f"Queue test three {time.strftime('%H:%M:%S')}")
    local.post("/Zooid/Hints/Run", None, expect=204)
    time.sleep(3)
    local.post("/Zooid/Hints/Run", None, expect=204)
    wait_until(lambda: failed() >= 1, 90, "a sent change out of tries is marked failed")
    status, body = local.call("POST", "/Zooid/Hints/Failed/Retry")
    expect(status == 200 and body and body.get("Outbound", 0) >= 1, f"Retry failed sends the failed change again ({status}, {body})")
    wait_until(lambda: failed() >= 1, 30, "the retry is tried at once, pause or not, and fails again while the server is still out of reach")
    status, body = local.call("DELETE", "/Zooid/Hints/Failed")
    expect(status == 200 and body and body.get("Outbound", 0) >= 1, f"Dismiss failed discards the failed change ({status}, {body})")
    expect(failed() == 0, "no sent change is left failed")

    for r in hints(a)["Outbound"]:
        a.call("DELETE", f"/Zooid/Hints/Outbound/{r['Id']}", expect=204)
    configure_server(creds, a, "source-a", [])
    configure_local(creds, local, ["source-a", "source-b"], HintMaxRetries=0, HintRefusedMaxRetries=0)


def scenario_check_link(creds, apis):
    """The connection check reads a connected server's capabilities over a signed call, and finds Zooid missing once the other side turns the connection off."""
    local, a = apis["local"], apis["source-a"]
    configure_server(creds, local, "local", ["source-a"], {"source-a": "Sync"}, **INFO_FLAGS)
    configure_server(creds, a, "source-a", ["local"], {"local": "Sync"}, **INFO_FLAGS)
    key = entry_of(plugin_config(local), creds, "source-a")["Key"]

    def check(server_key):
        """Asks local to check one of its connections."""
        return local.post("/Zooid/Hints/CheckPeer", {"ServerKey": server_key}, expect=200)[1]

    ready = check(key)
    expect(ready.get("Reachable") and ready.get("HasPlugin"), f"a connected server answers and runs Zooid ({ready})")
    config = plugin_config(a)
    entry_of(config, creds, "local")["IsEnabled"] = False
    save_plugin_config(a, config)
    refused = check(key)
    expect(refused.get("Reachable") and not refused.get("HasPlugin"), f"a connection turned off on the other side answers without Zooid ({refused})")
    unknown = check("no-such-key")
    expect(not unknown.get("Reachable"), "an unknown connection is not checked")
    reset_connections(creds, a, "source-a")
    configure_local(creds, local, ["source-a", "source-b"])


def scenario_dashboard_endpoints(creds, apis):
    """The dashboard's bulk and status endpoints answer as the pages expect: every module's Retry errors queues errored rows without listing them, an unknown status is refused, and the queue overview answers with its parts."""
    local = apis["local"]
    for route in ("Sync/Metadata/Items/Queue", "Sync/People/Items/Queue"):
        status, body = local.call("POST", f"/Zooid/{route}", {"Ids": [], "Status": "Errored"})
        expect(status == 200 and isinstance((body or {}).get("Updated"), int), f"{route} queues every errored row from a status alone ({status})")
        status, _ = local.call("POST", f"/Zooid/{route}", {"Ids": [], "Status": "NotAStatus"})
        expect(status == 400, f"{route} refuses a status it does not know ({status})")
    overview = hints(local)
    expect(all(k in overview for k in ("Gathering", "Outbound", "Inbound", "Peers", "OutboundCounts")), "the queue overview answers with gathering, both queues, peers, and counts")


def make_film(server, title, seconds=2, size="64x64", extension="mp4"):
    """Makes a short film in a server's media folder and returns its folder."""
    folder = os.path.join(STATE, "media", server, "Movies", title)
    os.makedirs(folder, exist_ok=True)
    ffmpeg(folder, "-f", "lavfi", "-i", f"testsrc=duration={seconds}:size={size}:rate=10", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
           "-t", str(seconds), "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{title}.{extension}")
    return folder


def rescan_until(api, item_type, needle, present, message):
    """Refreshes the libraries until an item is present or gone."""
    api.post("/Library/Refresh", None, expect=204)
    return wait_until(lambda: (find_item(api, item_type, needle) is not None) == present, 150, message)


def scenario_removed_files_ignore(creds, apis):
    """Ignore hides a whole title folder with an empty .ignore, never a season, shows it again when it returns or the setting changes, leaves a user's own .ignore alone, and cancels waiting deletions."""
    local, a, b = apis["local"], apis["source-a"], apis["source-b"]
    title = "Hidden Title (2019)"
    file_name = f"{title}.mp4"
    source = os.path.join(STATE, "media", "source-a", "Movies", title)
    copy = os.path.join(STATE, "media", "local", "Movies", title)
    marker = os.path.join(copy, ".ignore")
    shutil.rmtree(copy, ignore_errors=True)
    make_film("source-a", title)
    rescan_until(a, "Movie", "Hidden Title", True, "source-a lists the new film")
    configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=0)

    def row():
        """Returns the content sync row for the film."""
        return content_rows(local).get(file_name)

    run_task(local, "ZooidUpdateTables")
    if (row() or {}).get("Status") != "Queued":
        local.post("/Zooid/Sync/Content/Items/Queue", {"SourceItemIds": [row()["SourceItemId"]]}, expect=200)
    run_task(local, "ZooidDownloadContent")
    expect(os.path.exists(os.path.join(copy, file_name)), "local downloaded the film")

    def set_action(action):
        """Sets the Removed files action."""
        config = plugin_config(local)
        config["MissingContentAction"] = action
        config["FullScanIntervalHours"] = 0
        save_plugin_config(local, config)

    def remove_from_source():
        """Removes the film from source-a and waits until it is no longer listed."""
        shutil.rmtree(source, ignore_errors=True)
        rescan_until(a, "Movie", "Hidden Title", False, "source-a no longer lists the film")

    set_action("Ignore")
    remove_from_source()
    run_task(local, "ZooidUpdateTables")
    expect(os.path.exists(marker) and os.path.getsize(marker) == 0, "Ignore writes an empty .ignore in the title folder")
    expect(os.path.exists(os.path.join(copy, file_name)), "the hidden file is kept")
    expect((row() or {}).get("Status") == "Ignored", "the hidden row is Ignored")
    run_task(local, "ZooidDownloadContent")
    expect(os.path.exists(os.path.join(copy, file_name)), "a Sync run keeps the hidden file")

    make_film("source-a", title)
    rescan_until(a, "Movie", "Hidden Title", True, "the film is back on source-a")
    run_task(local, "ZooidUpdateTables")
    expect(not os.path.exists(marker), "the .ignore is removed once the title is back on the source")
    expect((row() or {}).get("Status") == "Synced", "the returned row is Synced again")

    remove_from_source()
    run_task(local, "ZooidUpdateTables")
    expect(os.path.exists(marker), "the title is hidden again once it is gone")
    set_action("Keep")
    run_task(local, "ZooidUpdateTables")
    expect(not os.path.exists(marker), "switching to Keep shows the title again")
    expect((row() or {}).get("Status") == "Synced", "Keep leaves the row Synced")

    with open(marker, "w", encoding="utf-8") as f:
        f.write("*.nfo\n")
    set_action("Ignore")
    run_task(local, "ZooidUpdateTables")
    with open(marker, encoding="utf-8") as f:
        expect(f.read() == "*.nfo\n", "a .ignore the user wrote is left as it is")
    expect((row() or {}).get("Status") == "Synced", "a title with the user's own .ignore is not marked hidden")
    set_action("Keep")
    run_task(local, "ZooidUpdateTables")
    expect(os.path.exists(marker), "showing titles never removes the user's .ignore")
    os.remove(marker)

    set_action("Delete")
    run_task(local, "ZooidUpdateTables")
    expect((row() or {}).get("Status") == "Deleting", "Delete marks the gone film for deletion")
    set_action("Ignore")
    run_task(local, "ZooidUpdateTables")
    expect((row() or {}).get("Status") != "Deleting", "switching to Ignore cancels the waiting deletion")
    run_task(local, "ZooidDownloadContent")
    expect(os.path.exists(os.path.join(copy, file_name)), "the file survives a Sync run after the switch")
    run_task(local, "ZooidUpdateTables")
    expect(os.path.exists(marker), "the next refresh hides the title instead")

    episode = os.path.join(STATE, "media", "source-b", "Shows", "Test Show (2023)", "Season 01", "Test Show (2023) - S01E02 - Second.mp4")
    parked = os.path.join(STATE, "parked-episode.mp4")
    show = os.path.join(STATE, "media", "local", "Shows", "Test Show (2023)")
    shutil.move(episode, parked)
    try:
        rescan_until(b, "Episode", "S01E02", False, "source-b no longer lists the second episode")
        run_task(local, "ZooidUpdateTables")
        expect(not os.path.exists(os.path.join(show, ".ignore")) and not os.path.exists(os.path.join(show, "Season 01", ".ignore")),
               "a single gone episode never hides the show or its season")
        expect(content_rows(local)["Test Show (2023) - S01E02 - Second.mp4"]["Status"] != "Ignored", "the gone episode is not marked hidden")
    finally:
        shutil.move(parked, episode)
        rescan_until(b, "Episode", "S01E02", True, "the second episode is back on source-b")

    set_action("Keep")
    run_task(local, "ZooidUpdateTables")
    expect(not os.path.exists(marker), "leaving Ignore shows the title again")
    shutil.rmtree(copy, ignore_errors=True)
    configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24)
    run_task(local, "ZooidUpdateTables")


def set_linking(api, peer, allow):
    """Lets a peer link here or stops it."""
    config = plugin_config(api)
    for entry in config["Servers"]:
        if entry["Name"] == peer:
            entry["AllowLinking"] = allow
            if allow and entry.get("Mode") in ("Pull", 0):
                entry["Mode"] = "Push"
    save_plugin_config(api, config)


def set_plays_as(api, peer, user_id):
    """Sets the user a connection's links and reads run as on this server, or the plugin's own when empty."""
    config = plugin_config(api)
    for entry in config["Servers"]:
        if entry["Name"] == peer:
            entry["PlaysAsUserId"] = user_id
    save_plugin_config(api, config)


def set_storage(api, server, library, mode):
    """Sets the Storage of one library mapping on local's entry for a server."""
    config = plugin_config(api)
    for entry in config["Servers"]:
        if entry["Name"] == server:
            for mapping in entry["LibraryMappings"]:
                if mapping["SourceLibraryName"] == library:
                    mapping["StorageMode"] = mode
    save_plugin_config(api, config)


def scenario_links(creds, apis):
    """A Link mapping writes a .strm that streams from the source through both servers, while copies already there stay copies."""
    local, a = apis["local"], apis["source-a"]
    lu, au = creds["servers"]["local"]["userId"], creds["servers"]["source-a"]["userId"]
    # Jellyfin derives an item's id from its path, and a pool that keeps removed rows would hand a
    # re-created film its earlier copy row, so every run links a film of its own.
    needle = f"Linked Film {uuid.uuid4().hex[:6]}"
    title = f"{needle} (2024)"
    folder = os.path.join(STATE, "media", "local", "Movies", title)
    link = os.path.join(folder, f"{title}.strm")
    shutil.rmtree(folder, ignore_errors=True)

    def forget_film():
        """Removes the film from source-a and local."""
        shutil.rmtree(os.path.join(STATE, "media", "source-a", "Movies", title), ignore_errors=True)
        shutil.rmtree(folder, ignore_errors=True)
        rescan_until(a, "Movie", needle, False, "source-a no longer lists the linked film")
        local.post("/Library/Refresh", None, expect=204)
        configure_local(creds, local, ["source-a", "source-b"])
        run_task(local, "ZooidUpdateTables")

    source_folder = make_film("source-a", title)
    source_file = os.path.join(source_folder, f"{title}.mp4")
    with open(os.path.join(source_folder, f"{title}.en.srt"), "w", encoding="utf-8") as f:
        f.write("1\n00:00:00,000 --> 00:00:01,000\nHello\n")
    rescan_until(a, "Movie", needle, True, "source-a lists the film to link")
    plot = "A linked film & its <details>, written from the source."
    update_item(a, find_item(a, "Movie", needle), {"Overview": plot, "Genres": ["Drama"], "ProductionYear": 2024})

    def row():
        """Returns the content sync row for the film."""
        return content_rows(local).get(f"{title}.mp4")

    try:
        configure_server(creds, a, "source-a", ["local"], {"local": "Pull"})
        configure_local(creds, local, ["source-a"])
        set_storage(local, "source-a", "Movies", "Link")

        run_task(local, "ZooidUpdateTables")
        expect(row() is None, "with linking off on the source, no link row is made")
        expect(content_rows(local)["Only A (2021).mp4"]["StorageMode"] == "Copy", "a copy already here stays a copy under a Link mapping")

        set_linking(a, "local", True)
        set_plays_as(a, "local", creds["servers"]["source-a"]["viewerId"])
        run_task(local, "ZooidUpdateTables")
        expect((row() or {}).get("StorageMode") == "Link" and (row() or {}).get("Status") == "Queued", "the new film is queued as a link")
        run_task(local, "ZooidDownloadContent")
        expect(os.path.exists(link) and not os.path.exists(os.path.join(folder, f"{title}.mp4")), "a .strm is written where the copy would go, and nothing is downloaded")
        expect(os.path.exists(os.path.join(folder, f"{title}.en.srt")), "the subtitle is downloaded beside the link")
        nfo = os.path.join(folder, f"{title}.nfo")
        expect(os.path.exists(nfo), "an .nfo is written beside the link")
        if os.path.exists(nfo):
            import xml.etree.ElementTree as ET
            movie = ET.parse(nfo).getroot()
            expect(movie.tag == "movie" and movie.findtext("plot") == plot and movie.findtext("year") == "2024" and movie.findtext("genre") == "Drama",
                   "the .nfo carries the source's plot, year, and genre")
        with open(link, encoding="utf-8") as f:
            url = f.read().strip()
        expect(url.startswith("http://127.0.0.1:8096/Zooid/Videos/") and "?k=" in url, "the .strm holds a loopback URL with a secret")
        expect(os.path.exists(os.path.join(STATE, "media", "local", "Movies", "Only A (2021)", "Only A (2021).mp4")), "the copied film is untouched")

        wait_until(lambda: find_item(local, "Movie", needle) is not None, 150, "local lists the linked film")
        item = find_item(local, "Movie", needle)
        wait_until(lambda: (local.get(f"/Items/{item['Id']}?userId={lu}").get("RunTimeTicks") or 0) > 0, 150, "the link gets its media info without being played")
        expect(local.get(f"/Items/{item['Id']}?userId={lu}").get("Overview") == plot, "local reads the link's plot from the .nfo")

        info = local.post(f"/Items/{item['Id']}/PlaybackInfo?userId={lu}", {}, expect=200)[1]
        source = info["MediaSources"][0]
        expect(source.get("Path") is None and source.get("IsRemote") is False and source.get("Protocol") == "File",
               "PlaybackInfo hides the loopback URL so clients play through local")
        status, body = local.call("GET", f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={source['Id']}", raw=True)
        with open(source_file, "rb") as f:
            original = f.read()
        expect(status in (200, 206) and body == original, "the static stream through local is the source's file, byte for byte")
        status, _ = local.call("GET", "/" + url.split("/", 3)[3], raw=True)
        expect(status == 403, "the link URL refuses a caller that is not local itself")

        # Per user: the source's own rules decide, and a refusal shows at PlaybackInfo.
        details = local.get(f"/Users/{lu}/Items/{item['Id']}")
        expect(all("/Zooid/Videos/" not in (m.get("Path") or "") for m in details.get("MediaSources") or []),
               "an item's details never show the link's URL")
        wrong = run(["docker", "exec", "zooid-it-local", "curl", "-s", "-o", "/dev/null", "-w", "%{http_code}", url.split("?k=")[0] + "?k=wrong"], capture=True, check=False)
        expect(wrong.stdout.strip() == "403", "the link URL refuses local itself when the secret is wrong")
        proxied = run(["docker", "exec", "zooid-it-local", "curl", "-s", "-o", "/dev/null", "-w", "%{http_code}", "-H", "X-Forwarded-For: 203.0.113.9", url], capture=True, check=False)
        expect(proxied.stdout.strip() == "403", "the link URL refuses a request that came through a proxy, even with the right secret")
        status, body = local.call("GET", f"/Items/{item['Id']}/File", raw=True)
        expect(status == 403 and b"Zooid/Videos" not in body, f"/Items/{{id}}/File refuses the link and never hands out its secret ({status})")
        status, body = local.call("GET", f"/Items/{item['Id']}/Download", raw=True)
        expect(status == 200 and b"Zooid/Videos" not in body, f"/Items/{{id}}/Download sends the file, never the link or its secret ({status})")
        viewer = Api("local-viewer", SERVERS["local"]["port"], "viewer-device")
        _, auth = viewer.post("/Users/AuthenticateByName", {"Username": "viewer", "Pw": ""}, expect=200)
        viewer.token = auth["AccessToken"]
        lv, av = creds["servers"]["local"]["viewerId"], creds["servers"]["source-a"]["viewerId"]
        status, _ = viewer.call("GET", f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={source['Id']}", raw=True)
        expect(status == 403, "a stream from a user who never pressed play is refused, though someone else is playing the link")
        policy = a.get(f"/Users/{av}")["Policy"]
        try:
            a.post(f"/Users/{av}/Policy", dict(policy, EnableMediaPlayback=False), expect=204)
            status, body = viewer.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={lv}", {}, raw=True)
            expect(status == 403 and b"may not play media" in body.lower(), "a link is refused at PlaybackInfo, with the reason, while the user it plays as may not play")
        finally:
            a.post(f"/Users/{av}/Policy", policy, expect=204)

        # The limit is checked before the viewer streams at all, since a probe at PlaybackInfo already
        # counts as their stream for a while.
        config = plugin_config(a)
        next(e for e in config["Servers"] if e["Name"] == "local")["LinkMaxStreams"] = 1
        save_plugin_config(a, config)
        local.call("GET", f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={source['Id']}", raw=True)
        status, body = viewer.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={lv}", {}, raw=True)
        expect(status == 403 and b"in use" in body.lower(), "a second user is refused while the source's stream limit is reached")
        status, _ = local.post(f"/Items/{item['Id']}/PlaybackInfo?userId={lu}", {})
        expect(status == 200, "the user already streaming may go on, since seeking is not a new stream")
        next(e for e in config["Servers"] if e["Name"] == "local")["LinkMaxStreams"] = 0
        save_plugin_config(a, config)
        status, _ = viewer.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={lv}", {}, raw=True)
        expect(status == 200, "once the source allows them, the same user may play")

        # Playback on the link shows on the source as a session and marks its file played there once.
        source_item = find_item(a, "Movie", needle)
        runtime = local.get(f"/Items/{item['Id']}?userId={lv}").get("RunTimeTicks") or 0
        play = {"ItemId": item["Id"], "MediaSourceId": source["Id"], "PlaySessionId": "it-link", "PositionTicks": 0, "CanSeek": True, "PlayMethod": "DirectPlay"}
        viewer.post("/Sessions/Playing", play, expect=204)

        def playing_on_a():
            """Returns the sessions on source-a playing the film as Zooid."""
            return [x for x in a.get("/Sessions") if x.get("Client") == "Zooid"
                    and (x.get("NowPlayingItem") or {}).get("Id", "").replace("-", "") == source_item["Id"].replace("-", "")]
        wait_until(lambda: len(playing_on_a()) == 1, 30, "playing the link shows on source-a as a Zooid session")
        expect(all(x.get("UserId", "").replace("-", "") == av.replace("-", "") for x in playing_on_a()), "the session is the user local plays as on the source")
        expect(not any(x.get("SupportsMediaControl") for x in playing_on_a()), "source-a shows no controls, since only local controls its own viewers")
        expect(playing_on_a()[0].get("DeviceName") == "local (ZooidIT)", f"the session is named after the connection and the viewer's client ({playing_on_a()[0].get('DeviceName')})")
        # Jellyfin turns a reported transcode with no transcode job behind it into direct play, so the
        # mapping of a real transcode to a direct stream is covered by the unit tests. Here the source
        # must show a direct play or stream, never a transcode it is not running.
        method = (playing_on_a()[0].get("PlayState") or {}).get("PlayMethod")
        expect(method in ("DirectPlay", "DirectStream"), f"source-a shows the link as a direct play or stream, never a transcode ({method})")
        viewer.post("/Sessions/Playing/Stopped", dict(play, PositionTicks=runtime), expect=204)
        wait_until(lambda: user_data(a, av, source_item["Id"])["Played"], 30, "stopping at the end marks the source's file played")
        wait_until(lambda: not playing_on_a(), 30, "the playback on source-a ends when playback stops")
        expect(any(x.get("Client") == "Zooid" and not x.get("NowPlayingItem") for x in a.get("/Sessions")),
               "the stopped session stays listed as idle, so source-a's dashboard shows it stop")
        expect(user_data(a, av, source_item["Id"]).get("PlayCount") == 1, "the source counts the play once")

        set_linking(a, "local", False)
        status, _ = local.call("GET", f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={source['Id']}", raw=True)
        expect(status >= 400, "turning linking off on the source stops the stream")

        # Promotion: the link becomes a full copy, downloaded the normal way, and then the .strm goes.
        configure_local(creds, local, ["source-a"])
        _, result = local.post("/Zooid/Sync/Content/Items/Promote", {"SourceItemIds": [row()["SourceItemId"]]}, expect=200)
        expect(result.get("Promoted") == 1 and row()["StorageMode"] == "Promoting", "the Sync tab marks the link to become a copy")
        copy = os.path.join(folder, f"{title}.mp4")
        run_task(local, "ZooidDownloadContent")
        expect(os.path.exists(copy) and not os.path.exists(link), "the copy is in place and the link is gone")
        with open(copy, "rb") as f:
            expect(f.read() == original, "the copy is the source's file")
        run_task(local, "ZooidUpdateTables")
        expect(row()["StorageMode"] == "Copy" and row()["Status"] == "Synced", "the row is a synced copy")
        wait_until(lambda: (find_item(local, "Movie", needle) or {}).get("Path", "").endswith(".mp4"), 150, "local lists the film as the copy")
    finally:
        configure_server(creds, a, "source-a", [])
        forget_film()



# --------------------------------------------------------------------------------------------------
# Link edge cases
# --------------------------------------------------------------------------------------------------

def http(api, method, path, headers=None, timeout=60):
    """One raw request with extra headers. Returns the status, the headers, and the body."""
    merged = dict(api._headers())
    merged.update(headers or {})
    req = urllib.request.Request(api.base + path, method=method, headers=merged)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return resp.status, dict(resp.headers), resp.read()
    except urllib.error.HTTPError as e:
        return e.code, dict(e.headers or {}), e.read()


def in_local(*args):
    """Runs curl inside the local container, so the request comes from local itself. Returns the status."""
    result = run(["docker", "exec", "zooid-it-local", "curl", "-s", "-o", "/dev/null", "-w", "%{http_code}", *args], capture=True, check=False)
    return result.stdout.strip()


def wait_scans_idle(api, timeout=300):
    """Waits until the server is not scanning its libraries, so a scenario does not start on top of the last one's clean up."""
    deadline = time.monotonic() + timeout
    quiet = 0
    while time.monotonic() < deadline:
        # A second refresh cancels the first and starts over, so one idle answer may fall between the two.
        idle = all(t.get("State") == "Idle" for t in api.get("/ScheduledTasks") if t.get("Key") in ("RefreshLibrary", "ZooidUpdateTables", "ZooidDownloadContent"))
        quiet = quiet + 1 if idle else 0
        if quiet == 2:
            return
        time.sleep(2)


class LinkedFilm:
    """A film on source-a held on local as a link, for one scenario. Leaves the pool as it found it."""

    def __init__(self, creds, apis, needle=None, seconds=2, size="64x64", local_flags=None):
        """Initializes the film, its title, and the flags local runs with."""
        self.creds, self.apis = creds, apis
        self.a, self.local = apis["source-a"], apis["local"]
        self.lu = creds["servers"]["local"]["userId"]
        self.needle = needle or f"Edge {uuid.uuid4().hex[:6]}"
        self.title = f"{self.needle} (2024)"
        self.folder = os.path.join(STATE, "media", "local", "Movies", self.title)
        self.source_folder = os.path.join(STATE, "media", "source-a", "Movies", self.title)
        self.link = os.path.join(self.folder, f"{self.title}.strm")
        self.seconds, self.size = seconds, size
        self.local_flags = dict(dict(FullScanIntervalHours=0, MissingContentAction="Keep"), **(local_flags or {}))

    def setup(self, write=True):
        """Prepares the source and local, and writes the link when asked."""
        wait_scans_idle(self.local)
        wait_scans_idle(self.a)
        make_film("source-a", self.title, self.seconds, self.size)
        self.source_file = os.path.join(self.source_folder, f"{self.title}.mp4")
        rescan_until(self.a, "Movie", self.needle, True, f"source-a lists {self.needle}")
        configure_server(self.creds, self.a, "source-a", ["local"], {"local": "Pull"})
        set_linking(self.a, "local", True)
        self.configure()
        if write:
            self.write()
        return self

    def configure(self, **flags):
        """Configures local to link source-a's Movies library with the given flags."""
        configure_local(self.creds, self.local, ["source-a"], **dict(self.local_flags, **flags))
        set_storage(self.local, "source-a", "Movies", "Link")

    def write(self):
        """Runs the tasks that write the link."""
        run_task(self.local, "ZooidUpdateTables")
        run_task(self.local, "ZooidDownloadContent")
        wait_until(lambda: find_item(self.local, "Movie", self.needle) is not None, 150, f"local lists {self.needle}")
        self.item = find_item(self.local, "Movie", self.needle)

    def row(self):
        """Returns the content sync row for the film."""
        return content_rows(self.local).get(f"{self.title}.mp4")

    def play_info(self, api=None, user=None):
        """Asks for playback info for the film and returns the status and body."""
        api = api or self.local
        status, body = api.call("POST", f"/Items/{self.item['Id']}/PlaybackInfo?userId={user or self.lu}", {}, raw=True)
        self.source = json.loads(body)["MediaSources"][0] if status == 200 else None
        return status, body

    def original(self):
        """Returns the source file's bytes."""
        with open(self.source_file, "rb") as f:
            return f.read()

    def teardown(self):
        """Removes the source entry and the source files."""
        configure_server(self.creds, self.a, "source-a", [])
        shutil.rmtree(self.source_folder, ignore_errors=True)
        shutil.rmtree(self.folder, ignore_errors=True)
        rescan_until(self.a, "Movie", self.needle, False, f"source-a no longer lists {self.needle}")
        self.local.post("/Library/Refresh", None, expect=204)
        # Back to the pool's own defaults, so no scenario's settings carry into the next.
        configure_local(self.creds, self.local, ["source-a", "source-b"], FullScanIntervalHours=24, MissingContentAction="Keep")
        run_task(self.local, "ZooidUpdateTables")


def set_entry(api, peer, **fields):
    """Changes fields of one connection entry by its name."""
    config = plugin_config(api)
    for entry in config["Servers"]:
        if entry["Name"] == peer:
            entry.update(fields)
    save_plugin_config(api, config)


def scenario_depot(creds, apis):
    """A depot fills its pool cache with a source's film, a linking server plays it from the depot byte for byte, the depot stands in only while the source allows the play, and it names a title only to a caller that shows its source's vouch."""
    film = LinkedFilm(creds, apis, seconds=12, size="160x120")
    a, b, local = apis["source-a"], apis["source-b"], apis["local"]
    depot_root = "/config/depot"
    try:
        film.setup()
        # source-b is the depot. It links source-a's Movies into a library of its own, since its media folder is read only.
        run(["docker", "exec", "zooid-it-source-b", "mkdir", "-p", depot_root])
        if not any(f["Name"] == "Depot" for f in b.get("/Library/VirtualFolders")):
            b.post(f"/Library/VirtualFolders?name=Depot&collectionType=movies&refreshLibrary=false&paths={urllib.parse.quote(depot_root)}", {"LibraryOptions": {}}, expect=204)
        depot_lib = next(f for f in b.get("/Library/VirtualFolders") if f["Name"] == "Depot")["ItemId"]
        configure_server(creds, a, "source-a", ["local", "source-b"], {"local": "Pull", "source-b": "Pull"})
        set_linking(a, "local", True)
        set_linking(a, "source-b", True)
        set_entry(a, "local", ReaderRating="Low")
        configure_server(creds, b, "source-b", ["source-a"], {"source-a": "Pull"},
                         EnableContentSync=True, DownloadNewContentMode="Enabled", MinimumFreeDiskSpaceGb=0,
                         Role="Depot", LinkCacheSizeGb=1, PoolSharePercent=100, HoldersPerTitle=1)
        a_movies = creds["servers"]["source-a"]["libraries"]["Movies"]
        set_entry(b, "source-a", LibraryMappings=[{
            "SourceLibraryId": a_movies, "SourceLibraryName": "Movies", "SourceRootPath": "/media/Movies",
            "LocalLibraryId": depot_lib, "LocalLibraryName": "Depot", "LocalRootPath": depot_root,
            "IsEnabled": True, "FilterMode": "AllowAll", "FilteredItems": [], "StorageMode": "Link"}])
        set_entry(b, "local", ReaderRating="High")

        def held():
            """Runs a Sync content then a Fill pool cache on the depot, and returns whether its pool holds the film."""
            run_task(b, "ZooidContent", timeout=600)
            run_task(b, "ZooidPool", timeout=600)
            titles = b.get("/Zooid/Cache/Pool/Titles?take=200").get("Items") or []
            return any(film.needle in (t.get("Name") or "") for t in titles)

        wait_until(held, 240, "the depot fills its pool cache with the film once source-a has its piece list")
        summary = b.get("/Zooid/Cache/Pool")
        # Another film of source-a may be held too, once an earlier scenario had it copied.
        sizes = {t["Name"]: t["Bytes"] for t in b.get("/Zooid/Cache/Pool/Titles?take=200")["Items"]}
        ours = [size for name, size in sizes.items() if film.needle in name]
        expect(summary.get("SetUp") and summary.get("Online") and summary.get("UsedBytes") == sum(sizes.values()) and ours == [len(film.original())],
               f"the pool cache is set up, online, and holds the film's bytes ({summary}, {sizes})")

        # local learns the depot's holdings on its own Sync content, then plays the film from the depot.
        run_task(local, "ZooidContent", timeout=600)
        status, body = film.play_info()
        expect(status == 200, f"the link plays ({status} {body[:200]!r})")
        base = f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}"
        data = film.original()
        status, _, got = http(local, "GET", base, timeout=120)
        expect(status == 200 and got == data, f"the film streams whole and unchanged ({status}, {len(got)} of {len(data)})")
        start, end = len(data) // 3, len(data) // 3 * 2
        status, _, got = http(local, "GET", base, {"Range": f"bytes={start}-{end - 1}"}, timeout=120)
        expect(status == 206 and got == data[start:end], f"a range streams the same bytes ({status})")

        def read_on_depot():
            """Returns whether the depot shows the film as read."""
            titles = b.get("/Zooid/Cache/Pool/Titles?take=200").get("Items") or []
            return any(film.needle in (t.get("Name") or "") and t.get("LastReadUtc") for t in titles)
        wait_until(read_on_depot, 30, "the depot served the play, since source-a rates local Low and the depot rates it High")

        # The source decides every play. With linking off for local, the depot does not stand in.
        set_linking(a, "local", False)
        status, _ = film.play_info()
        expect(status != 200, f"the depot does not stand in for a play the source refuses ({status})")
        set_linking(a, "local", True)

        # Holdings name titles, never paths or files the caller could not read.
        status, holdings = local.call("POST", "/Zooid/Peer/Depot/Holdings", {"Vouches": []})
        expect(status == 403, f"the holdings route refuses an unsigned call, even an administrator's ({status})")
        status, _ = a.call("GET", "/Zooid/Peer/Vouch")
        expect(status == 403, f"the vouch route refuses an unsigned call, even an administrator's ({status})")

        # local shows the depot source-a's vouch with each holdings request. With source-a's entry for local off,
        # source-a gives local no vouch, so the depot leaves the film out of local's holdings. The restart makes local
        # drop the vouch it kept and ask source-a for a new one.
        def last_read():
            """Returns when the depot last served the film."""
            titles = b.get("/Zooid/Cache/Pool/Titles?take=200").get("Items") or []
            return next((t.get("LastReadUtc") for t in titles if film.needle in (t.get("Name") or "")), None)
        set_entry(a, "local", IsEnabled=False)
        restart_container("local", local)
        run_task(local, "ZooidHoldings", timeout=120)
        set_entry(a, "local", IsEnabled=True)
        before = last_read()
        status, body = film.play_info()
        expect(status == 200, f"the link plays from source-a once its entry for local is back on ({status} {body[:200]!r})")
        status, _, got = http(local, "GET", base, timeout=120)
        expect(status == 200 and got == data, f"the film streams whole from source-a ({status}, {len(got)} of {len(data)})")
        time.sleep(3)
        expect(last_read() == before, "with no vouch from source-a, the depot's holdings for local leave out source-a's film, so the depot serves nothing")

        # With the entry back on, local's next run gets a new vouch, and the depot names the film and serves it again.
        run_task(local, "ZooidHoldings", timeout=120)
        status, body = film.play_info()
        expect(status == 200, f"the link plays again once source-a vouches for local ({status} {body[:200]!r})")
        status, _, got = http(local, "GET", base, timeout=120)
        expect(status == 200 and got == data, f"the film streams whole once more ({status}, {len(got)} of {len(data)})")
        wait_until(lambda: last_read() != before, 30, "the depot serves the film again once source-a vouches for local")
    finally:
        set_entry(a, "local", IsEnabled=True)
        configure_server(creds, b, "source-b", [], PoolSharePercent=0, LinkCacheSizeGb=0, Role="Server")
        if any(f["Name"] == "Depot" for f in b.get("/Library/VirtualFolders")):
            b.call("DELETE", "/Library/VirtualFolders?name=Depot&refreshLibrary=false")
        run(["docker", "exec", "zooid-it-source-b", "rm", "-rf", depot_root], check=False)
        film.teardown()


def scenario_reverse_proxy(creds, apis):
    """With source-a behind nginx set up as docs/ReverseProxy.md says, signed calls, a link stream with ranges, and a copy all work through it, and a proxy that strips a path prefix is refused."""
    local = apis["local"]
    run(["docker", "start", "zooid-it-proxy"], check=False)
    film = LinkedFilm(creds, apis, seconds=12, size="160x120")
    key = None
    try:
        film.setup(write=False)
        key = entry_of(plugin_config(local), creds, "source-a")["Key"]
        set_entry(local, "source-a", Url="http://proxy", AllowPrivateNetwork=True)
        check = local.post("/Zooid/Hints/CheckPeer", {"ServerKey": key}, expect=200)[1]
        expect(check.get("Reachable") and check.get("HasPlugin"), f"a signed call through the proxy is answered by Zooid ({check})")

        film.write()
        status, body = film.play_info()
        expect(status == 200, f"a link through the proxy plays ({status} {body[:200]!r})")
        base = f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}"
        data = film.original()
        status, _, got = http(local, "GET", base, timeout=120)
        expect(status == 200 and got == data, f"the link streams whole through the proxy ({status}, {len(got)} of {len(data)})")
        status, _, got = http(local, "GET", base, {"Range": "bytes=5000-9999"}, timeout=120)
        expect(status == 206 and got == data[5000:10000], f"a range through the proxy is the source's bytes ({status})")

        # The same film as a copy, which reads the piece list and the file through the proxy.
        set_storage(local, "source-a", "Movies", "Copy")
        os.remove(film.link)
        run_task(local, "ZooidUpdateTables")
        copy = os.path.join(film.folder, f"{film.title}.mp4")

        def copied():
            """Runs a Sync content and returns whether the copy arrived whole."""
            run_task(local, "ZooidDownloadContent")
            return os.path.exists(copy) and open(copy, "rb").read() == data
        wait_until(copied, 180, "a copy downloads through the proxy and matches the source")

        # A proxy that strips a prefix changes the path the signature covers, so source-a refuses the call.
        set_entry(local, "source-a", Url="http://proxy/strip")
        stripped = local.post("/Zooid/Hints/CheckPeer", {"ServerKey": key}, expect=200)[1]
        expect(not stripped.get("HasPlugin"), f"a proxy that strips the path prefix breaks the signature ({stripped})")
    finally:
        if key:
            set_entry(local, "source-a", Url=SERVERS["source-a"]["internal"])
        film.teardown()


def scenario_address_lock(creds, apis):
    """source-a takes local's signed calls when its address lock names local's host name or address, refuses them from outside it, and shows the address local last called from."""
    local, a = apis["local"], apis["source-a"]
    key = entry_of(plugin_config(local), creds, "source-a")["Key"]
    local_id = creds["servers"]["local"]["zooidId"]

    def answered():
        """Has local make a signed call to source-a and returns whether Zooid answered it."""
        return bool(local.post("/Zooid/Hints/CheckPeer", {"ServerKey": key}, expect=200)[1].get("HasPlugin"))

    def last_call():
        """Returns source-a's row for local, with the address local last called from."""
        return next(c for c in a.get("/Zooid/Connections")["Connections"] if c["ServerId"] == local_id)

    try:
        set_entry(a, "local", AddressLock=["203.0.113.0/24"])
        expect(not answered(), "a call from outside the address lock is refused")
        row = last_call()
        expect(row["LastCallRefused"] and row["LastCallerAddress"], f"source-a shows the refused address local called from ({row})")

        set_entry(a, "local", AddressLock=["local"])
        expect(answered(), "a lock to local's host name takes its calls")
        expect(not last_call()["LastCallRefused"], "the last call is no longer marked refused")

        set_entry(a, "local", AddressLock=[row["LastCallerAddress"]])
        expect(answered(), f"a lock to the address source-a showed takes local's calls ({row['LastCallerAddress']})")
    finally:
        set_entry(a, "local", AddressLock=[])


def scenario_link_ranges(creds, apis):
    """Seeking reads exactly the bytes asked for, through local's stream route, the proxy, and source-a."""
    film = LinkedFilm(creds, apis, seconds=20, size="320x240").setup()
    try:
        film.play_info()
        data = film.original()
        base = f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}"
        for label, header, expected in (
            ("a middle range", "bytes=1000-1999", data[1000:2000]),
            ("an open ended range", f"bytes={len(data) - 500}-", data[-500:]),
            ("a suffix range", "bytes=-300", data[-300:]),
            ("the first byte", "bytes=0-0", data[:1]),
        ):
            status, headers, body = http(film.local, "GET", base, {"Range": header})
            expect(status == 206 and body == expected, f"{label} ({header}) is the source's bytes, as 206 ({status}, {len(body)} bytes)")
        status, headers, body = http(film.local, "GET", base, {"Range": f"bytes={len(data) + 10}-"})
        expect(status == 416, f"a range past the end is refused as 416 ({status})")
        status, headers, body = http(film.local, "GET", base)
        expect(status == 200 and body == data, "the whole file reads back unchanged")
        ranges = [http(film.local, "GET", base, {"Range": f"bytes={i * 4096}-{i * 4096 + 4095}"})[2] for i in range(len(data) // 4096)]
        expect(b"".join(ranges) == data[:len(ranges) * 4096], "reading the file in 4 KB pieces, as a player seeking would, gives the same bytes")
    finally:
        film.teardown()


def scenario_link_care(creds, apis):
    """The source gives a link its media info and trickplay images, a speed limit leaves the bytes unchanged, direct play streams for the user who asked, and the content sync flags a dead link."""
    film = LinkedFilm(creds, apis, seconds=25, size="320x240").setup(write=False)
    a, local = film.a, film.local
    av = creds["servers"]["source-a"]["viewerId"]
    lv = creds["servers"]["local"]["viewerId"]
    policy = a.get(f"/Users/{av}")["Policy"]
    library = next(f for f in a.get("/Library/VirtualFolders") if f["Name"] == "Movies")
    try:
        # Source-a makes trickplay images for the film before local links it.
        a.post("/Library/VirtualFolders/LibraryOptions", {"Id": library["ItemId"], "LibraryOptions": dict(library["LibraryOptions"], EnableTrickplayImageExtraction=True)}, expect=204)
        source_item = find_item(a, "Movie", film.needle)
        run_task(a, "RefreshTrickplayImages", timeout=600)
        made = wait_until(lambda: bool(a.get(f"/Items/{source_item['Id']}?userId={creds['servers']['source-a']['userId']}&fields=Trickplay").get("Trickplay")), 120, "source-a made trickplay images for the film")

        film.write()
        wait_until(lambda: (local.get(f"/Items/{film.item['Id']}?userId={film.lu}").get("RunTimeTicks") or 0) > 0, 150, "the link gets its media info")
        logs = run(["docker", "logs", "--since", "10m", "zooid-it-local"], capture=True, check=False)
        expect(f"Took the media info for the link /media/Movies/{film.title}/{film.title}.strm" in logs.stdout + logs.stderr, "the media info came from the source, not from probing the file")
        streams = local.get(f"/Items/{film.item['Id']}?userId={film.lu}").get("MediaStreams") or []
        expect({"Video", "Audio"} <= {s.get("Type") for s in streams}, "the link lists the file's video and audio streams")
        if made:
            def manifest():
                """Returns the trickplay manifest of the link."""
                return next(iter((local.get(f"/Items/{film.item['Id']}?userId={film.lu}&fields=Trickplay").get("Trickplay") or {}).values()), {})
            wait_until(lambda: bool(manifest()), 60, "the link has the trickplay images source-a made")
            width = next(iter(manifest()), None)
            if width:
                status, _, tile = http(local, "GET", f"/Videos/{film.item['Id']}/Trickplay/{width}/0.jpg")
                expect(status == 200 and tile[:2] == b"\xff\xd8", f"local serves a trickplay tile for the link ({status})")

        # A speed limit on the source leaves every byte and range as it was.
        config = plugin_config(a)
        next(e for e in config["Servers"] if e["Name"] == "local")["LinkStreamSpeedMbps"] = 50
        save_plugin_config(a, config)
        film.play_info()
        data = film.original()
        base = f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}"
        status, _, body = http(local, "GET", base)
        expect(status == 200 and body == data, "with a speed limit on the source, the whole file reads back unchanged")
        status, _, body = http(local, "GET", base, {"Range": "bytes=1000-1999"})
        expect(status == 206 and body == data[1000:2000], f"with a speed limit, a range is still the source's bytes ({status})")

        # Two viewers of one link both play it, and both stream as the user the connection plays as.
        viewer = Api("local-viewer", SERVERS["local"]["port"], "viewer-device")
        _, auth = viewer.post("/Users/AuthenticateByName", {"Username": "viewer", "Pw": ""}, expect=200)
        viewer.token = auth["AccessToken"]
        film.play_info()
        status, _ = viewer.call("POST", f"/Items/{film.item['Id']}/PlaybackInfo?userId={lv}", {}, raw=True)
        expect(status == 200, f"a second user may play the link too ({status})")
        status, _, body = http(viewer, "GET", base)
        expect(status == 200 and body == data, f"the second user's direct play streams the file ({status})")
        set_plays_as(a, "local", av)
        a.post(f"/Users/{av}/Policy", dict(policy, EnableMediaPlayback=False), expect=204)
        status, _, _ = http(local, "GET", base)
        expect(status == 403, f"once the user the connection plays as may not play, the source refuses the stream ({status})")
        a.post(f"/Users/{av}/Policy", policy, expect=204)
        set_plays_as(a, "local", "")

        # The content sync checks links against the source: a file that is gone flags the link.
        expect(film.row().get("Status") == "Synced", "the link is settled before its file goes")
        os.remove(film.source_file)
        rescan_until(a, "Movie", film.needle, False, "source-a no longer lists the film")
        run_task(local, "ZooidDownloadContent")
        row = film.row() or {}
        expect(row.get("Status") == "Errored" and (row.get("ErrorMessage") or "").startswith("Link check: "), f"the content sync flags the dead link on the Sync tab ({row.get('Status')}: {row.get('ErrorMessage')})")
        run_task(local, "ZooidDownloadContent")
        row = film.row() or {}
        expect(row.get("Status") == "Errored", "the flagged link is not retried as a failed write")
    finally:
        a.post(f"/Users/{av}/Policy", policy, expect=204)
        a.post("/Library/VirtualFolders/LibraryOptions", {"Id": library["ItemId"], "LibraryOptions": library["LibraryOptions"]}, expect=204)
        config = plugin_config(a)
        for entry in config["Servers"]:
            entry["LinkStreamSpeedMbps"] = 0
        save_plugin_config(a, config)
        film.teardown()


def scenario_link_cache(creds, apis):
    """A played link is cached, plays from the cache under local's own rules while the source refuses, is not reported to the source while it plays from the cache, and the cache empties when it is switched off."""
    film = LinkedFilm(creds, apis, seconds=20, size="320x240", local_flags=dict(LinkCacheSizeGb=1, LinkCacheRetentionDays=0)).setup()
    a, local = film.a, film.local
    try:
        expect(local.get("/Zooid/Cache/Links").get("Enabled") is True, "the link cache is on")
        film.play_info()
        data = film.original()
        base = f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}"
        play = {"ItemId": film.item["Id"], "MediaSourceId": film.source["Id"], "PlaySessionId": uuid.uuid4().hex, "PositionTicks": 0, "CanSeek": True, "PlayMethod": "DirectPlay"}
        local.post("/Sessions/Playing", play, expect=204)
        wait_until(lambda: local.get("/Zooid/Cache/Links").get("Files") == 1, 90, "playing the link caches its file")
        expect(local.get("/Zooid/Cache/Links").get("UsedBytes") == len(data), "the cached file is the size of the source's")
        expect((film.row() or {}).get("Cached") is True, "the Sync tab shows the link as cached")
        expect(os.path.exists(film.link) and not os.path.exists(os.path.join(film.folder, f"{film.title}.mp4")), "the link is still a .strm, with no copy in the library")
        local.post("/Sessions/Playing/Stopped", dict(play, PositionTicks=10_000_000), expect=204)

        # Played again, the cached link plays from here, and the source is told nothing.
        source_item = find_item(a, "Movie", film.needle)
        again = dict(play, PlaySessionId=uuid.uuid4().hex)
        local.post("/Sessions/Playing", again, expect=204)
        local.post("/Sessions/Playing/Progress", dict(again, PositionTicks=5_000_000), expect=204)
        time.sleep(8)
        on_a = [x for x in a.get("/Sessions") if x.get("Client") == "Zooid"
                and (x.get("NowPlayingItem") or {}).get("Id", "").replace("-", "") == source_item["Id"].replace("-", "")]
        expect(not on_a, "playing from the cache does not show on the source")
        local.post("/Sessions/Playing/Stopped", dict(again, PositionTicks=10_000_000), expect=204)

        # The source now refuses this server outright. A cached link does not ask it.
        set_linking(a, "local", False)
        status, _ = film.play_info()
        expect(status == 200, f"a cached link plays although the source no longer allows linking ({status})")
        status, _, body = http(local, "GET", base)
        expect(status == 200 and body == data, f"the cached link's bytes are the file's ({status})")
        status, _, body = http(local, "GET", base, {"Range": "bytes=1000-1999"})
        expect(status == 206 and body == data[1000:2000], f"a range of a cached link is the file's bytes ({status})")
        set_linking(a, "local", True)

        film.configure(LinkCacheSizeGb=0)
        expect(local.get("/Zooid/Cache/Links").get("Enabled") is False, "the cache is off at size 0")
        leftovers = run(["docker", "exec", "zooid-it-local", "sh", "-c", "ls /cache/zooid-links 2>/dev/null | wc -l"], capture=True, check=False).stdout.strip()
        expect(leftovers == "0", f"switching the cache off empties it ({leftovers} file(s) left)")
        film.play_info()
        status, _, body = http(local, "GET", base)
        expect(status == 200 and body == data, f"with the cache off the link streams from the source again ({status})")

        # Cached again, the link is listed under the Cached filter, and keeping it moves the cached
        # file into the library without the source, which refuses.
        film.configure(LinkCacheSizeGb=1, LinkCacheRetentionDays=0)
        film.play_info()
        play = dict(play, PlaySessionId=uuid.uuid4().hex, MediaSourceId=film.source["Id"])
        local.post("/Sessions/Playing", play, expect=204)
        wait_until(lambda: local.get("/Zooid/Cache/Links").get("Files") == 1, 90, "playing the link caches its file again")
        local.post("/Sessions/Playing/Stopped", dict(play, PositionTicks=10_000_000), expect=204)
        listed = local.get("/Zooid/Sync/Content/Items?cached=true&take=200")["Items"]
        expect([r["SourceItemId"] for r in listed] == [film.row()["SourceItemId"]], f"the Cached filter lists the cached link and nothing else ({len(listed)})")
        set_linking(a, "local", False)
        _, result = local.post("/Zooid/Sync/Content/Items/Promote", {"SourceItemIds": [film.row()["SourceItemId"]]}, expect=200)
        expect(result.get("Promoted") == 1 and result.get("FromCache") == 1, f"keeping the link takes its file from the cache ({result})")
        copy = os.path.join(film.folder, f"{film.title}.mp4")
        wait_until(lambda: os.path.exists(copy) and not os.path.exists(film.link), 120, "the cached file is in the library and the link is gone")
        with open(copy, "rb") as f:
            expect(f.read() == data, "the kept copy is the source's file")
        expect(local.get("/Zooid/Cache/Links").get("Files") == 0, "the file left the cache when it moved into the library")
        wait_until(lambda: (film.row() or {}).get("StorageMode") == "Copy", 60, "the row is a copy")
    finally:
        set_linking(a, "local", True)
        film.teardown()


def scenario_link_compatibility(creds, apis):
    """Compatibility mode lets a player that sends no token stream a link by its play session: never while off, from a source that allows it under Enabled, from the link cache once cached, and only from the cache under Cached only."""
    film = LinkedFilm(creds, apis, seconds=10, size="320x240", local_flags=dict(LinkCacheSizeGb=1, LinkCacheRetentionDays=0)).setup()
    a, local = film.a, film.local
    try:
        data = film.original()

        def press_play():
            """Asks for playback as the signed in user, as Kodi and Android do first, and returns the play session Jellyfin gave."""
            status, body = film.play_info()
            expect(status == 200, f"the signed in user may play the link ({status})")
            return json.loads(body)["PlaySessionId"]

        def tokenless(play_session):
            """Streams the link with no Authorization header and no api_key, naming only the play session. Returns the status and body."""
            path = f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}&PlaySessionId={play_session}"
            req = urllib.request.Request(local.base + path, method="GET")
            try:
                with urllib.request.urlopen(req, timeout=60) as resp:
                    return resp.status, resp.read()
            except urllib.error.HTTPError as e:
                return e.code, e.read()

        session = press_play()
        status, _ = tokenless(session)
        expect(status == 403, f"with compatibility mode off, a stream with no token is refused though it names a play session ({status})")

        # Enabled here and allowed by the source: the stream comes from the source for the user who pressed play.
        film.configure(LinkCompatibility="Enabled")
        set_entry(a, "local", LinkCompatibility=True)
        session = press_play()
        status, body = tokenless(session)
        expect(status == 200 and body == data, f"with both servers allowing it, a stream with no token plays the source's file byte for byte ({status}, {len(body)} of {len(data)})")
        status, _ = tokenless(uuid.uuid4().hex)
        expect(status == 403, f"a play session Jellyfin never gave opens nothing ({status})")
        expect(local.get("/Zooid/Cache/Links").get("Files") == 0, "a stream from the source leaves the link cache empty")

        # The source turns it off: the stream is refused, and the file is queued for the cache.
        set_entry(a, "local", LinkCompatibility=False)
        session = press_play()
        status, body = tokenless(session)
        expect(status == 403 and b"cached" in body.lower(), f"with the source not allowing it, a stream with no token is refused and told to wait for the cache ({status} {body[:120]!r})")
        wait_until(lambda: local.get("/Zooid/Cache/Links").get("Files") == 1, 90, "the refused stream queues the file for the link cache")
        status, body = tokenless(session)
        expect(status == 200 and body == data, f"once cached, the same play session streams the file from the cache ({status})")

        # Cached only: the cached file plays, and with the cache emptied nothing does, though the source allows it.
        film.configure(LinkCompatibility="CachedOnly")
        set_entry(a, "local", LinkCompatibility=True)
        session = press_play()
        status, body = tokenless(session)
        expect(status == 200 and body == data, f"under Cached only, a cached link plays for a player with no token ({status})")
        film.configure(LinkCompatibility="CachedOnly", LinkCacheSizeGb=0)
        session = press_play()
        status, _ = tokenless(session)
        expect(status == 403, f"under Cached only, a link not in the cache is refused even though the source allows it ({status})")
    finally:
        set_entry(a, "local", LinkCompatibility=False)
        film.configure(LinkCompatibility="Disabled", LinkCacheSizeGb=0)
        film.teardown()


def scenario_link_download(creds, apis):
    """The Download button on a link saves the source's file under the copy's name, a user barred from downloading on either server is refused, a cached link downloads from the cache under local's rules alone, Jellyfin's file route still refuses a link, and the link's media source shows the file's size."""
    film = LinkedFilm(creds, apis, seconds=10, size="320x240", local_flags=dict(LinkCacheSizeGb=1, LinkCacheRetentionDays=0)).setup()
    a, local = film.a, film.local
    au = creds["servers"]["source-a"]["userId"]
    source_policy = a.get(f"/Users/{au}")["Policy"]
    local_policy = local.get(f"/Users/{film.lu}")["Policy"]
    path = f"/Items/{film.item['Id']}/Download"

    def saved_as(headers):
        """Returns the response's Content-Disposition header."""
        return {k.lower(): v for k, v in headers.items()}.get("content-disposition", "")

    try:
        data = film.original()
        film.play_info()
        expect(film.source.get("Size") == len(data), f"the link's media source shows the file's size, not the .strm's ({film.source.get('Size')} of {len(data)})")
        status, headers, body = http(local, "GET", path)
        expect(status == 200 and body == data, f"downloading the link gives the source's file ({status}, {len(body)} bytes)")
        expect(saved_as(headers).startswith("attachment") and f"{film.title}.mp4" in saved_as(headers), f"the download is saved under the copy's name ({saved_as(headers)})")
        status, _, body = http(local, "GET", path, {"Range": "bytes=1000-1999"})
        expect(status == 206 and body == data[1000:2000], f"a download resumes from a range ({status})")
        status, _, body = http(local, "GET", f"/Items/{film.item['Id']}/File")
        expect(status == 403 and b"/Zooid/Videos/" not in body, f"Jellyfin's file route still refuses a link ({status})")

        a.post(f"/Users/{au}/Policy", dict(source_policy, EnableContentDownloading=False), expect=204)
        status, _, body = http(local, "GET", path)
        expect(status == 403 and b"may not download media" in body.lower(), f"a user the source bars from downloading is refused, with the reason ({status}: {body[:200]!r})")
        status, _ = film.play_info()
        expect(status == 200, f"the same user may still play the link ({status})")
        a.post(f"/Users/{au}/Policy", source_policy, expect=204)

        local.post(f"/Users/{film.lu}/Policy", dict(local_policy, EnableContentDownloading=False), expect=204)
        status, _, _ = http(local, "GET", path)
        expect(status == 403, f"a user barred from downloading here is refused before the source is asked ({status})")
        local.post(f"/Users/{film.lu}/Policy", local_policy, expect=204)

        film.play_info()
        play = {"ItemId": film.item["Id"], "MediaSourceId": film.source["Id"], "PlaySessionId": uuid.uuid4().hex, "PositionTicks": 0, "CanSeek": True, "PlayMethod": "DirectPlay"}
        local.post("/Sessions/Playing", play, expect=204)
        wait_until(lambda: local.get("/Zooid/Cache/Links").get("Files") == 1, 90, "playing the link caches its file")
        local.post("/Sessions/Playing/Stopped", dict(play, PositionTicks=10_000_000), expect=204)
        status, headers, body = http(local, "GET", path)
        expect(status == 200 and body == data, f"a cached link downloads the file ({status}, {len(body)} bytes)")
        expect(saved_as(headers).startswith("attachment") and f"{film.title}.mp4" in saved_as(headers), f"a cached download is saved under the copy's name ({saved_as(headers)})")

        # A cached file is local's own, so the source's refusal does not reach it.
        a.post(f"/Users/{au}/Policy", dict(source_policy, EnableContentDownloading=False), expect=204)
        set_linking(a, "local", False)
        status, _, body = http(local, "GET", path)
        expect(status == 200 and body == data, f"a cached link downloads although the source refuses ({status}, {len(body)} bytes)")
        local.post(f"/Users/{film.lu}/Policy", dict(local_policy, EnableContentDownloading=False), expect=204)
        status, _, _ = http(local, "GET", path)
        expect(status == 403, f"a cached link still needs download permission here ({status})")
    finally:
        set_linking(a, "local", True)
        a.post(f"/Users/{au}/Policy", source_policy, expect=204)
        local.post(f"/Users/{film.lu}/Policy", local_policy, expect=204)
        film.teardown()


def scenario_link_cache_rules(creds, apis):
    """Link streams at once holds a connection to its limit, starting an episode caches the next one ahead, a library left out of the cache has its files dropped, a show picked to always keep becomes full copies in the library, removing the pick turns them back into links with each copy moved into the cache, and a copy kept by hand stays until it is turned back from the Storage tab."""
    local, b = apis["local"], apis["source-b"]
    lu, bu = creds["servers"]["local"]["userId"], creds["servers"]["source-b"]["userId"]
    needle = f"Cache Show {uuid.uuid4().hex[:6]}"
    show = f"{needle} (2024)"
    season = os.path.join(STATE, "media", "source-b", "Shows", show, "Season 01")
    local_show = os.path.join(STATE, "media", "local", "Shows", show)
    os.makedirs(season, exist_ok=True)
    for number in (1, 2, 3):
        ffmpeg(season, "-f", "lavfi", "-i", "testsrc=duration=5:size=160x120:rate=10", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
               "-t", "5", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{show} - S01E0{number} - Part {number}.mp4")

    def episodes(api):
        """Returns the episodes of the show, in order."""
        items = api.get("/Items?IncludeItemTypes=Episode&Recursive=true&Fields=Path")["Items"]
        return sorted((i for i in items if needle in (i.get("Path") or "")), key=lambda i: i.get("IndexNumber") or 0)

    def cached():
        """Returns the episodes local has cached."""
        return sorted(re.search(r"S01E0\d", r["SourcePath"]).group(0) for r in all_rows(local) if needle in r["SourcePath"] and r.get("Cached"))

    def set_cap(streams):
        """Sets the connection's Link streams at once on source-b."""
        config = plugin_config(b)
        entry_of(config, creds, "local")["LinkMaxStreams"] = streams or 0
        save_plugin_config(b, config)

    def play_info(item):
        """Asks local for playback info of an item and returns the status, body, and first media source."""
        status, body = local.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={lu}", {}, raw=True)
        return status, body, (json.loads(body)["MediaSources"][0] if status == 200 else None)

    try:
        wait_scans_idle(local)
        wait_scans_idle(b)
        b.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len(episodes(b)) == 3, 150, "source-b lists the show's three episodes")
        configure_server(creds, b, "source-b", ["local"], {"local": "Pull"})
        set_linking(b, "local", True)
        configure_local(creds, local, ["source-b"], FullScanIntervalHours=0, LinkCacheSizeGb=0)
        set_storage(local, "source-b", "Shows", "Link")
        run_task(local, "ZooidUpdateTables")
        run_task(local, "ZooidDownloadContent")
        wait_until(lambda: len(episodes(local)) == 3, 150, "local lists the three episodes as links")
        first, second, third = episodes(local)

        # Link streams at once on the connection holds local to one stream.
        set_cap(1)
        status, _, source = play_info(first)
        expect(status == 200, f"the first stream is allowed under a limit of one ({status})")
        http(local, "GET", f"/Videos/{first['Id']}/stream?static=true&mediaSourceId={source['Id']}")
        status, body, _ = play_info(second)
        expect(status == 403, f"a second stream is refused by Link streams at once ({status}: {body[:160]!r})")
        set_cap(None)
        status, _, _ = play_info(second)
        expect(status == 200, f"with the limit cleared, the second stream is allowed ({status})")

        # Starting the first episode caches it, and the one after it.
        configure_local(creds, local, ["source-b"], FullScanIntervalHours=0, LinkCacheSizeGb=1, LinkCachePreCacheEpisodes=1, LinkCacheRetentionDays=0)
        set_storage(local, "source-b", "Shows", "Link")
        status, _, source = play_info(first)
        play = {"ItemId": first["Id"], "MediaSourceId": source["Id"], "PlaySessionId": uuid.uuid4().hex, "PositionTicks": 0, "CanSeek": True, "PlayMethod": "DirectPlay"}
        local.post("/Sessions/Playing", play, expect=204)
        wait_until(lambda: cached() == ["S01E01", "S01E02"], 120, "starting episode 1 caches it and episode 2 ahead")
        expect(cached() == ["S01E01", "S01E02"], f"episode 3, which is two ahead, is not cached ({cached()})")
        local.post("/Sessions/Playing/Stopped", dict(play, PositionTicks=10_000_000), expect=204)

        # Leaving the library out of the cache drops its files on the next content sync.
        config = plugin_config(local)
        mapping = next(m for e in config["Servers"] if e["Name"] == "source-b" for m in e["LibraryMappings"] if m["SourceLibraryName"] == "Shows")
        mapping["ExcludeFromLinkCache"] = True
        save_plugin_config(local, config)
        run_task(local, "ZooidDownloadContent")
        expect(cached() == [] and local.get("/Zooid/Cache/Links").get("Files") == 0, f"a library left out of the cache has its files dropped ({cached()})")

        # Picking the show to always keep turns its links into full copies on the next sync, cache or not.
        series = next(i for i in b.get("/Items?IncludeItemTypes=Series&Recursive=true&Fields=Path")["Items"] if needle in (i.get("Path") or ""))
        config = plugin_config(local)
        mapping = next(m for e in config["Servers"] if e["Name"] == "source-b" for m in e["LibraryMappings"] if m["SourceLibraryName"] == "Shows")
        mapping["PermanentItems"] = [{"ItemId": series["Id"], "Name": series["Name"], "Path": series["Path"], "Type": "Series"}]
        save_plugin_config(local, config)
        run_task(local, "ZooidUpdateTables")
        run_task(local, "ZooidDownloadContent")
        rows = [r for r in all_rows(local) if needle in r["SourcePath"]]
        expect(len(rows) == 3 and all(r["StorageMode"] == "Copy" and r["Status"] == "Synced" for r in rows),
               f"every episode of a show picked to always keep is a synced copy ({[(r['StorageMode'], r['Status']) for r in rows]})")
        files = sorted(os.listdir(os.path.join(local_show, "Season 01")))
        expect(sum(f.endswith(".mp4") for f in files) == 3 and not any(f.endswith(".strm") for f in files),
               f"the episodes are files in the library, with no links left ({files})")
        expect(all(r.get("Kept") == "Pick" for r in rows), f"each copy is recorded as kept by the pick ({[r.get('Kept') for r in rows]})")
        status, body = local.post("/Zooid/Sync/Content/Items/Unkeep", {"Ids": [rows[0]["Id"]]}, expect=200)
        expect(body["Queued"] == 0 and "Always keep pick" in (body["Skipped"][0]["Reason"] if body["Skipped"] else ""),
               "a copy the pick still covers is not turned back by hand, and says to remove the pick")

        # Removing the pick turns the copies back into links, and each copy moves into the cache.
        config = plugin_config(local)
        mapping = next(m for e in config["Servers"] if e["Name"] == "source-b" for m in e["LibraryMappings"] if m["SourceLibraryName"] == "Shows")
        mapping["PermanentItems"] = []
        mapping["ExcludeFromLinkCache"] = False
        config["LinkCacheSizing"] = "Fixed"
        config["LinkCacheSizeGb"] = 1
        save_plugin_config(local, config)
        run_task(local, "ZooidUpdateTables")
        rows = [r for r in all_rows(local) if needle in r["SourcePath"]]
        expect(all(r["StorageMode"] == "Unkeeping" and r["Status"] == "Queued" for r in rows),
               f"removing the pick queues its copies to go back to links ({[(r['StorageMode'], r['Status']) for r in rows]})")
        run_task(local, "ZooidDownloadContent")
        rows = [r for r in all_rows(local) if needle in r["SourcePath"]]
        expect(len(rows) == 3 and all(r["StorageMode"] == "Link" and r["Status"] == "Synced" and r.get("Kept") is None for r in rows),
               f"each episode is a link again ({[(r['StorageMode'], r['Status'], r.get('Kept')) for r in rows]})")
        files = sorted(os.listdir(os.path.join(local_show, "Season 01")))
        expect(sum(f.endswith(".strm") for f in files) == 3 and not any(f.endswith(".mp4") for f in files),
               f"the library holds links and no copies ({files})")
        expect(cached() == ["S01E01", "S01E02", "S01E03"], f"each copy moved into the link cache ({cached()})")

        # A copy kept by hand stays when no pick covers it, and is turned back by hand from the Storage tab.
        status, body = local.post("/Zooid/Sync/Content/Items/Promote", {"SourceItemIds": [rows[0]["SourceItemId"]]}, expect=200)
        run_task(local, "ZooidDownloadContent")
        run_task(local, "ZooidUpdateTables")
        kept = next(r for r in all_rows(local) if r["Id"] == rows[0]["Id"])
        expect(kept["StorageMode"] == "Copy" and kept["Status"] == "Synced" and kept.get("Kept") == "Hand",
               f"Keep Local Copy makes a copy kept by hand, which a refresh leaves alone ({kept['StorageMode']}, {kept['Status']}, {kept.get('Kept')})")
        status, body = local.post("/Zooid/Sync/Content/Items/Unkeep", {"Ids": [kept["Id"]]}, expect=200)
        expect(body["Queued"] == 1, f"turning it back by hand queues it ({body})")
        run_task(local, "ZooidDownloadContent")
        back = next(r for r in all_rows(local) if r["Id"] == kept["Id"])
        expect(back["StorageMode"] == "Link" and back["Status"] == "Synced" and back.get("Cached"), f"it is a cached link again ({back['StorageMode']}, {back['Status']}, {back.get('Cached')})")
    finally:
        set_cap(None)
        configure_server(creds, b, "source-b", [])
        shutil.rmtree(os.path.join(STATE, "media", "source-b", "Shows", show), ignore_errors=True)
        shutil.rmtree(local_show, ignore_errors=True)
        b.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len(episodes(b)) == 0, 150, "source-b no longer lists the show")
        local.post("/Library/Refresh", None, expect=204)
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24, MissingContentAction="Keep", LinkCacheSizeGb=0)
        run_task(local, "ZooidUpdateTables")


def scenario_link_speed(creds, apis):
    """A speed set on the connection slows its link streams and leaves the bytes unchanged."""
    local, a = apis["local"], apis["source-a"]
    lu, au, lv = creds["servers"]["local"]["userId"], creds["servers"]["source-a"]["userId"], creds["servers"]["local"]["viewerId"]
    needle = f"Speed {uuid.uuid4().hex[:6]}"
    title = f"{needle} (2024)"
    source_folder = os.path.join(STATE, "media", "source-a", "Movies", title)
    folder = os.path.join(STATE, "media", "local", "Movies", title)
    os.makedirs(source_folder, exist_ok=True)
    # Noise keeps the encoder from shrinking the test pattern to nothing, so the file is a few megabytes.
    ffmpeg(source_folder, "-f", "lavfi", "-i", "testsrc=duration=20:size=640x480:rate=10", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
           "-t", "20", "-vf", "noise=alls=60:allf=t", "-c:v", "libx264", "-b:v", "1500k", "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{title}.mp4")

    def set_speed(server=0):
        """Sets the speed on the connection."""
        config = plugin_config(a)
        entry_of(config, creds, "local")["LinkStreamSpeedMbps"] = server
        save_plugin_config(a, config)

    def timed(api, path):
        """Times a GET and returns the status, the body, and the seconds taken."""
        started = time.monotonic()
        status, _, body = http(api, "GET", path, timeout=180)
        return status, body, time.monotonic() - started

    try:
        wait_scans_idle(local)
        wait_scans_idle(a)
        rescan_until(a, "Movie", needle, True, "source-a lists the film")
        configure_server(creds, a, "source-a", ["local"], {"local": "Pull"})
        set_linking(a, "local", True)
        configure_local(creds, local, ["source-a"], FullScanIntervalHours=0, LinkCacheSizeGb=0)
        set_storage(local, "source-a", "Movies", "Link")
        run_task(local, "ZooidUpdateTables")
        run_task(local, "ZooidDownloadContent")
        wait_until(lambda: find_item(local, "Movie", needle) is not None, 150, "local lists the film")
        item = find_item(local, "Movie", needle)

        # One megabit is 125 KB a second after the opening burst.
        with open(os.path.join(source_folder, f"{title}.mp4"), "rb") as f:
            data = f.read()
        owed = max(0, (len(data) - 375_000) / 125_000)
        _, body = local.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={lu}", {}, raw=True)
        path = f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={json.loads(body)['MediaSources'][0]['Id']}"
        status, body, fast = timed(local, path)
        expect(status == 200 and body == data, f"with no speed set the film streams whole ({status}, {fast:.1f}s)")
        expect(owed > 8, f"the film is big enough for a speed limit to show ({len(data)} bytes, {owed:.0f}s at 1 Mbps)")
        set_speed(server=1)
        status, body, slow = timed(local, path)
        expect(status == 200 and body == data and slow > owed * 0.7, f"a speed on the connection slows the stream and keeps its bytes ({slow:.1f}s, at least {owed * 0.7:.0f}s expected)")
        set_speed(server=0)
        status, body, fast = timed(local, path)
        expect(status == 200 and body == data and fast < owed * 0.5, f"with the speed cleared the stream is fast again ({fast:.1f}s)")
    finally:
        set_speed(0)
        configure_server(creds, a, "source-a", [])
        shutil.rmtree(source_folder, ignore_errors=True)
        shutil.rmtree(folder, ignore_errors=True)
        rescan_until(a, "Movie", needle, False, "source-a no longer lists the film")
        local.post("/Library/Refresh", None, expect=204)
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24, MissingContentAction="Keep")
        run_task(local, "ZooidUpdateTables")


def scenario_link_versions(creds, apis):
    """A film in two versions has a link for each, and while the user the connection plays as is held to a bitrate between them, local is offered, and plays, only the smaller."""
    local, a = apis["local"], apis["source-a"]
    lu, au, av, lv = creds["servers"]["local"]["userId"], creds["servers"]["source-a"]["userId"], creds["servers"]["source-a"]["viewerId"], creds["servers"]["local"]["viewerId"]
    needle = f"Versions {uuid.uuid4().hex[:6]}"
    title = f"{needle} (2024)"
    source_folder = os.path.join(STATE, "media", "source-a", "Movies", title)
    folder = os.path.join(STATE, "media", "local", "Movies", title)
    os.makedirs(source_folder, exist_ok=True)
    # Noise keeps the encoder from shrinking the test pattern to nothing, so the two files differ in bitrate.
    for label, size, rate in (("1080p", "640x480", "1500k"), ("480p", "160x120", "100k")):
        ffmpeg(source_folder, "-f", "lavfi", "-i", f"testsrc=duration=10:size={size}:rate=10", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
               "-t", "10", "-vf", "noise=alls=60:allf=t", "-c:v", "libx264", "-b:v", rate, "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{title} - {label}.mp4")
    policy = a.get(f"/Users/{av}")["Policy"]

    def honor(on):
        """Turns the link's bitrate limit on or off."""
        config = plugin_config(a)
        next(e for e in config["Servers"] if e["Name"] == "local")["LinkHonorBitrateLimit"] = on
        save_plugin_config(a, config)

    def listed(api):
        """Returns the movies a server lists for the film."""
        return [i for i in api.get("/Items?IncludeItemTypes=Movie&Recursive=true&Fields=Path")["Items"] if needle in (i.get("Path") or "")]

    try:
        wait_scans_idle(local)
        wait_scans_idle(a)
        rescan_until(a, "Movie", needle, True, "source-a lists the film with two versions")
        configure_server(creds, a, "source-a", ["local"], {"local": "Pull"})
        set_linking(a, "local", True)
        configure_local(creds, local, ["source-a"], FullScanIntervalHours=0, LinkCacheSizeGb=0)
        set_storage(local, "source-a", "Movies", "Link")
        run_task(local, "ZooidUpdateTables")
        run_task(local, "ZooidDownloadContent")
        links = sorted(f for f in os.listdir(folder) if f.endswith(".strm")) if os.path.isdir(folder) else []
        expect(links == [f"{title} - 1080p.strm", f"{title} - 480p.strm"], f"each version is a link of its own ({links})")
        wait_until(lambda: len(listed(local)) == 1, 150, "local lists the two links as one film")
        item = listed(local)[0]
        wait_until(lambda: len(local.get(f"/Items/{item['Id']}?userId={lu}").get("MediaSources") or []) == 2, 60, "the film on local has both versions")

        viewer = Api("local-viewer", SERVERS["local"]["port"], "viewer-device")
        _, auth = viewer.post("/Users/AuthenticateByName", {"Username": "viewer", "Pw": ""}, expect=200)
        viewer.token = auth["AccessToken"]
        status, body = local.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={lu}", {}, raw=True)
        sources = json.loads(body)["MediaSources"] if status == 200 else []
        expect(len(sources) == 2, f"a user the source allows both is offered both versions ({status}, {len(sources)})")
        for source in sources:
            label = "1080p" if "1080p" in (source.get("Name") or "") else "480p"
            status, _, got = http(local, "GET", f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={source['Id']}")
            with open(os.path.join(source_folder, f"{title} - {label}.mp4"), "rb") as f:
                expect(status == 200 and got == f.read(), f"the {label} version plays as its own file, byte for byte ({status})")

        # The source holds the viewer to a bitrate between the two versions.
        source_item = find_item(a, "Movie", needle)
        rates = sorted(m.get("Bitrate") or 0 for m in a.get(f"/Items/{source_item['Id']}?userId={au}").get("MediaSources") or [])
        expect(len(rates) == 2 and rates[0] > 0 and rates[1] > rates[0] * 2, f"source-a knows the two versions' bitrates ({rates})")
        set_plays_as(a, "local", av)
        a.post(f"/Users/{av}/Policy", dict(policy, RemoteClientBitrateLimit=(rates[0] + rates[-1]) // 2), expect=204)
        honor(True)
        status, body = viewer.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={lv}", {}, raw=True)
        offered = json.loads(body)["MediaSources"] if status == 200 else []
        names = [m.get("Name") for m in offered]
        expect(status == 200 and len(offered) == 1 and "480p" in (names[0] or ""), f"a viewer is offered only the small version while the user played as is over the limit for the large one ({status}, {names})")
        if offered:
            status, _, small = http(viewer, "GET", f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={offered[0]['Id']}")
            with open(os.path.join(source_folder, f"{title} - 480p.mp4"), "rb") as f:
                expect(status == 200 and small == f.read(), f"and that version plays for them ({status})")
            big = next(m for m in sources if m["Id"] != offered[0]["Id"])
            status, _, _ = http(viewer, "GET", f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={big['Id']}")
            expect(status == 403, f"while the large version, asked for by name, is refused them ({status})")
    finally:
        a.post(f"/Users/{av}/Policy", policy, expect=204)
        honor(False)
        configure_server(creds, a, "source-a", [])
        shutil.rmtree(source_folder, ignore_errors=True)
        shutil.rmtree(folder, ignore_errors=True)
        # Jellyfin drops the first version on one scan and the other on the next.
        a.post("/Library/Refresh", None, expect=204)
        wait_scans_idle(a)
        a.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: not listed(a), 150, "source-a no longer lists the film")
        local.post("/Library/Refresh", None, expect=204)
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24, MissingContentAction="Keep")
        run_task(local, "ZooidUpdateTables")


def scenario_link_hints(creds, apis):
    """A film that appears on a source reaches a Link mapping on a hint alone, as a link for every version and with the disk under its reserve, and a source that does not offer links leaves it for later with that reason."""
    local, a = apis["local"], apis["source-a"]
    tag = uuid.uuid4().hex[:6]
    refused, wanted = f"Hint Refused {tag}", f"Hint Linked {tag}"
    refused_title, wanted_title = f"{refused} (2024)", f"{wanted} (2024)"
    made = [os.path.join(STATE, "media", "source-a", "Movies", t) for t in (refused_title, wanted_title)]
    local_folders = [os.path.join(STATE, "media", "local", "Movies", t) for t in (refused_title, wanted_title)]

    def queues_empty():
        """Returns whether local and source-a have no hint waiting, sent, or pending."""
        return all(not hints(api)["Outbound"] and not hints(api)["Inbound"] and hints(api)["Pending"] == 0 for api in (local, a))

    def local_log(since):
        """Returns what local logged since a time."""
        result = run(["docker", "logs", "--since", since, "zooid-it-local"], capture=True, check=False)
        return result.stdout + result.stderr

    def listed(api, needle):
        """Returns the movies a server lists for a needle."""
        return [i for i in api.get("/Items?IncludeItemTypes=Movie&Recursive=true&Fields=Path")["Items"] if needle in (i.get("Path") or "")]

    try:
        wait_scans_idle(local)
        wait_scans_idle(a)
        configure_server(creds, a, "source-a", ["local"], {"local": "Sync"})
        configure_server(creds, local, "local", ["source-a"], {"source-a": "Sync"},
                         EnableContentSync=True, DownloadNewContentMode="Enabled", ReplaceExistingContentMode="Enabled",
                         LinkCacheSizeGb=0,
                         # A reserve no disk meets: links need no space, so a hint still writes them.
                         MinimumFreeDiskSpaceGb=100000)
        set_storage(local, "source-a", "Movies", "Link")
        wait_until(queues_empty, 60, "the pool is quiet before the test")

        # Linking is off on source-a. The hint is dropped with that reason, and nothing is written.
        since = f"{int(time.time()) - 2}"
        make_film("source-a", refused_title)
        rescan_until(a, "Movie", refused, True, "source-a lists the film it does not offer as a link")
        wait_until(lambda: "does not offer links to this server" in local_log(since), 90,
                   "a hint for a Link mapping from a source that does not offer links is dropped with that reason")
        wait_until(queues_empty, 60, "every queue drained after the refused hint")
        expect(not os.path.exists(local_folders[0]), "nothing is linked or downloaded for the refused film")
        expect(f"{refused_title}.mp4" not in content_rows(local), "and no row is made for it")

        # Linking is allowed. A film in two versions arrives as a link for each, with no task run.
        set_linking(a, "local", True)
        since = f"{int(time.time()) - 2}"
        os.makedirs(made[1], exist_ok=True)
        for label, size in (("1080p", "128x96"), ("480p", "64x48")):
            ffmpeg(made[1], "-f", "lavfi", "-i", f"testsrc=duration=2:size={size}:rate=10", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
                   "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{wanted_title} - {label}.mp4")
        a.post("/Library/Refresh", None, expect=204)
        expected = [f"{wanted_title} - 1080p.strm", f"{wanted_title} - 480p.strm"]

        def links():
            """Returns the link files in the second local folder."""
            return sorted(f for f in os.listdir(local_folders[1]) if f.endswith(".strm")) if os.path.isdir(local_folders[1]) else []

        wait_until(lambda: links() == expected, 150, "both versions of a film added on source-a are linked by local on a hint alone")
        expect(not any(f.endswith(".mp4") for f in os.listdir(local_folders[1])) if os.path.isdir(local_folders[1]) else False,
               "nothing is downloaded for the linked film")
        rows = {k: v for k, v in content_rows(local).items() if wanted in k}
        expect(len(rows) == 2 and all(r["StorageMode"] == "Link" and r["Status"] == "Synced" for r in rows.values()),
               f"each version has a synced link row ({[(r['StorageMode'], r['Status']) for r in rows.values()]})")
        expect("Linked " in local_log(since) and "on a hint from 'source-a'" in local_log(since), "the log says the hint linked the film rather than downloaded it")
        wait_until(queues_empty, 60, "every queue drained after the links")
    finally:
        configure_server(creds, a, "source-a", [])
        for folder in made + local_folders:
            shutil.rmtree(folder, ignore_errors=True)
        # Jellyfin drops the first version on one scan and the other on the next.
        a.post("/Library/Refresh", None, expect=204)
        wait_scans_idle(a)
        a.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: not listed(a, tag), 150, "source-a no longer lists the hinted films")
        local.post("/Library/Refresh", None, expect=204)
        configure_local(creds, local, ["source-a", "source-b"])
        run_task(local, "ZooidUpdateTables")


def scenario_file_changes(creds, apis, storage):
    """A rename, a new container, a new file time, a rewrite in place, and a removal on source-a reach local's copy or link on hints alone, reported the way a media manager reports them."""
    local, a = apis["local"], apis["source-a"]
    tag = uuid.uuid4().hex[:6]
    titles = {k: f"Change {k} {tag} (2024)" for k in ("R", "X", "T", "W", "D")}
    titles["X"] = f"Change X {tag} (2024) [imdbid-tt9{int(tag, 16) % 1000000:06d}]"
    src = {k: os.path.join(STATE, "media", "source-a", "Movies", t) for k, t in titles.items()}
    dst = {k: os.path.join(STATE, "media", "local", "Movies", t) for k, t in titles.items()}
    link = storage == "Link"
    kind = "links" if link else "copies"

    def queues_empty():
        """Returns whether local and source-a have no hint waiting, sent, or pending."""
        return all(not hints(api)["Outbound"] and not hints(api)["Inbound"] and hints(api)["Pending"] == 0 for api in (local, a))

    def settled():
        """Returns whether nothing is in flight but removals source-a holds back on purpose."""
        return all(not hints(api)["Outbound"] and not hints(api)["Inbound"]
                   and all(g.get("ItemType") == "Removed" for g in hints(api).get("Gathering") or []) for api in (local, a))

    def local_log(since):
        """Returns what local logged since a time."""
        result = run(["docker", "logs", "--since", since, "zooid-it-local"], capture=True, check=False)
        return result.stdout + result.stderr

    def held(key, name):
        """Returns the local file for a title and file name, a .strm for a link."""
        stem, _ = os.path.splitext(name)
        return os.path.join(dst[key], stem + ".strm" if link else name)

    def source_id(key):
        """Returns source-a's id for a title, or None."""
        item = find_item(a, "Movie", titles[key])
        return item["Id"] if item else None

    def report(*updates):
        """Tells source-a about changed paths, as a media manager does."""
        a.post("/Library/Media/Updated", {"Updates": [{"Path": "/media/Movies/" + path, "UpdateType": kind} for path, kind in updates]}, expect=204)

    def mtime(path):
        """Returns a file's modified time, or 0 when it is missing."""
        return os.path.getmtime(path) if os.path.exists(path) else 0

    try:
        wait_scans_idle(local)
        wait_scans_idle(a)
        configure_server(creds, a, "source-a", ["local"], {"local": "Sync"})
        configure_server(creds, local, "local", ["source-a"], {"source-a": "Sync"},
                         EnableContentSync=True, DownloadNewContentMode="Enabled", ReplaceExistingContentMode="Enabled",
                         MissingContentAction="Delete", RemoveEmptyFoldersOnDelete=True, LinkCacheSizeGb=0, MinimumFreeDiskSpaceGb=0)
        set_storage(local, "source-a", "Movies", storage)
        if link:
            set_linking(a, "local", True)
        wait_until(queues_empty, 60, "the pool is quiet before the test")

        for key, title in titles.items():
            make_film("source-a", title)
        a.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: all(os.path.exists(held(k, t + ".mp4")) for k, t in titles.items()), 240,
                   f"five films added on source-a arrive on local as {kind} on hints alone")
        wait_until(settled, 90, "every queue drained after the films arrived, but for held removals")
        old_ids = {k: source_id(k) for k in titles}
        before = {k: (mtime(held(k, titles[k] + ".mp4")), mtime(os.path.splitext(held(k, titles[k] + ".mp4"))[0] + ".nfo")) for k in titles}
        time.sleep(2)

        # Each change is made on disk and reported the way a media manager reports it.
        since = f"{int(time.time()) - 2}"
        r_old, r_new = titles["R"] + ".mp4", titles["R"] + " Remastered.mp4"
        os.rename(os.path.join(src["R"], r_old), os.path.join(src["R"], r_new))
        x_old, x_new = titles["X"] + ".mp4", titles["X"] + ".mkv"
        ffmpeg(src["X"], "-i", f"/out/{x_old}", "-c", "copy", f"/out/{x_new}")
        os.remove(os.path.join(src["X"], x_old))
        t_file = os.path.join(src["T"], titles["T"] + ".mp4")
        os.utime(t_file, None)
        w_file = titles["W"] + ".mp4"
        w_size = os.path.getsize(os.path.join(src["W"], w_file))
        ffmpeg(src["W"], "-f", "lavfi", "-i", "testsrc=duration=4:size=96x96:rate=10", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
               "-t", "4", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{w_file}")
        os.remove(os.path.join(src["D"], titles["D"] + ".mp4"))
        report((f"{titles['R']}/{r_old}", "Deleted"), (f"{titles['R']}/{r_new}", "Created"),
               (f"{titles['X']}/{x_old}", "Deleted"), (f"{titles['X']}/{x_new}", "Created"),
               (f"{titles['T']}/{titles['T']}.mp4", "Modified"), (f"{titles['W']}/{w_file}", "Modified"),
               (f"{titles['D']}/{titles['D']}.mp4", "Deleted"))

        # A rename: the row follows the file, which moves here without a download.
        wait_until(lambda: os.path.exists(held("R", r_new)) and not os.path.exists(held("R", r_old)), 300,
                   f"a renamed file's {storage.lower()} moves to the new name and the old one is gone")
        expect(f"became {r_new} on 'source-a', so the row here follows it" in local_log(since), "the renamed file is paired with its old row")
        if link:
            expect(source_id("R") in open(held("R", r_new), encoding="utf-8").read(), "the renamed link streams from the new item")
            expect(not os.path.exists(os.path.splitext(held("R", r_old))[0] + ".nfo"), "the old link's .nfo is gone")
        else:
            expect(f"Downloaded {r_new}" not in local_log(since), "the renamed copy is moved, not downloaded")

        # A new container: the old file is replaced under Changed files, and nothing is left beside it.
        x_target = os.path.join(src["X"], x_new)
        if link:
            wait_until(lambda: source_id("X") and source_id("X") in open(held("X", x_new), encoding="utf-8").read(), 300,
                       "a link whose file changed container streams from the new item")
        else:
            wait_until(lambda: os.path.exists(held("X", x_new)) and os.path.getsize(held("X", x_new)) == os.path.getsize(x_target)
                       and not os.path.exists(held("X", x_old)), 300, "a copy whose file changed container is replaced and the old file is gone")
        expect(f"became {x_new} on 'source-a', so the row here follows it" in local_log(since), "the new container is paired with its old row by its identity")

        # A rewrite in place: a copy is replaced, and a link is written again.
        if link:
            # The link is written again, and its .nfo only when the source's details changed.
            wait_until(lambda: f"{titles['W']}.strm on a hint from 'source-a'" in local_log(since), 300, "a link whose file was rewritten is written again")
            wait_until(lambda: f"{titles['T']}.strm on a hint from 'source-a'" in local_log(since), 300, "a link whose file only has a new time is written again")
            expect(mtime(os.path.splitext(held("T", titles["T"] + ".mp4"))[0] + ".nfo") == before["T"][1], "an unchanged .nfo is left as it is")
        else:
            wait_until(lambda: os.path.getsize(held("W", w_file)) == os.path.getsize(os.path.join(src["W"], w_file)) != w_size, 300,
                       "a copy whose file was rewritten in place is replaced")
            wait_until(settled, 120, "every queue drained after the changes but the held removals")
            expect(mtime(held("T", titles["T"] + ".mp4")) == before["T"][0], "a copy whose file only has a new time is left alone")
        expect(all(f"/media/Movies/{titles[k]}" in local_log(since) for k in ("R", "X", "W")), "each changed title's own folder is refreshed")

        # A removal waits out the hold on the sender, then goes here.
        wait_until(lambda: not os.path.exists(dst["D"]), HINT_REMOVAL_HOLD + 300,
                   f"a file deleted on source-a takes its {storage.lower()} and its folder once its removal is announced")
        wait_until(lambda: all(old_ids[k] not in json.dumps(hints(a)) for k in ("R", "X")), 120, "the held removals of the renamed files settled")
        # Local announces the removal of its own copy in turn, so that removal is still held here.
        wait_until(settled, 120, "every queue drained after the removals but the ones held back")
        expect(all(os.path.isdir(dst[k]) for k in ("R", "X", "T", "W")), "the other titles keep their folders")
    finally:
        configure_server(creds, a, "source-a", [])
        for folder in list(src.values()) + list(dst.values()):
            shutil.rmtree(folder, ignore_errors=True)
        a.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: not find_item(a, "Movie", f"Change R {tag}"), 150, "source-a no longer lists the changed films")
        local.post("/Library/Refresh", None, expect=204)
        configure_local(creds, local, ["source-a", "source-b"], MissingContentAction="Keep")
        run_task(local, "ZooidUpdateTables")


# How long a removal waits on the sender before it is announced, as HintProtocol.RemovalHold.
HINT_REMOVAL_HOLD = 600


def scenario_link_hints_pool(creds, apis):
    """With two sources sending to a Link mapping on local, a new episode arrives as a link on a hint alone, and a film both sources add is linked once, from the source local lists first, with the other's hint dropped for priority."""
    local, a, b = apis["local"], apis["source-a"], apis["source-b"]
    tag = uuid.uuid4().hex[:6]
    show = f"Hinted Show {tag} (2024)"
    film = f"Hinted Both {tag} (2024)"
    b_season = os.path.join(STATE, "media", "source-b", "Shows", show, "Season 01")
    local_show = os.path.join(STATE, "media", "local", "Shows", show)
    a_film, b_film = (os.path.join(STATE, "media", n, "Movies", film) for n in ("source-a", "source-b"))
    local_film = os.path.join(STATE, "media", "local", "Movies", film)
    names = ("local", "source-a", "source-b")

    def queues_empty():
        """Returns whether no server has a hint waiting, sent, or pending."""
        return all(not hints(apis[n])["Outbound"] and not hints(apis[n])["Inbound"] and hints(apis[n])["Pending"] == 0 for n in names)

    def local_log(since):
        """Returns what local logged since a time."""
        result = run(["docker", "logs", "--since", since, "zooid-it-local"], capture=True, check=False)
        return result.stdout + result.stderr

    def strms(folder):
        """Returns the link files in a folder."""
        return sorted(os.path.relpath(os.path.join(d, f), folder) for d, _, fs in os.walk(folder) for f in fs if f.endswith(".strm")) if os.path.isdir(folder) else []

    def videos(folder):
        """Returns the video files in a folder."""
        return [f for _, _, fs in os.walk(folder) for f in fs if f.endswith(".mp4")] if os.path.isdir(folder) else []

    try:
        for api in (local, a, b):
            wait_scans_idle(api)
        for n, api in (("source-a", a), ("source-b", b)):
            configure_server(creds, api, n, ["local"], {"local": "Sync"})
            set_linking(api, "local", True)
        configure_server(creds, local, "local", ["source-a", "source-b"], {"source-a": "Sync", "source-b": "Sync"},
                         EnableContentSync=True, DownloadNewContentMode="Enabled", ReplaceExistingContentMode="Enabled",
                         MinimumFreeDiskSpaceGb=0, LinkCacheSizeGb=0)
        for server, library in (("source-a", "Movies"), ("source-b", "Movies"), ("source-b", "Shows")):
            set_storage(local, server, library, "Link")
        keys = {e["Name"]: e["Key"] for e in plugin_config(local)["Servers"]}
        wait_until(queues_empty, 60, "the pool is quiet before the test")

        # Two new episodes of a new show land on source-b. Each is its own item and its own hint.
        os.makedirs(b_season, exist_ok=True)
        for number in (1, 2):
            ffmpeg(b_season, "-f", "lavfi", "-i", "testsrc=duration=2:size=64x48:rate=10", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
                   "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{show} - S01E0{number} - Part {number}.mp4")
        b.post("/Library/Refresh", None, expect=204)
        expected = [os.path.join("Season 01", f"{show} - S01E0{n} - Part {n}.strm") for n in (1, 2)]
        wait_until(lambda: strms(local_show) == expected, 150, "both new episodes on source-b are linked by local on hints alone")
        expect(not videos(local_show), "nothing is downloaded for the linked episodes")
        rows = [r for r in all_rows(local) if show in r["SourcePath"]]
        expect(len(rows) == 2 and all(r["StorageMode"] == "Link" and r["Status"] == "Synced" and r.get("ServerKey") == keys["source-b"] for r in rows),
               f"each episode is a synced link to source-b ({[(r['StorageMode'], r['Status']) for r in rows]})")
        wait_until(queues_empty, 60, "every queue drained after the episodes")

        # The same film lands on source-a, which local lists first, and then on source-b.
        since = f"{int(time.time()) - 2}"
        make_film("source-a", film)
        a.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: strms(local_film) == [f"{film}.strm"], 150, "a film added on source-a is linked by local on a hint")
        make_film("source-b", film, seconds=3)
        b.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: "has priority for this file" in local_log(since), 120, "source-b's hint for the same film is dropped, since source-a comes first")
        wait_until(queues_empty, 60, "every queue drained after both hints")
        row = content_rows(local).get(f"{film}.mp4") or {}
        expect(row.get("StorageMode") == "Link" and row.get("ServerKey") == keys["source-a"], f"the film stays one link, to source-a ({row.get('StorageMode')}, {row.get('ServerKey') == keys['source-a']})")
        expect(strms(local_film) == [f"{film}.strm"] and not videos(local_film), "with one .strm and no copy")
    finally:
        for n, api in (("source-a", a), ("source-b", b)):
            configure_server(creds, api, n, [])
        for folder in (os.path.join(STATE, "media", "source-b", "Shows", show), local_show, a_film, b_film, local_film):
            shutil.rmtree(folder, ignore_errors=True)
        for api in (a, b):
            api.post("/Library/Refresh", None, expect=204)
            wait_scans_idle(api)
            api.post("/Library/Refresh", None, expect=204)
        local.post("/Library/Refresh", None, expect=204)
        configure_local(creds, local, ["source-a", "source-b"])
        run_task(local, "ZooidUpdateTables")


def scenario_link_not_reshared(creds, apis):
    """A link is not the linking server's file to share."""
    local, a, b = apis["local"], apis["source-a"], apis["source-b"]
    needle = f"Not Reshared {uuid.uuid4().hex[:6]}"
    title = f"{needle} (2024)"
    local_folder = os.path.join(STATE, "media", "local", "Movies", title)
    b_folder = os.path.join(STATE, "media", "source-b", "Movies", title)
    source_folder = None

    def b_rows():
        """Returns the files source-b's rows hold for the film."""
        return [k for k in content_rows(b) if needle in k]

    def content_hints_to_b():
        """Returns the content hints local holds for source-b about the film."""
        return [r for r in hints(local)["Outbound"]
                if needle in (r.get("ItemPath") or "") and str(r.get("Kind")) in ("Content", "3") and r.get("PeerName") == "source-b"]

    try:
        wait_scans_idle(local)
        wait_scans_idle(a)
        wait_scans_idle(b)
        configure_server(creds, a, "source-a", ["local"], {"local": "Pull"})
        set_linking(a, "local", True)
        # Local sends changes to source-b, so a link that went out as a file would show as a content hint.
        configure_server(creds, local, "local", ["source-a", "source-b"], {"source-a": "Pull", "source-b": "Sync"},
                         EnableContentSync=True, DownloadNewContentMode="Enabled", ReplaceExistingContentMode="Enabled",
                         MinimumFreeDiskSpaceGb=0, LinkCacheSizeGb=0)
        set_storage(local, "source-a", "Movies", "Link")
        set_linking(local, "source-b", True)
        configure_server(creds, b, "source-b", ["local"], {"local": "Sync"},
                         EnableContentSync=True, DownloadNewContentMode="Enabled", ReplaceExistingContentMode="Enabled",
                         MinimumFreeDiskSpaceGb=0, LinkCacheSizeGb=0)

        source_folder = make_film("source-a", title)
        rescan_until(a, "Movie", needle, True, "source-a lists the film local links")
        run_task(local, "ZooidUpdateTables")
        run_task(local, "ZooidDownloadContent")
        expect(os.path.exists(os.path.join(local_folder, f"{title}.strm")), "local holds the film as a link to source-a")
        wait_until(lambda: find_item(local, "Movie", needle) is not None, 150, "local's library lists the link")

        # The link reached local's library, which sends a new file to its peers. A link is not sent.
        time.sleep(15)
        expect(not content_hints_to_b(), "local sends source-b no content hint for its link")
        expect(not os.path.exists(b_folder), "nothing of the link reaches source-b on a hint")

        # A Copy mapping on source-b passes the link over, so nothing is copied.
        run_task(b, "ZooidUpdateTables")
        run_task(b, "ZooidDownloadContent")
        expect(not b_rows(), f"a Copy mapping on source-b makes no row for local's link ({b_rows()})")
        expect(not os.path.exists(b_folder), "and copies nothing")

        # A Link mapping on source-b, with local allowing it to link, passes it over too, so source-b
        # never links to a file local does not hold.
        set_storage(b, "local", "Movies", "Link")
        run_task(b, "ZooidUpdateTables")
        run_task(b, "ZooidDownloadContent")
        expect(not b_rows(), f"a Link mapping on source-b makes no row for local's link ({b_rows()})")
        expect(not os.path.exists(b_folder), "and writes no .strm for it")
    finally:
        configure_server(creds, b, "source-b", [])
        configure_server(creds, a, "source-a", [])
        for folder in (source_folder, local_folder, b_folder):
            if folder:
                shutil.rmtree(folder, ignore_errors=True)
        rescan_until(a, "Movie", needle, False, "source-a no longer lists the film")
        b.post("/Library/Refresh", None, expect=204)
        local.post("/Library/Refresh", None, expect=204)
        configure_local(creds, local, ["source-a", "source-b"])
        run_task(local, "ZooidUpdateTables")


def scenario_link_hls(creds, apis):
    """Transcoding a link: Jellyfin's ffmpeg reads the link under the user's grant and makes HLS segments."""
    film = LinkedFilm(creds, apis, seconds=12, size="320x240").setup()
    try:
        film.play_info()
        query = (f"MediaSourceId={film.source['Id']}&VideoCodec=h264&AudioCodec=aac&VideoBitrate=150000&AudioBitrate=64000"
                 f"&MaxWidth=160&SegmentContainer=ts&PlaySessionId=it-hls-{uuid.uuid4().hex[:6]}&TranscodingMaxAudioChannels=2")
        status, _, master = http(film.local, "GET", f"/Videos/{film.item['Id']}/master.m3u8?{query}")
        expect(status == 200 and b"#EXTM3U" in master, f"the HLS master playlist for a link is served ({status})")
        variant = next((l for l in master.decode().splitlines() if l and not l.startswith("#")), None)
        status, _, playlist = http(film.local, "GET", f"/Videos/{film.item['Id']}/{variant}") if variant else (0, {}, b"")
        segment = next((l for l in playlist.decode(errors="ignore").splitlines() if l and not l.startswith("#")), None)
        expect(status == 200 and segment is not None, f"the variant playlist lists segments ({status})")
        status, _, ts = http(film.local, "GET", f"/Videos/{film.item['Id']}/{segment}", timeout=120) if segment else (0, {}, b"")
        expect(status == 200 and len(ts) > 188 and ts[0] == 0x47, f"the first segment is MPEG-TS transcoded from the link ({status}, {len(ts)} bytes)")
        film.local.call("DELETE", f"/Videos/ActiveEncodings?deviceId=it-local&playSessionId=it-hls", raw=True)
    finally:
        film.teardown()


def scenario_link_old_address(creds, apis):
    """A link holding an address this server no longer answers at is given the current one by a content scan, in the file and in Jellyfin, and plays."""
    film = LinkedFilm(creds, apis).setup()
    try:
        with open(film.link, encoding="utf-8") as f:
            good = f.read()
        expect("/Zooid/Videos/" in good, "the link is written with the /Zooid/Videos address")
        old = good.split("?k=")[0] + "?k=stale\n"
        with open(film.link, "w", encoding="utf-8") as f:
            f.write(old)
        film.local.post(f"/Items/{film.item['Id']}/Refresh?metadataRefreshMode=FullRefresh", None, expect=204)
        wait_scans_idle(film.local)
        got = in_local(old.strip())
        expect(got == "403", f"the old address is refused ({got})")
        run_task(film.local, "ZooidUpdateTables")
        with open(film.link, encoding="utf-8") as f:
            expect(f.read() == good, "the content scan alone writes the current address")
        film.play_info()
        base = f"/Videos/{film.item['Id']}/stream"
        status, body = film.local.call("GET", f"{base}?static=true&mediaSourceId={film.source['Id']}", raw=True)
        expect(status == 200 and body == film.original(), f"it plays byte for byte ({status})")
        # A transcode reads the address Jellyfin keeps, so it fails when only the file was updated.
        status, body = film.local.call("GET", f"{base}.ts?videoCodec=h264&audioCodec=aac&videoBitRate=200000&mediaSourceId={film.source['Id']}", raw=True)
        expect(status == 200 and len(body) > 1000, f"it transcodes without a library scan ({status}, {len(body)} bytes)")
    finally:
        film.teardown()


def scenario_link_hostile(creds, apis):
    """Requests built to misuse links or their routes are refused, and none of them errors."""
    film = LinkedFilm(creds, apis).setup()
    try:
        film.play_info()
        with open(film.link, encoding="utf-8") as f:
            url = f.read().strip()
        link_id = url.split("/Zooid/Videos/")[1].split("?")[0]
        secret = url.split("?k=")[1]
        prefix = url.split("/Zooid/Videos/")[0]
        cases = {
            "a path climbing out of the route": (prefix + "/Zooid/Videos/..%2F..%2FSystem%2FInfo?k=" + secret, "403"),
            "a link id that is not a row": (prefix + "/Zooid/Videos/" + "0" * 32 + "?k=" + secret, "403"),
            "a very long link id": (prefix + "/Zooid/Videos/" + "a" * 3000 + "?k=x", "403"),
            "no secret": (prefix + "/Zooid/Videos/" + link_id, "403"),
            "the secret of another link": (prefix + "/Zooid/Videos/" + link_id[::-1] + "?k=" + secret, "403"),
            "an empty secret": (prefix + "/Zooid/Videos/" + link_id + "?k=", "403"),
        }
        for label, (target, code) in cases.items():
            got = in_local(target)
            expect(got == code, f"{label} is refused with {code} ({got})")
        for header in ("X-Real-IP: 1.2.3.4", "Forwarded: for=1.2.3.4", "X-Forwarded-Host: evil"):
            got = in_local("-H", header, url)
            expect(got == "403", f"a request carrying '{header.split(':')[0]}' is refused ({got})")
        got = in_local("-X", "POST", url)
        expect(got in ("404", "405"), f"POST to a link is not served ({got})")
        got = in_local("-H", "Range: bytes=abc", url)
        expect(got in ("200", "206", "416"), f"a malformed Range is answered, not failed ({got})")
        got = in_local("-I", url)
        expect(got in ("200", "206"), f"HEAD on a link with a live grant answers ({got})")
        status, _, _ = http(film.local, "GET", "/Zooid/Videos/" + link_id + "?k=" + secret)
        expect(status == 403, f"the right link and secret from outside the server are refused ({status})")
        for route, body in (("Peer/Links/Check", {"ServerId": "nobody", "ItemId": link_id}), ("Peer/Playback", None), ("Peer/Manage/Cache", {"PoolSharePercent": 100})):
            status, _ = film.local.call("POST", f"/Zooid/{route}", body)
            expect(status == 403, f"an unsigned call to {route} is refused ({status})")
        status, _, body = http(film.local, "GET", f"/Items/{film.item['Id']}/Download")
        expect(status == 200 and b"/Zooid/Videos/" not in body, f"downloading a link sends the file, never the .strm ({status})")
        logs = run(["docker", "logs", "--since", "3m", "zooid-it-local"], capture=True, check=False)
        errors = [l for l in (logs.stdout + logs.stderr).splitlines() if "[ERR]" in l and ("Link" in l or "Zooid" in l)]
        expect(not errors, f"none of those requests logged an error ({errors[:2]})")
    finally:
        film.teardown()


def scenario_link_source_down(creds, apis):
    """With source-a stopped, playing a link is refused at once with a reason, and nothing else breaks."""
    film = LinkedFilm(creds, apis).setup()
    try:
        other = find_item(film.local, "Movie", "Only B")
        run(["docker", "stop", "zooid-it-source-a"])
        started = time.monotonic()
        status, body = film.play_info()
        took = time.monotonic() - started
        expect(status == 403 and b"could not be reached" in body.lower(), f"PlaybackInfo on a link names the unreachable source ({status})")
        expect(took < 40, f"the refusal comes within the check's timeout ({took:.0f}s)")
        if other:
            status, _ = film.local.call("POST", f"/Items/{other['Id']}/PlaybackInfo?userId={film.lu}", {}, raw=True)
            expect(status == 200, f"other items still play while a link's source is down ({status})")
        status, _ = film.local.call("GET", f"/Users/{film.lu}/Items/{film.item['Id']}", raw=True)
        expect(status == 200, f"the link's details still load ({status})")
    finally:
        run(["docker", "start", "zooid-it-source-a"])
        film.a.wait_ready(180)
        time.sleep(4)
    try:
        status, _ = film.play_info()
        expect(status == 200, f"once source-a is back, the link plays again ({status})")
    finally:
        film.teardown()


def scenario_link_restarts(creds, apis):
    """A restart of either server keeps links as they are, and they play on."""
    film = LinkedFilm(creds, apis).setup()
    try:
        with open(film.link, encoding="utf-8") as f:
            before = f.read()
        restart_container("local", film.local)
        with open(film.link, encoding="utf-8") as f:
            expect(f.read() == before, "the .strm is unchanged after local restarts, since its key is kept")
        run_task(film.local, "ZooidUpdateTables")
        expect(film.row()["Status"] == "Synced", "a refresh after the restart leaves the link settled")
        status, _ = film.play_info()
        status2, _, body = http(film.local, "GET", f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={(film.source or {}).get('Id')}")
        expect(status == 200 and body == film.original(), f"the link plays after local restarts ({status}, {status2})")
        restart_container("source-a", film.a)
        status, _ = film.play_info()
        status2, _, body = http(film.local, "GET", f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={(film.source or {}).get('Id')}")
        expect(status == 200 and body == film.original(), f"the link plays after source-a restarts ({status}, {status2})")
    finally:
        film.teardown()


def scenario_link_rename(creds, apis):
    """A rename on the source moves the link to the new name, and it plays from there."""
    film = LinkedFilm(creds, apis).setup()
    renamed_needle = film.needle + " Renamed"
    renamed = f"{renamed_needle} (2024)"
    new_source = os.path.join(STATE, "media", "source-a", "Movies", renamed)
    new_local = os.path.join(STATE, "media", "local", "Movies", renamed)
    try:
        os.makedirs(new_source, exist_ok=True)
        shutil.move(film.source_file, os.path.join(new_source, f"{renamed}.mp4"))
        shutil.rmtree(film.source_folder, ignore_errors=True)
        rescan_until(film.a, "Movie", renamed_needle, True, "source-a lists the renamed film")
        rescan_until(film.a, "Movie", film.needle + " (", False, "source-a no longer lists the old name")
        # Jellyfin ids follow the path, so a rename reaches Zooid as one film gone and one new.
        run_task(film.local, "ZooidUpdateTables")
        run_task(film.local, "ZooidDownloadContent")
        moved = os.path.join(new_local, f"{renamed}.strm")
        expect(os.path.exists(moved), "the renamed film gets a link under its new name")
        rows = content_rows(film.local)
        expect(rows.get(f"{renamed}.mp4", {}).get("StorageMode") == "Link", "the new name's row is a link")
        # A link holds nothing, so Removed files does not apply to it: once no server offers the old
        # name's file, the full scan removes its link, whatever Removed files is set to.
        expect(not os.path.exists(film.link), "the old name's link is removed, since no server offers that file any more")
        wait_until(lambda: find_item(film.local, "Movie", renamed_needle) is not None, 150, "local lists the renamed link")
        item = find_item(film.local, "Movie", renamed_needle)
        status, body = film.local.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={film.lu}", {}, raw=True)
        source = json.loads(body)["MediaSources"][0] if status == 200 else {}
        status, _, data = http(film.local, "GET", f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={source.get('Id')}")
        with open(os.path.join(new_source, f"{renamed}.mp4"), "rb") as f:
            expect(status == 200 and data == f.read(), f"the renamed link plays ({status})")
    finally:
        shutil.rmtree(new_source, ignore_errors=True)
        shutil.rmtree(new_local, ignore_errors=True)
        film.a.post("/Library/Refresh", None, expect=204)
        film.teardown()


def scenario_link_deleted(creds, apis):
    """A film removed from the source takes its link with it when deletions are on."""
    film = LinkedFilm(creds, apis, local_flags=dict(MissingContentAction="Delete")).setup()
    try:
        shutil.rmtree(film.source_folder, ignore_errors=True)
        rescan_until(film.a, "Movie", film.needle, False, "source-a no longer lists the film")
        run_task(film.local, "ZooidUpdateTables")
        row = film.row() or {}
        expect(row.get("Status") == "Deleting", f"the link is marked for deletion ({row.get('Status')} {row.get('PendingType')}: {row.get('ErrorMessage')})")
        run_task(film.local, "ZooidDownloadContent")
        expect(not os.path.exists(film.link), "the Sync run removes the .strm")
        wait_until(lambda: find_item(film.local, "Movie", film.needle) is None, 150, "local no longer lists the linked film")
    finally:
        film.teardown()


def scenario_link_collision(creds, apis):
    """Two source files that differ only by extension: one becomes the link, the other is refused with a reason."""
    film = LinkedFilm(creds, apis)
    try:
        film.setup(write=False)
        ffmpeg(film.source_folder, "-i", f"/out/{film.title}.mp4", "-c", "copy", f"/out/{film.title}.mkv")
        film.a.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len([i for i in film.a.get("/Items?IncludeItemTypes=Movie&Recursive=true&Fields=Path")["Items"]
                                if film.needle in (i.get("Path") or "")]) >= 1, 150, "source-a scanned both files")
        time.sleep(5)
        run_task(film.local, "ZooidUpdateTables")
        run_task(film.local, "ZooidDownloadContent")
        rows = [r for r in all_rows(film.local) if film.needle in r["SourcePath"]]
        linked = [r for r in rows if r["Status"] == "Synced"]
        refused = [r for r in rows if r["Status"] == "Errored"]
        if len(rows) >= 2:
            expect(len(linked) == 1 and len(refused) == len(rows) - 1, f"one file is linked and the rest refused ({[r['Status'] for r in rows]})")
            expect(all("differ only by their extension" in (r.get("ErrorMessage") or "") for r in refused), "the refusal says why")
        else:
            expect(len(rows) == 1 and rows[0]["Status"] == "Synced", "Jellyfin merged the two files into one item, which is linked once")
        expect(os.path.exists(film.link), "one .strm is written")
    finally:
        film.teardown()


def scenario_link_users_strm(creds, apis):
    """A .strm the user put in a linked library is never taken for a link: not rewritten, not refused, not hidden."""
    film = LinkedFilm(creds, apis).setup()
    own_folder = os.path.join(STATE, "media", "local", "Movies", f"Users Own {film.needle} (2024)")
    own = os.path.join(own_folder, f"Users Own {film.needle} (2024).strm")
    try:
        os.makedirs(own_folder, exist_ok=True)
        with open(own, "w", encoding="utf-8") as f:
            f.write("http://example.invalid/stream.mp4\n")
        film.local.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: find_item(film.local, "Movie", f"Users Own {film.needle}") is not None, 150, "local lists the user's own .strm")
        run_task(film.local, "ZooidUpdateTables")
        run_task(film.local, "ZooidDownloadContent")
        with open(own, encoding="utf-8") as f:
            expect(f.read() == "http://example.invalid/stream.mp4\n", "the user's .strm is untouched")
        item = find_item(film.local, "Movie", f"Users Own {film.needle}")
        status, _, _ = http(film.local, "GET", f"/Items/{item['Id']}/File")
        expect(status == 200, f"the user's .strm still downloads as Jellyfin serves any file ({status})")
        status, body = film.local.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={film.lu}", {}, raw=True)
        sources = json.loads(body).get("MediaSources") if status == 200 else []
        expect(status == 200 and sources and sources[0].get("Path") == "http://example.invalid/stream.mp4",
               f"its PlaybackInfo is exactly Jellyfin's, path and all ({status})")
        expect(all(film.needle not in r["SourcePath"] or "Users Own" not in r["SourcePath"] for r in all_rows(film.local)),
               "no sync row tracks the user's .strm")
    finally:
        shutil.rmtree(own_folder, ignore_errors=True)
        film.teardown()


def scenario_link_full_disk(creds, apis):
    """On a disk below the free space floor, a run with only links goes ahead, and a copy waits."""
    a, local = apis["source-a"], apis["local"]
    needle = f"Tiny {uuid.uuid4().hex[:6]}"
    title = f"{needle} (2024)"
    make_film("source-a", title)
    source_folder = os.path.join(STATE, "media", "source-a", "Movies", title)
    options = {"LibraryOptions": {"EnableInternetProviders": False, "EnableRealtimeMonitor": False, "SaveLocalMetadata": False}}

    def exists(path):
        """Returns whether a file exists on local."""
        return run(["docker", "exec", "zooid-it-local", "test", "-f", path], check=False).returncode == 0

    def set_aside(rows):
        """Ignores the rows this scenario left queued."""
        # This scenario's rows are copies queued on a full disk, which would hold back the next run.
        ids = [r["SourceItemId"] for r in rows if r["Status"] != "Ignored"]
        if ids:
            local.post("/Zooid/Sync/Content/Items/Ignore", {"SourceItemIds": ids}, expect=200)

    set_aside([r for r in all_rows(local) if "/Tiny " in r["SourcePath"]])
    try:
        rescan_until(a, "Movie", needle, True, f"source-a lists {needle}")
        free = run(["docker", "exec", "zooid-it-local", "df", "-m", "/media-tiny"], capture=True, check=False).stdout
        expect("media-tiny" in free, "local has the small disk")
        if not any(f["Name"] == "Tiny" for f in local.get("/Library/VirtualFolders")):
            local.post("/Library/VirtualFolders?name=Tiny&collectionType=movies&refreshLibrary=false&paths=%2Fmedia-tiny", options, expect=204)
        tiny = next(f for f in local.get("/Library/VirtualFolders") if f["Name"] == "Tiny")["ItemId"]
        configure_server(creds, a, "source-a", ["local"], {"local": "Pull"})
        set_linking(a, "local", True)
        configure_local(creds, local, ["source-a"], FullScanIntervalHours=0, MinimumFreeDiskSpaceGb=1)
        config = plugin_config(local)
        entry = next(e for e in config["Servers"] if e["Name"] == "source-a")
        mapping = next(m for m in entry["LibraryMappings"] if m["SourceLibraryName"] == "Movies")
        mapping.update({"LocalLibraryId": tiny, "LocalLibraryName": "Tiny", "LocalRootPath": "/media-tiny", "StorageMode": "Link"})
        entry["LibraryMappings"] = [mapping]
        save_plugin_config(local, config)
        free_kb = run(["docker", "exec", "zooid-it-local", "sh", "-c", "df -k /media-tiny | tail -1 | awk '{print $4}'"], capture=True, check=False).stdout.strip()
        expect(free_kb.isdigit() and int(free_kb) < 1024 * 1024, f"the small disk is below the 1 GB floor ({free_kb} KB free)")

        link = f"/media-tiny/{title}/{title}.strm"
        copy = f"/media-tiny/{title}/{title}.mp4"
        run_task(local, "ZooidUpdateTables")
        run_task(local, "ZooidDownloadContent")
        expect(exists(link), "a run with only links goes ahead below the floor and writes the link")

        mapping["StorageMode"] = "Copy"
        save_plugin_config(local, config)
        run_task(local, "ZooidUpdateTables")
        row = content_rows(local).get(f"{title}.mp4") or {}
        expect(row.get("StorageMode") == "Promoting", f"the mapping now copies, so the link is marked to become a copy ({row.get('StorageMode')})")
        try:
            run_task(local, "ZooidDownloadContent")
        except AssertionError:
            pass
        expect(exists(link) and not exists(copy), "the copy waits for disk space, and the link stays and keeps playing")
    finally:
        set_aside([r for r in all_rows(local) if needle in r["SourcePath"]])
        configure_server(creds, a, "source-a", [])
        shutil.rmtree(source_folder, ignore_errors=True)
        rescan_until(a, "Movie", needle, False, f"source-a no longer lists {needle}")
        local.call("DELETE", "/Library/VirtualFolders?name=Tiny&refreshLibrary=false", raw=True)
        run(["docker", "exec", "zooid-it-local", "sh", "-c", "rm -rf /media-tiny/*"], check=False)
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24)
        run_task(local, "ZooidUpdateTables")


def scenario_link_parallel_limit(creds, apis):
    """With a limit of one stream, two users starting at the same moment: exactly one streams."""
    film = LinkedFilm(creds, apis, seconds=20, size="320x240").setup()
    viewer = Api("local-viewer-edge", SERVERS["local"]["port"], "viewer-edge")
    _, auth = viewer.post("/Users/AuthenticateByName", {"Username": "viewer", "Pw": ""}, expect=200)
    viewer.token = auth["AccessToken"]
    lv = creds["servers"]["local"]["viewerId"]
    try:
        film.play_info()
        viewer_status, _ = film.play_info(viewer, lv)
        expect(viewer_status == 200, "both users may play before the limit is set")
        config = plugin_config(film.a)
        next(e for e in config["Servers"] if e["Name"] == "local")["LinkMaxStreams"] = 1
        save_plugin_config(film.a, config)
        # The probes at PlaybackInfo count as each user's stream for 90 seconds after their last read, which
        # can end a few seconds after the limit is saved, and a stream still counted is not a new one.
        time.sleep(120)
        import concurrent.futures
        path = f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}"
        with concurrent.futures.ThreadPoolExecutor(2) as pool:
            results = list(pool.map(lambda api: http(api, "GET", path)[0], [film.local, viewer]))
        expect(sorted(results)[0] == 200 and sorted(results)[1] >= 400, f"exactly one of two simultaneous users streams ({results})")
    finally:
        config = plugin_config(film.a)
        for e in config["Servers"]:
            e["LinkMaxStreams"] = 0
        save_plugin_config(film.a, config)
        film.teardown()


def scenario_link_fallback(creds, apis):
    """Both sources hold the same film and both allow linking."""
    film = LinkedFilm(creds, apis, seconds=6, size="160x120")
    b = apis["source-b"]
    b_folder = os.path.join(STATE, "media", "source-b", "Movies", film.title)
    since = now_stamp()
    try:
        film.setup(write=False)
        os.makedirs(b_folder, exist_ok=True)
        shutil.copyfile(film.source_file, os.path.join(b_folder, f"{film.title}.mp4"))
        rescan_until(b, "Movie", film.needle, True, f"source-b lists {film.needle}")
        configure_server(creds, b, "source-b", ["local"], {"local": "Pull"})
        set_linking(b, "local", True)
        configure_local(creds, film.local, ["source-a", "source-b"], **film.local_flags)
        set_storage(film.local, "source-a", "Movies", "Link")
        set_storage(film.local, "source-b", "Movies", "Link")
        film.write()
        rows = [r for r in all_rows(film.local) if film.needle in r["SourcePath"]]
        expect(len(rows) == 1 and rows[0]["ServerName"] == "source-a", f"one row, from source-a, the first server ({[(r['ServerName'], r['Status']) for r in rows]})")
        expect(os.path.exists(film.link) and not os.path.exists(os.path.join(film.folder, f"{film.title}.mp4")), "local holds one link and no copy")

        original = film.original()
        status, _ = film.play_info()
        expect(status == 200, f"the link plays from source-a ({status})")
        path = f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}"

        # source-a dies between PlaybackInfo and the stream: the link route itself falls over to source-b.
        run(["docker", "stop", "zooid-it-source-a"])
        status, _, body = http(film.local, "GET", path, timeout=120)
        expect(status == 200 and body == original, f"a stream begun on source-a finishes from source-b, byte for byte ({status}, {len(body)} of {len(original)})")

        # source-a down before play: PlaybackInfo picks source-b straight away.
        started = time.monotonic()
        status, body = film.play_info()
        expect(status == 200, f"PlaybackInfo falls back to source-b while source-a is down ({status} {body[:200]!r})")
        expect(time.monotonic() - started < 40, "the fallback answers within the check's timeout")
        status, _, body = http(film.local, "GET", path, timeout=120)
        expect(status == 200 and body == original, f"the fallback streams the same bytes ({status})")
        logs = run(["docker", "logs", "--since", since, "zooid-it-local"], capture=True, check=False)
        expect(f"from 'source-b' instead" in logs.stdout + logs.stderr, "local logs that source-b stood in")

        # The playback report follows the server actually streaming, and the session there shows no controls.
        source_item = find_item(b, "Movie", film.needle)
        play = {"ItemId": film.item["Id"], "MediaSourceId": film.source["Id"], "PlaySessionId": "it-fallback", "PositionTicks": 0, "CanSeek": True, "PlayMethod": "DirectPlay"}
        film.local.post("/Sessions/Playing", play, expect=204)

        def playing_on_b():
            """Returns the sessions on source-b playing the film as Zooid."""
            return [x for x in b.get("/Sessions") if x.get("Client") == "Zooid"
                    and (x.get("NowPlayingItem") or {}).get("Id", "").replace("-", "") == source_item["Id"].replace("-", "")]
        wait_until(lambda: len(playing_on_b()) == 1, 30, "the fallback's playback shows on source-b as a Zooid session")
        expect(not playing_on_b()[0].get("SupportsMediaControl"), "source-b shows no controls for the viewer, since only local controls it")
        film.local.post("/Sessions/Playing/Stopped", dict(play, PositionTicks=10_000_000), expect=204)
        wait_until(lambda: not playing_on_b(), 30, "the playback on source-b ends when playback stops")
    finally:
        run(["docker", "start", "zooid-it-source-a"])
        film.a.wait_ready(180)
        time.sleep(4)
    try:
        # source-a is back but refuses: source-b stands in.
        set_linking(film.a, "local", False)
        status, body = film.play_info()
        expect(status == 200, f"a refusing source-a falls back to source-b ({status} {body[:200]!r})")
        set_linking(film.a, "local", True)
        status, _ = film.play_info()
        expect(status == 200, "with source-a allowing again, the link plays")

        # Nobody allows it: the refusal is source-a's own reason, naming source-b as tried.
        set_linking(film.a, "local", False)
        set_linking(b, "local", False)
        status, body = film.play_info()
        expect(status == 403 and b"linking is not allowed" in body.lower() and b"also tried source-b" in body.lower(), f"when no server allows it, the refusal says why and what was tried ({status} {body[:300]!r})")
        set_linking(b, "local", True)

        # A different file at the same path on source-b is not the same file, so it is never used.
        os.remove(os.path.join(b_folder, f"{film.title}.mp4"))
        ffmpeg(b_folder, "-f", "lavfi", "-i", "testsrc=duration=3:size=64x64:rate=10", "-c:v", "libx264", "-pix_fmt", "yuv420p", f"/out/{film.title}.mp4")
        b.post("/Library/Refresh", None, expect=204)
        time.sleep(10)
        status, body = film.play_info()
        expect(status == 403 and b"also tried source-b" in body.lower(), f"a different file on source-b is not played in its place ({status} {body[:300]!r})")
        set_linking(film.a, "local", True)
        status, _ = film.play_info()
        expect(status == 200, "the link plays from source-a again")
        # Jellyfin probes a link in the background after a play, so a probe still running when both
        # sources stopped allowing it fails, as it should.
        expect(not plugin_errors("zooid-it-local", since, allowed=("Error in Probe Provider",)), "local logged no unexpected errors")
    finally:
        set_linking(film.a, "local", True)
        configure_server(creds, b, "source-b", [])
        shutil.rmtree(b_folder, ignore_errors=True)
        rescan_until(b, "Movie", film.needle, False, f"source-b no longer lists {film.needle}")
        film.teardown()


def scenario_link_songs(creds, apis):
    """Songs in a Music library link at /Zooid/Audio with their details, play on every audio route, and never hand out the link."""
    a, local = apis["source-a"], apis["local"]
    lu = creds["servers"]["local"]["userId"]
    tag = uuid.uuid4().hex[:6]
    album, artist = f"Album {tag}", f"Artist {tag}"
    tracks = [f"Tone {tag} {n}" for n in (1, 2)]
    source_dir = os.path.join(STATE, "media", "source-a", "Music", artist, album)
    local_dir = os.path.join(STATE, "media", "local", "Music")
    os.makedirs(source_dir, exist_ok=True)
    os.makedirs(local_dir, exist_ok=True)
    for number, track in enumerate(tracks, 1):
        ffmpeg(source_dir, "-f", "lavfi", "-i", f"sine=frequency={440 * number}:duration=8", "-f", "lavfi", "-i", "color=c=red:s=96x96:r=1:d=1",
               "-map", "0:a", "-map", "1:v", "-c:v", "mjpeg", "-disposition:v", "attached_pic", "-id3v2_version", "3",
               "-c:a", "libmp3lame", "-b:a", "128k", "-metadata", f"title={track}", "-metadata", f"artist={artist}",
               "-metadata", f"album_artist={artist}", "-metadata", f"album={album}", "-metadata", f"track={number}", f"/out/0{number} - {track}.mp3")
    options = {"LibraryOptions": {"EnableInternetProviders": False, "EnableRealtimeMonitor": False, "SaveLocalMetadata": False}}

    def music_library(api):
        """Returns the Music library, adding it when it is missing."""
        folder = next((f for f in api.get("/Library/VirtualFolders") if f["Name"] == "Music"), None)
        if folder is None:
            api.post("/Library/VirtualFolders?name=Music&collectionType=music&refreshLibrary=true&paths=%2Fmedia%2FMusic", options, expect=204)
            folder = next(f for f in api.get("/Library/VirtualFolders") if f["Name"] == "Music")
        return folder["ItemId"]

    def songs(api):
        """Returns this run's songs by track number of their file."""
        items = api.get("/Items?IncludeItemTypes=Audio&Recursive=true&Fields=Path,MediaSources")["Items"]
        return {n: i for n in (1, 2) for i in items if f"0{n} - {tracks[n - 1]}" in (i.get("Path") or "")}

    def described():
        """Returns the local songs once both have their artist and length."""
        found = songs(local)
        return found if len(found) == 2 and all(i.get("RunTimeTicks") and i.get("Artists") for i in found.values()) else None

    try:
        a_music, local_music = music_library(a), music_library(local)
        a.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len(songs(a)) == 2, 150, "source-a lists the songs")
        wait_scans_idle(a)
        configure_server(creds, a, "source-a", ["local"], {"local": "Pull"})
        set_linking(a, "local", True)
        offer(creds, a, "local", a_music)
        config = plugin_config(a)
        next(e for e in config["Servers"] if e["Name"] == "local")["LinkMaxStreams"] = 1
        save_plugin_config(a, config)
        configure_local(creds, local, ["source-a"], FullScanIntervalHours=0)
        config = plugin_config(local)
        entry = next(e for e in config["Servers"] if e["Name"] == "source-a")
        entry["LibraryMappings"].append({
            "SourceLibraryId": a_music, "SourceLibraryName": "Music", "SourceRootPath": "/media/Music",
            "LocalLibraryId": local_music, "LocalLibraryName": "Music", "LocalRootPath": "/media/Music",
            "IsEnabled": True, "FilterMode": "AllowAll", "FilteredItems": [], "StorageMode": "Link"})
        save_plugin_config(local, config)
        run_task(local, "ZooidUpdateTables")
        run_task(local, "ZooidDownloadContent")
        links = [os.path.join(local_dir, artist, album, f"0{n} - {t}.strm") for n, t in enumerate(tracks, 1)]
        for link in links:
            expect(os.path.exists(link) and not os.path.exists(link[:-5] + ".mp3"), f"{os.path.basename(link)} is a link with no copy")
            with open(link, encoding="utf-8") as f:
                text = f.read()
            expect("/Zooid/Audio/" in text, "it holds the /Zooid/Audio address")
        expect(in_local(text.strip().replace("/Zooid/Audio/", "/Zooid/Videos/")) == "404", "the video route does not serve a song")
        expect(in_local(text.strip()) == "403", "the audio route refuses a song nobody asked to play")
        run_task(local, "ZooidUpdateTables")
        rows = [r for r in all_rows(local) if tag in r["SourcePath"]]
        expect(len(rows) == 2 and all(r["StorageMode"] == "Link" and r["Status"] == "Synced" for r in rows),
               f"both rows stay settled links on the next sync ({[(r['StorageMode'], r['Status']) for r in rows]})")

        local.post("/Library/Refresh", None, expect=204)
        wait_until(described, 180, "local shows both songs with their details")
        for number, item in described().items():
            expect(item["Name"] == tracks[number - 1] and item.get("Artists") == [artist] and item.get("AlbumArtist") == artist
                   and item.get("Album") == album and item.get("IndexNumber") == number,
                   f"song {number} has its title, artist, album and number ({item['Name']}, {item.get('Artists')}, {item.get('Album')}, {item.get('IndexNumber')})")
            expect(all("Zooid" not in (s.get("Path") or "") for s in item.get("MediaSources") or []), "no response names the link's address")

        def album_ready():
            """Whether the album took its artist and cover from its songs."""
            found = next((i for i in local.get("/Items?IncludeItemTypes=MusicAlbum&Recursive=true")["Items"] if i["Name"] == album), None)
            return found is not None and found.get("AlbumArtist") == artist and "Primary" in (found.get("ImageTags") or {})
        wait_until(album_ready, 120, "the album has its artist and cover")

        items = described()
        # The source holds a finished stream for a while, so a play from the scenario before may still fill the limit.
        wait_until(lambda: http(local, "GET", f"/Items/{items[1]['Id']}/File")[0] == 200, 120, "the one stream is free once earlier plays lapse")
        for number, item in items.items():
            with open(os.path.join(source_dir, f"0{number} - {tracks[number - 1]}.mp3"), "rb") as f:
                original = f.read()
            for label, path in (
                    ("the file route", f"/Items/{item['Id']}/File"),
                    ("the stream route with no playback request", f"/Audio/{item['Id']}/stream?static=true"),
                    ("universal audio", f"/Audio/{item['Id']}/universal?UserId={lu}&Container=mp3"),
                    ("universal audio asked to redirect", f"/Audio/{item['Id']}/universal?UserId={lu}&Container=mp3&EnableRemoteMedia=true&EnableRedirection=true")):
                status, headers, body = http(local, "GET", path)
                location = headers.get("Location") or headers.get("location") or ""
                expect(status in (200, 206) and body == original and "Zooid" not in location,
                       f"song {number} plays from {label} under a limit of one stream ({status}, {len(body)} of {len(original)} bytes)")
        for label, path in (("the audio route", f"/Audio/{items[1]['Id']}/stream.mp3"), ("the video route", f"/Videos/{items[1]['Id']}/stream?static=true")):
            status, _, body = http(local, "GET", path)
            expect(b"Zooid" not in body and b"?k=" not in body, f"{label} never hands out the link ({status}, {len(body)} bytes)")
        for method, payload in (("GET", None), ("POST", {"MediaSourceId": items[1]["Id"], "DeviceProfile": {"DirectPlayProfiles": [{"Type": "Audio", "Container": "mp3"}], "TranscodingProfiles": []}})):
            status, info = local.call(method, f"/Items/{items[1]['Id']}/PlaybackInfo?UserId={lu}", payload)
            sources = (info or {}).get("MediaSources") or []
            expect(status == 200 and [s["Id"] for s in sources] == [items[1]["Id"]] and "Zooid" not in json.dumps(info),
                   f"playback info by {method} offers the song alone, with no address ({status}, {len(sources)} source(s))")
        after = described()
        expect(after is not None and after[1].get("Artists") == [artist] and after[1].get("Album") == album, "the song keeps its details after it plays")
        status, _, body = http(local, "GET", f"/Audio/{items[1]['Id']}/universal?UserId={lu}&Container=aac&AudioCodec=aac&TranscodingContainer=aac&TranscodingProtocol=http&MaxStreamingBitrate=64000")
        expect(status == 200 and len(body) > 1000 and b"Zooid" not in body[:2000], f"a song transcodes ({status}, {len(body)} bytes)")
        status = in_local(f"http://127.0.0.1:8096/Audio/{items[1]['Id']}/stream?static=true")
        expect(status in ("401", "403"), f"a request with no user is refused ({status})")
    finally:
        configure_server(creds, a, "source-a", [])
        shutil.rmtree(os.path.join(STATE, "media", "source-a", "Music"), ignore_errors=True)
        shutil.rmtree(local_dir, ignore_errors=True)
        for api in (a, local):
            # Removing a library while Jellyfin scans it trips Jellyfin's own database constraints.
            wait_until(lambda api=api: all(t.get("State") != "Running" for t in api.get("/ScheduledTasks") if t.get("Key") == "RefreshLibrary"), 120, f"{api.name} has finished scanning")
            api.call("DELETE", "/Library/VirtualFolders?name=Music&refreshLibrary=false", raw=True)
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24)
        run_task(local, "ZooidUpdateTables")


# --------------------------------------------------------------------------------------------------
# Link chaos: trying to break it
# --------------------------------------------------------------------------------------------------

def now_stamp():
    """A point in time Docker's --since understands, taken in UTC."""
    return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())


def plugin_errors(container, since, allowed=()):
    """Errors a server logged since a point in time, leaving out the browser's expired session and any the scenario causes on purpose."""
    logs = run(["docker", "logs", "--since", since, container], capture=True, check=False)
    noise = ("Insufficient disk space", "pre-flight aborted", "Invalid token", "Token is required", "paused until", *allowed)
    return [l for l in (logs.stdout + logs.stderr).splitlines()
            if ("[ERR]" in l or "[FTL]" in l) and not any(n in l for n in noise)]


def healthy(api):
    """Returns whether a server answers its public info route."""
    status, info = api.call("GET", "/System/Info/Public")
    return status == 200 and bool(info)


def scenario_chaos_kill_source_midstream(creds, apis):
    """Killing source-a while local is part way through proxying a link leaves local healthy and quiet."""
    since = now_stamp()
    film = LinkedFilm(creds, apis, seconds=90, size="1280x720").setup()
    try:
        film.play_info()
        merged = dict(film.local._headers())
        req = urllib.request.Request(film.local.base + f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}", headers=merged)
        resp = urllib.request.urlopen(req, timeout=60)
        first = resp.read(64 * 1024)
        run(["docker", "kill", "zooid-it-source-a"])
        rest = b""
        try:
            while True:
                chunk = resp.read(256 * 1024)
                if not chunk:
                    break
                rest += chunk
        except Exception:
            pass
        total = len(first) + len(rest)
        expect(total <= os.path.getsize(film.source_file), f"the stream ended when the source died ({total} bytes read)")
        expect(healthy(film.local), "local keeps answering after its source died mid-stream")
        status, body = film.play_info()
        expect(status == 403, f"the next play is refused with a reason rather than hanging ({status})")
        expect(not plugin_errors("zooid-it-local", since), f"local logged no unhandled error ({plugin_errors('zooid-it-local', since)[:2]})")
    finally:
        run(["docker", "start", "zooid-it-source-a"])
        film.a.wait_ready(180)
        time.sleep(4)
        film.teardown()


def scenario_chaos_tampered_links(creds, apis):
    """A .strm deleted, emptied, filled with garbage, or pointed elsewhere: deleted ones come back, and nothing that is no longer Zooid's own is overwritten."""
    since = now_stamp()
    film = LinkedFilm(creds, apis).setup()
    try:
        with open(film.link, encoding="utf-8") as f:
            good = f.read()

        os.remove(film.link)
        run_task(film.local, "ZooidUpdateTables")
        run_task(film.local, "ZooidDownloadContent")
        expect(os.path.exists(film.link) and open(film.link, encoding="utf-8").read() == good, "a deleted link is written again on the next sync")

        stale = good.replace("?k=", "?k=stale")
        with open(film.link, "w", encoding="utf-8") as f:
            f.write(stale)
        run_task(film.local, "ZooidUpdateTables")
        run_task(film.local, "ZooidDownloadContent")
        expect(open(film.link, encoding="utf-8").read() == good, "a link with a stale URL to this route is repaired")

        for label, content in (("garbage", "\x00\x01not a url at all"), ("an outside address", "http://example.invalid/movie.mp4\n")):
            with open(film.link, "w", encoding="utf-8") as f:
                f.write(content)
            run_task(film.local, "ZooidUpdateTables")
            run_task(film.local, "ZooidDownloadContent")
            row = film.row() or {}
            expect(open(film.link, encoding="utf-8").read() == content, f"a .strm holding {label} is left as it is, since Zooid no longer owns it")
            expect(row.get("Status") == "Errored" and "did not write" in (row.get("ErrorMessage") or ""), f"its row says why ({row.get('Status')})")
            film.local.post("/Zooid/Sync/Content/Items/MarkSynced", {"SourceItemIds": [row.get("SourceItemId")]}, expect=200)
        # A .strm with nothing in it points nowhere, as one cut short by a power loss does, so it is written again.
        with open(film.link, "w", encoding="utf-8") as f:
            f.write("")
        run_task(film.local, "ZooidUpdateTables")
        run_task(film.local, "ZooidDownloadContent")
        expect(open(film.link, encoding="utf-8").read() == good, "an empty link is written again on the next sync")
        unexpected = plugin_errors("zooid-it-local", since, allowed=("apply failed for record",))
        expect(healthy(film.local) and not unexpected, f"local stayed healthy and logged nothing beyond the refusals it was meant to ({unexpected[:2]})")
    finally:
        film.teardown()


def scenario_chaos_key_lost(creds, apis):
    """Losing the link key invalidates every link's secret: each link's own address refuses until the next content scan writes the link again, while direct play, which is streamed per user, carries on."""
    film = LinkedFilm(creds, apis).setup()
    try:
        with open(film.link, encoding="utf-8") as f:
            before = f.read()
        run(["docker", "exec", "zooid-it-local", "rm", "-f", "/config/data/zooid-link.key"])
        restart_container("local", film.local)
        status, _ = film.play_info()
        streamed, _, _ = http(film.local, "GET", f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={(film.source or {}).get('Id')}") if film.source else (0, {}, b"")
        refused = in_local(before.strip())
        expect(refused == "403", f"with the key gone, the old link's own address refuses its old secret ({refused})")
        # Direct play is streamed for the user by the filter, so it never reads the link's address and
        # keeps working. A transcode reads the address, and waits for the link to be written again.
        expect(status == 200 and streamed == 200, f"direct play does not depend on the link's secret ({status}, {streamed})")
        run_task(film.local, "ZooidUpdateTables")
        with open(film.link, encoding="utf-8") as f:
            after = f.read()
        expect(after != before and after.split("?k=")[0] == before.split("?k=")[0], "the content scan alone writes the link again with a new secret")
        expect(film.row()["Status"] == "Synced", "the link stays synced")
        status, _ = film.play_info()
        _, _, body = http(film.local, "GET", f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}")
        expect(status == 200 and body == film.original(), f"the rewritten link plays ({status})")
        key = run(["docker", "exec", "zooid-it-local", "stat", "-c", "%a %s", "/config/data/zooid-link.key"], capture=True, check=False).stdout.split()
        expect(key and key[0] == "600" and key[1] == "32", f"the new key is 32 bytes, readable by the server's account only ({key})")
    finally:
        film.teardown()


def scenario_chaos_linking_off_midstream(creds, apis):
    """Turning linking off on the source while a link plays stops new reads at once, with the reason, and leaves local healthy."""
    since = now_stamp()
    film = LinkedFilm(creds, apis, seconds=60, size="640x360").setup()
    try:
        film.play_info()
        path = f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}"
        status, _, _ = http(film.local, "GET", path, {"Range": "bytes=0-1023"})
        expect(status == 206, f"a range reads while linking is on ({status})")
        set_linking(film.a, "local", False)
        status, _, _ = http(film.local, "GET", path, {"Range": "bytes=1024-2047"})
        expect(status >= 400, f"the next range read is refused once linking is off ({status})")
        status, body = film.play_info()
        expect(status == 403 and b"not allowed" in body.lower(), f"pressing play again says linking is not allowed ({status})")
        set_linking(film.a, "local", True)
        status, _ = film.play_info()
        expect(status == 200, f"turning it back on lets it play again ({status})")
        expect(healthy(film.local) and not plugin_errors("zooid-it-local", since), "local logged no unhandled error")
    finally:
        film.teardown()


def scenario_chaos_storm(creds, apis):
    """Fifty PlaybackInfo calls and two hundred range reads at once on one link: every answer right, nothing dropped, nothing logged."""
    since = now_stamp()
    import concurrent.futures
    film = LinkedFilm(creds, apis, seconds=30, size="640x360").setup()
    try:
        film.play_info()
        data = film.original()
        started = time.monotonic()
        with concurrent.futures.ThreadPoolExecutor(25) as pool:
            infos = list(pool.map(lambda _: film.local.call("POST", f"/Items/{film.item['Id']}/PlaybackInfo?userId={film.lu}", {}, raw=True)[0], range(50)))
        expect(infos.count(200) == 50, f"fifty PlaybackInfo calls at once all answer ({sorted(set(infos))}, {time.monotonic() - started:.1f}s)")
        path = f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={film.source['Id']}"
        random_ranges = []
        rng = __import__("random").Random(7)
        for _ in range(200):
            start = rng.randrange(0, len(data) - 1)
            end = min(len(data) - 1, start + rng.randrange(1, 65536))
            random_ranges.append((start, end))
        started = time.monotonic()
        with concurrent.futures.ThreadPoolExecutor(32) as pool:
            results = list(pool.map(lambda r: http(film.local, "GET", path, {"Range": f"bytes={r[0]}-{r[1]}"}), random_ranges))
        wrong = [r for r, (status, _, body) in zip(random_ranges, results) if status != 206 or body != data[r[0]:r[1] + 1]]
        expect(not wrong, f"two hundred random ranges at once are all the source's bytes ({len(wrong)} wrong, {time.monotonic() - started:.1f}s)")
        expect(healthy(film.local) and not plugin_errors("zooid-it-local", since), "local logged no unhandled error under the storm")
    finally:
        film.teardown()


def scenario_chaos_fuzz_routes(creds, apis):
    """Hundreds of malformed requests at every link and peer route, on both servers: none fails with a server error, and both stay up."""
    since = now_stamp()
    import random as _random
    rng = _random.Random(99)
    targets = ["/Zooid/Peer/Links/Check", "/Zooid/Peer/Playback", "/Zooid/Peer/Manage/Cache", "/Zooid/Sync/Content/Items/Promote"]
    gets = ["/Zooid/Peer/Links", "/Zooid/Peer/Items/{g}/Stream", "/Zooid/Peer/Items/not-a-guid/Stream", "/Zooid/Videos/{g}", "/Zooid/Videos/{g}?k={s}", "/Zooid/Audio/{g}?k={s}", "/Zooid/Peer/Items/{g}/Stream?probe=maybe&userId={s}"]
    values = [None, 0, -1, 2**63, 1.5, True, "", " ", "x" * 70000, "\u0000‮", "../../etc/passwd", [], {}, [1, "a"], {"a": {"b": {"c": []}}}, "00000000-0000-0000-0000-000000000000"]
    fields = ["ServerId", "ItemId", "UserId", "SourceUserId", "SessionKey", "Event", "PositionTicks", "PoolSharePercent", "LinkCachePath", "SourceItemIds", "PlayMethod", "IsPaused"]
    statuses = {}
    for name in ("local", "source-a"):
        api = apis[name]
        for i in range(150):
            body = {f: rng.choice(values) for f in rng.sample(fields, rng.randrange(0, len(fields)))}
            raw = rng.random() < 0.15
            target = rng.choice(targets)
            if raw:
                req = urllib.request.Request(api.base + target, data=rng.choice([b"{", b"null", b"[]", b"\xff\xfe", b"{\"a\":" * 500]), method="POST", headers=api._headers())
                try:
                    with urllib.request.urlopen(req, timeout=30) as resp:
                        status = resp.status
                except urllib.error.HTTPError as e:
                    status = e.code
            else:
                status, _ = api.call("POST", target, body, raw=True)
            statuses[status] = statuses.get(status, 0) + 1
        for i in range(60):
            path = rng.choice(gets).format(g=uuid.uuid4().hex, s=rng.choice(["", "x", "%00", "a" * 5000]))
            status, _, _ = http(api, rng.choice(["GET", "HEAD"]), path)
            statuses[status] = statuses.get(status, 0) + 1
    expect(all(code < 500 for code in statuses), f"no request got a server error ({statuses})")
    expect(healthy(apis["local"]) and healthy(apis["source-a"]), "both servers still answer")
    expect(not plugin_errors("zooid-it-local", since) and not plugin_errors("zooid-it-source-a", since),
           f"nothing was logged as an unhandled error ({(plugin_errors('zooid-it-local', since) + plugin_errors('zooid-it-source-a', since))[:3]})")


def scenario_chaos_scale(creds, apis):
    """Three hundred films linked at once: all written, all probed through the proxy, normal playback no slower, and local's memory steady."""
    since = now_stamp()
    a, local = apis["source-a"], apis["local"]
    lu = creds["servers"]["local"]["userId"]
    tag = f"Bulk {uuid.uuid4().hex[:4]}"
    count = 300
    template = make_film("source-a", f"{tag} 000 (2024)")
    template_file = os.path.join(template, f"{tag} 000 (2024).mp4")
    titles = [f"{tag} {i:03d} (2024)" for i in range(count)]
    for title in titles[1:]:
        folder = os.path.join(STATE, "media", "source-a", "Movies", title)
        os.makedirs(folder, exist_ok=True)
        shutil.copyfile(template_file, os.path.join(folder, f"{title}.mp4"))

    # Counted by path: Jellyfin's search does not promise every match, so it cannot count them.
    def bulk_items(api):
        """Returns the bulk films a server lists."""
        items = api.get("/Items?IncludeItemTypes=Movie&Recursive=true&Fields=Path")["Items"]
        return [i for i in items if f"/{tag} " in (i.get("Path") or "")]

    def listed(api):
        """Returns how many bulk films a server lists."""
        return len(bulk_items(api))

    def memory():
        """Returns the memory the local container uses, in megabytes."""
        out = run(["docker", "stats", "--no-stream", "--format", "{{.MemUsage}}", "zooid-it-local"], capture=True, check=False).stdout.split("/")[0].strip()
        number = float(re.sub(r"[^0-9.]", "", out) or 0)
        return number * (1024 if "GiB" in out else 1)

    def normal_play_ms(samples=20):
        """Times playback info for a full copy and returns the average in milliseconds."""
        # A film held as a full copy, so this measures ordinary playback rather than a link.
        other = next(i for i in local.get("/Items?IncludeItemTypes=Movie,Episode&Recursive=true&Fields=Path")["Items"]
                     if not (i.get("Path") or "").endswith(".strm"))
        started = time.monotonic()
        for _ in range(samples):
            local.call("POST", f"/Items/{other['Id']}/PlaybackInfo?userId={lu}", {}, raw=True)
        return (time.monotonic() - started) * 1000 / samples

    try:
        a.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: listed(a) >= count, 600, f"source-a lists all {count} films")
        baseline_ms = normal_play_ms()
        memory_before = memory()
        configure_server(creds, a, "source-a", ["local"], {"local": "Pull"})
        set_linking(a, "local", True)
        configure_local(creds, local, ["source-a"], FullScanIntervalHours=0, MissingContentAction="Keep")
        set_storage(local, "source-a", "Movies", "Link")
        started = time.monotonic()
        run_task(local, "ZooidUpdateTables", timeout=900)
        refreshed = time.monotonic() - started
        started = time.monotonic()
        run_task(local, "ZooidDownloadContent", timeout=900)
        synced = time.monotonic() - started
        written = sum(os.path.exists(os.path.join(STATE, "media", "local", "Movies", t, f"{t}.strm")) for t in titles)
        expect(written == count, f"all {count} links are written ({written}; refresh {refreshed:.0f}s, sync {synced:.0f}s)")
        expect(synced < 120, f"writing {count} links takes under two minutes ({synced:.0f}s)")
        wait_until(lambda: listed(local) >= count, 600, f"local lists all {count} links")

        def probed():
            """Returns how many bulk films local has probed."""
            return sum(1 for i in bulk_items(local) if (i.get("RunTimeTicks") or 0) > 0)
        # The label is built before the wait, so the count is reported after it.
        try:
            wait_until(lambda: probed() >= count, 900, "every link gets its media info through the proxy")
        finally:
            log(f"        {probed()} of {count} links have their media info")
        with_links_ms = normal_play_ms()
        expect(with_links_ms < max(baseline_ms * 3, 250), f"PlaybackInfo on a normal film is not slowed by {count} links ({baseline_ms:.0f} ms before, {with_links_ms:.0f} ms after)")
        memory_after = memory()
        expect(memory_after - memory_before < 400, f"local's memory grows by less than 400 MiB ({memory_before:.0f} -> {memory_after:.0f} MiB)")
        unexpected = plugin_errors("zooid-it-local", since)
        expect(not unexpected, f"nothing was logged as an unhandled error ({unexpected[:2]})")
    finally:
        configure_server(creds, a, "source-a", [])
        for title in titles:
            shutil.rmtree(os.path.join(STATE, "media", "source-a", "Movies", title), ignore_errors=True)
            shutil.rmtree(os.path.join(STATE, "media", "local", "Movies", title), ignore_errors=True)
        a.post("/Library/Refresh", None, expect=204)
        local.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: listed(a) == 0, 600, "source-a no longer lists the bulk films")
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24, MissingContentAction="Keep")
        run_task(local, "ZooidUpdateTables", timeout=900)


def scenario_link_embedded_subtitles(creds, apis):
    """An MKV with subtitles inside it, held as a link: the tracks are listed, text extracts through the link for a user who pressed play, for a player that sends no token while that play is live, and not for a user who did not press play, and a subtitle burns into a transcode."""
    a, local = apis["source-a"], apis["local"]
    lu = creds["servers"]["local"]["userId"]
    needle = f"Subbed {uuid.uuid4().hex[:6]}"
    title = f"{needle} (2024)"
    folder = make_film("source-a", title, seconds=12, size="320x240")
    with open(os.path.join(folder, "track.srt"), "w", encoding="utf-8") as f:
        f.write("1\n00:00:00,500 --> 00:00:10,000\nHello from inside the link\n")
    with open(os.path.join(folder, "track.ass"), "w", encoding="utf-8") as f:
        f.write("[Script Info]\nScriptType: v4.00+\n\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n"
                "Style: Default,Arial,20,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,1,0,2,10,10,10,1\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n"
                "Dialogue: 0,0:00:00.50,0:00:10.00,Default,,0,0,0,,Styled hello\n")
    ffmpeg(folder, "-i", f"/out/{title}.mp4", "-i", "/out/track.srt", "-i", "/out/track.ass", "-map", "0", "-map", "1", "-map", "2",
           "-c:v", "copy", "-c:a", "copy", "-c:s:0", "srt", "-c:s:1", "ass", "-metadata:s:s:0", "language=eng", "-metadata:s:s:1", "language=fre", f"/out/{title}.mkv")
    for leftover in (f"{title}.mp4", "track.srt", "track.ass"):
        os.remove(os.path.join(folder, leftover))
    local_folder = os.path.join(STATE, "media", "local", "Movies", title)
    wait_scans_idle(local)
    try:
        rescan_until(a, "Movie", needle, True, "source-a lists the MKV")
        configure_server(creds, a, "source-a", ["local"], {"local": "Pull"})
        set_linking(a, "local", True)
        configure_local(creds, local, ["source-a"], FullScanIntervalHours=0, MissingContentAction="Keep", IncludeCompanionFiles=True)
        set_storage(local, "source-a", "Movies", "Link")
        run_task(local, "ZooidUpdateTables")
        run_task(local, "ZooidDownloadContent")
        expect(os.path.exists(os.path.join(local_folder, f"{title}.strm")), "the MKV is held as a link")
        wait_until(lambda: find_item(local, "Movie", needle) is not None, 150, "local lists the linked MKV")
        item = find_item(local, "Movie", needle)
        wait_until(lambda: (local.get(f"/Items/{item['Id']}?userId={lu}").get("RunTimeTicks") or 0) > 0, 150, "the link is probed")
        status, body = local.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={lu}", {}, raw=True)
        source = json.loads(body)["MediaSources"][0]
        subs = [m for m in source.get("MediaStreams") or [] if m.get("Type") == "Subtitle"]
        expect(len(subs) == 2 and all(not m.get("IsExternal") for m in subs), f"both tracks inside the MKV are listed from the link ({[(m.get('Codec'), m.get('Language')) for m in subs]})")
        srt = next((m for m in subs if m.get("Language") == "eng"), subs[0] if subs else {})
        ass = next((m for m in subs if m.get("Language") == "fre"), subs[-1] if subs else {})
        status, _, text = http(local, "GET", f"/Videos/{item['Id']}/{source['Id']}/Subtitles/{srt.get('Index')}/Stream.vtt", timeout=120)
        expect(status == 200 and b"Hello from inside the link" in text, f"the text track extracts through the link ({status})")
        status, _, styled = http(local, "GET", f"/Videos/{item['Id']}/{source['Id']}/Subtitles/{ass.get('Index')}/Stream.ass", timeout=120)
        expect(status == 200 and b"Styled hello" in styled, f"the styled track extracts as it is ({status})")

        viewer = Api("local-viewer-subs", SERVERS["local"]["port"], "viewer-subs")
        _, auth = viewer.post("/Users/AuthenticateByName", {"Username": "viewer", "Pw": ""}, expect=200)
        viewer.token = auth["AccessToken"]
        status, _, _ = http(viewer, "GET", f"/Videos/{item['Id']}/{source['Id']}/Subtitles/{srt.get('Index')}/0/Stream.srt")
        expect(status == 403, f"a user who never pressed play cannot have the link read for subtitles ({status})")

        # Players such as webOS ask for a subtitle by its address alone, with no token.
        nobody = Api("local-nobody-subs", SERVERS["local"]["port"], "nobody-subs")
        status, _, text = http(nobody, "GET", f"/Videos/{item['Id']}/{source['Id']}/Subtitles/{srt.get('Index')}/Stream.vtt", timeout=120)
        expect(status == 200 and b"Hello from inside the link" in text, f"a request with no user reads the subtitle while a viewer is playing the link ({status})")
        status, _, _ = http(nobody, "GET", f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={source['Id']}")
        expect(status in (401, 403), f"a request with no user cannot read the video itself ({status})")

        query = (f"MediaSourceId={source['Id']}&VideoCodec=h264&AudioCodec=aac&VideoBitrate=200000&MaxWidth=320&SegmentContainer=ts"
                 f"&SubtitleStreamIndex={srt.get('Index')}&SubtitleMethod=Encode&PlaySessionId=it-subs-{uuid.uuid4().hex[:6]}")
        status, _, master = http(local, "GET", f"/Videos/{item['Id']}/master.m3u8?{query}")
        variant = next((l for l in master.decode(errors="ignore").splitlines() if l and not l.startswith("#")), None)
        status, _, playlist = http(local, "GET", f"/Videos/{item['Id']}/{variant}") if variant else (0, {}, b"")
        segment = next((l for l in playlist.decode(errors="ignore").splitlines() if l and not l.startswith("#")), None)
        status, _, ts = http(local, "GET", f"/Videos/{item['Id']}/{segment}", timeout=120) if segment else (0, {}, b"")
        expect(status == 200 and len(ts) > 188 and ts[0] == 0x47, f"a transcode with the subtitle burned in reads the link ({status}, {len(ts)} bytes)")
    finally:
        configure_server(creds, a, "source-a", [])
        shutil.rmtree(folder, ignore_errors=True)
        shutil.rmtree(local_folder, ignore_errors=True)
        rescan_until(a, "Movie", needle, False, "source-a no longer lists the MKV")
        local.post("/Library/Refresh", None, expect=204)
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24, MissingContentAction="Keep")
        run_task(local, "ZooidUpdateTables")

# --------------------------------------------------------------------------------------------------
# Connections
# --------------------------------------------------------------------------------------------------

def connected(api, creds, name):
    """Returns whether a server lists a pool server among its accepted connections."""
    return any(c["ServerId"] == creds["servers"][name]["zooidId"] for c in overview_of(api)["Connections"])


def disconnect(api, creds, name):
    """Disconnects a pool server on both sides, through the one that asks, and returns the status."""
    return api.call("POST", f"/Zooid/Connections/{creds['servers'][name]['zooidId']}/Disconnect")[0]


def pending(api, kind, server_id):
    """Returns the waiting rows of one kind from one server."""
    return [p for p in overview_of(api)["Pending"] if p["Kind"] == kind and p["ServerId"] == server_id]


def scenario_connections_join_introduce(creds, apis):
    """A join code that waits for the admin connects once accepted and the joiner asks again, a used code serves no one else, and an introduction connects two servers once both agree."""
    a, b, local = apis["source-a"], apis["source-b"], apis["local"]
    ida, idb, idl = (creds["servers"][n]["zooidId"] for n in ("source-a", "source-b", "local"))
    try:
        expect(disconnect(a, creds, "source-b") == 204, "source-a disconnects from source-b")
        expect(not connected(a, creds, "source-b") and not connected(b, creds, "source-a"), "neither side lists the other once one side disconnects")
        expect(disconnect(b, creds, "source-a") == 404, "source-b has nothing left to disconnect")

        # A code made to wait: the join is held until source-a's admin accepts it.
        joined = join(apis, "source-a", "source-b", accept_on_use=False)
        expect(joined["Status"] == 202 and "accept" in joined["Message"], f"a join on a code that waits says so ({joined})")
        held = pending(a, "Join", idb)
        expect(len(held) == 1 and held[0]["Fingerprint"] == overview_of(b)["Fingerprint"], "source-a holds the join with source-b's fingerprint")
        expect(not connected(a, creds, "source-b") and not connected(b, creds, "source-a"), "nothing connects before the admin accepts")
        _, accepted = a.post(f"/Zooid/Connections/Pending/Join/{idb}/Accept", None, expect=200)
        expect(accepted["Status"] == 200 and not pending(a, "Join", idb), f"accepting clears the held join ({accepted})")
        code = joined["Code"]
        expect(any(o["ServerId"] == ida for o in overview_of(b)["Outgoing"]), "source-b keeps the join waiting, so it can ask again")
        _, again = b.post(f"/Zooid/Connections/Outgoing/{ida}/Retry", None, expect=200)
        expect(again["Status"] == 200, f"asking again once accepted connects ({again})")
        expect(connected(a, creds, "source-b") and connected(b, creds, "source-a"), "both sides list each other")
        rows = {c["ServerId"]: c for c in overview_of(a)["Connections"]}
        expect(rows.get(idb, {}).get("Fingerprint") == overview_of(b)["Fingerprint"], "source-a shows source-b's own fingerprint")
        _, reused = local.post("/Zooid/Connections/Join", {"Code": code, "AllowPrivateNetwork": True}, expect=200)
        expect(reused["Status"] != 200, f"a code another server used is refused ({reused})")

        # An introduction: local knows both and introduces them.
        disconnect(a, creds, "source-b")
        _, introduced = local.post("/Zooid/Connections/Introduce", {"ServerId": ida, "ToServerId": idb}, expect=200)
        expect(introduced["Status"] == 200 and "asked first" in introduced["Message"], f"the introduction waits for source-a ({introduced})")
        asked = pending(a, "IntroduceAsk", idb)
        expect(len(asked) == 1 and asked[0]["IntroducerId"] == idl and asked[0]["IntroducerName"] == "local", "source-a holds the ask, naming local as the introducer")
        _, agreed = a.post(f"/Zooid/Connections/Pending/IntroduceAsk/{idb}/Accept?introducerId={idl}", None, expect=200)
        expect(agreed["Status"] == 200, f"source-a agrees ({agreed})")
        wait_until(lambda: len(pending(b, "Introduction", ida)) == 1, 30, "source-b holds the introduction from source-a")
        expect(not connected(a, creds, "source-b") and not connected(b, creds, "source-a"), "nothing connects before source-b agrees")
        _, taken = b.post(f"/Zooid/Connections/Pending/Introduction/{ida}/Accept", None, expect=200)
        expect(taken["Status"] == 200, f"source-b accepts the introduction ({taken})")
        expect(connected(a, creds, "source-b") and connected(b, creds, "source-a"), "the introduction connected both sides")
        key = entry_of(plugin_config(b), creds, "source-a")["Key"]
        _, checked = b.post("/Zooid/Hints/CheckPeer", {"ServerKey": key, "Mode": "Pull"}, expect=200)
        expect(checked["Reachable"] and checked["HasPlugin"], f"a signed call from source-b to source-a passes ({checked})")
    finally:
        connect_pool(creds, apis, POOL_NAMES)


def scenario_connections_disconnect(creds, apis):
    """A disconnect ends the connection on both sides, keeps the copies it made, and a new join settles the copies again without a download."""
    local, a = apis["local"], apis["source-a"]
    pool_seed(creds, apis)
    copy = os.path.join(STATE, "media", "local", "Movies", "Only A (2021)", "Only A (2021).mp4")
    try:
        configure_local(creds, local, ["source-a", "source-b"])
        run_task(local, "ZooidContent")
        before = os.path.getmtime(copy) if os.path.exists(copy) else 0
        expect(before > 0, "local holds its copy of Only A")
        expect(disconnect(local, creds, "source-a") == 204, "local disconnects from source-a")
        expect(not connected(local, creds, "source-a") and entry_of(plugin_config(local), creds, "source-a") is None, "local no longer keeps source-a")
        expect(not connected(a, creds, "local") and entry_of(plugin_config(a), creds, "local") is None, "source-a no longer lists local once local disconnects")
        expect(disconnect(local, creds, "source-a") == 404, "disconnecting again finds nothing")
        # Source-b's films are left out, so its copy of the shared film does not take the place of source-a's.
        configure_local(creds, local, ["source-b"], MissingContentAction="Delete")
        config = plugin_config(local)
        entry_of(config, creds, "source-b")["LibraryMappings"] = [m for m in entry_of(config, creds, "source-b")["LibraryMappings"] if m["SourceLibraryName"] != "Movies"]
        save_plugin_config(local, config)
        run_task(local, "ZooidContent")
        expect(os.path.exists(copy), "a Sync content run with Removed files set to Delete keeps the copies from the cut connection")
    finally:
        reset_connections(creds, a, "source-a")
        joined = join(apis, "local", "source-a")
        expect(joined["Status"] == 200, f"a new join connects the two again ({joined['Message']})")
        connect_pool(creds, apis, POOL_NAMES)
    configure_local(creds, local, ["source-a", "source-b"])
    run_task(local, "ZooidContent")
    row = content_rows(local).get("Only A (2021).mp4") or {}
    expect(row.get("Status") == "Synced" and row.get("ServerName") == "source-a", f"after the new join the copy is settled with source-a again ({row.get('Status')}, {row.get('ServerName')})")
    expect(os.path.exists(copy) and os.path.getmtime(copy) == before, "and it was not downloaded again")


# --------------------------------------------------------------------------------------------------
# Placement, hand deletions, and versions
# --------------------------------------------------------------------------------------------------

def add_library(api, name, kind, paths):
    """Adds a library over the given paths, unless one by that name exists, and returns its ID."""
    found = next((f for f in api.get("/Library/VirtualFolders") if f["Name"] == name), None)
    if found is None:
        options = json.loads(json.dumps(LIBRARY_OPTIONS))
        options["LibraryOptions"]["TypeOptions"] = [{"Type": t, "MetadataFetchers": [], "MetadataFetcherOrder": [], "ImageFetchers": [], "ImageFetcherOrder": []} for t in ("Movie", "Series", "Season", "Episode")]
        query = "&".join("paths=" + urllib.parse.quote(p, safe="") for p in paths)
        api.post(f"/Library/VirtualFolders?name={name}&collectionType={kind}&refreshLibrary=false&{query}", options, expect=204)
        found = next(f for f in api.get("/Library/VirtualFolders") if f["Name"] == name)
    return found["ItemId"]


def add_library_path(api, name, path):
    """Adds one more folder to an existing library, without a scan."""
    api.post("/Library/VirtualFolders/Paths?refreshLibrary=false", {"Name": name, "PathInfo": {"Path": path}}, expect=204)


def offer(creds, api, peer, library_id):
    """Offers one more library of a server to a connection."""
    config = plugin_config(api)
    entry = entry_of(config, creds, peer)
    entry["OfferDefaultLibraries"] = False
    entry["OfferedLibraryIds"].append(library_id)
    save_plugin_config(api, config)


def remove_library(api, name):
    """Removes a library once the server is not scanning."""
    wait_scans_idle(api)
    api.call("DELETE", f"/Library/VirtualFolders?name={name}&refreshLibrary=false", raw=True)


def fullness(path):
    """Returns how full the disk under a path in local is, from 0 to 1."""
    out = run(["docker", "exec", "zooid-it-local", "df", "-k", path], capture=True, check=False).stdout.splitlines()[-1].split()
    total, used = int(out[1]), int(out[2])
    return used / total if total else 1.0


def scenario_content_split_mapping(creds, apis):
    """A mapping split over two disks places each new title folder on the least full disk, and a new episode joins its show on the disk the show is on."""
    local, b = apis["local"], apis["source-b"]
    tag = uuid.uuid4().hex[:6]
    one, two = f"Split One {tag} (2024)", f"Split Two {tag} (2024)"
    source_root = os.path.join(STATE, "media", "source-b", "SplitSrc")
    first, second = "/media-tiny/Split", "/media-tiny2/Split"

    def episode(show, number):
        """Writes one episode of a show on source-b."""
        season = os.path.join(source_root, show, "Season 01")
        os.makedirs(season, exist_ok=True)
        ffmpeg(season, "-f", "lavfi", "-i", "testsrc=duration=2:size=64x48:rate=10", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
               "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{show} - S01E0{number} - Part {number}.mp4")

    def on(root, show):
        """Returns the episodes of a show local holds under one of the split paths."""
        out = run(["docker", "exec", "zooid-it-local", "sh", "-c", f"ls '{root}/{show}/Season 01' 2>/dev/null"], capture=True, check=False).stdout
        return sorted(f for f in out.split("\n") if f.endswith(".mp4"))

    def listed():
        """Returns the episodes source-b lists for the tag."""
        return [i for i in b.get("/Items?IncludeItemTypes=Episode&Recursive=true&Fields=Path")["Items"] if tag in (i.get("Path") or "")]

    def empty_disks():
        """Empties both small disks and makes the split paths."""
        run(["docker", "exec", "zooid-it-local", "sh", "-c", "rm -rf /media-tiny/* /media-tiny2/* && mkdir -p /media-tiny/Split /media-tiny2/Split"], check=False)

    try:
        for api in (local, b):
            wait_scans_idle(api)
        empty_disks()
        episode(one, 1)
        episode(one, 2)
        source_library = add_library(b, "SplitSrc", "tvshows", ["/media/SplitSrc"])
        local_library = add_library(local, "Split", "tvshows", [first, second])
        offer(creds, b, "local", source_library)
        b.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len(listed()) == 2, 150, "source-b lists the first show's two episodes")
        configure_local(creds, local, ["source-b"], FullScanIntervalHours=0)
        config = plugin_config(local)
        entry_of(config, creds, "source-b")["LibraryMappings"] = [{
            "SourceLibraryId": source_library, "SourceLibraryName": "SplitSrc", "SourceRootPath": "/media/SplitSrc",
            "LocalLibraryId": local_library, "LocalLibraryName": "Split", "LocalRootPath": first,
            "SplitRootPaths": [second], "SplitRule": "Balanced",
            "IsEnabled": True, "FilterMode": "AllowAll", "FilteredItems": []}]
        save_plugin_config(local, config)
        run_task(local, "ZooidContent")
        expect(len(on(first, one)) == 2 and not on(second, one), f"with both disks as empty, the first show goes whole to the first path ({on(first, one)}, {on(second, one)})")

        # The first disk is filled past the second, so the next new title goes to the second.
        run(["docker", "exec", "zooid-it-local", "dd", "if=/dev/zero", "of=/media-tiny/pad", "bs=1M", "count=32"], capture=True, check=False)
        expect(fullness("/media-tiny") > fullness("/media-tiny2"), f"the first disk is now the fuller one ({fullness('/media-tiny'):.2f} against {fullness('/media-tiny2'):.2f})")
        episode(one, 3)
        episode(two, 1)
        episode(two, 2)
        b.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len(listed()) == 5, 150, "source-b lists the new episodes")
        run_task(local, "ZooidContent")
        expect(len(on(second, two)) == 2 and not on(first, two), f"a new show goes to the path that is now least full ({on(second, two)}, {on(first, two)})")
        expect(len(on(first, one)) == 3 and not on(second, one), f"a new episode joins its show on the path it is on ({on(first, one)}, {on(second, one)})")
    finally:
        shutil.rmtree(source_root, ignore_errors=True)
        remove_library(b, "SplitSrc")
        remove_library(local, "Split")
        run(["docker", "exec", "zooid-it-local", "sh", "-c", "rm -rf /media-tiny/* /media-tiny2/*"], check=False)
        reset_connections(creds, b, "source-b")
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24)


def scenario_content_books(creds, apis):
    """A Books library syncs: an audiobook and an ebook on source-b are copied into a Books library here, and Jellyfin lists them as an audiobook and a book."""
    local, b = apis["local"], apis["source-b"]
    tag = uuid.uuid4().hex[:6]
    author, audio_title, ebook_title = f"Author {tag}", f"Listening {tag} (2024)", f"Reading {tag} (2024)"
    source_root = os.path.join(STATE, "media", "source-b", "BooksSrc")
    here_root = os.path.join(STATE, "media", "local", "BooksHere")

    def listed(api, kinds):
        """Returns the items of the given kinds a server lists for the tag."""
        return [i for i in api.get(f"/Items?IncludeItemTypes={kinds}&Recursive=true&Fields=Path")["Items"] if tag in (i.get("Path") or "")]

    try:
        for api in (local, b):
            wait_scans_idle(api)
        audio_folder = os.path.join(source_root, author, audio_title)
        ffmpeg(audio_folder, "-f", "lavfi", "-i", "sine=frequency=440:duration=3", "-c:a", "aac", "-f", "mp4", f"/out/{audio_title}.m4b")
        ebook_folder = os.path.join(source_root, author, ebook_title)
        os.makedirs(ebook_folder, exist_ok=True)
        import zipfile
        with zipfile.ZipFile(os.path.join(ebook_folder, f"{ebook_title}.epub"), "w") as book:
            book.writestr(zipfile.ZipInfo("mimetype"), "application/epub+zip")
            book.writestr("META-INF/container.xml", '<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles/></container>')
        os.makedirs(here_root, exist_ok=True)
        source_library = add_library(b, "BooksSrc", "books", ["/media/BooksSrc"])
        local_library = add_library(local, "BooksHere", "books", ["/media/BooksHere"])
        offer(creds, b, "local", source_library)
        b.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len(listed(b, "AudioBook")) == 1 and len(listed(b, "Book")) == 1, 150, "source-b lists the audiobook and the ebook")
        configure_local(creds, local, ["source-b"], FullScanIntervalHours=0)
        config = plugin_config(local)
        entry_of(config, creds, "source-b")["LibraryMappings"] = [{
            "SourceLibraryId": source_library, "SourceLibraryName": "BooksSrc", "SourceRootPath": "/media/BooksSrc",
            "LocalLibraryId": local_library, "LocalLibraryName": "BooksHere", "LocalRootPath": "/media/BooksHere",
            "IsEnabled": True, "FilterMode": "AllowAll", "FilteredItems": []}]
        save_plugin_config(local, config)
        run_task(local, "ZooidContent", timeout=600)

        copied_audio = os.path.join(here_root, author, audio_title, f"{audio_title}.m4b")
        copied_ebook = os.path.join(here_root, author, ebook_title, f"{ebook_title}.epub")
        expect(os.path.exists(copied_audio) and os.path.getsize(copied_audio) == os.path.getsize(os.path.join(audio_folder, f"{audio_title}.m4b")),
               "the audiobook is copied whole into the Books library here")
        expect(os.path.exists(copied_ebook) and os.path.getsize(copied_ebook) == os.path.getsize(os.path.join(ebook_folder, f"{ebook_title}.epub")),
               "the ebook is copied whole into the Books library here")
        rows = [r for r in all_rows(local) if tag in (r.get("SourcePath") or "")]
        expect(len(rows) == 2 and all(r.get("Status") == "Synced" for r in rows), f"both books show as synced ({[(r.get('SourcePath'), r.get('Status')) for r in rows]})")
        local.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len(listed(local, "AudioBook")) == 1 and len(listed(local, "Book")) == 1, 150, "Jellyfin here lists the copies as an audiobook and a book")
    finally:
        shutil.rmtree(source_root, ignore_errors=True)
        shutil.rmtree(here_root, ignore_errors=True)
        remove_library(b, "BooksSrc")
        remove_library(local, "BooksHere")
        reset_connections(creds, b, "source-b")
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24)


def scenario_content_source_folders(creds, apis):
    """A mapping copies the films of every folder of a library on the source into one folder here, leaves a folder picked out alone, and takes a folder the source adds later."""
    local, b = apis["local"], apis["source-b"]
    tag = uuid.uuid4().hex[:6]
    first, second, third = f"Folder A {tag} (2024)", f"Folder B {tag} (2024)", f"Folder Late {tag} (2024)"
    added = f"Folder Added {tag} (2024)"
    roots = {name: os.path.join(STATE, "media", "source-b", name) for name in ("TwoA", "TwoB", "TwoC")}
    here = os.path.join(STATE, "media", "local", "TwoHere")

    def film(root, title):
        """Writes a short film in one of source-b's folders."""
        folder = os.path.join(roots[root], title)
        os.makedirs(folder, exist_ok=True)
        ffmpeg(folder, "-f", "lavfi", "-i", "testsrc=duration=2:size=64x48:rate=10", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono",
               "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", f"/out/{title}.mp4")

    def copied(title):
        """Says whether local holds a film's copy in its one folder."""
        return os.path.exists(os.path.join(here, title, f"{title}.mp4"))

    def listed():
        """Returns the films source-b lists for the tag."""
        return [i for i in b.get("/Items?IncludeItemTypes=Movie&Recursive=true&Fields=Path")["Items"] if tag in (i.get("Path") or "")]

    try:
        for api in (local, b):
            wait_scans_idle(api)
        os.makedirs(here, exist_ok=True)
        film("TwoA", first)
        film("TwoB", second)
        source_library = add_library(b, "TwoSrc", "movies", ["/media/TwoA", "/media/TwoB"])
        local_library = add_library(local, "TwoHere", "movies", ["/media/TwoHere"])
        offer(creds, b, "local", source_library)
        b.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len(listed()) == 2, 150, "source-b lists a film in each of the library's two folders")
        configure_local(creds, local, ["source-b"], FullScanIntervalHours=0)

        def mapping(excluded):
            """Maps source-b's two-folder library onto the one folder here, as the editor saves it, leaving out the given folders."""
            config = plugin_config(local)
            entry_of(config, creds, "source-b")["LibraryMappings"] = [{
                "SourceLibraryId": source_library, "SourceLibraryName": "TwoSrc", "SourceRootPath": "/media/TwoA",
                "SourceFolders": ["/media/TwoA", "/media/TwoB"], "ExcludedSourceFolders": excluded or None,
                "LocalLibraryId": local_library, "LocalLibraryName": "TwoHere", "LocalRootPath": "/media/TwoHere",
                "IsEnabled": True, "FilterMode": "AllowAll", "FilteredItems": []}]
            save_plugin_config(local, config)

        def stored():
            """Returns the mapping as local stores it."""
            return entry_of(plugin_config(local), creds, "source-b")["LibraryMappings"][0]

        mapping([])
        kept = stored()
        expect(kept.get("SourceFolders") == ["/media/TwoA", "/media/TwoB"] and not kept.get("ExcludedSourceFolders") and kept.get("SourceRootPath") == "/media/TwoA",
               f"the mapping keeps both folders and leaves none out, the first as its main one ({kept.get('SourceFolders')}, {kept.get('ExcludedSourceFolders')}, {kept.get('SourceRootPath')})")
        run_task(local, "ZooidContent")
        expect(copied(first) and copied(second), f"a film from each of their folders lands in the one folder here ({copied(first)}, {copied(second)})")

        # Picking the second folder out leaves a film added there later alone.
        mapping(["/media/TwoB"])
        film("TwoB", third)
        b.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len(listed()) == 3, 150, "source-b lists the film added later to its second folder")
        run_task(local, "ZooidContent")
        expect(not copied(third), "a film in a folder the mapping leaves out is not copied")

        # A folder added to the source library after the mapping was saved is taken by the next scan.
        film("TwoC", added)
        add_library_path(b, "TwoSrc", "/media/TwoC")
        b.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: len(listed()) == 4, 150, "source-b lists the film in the folder added to its library")
        run_task(local, "ZooidContent")
        learned = stored()
        expect(learned.get("SourceFolders") == ["/media/TwoA", "/media/TwoB", "/media/TwoC"] and learned.get("ExcludedSourceFolders") == ["/media/TwoB"],
               f"the scan stores the folder the source added and keeps the second folder left out ({learned.get('SourceFolders')}, {learned.get('ExcludedSourceFolders')})")
        expect(copied(added), "a film in a folder added to the source library after the mapping was saved is copied")
        expect(not copied(third), "a film in the folder left out stays out")
    finally:
        for root in roots.values():
            shutil.rmtree(root, ignore_errors=True)
        shutil.rmtree(here, ignore_errors=True)
        remove_library(b, "TwoSrc")
        remove_library(local, "TwoHere")
        reset_connections(creds, b, "source-b")
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24)


def scenario_content_hand_deletion(creds, apis):
    """A title deleted here by hand stays away after the next Sync content, with the reason on its row."""
    local, b = apis["local"], apis["source-b"]
    needle = f"By Hand {uuid.uuid4().hex[:6]}"
    title = f"{needle} (2024)"
    source = os.path.join(STATE, "media", "source-b", "Movies", title)
    copy = os.path.join(STATE, "media", "local", "Movies", title)
    try:
        wait_scans_idle(local)
        make_film("source-b", title)
        rescan_until(b, "Movie", needle, True, "source-b lists the film")
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=0)
        run_task(local, "ZooidContent")
        expect(os.path.exists(os.path.join(copy, f"{title}.mp4")), "local copied the film")
        rescan_until(local, "Movie", needle, True, "local lists the copy")

        shutil.rmtree(copy)
        rescan_until(local, "Movie", needle, False, "local's library no longer lists the film deleted by hand")
        run_task(local, "ZooidContent")
        run_task(local, "ZooidContent")
        expect(not os.path.exists(copy), "two Sync content runs do not bring the title back")
        row = content_rows(local).get(f"{title}.mp4") or {}
        expect(row.get("Status") == "Ignored" and "by hand" in (row.get("ErrorMessage") or row.get("Reason") or ""),
               f"its row is Ignored and says it was deleted by hand ({row.get('Status')}: {row.get('ErrorMessage') or row.get('Reason')})")
    finally:
        shutil.rmtree(source, ignore_errors=True)
        shutil.rmtree(copy, ignore_errors=True)
        rescan_until(b, "Movie", needle, False, "source-b no longer lists the film")
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24)


def scenario_content_version_rule(creds, apis):
    """Two servers offer one title for the same place: Highest quality takes the higher resolution over the higher rank, and the copy held stays when the rule changes."""
    local, a, b = apis["local"], apis["source-a"], apis["source-b"]
    needle = f"Two Offers {uuid.uuid4().hex[:6]}"
    title = f"{needle} (2024)"
    folders = [os.path.join(STATE, "media", n, "Movies", title) for n in ("source-a", "source-b", "local")]

    def set_rule(rule):
        """Sets the version rule of local's Movies mappings."""
        config = plugin_config(local)
        for entry in config["Servers"]:
            for mapping in entry.get("LibraryMappings") or []:
                if mapping["SourceLibraryName"] == "Movies":
                    mapping["VersionRule"] = rule
        save_plugin_config(local, config)

    try:
        wait_scans_idle(local)
        make_film("source-a", title, size="64x48")
        make_film("source-b", title, size="320x240")
        rescan_until(a, "Movie", needle, True, "source-a lists its small version")
        rescan_until(b, "Movie", needle, True, "source-b lists its large version")
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=0)
        run_task(local, "ZooidUpdateTables")
        row = content_rows(local).get(f"{title}.mp4") or {}
        expect(row.get("ServerName") == "source-b", f"the higher resolution wins over the higher ranked server ({row.get('ServerName')})")
        run_task(local, "ZooidDownloadContent")
        held = os.path.join(folders[2], f"{title}.mp4")
        expect(os.path.exists(held) and os.path.getsize(held) == os.path.getsize(os.path.join(folders[1], f"{title}.mp4")), "local holds source-b's file")
        set_rule("Smallest")
        run_task(local, "ZooidUpdateTables")
        row = content_rows(local).get(f"{title}.mp4") or {}
        expect(row.get("ServerName") == "source-b" and row.get("Status") == "Synced", f"a copy that just arrived stays when the rule would pick another ({row.get('ServerName')}, {row.get('Status')})")
    finally:
        for folder in folders:
            shutil.rmtree(folder, ignore_errors=True)
        rescan_until(a, "Movie", needle, False, "source-a no longer lists the film")
        rescan_until(b, "Movie", needle, False, "source-b no longer lists the film")
        configure_local(creds, local, ["source-a", "source-b"], FullScanIntervalHours=24)


def history_films(creds, local, a):
    """Turns history sync on for local and source-a, and returns two films both hold, each as its ID on source-a and here."""
    configure_local(creds, local, ["source-a"], EnableHistorySync=True)
    configure_server(creds, a, "source-a", [], EnableHistorySync=True)
    run_task(local, "ZooidUpdateTables")
    run_task(local, "ZooidDownloadContent")
    wait_scans_idle(local)
    theirs, mine = ({i["Path"]: i["Id"] for i in api.get("/Items?IncludeItemTypes=Movie&Recursive=true&Fields=Path")["Items"]} for api in (a, local))
    shared = sorted(set(theirs) & set(mine))
    assert len(shared) >= 2, f"history needs two films on both servers, found {len(shared)}"
    return [(theirs[p], mine[p]) for p in shared[:2]]


def scenario_history_needs_sync(creds, apis, here, there):
    """History stays put, live and by the task, until both sides are Sync, and then all of it syncs."""
    local, a = apis["local"], apis["source-a"]
    made = []
    try:
        (one_a, one_l), (two_a, two_l) = history_films(creds, local, a)
        for api, name in ((a, "alice"), (local, "bob")):
            made.append((api, api.post("/Users/New", {"Name": f"{name}-{uuid.uuid4().hex[:6]}", "Password": uuid.uuid4().hex}, expect=200)[1]["Id"]))
        alice, bob = made[0][1], made[1][1]
        set_entry(a, "local", Mode=there, HistoryUserIds=[alice])
        set_entry(local, "source-a", Mode=here, HistoryMatches=[{"SourceUserId": alice, "SourceUserName": "alice", "LocalUserId": bob}])
        peer = creds["servers"]["source-a"]["zooidId"]
        expect((local.get(f"/Zooid/Sync/History/Users/{peer}") == []) == (there != "Sync"), "source-a names the offered user only while it is set to Sync")

        a.post(f"/UserItems/{one_a}/UserData?userId={alice}", {"Played": True, "PlayCount": 2}, expect=200)
        local.post(f"/UserItems/{two_l}/UserData?userId={bob}", {"Played": True, "PlayCount": 3}, expect=200)
        time.sleep(10)
        failure = ""
        try:
            run_task(local, "ZooidHistory")
        except AssertionError as ex:
            failure = str(ex)
        expect(("History could not be synced" in failure) == (here == "Sync"), f"the task fails only while this side is set to Sync ({failure or 'it passed'})")
        expect(not user_data(local, bob, one_l)["Played"], "nothing watched there reaches this server, live or by the task")
        expect(not user_data(a, alice, two_a)["Played"], "nothing watched here reaches that server, live or by the task")
        status = local.get("/Zooid/Sync/History/Status")
        expect("Sync" in (status["Matches"][0].get("Problem") or "") and status["Errored"] == (1 if here == "Sync" else 0), f"the History page says why ({status['Matches'][0].get('Problem')})")

        set_entry(a, "local", Mode="Sync")
        set_entry(local, "source-a", Mode="Sync")
        if here == "Sync":
            run_task(local, "ZooidHistory")
        wait_until(lambda: user_data(local, bob, one_l)["Played"] and user_data(a, alice, two_a)["Played"], 60,
                   "once both sides are Sync, what came before is carried both ways")
        expect(local.get("/Zooid/Sync/History/Status")["Matches"][0].get("Problem") is None, "and the History page shows no problem")
    finally:
        for api, user_id in made:
            api.call("DELETE", f"/Users/{user_id}")
        reset_connections(creds, a, "source-a")
        configure_local(creds, local, ["source-a", "source-b"])


def scenario_history(creds, apis):
    """A user source-a offers and local matches keeps one history on both servers, live and by the task, while every other user stays private and untouched."""
    local, a = apis["local"], apis["source-a"]
    made = []

    def user(api, name):
        """Adds a user and returns its id."""
        user_id = api.post("/Users/New", {"Name": f"{name}-{tag}", "Password": uuid.uuid4().hex}, expect=200)[1]["Id"]
        made.append((api, user_id))
        return user_id

    def mark(api, user_id, item, **data):
        """Sets a user's data for an item."""
        api.post(f"/UserItems/{item}/UserData?userId={user_id}", data, expect=200)

    def sync_fails():
        """Runs the history task, which ends as failed while a match cannot sync."""
        try:
            run_task(local, "ZooidHistory")
            expect(False, "the task shows as failed while a match cannot sync")
        except AssertionError as ex:
            expect("History could not be synced" in str(ex), "the task shows as failed while a match cannot sync")

    def matched(user_id, name, to):
        """Returns one match of a user on source-a with one here."""
        return {"SourceUserId": user_id, "SourceUserName": name, "LocalUserId": to}

    tag = uuid.uuid4().hex[:6]
    try:
        (one_a, one_l), (two_a, two_l) = history_films(creds, local, a)
        set_entry(local, "source-a", Mode="Sync")
        set_entry(a, "local", Mode="Sync")
        alice, private = user(a, "alice"), user(a, "private")
        bob, other = user(local, "bob"), user(local, "other")
        peer = creds["servers"]["source-a"]["zooidId"]

        expect(local.get(f"/Zooid/Sync/History/Users/{peer}") == [], "nobody is offered until an admin offers them")
        set_entry(a, "local", HistoryUserIds=[alice])
        offered = local.get(f"/Zooid/Sync/History/Users/{peer}")
        expect([u["Name"] for u in offered] == [f"alice-{tag}"], f"local sees only the offered user ({offered})")

        # History from before the match, on both sides, and on a user nobody picked.
        mark(a, alice, one_a, Played=True, PlayCount=1, LastPlayedDate="2026-01-02T03:04:05Z")
        mark(local, bob, two_l, PlaybackPositionTicks=7000000, Played=False)
        mark(a, private, two_a, Played=True, PlayCount=3)
        set_entry(local, "source-a", HistoryMatches=[matched(alice, "alice", bob)])
        run_task(local, "ZooidHistory")
        expect(user_data(local, bob, one_l)["Played"], "the first sync brings a watched film here")
        expect(user_data(a, alice, two_a)["PlaybackPositionTicks"] == 7000000, "and the resume position there")
        expect(not user_data(a, private, one_a)["Played"] and not user_data(local, other, one_l)["Played"], "users nobody picked are untouched")

        # Live, both ways, unwatching included.
        assert user_data(local, bob, one_l)["Played"], "the live checks need the first sync"
        mark(a, alice, one_a, Played=False, PlayCount=0, PlaybackPositionTicks=0)
        wait_until(lambda: not user_data(local, bob, one_l)["Played"], 60, "a film marked unwatched there is unwatched here within a minute")
        mark(local, bob, one_l, Played=True, PlayCount=4)
        wait_until(lambda: user_data(a, alice, one_a)["Played"], 60, "a film watched here is watched there within a minute")
        expect(user_data(a, alice, one_a)["PlayCount"] == 4, "with its play count")
        mark(local, bob, one_l, Played=True, PlayCount=4, IsFavorite=True)
        mark(local, bob, two_l, PlaybackPositionTicks=9000000, Played=False)
        wait_until(lambda: user_data(a, alice, two_a)["PlaybackPositionTicks"] == 9000000, 60, "a later resume position arrives")
        expect(not user_data(a, alice, one_a)["IsFavorite"], "a favorite stays here while favorites are not synced")
        rows = local.get("/Zooid/Sync/History/Items?take=200")
        expect(rows["TotalCount"] >= 2 and all(r["UserName"] == f"bob-{tag}" for r in rows["Items"]), f"the History page lists only the matched user ({rows['TotalCount']})")
        expect(a.get("/Zooid/Sync/History/Items")["TotalCount"] == 0, "the offering server lists nothing about who was matched")

        # A match with someone who is not offered, and an offer taken back.
        set_entry(local, "source-a", HistoryMatches=[matched(private, "private", other)])
        sync_fails()
        expect(not user_data(local, other, two_l)["Played"], "a user who is not offered gives nothing, even by id")
        expect(local.get("/Zooid/Sync/History/Status")["Errored"] == 1, "and the match shows as failed")
        set_entry(local, "source-a", HistoryMatches=[matched(alice, "alice", bob)])
        run_task(local, "ZooidHistory")
        set_entry(a, "local", HistoryUserIds=[])
        mark(a, alice, two_a, Played=True, PlayCount=1, PlaybackPositionTicks=0)
        sync_fails()
        expect(not user_data(local, bob, two_l)["Played"], "a user no longer offered stops syncing")

        restart_container("local", local)
        expect(entry_of(plugin_config(local), creds, "source-a")["HistoryMatches"][0]["LocalUserId"] == bob, "the match survives a restart")
    finally:
        for api, user_id in made:
            api.call("DELETE", f"/Users/{user_id}")
        reset_connections(creds, a, "source-a")
        configure_local(creds, local, ["source-a", "source-b"])


def add_image_subtitle(folder, name):
    """Adds a Blu-ray subtitle to a film, one white bar from second 0.5 to 1.5. ffmpeg cannot make one, so it is written here."""
    def part(at, kind, body):
        return b"PG" + struct.pack(">IIBH", int(at * 90000), 0, kind, len(body)) + body

    row = bytes([0, 0x80 | 40, 1, 0, 0])
    window = part(0.5, 0x17, struct.pack(">BBHHHH", 1, 0, 8, 8, 40, 8))
    shown = part(0.5, 0x16, struct.pack(">HHBHBBBBHBBHH", 64, 64, 0x10, 0, 0x80, 0, 0, 1, 0, 0, 0, 8, 8)) + window \
        + part(0.5, 0x14, bytes([0, 0, 1, 235, 128, 128, 255])) + part(0.5, 0x15, struct.pack(">HBB", 0, 0, 0xC0) + (len(row) * 8 + 4).to_bytes(3, "big") + struct.pack(">HH", 40, 8) + row * 8) + part(0.5, 0x80, b"")
    gone = part(1.5, 0x16, struct.pack(">HHBHBBBB", 64, 64, 0x10, 1, 0, 0, 0, 0)) + part(1.5, 0x17, struct.pack(">BBHHHH", 1, 0, 8, 8, 40, 8)) + part(1.5, 0x80, b"")
    with open(os.path.join(folder, "image.sup"), "wb") as f:
        f.write(shown + gone)
    ffmpeg(folder, "-i", f"/out/{name}", "-i", "/out/image.sup", "-map", "0", "-map", "1", "-c", "copy", "/out/with-image.mkv")
    os.remove(os.path.join(folder, "image.sup"))
    os.replace(os.path.join(folder, "with-image.mkv"), os.path.join(folder, name))


def video_profile(name):
    """Returns the settings of a video profile the scenarios use. Each is for MP4 alone, and Original takes everything as it is."""
    containers, video, audio, hdr = {
        "Original": ([], [], [], []),
        "Compatible": (["Mp4"], ["Avc"], ["Aac", "Mp3"], ["Sdr"]),
        "Modern": (["Mp4"], ["Hevc", "Avc"], ["Ac3", "Aac", "Mp3", "Eac3"], ["Sdr", "Hdr10", "Hlg"]),
        "Advanced": (["Mp4"], ["Av1", "Hevc", "Avc"], ["Eac3", "Ac3", "Aac", "Mp3", "Opus", "Flac"], []),
    }[name]
    return {"ConversionContainers": containers, "ConversionContainer": "Mp4", "ConversionVideoCodecs": video, "ConversionVideoCodec": (video or ["Hevc"])[0],
            "ConversionAudioCodecs": audio, "ConversionAudioCodec": (audio or ["Aac"])[0], "ConversionHdr": hdr}


class ConvertedFilm:
    """A film on source-a, in an MKV unless told otherwise, that local copies converted, for one scenario. Local is the server in the middle, and source-b a third one."""

    ROOTS = ("source-a", "local", "source-b")

    def __init__(self, creds, apis, profile="Compatible", codec="libx264", seconds=2, needle=None, encode=(), extension="mkv", sound="aac", image=False):
        """Initializes the film's title and the profile local asks for. A film with sound of its own has it twice, the second time in DTS."""
        self.sound, self.image = sound, image
        self.creds, self.apis = creds, apis
        self.a, self.local, self.b = (apis[n] for n in self.ROOTS)
        self.needle = needle or f"Convert {uuid.uuid4().hex[:6]}"
        self.title = f"{self.needle} (2024)"
        self.profile, self.codec, self.seconds, self.encode, self.extension = profile, codec, seconds, encode, extension

    def folder(self, server):
        """Returns the film's folder on a server. Source-b copies into a folder of its own, since its media is read only."""
        return os.path.join(STATE, "media", "source-b-copies", self.title) if server == "source-b" else os.path.join(STATE, "media", server, "Movies", self.title)

    def files(self, server):
        """Returns the film's video files on a server, each with its size, file number, and time, so a file written again shows."""
        folder = self.folder(server)
        if not os.path.isdir(folder):
            return {}
        found = {}
        for name in os.listdir(folder):
            if name.endswith((".mkv", ".mp4")):
                info = os.stat(os.path.join(folder, name))
                found[name] = (info.st_size, info.st_ino, info.st_mtime_ns)
        return found

    def make(self, seconds=None, size="64x64"):
        """Writes the film on source-a."""
        os.makedirs(self.folder("source-a"), exist_ok=True)
        ffmpeg(self.folder("source-a"), "-f", "lavfi", "-i", f"testsrc=duration={seconds or self.seconds}:size={size}:rate=10", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
               "-t", str(seconds or self.seconds), "-c:v", self.codec, *(self.encode or ("-pix_fmt", "yuv420p")),
               *(("-c:a", "aac") if self.sound == "aac" else ("-map", "0:v", "-map", "1:a", "-map", "1:a", "-c:a:0", self.sound, "-c:a:1", "dca", "-strict", "-2")), f"/out/{self.title}.{self.extension}")
        if self.image:
            add_image_subtitle(self.folder("source-a"), f"{self.title}.{self.extension}")

    def serve(self, convert=True, **flags):
        """Sets source-a to serve its library, converted for those that ask."""
        configure_server(self.creds, self.a, "source-a", [], ConvertDownloads=convert, **flags)

    def take(self, server, order, profile="Original", modes=None, **flags):
        """Sets a server to copy from others in rank order, in a profile."""
        configure_server(self.creds, self.apis[server], server, order, modes or {n: "Pull" for n in order},
                         **{"EnableContentSync": True, "DownloadNewContentMode": "Enabled", "ReplaceExistingContentMode": "Enabled", "MinimumFreeDiskSpaceGb": 0,
                            "FullScanIntervalHours": 0, **video_profile(profile), **flags})
        if server == "source-b":
            config = plugin_config(self.b)
            for entry in config["Servers"]:
                for mapping in entry.get("LibraryMappings") or []:
                    if mapping["SourceLibraryName"] == "Movies":
                        mapping["LocalRootPath"] = "/copies"
            save_plugin_config(self.b, config)

    def setup(self):
        """Puts the film on source-a and sets local to copy it converted."""
        for server in self.ROOTS:
            wait_scans_idle(self.apis[server])
        add_library_path(self.b, "Movies", "/copies")
        self.make()
        self.serve()
        rescan_until(self.a, "Movie", self.needle, True, "source-a lists the film")
        self.take("local", ["source-a"], self.profile)
        return self

    def row(self, server):
        """Returns the one row a server keeps for the film, or None, and fails on a second."""
        rows = [r for r in all_rows(self.apis[server]) if self.needle in r["SourcePath"]]
        assert len(rows) < 2, f"{server} keeps {len(rows)} rows for one film: {[(r['SourcePath'], r['Status']) for r in rows]}"
        return rows[0] if rows else None

    def sync(self, server):
        """Scans and syncs content on a server, and waits for a file its source is still converting."""
        api = self.apis[server]
        run_task(api, "ZooidUpdateTables")
        run_task(api, "ZooidDownloadContent")
        deadline = time.monotonic() + 180
        while time.monotonic() < deadline and (self.row(server) or {}).get("Status") == "Queued":
            time.sleep(1)

    def holds(self, server, extension, message):
        """Checks that a server holds the film once, in one container, with its row settled."""
        files, row = self.files(server), self.row(server) or {}
        expect(list(files) == [f"{self.title}.{extension}"] and row.get("Status") == "Synced", f"{message} ({list(files)}, {row.get('Status')}: {row.get('ErrorMessage')})")

    def settled(self, servers, message, rounds=2):
        """Syncs every server again and again and checks that no file is written, replaced, or added."""
        before = {s: self.files(s) for s in self.ROOTS}
        for _ in range(rounds):
            for server in servers:
                self.sync(server)
        after = {s: self.files(s) for s in self.ROOTS}
        expect(before == after, f"{message}{'' if before == after else f' (before {before}, after {after})'}")

    def probe(self, server, extension="mp4"):
        """Returns what ffprobe says about the film's streams on a server."""
        found = run(["docker", "exec", f"zooid-it-{server}", "/usr/lib/jellyfin-ffmpeg/ffprobe", "-v", "error", "-show_streams", "-of", "json",
                     f"/media/Movies/{self.title}/{self.title}.{extension}"], capture=True)
        return json.loads(found.stdout)["streams"]

    def hdr_details(self, server, extension="mp4"):
        """Returns the kinds of side data on the film's first picture, which is where a copied stream keeps its HDR10 details."""
        found = run(["docker", "exec", f"zooid-it-{server}", "/usr/lib/jellyfin-ffmpeg/ffprobe", "-v", "error", "-select_streams", "v:0", "-read_intervals", "%+#1", "-show_frames", "-of", "json",
                     f"/media/Movies/{self.title}/{self.title}.{extension}"], capture=True)
        return [str(d.get("side_data_type")) for f in json.loads(found.stdout)["frames"] for d in f.get("side_data_list", [])]

    def cleanup(self):
        """Removes the film everywhere and puts every server back."""
        for server in self.ROOTS:
            configure_server(self.creds, self.apis[server], server, [], MissingContentAction="Keep")
        for server in self.ROOTS:
            shutil.rmtree(self.folder(server), ignore_errors=True)
        # Anything else source-b copied for the scenario goes with the folder.
        copies = os.path.dirname(self.folder("source-b"))
        for name in os.listdir(copies):
            shutil.rmtree(os.path.join(copies, name), ignore_errors=True)
        self.b.call("DELETE", "/Library/VirtualFolders/Paths?name=Movies&path=%2Fcopies&refreshLibrary=false")
        for server in self.ROOTS:
            rescan_until(self.apis[server], "Movie", self.needle, False, f"{server} no longer lists the film")
        configure_local(self.creds, self.local, ["source-a", "source-b"], FullScanIntervalHours=24)
        run_task(self.local, "ZooidUpdateTables")


def scenario_convert_pool(creds, apis, extension="mkv"):
    """A has the original, B takes it converted, and C has connections to both: C takes A's original, and nothing is ever written again, also while A is away."""
    film = ConvertedFilm(creds, apis, codec="libx265", extension=extension).setup()
    original = None
    try:
        original = film.files("source-a")
        film.sync("local")
        film.holds("local", "mp4", "B holds the film converted, once")
        row = film.row("local")
        here = film.files("local")[f"{film.title}.mp4"][0]
        expect(row["ConvertedSize"] == here and row["SourceSize"] == original[f"{film.title}.{extension}"][0] != here, "B's row keeps the original's size beside its own")
        rescan_until(film.local, "Movie", film.needle, True, "B lists its copy")

        # B is offered to C first, so its smaller file is the first answer C reads.
        film.serve()
        for order in (["local", "source-a"], ["source-a", "local"]):
            film.take("source-b", order)
            film.sync("source-b")
            film.holds("source-b", extension, f"C takes A's original with {order[0]} ranked first")
            expect(film.files("source-b")[f"{film.title}.{extension}"][0] == original[f"{film.title}.{extension}"][0], "and it is A's file, byte count for byte count")
        rescan_until(film.b, "Movie", film.needle, True, "C lists its copy")
        film.settled(["local", "source-b"], "scans on B and C write nothing", rounds=3)

        run(["docker", "stop", "zooid-it-source-a"])
        film.settled(["source-b"], "with A away, B's converted copy does not reach C")
        run(["docker", "start", "zooid-it-source-a"])
        film.a.wait_ready(180)
        time.sleep(6)
        film.settled(["local", "source-b"], "and with A back nothing is written either")
        expect(film.files("source-a") == original, "A's own file was never touched")
    finally:
        if not healthy_or_false(film.a):
            run(["docker", "start", "zooid-it-source-a"], check=False)
            film.a.wait_ready(180)
        film.cleanup()


def healthy_or_false(api):
    """Returns whether a server answers, and False for one that is stopped."""
    try:
        return healthy(api)
    except Exception:  # noqa: BLE001 a stopped server refuses the connection
        return False


def scenario_convert_passed_on(creds, apis, extension="mkv"):
    """C is connected to B alone and takes its converted copy. Once C connects to A, the original replaces it and no second file is left."""
    film = ConvertedFilm(creds, apis, codec="libx265", extension=extension).setup()
    try:
        film.sync("local")
        rescan_until(film.local, "Movie", film.needle, True, "B lists its converted copy")
        film.take("source-b", ["local"])
        film.sync("source-b")
        film.holds("source-b", "mp4", "C takes B's converted copy")
        expect(film.files("source-b")[f"{film.title}.mp4"][0] == film.files("local")[f"{film.title}.mp4"][0], "as B holds it, and not converted a second time")
        film.settled(["local", "source-b"], "scans on B and C write nothing")
        rescan_until(film.b, "Movie", film.needle, True, "C lists the converted copy")

        film.take("source-b", ["local", "source-a"])
        film.sync("source-b")
        film.holds("source-b", extension, "once C connects to A, the original takes the copy's place")
        expect(film.files("source-b")[f"{film.title}.{extension}"][0] == film.files("source-a")[f"{film.title}.{extension}"][0], "at the original's size")
        film.settled(["local", "source-b"], "and then nothing is written again")
    finally:
        film.cleanup()


class EnginePool(ConvertedFilm):
    """The same film in a pool where every server may convert, for checking which one gives the file and that A's original is never touched."""

    def hashes(self, server):
        """Returns the film's files on a server by what they hold."""
        folder = self.folder(server)
        return {n: hashlib.sha256(open(os.path.join(folder, n), "rb").read()).hexdigest() for n in self.files(server)}

    def begin(self):
        """Puts the film on source-a, notes what it is, and lets local take it in the scenario's profile."""
        self.setup()
        self.started = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        self.remember()
        return self

    def remember(self):
        """Notes source-a's file as it is meant to stay: its bytes, file number, and time."""
        self.original = (self.hashes("source-a"), self.files("source-a"))

    def untouched(self, message):
        """Checks that source-a holds its original and nothing else, to the byte, and follows nobody for it."""
        now = (self.hashes("source-a"), self.files("source-a"))
        row = self.row("source-a")
        expect(now == self.original and row is None, f"A's original is untouched {message}{'' if now == self.original else f' (was {self.original}, is {now})'}{'' if row is None else f' (row {row})'}")

    def conversions(self, server):
        """Counts how often a server converted the film since the scenario began."""
        logs = run(["docker", "logs", "--since", self.started, f"zooid-it-{server}"], capture=True, check=False)
        return sum(1 for line in (logs.stdout + logs.stderr).splitlines() if "Converted " in line and self.needle in line and " from " in line)

    def listed(self, server):
        """Waits until a server lists its copy, so the others can be offered it."""
        rescan_until(self.apis[server], "Movie", self.needle, True, f"{server} lists its copy")

    def reads_copies(self, server, peer):
        """Points a server's mapping of source-b at the folder source-b copies into."""
        config = plugin_config(self.apis[server])
        for entry in config["Servers"]:
            if entry["Name"] == peer:
                for mapping in entry.get("LibraryMappings") or []:
                    if mapping["SourceLibraryName"] == "Movies":
                        mapping["SourceRootPath"] = "/copies"
        save_plugin_config(self.apis[server], config)


def scenario_engine_shares(creds, apis, extension="mkv"):
    """B holds the film converted, and C wants the same settings: C takes B's copy and A converts once. Other settings are converted anew, and a copy of an older original is never used."""
    film = EnginePool(creds, apis, codec="libx265", extension=extension).begin()
    try:
        film.sync("local")
        film.holds("local", "mp4", "B holds the film converted")
        film.listed("local")
        film.serve()
        film.take("source-b", ["source-a", "local"], "Compatible")
        film.sync("source-b")
        film.holds("source-b", "mp4", "C holds it converted")
        row = film.row("source-b")
        expect(film.hashes("source-b") == film.hashes("local") and film.conversions("source-a") == 1, f"and it is B's very copy, so A converted once ({film.conversions('source-a')})")
        size = film.files("source-a")[f"{film.title}.{extension}"][0]
        expect(row["ServerName"] == "source-a" and row["SourceSize"] == size and row["ConvertedSize"] == film.files("source-b")[f"{film.title}.mp4"][0], f"C's row still follows A's original ({row['ServerName']}, {row['SourceSize']}, {row['ConvertedSize']})")
        film.listed("source-b")
        film.settled(["local", "source-b"], "scans on B and C write nothing", rounds=3)
        film.untouched("after B and C took it")

        # C has the new original before B does, so B's copy is out of date.
        film.make(seconds=4)
        film.a.post("/Library/Refresh", None, expect=204)
        wait_scans_idle(film.a)
        film.remember()
        old = film.hashes("local")
        fresh = film.files("source-a")[f"{film.title}.{extension}"][0]
        wait_until(lambda: (film.sync("source-b") or film.row("source-b") or {}).get("SourceSize") == fresh and film.row("source-b")["Status"] == "Synced", 120, "C follows the new original")
        expect(film.hashes("source-b") != old and film.conversions("source-a") == 2, f"and never took B's copy of the old one ({film.conversions('source-a')} conversions)")
        film.listed("source-b")
        film.take("local", ["source-a", "source-b"], "Compatible")
        film.reads_copies("local", "source-b")
        film.sync("local")
        expect(film.row("local")["SourceSize"] == fresh and film.hashes("local") == film.hashes("source-b") and film.conversions("source-a") == 2, "B then takes C's copy of the new one, and A converts nothing more")
        film.settled(["local", "source-b"], "and then nothing is written again")
        film.untouched("after it was replaced and taken again")
    finally:
        film.cleanup()


def scenario_engine_settings(creds, apis):
    """B's copy is in other settings than C wants. A converts for C while it may. Once it may not, the fallback decides, and a server with no profile always takes A's file."""
    film = EnginePool(creds, apis, codec="libx265").begin()

    def take(profile, **flags):
        """Takes the film anew on source-b and returns what arrived."""
        shutil.rmtree(film.folder("source-b"), ignore_errors=True)
        film.b.post("/Zooid/Config/Tables/All/Reset", None, expect=None)
        rescan_until(film.b, "Movie", film.needle, False, "C has no copy")
        film.take("source-b", ["source-a", "local"], profile, **flags)
        film.sync("source-b")
        if not film.files("source-b"):
            film.b.post("/Zooid/Sync/Content/Items/Queue", {"SourceItemIds": [film.row("source-b")["SourceItemId"]]}, expect=200)
            film.sync("source-b")
        return list(film.hashes("source-b").values())

    try:
        film.sync("local")
        film.listed("local")
        original, copy = (list(film.hashes(s).values()) for s in ("source-a", "local"))
        sizes = {"original": next(iter(film.files("source-a").values()))[0], "copy": next(iter(film.files("local").values()))[0]}
        smaller, bigger = (original, copy) if sizes["original"] < sizes["copy"] else (copy, original)

        got = take("Advanced")
        expect(len(got) == 1 and got not in (original, copy) and film.conversions("source-a") == 2, f"in other settings, A converts its original for C ({film.conversions('source-a')})")
        film.serve(convert=False)
        expect(take("Advanced") == copy, "with A not converting, C takes B's copy, which is in every part what C wants")
        expect(take("Advanced", ConversionContainers=["Mkv"], ConversionContainer="Mkv", ConversionVideoCodecs=["Hevc"], ConversionVideoCodec="Hevc") == original, "and A's original when that is the closest")
        expect(take("Advanced", ConversionFallback="FirstAvailable") == original, "with First available, the original from A, which ranks first")
        expect(take("Advanced", ConversionFallback="SmallestFile") == smaller, f"with Smallest file, the smaller file ({sizes})")
        expect(take("Advanced", ConversionFallback="HighestQuality") == bigger, "and with Highest quality, the bigger one")
        film.settled(["local", "source-b"], "whichever it took, scans write nothing")
        for fallback in ("Closest", "FirstAvailable", "SmallestFile", "HighestQuality"):
            expect(take("Original", ConversionFallback=fallback) == original, f"with no profile and {fallback}, C takes A's original")
        film.untouched("through every setting")
    finally:
        film.cleanup()


def scenario_engine_ring(creds, apis):
    """A, B, and C all sync both ways, all convert, and all hear of changes live. The film goes round converted, A is off for a while, and its file is replaced: A's original is never written, and the ring comes to rest."""
    film = EnginePool(creds, apis, codec="libx265").begin()
    flags = {"EnableContentSync": True, "DownloadNewContentMode": "Enabled", "ReplaceExistingContentMode": "Enabled", "MissingContentAction": "Delete",
             "MinimumFreeDiskSpaceGb": 0, "FullScanIntervalHours": 0, "ConvertDownloads": True, "ConversionFallback": "SmallestFile"}
    ring = list(film.ROOTS)
    try:
        for server in ring:
            others = [s for s in reversed(ring) if s != server]
            film.take(server, others, "Compatible", {s: "Sync" for s in others}, **flags)
            if server != "source-b":
                film.reads_copies(server, "source-b")
        for server in ("source-b", "local", "source-a"):
            film.sync(server)
        film.holds("local", "mp4", "B holds the film converted")
        film.holds("source-b", "mp4", "and so does C")
        film.untouched("though it wants converted files itself")
        for server in ("local", "source-b"):
            film.listed(server)
        time.sleep(15)
        film.settled(ring, "scans round the ring write nothing", rounds=3)
        film.untouched("after three rounds and every live change")
        expect(sum(film.conversions(s) for s in ring) <= 2, f"and the film was converted at most once for each of B and C ({[film.conversions(s) for s in ring]})")

        run(["docker", "stop", "zooid-it-source-a"])
        film.settled(["local", "source-b"], "with A away, B and C write nothing")
        run(["docker", "start", "zooid-it-source-a"])
        film.a.wait_ready(180)
        time.sleep(8)
        film.settled(ring, "and with A back nothing is written either")
        film.untouched("after it was away")

        film.make(seconds=5)
        film.a.post("/Library/Refresh", None, expect=204)
        wait_scans_idle(film.a)
        film.remember()
        fresh = film.files("source-a")[f"{film.title}.mkv"][0]

        def follows():
            """Syncs B and C and returns whether both follow the new original."""
            for server in ("local", "source-b"):
                film.sync(server)
            return all((film.row(s) or {}).get("SourceSize") == fresh and film.row(s)["Status"] == "Synced" for s in ("local", "source-b"))

        wait_until(follows, 200, "a replaced original reaches both converted copies")
        film.holds("local", "mp4", "B holds one file")
        film.holds("source-b", "mp4", "and C holds one file")
        for server in ("local", "source-b"):
            film.listed(server)
        time.sleep(15)
        film.settled(ring, "and the ring comes to rest again", rounds=3)
        film.untouched("after its file was replaced")
    finally:
        if not healthy_or_false(film.a):
            run(["docker", "start", "zooid-it-source-a"], check=False)
            film.a.wait_ready(180)
        film.cleanup()


def scenario_engine_chain(creds, apis):
    """B takes A's film converted, C takes B's copy without knowing A, and A copies from C: A knows its own film converted and takes nothing. Another server that follows A can use the copy that passed through two."""
    film = EnginePool(creds, apis, codec="libx265").begin()
    try:
        film.sync("local")
        film.listed("local")
        film.take("source-b", ["local"])
        film.sync("source-b")
        film.holds("source-b", "mp4", "C holds B's converted copy")
        film.listed("source-b")
        for profile in ("Original", "Compatible", "Advanced"):
            for fallback in ("Closest", "FirstAvailable", "SmallestFile", "HighestQuality"):
                film.take("source-a", ["source-b"], profile, ConvertDownloads=True, ConversionFallback=fallback)
                film.reads_copies("source-a", "source-b")
                film.sync("source-a")
                film.untouched(f"with A copying from C as {profile}, {fallback}")

        # B loses its copy. C's, which passed through B, still says what it was made from.
        film.serve()
        before, done = film.hashes("source-b"), film.conversions("source-a")
        configure_server(film.creds, film.b, "source-b", [])
        shutil.rmtree(film.folder("local"))
        film.local.post("/Zooid/Config/Tables/All/Reset", None, expect=None)
        rescan_until(film.local, "Movie", film.needle, False, "B has no copy")
        film.take("local", ["source-a", "source-b"], "Compatible")
        film.reads_copies("local", "source-b")
        film.sync("local")
        if not film.files("local"):
            film.local.post("/Zooid/Sync/Content/Items/Queue", {"SourceItemIds": [film.row("local")["SourceItemId"]]}, expect=200)
            film.sync("local")
        film.holds("local", "mp4", "B holds the film again")
        expect(film.hashes("local") == before and film.conversions("source-a") == done and film.row("local")["ServerName"] == "source-a", f"and it is the copy that passed through two servers, while the row follows A ({film.row('local')['ServerName']})")
        film.settled(["local"], "scans on B write nothing")
        film.untouched("at the end")
    finally:
        film.cleanup()


def scenario_engine_streams(creds, apis):
    """Local links a film that source-b holds converted: that copy plays at the right place with nothing converted, and stops playing once A's original is another file."""
    film = EnginePool(creds, apis, needle=f"Play {uuid.uuid4().hex[:6]}")
    play = ConvertedPlay(creds, apis, needle=film.needle)
    b, local = film.b, film.local
    add_library_path(b, "Movies", "/copies")
    try:
        play.setup()
        film.started = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        film.remember()
        film.take("source-b", ["source-a"], "Compatible")
        film.sync("source-b")
        film.holds("source-b", "mp4", "C holds the film converted")
        film.listed("source-b")
        set_linking(b, "local", True)

        def both(**flags):
            """Has local link the film from A, with C to stand in."""
            configure_server(creds, local, "local", ["source-a", "source-b"], **{"EnableContentSync": True, "MinimumFreeDiskSpaceGb": 0, "FullScanIntervalHours": 0, "LinkCacheSizeGb": 0, **video_profile("Compatible"), "ConversionUse": "Streams", **flags})
            for server in ("source-a", "source-b"):
                set_storage(local, server, "Movies", "Link")
            film.reads_copies("local", "source-b")

        both()
        run_task(local, "ZooidUpdateTables")
        link = os.path.join(play.folder, f"{play.title}.strm")
        before, row = open(link).read(), film.row("local")
        expect(row["ServerName"] == "source-a" and row["SourceSize"] == next(iter(film.files("source-a").values()))[0], "the link is A's")

        codec = lambda source: next(s["Codec"] for s in source["MediaStreams"] if s["Type"] == "Video")
        source = play.play()
        expect(codec(source) == "h264" and "?k=" not in json.dumps(source) and "/Zooid/" not in json.dumps(source), "the play is converted and shows no address")
        last = len(play.segments(local, source)[1]) - 1
        for index in (0, last // 2, 1, last):
            streams, light, second = play.watch(source, index)
            expect(streams["video"]["codec_name"] == "h264" and abs(light - (16 + 4 * int(second + 0.01))) < 2.5, f"segment {index} is from second {int(second)} ({(light - 16) / 4:.1f})")
        expect(play.working() == 0, "and A converts nothing for it")

        static = local.post(f"/Items/{play.item['Id']}/PlaybackInfo?userId={play.user()}", {}, expect=200)[1]["MediaSources"][0]
        status, _, body = http(local, "GET", f"/Videos/{play.item['Id']}/stream?static=true&mediaSourceId={static['Id']}", timeout=120)
        expect(status == 200 and hashlib.sha256(body).hexdigest() in film.original[0].values(), "a player that takes the file as it is gets A's original, byte for byte")

        both(**video_profile("Original"))
        expect(codec(play.play()) == "hevc", "with no profile the original plays")
        both()
        set_linking(b, "local", False)
        source = play.play()
        expect(codec(source) == "h264" and play.watch(source, 2)[0]["video"]["codec_name"] == "h264" and play.working() == 1, "once C may not be used, A converts while it plays")
        set_linking(b, "local", True)
        run(["docker", "stop", "zooid-it-source-b"])
        source = play.play()
        expect(codec(source) == "h264" and play.watch(source, 1)[0]["video"]["codec_name"] == "h264", "and also while C is away")
        run(["docker", "start", "zooid-it-source-b"])
        b.wait_ready(180)
        run_task(local, "ZooidUpdateTables")
        run_task(local, "ZooidDownloadContent")
        expect(open(link).read() == before and film.row("local")["ServerName"] == "source-a", "the link is the same as before")
        film.untouched("after every play")
    finally:
        if not healthy_or_false(b):
            run(["docker", "start", "zooid-it-source-b"], check=False)
            b.wait_ready(180)
        play.cleanup()
        film.cleanup()


def scenario_convert_links(creds, apis):
    """C links a film B holds converted under the very same name: the link streams A's bytes, and B's copy never stands in, also while A is away."""
    film = ConvertedFilm(creds, apis, codec="libx265", seconds=6, extension="mp4").setup()
    a, b, local = film.a, film.b, film.local
    user = creds["servers"]["source-b"]["userId"]

    def links():
        """Returns the film's files on C, without the details written beside a link."""
        return [f for f in os.listdir(film.folder("source-b")) if not f.endswith(".nfo")]

    try:
        film.sync("local")
        film.holds("local", "mp4", "B holds the film converted under its own name")
        with open(os.path.join(film.folder("source-a"), f"{film.title}.mp4"), "rb") as f:
            original = f.read()
        with open(os.path.join(film.folder("local"), f"{film.title}.mp4"), "rb") as f:
            converted = f.read()
        expect(original != converted and film.probe("local")[0]["codec_name"] == "h264", "and it is another file than A's")
        rescan_until(local, "Movie", film.needle, True, "B lists its copy")
        film.settled(["local"], "one name for both files never looks like a changed file")

        set_linking(a, "source-b", True)
        set_linking(local, "source-b", True)
        film.take("source-b", ["local", "source-a"])
        for server in ("local", "source-a"):
            set_storage(b, server, "Movies", "Link")
        film.sync("source-b")
        row = film.row("source-b")
        expect(row and row["ServerName"] == "source-a" and links() == [f"{film.title}.strm"], f"C holds one link, to A ({row and row['ServerName']}, {links()})")
        rescan_until(b, "Movie", film.needle, True, "C lists the link")
        item = find_item(b, "Movie", film.needle)

        def play():
            """Plays the link on C and returns the status and what arrived."""
            status, body = b.call("POST", f"/Items/{item['Id']}/PlaybackInfo?userId={user}", {}, raw=True)
            sources = json.loads(body).get("MediaSources") if status == 200 else None
            source = sources[0]["Id"] if sources else item["Id"]
            status, _, got = http(b, "GET", f"/Videos/{item['Id']}/stream?static=true&mediaSourceId={source}", timeout=120)
            return status, got

        status, got = play()
        expect(status == 200 and got == original, f"the link streams A's file byte for byte ({status}, {len(got)} of {len(original)})")
        run(["docker", "stop", "zooid-it-source-a"])
        status, got = play()
        expect(converted not in got and not (status == 200 and got and not original.startswith(got)), f"with A away, B's converted copy does not stand in ({status}, {len(got)} bytes)")
        film.sync("source-b")
        row = film.row("source-b")
        expect(links() == [f"{film.title}.strm"] and row["ServerName"] == "source-a" and row["SourceSize"] == len(original), f"and the link stays A's ({links()}, {row['ServerName']}, {row['Status']}, {row['SourceSize']})")
        run(["docker", "start", "zooid-it-source-a"])
        a.wait_ready(180)
        time.sleep(6)
        status, got = play()
        expect(status == 200 and got == original, f"with A back the link plays again ({status}, {len(got)} of {len(original)}, {'B\'s copy' if got == converted else got[:80]})")
    finally:
        if not healthy_or_false(a):
            run(["docker", "start", "zooid-it-source-a"], check=False)
            a.wait_ready(180)
        film.cleanup()


def scenario_convert_two_way(creds, apis):
    """A and B sync both ways and live: B's converted copy never goes back to A, and a replaced, renamed, and removed original reaches it."""
    film = ConvertedFilm(creds, apis).setup()
    a, local = film.a, film.local
    flags = {"EnableContentSync": True, "DownloadNewContentMode": "Enabled", "ReplaceExistingContentMode": "Enabled", "MissingContentAction": "Delete", "MinimumFreeDiskSpaceGb": 0, "FullScanIntervalHours": 0}
    try:
        configure_server(creds, a, "source-a", ["local"], {"local": "Sync"}, ConvertDownloads=True, **flags)
        configure_server(creds, local, "local", ["source-a"], {"source-a": "Sync"}, **video_profile("Compatible"), **flags)
        original = film.files("source-a")
        film.sync("local")
        film.holds("local", "mp4", "B holds the film converted")
        rescan_until(local, "Movie", film.needle, True, "B lists its copy, which it announces to nobody as its own")
        time.sleep(12)
        film.settled(["source-a", "local"], "scans on both sides write nothing")
        expect(film.files("source-a") == original and film.row("source-a") is None, "A has no row for B's converted copy and no second file")

        # The original is replaced in place, which B hears of live.
        before = film.files("local")
        film.make(seconds=5)
        a.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: film.files("local") != before and (film.row("local") or {}).get("Status") == "Synced", 150, "a replaced original is converted again on a live change")
        film.holds("local", "mp4", "and the new copy takes the old one's place")
        expect(film.row("local")["SourceSize"] == film.files("source-a")[f"{film.title}.mkv"][0], "with the new original's size on its row")

        # A rename moves the converted copy with its own extension and downloads nothing.
        wait_scans_idle(a)
        kept = film.files("local")[f"{film.title}.mp4"][:2]
        renamed = f"{film.title} - Renamed"
        os.rename(os.path.join(film.folder("source-a"), f"{film.title}.mkv"), os.path.join(film.folder("source-a"), f"{renamed}.mkv"))
        a.post("/Library/Refresh", None, expect=204)
        wait_until(lambda: list(film.files("local")) == [f"{renamed}.mp4"], 200, "a renamed original renames the copy")
        film.sync("local")
        expect(list(film.files("local")) == [f"{renamed}.mp4"] and film.files("local")[f"{renamed}.mp4"][0] == kept[0], f"and the copy is the same one ({film.files('local')})")

        shutil.rmtree(film.folder("source-a"))
        rescan_until(a, "Movie", film.needle, False, "A no longer lists the film")
        film.sync("local")
        expect(not film.files("local"), f"a removed original takes its converted copy ({film.files('local')})")
    finally:
        film.cleanup()


def scenario_convert_settings(creds, apis):
    """The source decides: off, it is not offered and the original arrives. A copy here stays as it is when a profile or the source's switch differs later, and a converted copy deleted by hand stays away."""
    film = ConvertedFilm(creds, apis).setup()
    a, local = film.a, film.local
    try:
        film.serve(convert=False)
        answer = local.get("/Zooid/Sync/Content/Converters")
        expect({s["Name"]: s["Converts"] for s in answer}.get("source-a") is False, f"a source with the switch off is not offered ({answer})")
        film.sync("local")
        film.holds("local", "mkv", "and its original arrives")

        film.serve()
        answer = local.get("/Zooid/Sync/Content/Converters")
        expect({s["Name"]: s["Converts"] for s in answer}.get("source-a") is True, f"with the switch on it is offered ({answer})")
        film.settled(["local"], "a copy already here stays as it is")

        # The table is reset, so the copy on disk is all that is left to go by.
        shutil.rmtree(film.folder("local"))
        local.post("/Zooid/Config/Tables/All/Reset", None, expect=None)
        rescan_until(local, "Movie", film.needle, False, "local no longer lists the film")
        film.sync("local")
        if not film.files("local"):
            row = film.row("local")
            local.post("/Zooid/Sync/Content/Items/Queue", {"SourceItemIds": [row["SourceItemId"]]}, expect=200)
            film.sync("local")
        film.holds("local", "mp4", "a new copy arrives converted")
        rescan_until(local, "Movie", film.needle, True, "local lists the converted copy")
        before = film.files("local")
        local.post("/Zooid/Config/Tables/All/Reset", None, expect=None)
        film.sync("local")
        expect(film.files("local") == before, f"after a table reset the converted copy is taken as it is ({before} then {film.files('local')})")
        film.holds("local", "mp4", "and its row is settled")
        film.take("local", ["source-a"], "Original")
        film.settled(["local"], "emptying the profile later leaves the converted copy")

        shutil.rmtree(film.folder("local"))
        rescan_until(local, "Movie", film.needle, False, "local no longer lists the copy deleted by hand")
        film.sync("local")
        film.sync("local")
        expect(not film.files("local") and (film.row("local") or {}).get("Status") == "Ignored", f"and the title stays away ({film.files('local')}, {film.row('local')})")
    finally:
        film.cleanup()


def scenario_convert_matches(creds, apis):
    """Metadata, live metadata changes, and history reach a converted copy and come back from it."""
    film = ConvertedFilm(creds, apis).setup()
    a, local = film.a, film.local
    made = []
    try:
        film.sync("local")
        rescan_until(local, "Movie", film.needle, True, "local lists the converted copy")
        both = {**INFO_FLAGS, "EnableContentSync": True, "EnableHistorySync": True, "MinimumFreeDiskSpaceGb": 0}
        for api, name in ((a, "ann"), (local, "ben")):
            made.append((api, api.post("/Users/New", {"Name": f"{name}-{uuid.uuid4().hex[:6]}", "Password": uuid.uuid4().hex}, expect=200)[1]["Id"]))
        ann, ben = made[0][1], made[1][1]
        set_overview(a, "Movie", film.needle, "Written on A.")
        configure_server(creds, a, "source-a", ["local"], {"local": "Sync"}, ConvertDownloads=True, **both)
        configure_server(creds, local, "local", ["source-a"], {"source-a": "Sync"}, **video_profile("Compatible"), **both)
        set_entry(a, "local", HistoryUserIds=[ann])
        set_entry(local, "source-a", HistoryMatches=[{"SourceUserId": ann, "SourceUserName": "ann", "LocalUserId": ben}])
        run_task(local, "ZooidRefreshMetadataTable")
        run_task(local, "ZooidMissingMetadata")
        wait_until(lambda: overview(local, "Movie", film.needle) == "Written on A.", 60, "a metadata scan reaches the converted copy")
        set_overview(a, "Movie", film.needle, "Edited on A.")
        wait_until(lambda: overview(local, "Movie", film.needle) == "Edited on A.", 90, "a live change reaches it")
        time.sleep(6)
        set_overview(local, "Movie", film.needle, "Edited on B.")
        wait_until(lambda: overview(a, "Movie", film.needle) == "Edited on B.", 90, "and one made on it goes back to the original")

        theirs, mine = find_item(a, "Movie", film.needle)["Id"], find_item(local, "Movie", film.needle)["Id"]
        a.post(f"/UserItems/{theirs}/UserData?userId={ann}", {"Played": True, "PlayCount": 2}, expect=200)
        run_task(local, "ZooidHistory")
        wait_until(lambda: user_data(local, ben, mine)["Played"], 60, "history reaches the converted copy")
        local.post(f"/UserItems/{mine}/UserData?userId={ben}", {"Played": False, "PlayCount": 0}, expect=200)
        run_task(local, "ZooidHistory")
        wait_until(lambda: not user_data(a, ann, theirs)["Played"], 60, "and comes back from it")
        film.settled(["source-a", "local"], "and no file is written for any of it")
    finally:
        for api, user_id in made:
            api.call("DELETE", f"/Users/{user_id}")
        film.cleanup()


def scenario_convert_profiles(creds, apis):
    """Each profile takes an HDR10 film in HEVC or encodes it as it says, beside FLAC and DTS, a failed file says why, and a restart of the source mid-way loses nothing."""
    hdr = ("-vf", "format=yuv420p10le,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc", "-color_primaries", "bt2020", "-color_trc", "smpte2084", "-colorspace", "bt2020nc",
           "-x265-params", "log-level=error:hdr10=1:repeat-headers=1:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1):max-cll=1000,400")
    film = ConvertedFilm(creds, apis, codec="libx265", encode=hdr, sound="flac")
    film.make = functools.partial(film.make, size="640x360")
    film.setup()
    local = film.local
    try:
        original = film.a.get("/Items?recursive=true&includeItemTypes=Movie&fields=MediaStreams&searchTerm=" + film.needle.replace(" ", "%20"))["Items"][0]["MediaStreams"]
        expect(any(s["Codec"] == "hevc" for s in original), "the film is HEVC")
        for profile, most, video, audio, transfer in (("Compatible", 0, "h264", ["aac", "aac"], "bt709"), ("Advanced", 0, "hevc", ["flac", "eac3"], "smpte2084"), ("Advanced", 240, "av1", ["flac", "eac3"], "smpte2084"),
                                                      ("Modern", 240, "hevc", ["ac3", "ac3"], "smpte2084"), ("Modern", 0, "hevc", ["ac3", "ac3"], "smpte2084")):
            shutil.rmtree(film.folder("local"), ignore_errors=True)
            film.take("local", ["source-a"], profile, DetectUpdatedFiles=True, ConversionMaxHeight=most)
            film.sync("local")
            if not film.files("local") and film.row("local"):
                local.post("/Zooid/Sync/Content/Items/Queue", {"SourceItemIds": [film.row("local")["SourceItemId"]]}, expect=200)
                film.sync("local")
            film.holds("local", "mp4", f"{profile} arrives")
            streams = film.probe("local") if film.files("local") else []
            picture = next((s for s in streams if s["codec_type"] == "video"), {})
            sound = [s["codec_name"] for s in streams if s["codec_type"] == "audio"]
            expect((picture.get("codec_name"), sound, picture.get("color_transfer"), picture.get("height")) == (video, audio, transfer, most or 360),
                   f"{profile} at {most or 'any'} lines is {video}, {audio}, and {transfer} ({picture.get('codec_name')}, {sound}, {picture.get('color_transfer')}, {picture.get('height')})")
            row = film.row("local")
            expect(row["ConversionFormat"].startswith({"Compatible": "AVC, AAC/", "Modern": "HEVC/AVC, AC3/", "Advanced": "AV1/"}[profile]) and ("240p" in row["ConversionFormat"]) == (most == 240), f"the row says which profile made it ({row['ConversionFormat']})")
            left = film.hdr_details("local") if streams else []
            expect(any("Mastering" in s or "light" in s for s in left) == (transfer != "bt709"), f"{profile} {'keeps' if transfer != 'bt709' else 'leaves out'} the HDR10 details ({left})")

        # A longer film is still converting when the source restarts.
        shutil.rmtree(film.folder("local"), ignore_errors=True)
        film.make(seconds=40, size="1280x720")
        rescan_until(film.a, "Movie", film.needle, True, "source-a lists the longer film")
        run_task(local, "ZooidUpdateTables")
        run_task(local, "ZooidDownloadContent")
        row = film.row("local")
        expect(row["Status"] == "Queued" and "source-a" in str(row.get("ErrorMessage") or row.get("Reason")), f"the row waits and says on whom ({row['Status']}: {row.get('ErrorMessage')})")
        restart_container("source-a", film.a)
        wait_until(lambda: (film.row("local") or {}).get("Status") == "Synced", 240, "the file is converted again after the restart, and arrives with no new run")
        film.holds("local", "mp4", "once")
        left = run(["docker", "exec", "zooid-it-source-a", "sh", "-c", "find / -path /proc -prune -o -type d -name converted -print 2>/dev/null | xargs -I{} find {} -type f"], capture=True, check=False).stdout.split()
        expect(not left, f"the source keeps no converted file once it was downloaded ({left})")

        # A file ffmpeg cannot read fails with a reason, and nothing here is lost.
        kept = film.files("local")
        with open(os.path.join(film.folder("source-a"), f"{film.title}.mkv"), "r+b") as broken:
            broken.seek(2048)
            broken.write(os.urandom(200000))
        film.a.post("/Library/Refresh", None, expect=204)
        wait_scans_idle(film.a)
        film.sync("local")
        expect(len(film.files("local")) == 1, f"a damaged original never costs the copy here ({film.row('local')['Status']}, {film.row('local').get('ErrorMessage')}, same file: {kept == film.files('local')})")
    finally:
        film.cleanup()


def scenario_convert_image_subtitles(creds, apis):
    """A film with an image subtitle is converted into an MKV that still has it, under the original's own name, and the pool rests. Another server tells the two apart."""
    film = ConvertedFilm(creds, apis, codec="libx265", image=True).setup()
    film.take("local", ["source-a"], "Compatible", ConversionContainers=["Mp4", "Mkv"])
    try:
        before = film.files("source-a")
        film.sync("local")
        film.holds("local", "mkv", "the film arrives as an MKV")
        streams = film.probe("local", "mkv")
        expect([s["codec_name"] for s in streams] == ["h264", "aac", "hdmv_pgs_subtitle"], f"with its image subtitle ({[s['codec_name'] for s in streams]})")
        row = film.row("local")
        expect(row["ConvertedSize"] and "MP4/MKV" in row["ConversionFormat"], f"the row knows it is converted, and by what ({row['ConvertedSize']}, {row['ConversionFormat']})")
        film.take("source-b", ["local", "source-a"])
        film.sync("source-b")
        expect([f[0] for f in film.files("source-b").values()] == [f[0] for f in film.files("source-a").values()], "a third server takes the original, which has the same name")
        film.settled(["local", "source-b"], "scans write nothing")
        film.take("source-b", ["source-a"], "Compatible")
        shutil.rmtree(film.folder("source-b"))
        film.b.post("/Zooid/Config/Tables/All/Reset", None, expect=None)
        rescan_until(film.b, "Movie", film.needle, False, "the third server has no copy")
        film.sync("source-b")
        if not film.files("source-b"):
            film.b.post("/Zooid/Sync/Content/Items/Queue", {"SourceItemIds": [film.row("source-b")["SourceItemId"]]}, expect=200)
            film.sync("source-b")
        film.holds("source-b", "mp4", "a server that takes MP4 alone gets an MP4")
        expect(before == film.files("source-a"), "the original is untouched")
    finally:
        film.cleanup()


class ConvertedPlay:
    """A film linked on local whose source converts it while it plays, read the way a browser does."""

    PROFILE = {"MaxStreamingBitrate": 120000000, "DirectPlayProfiles": [], "CodecProfiles": [], "ContainerProfiles": [], "SubtitleProfiles": [{"Format": "vtt", "Method": "External"}],
               "TranscodingProfiles": [{"Container": "mp4", "Type": "Video", "VideoCodec": "h264,hevc,av1", "AudioCodec": "aac,ac3,eac3,opus,flac", "Protocol": "hls", "Context": "Streaming", "MinSegments": 1, "BreakOnNonKeyFrames": False}]}

    def __init__(self, creds, apis, profile="Compatible", extension="mkv", seconds=60, needle=None, image=False):
        """Initializes the film's title and the profile local plays in."""
        self.image = image
        self.creds, self.a, self.local = creds, apis["source-a"], apis["local"]
        self.needle = needle or f"Play {uuid.uuid4().hex[:6]}"
        self.title, self.profile, self.extension, self.seconds = f"{self.needle} (2024)", profile, extension, seconds
        self.source_folder = os.path.join(STATE, "media", "source-a", "Movies", self.title)
        self.folder = os.path.join(STATE, "media", "local", "Movies", self.title)
        self.item, self.token = None, None

    def setup(self, use="Streams", streams=2, **flags):
        """Writes a film whose picture tells the time, links it on local, and has both sides convert streams."""
        for server in (self.a, self.local):
            wait_scans_idle(server)
        # Local links before the film is there, since a live change would otherwise bring it as a copy.
        configure_server(self.creds, self.a, "source-a", [], ConvertDownloads=True, ConvertMaxStreams=streams)
        set_linking(self.a, "local", True)
        self.take(use, **flags)
        os.makedirs(self.source_folder, exist_ok=True)
        # The red in the first columns is the second it was filmed at, times four, so any picture says where it is from.
        picture = f"nullsrc=s=320x180:r=24:d={self.seconds},geq=lum='16+4*floor(T)':cb=128:cr=128"
        # No profile takes MPEG-2 or DTS, and only Compatible does not take HEVC.
        compatible = self.profile == "Compatible"
        codec = ("-c:v", "libx265", "-x265-params", "log-level=error") if compatible else ("-c:v", "mpeg2video", "-q:v", "2")
        sound = f"aevalsrc='0.4*sin(2*PI*(200+10*floor(t))*t)':s=48000:d={self.seconds}"
        ffmpeg(self.source_folder, "-f", "lavfi", "-i", picture, "-f", "lavfi", "-i", sound, "-map", "0:v", "-map", "1:a", "-map", "1:a", *codec, "-pix_fmt", "yuv420p",
               "-c:a:0", "ac3", "-c:a:1", "aac" if compatible else "dca", "-strict", "-2", "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=ger", f"/out/{self.title}.{self.extension}")
        if self.image:
            add_image_subtitle(self.source_folder, f"{self.title}.{self.extension}")
        rescan_until(self.a, "Movie", self.needle, True, "source-a lists the film")
        run_task(self.local, "ZooidUpdateTables")
        run_task(self.local, "ZooidDownloadContent")
        rescan_until(self.local, "Movie", self.needle, True, "local lists the link")
        self.item = find_item(self.local, "Movie", self.needle)
        wait_until(lambda: (self.local.get(f"/Items/{self.item['Id']}?userId={self.user()}").get("RunTimeTicks") or 0) > 0, 150, "the link has its media info")
        return self

    def take(self, use="Streams", profile=None, **flags):
        """Sets what local has converted, and keeps the library as links."""
        configure_server(self.creds, self.local, "local", ["source-a"], **{"EnableContentSync": True, "DownloadNewContentMode": "Enabled", "ReplaceExistingContentMode": "Enabled", "MinimumFreeDiskSpaceGb": 0,
                         "FullScanIntervalHours": 0, "LinkCacheSizeGb": 0, **video_profile(profile or self.profile), "ConversionUse": use, **flags})
        set_storage(self.local, "source-a", "Movies", "Link")

    def user(self):
        """Returns the user who plays on local."""
        return self.creds["servers"]["local"]["userId"]

    def play(self, api=None, user=None, audio=None, subtitle=None):
        """Presses play and returns the one source offered."""
        api = api or self.local
        body = {"DeviceProfile": self.PROFILE, "EnableDirectPlay": False, "EnableDirectStream": True, "EnableTranscoding": True}
        if audio is not None:
            body.update({"AudioStreamIndex": audio, "MediaSourceId": self.item["Id"]})
        if subtitle is not None:
            body.update({"SubtitleStreamIndex": subtitle, "MediaSourceId": self.item["Id"]})
        sources = api.post(f"/Items/{self.item['Id']}/PlaybackInfo?userId={user or self.user()}", body, expect=200)[1]["MediaSources"]
        assert len(sources) == 1, f"one version is offered ({[s['Id'] for s in sources]})"
        return sources[0]

    def segments(self, api, source):
        """Reads the playlist of a play and returns the address of its header and of each segment."""
        base = source["TranscodingUrl"]
        assert base, f"the play has a stream ({source})"
        master = api.call("GET", base, raw=True)[1].decode()
        folder = base.split("?")[0].rsplit("/", 1)[0] + "/"
        main = folder + next(l for l in master.splitlines() if l and not l.startswith("#"))
        lines = api.call("GET", main, raw=True)[1].decode().splitlines()
        folder = main.split("?")[0].rsplit("/", 1)[0] + "/"
        header = next(l.split('"')[1] for l in lines if l.startswith("#EXT-X-MAP"))
        lengths = [float(l[8:].split(",")[0]) for l in lines if l.startswith("#EXTINF:")]
        parts = [folder + l for l in lines if l and not l.startswith("#")]

        # The sound can outlast the picture by a moment, which leaves a last segment with nothing to see.
        return (folder + header, parts[:-1], lengths[:-1]) if lengths[-1] < 0.5 else (folder + header, parts, lengths)

    def watch(self, source, index, api=None):
        """Reads one segment of a play. Returns its codecs, its first picture's brightness, the second it should be from, and when its picture and sound start."""
        api = api or self.local
        header, parts, lengths = self.segments(api, source)
        got = [api.call("GET", url, raw=True, timeout=120) for url in (header, parts[index])]
        assert all(status == 200 for status, _ in got), f"the segment is served ({[s for s, _ in got]})"
        folder = os.path.join(STATE, "media", "local", "probe")
        os.makedirs(folder, exist_ok=True)
        name = uuid.uuid4().hex + ".mp4"
        try:
            with open(os.path.join(folder, name), "wb") as f:
                f.write(b"".join(body for _, body in got))
            tool = "/usr/lib/jellyfin-ffmpeg/ffprobe"
            out = run(["docker", "exec", "zooid-it-local", tool, "-v", "error", "-show_entries", "stream=codec_type,codec_name,color_transfer,start_time,channels", "-of", "json", f"/media/probe/{name}"], capture=True)
            streams = {s["codec_type"]: s for s in json.loads(out.stdout)["streams"]}
            light = run(["docker", "exec", "zooid-it-local", tool, "-v", "error", "-f", "lavfi", "-i", f"movie=/media/probe/{name},signalstats", "-read_intervals", "%+#1", "-show_entries", "frame_tags=lavfi.signalstats.YAVG", "-of", "csv=p=0"], capture=True)
            return streams, float(light.stdout.split()[0].strip(",")), sum(lengths[:index])
        finally:
            shutil.rmtree(folder, ignore_errors=True)

    @staticmethod
    def lit(light, at):
        """Returns whether a picture is as bright as the film is at a second. The brightness starts over every 64 seconds."""
        return abs(light - (16 + 4 * int(at + 0.01)) % 256) < 2.5

    def working(self):
        """Returns how many ffmpeg processes source-a runs to convert streams."""
        found = run(["docker", "exec", "zooid-it-source-a", "sh", "-c", "for p in /proc/[0-9]*/cmdline; do tr '\\0' ' ' < $p 2>/dev/null; echo; done | grep '[c]onverted-streams' | grep -vc 'for p in'"], capture=True, check=False)
        return int(found.stdout.strip() or 0)

    def cleanup(self):
        """Removes the film and puts both servers back."""
        for name, api in (("source-a", self.a), ("local", self.local)):
            configure_server(self.creds, api, name, [], MissingContentAction="Keep")
        shutil.rmtree(self.source_folder, ignore_errors=True)
        shutil.rmtree(self.folder, ignore_errors=True)
        for api in (self.a, self.local):
            rescan_until(api, "Movie", self.needle, False, "the film is gone")
        configure_local(self.creds, self.local, ["source-a", "source-b"], FullScanIntervalHours=24)
        run_task(self.local, "ZooidUpdateTables")


def scenario_convert_streams_image(creds, apis):
    """A converted stream lists the film's image subtitle. Picking it plays the original with the subtitle in the picture, and leaving it off converts again."""
    film = ConvertedPlay(creds, apis, image=True).setup()
    try:
        def codec(source):
            return next(s["Codec"] for s in source["MediaStreams"] if s["Type"] == "Video")

        source = film.play()
        image = [s for s in source["MediaStreams"] if s["Type"] == "Subtitle"]
        expect(codec(source) == "h264" and len(image) == 1 and image[0]["DeliveryMethod"] == "Encode", f"the converted stream lists it ({codec(source)}, {[(s['Codec'], s.get('DeliveryMethod')) for s in image]})")
        picked = film.play(subtitle=image[0]["Index"])
        expect(codec(picked) == "hevc" and f"SubtitleStreamIndex={image[0]['Index']}" in picked["TranscodingUrl"], f"picking it plays the original ({codec(picked)})")
        plain = film.watch(film.play(), 0)[1]
        shown = film.watch(film.play(subtitle=image[0]["Index"]), 0)
        expect(shown[0]["video"]["codec_name"] in ("h264", "hevc"), f"and it plays ({shown[0]['video']['codec_name']}, {shown[1]} against {plain})")
        expect(codec(film.play(subtitle=-1)) == "h264", "with no subtitle the converted stream plays again")
    finally:
        film.cleanup()


def scenario_convert_streams(creds, apis, profile, video, sounds, extension="mkv"):
    """A link plays converted by its source, at the right place wherever the viewer jumps, and the link itself never changes."""
    film = ConvertedPlay(creds, apis, profile, extension).setup()
    try:
        link = os.path.join(film.folder, f"{film.title}.strm")
        row = next(r for r in all_rows(film.local) if film.needle in r["SourcePath"])
        before = (open(link).read(), row["SourceSize"], film.local.get(f"/Items/{film.item['Id']}?userId={film.user()}&fields=MediaSources")["MediaSources"][0]["Size"])

        run(["docker", "exec", "zooid-it-local", "touch", "/tmp/zooid-play"])
        source = film.play()
        expect(source["Id"].replace("-", "") == film.item["Id"].replace("-", "") and source.get("Path") is None and "/Zooid/" not in json.dumps(source) and "?k=" not in json.dumps(source),
               "the play shows the link's own version, with no address")
        expect([s["Codec"] for s in source["MediaStreams"] if s["Type"] in ("Video", "Audio")] == [video, *sounds], f"it is described as {video} with {sounds} ({[s['Codec'] for s in source['MediaStreams']]})")
        last = len(film.segments(film.local, source)[1]) - 1
        for index in (0, 1, last // 2, last - 1, 2, last):
            streams, light, second = film.watch(source, index)
            right = (streams["video"]["codec_name"], streams["audio"]["codec_name"]) == (video, sounds[0])
            expect(right and abs(light - (16 + 4 * int(second + 0.01))) < 2.5, f"segment {index} is {video} and {sounds[0]}, from second {int(second)} ({streams['video']['codec_name']}, {streams['audio']['codec_name']}, second {(light - 16) / 4:.1f})")
            apart = abs(float(streams["video"]["start_time"]) - float(streams["audio"]["start_time"]))
            expect(apart < 0.1, f"picture and sound start together ({apart:.3f} s apart)")

        encoding = run(["docker", "exec", "zooid-it-local", "sh", "-c", "for p in /proc/[0-9]*/cmdline; do tr '\\0' ' ' < $p 2>/dev/null; echo; done | grep '[m]ain.mpd' | grep -v 'for p in' | grep -vc 'codec:v:0 copy'"], capture=True, check=False).stdout.strip()
        logs = run(["docker", "exec", "zooid-it-local", "sh", "-c", "find /config/log -name 'FFmpeg*' -newer /tmp/zooid-play | xargs grep -l 'Converted/' | xargs grep -hc 'codec:v:0 lib'"], capture=True, check=False).stdout.split()
        expect(encoding == "0" and logs and set(logs) == {"0"}, f"local hands the picture on as it is and encodes nothing ({encoding}, {logs})")

        tracks = [s for s in source["MediaStreams"] if s["Type"] == "Audio"]
        german = film.play(audio=tracks[1]["Index"])
        expect(f"AudioStreamIndex={tracks[1]['Index']}" in german["TranscodingUrl"], "the second sound track can be picked")
        expect(film.watch(german, 1)[0]["audio"]["codec_name"] == sounds[1], "and it plays")

        run_task(film.local, "ZooidUpdateTables")
        run_task(film.local, "ZooidDownloadContent")
        row = next(r for r in all_rows(film.local) if film.needle in r["SourcePath"])
        after = (open(link).read(), row["SourceSize"], film.local.get(f"/Items/{film.item['Id']}?userId={film.user()}&fields=MediaSources")["MediaSources"][0]["Size"])
        expect(before == after and row["Status"] == "Synced" and row["SourceSize"] == os.path.getsize(os.path.join(film.source_folder, f"{film.title}.{extension}")), f"the link, its row, and its size stay the original's ({before[1:]}, {after[1:]}, {row['Status']})")
    finally:
        film.cleanup()


def scenario_convert_without_its_hardware(creds, apis):
    """A source is set to hardware it does not have. Downloads and streams still arrive converted, from the software encoder."""
    a = apis["source-a"]
    before = a.get("/System/Configuration/encoding")
    a.post("/System/Configuration/encoding", {**before, "HardwareAccelerationType": "nvenc", "EnableHardwareEncoding": True}, expect=204)
    try:
        scenario_convert_streams(creds, apis, "Compatible", "h264", ("aac", "aac"))
        film = ConvertedFilm(creds, apis, codec="libx265").setup()
        try:
            film.take("local", ["source-a"], "Compatible")
            film.sync("local")
            film.holds("local", "mp4", "the film arrives converted")
            expect(film.probe("local", "mp4")[0]["codec_name"] == "h264", "in the wanted codec")
        finally:
            film.cleanup()
        logs = run(["docker", "exec", "zooid-it-source-a", "sh", "-c", "cat /config/log/log_*.log"], capture=True, check=False).stdout
        expect("for a stream again in software" in logs, "the stream tried the hardware first")
        expect(re.search(r"Converting \S.* again in software", logs.replace("for a stream again in software", "")), "and so did the download")
    finally:
        a.post("/System/Configuration/encoding", before, expect=204)


def scenario_convert_streams_limits(creds, apis):
    """Each thing that keeps a stream from being converted plays the original, two viewers are apart, and the source stops when nobody watches."""
    film = ConvertedPlay(creds, apis, seconds=300).setup(streams=1)
    a, local = film.a, film.local
    viewer = Api("local-viewer", SERVERS["local"]["port"], "viewer-streams")
    _, auth = viewer.post("/Users/AuthenticateByName", {"Username": "viewer", "Pw": ""}, expect=200)
    viewer.token = auth["AccessToken"]
    second = creds["servers"]["local"]["viewerId"]

    def codec(source):
        """Returns the codec a play was offered in."""
        return next(s["Codec"] for s in source["MediaStreams"] if s["Type"] == "Video")

    try:
        mine = film.play()
        expect(codec(mine) == "h264", "the first viewer's play is converted")
        offered = codec(film.play(viewer, second))
        expect(offered == "hevc", f"a second viewer gets the original while the source converts as many as it may ({offered})")
        configure_server(creds, a, "source-a", [], ConvertDownloads=True, ConvertMaxStreams=2)
        set_linking(a, "local", True)
        mine, theirs = film.play(), film.play(viewer, second)
        expect((codec(mine), codec(theirs)) == ("h264", "h264"), "with room for two, both are converted")
        ahead, behind = film.watch(mine, 40), film.watch(theirs, 2, viewer)
        expect(all(film.lit(light, at) for _, light, at in (ahead, behind)), f"and each is at a place of their own ({ahead[1:]}, {behind[1:]})")

        # A jump starts ffmpeg again in the middle, and everything after it has to follow on, up to the end.
        after = [film.watch(mine, index)[1:] for index in (41, 44, 48)]
        expect(all(film.lit(light, at) and abs(at - 6 * index) < 0.2 for (light, at), index in zip(after, (41, 44, 48))), f"what follows a jump plays on to the end ({after})")

        static = local.post(f"/Items/{film.item['Id']}/PlaybackInfo?userId={film.user()}", {}, expect=200)[1]["MediaSources"][0]
        status, _, body = http(local, "GET", f"/Videos/{film.item['Id']}/stream?static=true&mediaSourceId={static['Id']}", timeout=120)
        with open(os.path.join(film.source_folder, f"{film.title}.mkv"), "rb") as f:
            expect(status == 200 and body == f.read(), "a player that takes the file as it is gets the original, byte for byte")

        wait_until(lambda: film.working() == 0, 200, "the source stops converting once nobody watches")
        streams, light, at = film.watch(mine, 41)
        expect(film.lit(light, at), f"a viewer who comes back goes on where they were ({light}, {at}, {streams['video']['codec_name']})")

        film.take("Downloads")
        expect(codec(film.play()) == "hevc", "with Convert set to Downloads, the original plays")
        film.take("All")
        expect(codec(film.play()) == "h264", "with Downloads and streams, it is converted again")
        configure_server(creds, a, "source-a", [], ConvertDownloads=False)
        set_linking(a, "local", True)
        expect(codec(film.play()) == "hevc", "with the source's switch off, the original plays")
        configure_server(creds, a, "source-a", [], ConvertDownloads=True)
        set_linking(a, "local", True)
        mine = film.play()
        restart_container("source-a", a)
        wait_until(lambda: local.post(f"/Items/{film.item['Id']}/PlaybackInfo?userId={film.user()}", {"DeviceProfile": film.PROFILE})[0] == 200, 90, "after the source restarts, the link plays")
        mine = film.play()
        expect(codec(mine) == "h264" and film.lit(*film.watch(mine, 20)[1:3]), "and is converted")
        left = run(["docker", "exec", "zooid-it-source-a", "sh", "-c", "find / -path /proc -prune -o -type d -name converted-streams -print 2>/dev/null | xargs -I{} find {} -mindepth 1 -maxdepth 1 | wc -l"], capture=True, check=False).stdout.strip()
        expect(int(left or 0) <= 1, f"the source keeps no folder from before the restart ({left})")
    finally:
        film.cleanup()


SCENARIOS = [
    ("history: an offered and matched user syncs, and nobody else", scenario_history),
    ("history: waits while the other server is not set to Sync", lambda c, a: scenario_history_needs_sync(c, a, "Sync", "Pull")),
    ("history: waits while this server is not set to Sync", lambda c, a: scenario_history_needs_sync(c, a, "Pull", "Sync")),
    ("content priority across two sources, movies and a show", scenario_content_priority),
    ("content: ranking another server first keeps the held copy", scenario_reorder_keeps_held),
    ("connections: a join code that waits, a used code, and an introduction", scenario_connections_join_introduce),
    ("connections: disconnecting ends it on both sides and keeps copies", scenario_connections_disconnect),
    ("content: a split mapping places title folders and keeps a show on one disk", scenario_content_split_mapping),
    ("content: a mapping takes every folder of their library but those left out", scenario_content_source_folders),
    ("content: a title deleted here by hand stays away", scenario_content_hand_deletion),
    ("content: the version rule takes the higher resolution", scenario_content_version_rule),
    ("converted: a third server takes the original, never the smaller copy", scenario_convert_pool),
    ("converted: a third server takes the original when both files share one name and id", lambda c, a: scenario_convert_pool(c, a, "mp4")),
    ("converted: a copy is passed on and gives way to the original", scenario_convert_passed_on),
    ("converted: a copy of the same name and id gives way to the original", lambda c, a: scenario_convert_passed_on(c, a, "mp4")),
    ("converted: a link streams the original, never a converted copy", scenario_convert_links),
    ("converted: two servers that sync both ways", scenario_convert_two_way),
    ("converted: the source's switch, a table reset, and a hand deletion", scenario_convert_settings),
    ("converted: metadata and history match a converted copy", scenario_convert_matches),
    ("converted: every profile, a restart, and a damaged file", scenario_convert_profiles),
    ("converted: an image subtitle stays, in an MKV", scenario_convert_image_subtitles),
    ("engine: a copy in the wanted settings is shared, and an outdated one never", scenario_engine_shares),
    ("engine: the same when both files share one name and id", lambda c, a: scenario_engine_shares(c, a, "mp4")),
    ("engine: other settings, each fallback, and no profile", scenario_engine_settings),
    ("engine: a ring where every server converts comes to rest", scenario_engine_ring),
    ("engine: a copy that passed through two servers never reaches its source", scenario_engine_chain),
    ("engine: a link plays another server's converted copy", scenario_engine_streams),
    ("converted streams: Compatible plays and seeks", lambda c, a: scenario_convert_streams(c, a, "Compatible", "h264", ("aac", "aac"))),
    ("converted streams: Modern plays and seeks from a transport stream", lambda c, a: scenario_convert_streams(c, a, "Modern", "hevc", ("ac3", "ac3"), "ts")),
    ("converted streams: Advanced plays and seeks", lambda c, a: scenario_convert_streams(c, a, "Advanced", "av1", ("ac3", "eac3"))),
    ("converted streams: picking an image subtitle plays the original", scenario_convert_streams_image),
    ("converted streams: a source set to hardware it lacks converts in software", scenario_convert_without_its_hardware),
    ("converted streams: limits, two viewers, settings, and a restart", scenario_convert_streams_limits),
    ("metadata, images, and people carry over by type", scenario_metadata_by_type),
    ("people sync carries bios and images", scenario_people_sync),
    ("metadata and people hints, newest edit wins, scan keeps newer local", scenario_item_hints),
    ("content hints across the pool", scenario_content_hints),
    ("file changes: renames, new containers, rewrites, and removals reach a copy", lambda c, a: scenario_file_changes(c, a, "Copy")),
    ("file changes: renames, new containers, rewrites, and removals reach a link", lambda c, a: scenario_file_changes(c, a, "Link")),
    ("auth: operator routes need an administrator and peer routes need a signature", scenario_peer_endpoint_auth),
    ("hints: connection check reads a connected server and a refusal", scenario_check_link),
    ("hints: push responses, paused peers, declined hints, activity entries", scenario_push_responses),
    ("queue: failed changes are retried or dismissed together", scenario_queue_failed_rows),
    ("dashboard bulk and status endpoints", scenario_dashboard_endpoints),
    ("removed files set to Ignore hide whole titles only", scenario_removed_files_ignore),
    ("links stream from the source and match across servers", scenario_links),
    ("links: seeking reads exactly the bytes asked for", scenario_link_ranges),
    ("links: media info, images, per user direct play, and the link check", scenario_link_care),
    ("links: a played link is cached and plays from the cache", scenario_link_cache),
    ("links: compatibility mode streams to a player that sends no token", scenario_link_compatibility),
    ("links: the Download button saves the file a link stands in for", scenario_link_download),
    ("links: cache rules and the stream limit", scenario_link_cache_rules),
    ("links: the speed limit of a connection", scenario_link_speed),
    ("links: every version is linked, and a bitrate limit picks one", scenario_link_versions),
    ("links: a film added on the source arrives as links on a hint", scenario_link_hints),
    ("links: hints across a pool of three link episodes and respect priority", scenario_link_hints_pool),
    ("links: a link is not passed on to a third server", scenario_link_not_reshared),
    ("links: transcoding a link to HLS", scenario_link_hls),
    ("links: hostile requests are refused", scenario_link_hostile),
    ("links: a content scan updates an old link address", scenario_link_old_address),
    ("links: a source that is down", scenario_link_source_down),
    ("links: restarts keep links working", scenario_link_restarts),
    ("connections: a restart after a failed scan keeps every connection", scenario_restart_keeps_failed_scan),
    ("links: a rename on the source moves the link", scenario_link_rename),
    ("links: a removed film takes its link", scenario_link_deleted),
    ("links: two files differing only by extension", scenario_link_collision),
    ("links: a user's own .strm is left alone", scenario_link_users_strm),
    ("links: a full disk never stops links", scenario_link_full_disk),
    ("links: parallel streams respect the limit", scenario_link_parallel_limit),
    ("links: a second source stands in when the first cannot", scenario_link_fallback),
    ("links: songs link at the audio route, show their details and play", scenario_link_songs),
    ("links: subtitles inside an MKV", scenario_link_embedded_subtitles),
    ("chaos: the source is killed mid-stream", scenario_chaos_kill_source_midstream),
    ("chaos: tampered, emptied, and deleted links", scenario_chaos_tampered_links),
    ("chaos: the link key is lost", scenario_chaos_key_lost),
    ("chaos: linking is turned off mid-stream", scenario_chaos_linking_off_midstream),
    ("chaos: a storm of plays and seeks", scenario_chaos_storm),
    ("chaos: malformed requests at every route", scenario_chaos_fuzz_routes),
    ("chaos: three hundred links at once", scenario_chaos_scale),
    ("pool: a chain of servers that do not all know each other", scenario_pool_chain),
    ("pool: a ring of equals carries a missed change by scan", scenario_pool_ring_missed),
    ("pool: by rank, only the highest ranked server is heard", scenario_pool_rank),
    ("depot: a pool cache fills and serves a linking server", scenario_depot),
    ("content: a Books library syncs audiobooks and ebooks", scenario_content_books),
    ("reverse proxy: signed calls, links, and copies through nginx", scenario_reverse_proxy),
    ("address lock: an address, a range, and a host name", scenario_address_lock),
]

_failures = []
_checks = 0


def expect(condition, message):
    """Records one check and logs whether it passed."""
    global _checks
    _checks += 1
    if condition:
        log(f"   ok   {message}")
    else:
        log(f"   FAIL {message}")
        _failures.append(message)


def run_scenarios(creds, apis):
    """Runs every scenario, or only those whose title contains one of the words given after the command."""
    if sys.platform == "darwin":
        # The waits here pause with the pool while a Mac sleeps, but a sleeping Mac also drops connections, so it is kept awake until this ends.
        subprocess.Popen(["caffeinate", "-is", "-w", str(os.getpid())])
    POOL_APIS.clear()
    POOL_APIS.update(apis)
    # Every scenario starts on a pool whose servers are all connected, the way setup left it.
    connect_pool(creds, apis, list(apis))
    only = [w.lower() for w in sys.argv[2:]]
    for title, fn in SCENARIOS:
        if only and not any(w in title.lower() for w in only):
            continue
        log(f"== scenario: {title}")
        before = len(_failures)
        try:
            fn(creds, apis)
        except Exception as ex:  # noqa: BLE001 report and continue to the next scenario
            log(f"   ERROR {type(ex).__name__}: {ex}")
            _failures.append(f"{title}: {ex}")
        if len(_failures) == before:
            log("   passed")
    log(f"== {_checks - len(_failures)} of {_checks} checks passed")
    if _failures:
        log("== failures:")
        for f in _failures:
            log(f"   - {f}")
        return 1
    return 0


# --------------------------------------------------------------------------------------------------
# Commands
# --------------------------------------------------------------------------------------------------

def plugin_fingerprint():
    """Returns a hash of the built plugin DLL, or None when there is no build."""
    dll = os.path.join(PLUGIN_DIR, "Jellyfin.Plugin.Zooid.dll")
    if not os.path.exists(dll):
        return None
    import hashlib
    with open(dll, "rb") as f:
        return hashlib.sha256(f.read()).hexdigest()


def cmd_up():
    """Builds the plugin, starts the pool, and returns the credentials and a client for every server."""
    before = plugin_fingerprint()
    folder = build_plugin()
    os.makedirs(STATE, exist_ok=True)
    seed_media()
    log("== starting the pool")
    compose("up", "-d", "--remove-orphans", folder=folder)
    if before is not None and before != plugin_fingerprint():
        # The DLL is bind mounted, so a rebuilt plugin only loads after a restart.
        log("== plugin changed, restarting the pool")
        compose("restart")
    creds, apis = setup_pool()
    log("== pool ready")
    for name, spec in SERVERS.items():
        log(f"   {name}: http://localhost:{spec['port']}  admin / (password in {CREDS})")
    return creds, apis


def cmd_test():
    """Starts the pool and runs every scenario."""
    creds, apis = cmd_up()
    return run_scenarios(creds, apis)


def cmd_scenarios():
    """Runs the scenarios against a pool that is already running."""
    creds = load_creds()
    apis = {}
    for name in SERVERS:
        api = connect(name)
        api.wait_ready(60)
        status, auth = api.post("/Users/AuthenticateByName", {"Username": "admin", "Pw": creds["password"]}, expect=200)
        api.token = auth["AccessToken"]
        apis[name] = api
    return run_scenarios(creds, apis)


def cmd_down():
    """Stops the pool and keeps its state."""
    compose("down", "--remove-orphans")


def cmd_reset():
    """Stops the pool and deletes its state, media, and credentials."""
    compose("down", "--remove-orphans", "-v")
    shutil.rmtree(STATE, ignore_errors=True)
    shutil.rmtree(PLUGIN_DIR, ignore_errors=True)
    shutil.rmtree(PUBLISH_DIR, ignore_errors=True)
    log("== state removed")


def main():
    """Runs the command named on the command line."""
    command = sys.argv[1] if len(sys.argv) > 1 else "test"
    commands = {"test": cmd_test, "up": cmd_up, "down": cmd_down, "reset": cmd_reset, "scenarios": cmd_scenarios}
    if command not in commands:
        raise SystemExit(__doc__)
    result = commands[command]()
    sys.exit(result if isinstance(result, int) else 0)


if __name__ == "__main__":
    main()
