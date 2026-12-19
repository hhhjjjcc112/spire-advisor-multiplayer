"""Offline checks for the multiplayer runner. No game, network or real profiles."""

import json
from pathlib import Path
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from playtest import advisor_config, check_histories, check_team, combat_played, completed_run
import sandbox


def team():
    return [
        {"inRun": True, "netType": role, "run": {"seed": "CCEB87URYY9X"},
         "players": [{"index": i, "netId": net_id, "me": True if i == seat else None}
                     for i, net_id in enumerate(("1", "1011"))]}
        for seat, role in enumerate(("Host", "Client"))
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
