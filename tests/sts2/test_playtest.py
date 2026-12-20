"""Offline checks for the multiplayer runner. No game, network or real profiles."""

import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch
import zipfile

from playtest import advisor_config, check_histories, check_lobby, check_logs, check_team, combat_played, completed_run
import sandbox


def team(size=2):
    ids = ["1", *(str(1010 + i) for i in range(1, size))]
    return [
        {"inRun": True, "netType": "Client" if seat else "Host", "run": {"seed": "CCEB87URYY9X"},
         "players": [{"index": i, "netId": net_id, "me": True if i == seat else None}
                     for i, net_id in enumerate(ids)]}
        for seat in range(size)
    ]


class TeamTests(unittest.TestCase):
    def test_seize_without_ally_recompute_or_shared_wait(self):
        config = advisor_config(SimpleNamespace(models=Path("models"), play_pattern="seize",
                                no_recompute_after_teammate_card=True, allow_shared_executor_busy=True))
        self.assertEqual(config["multiplayer_play_pattern"], "seize")
        self.assertFalse(config["multiplayer_recompute_after_teammate_card"])
        self.assertTrue(config["multiplayer_allow_shared_executor_busy"])
        self.assertFalse(config["auto_manage_server"])
        self.assertFalse(config["autoplay_auto_restart"])

    def test_validate_histories_against_initial_roster(self):
        players = [dict(id=1, character="A"), dict(id=1011, character="B")]
        point = dict(map_point_type="boss", rooms=[dict(room_type="boss", model_id="BOSS_A")])
        run = dict(seed="A", win=True, was_abandoned=False, ascension=10, players=players,
                   build_id="v0.115.0", game_mode="standard", acts=["A"], run_time=100,
                   map_point_history=[[point]])
        roster = ["1", "1011"]
        local = dict(point, player_stats=[dict(event_choices=[dict(variables={})])])
        check_histories([run, dict(run, run_time=101, map_point_history=[[local]])], roster, 10)
        other = dict(point, rooms=[dict(room_type="boss", model_id="BOSS_B")])
        for change in (dict(players=players[::-1]), dict(ascension=9), dict(win=False), dict(seed="B"),
                       dict(map_point_history=[[other]]),
                       dict(players=[players[0], dict(id=1011, character="A")])):
            with self.subTest(change=change), self.assertRaises(RuntimeError):
                check_histories([run, dict(run, **change)], roster, 10)

    def test_same_run_distinct_local_seats(self):
        self.assertTrue(check_team(team()))

    def test_eight_seats_require_matching_rosters_and_one_host(self):
        states = team(8)
        self.assertTrue(check_team(states, ["1", "1011", "1012", "1013", "1014", "1015", "1016", "1017"]))
        states[-1]["netType"] = "Host"
        with self.assertRaisesRegex(RuntimeError, "network role"):
            check_team(states)
        states = team(8)
        states[-1]["players"][4]["netId"] = "1"
        with self.assertRaisesRegex(RuntimeError, "rosters"):
            check_team(states)
        states = team(8)
        for state in states:
            state["players"].append(dict(netId="1"))
        with self.assertRaisesRegex(RuntimeError, "player count"):
            check_team(states)

    def test_eighth_seat_rejects_wrapped_index_and_divergence(self):
        with tempfile.TemporaryDirectory() as tmp:
            slot = Path(tmp)
            game = slot / "game.log"
            game.write_text("[WARN] [Patcher] targets NetMessageBus.SerializeMessage<StateDivergenceMessage>")
            log = ("decision #1 Ask Combat actions=4 mp=True P=8 seat=7\n"
                   "autoplay click: Combat -> Play Strike\n"
                   "decision #2 Ask Combat actions=2 mp=True P=8 seat=7\n")
            (slot / "advisor.log").write_text(log)
            check_logs(slot, 8, 7)
            game.write_text("State divergence detected!")
            with self.assertRaisesRegex(RuntimeError, "sync error"):
                check_logs(slot, 8, 7)
            game.write_text("normal play")
            (slot / "advisor.log").write_text(log + "decision #3 Auto Map mp=True P=8 seat=3\n")
            with self.assertRaisesRegex(RuntimeError, "unexpected seat"):
                check_logs(slot, 8, 7)

    def test_preloading_without_local_player_retries(self):
        states = team()
        states[1]["players"][1]["me"] = None
        self.assertFalse(check_team(states))

    def test_duplicate_local_seat_fails(self):
        states = team()
        states[1]["players"][0]["me"] = True
        states[1]["players"][1]["me"] = None
        with self.assertRaises(RuntimeError):
            check_team(states)

    def test_different_seeds_fail(self):
        states = team()
        states[1]["run"]["seed"] = "OTHER"
        with self.assertRaises(RuntimeError):
            check_team(states)

    def test_other_group_fails(self):
        with self.assertRaises(RuntimeError):
            check_team(team(), ["1", "1021"])

    def test_inference_needs_combat_click_and_new_decision(self):
        log = "decision #1 Auto Map actions=1 mp=True P=2 seat=1\nautoplay click: Map/auto -> Go\n"
        self.assertFalse(combat_played(log, 2, 1))
        log += "decision #2 Ask Combat actions=4 mp=True P=2 seat=1\nautoplay click: Combat -> Play Strike\n"
        self.assertFalse(combat_played(log, 2, 1))
        log += "decision #3 Ask Combat actions=2 mp=True P=2 seat=1\n"
        self.assertFalse(combat_played(log, 2, 0))
        self.assertTrue(combat_played(log, 2, 1))
        log += "WARN autoplay paused due to character/model mismatch\n"
        self.assertFalse(combat_played(log, 2, 1))
        self.assertTrue(combat_played(log + "INFO autoplay resumed after character/model match", 2, 1))

    def test_history_ignores_backup_and_rejects_abandon(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            run = dict(seed="A", players=[{}, {}], win=False, was_abandoned=False, run_time=42)
            (directory / "1.run.backup").write_text(json.dumps(run))
            self.assertIsNone(completed_run(directory, "A", 2))
            (directory / "1.run").write_text(json.dumps(run))
            self.assertEqual(completed_run(directory, "A", 2), run)
            run["was_abandoned"] = True
            (directory / "1.run").write_text(json.dumps(run))
            with self.assertRaises(RuntimeError):
                completed_run(directory, "A", 2)


class SandboxTests(unittest.TestCase):
    def test_unlimited_uses_verified_files_only_and_checks_startup(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            lab = root / "game"
            self.assertEqual(sandbox.stage_lobby(lab, None), [])
            package = root / "Sts2Unlimited.zip"
            files = ["Sts2Unlimited.json", "sts2unlimited.dll", "Sts2Unlimited.pck", "icon.svg"]
            with zipfile.ZipFile(package, "w") as archive:
                for name in [*files, "extra.dll"]:
                    archive.writestr(name, "test")
            with self.assertRaisesRegex(ValueError, "original"):
                sandbox.stage_lobby(lab, package)
            self.assertFalse(lab.exists())
            with patch.object(sandbox, "UNLIMITED_SHA256", hashlib.sha256(package.read_bytes()).hexdigest()):
                mods = sandbox.stage_lobby(lab, package)
            self.assertEqual(mods, ["sts2unlimited"])
            self.assertCountEqual([x.name for x in (lab / "mods/sts2unlimited").iterdir()], files)
            log = "Finished mod initialization for 'Unlimited' (sts2unlimited)."
            with self.assertRaisesRegex(RuntimeError, "patches"):
                check_lobby(log, mods)
            check_lobby("Sts2Unlimited loaded successfully!\n" + log, mods)

    def test_limit_break_stages_framework_first_and_requires_protocol(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            ids = ["STS2-RitsuLib", "STS2-MultiplayerLimitBreak"]
            for name in ids:
                folder = root / name
                folder.mkdir()
                (folder / "mod_manifest.json").write_text(json.dumps(dict(id=name, version="test")))
                (folder / f"{name}.dll").write_bytes(b"test")
            framework, expansion = [root / name for name in ids]
            lab = root / "game"
            with self.assertRaisesRegex(ValueError, "requires"):
                sandbox.stage_lobby(lab, expansion)
            with self.assertRaisesRegex(ValueError, "Expected STS2-RitsuLib"):
                sandbox.stage_lobby(lab, framework, expansion)
            self.assertEqual(sandbox.stage_lobby(lab, expansion, framework), ids)
            log = "\n".join(f"Finished mod initialization for 'Mod' ({name})." for name in ids)
            with self.assertRaisesRegex(RuntimeError, "wire protocol"):
                check_lobby(log, ids)
            check_lobby(log + "\nSTS2-MultiplayerLimitBreak 0.3.2 loaded with wire protocol 3.", ids)

    def test_windowed_host_uses_its_own_settings(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(sandbox, "data_dir", return_value=Path(tmp)):
            out = Path(tmp) / "host"
            out.mkdir()
            with sandbox.profile(["TestEnetPort"], None, out, windowed=True) as number:
                settings = Path(tmp) / "default" / str(number) / "settings.save"
                self.assertFalse(json.loads(settings.read_text())["fullscreen"])

    def test_profile_skips_existing_saves_and_queues_and_archives_on_error(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(sandbox, "data_dir", return_value=Path(tmp)):
            root = Path(tmp)
            save = root / "default/1010/settings.save"
            queue = root / "bridge/queue/1011/in/action.json"
            for existing in (save, queue):
                existing.parent.mkdir(parents=True)
                existing.write_bytes(b"keep")
            out = root / "results"
            out.mkdir()
            with self.assertRaisesRegex(RuntimeError, "test interrupted"):
                with sandbox.profile(["Sts2Bridge"], None, out) as number:
                    self.assertEqual(number, 1012)
                    new = root / "default" / str(number)
                    (new / "history.run").write_bytes(b"run")
                    raise RuntimeError("test interrupted")
            self.assertFalse(new.exists())
            self.assertEqual((out / "profile/history.run").read_bytes(), b"run")
            for existing in (save, queue):
                self.assertEqual(existing.read_bytes(), b"keep")

    @patch.object(sandbox.subprocess, "CREATE_NO_WINDOW", 0, create=True)
    @patch.object(sandbox.subprocess, "check_output")
    def test_udp_requires_only_loopback_for_this_pid(self, netstat):
        netstat.return_value = (b"  UDP    0.0.0.0:33771     *:*    999\r\n"
                                b"  UDP    127.0.0.1:33771   *:*    123\r\n")
        self.assertEqual(sandbox.check_udp(123, 33771), ["127.0.0.1:33771"])
        netstat.return_value += b"  UDP    0.0.0.0:54321     *:*    123\r\n"
        with self.assertRaises(RuntimeError):
            sandbox.check_udp(123, 33771)
