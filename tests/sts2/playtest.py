"""Windows, STS2 beta v0.115.0. Exercise the production mod through Sts2Bridge."""

import argparse
from contextlib import ExitStack
import json
import os
from pathlib import Path
import re
import socket
import sys
import tempfile
import time

from bridge import Bridge, data_dir, discovery
from sandbox import EXE, ROOT, check_udp, child, game_copy, profile, stage, stage_lobby


def read(path):
    return path.read_text(encoding="utf-8", errors="replace") if path.exists() else ""


def wait(label, check, processes, deadline):
    while time.monotonic() < deadline:
        for proc in processes:
            if proc.poll() is not None:
                raise RuntimeError(f"{label}: PID {proc.pid} exited ({proc.returncode})")
        result = check()
        if result:
            return result
        time.sleep(0.25)
    raise TimeoutError(label)


def menu(api, host, until, speed):
    def click(name):
        paths = until(name, lambda: api.buttons(name))
        if len(paths) != 1:
            raise RuntimeError(f"Ambiguous {name}: {paths}")
        api.call("press", id=paths[0])

    def screen(*names):
        return until("/".join(names), lambda: (s := api.call("screen").get("screen")) in names and s)

    screen("NMainMenu")
    if api.call("speed", set=speed)["speed"] != speed:
        raise RuntimeError(f"Could not set speed to {speed}")
    click("MultiplayerButton")
    if screen("NMultiplayerWarningPopup", "NMultiplayerSubmenu") == "NMultiplayerWarningPopup":
        click("MultiplayerPopup/VerticalPopup/NoButton")  # Ignore on a new offline profile
        screen("NMultiplayerSubmenu")
    click("HostButton" if host else "JoinButton")
    if host and screen("NMultiplayerHostSubmenu", "NCharacterSelectScreen") == "NMultiplayerHostSubmenu":
        click("StandardButton")
    screen("NCharacterSelectScreen")


def ready(api, character, host, until):
    buttons = until("character buttons", lambda: api.call("buttons", match="CharSelectButtons")["buttons"])
    for button in buttons:
        path = button["id"]
        props = api.call("node", path=path)["properties"]
        if props.get("IsLocked") != "False":
            continue
        match = props.get("IsRandom") == "True" if character == "RANDOM" else (
            props.get("Character", "").split(" ")[0] == "CHARACTER." + character)
        if match:
            if props.get("IsSelected") != "True":
                api.call("press", id=path)
                until("character selected", lambda: api.call("node", path=path)["properties"]["IsSelected"] == "True")
            break
    else:
        raise RuntimeError(f"{character} unavailable in this profile. Check --progress or use IRONCLAD.")
    confirm, = until("ready button", lambda: api.buttons("CharacterSelectScreen/ConfirmButton"))
    api.call("press", id=confirm)
    if not host:
        until("ready acknowledged", lambda: api.buttons("UnreadyButton"))


def check_lobby(log, mods):
    for name in mods:
        if not re.search(rf"Finished mod initialization for .* \({re.escape(name)}\)\.", log):
            raise RuntimeError(f"Game did not initialize {name}")
    if "sts2unlimited" in mods and "Sts2Unlimited loaded successfully!" not in log:
        raise RuntimeError("Sts2Unlimited did not apply all lobby patches")
    if "STS2-MultiplayerLimitBreak" in mods and not re.search(
            r"STS2-MultiplayerLimitBreak \S+ loaded with wire protocol", log):
        raise RuntimeError("Multiplayer Limit Break did not start its wire protocol")


def check_team(states, expected_ids=None):
    if not all(s.get("inRun") and s.get("run", {}).get("seed") for s in states):
        return False
    roster = [p["netId"] for p in states[0]["players"]]
    if len(roster) != len(states) or len(set(roster)) != len(states) or len({s["run"]["seed"] for s in states}) != 1:
        raise RuntimeError("Unexpected player count or mismatched seeds")
    seen = []
    for i, state in enumerate(states):
        if state.get("netType") != ("Client" if i else "Host"):
            raise RuntimeError(f"Unexpected network role on instance {i}")
        if [p["netId"] for p in state["players"]] != roster:
            raise RuntimeError("Different rosters")
        local = [p["netId"] for p in state["players"] if p.get("me")]
        if not local:  # LocalContext can still be empty during character asset preloading.
            return False
        if len(local) != 1:
            raise RuntimeError("Multiple local seats in a single game copy")
        seen.append(local[0])
    if set(seen) != set(roster):
        raise RuntimeError("Duplicate local seats")
    if expected_ids and seen != expected_ids:
        raise RuntimeError(f"Expected local IDs {expected_ids}, got {seen}")
    return True


