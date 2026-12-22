"""Exercise the idle watch, career guard and archive publication without FM."""
import json
import os
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest import TestCase
from unittest.mock import patch

from scouting import auto_archive as auto, build_moneyball as mb
from scouting.live_scout import Scout


class AutoArchiveTests(TestCase):
    def setUp(self):
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        root = Path(temporary.name)
        self.games = root / "games"
        self.games.mkdir()
        self.scout = Scout(root / "seasons")
        self.scout.folder.mkdir()
        self.scout.club = "500"
        self.scout.date = "2031-12-24"
        self.scout.squad = {"1", "2", "3", "4"}
        self.watch = self.scout.watcher = auto.SaveWatcher(self.games)
        self.child = self.enterContext(patch("scouting.auto_archive.subprocess.Popen"))
        self.child.return_value.poll.return_value = None
        self.enterContext(patch.object(mb, "SEASONS_DIR", self.scout.folder))
        self.enterContext(patch.object(mb, "APP_DATA_DIR", root/"app"))
        self.enterContext(patch.object(mb, "DEFAULT_GAMES_DIR", self.games))
        self.save = self.games / "Hull.fm"

    def tick(self, *times):
        for now in times:
            self.watch.poll(self.scout, now)

    def test_ignore_backup_hidden_empty_and_link(self):
        (self.games / "last save overwrite backup.fm").write_bytes(b"backup")
        (self.games / ".partial.fm").write_bytes(b"temp")
        (self.games / "linked.fm").symlink_to(self.games / ".partial.fm")
        self.save.touch()
        self.tick(0, 12)
        self.child.assert_not_called()

    def test_wait_for_stable_save_and_follow_overwrite(self):
        self.save.write_bytes(b"part")
        self.tick(0, 6)
        self.save.write_bytes(b"complete")
        self.tick(9, 15)
        self.child.assert_not_called()
        self.tick(18, 30)
        self.child.assert_called_once()
        self.assertEqual(self.child.call_args.args[0][-2], str(self.save))
        self.save.write_bytes(b"saved a second time")
        self.tick(45)
        self.child.assert_called_once()
        self.child.return_value.poll.return_value = auto.SKIPPED
        self.tick(48, 57)
        self.assertEqual(self.child.call_count, 2)
        stamp = json.loads(self.child.call_args.args[0][-1])["stamp"]
        self.assertEqual(tuple(stamp), auto.fingerprint(self.save))

    def test_save_ahead_of_the_game_clock_is_deferred_until_publish(self):
        self.save.write_bytes(b"tomorrow")
        self.tick(0, 9)
        self.child.return_value.poll.return_value = auto.FUTURE
        self.tick(12, 30, 60)
        self.child.assert_called_once()
        self.assertEqual(self.scout.archive_note, "")
        self.scout.date = "2031-12-25"
        self.tick(63, 75)
        self.assertEqual(self.child.call_count, 2)

    def test_ignore_processed_files_and_recheck_after_worker_reload(self):
        self.save.write_bytes(b"same")
        index = dict(latest_season="2031-32", seasons=[dict(season="2031-32", club_uid="500",
                     in_game_date=self.scout.date, save_mtime=self.save.stat().st_mtime)])
        mb._write_json_atomic(self.scout.folder/"index.json", index)
        self.tick(0, 12)
        self.child.assert_not_called()
        rotated = self.games / "Hull (v02).fm"
        rotated.write_bytes(b"next")
        later = self.save.stat().st_mtime + 10
        os.utime(rotated, (later, later))
        self.scout.watcher = self.watch = auto.SaveWatcher(self.games)
        self.tick(15, 24)
        self.assertEqual(self.child.call_args.args[0][-2], str(rotated))
        self.child.return_value.poll.return_value = 0
        index["seasons"][0]["save_mtime"] = later
        mb._write_json_atomic(self.scout.folder/"index.json", index)
        self.scout.season = "2031-32"
        self.tick(27, 42)
        self.child.assert_called_once()
        self.assertIsNone(self.scout.season)
        self.assertIn(rotated.name, self.scout.archive_note)

    def test_busy_and_corrupt_save_retry_is_bounded(self):
        self.save.write_bytes(b"bad")
        self.tick(0, 9)
        self.child.return_value.poll.return_value = auto.BUSY
        self.tick(12, 21)
        self.assertEqual(self.child.call_count, 2)
        with patch("scouting.auto_archive.time.monotonic", return_value=24):
            self.child.return_value.poll.return_value = 1
            self.tick(24, 30)
            self.assertEqual(self.child.call_count, 2)
            self.tick(54, 63, 66, 102, 111, 114, 180, 192)
            self.assertEqual(self.child.call_count, 4)
            self.assertIn("failed", self.scout.archive_note)

    def test_reject_wrong_club_manager_roster_and_changed_source(self):
        players = {i:SimpleNamespace(club_uid=50, unique_id=i) for i in range(1, 5)}
        data = dict(managed_club_img_id="500", managed_uid="50", manager_name="M",
                    split_sources=({}, players, []))
        expected = dict(club="500", squad=self.scout.squad)
        previous = dict(club_img_id="500", manager_name="M")
        self.assertTrue(auto.matches_career(data, expected, previous))
        self.assertFalse(auto.matches_career(data, dict(expected, club="501"), previous))
        self.assertFalse(auto.matches_career(data, dict(expected, squad=["1", "4"]), previous))
        self.assertFalse(auto.matches_career(data, expected, dict(previous, manager_name="Other")))
        self.save.write_bytes(b"initial")
        expected["stamp"] = auto.fingerprint(self.save)
        self.save.write_bytes(b"modified")
        self.assertEqual(auto.import_save(self.save, expected), auto.SKIPPED)

    def test_replacement_during_import_never_publishes(self):
        self.save.write_bytes(b"first")
        expected = dict(stamp=auto.fingerprint(self.save), club="500", date=self.scout.date,
                        squad=self.scout.squad)
        players = {i:SimpleNamespace(unique_id=i, club_uid=5) for i in range(1, 4)}
        snapshot = dict(managed_uid="5", managed_club_img_id="500", players_by_uid=players,
                        split_sources=({}, players, []), stats_agg={1:{}})
        fake = self.enterContext(patch.object(mb.fmsave, "open"))
        fake.return_value.__enter__.return_value.info.game_date = mb.date(2031, 12, 24)
        self.enterContext(patch.object(mb, "load_fm27_names", return_value=({}, {})))
        self.enterContext(patch.object(mb, "_load_save_snapshot", return_value=snapshot))

        def render(save, stat, data, season, app):
            (season/"data").mkdir(parents=True)
            return dict(season="2031-32")

        self.enterContext(patch.object(mb, "write_archive", side_effect=render))
        self.enterContext(patch.object(auto.splits, "write_tables",
                                      side_effect=lambda *args: self.save.write_bytes(b"second")))
        publish = self.enterContext(patch.object(auto, "publish"))
        self.assertEqual(auto.import_save(self.save, expected), auto.SKIPPED)
        publish.assert_not_called()
        self.assertFalse(list(self.scout.folder.glob(".building-*")))

    def test_publish_failure_preserves_archive_and_other_seasons(self):
        stage = self.scout.folder / ".test"
        source = stage / "season" / "data"
        source.mkdir(parents=True)
        (stage/"app").mkdir()
        prior = self.scout.folder / "2030-31"
        prior.mkdir()
        (prior/"fixture").write_text("previous")
        dest = self.scout.folder / "2031-32" / "data"
        dest.mkdir(parents=True)
        (dest/"meta.json").write_text("old")
        (source/"meta.json").write_text("new")
        (source/"new.json").write_text("added")
        (stage/"app"/"new.json").write_text("added")
        self.save.write_bytes(b"save")
        with patch.object(mb, "_update_seasons_index", side_effect=OSError("disk full")):
            with self.assertRaises(OSError):
                auto.publish(stage, self.save, self.save.stat(), dict(season_key="2031-32"))
        self.assertEqual((prior/"fixture").read_text(), "previous")
        self.assertEqual((dest/"meta.json").read_text(), "old")
        self.assertFalse((dest/"new.json").exists())
        self.assertFalse((mb.APP_DATA_DIR/"new.json").exists())

    def test_import_lock_excludes_second_worker(self):
        with mb.archive_lock():
            with self.assertRaises(BlockingIOError):
                with mb.archive_lock(wait=False):
                    self.fail("Overlapping import")
