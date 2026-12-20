"""Build the production mod and test helpers, and reserve fresh offline profiles."""

import hashlib
import json
import os
import shutil
import subprocess
import warnings
import zipfile
from contextlib import contextmanager
from pathlib import Path

from bridge import data_dir, discovery


ROOT = Path(__file__).resolve().parents[2]
PACKAGE_SHA256 = "9099f5ba7965e5a3071936dba0bedecbd21a14e95f3f935eafa870f80476874c"
UNLIMITED_SHA256 = "77a5b360c494e6190524da5a32ccf72c36317531afbfaba85c43540270bdfffa"
GAME_DATA = "data_sts2_windows_x86_64"
EXE = "SlayTheSpire2.exe"


def stage_lobby(lab, package, ritsulib=None):
    """Install one expansion in the test copies only. Keep its network protocol separate from Advisor."""
    if package is None:
        return []
    mods = lab / "mods"
    if package.is_file():
        if hashlib.sha256(package.read_bytes()).hexdigest() != UNLIMITED_SHA256:
            raise ValueError("Expected the original Sts2Unlimited.zip from v2.0.2")
        with zipfile.ZipFile(package) as archive:
            for name in ("Sts2Unlimited.json", "sts2unlimited.dll", "Sts2Unlimited.pck", "icon.svg"):
                archive.extract(name, mods / "sts2unlimited")
        return ["sts2unlimited"]

    if not ritsulib:
        raise ValueError("Multiplayer Limit Break requires --ritsulib <RitsuLib directory>")
    ids = []
    for folder, name in ((ritsulib, "STS2-RitsuLib"), (package, "STS2-MultiplayerLimitBreak")):
        manifest = json.loads((folder / "mod_manifest.json").read_text(encoding="utf-8-sig"))
        if manifest["id"] != name or not (folder / f"{name}.dll").is_file():
            raise ValueError(f"Expected {name} in {folder}")
        shutil.copytree(folder, mods / name)
        ids.append(name)
        print(f"Staged {name} {manifest['version']}", flush=True)
    return ids


def stage(work, game, package):
    release = json.loads((game / "release_info.json").read_text(encoding="utf-8-sig"))
    if release["version"] != "v0.115.0":
        raise ValueError(f"Expected v0.115.0, installed {release['version']}")
    if hashlib.sha256(package.read_bytes()).hexdigest() != PACKAGE_SHA256:
        raise ValueError("Expected the original sts2-mcp.0.1.0.nupkg from NuGet")
    prefix = "tools/net9.0/any/bridge-src/"
    with zipfile.ZipFile(package) as archive:
        for member in archive.namelist():
            if member.startswith(prefix):
                archive.extract(member, work)

    # Copy immutable game files only. Never deploy test mods into the Steam library.
    lab = work / "game"
    lab.mkdir()
    for name in [EXE, "SlayTheSpire2.pck", "release_info.json", "steam_appid.txt"]:
        if name != "steam_appid.txt" or (game / name).exists():
            shutil.copyfile(game / name, lab / name)
    for lib in game.glob("*.dll"):
        shutil.copyfile(lib, lab / lib.name)
    shutil.copytree(game / GAME_DATA, lab / GAME_DATA)

    projects = {"Sts2Bridge": work / prefix / "Sts2Bridge", "SpireAdvisor": ROOT / "mod",
                "TestEnetPort": Path(__file__).parent / "port_override"}
    for name, src in projects.items():
        build = work / "built" / name
        subprocess.run(["dotnet", "build", src / f"{name}.csproj", "-c", "Release", "-v:q",
                        "--artifacts-path", work / "artifacts", "-o", build, f"-p:Sts2Dir={game}"],
                       check=True)
        dest = lab / "mods" / name
        dest.mkdir(parents=True)
        shutil.copyfile(build / f"{name}.dll", dest / f"{name}.dll")
        shutil.copyfile(src / f"{name}.json", dest / f"{name}.json")
    shutil.copytree(ROOT / "vocab", lab / "mods/SpireAdvisor/vocab")
    return lab, list(projects)