def combat_played(log, players, seat):
    if "autoplay paused:" in log or " ERROR " in log:
        raise RuntimeError(f"Advisor error or autoplay paused on seat {seat}")
    if log.rfind("autoplay paused due to") > log.rfind("autoplay resumed after"):
        return False  # Initial checkpoint may be for another character.
    # Auto Map and forced Combat/auto actions alone do not exercise model choices.
    signature = rf"mp=True P={players} seat={seat}\b"
    decision = re.search(rf"decision #\d+ Ask Combat .*{signature}", log)
    if not decision:
        return False
    click = log.find("autoplay click: Combat ->", decision.end())
    return click != -1 and bool(re.search(rf"decision #\d+ .*{signature}", log[click:]))


def check_logs(slot, players, seat):
    log = read(slot / "advisor.log")
    if not combat_played(log, players, seat):
        raise RuntimeError(f"{slot.name}: incomplete combat check")
    signatures = set(re.findall(r"decision #\d+ .*?mp=(\w+) P=(\d+) seat=(-?\d+)", log))
    if signatures != {("True", str(players), str(seat))}:
        raise RuntimeError(f"{slot.name}: unexpected seat or team size: {signatures}")
    # RitsuLib prints the StateDivergenceMessage type while installing its patches on startup.
    sync_failure = re.compile(rb"state divergence (?:detected|message received)|\bStateDivergence\b|checksum mismatch", re.I)
    with (slot / "game.log").open("rb") as game:
        if any(sync_failure.search(line) for line in game):
            raise RuntimeError(f"{slot.name}: game reported a sync error")


def completed_run(history, seed, players):
    # Each seat started with an empty history. A .run.backup is never a second run.
    for path in history.glob("*.run"):
        try:
            run = json.loads(path.read_text(encoding="utf-8-sig"))
        except (OSError, json.JSONDecodeError):
            continue  # The game may still be writing the file.
        if run["seed"] != seed or len(run["players"]) != players or run["was_abandoned"] is not False:
            raise RuntimeError(f"Wrong run or abandoned game: {path.name}")
        if not isinstance(run["win"], bool):
            raise RuntimeError("History has no win/loss result")
        return run


def check_histories(runs, roster, ascension):
    def route(run):
        # event_choices.variables is saved for the local player only.
        return [[(point["map_point_type"], [(room["room_type"], room.get("model_id"))
                                             for room in point["rooms"]])
                 for point in act] for act in run["map_point_history"]]

    reference = runs[0]
    expected_route = route(reference)
    for run in runs:
        if run["ascension"] != ascension or [str(p["id"]) for p in run["players"]] != roster:
            raise RuntimeError("End-of-run ascension or roster differs from the opening snapshot")
        for field in ("seed", "win", "was_abandoned", "build_id", "game_mode", "acts"):
            if run[field] != reference[field]:
                raise RuntimeError(f"Different histories: {field}")
        if [p["character"] for p in run["players"]] != [p["character"] for p in reference["players"]]:
            raise RuntimeError("Different characters in end-of-run histories")
        if route(run) != expected_route:
            raise RuntimeError("Different map routes in end-of-run histories")


def advisor_config(args):
    return dict(auto_manage_server=False, models_dir=str(args.models),
                multiplayer_advisor_enabled=True, multiplayer_autoplay_enabled=True,
                multiplayer_play_pattern=args.play_pattern,
                multiplayer_recompute_after_teammate_card=not args.no_recompute_after_teammate_card,
                multiplayer_allow_shared_executor_busy=args.allow_shared_executor_busy,
                autoplay_enabled=True, autoplay_auto_restart=False, scan_interval_ms=30,
                autoplay_delay_map_ms=100, autoplay_delay_macro_ms=100,
                autoplay_delay_combat_card_ms=100, autoplay_delay_combat_end_turn_ms=100)


