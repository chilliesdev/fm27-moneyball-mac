"""Metric coverage and scoring through the same requests as the FM tab."""
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace

from scouting import build_moneyball as mb
from scouting.live_scout import PackedStats, Pool, Scout, live_metrics


def player(i, **overrides):
    p = {"Name": f"Player {i}", "Index": i, "ClubIndex": 1, "Club.UniqueId": "500",
         "Division.Name": "First", "Age": 24, "BestPositionShortString": "AM(R)",
         "Minutes": 900, "OverallGoals": i, "NonPenaltyExpectedGoals": i,
         "ExpectedAssists": i, "PassCompleted": 100, "IsPersonFemale": "False",
         "Interceptions": i, "Blocks": 0, "TackleCompleted": 0}
    return dict(p, **overrides)


class LiveMetricTests(unittest.TestCase):
    def setUp(self):
        folder = TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.scout = Scout(Path(folder.name))

    def query(self, **changes):
        req = dict(date="2031-12-24", club="500", squad=["1"], view="Report", image="1",
                   group="W", position="W", page=0, size=40, options={}, changes={})
        return self.scout.respond(dict(req, **changes))

    def test_missing_zero_nonzero_ratios_and_restored_cache(self):
        for key, numerator, denominator, expected in (
            ("penalty_pct", "PenaltiesScored", "PenaltiesTaken", 50),
            ("pressure_pct", "PressuresCompleted", "PressuresAttempted", 50),
            ("cross_pct", "CrossesCompleted", "CrossAttempts", 50),
            ("conversion_pct", "OverallGoals", "ShotAttempts", 50),
            ("op_key_pass_pct", "OpenPlayKeyPasses", "KeyPasses", 50),
            ("xg_per_shot", "ExpectedGoals", "ShotAttempts", 0.5),
            ("xa_per_key_pass", "ExpectedAssists", "KeyPasses", 0.5),
        ):
            with self.subTest(key=key):
                rows = [live_metrics({"Minutes":90, numerator:n, denominator:d})
                        for n,d in [(0,None), (0,0), (0,2), (1,2)]]
                self.assertEqual([r[key] for r in rows], [None,None,0,expected])
                pool = Pool(rows, "W", {"weights":{key: 1}})
                self.assertEqual([pool.score(r) for r in rows], [None,None,25,75])
                rows[1][key] = 0
                self.assertIsNone(PackedStats.restore(list(rows[1].values()))[key])

    def test_adjusted_role_report_table_and_dynamic_context(self):
        rows = {str(i): player(i) for i in range(1,11)}
        rows["1"].update(NonPenaltyExpectedGoals=0, ExpectedAssists=0, Interceptions=0)
        rows["2"].update(NonPenaltyExpectedGoals=None, Interceptions=None)
        opts = dict(role="Dual-Threat Winger")
        report = self.query(changes=rows, options=opts)
        p = report["player"]
        self.assertEqual(p["adj_npxg_xa_p90"], round((52 * .2 / 9) / 3, 3))
        self.assertEqual(p["adj_def_actions_p90"], round((52 * .1 / 9) / 3, 3))
        self.assertEqual(report["axisValues"][0][1], p["adj_npxg_xa_p90"])
        self.assertEqual(report["series"][0][1], 6)
        self.assertEqual(report["roles"]["Dual-Threat Winger"], 6)
        missing = self.query(image="2", options=opts)
        self.assertIsNone(missing["player"]["adj_npxg_xa_p90"])
        self.assertIsNone(missing["series"][0][1])
        self.assertIsNone(missing["roles"]["Dual-Threat Winger"])
        table = self.query(image="", view="Rankings", options=dict(
            columns=["adj_npxg_xa_p90"], percentiles=True, weights={"adj_npxg_xa_p90":1},
            sort="adj_npxg_xa_p90", bounds={"adj_npxg_xa_p90":[0,None]}))
        self.assertEqual(table["count"], 9)
        self.assertEqual(table["rows"][-1]["percentiles"]["adj_npxg_xa_p90"], 6)
        self.assertEqual(table["rows"][-1]["score"], 6)
        self.assertIsNone(self.query(changes={"1":player(1, Minutes=0)})["player"].get("adj_npxg_xa_p90"))

    def test_team_shares_missing_inputs_and_refresh(self):
        rows = {str(i): player(i) for i in range(1,6)}
        rows["6"] = player(6, IsPersonFemale="True")
        rows["7"] = player(7, **{"Club.UniqueId":"501"})
        p = self.query(changes=rows)["player"]
        for k in ("team_goal_share_pct","team_xg_share_pct","team_xa_share_pct"):
            self.assertEqual(p[k], 6.67)
        p = self.query(changes={"5":player(5, ExpectedAssists=None)})["player"]
        self.assertIsNone(p["team_xa_share_pct"])
        self.assertEqual(p["team_xg_share_pct"], 6.67)
        p = self.query(changes={"1":player(1, NonPenaltyExpectedGoals=0)})["player"]
        self.assertEqual(p["team_xg_share_pct"], 0)
        self.assertIsNone(self.query(removed=["4"])["player"].get("team_xg_share_pct"))

    def test_derived_scores_do_not_depend_on_selected_formula(self):
        rows = {str(i): player(i) for i in range(1,11)}
        self.query(changes=rows)
        s = self.scout
        s.leagues = {"First": 6000}
        s.reset_scores()
        keys = ("age_peer_score", "strength_adj_score", "score_within_lg")
        def report(**options):
            return s.details(s.row("1"), dict(position="W", view="Report", options=options))

        p = report()["player"]
        for k in keys:
            self.assertEqual(p[k], 5)
            result = report(weights={k:1})
            self.assertEqual(result["player"][k], p[k])
            self.assertEqual(result["player"]["score"], 5)
        self.assertIsNone(self.query(removed=["10"])["player"]["age_peer_score"])

    def test_possession_estimates_and_thresholds(self):
        rows = {str(i): player(i, **{"Club.UniqueId":str(500+(i-1)//5)}) for i in range(1,21)}
        p = self.query(changes=rows)["player"]
        self.assertEqual(p["club_est_poss_pct"], 50)
        self.assertEqual(p["padj_tackles_p90"], 0)
        self.assertEqual(p["padj_interceptions_p90"], .1)
        self.assertEqual(p["padj_def_actions_p90"], .1)
        p = self.query(removed=["20"])["player"]
        self.assertIsNone(p.get("club_est_poss_pct"))
        self.assertIsNone(p.get("padj_def_actions_p90"))

    def test_keeper_sample_must_match_and_never_use_league_shots(self):
        s = self.scout
        self.query(changes={"1":player(1, BestPositionShortString="GK", IsGoalkeeper="True",
                                       SavesHeld=5, SavesTipped=0, SavesParried=1, Conceded=3,
                                       TotalSavePercentage=75, ExpectedGoalsPrevented=2)})
        s.compatible = s.has_archive = True
        s.meta["in_game_date"] = s.date
        s.keeper_charts["1"] = {"sot_faced_p90":15}
        self.assertIsNone(s.row("1")["sot_faced_p90"])
        pl = SimpleNamespace(unique_id=1, team_id=3, club_uid=5)
        stats = SimpleNamespace(player_uid=1, team_id=3, club_uid=5, minutes=900,
                                kind="overall", saves_held=5, saves_tipped=0, saves_parried=1,
                                goals_allowed=3, shots_on_target_faced=8, expected_goals_prevented=2)
        s.live_context = mb._live_context({1:pl},{5:SimpleNamespace(unique_id=500)},[stats],
                                          {},{3:dict(played=10,ppg=0)}, {1:dict(home_rating=7)}, {})
        p = s.row("1")
        self.assertEqual((p["sot_faced_p90"],p["xg_prev_per_sot"]),(.8,.25))
        self.assertEqual((p["club_ppg"],p["home_rating"]),(0,7))
        s.meta["in_game_date"] = "2031-12-25"
        self.assertIsNone(s.row("1")["sot_faced_p90"])
        s.meta["in_game_date"] = s.date
        s.live_context["1"]["keeper"]["minutes"] = 800
        self.assertIsNone(s.row("1")["xg_prev_per_sot"])
        s.live["1"]["club_img_id"] = "555"
        self.assertIsNone(s.row("1").get("club_ppg"))