def game_copy(lab, slot, config):
    # Only link files in our temporary build. Give every instance its own writable config.
    dest = lab.parent / slot.name
    shutil.copytree(lab, dest, copy_function=os.link)
    config_file = dest / "mods/SpireAdvisor/SpireAdvisor.config.json"
    config_file.write_text(json.dumps(config), encoding="utf-8")
    shutil.copyfile(config_file, slot / "initial-config.json")
    return dest


def check_udp(pid, expected_port=None):
    output = subprocess.check_output(["netstat.exe", "-ano", "-p", "UDP"],
                                     creationflags=subprocess.CREATE_NO_WINDOW)
    addresses = [row[1].decode() for line in output.splitlines()
                 if len(row := line.split()) == 4 and row[0] == b"UDP" and row[-1] == str(pid).encode()]
    if not addresses or not all(addr.startswith("127.0.0.1:") for addr in addresses):
        raise RuntimeError(f"PID {pid}: expected loopback UDP only, got {addresses}")
    if expected_port and f"127.0.0.1:{expected_port}" not in addresses:
        raise RuntimeError(f"PID {pid}: expected UDP {expected_port}, got {addresses}")
    return addresses


@contextmanager
def profile(mods, progress, output, windowed=False):
    # Use only new IDs with their own TCP ports. Never reuse an MCP profile or a queued command.
    base = data_dir() / "default"
    base.mkdir(parents=True, exist_ok=True)
    for number in range(1010, 1100):
        folder = base / str(number)
        queue = data_dir() / "bridge/queue" / str(number)
        if queue.exists():
            continue
        try:
            folder.mkdir()
        except FileExistsError:
            continue
        break
    else:
        raise RuntimeError("No unused offline profile in 1010..1099")
    try:
        settings = dict(schema_version=8, language="eng", skip_intro_logo=True, seen_ea_disclaimer=True,
                        mod_settings=dict(mods_enabled=True, mod_list=[
                            dict(id=name, is_enabled=True, source="mods_directory") for name in mods]))
        if windowed:
            settings.update(fullscreen=False, window_size={"X": 1280, "Y": 720})
        (folder / "settings.save").write_text(json.dumps(settings), encoding="utf-8")
        if progress:
            saves = folder / "modded/profile1/saves"
            saves.mkdir(parents=True)
            shutil.copyfile(progress, saves / "progress.save")
        yield number
    finally:
        # Archive this run's offline profile (including any history) with its logs.
        if folder.resolve() == base.resolve() / str(number) and not folder.is_symlink():
            shutil.move(folder, output / "profile")
        for path in (queue / "in", queue / "out", queue):
            try:
                path.rmdir()  # empty only
            except OSError:
                pass


@contextmanager
def child(argv, cwd, log, profile_id=None, game_port=None):
    env = dict(os.environ, PYTHONUTF8="1", PYTHONUNBUFFERED="1", SPIRE_ADVISOR_LOG_DIR=str(log.parent))
    if game_port:
        env["STS2_TEST_ENET_PORT"] = str(game_port)
    for key in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS", "NUMEXPR_NUM_THREADS"):
        env[key] = "2"
    with log.open("wb") as out:
        proc = subprocess.Popen(argv, cwd=cwd, env=env, stdout=out, stderr=subprocess.STDOUT,
                                creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            yield proc
        finally:
            if proc.poll() is None:
                proc.terminate()
            proc.wait(timeout=15)
            if profile_id is not None:
                path = discovery(proc.pid)
                try:
                    info = json.loads(path.read_text(encoding="utf-8-sig"))
                    if info["pid"] == proc.pid and info.get("clientId") == profile_id:
                        path.unlink()
                except FileNotFoundError:
                    pass
                except (OSError, ValueError, KeyError, TypeError) as exc:
                    warnings.warn(f"Could not verify or remove {path}: {exc}")