def smoke(args, lab, mods, out, stack):
    lobby_mods = stage_lobby(lab, args.lobby_mod, args.ritsulib)
    mods = mods + lobby_mods
    processes = []
    deadline = time.monotonic() + args.timeout

    def until(label, check):
        return wait(label, check, processes, deadline)

    def backend(folder):
        server_log = folder / "server.log"
        processes.append(stack.enter_context(child([
            sys.executable, "-u", ROOT / "server/advisor_server.py", "--models-dir", args.models,
            "--vocab-dir", ROOT / "vocab", "--host", "127.0.0.1", "--port", "0",
            "--parent-pid", str(os.getpid())], ROOT, server_log)))
        return int(until("inference server", lambda: re.search(
            r"READY listening on tcp://127\.0\.0\.1:(\d+)", read(server_log))).group(1))

    config = advisor_config(args)
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
        probe.bind(("127.0.0.1", args.game_port))
    shared = None if args.per_seat else backend(out)
    logs, copies = [], []
    for i in range(args.players):
        slot = out / ("host" if not i else f"join{i}")
        slot.mkdir()
        port = shared or backend(slot)
        game = game_copy(lab, slot, dict(config, server_port=port))
        gui = i == 0 and args.gui_host
        number = stack.enter_context(profile(mods, args.progress, slot, windowed=gui))
        display = "--windowed" if gui else "--headless"
        proc = stack.enter_context(child(
            [game / EXE, display, "--force-steam=off", f"--clientId={number}"],
            game, slot / "game.log", number, args.game_port))
        processes.append(proc)
        logs.append(slot / "advisor.log")
        print(f"{slot.name}: PID {proc.pid}, {display}, offline profile {number}, inference port {port}", flush=True)
        copies.append((number, proc.pid, slot))

    session = [dict(slot=slot.name, profile=number, pid=pid, lobby_mods=lobby_mods)
               for number, pid, slot in copies]
    (out / "instances.json").write_text(json.dumps(session, indent=2), encoding="utf-8")
    apis = []
    for number, pid, slot in copies:
        until(f"bridge PID {pid}", lambda: discovery(pid).is_file() and "advisor started" in read(slot / "advisor.log"))
        game_log = read(slot / "game.log")
        if f"[TestEnetPort] loopback port={args.game_port}" not in game_log:
            raise RuntimeError(f"PID {pid} did not install the game port override")
        check_lobby(game_log, lobby_mods)
        api = Bridge(pid, number)
        menu(api, not apis, until, args.speed)
        udp = check_udp(pid, args.game_port if not apis else None)
        session[len(apis)]["udp"] = udp
        print(f"{slot.name}: character select, {args.speed}, UDP {udp}", flush=True)
        apis.append(api)
    # All copies must reach character select. Leave the host unready until the last client acknowledges.
    for api in apis[1:]:
        ready(api, args.character, False, until)
    ready(apis[0], args.character, True, until)

    expected = ["1"] + [str(number) for number, _, _ in copies[1:]]

    def snapshot():
        states = [api.call("state") for api in apis]
        if check_team(states, expected):
            return states

    states = until("same run and distinct seats", snapshot)
    for info, state, api in zip(session, states, apis):
        info["speed"] = api.call("speed")["speed"]
        if info["speed"] != args.speed:
            raise RuntimeError(f"Speed changed in {info['slot']}")
        if args.expect_ascension is not None and state["run"]["ascension"] != args.expect_ascension:
            raise RuntimeError(f"Unexpected ascension in {info['slot']}: {state['run']['ascension']}")
    (out / "instances.json").write_text(json.dumps(session, indent=2), encoding="utf-8")
    (out / "start-states.json").write_text(json.dumps(states, indent=2), encoding="utf-8")
    seed = states[0]["run"]["seed"]
    roster = [p["netId"] for p in states[0]["players"]]
    print(f"Seed {seed}, players {roster}", flush=True)

    def played():
        return all(combat_played(read(path), args.players, roster.index(net_id))
                   for path, net_id in zip(logs, expected))

    until("combat inference, autoplay click and following decision on each seat", played)
    if args.observe:
        print(f"Observing for {args.observe}s. Use bridge.py with the PIDs above.", flush=True)
        end = time.monotonic() + args.observe
        wait("observation", lambda: played() and time.monotonic() >= end, processes, end + 5)
    states = wait("final state", snapshot, processes, time.monotonic() + 15)
    if states[0]["run"]["seed"] != seed or [p["netId"] for p in states[0]["players"]] != roster:
        raise RuntimeError("Run or roster changed during the test")
    (out / "states.json").write_text(json.dumps(states, indent=2), encoding="utf-8")
    if args.finish:
        histories = [data_dir() / "default" / str(number) / "modded/profile1/saves/history"
                     for number, _, _ in copies]
        run = wait("run history", lambda: completed_run(histories[0], seed, args.players),
                   processes, time.monotonic() + args.finish)
        print(f"Completed: win={run['win']}, run_time={run['run_time']}s", flush=True)
        # Give clients time to write their own histories before terminating the test processes.
        def client_histories():
            clients = [completed_run(h, seed, args.players) for h in histories[1:]]
            return clients if all(clients) else None

        clients = wait("client histories", client_histories, processes, time.monotonic() + 60)
        check_histories([run, *clients], roster, states[0]["run"]["ascension"])
    for path, net_id in zip(logs, expected):
        check_logs(path.parent, args.players, roster.index(net_id))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=Path(r"C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2"))
    local = Path(os.environ["LOCALAPPDATA"]) / "SpireAdvisor"
    parser.add_argument("--package", type=Path, default=local / "test-tools/sts2-mcp.0.1.0.nupkg")
    parser.add_argument("--models", type=Path, default=local / "models")
    parser.add_argument("--players", type=int, choices=range(2, 9), default=4)
    parser.add_argument("--lobby-mod", type=Path, help="Sts2Unlimited v2.0.2 zip or Multiplayer Limit Break directory")
    parser.add_argument("--ritsulib", type=Path, help="RitsuLib directory for Multiplayer Limit Break")
    parser.add_argument("--gui-host", action="store_true", help="windowed host with headless clients")
    parser.add_argument("--expect-ascension", type=int, choices=range(11), help="verify the profile's multiplayer ascension")
    parser.add_argument("--play-pattern", choices=["seize", "yield", "cooldown"], default="seize")
    parser.add_argument("--no-recompute-after-teammate-card", action="store_true")
    parser.add_argument("--allow-shared-executor-busy", action="store_true")
    parser.add_argument("--speed", choices=["instant", "fast", "normal"], default="instant")
    parser.add_argument("--character", type=str.upper, default="IRONCLAD")
    parser.add_argument("--progress", type=Path, help="copy a progress.save with unlocked characters")
    parser.add_argument("--game-port", type=int, default=33771)
    parser.add_argument("--per-seat", action="store_true", help="one inference server per player")
    parser.add_argument("--timeout", type=int, default=180)
    after = parser.add_mutually_exclusive_group()
    after.add_argument("--observe", type=int, default=0, help="additional seconds for live inspection")
    after.add_argument("--finish", type=int, default=0, help="maximum additional seconds to wait for history")
    args = parser.parse_args()
    if not 1024 <= args.game_port <= 65535 or args.timeout <= 0 or min(args.observe, args.finish) < 0:
        parser.error("Invalid port, timeout or observation time")
    args.models = args.models.resolve()
    if args.players > 4 and not args.lobby_mod:
        args.lobby_mod = local / "test-tools/v2.0.2-Sts2Unlimited.zip"
    if args.lobby_mod and not args.lobby_mod.exists():
        parser.error(f"Missing {args.lobby_mod}. See tests/sts2/README.md or specify --lobby-mod.")
    if args.ritsulib and not (args.lobby_mod and args.lobby_mod.is_dir() and args.ritsulib.is_dir()):
        parser.error("--ritsulib and --lobby-mod must both point to directories for Multiplayer Limit Break")
    if args.lobby_mod and args.lobby_mod.is_dir() and not args.ritsulib:
        parser.error("Multiplayer Limit Break requires --ritsulib")
    if not args.package.is_file():
        parser.error(f"Missing {args.package}. See tests/sts2/README.md or specify --package.")
    if not any(args.models.glob("*.pt")):
        parser.error(f"No checkpoints under {args.models}")
    if args.progress and (args.progress.name != "progress.save" or not args.progress.is_file()):
        parser.error("--progress must point to an existing progress.save")
    out = Path(tempfile.mkdtemp(prefix="sts2-results-"))
    print(f"Logs: {out}", flush=True)
    with tempfile.TemporaryDirectory(prefix="sts2-lab-") as work, ExitStack() as stack:
        lab, mods = stage(Path(work), args.game.resolve(), args.package)
        smoke(args, lab, mods, out, stack)
    print(f"PASS: {args.players} seats, decisions and autoplay. Logs: {out}")


if __name__ == "__main__":
    main()
