import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

from scouting.live_scout import Scout


class LoanRecallTests(unittest.TestCase):
    def setUp(self):
        folder = TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)
        self.scout = Scout(self.folder)
        self.request = dict(view="Report", date="2032-01-16", club="665", squad=["1", "2", "3", "4"],
                            image="1", group="FB_WB", position="", options={"weights": {"tackle_pct": 1}})
        self.away = {"Name": "Burrow", "Index": 101, "ClubIndex": 12, "Club.UniqueId": "1775",
                     "Club.ShortName": "Valencia", "Division.Name": "LaLiga", "BestPositionShortString": "D (R)",
                     "Minutes": 530, "StartingAppearances": 4, "SubAppearances": 11,
                     "OverallGoals": 0, "OverallAverageRating": 6.771, "TackleAttempts": 10, "TackleCompleted": 9}
        self.home = {"Name": "Burrow", "Index": 101, "ClubIndex": 35, "Club.UniqueId": "665",
                     "Club.ShortName": "Hull City", "Division.Name": "Premier League", "BestPositionShortString": "D (R)"}
        self.empty = dict(Index=101, NoGames=True, Minutes=None)
        self.path = self.folder / "world.gz"
        self.key = "2026|665|2032-01-16/clock|101=1,102=2,103=3,104=4"

    def send(self, patch=None, **options):
        changes = {"1": patch} if patch else {}
        return self.scout.respond({**self.request, "changes": changes, **options})

    def test_return_in_either_order_keeps_stats_separate_from_live_club(self):
        peers = {str(i): dict(Name=str(i), Index=i+100, BestPositionShortString="D (R)", Minutes=990,
                              OverallGoals=i-2, TackleAttempts=10, TackleCompleted=2*i) for i in (2,3,4)}
        for first, second in ((self.home, self.empty), (self.empty, self.home)):
            self.scout = Scout(self.folder)
            self.send(changes={**peers, "1": self.away})
            self.send(first, view="Sync")
            self.send(second, view="Sync")
            report = self.send(dict(self.home, Minutes=None, StartingAppearances=0, SubAppearances=0))
            row = report["player"]
            self.assertEqual((row["club"], row["apps"], row["minutes"], row["avg_rating"]), ("Hull City", 15, 530, 6.77))
            self.assertIn("Valencia · 2032-01-16", report["file"])
            self.assertTrue(report["estimatedRank"])
            self.assertEqual(row["score"], 100)
            self.assertEqual(report["positionRank"], 1)
            metrics = {m["key"]: (m["value"], m["pct"]) for m in report["metrics"]}
            self.assertEqual(metrics["tackle_pct"], (90, 100))
            self.assertEqual(metrics["goals"], (0, 17))
            self.assertEqual(metrics["assists"], (None, None))
            self.assertIsNone(self.send(options={"weights": {"assists": 1}})["player"]["score"])
            self.assertNotIn("1", self.scout.eligible)
            self.assertIsNone(self.scout.minutes("1"))
            self.scout.competition = "Cup"
            self.assertIsNone(self.scout.row("1").get("minutes"))
            self.scout.competition = None
            first_match = self.send(dict(Index=101, Minutes=17, StartingAppearances=0, SubAppearances=1))
            self.assertEqual((first_match["player"]["minutes"], first_match["player"]["apps"]), (17, 1))
            self.assertIsNone(first_match["player"]["score"])
            self.assertNotIn("file", first_match)
            self.assertIsNone(self.send(self.empty)["player"].get("minutes"))

    def test_staged_return_persists_without_changing_native_fingerprint(self):
        self.send(self.away)
        self.request["date"] = "2032-01-21"
        self.send(self.empty, view="Sync", stage=True)
        self.send(self.home, view="Publish")
        self.assertEqual(self.send()["player"]["minutes"], 530)
        key = self.key.replace("01-16", "01-21")
        self.scout.checkpoint(self.path, key, 1)
        self.scout = Scout(self.folder)
        self.assertEqual(self.scout.restore(self.path, key, fingerprints=True), [(101, "1", 35, 0, None, None)])
        self.assertEqual(self.send(self.empty)["player"]["minutes"], 530)
        self.assertIsNone(self.send(date="2032-07-01")["player"].get("minutes"))

    def test_changed_roster_restores_only_matching_player_from_same_career(self):
        self.send(self.away)
        self.scout.checkpoint(self.path, self.key, 1)
        key = self.key.replace("01-16", "01-21").replace("104=4", "105=5")
        self.request["date"] = "2032-01-21"
        for candidate, patch, expected in [
            (key, {}, 530), (key, dict(Index=99), None), (key, dict(Name="Someone else"), None),
            (key.replace("2026", "2027"), {}, None), (key.replace("01-21", "01-15"), {}, None),
            (key.replace("103=3", "106=6"), {}, None), (key.replace("01-21", "07-02"), {}, None)
        ]:
            self.scout = Scout(self.folder)
            self.assertEqual(self.scout.restore(self.path, candidate, fingerprints=True), [])
            self.assertFalse(self.scout.live)
            self.assertFalse(self.scout.directory)
            self.assertEqual(self.send({**self.home, **self.empty, **patch})["player"].get("minutes"), expected)

    def test_same_club_correction_does_not_reuse_stats(self):
        self.send(self.away)
        self.assertIsNone(self.send(self.empty)["player"].get("minutes"))
        self.send({**self.home, "Minutes": 90})
        self.assertIsNone(self.send(self.empty)["player"].get("minutes"))
