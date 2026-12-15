"""Fast unit tests for build_moneyball and server helpers (no .fm save or browser required)."""

from __future__ import annotations

import json
import struct
import sys
import tempfile
import time
import unittest
from collections import defaultdict
from dataclasses import replace
from datetime import date
from http import HTTPStatus
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

REPO_ROOT = Path(__file__).resolve().parents[2]
SCOUTING_DIR = REPO_ROOT / "scouting"
if str(SCOUTING_DIR) not in sys.path:
    sys.path.insert(0, str(SCOUTING_DIR))

import build_moneyball
import server


class BuildMoneyballUnitTests(unittest.TestCase):
    def test_season_key_and_end_year(self) -> None:
        self.assertEqual(build_moneyball.season_key_for_date(date(2027, 8, 15)), "2027-28")
        self.assertEqual(build_moneyball.season_key_for_date(date(2028, 3, 1)), "2027-28")
        self.assertEqual(build_moneyball.season_key_for_date(None), "unknown")

        self.assertEqual(build_moneyball.season_end_year_for(date(2027, 8, 15), "2027-28"), 2028)
        self.assertEqual(build_moneyball.season_end_year_for(None, "2027-28"), 2028)
        self.assertEqual(build_moneyball.season_end_year_for(None, "2027-2028"), 2028)
        self.assertEqual(build_moneyball.season_end_year_for(None, "2029"), 2029)

    def test_compute_metrics_and_zero_guards(self) -> None:
        raw: dict[str, float] = defaultdict(float)
        raw.update(
            {
                "minutes": 900.0,
                "starts": 10.0,
                "substitute_appearances": 2.0,
                "goals": 5.0,
                "assists": 3.0,
                "shots": 20.0,
                "shots_on_target": 10.0,
                "expected_goals": 4.0,
                "passes_attempted": 200.0,
                "passes_completed": 160.0,
                "aerial_challenges_attempted": 10.0,
                "headers_won": 7.0,
                "saves_held": 6.0,
                "saves_parried": 2.0,
                "saves_tipped": 2.0,
                "shots_on_target_faced": 12.0,
                "clean_sheets": 3.0,
                "_rating_sum": 72.0,
                "_rating_apps": 10.0,
            }
        )
        m = build_moneyball._compute_metrics(raw)
        self.assertEqual(m["minutes"], 900)
        self.assertEqual(m["apps"], 12)
        self.assertEqual(m["avg_rating"], 7.2)
        self.assertEqual(m["goals_p90"], 0.5)
        self.assertEqual(m["headers_lost_p90"], 0.3)
        self.assertEqual(m["pass_pct"], 80.0)
        self.assertEqual(m["sot_pct"], 50.0)
        self.assertEqual(m["conversion_pct"], 25.0)
        self.assertEqual(m["xg_per_shot"], 0.2)
        self.assertEqual(m["saves_p90"], 1.0)
        self.assertEqual(m["save_pct"], 83.33)
        self.assertEqual(m["clean_sheet_pct"], 25.0)

        empty: dict[str, float] = defaultdict(float)
        z = build_moneyball._compute_metrics(empty)
        self.assertEqual(z["goals_p90"], 0.0)
        self.assertEqual(z["pass_pct"], 0.0)
        self.assertEqual(z["avg_rating"], 0.0)

    def test_compute_metrics_preserves_none_vs_real_zero_vs_nonzero(self) -> None:
        def make_raw(pressures_completed: float | None, **extra: float | None) -> dict[str, float | None]:
            raw: dict[str, float | None] = {field: 0.0 for field in build_moneyball.SUM_COUNT_FIELDS}
            raw.update(
                {
                    "minutes": 900.0,
                    "starts": 10.0,
                    "substitute_appearances": 0.0,
                    "_rating_sum": 70.0,
                    "_rating_apps": 10.0,
                    "pressures_attempted": None if pressures_completed is None else pressures_completed * 2.0,
                    "pressures_completed": pressures_completed,
                }
            )
            raw.update(extra)
            return raw

        m_none = build_moneyball._compute_metrics(
            make_raw(
                None,
                expected_goals=None,
                shots=None,
                aerial_challenges_attempted=None,
                saves_held=None,
                clean_sheets=None,
                passes_attempted=None,
            )
        )
        self.assertIsNone(m_none["pressures_att_p90"])
        self.assertIsNone(m_none["pressures_cmp_p90"])
        self.assertIsNone(m_none["xg_per_shot"])
        self.assertIsNone(m_none["headers_lost_p90"])
        self.assertIsNone(m_none["headers_won_pct"])
        self.assertIsNone(m_none["saves_p90"])
        self.assertIsNone(m_none["save_pct"])
        self.assertIsNone(m_none["clean_sheet_pct"])
        self.assertIsNone(m_none["pass_pct"])

        m_zero = build_moneyball._compute_metrics(make_raw(0.0))
        self.assertEqual(m_zero["pressures_att_p90"], 0.0)
        self.assertEqual(m_zero["pressures_cmp_p90"], 0.0)
        self.assertIsNotNone(m_zero["pressures_cmp_p90"])
        self.assertEqual(m_zero["xg_per_shot"], 0.0)

        m_nonzero = build_moneyball._compute_metrics(make_raw(45.0))
        self.assertEqual(m_nonzero["pressures_att_p90"], 9.0)
        self.assertEqual(m_nonzero["pressures_cmp_p90"], 4.5)

    def test_load_save_snapshot_preserves_none_zero_and_mixed_stints(self) -> None:
        clubs = [
            SimpleNamespace(
                uid=10,
                unique_id=10,
                name="Club A",
                short_name="Club A",
                nation_id=1,
                reputation=5000,
                gender=SimpleNamespace(raw=0),
            )
        ]
        players = [
            SimpleNamespace(uid=1, unique_id=101, name="Unsupported Player", club_uid=10, team_club_uid=None, team_slot=0),
            SimpleNamespace(uid=2, unique_id=102, name="Zero Player", club_uid=10, team_club_uid=None, team_slot=0),
            SimpleNamespace(uid=3, unique_id=103, name="NonZero Player", club_uid=10, team_club_uid=None, team_slot=0),
            SimpleNamespace(uid=4, unique_id=104, name="Mixed Stint Player", club_uid=10, team_club_uid=None, team_slot=0),
        ]

        def make_stat(player_uid: int, pressures_completed: float | None, goals: float = 1.0) -> SimpleNamespace:
            data: dict[str, object] = {field: 0 for field in build_moneyball.SUM_COUNT_FIELDS}
            data.update(
                {
                    "player_uid": player_uid,
                    "club_uid": 10,
                    "kind": "league",
                    "minutes": 500,
                    "starts": 6,
                    "rated_appearances": 6,
                    "average_rating": 7.0,
                    "goals": goals,
                    "pressures_attempted": None if pressures_completed is None else pressures_completed * 2,
                    "pressures_completed": pressures_completed,
                }
            )
            return SimpleNamespace(**data)

        fake_save = SimpleNamespace(
            info=SimpleNamespace(game_date=date(2030, 5, 1)),
            managed_clubs=lambda: [SimpleNamespace(club_uid=10, club_name="Club A", club_short_name="Club A", manager_name="Mgr")],
            clubs=lambda: clubs,
            nations=lambda: [SimpleNamespace(nation_id=1, database_id=1)],
            competitions=lambda: [],
            league_tables=lambda: [],
            fixtures=lambda: [],
            players=lambda: players,
            player_season_stats=lambda: [
                make_stat(1, None),
                make_stat(2, 0),
                make_stat(3, 25),
                make_stat(4, 15, goals=2),
                make_stat(4, None, goals=3),
            ],
        )

        class _Ctx:
            def __enter__(self) -> SimpleNamespace:
                return fake_save

            def __exit__(self, *_: object) -> None:
                return None

        with (
            mock.patch.object(build_moneyball.fmsave, "open", return_value=_Ctx()),
            mock.patch.object(build_moneyball, "_club_reputation_map", return_value={10: 5000}),
        ):
            snap = build_moneyball._load_save_snapshot(Path("dummy.fm"), {}, {1: "England"})

        agg = snap["stats_agg"]
        self.assertIsNone(agg[1]["pressures_completed"])
        self.assertEqual(agg[2]["pressures_completed"], 0.0)
        self.assertEqual(agg[3]["pressures_completed"], 25.0)
        self.assertIsNone(agg[4]["pressures_completed"])
        self.assertEqual(agg[4]["goals"], 5.0)

    def test_midseason_transfer_history_merge_dedup_and_filtering(self) -> None:
        clubs = [
            SimpleNamespace(uid=665, unique_id=665, name="Hull City", short_name="Hull City", nation_id=1, reputation=6500, gender=SimpleNamespace(raw=0), parent_club_uid=None),
            SimpleNamespace(uid=666, unique_id=666, name="Hull B", short_name="Hull B", nation_id=1, reputation=2000, gender=SimpleNamespace(raw=0), parent_club_uid=665),
            SimpleNamespace(uid=1129, unique_id=1129, name="Fiorentina", short_name="Fiorentina", nation_id=2, reputation=7500, gender=SimpleNamespace(raw=0), parent_club_uid=None),
            SimpleNamespace(uid=1130, unique_id=1130, name="Fiorentina Women", short_name="Fiorentina W", nation_id=2, reputation=5000, gender=SimpleNamespace(raw=1), parent_club_uid=None),
            SimpleNamespace(uid=322, unique_id=322, name="Flamengo", short_name="Flamengo", nation_id=3, reputation=7800, gender=SimpleNamespace(raw=0), parent_club_uid=None),
            SimpleNamespace(uid=323, unique_id=323, name="Fluminense", short_name="Fluminense", nation_id=3, reputation=7200, gender=SimpleNamespace(raw=0), parent_club_uid=None),
        ]

        def make_player(uid: int, name: str, club_uid: int | None, pos: tuple[str, ...] = ("GK",)) -> SimpleNamespace:
            return SimpleNamespace(
                uid=uid,
                unique_id=uid,
                name=name,
                age=22,
                height_cm=190,
                nation_id=2,
                left_foot=10,
                right_foot=20,
                natural_positions=pos,
                accomplished_positions=(),
                club_uid=club_uid,
                club_name="Hull City" if club_uid == 665 else "",
                club_short_name="Hull City" if club_uid == 665 else "",
                club_reputation=6500 if club_uid == 665 else 0,
                team_id=489 if club_uid == 665 else 100 + uid,
                team_slot=0,
                team_club_uid=None,
                team_club_name=None,
                on_loan=False,
                loan_parent_club_name=None,
                transfer_value=5_000_000,
                transfer_value_state="ok",
                contract=None,
            )

        players = [
            make_player(2000184142, "Tommaso Martinelli", 665, ("GK",)),
            make_player(2001, "Duplicate Stats Player", 665, ("MC",)),
            make_player(2002, "Brazil Transfer To Hull", 665, ("MC",)),
            make_player(2003, "Brazil Stay 1", 322, ("MC",)),
            make_player(2004, "Brazil Stay 2", 323, ("MC",)),
            make_player(2005, "Free Agent Released", None, ("MC",)),
        ]

        def make_row(
            player_uid: int,
            club_uid: int,
            *,
            team_id: int,
            minutes: int,
            starts: int = 1,
            subs: int = 0,
            rated: int = 1,
            avg: float = 7.0,
            season_year: int | None = None,
            kind: str = "league",
            team_slot: int = 0,
            **overrides: object,
        ) -> SimpleNamespace:
            data: dict[str, object] = {field: 0 for field in build_moneyball.SUM_COUNT_FIELDS}
            data.update(
                {
                    "player_uid": player_uid,
                    "club_uid": club_uid,
                    "team_id": team_id,
                    "team_slot": team_slot,
                    "kind": kind,
                    "minutes": minutes,
                    "starts": starts,
                    "substitute_appearances": subs,
                    "rated_appearances": rated,
                    "average_rating": avg,
                }
            )
            if season_year is not None:
                data["season_year"] = season_year
            data.update(overrides)
            return SimpleNamespace(**data)

        fake_save = SimpleNamespace(
            info=SimpleNamespace(game_date=date(2030, 2, 16)),
            managed_clubs=lambda: [SimpleNamespace(club_uid=665, club_name="Hull City", club_short_name="Hull City", manager_name="Mgr")],
            clubs=lambda: clubs,
            nations=lambda: [
                SimpleNamespace(nation_id=1, database_id=1),
                SimpleNamespace(nation_id=2, database_id=2),
                SimpleNamespace(nation_id=3, database_id=3),
            ],
            competitions=lambda: [],
            league_tables=lambda: [],
            fixtures=lambda: [],
            players=lambda: players,
            player_season_stats=lambda: [
                # Martinelli: 90 mins at Hull (below 450 alone)
                make_row(
                    2000184142, 665, team_id=489, minutes=90, starts=1, rated=1, avg=7.6,
                    expected_goals_prevented=0.48, saves_held=2, saves_parried=1, saves_tipped=1,
                    shots_on_target_faced=5, goals_allowed=1, clean_sheets=0,
                    passes_attempted=30, passes_completed=24, pressures_attempted=4, pressures_completed=2,
                ),
                # Duplicate Stats Player: already has club 1129 in player_season_stats
                make_row(2001, 1129, team_id=869, minutes=900, starts=10, rated=10, avg=7.0, goals=3),
                # Brazil Transfer To Hull: 180 mins at Hull
                make_row(2002, 665, team_id=489, minutes=180, starts=2, rated=2, avg=7.0, goals=1),
                # Brazil Stay 1: new 2030 season stats (540 mins)
                make_row(2003, 322, team_id=227, minutes=540, starts=6, rated=6, avg=7.1, goals=2),
            ],
            player_season_history=lambda: [
                # Martinelli prior club Fiorentina (2029-30 ongoing Italy): MUST MERGE
                make_row(
                    2000184142, 1129, team_id=869, season_year=2029, minutes=1859, starts=21, rated=21, avg=7.1,
                    expected_goals_prevented=3.5, saves_held=27, saves_parried=37, saves_tipped=18,
                    shots_on_target_faced=102, goals_allowed=20, clean_sheets=7,
                    passes_attempted=525, passes_completed=420, pressures_attempted=None, pressures_completed=None,
                ),
                # Ignored rows for Martinelli: prior season, cup, women's club, reserve slot, child affiliate, current club
                make_row(2000184142, 1129, team_id=869, season_year=2028, minutes=1800, starts=20, rated=20, avg=6.8),
                make_row(2000184142, 1129, team_id=869, season_year=2029, kind="cup", minutes=270, starts=3, rated=3, avg=7.2),
                make_row(2000184142, 1130, team_id=870, season_year=2029, minutes=900, starts=10, rated=10, avg=7.5),
                make_row(2000184142, 1129, team_id=871, season_year=2029, team_slot=1, minutes=450, starts=5, rated=5, avg=7.0),
                make_row(2000184142, 666, team_id=490, season_year=2029, minutes=450, starts=5, rated=5, avg=7.0),
                make_row(2000184142, 665, team_id=489, season_year=2029, minutes=90, starts=1, rated=1, avg=7.6),
                # Duplicate Stats Player: same club_uid=1129 already in player_season_stats -> MUST NOT DOUBLE-COUNT
                make_row(2001, 1129, team_id=869, season_year=2029, minutes=900, starts=10, rated=10, avg=7.0, goals=3),
                # Completed 2029 calendar-year nation (Brazil, nation_id=3): 2/3 rows are same-club -> EXCLUDE ALL BRAZIL
                make_row(2002, 322, team_id=227, season_year=2029, minutes=2700, starts=30, rated=30, avg=7.4, goals=8),
                make_row(2003, 322, team_id=227, season_year=2029, minutes=3000, starts=33, rated=33, avg=7.2, goals=9),
                make_row(2004, 323, team_id=228, season_year=2029, minutes=2500, starts=28, rated=28, avg=7.0, goals=4),
                # Free Agent Released from ongoing Italy 2029-30 -> MUST MERGE
                make_row(2005, 1129, team_id=869, season_year=2029, minutes=900, starts=10, rated=10, avg=6.9, goals=2),
            ],
        )

        class _Ctx:
            def __enter__(self) -> SimpleNamespace:
                return fake_save

            def __exit__(self, *_: object) -> None:
                return None

        with (
            mock.patch.object(build_moneyball.fmsave, "open", return_value=_Ctx()),
            mock.patch.object(build_moneyball, "_club_reputation_map", return_value={665: 6500, 1129: 7500}),
        ):
            snap = build_moneyball._load_save_snapshot(Path("dummy.fm"), {}, {1: "England", 2: "Italy", 3: "Brazil"})

        agg = snap["stats_agg"]
        # Martinelli merged cleanly: 1859 + 90 = 1949 mins, 22 starts, weighted rating = (21*7.1 + 7.6)/22 = 7.12
        m_agg = agg[2000184142]
        self.assertEqual(m_agg["minutes"], 1949.0)
        self.assertEqual(m_agg["starts"], 22.0)
        self.assertAlmostEqual(m_agg["expected_goals_prevented"], 3.98, places=4)
        # AGENTS.md: None in history poisons mixed stint so unavailable pressures never become partial counts or 0
        self.assertIsNone(m_agg["pressures_attempted"])
        self.assertIsNone(m_agg["pressures_completed"])

        # Build player records: Martinelli crosses MIN_MINUTES_DATASET (450) and enters GK pool + hull_squad
        pool_records, squad_records, _, _ = build_moneyball._build_player_records(snap)
        gk_by_uid = {r["uid"]: r for r in pool_records["GK"]}
        self.assertIn("2000184142", gk_by_uid)
        mart = gk_by_uid["2000184142"]
        self.assertEqual(mart["minutes"], 1949)
        self.assertEqual(mart["starts"], 22)
        self.assertEqual(mart["apps"], 22)
        self.assertEqual(mart["avg_rating"], 7.12)
        self.assertEqual(mart["xg_prevented_p90"], round(3.98 / (1949.0 / 90.0), 3))
        self.assertIsNone(mart["pressures_att_p90"])
        self.assertIsNone(mart["pressures_cmp_p90"])
        self.assertIn("2000184142", {r["uid"] for r in squad_records})

        # Duplicate stats player was NOT double-counted
        self.assertEqual(agg[2001]["minutes"], 900.0)
        self.assertEqual(agg[2001]["goals"], 3.0)

        # Completed calendar-year Brazil 2029 rows were NOT merged
        self.assertEqual(agg[2002]["minutes"], 180.0)
        self.assertEqual(agg[2003]["minutes"], 540.0)
        self.assertNotIn(2004, agg)

        # Free agent released mid-season from ongoing league retains 2029-30 stats
        self.assertEqual(agg[2005]["minutes"], 900.0)
        self.assertEqual(agg[2005]["goals"], 2.0)

    def test_midseason_history_merge_metric_qa_none_zero_nonzero_scoring(self) -> None:
        clubs_by_uid = {
            665: SimpleNamespace(uid=665, nation_id=1, gender=SimpleNamespace(raw=0), parent_club_uid=None),
            1129: SimpleNamespace(uid=1129, nation_id=2, gender=SimpleNamespace(raw=0), parent_club_uid=None),
        }
        players_by_uid = {
            uid: SimpleNamespace(uid=uid, club_uid=665, team_club_uid=None, team_slot=0)
            for uid in (1, 2, 3)
        }

        def make_row(player_uid: int, club_uid: int, pressures_completed: float | None, *, season_year: int | None = None) -> SimpleNamespace:
            data: dict[str, object] = {field: 0 for field in build_moneyball.SUM_COUNT_FIELDS}
            data.update(
                {
                    "player_uid": player_uid,
                    "club_uid": club_uid,
                    "team_id": club_uid,
                    "team_slot": 0,
                    "kind": "league",
                    "minutes": 450,
                    "starts": 5,
                    "rated_appearances": 5,
                    "average_rating": 7.0,
                    "goals": 2,
                    "pressures_attempted": None if pressures_completed is None else pressures_completed * 2,
                    "pressures_completed": pressures_completed,
                }
            )
            if season_year is not None:
                data["season_year"] = season_year
            return SimpleNamespace(**data)

        # Player 1: unavailable (None) in history + non-zero in stats -> must remain None
        # Player 2: real zero (0) in history + real zero (0) in stats -> must remain 0.0
        # Player 3: known non-zero (15) in history + known non-zero (30) in stats -> 45.0 (4.5 / 90)
        stats_agg = build_moneyball._aggregate_league_stats(
            season_stats=[
                make_row(1, 665, 10),
                make_row(2, 665, 0),
                make_row(3, 665, 30),
            ],
            season_history=[
                make_row(1, 1129, None, season_year=2029),
                make_row(2, 1129, 0, season_year=2029),
                make_row(3, 1129, 15, season_year=2029),
            ],
            players_by_uid=players_by_uid,
            clubs_by_uid=clubs_by_uid,
            season_start_year=2029,
        )

        pool_st: list[dict[str, object]] = []
        for uid in (1, 2, 3):
            metrics = build_moneyball._compute_metrics(stats_agg[uid])
            row: dict[str, object] = {"uid": str(uid), "name": f"P{uid}", "is_hull": True}
            row.update(metrics)
            pool_st.append(row)

        with tempfile.TemporaryDirectory() as td:
            csv_dir = Path(td) / "csv"
            data_dir = Path(td) / "data"
            csv_dir.mkdir()
            data_dir.mkdir()
            build_moneyball._score_and_write_groups({"ST": pool_st}, [], "2029-30", csv_dir, data_dir)
            payload = json.loads((data_dir / "ST.json").read_text(encoding="utf-8"))
            by_uid = {p["uid"]: p for p in payload["players"]}

            # Unavailable stays None with no percentile/role-score contribution
            self.assertIsNone(by_uid["1"]["pressures_cmp_p90"])
            self.assertIsNone(by_uid["1"]["pct_pressures_cmp_p90"])
            self.assertEqual(by_uid["1"]["score_complete_forward"], 50.0)

            # Real zero stays 0.0 and gets bottom percentile (25) among [0.0, 4.5]
            self.assertEqual(by_uid["2"]["pressures_cmp_p90"], 0.0)
            self.assertEqual(by_uid["2"]["pct_pressures_cmp_p90"], 25)

            # Known non-zero keeps expected per-90 (45 / 10 = 4.5) and top percentile (75)
            self.assertEqual(by_uid["3"]["pressures_cmp_p90"], 4.5)
            self.assertEqual(by_uid["3"]["pct_pressures_cmp_p90"], 75)
            self.assertLess(by_uid["2"]["score_complete_forward"], by_uid["3"]["score_complete_forward"])

    def test_filtered_reserve_row_does_not_block_first_team_history_at_same_club(self) -> None:
        clubs_by_uid = {
            665: SimpleNamespace(uid=665, nation_id=1, gender=SimpleNamespace(raw=0), parent_club_uid=None),
            1129: SimpleNamespace(uid=1129, nation_id=2, gender=SimpleNamespace(raw=0), parent_club_uid=None),
        }
        players_by_uid = {
            10: SimpleNamespace(uid=10, club_uid=665, team_club_uid=None, team_slot=0),
        }

        def make_row(
            club_uid: int,
            team_id: int,
            team_slot: int,
            minutes: int,
            goals: int,
            *,
            season_year: int | None = None,
        ) -> SimpleNamespace:
            data: dict[str, object] = {field: 0 for field in build_moneyball.SUM_COUNT_FIELDS}
            data.update(
                {
                    "player_uid": 10,
                    "club_uid": club_uid,
                    "team_id": team_id,
                    "team_slot": team_slot,
                    "kind": "league",
                    "minutes": minutes,
                    "starts": minutes // 90,
                    "rated_appearances": minutes // 90,
                    "average_rating": 7.0,
                    "goals": goals,
                }
            )
            if season_year is not None:
                data["season_year"] = season_year
            return SimpleNamespace(**data)

        # Filtered reserve row at prior club 1129 (team_slot=1) in season_stats must be skipped
        # without poisoning seen_clubs_by_uid / seen_teams_by_uid for the legitimate first-team
        # history row at club 1129 (team_slot=0).
        stats_agg = build_moneyball._aggregate_league_stats(
            season_stats=[
                make_row(665, 489, team_slot=0, minutes=180, goals=1),
                make_row(1129, 869, team_slot=1, minutes=90, goals=9),
            ],
            season_history=[
                make_row(1129, 869, team_slot=0, minutes=900, goals=4, season_year=2029),
            ],
            players_by_uid=players_by_uid,
            clubs_by_uid=clubs_by_uid,
            season_start_year=2029,
        )

        self.assertEqual(stats_agg[10]["minutes"], 1080.0)
        self.assertEqual(stats_agg[10]["goals"], 5.0)

    def test_load_save_snapshot_handles_player_season_history_exception(self) -> None:
        def make_stat(player_uid: int, minutes: int) -> SimpleNamespace:
            data: dict[str, object] = {field: 0 for field in build_moneyball.SUM_COUNT_FIELDS}
            data.update(
                {
                    "player_uid": player_uid,
                    "club_uid": 10,
                    "team_id": 10,
                    "team_slot": 0,
                    "kind": "league",
                    "minutes": minutes,
                    "starts": 5,
                    "rated_appearances": 5,
                    "average_rating": 7.1,
                }
            )
            return SimpleNamespace(**data)

        def raise_history_error() -> list[SimpleNamespace]:
            raise RuntimeError("missing season history archive")

        fake_save = SimpleNamespace(
            info=SimpleNamespace(game_date=date(2030, 3, 1), build="27.1.1+2511875"),
            managed_clubs=lambda: [SimpleNamespace(club_uid=10, club_name="Club A", club_short_name="Club A", manager_name="Mgr")],
            clubs=lambda: [SimpleNamespace(uid=10, unique_id=10, name="Club A", short_name="Club A", nation_id=1, reputation=5000, gender=SimpleNamespace(raw=0), parent_club_uid=None)],
            nations=lambda: [SimpleNamespace(nation_id=1, database_id=1)],
            competitions=lambda: [],
            league_tables=lambda: [],
            fixtures=lambda: [],
            players=lambda: [SimpleNamespace(uid=1, unique_id=101, name="Player One", club_uid=10, team_id=10, team_club_uid=None, team_slot=0)],
            player_season_stats=lambda: [make_stat(1, 540)],
            player_season_history=raise_history_error,
        )

        class _Ctx:
            def __enter__(self) -> SimpleNamespace:
                return fake_save

            def __exit__(self, *_: object) -> None:
                return None

        with (
            mock.patch.object(build_moneyball.fmsave, "open", return_value=_Ctx()),
            mock.patch.object(build_moneyball, "_club_reputation_map", return_value={10: 5000}),
        ):
            snap = build_moneyball._load_save_snapshot(Path("dummy.fm"), {}, {1: "England"})

        self.assertEqual(snap["stats_agg"][1]["minutes"], 540.0)

    def test_recover_league_pressures_and_snapshot_alignment(self) -> None:
        from fmsave._layouts.fm27_27_0_0 import SEASON_STATS as FM27_SEASON_STATS
        from fmsave.readers.season_stats import RawSeasonRecord, SeasonStatsWalk

        lg_slot = FM27_SEASON_STATS.slot_kinds.index("league")
        field_offs = {name: (off, code) for name, off, code, _ in FM27_SEASON_STATS.fields}
        min_off, min_code = field_offs["minutes"]
        pa_off, pa_code = field_offs["pressures_attempted"]
        pc_off, pc_code = field_offs["pressures_completed"]

        def make_line(mins: int, pa: int, pc: int) -> bytes:
            buf = bytearray(FM27_SEASON_STATS.line_bytes)
            struct.pack_into(f"<{min_code}", buf, min_off, mins)
            struct.pack_into(f"<{pa_code}", buf, pa_off, pa)
            struct.pack_into(f"<{pc_code}", buf, pc_off, pc)
            return bytes(buf)

        def pack_lines(specs: list[tuple[int, int, int]]) -> tuple[bytes, list[int]]:
            raw = bytearray()
            offs = []
            for mins, pa, pc in specs:
                offs.append(len(raw))
                raw.extend(make_line(mins, pa, pc))
            return bytes(raw), offs

        body, offs = pack_lines([
            (900, 52, 18),  # 0: uid 1, team 10 -> non-zero
            (900, 0, 0),    # 1: uid 2, team 10 -> real zero
            (0, 99, 99),    # 2: uid 3, team 10 -> 0-minute skipped row (same team key!)
            (500, 30, 10),  # 3: uid 3, team 10 -> valid row after 0-minute skip
            (900, 44, 12),  # 4: uid 4, team 10 -> minutes mismatch against st.minutes=450
        ])

        def own_slots(off: int) -> tuple[int | None, ...]:
            slots: list[int | None] = [None] * len(FM27_SEASON_STATS.slot_kinds)
            slots[lg_slot] = off
            return tuple(slots)

        walk = SeasonStatsWalk(
            records=(
                RawSeasonRecord(key=1, own_lines=own_slots(offs[0]), other_teams=()),
                RawSeasonRecord(key=2, own_lines=own_slots(offs[1]), other_teams=()),
                RawSeasonRecord(
                    key=3,
                    own_lines=own_slots(offs[2]),
                    other_teams=((10, own_slots(offs[3])),),
                ),
                RawSeasonRecord(key=4, own_lines=own_slots(offs[4]), other_teams=()),
            )
        )

        clubs = [
            SimpleNamespace(
                uid=10,
                unique_id=10,
                name="Club A",
                short_name="Club A",
                nation_id=1,
                reputation=5000,
                gender=SimpleNamespace(raw=0),
            )
        ]
        players = [
            SimpleNamespace(uid=1, unique_id=101, name="Press NonZero", club_uid=10, team_id=10, team_club_uid=None, team_slot=0),
            SimpleNamespace(uid=2, unique_id=102, name="Press Zero", club_uid=10, team_id=10, team_club_uid=None, team_slot=0),
            SimpleNamespace(uid=3, unique_id=103, name="Press Aligned", club_uid=10, team_id=10, team_club_uid=None, team_slot=0),
            SimpleNamespace(uid=4, unique_id=104, name="Press Mismatch", club_uid=10, team_id=10, team_club_uid=None, team_slot=0),
        ]
        player_records = SimpleNamespace(
            pindexes=[0, 1, 2, 3],
            position_by_uid={1: 0, 2: 1, 3: 2, 4: 3},
        )

        def make_stat(player_uid: int, mins: int) -> SimpleNamespace:
            data: dict[str, object] = {field: 0 for field in build_moneyball.SUM_COUNT_FIELDS}
            data.update(
                {
                    "player_uid": player_uid,
                    "team_id": 10,
                    "club_uid": 10,
                    "kind": "league",
                    "minutes": mins,
                    "starts": 10 if mins else 0,
                    "rated_appearances": 10 if mins else 0,
                    "average_rating": 7.0 if mins else None,
                    "pressures_attempted": None,
                    "pressures_completed": None,
                }
            )
            return SimpleNamespace(**data)

        fake_context = SimpleNamespace(player_records=lambda: player_records)
        fake_save = SimpleNamespace(
            _container_index=object(),
            _context=fake_context,
            info=SimpleNamespace(game_date=date(2030, 5, 1), build="27.1.1+2511875"),
            managed_clubs=lambda: [SimpleNamespace(club_uid=10, club_name="Club A", club_short_name="Club A", manager_name="Mgr")],
            clubs=lambda: clubs,
            nations=lambda: [SimpleNamespace(nation_id=1, database_id=1)],
            competitions=lambda: [],
            league_tables=lambda: [],
            fixtures=lambda: [],
            players=lambda: players,
            player_season_stats=lambda: [
                make_stat(1, 900),
                make_stat(2, 900),
                make_stat(3, 0),
                make_stat(3, 500),
                make_stat(4, 450),
            ],
        )

        class _Ctx:
            def __enter__(self) -> SimpleNamespace:
                return fake_save

            def __exit__(self, *_: object) -> None:
                return None

        unsupported_layout = replace(
            FM27_SEASON_STATS,
            unsupported_fields=("goals_outside_box", "pressures_attempted", "pressures_completed"),
        )
        with (
            mock.patch.object(build_moneyball.fmsave, "open", return_value=_Ctx()),
            mock.patch.object(build_moneyball, "_club_reputation_map", return_value={10: 5000}),
            mock.patch("fmsave.readers.season_stats.find_season_stats_layout", return_value=unsupported_layout),
            mock.patch("fmsave.readers.season_stats.read_season_stats_section", return_value=(body, walk)),
        ):
            snap = build_moneyball._load_save_snapshot(Path("dummy.fm"), {}, {1: "England"})

        agg = snap["stats_agg"]
        self.assertEqual(agg[1]["pressures_attempted"], 52.0)
        self.assertEqual(agg[1]["pressures_completed"], 18.0)
        self.assertEqual(agg[2]["pressures_attempted"], 0.0)
        self.assertEqual(agg[2]["pressures_completed"], 0.0)
        self.assertEqual(agg[3]["pressures_attempted"], 30.0)
        self.assertEqual(agg[3]["pressures_completed"], 10.0)
        self.assertIsNone(agg[4]["pressures_attempted"])
        self.assertIsNone(agg[4]["pressures_completed"])

        supported_layout = replace(FM27_SEASON_STATS, unsupported_fields=())
        with mock.patch("fmsave.readers.season_stats.find_season_stats_layout", return_value=supported_layout):
            self.assertEqual(build_moneyball._recover_league_pressures(fake_save, fake_save.info), {})

    def test_materialize_all_metrics_and_score_groups_handle_none_vs_zero(self) -> None:
        all_unavail_records = [
            {"goals_p90": 0.0, "pressures_cmp_p90": None},
            {"goals_p90": 0.0, "pressures_cmp_p90": None},
        ]
        all_unavail_catalog = {m["key"] for m in build_moneyball._materialize_all_metrics(all_unavail_records)}
        self.assertIn("goals_p90", all_unavail_catalog)
        self.assertNotIn("pressures_cmp_p90", all_unavail_catalog)

        mixed_records = [
            {"goals_p90": 0.2, "pressures_cmp_p90": None},
            {"goals_p90": 0.0, "pressures_cmp_p90": 0.0},
            {"goals_p90": 0.5, "pressures_cmp_p90": 4.5},
        ]
        mixed_catalog = {m["key"] for m in build_moneyball._materialize_all_metrics(mixed_records)}
        self.assertIn("pressures_cmp_p90", mixed_catalog)

        def make_st_row(uid: str, pressures: float | None, other_val: float | None = 1.0) -> dict[str, object]:
            row: dict[str, object] = {
                "uid": uid,
                "name": f"Player {uid}",
                "minutes": 900,
                "is_hull": False,
            }
            for key, _, _ in build_moneyball.POSITION_METRICS["ST"]:
                row[key] = other_val
            row["pressures_cmp_p90"] = pressures
            return row

        pool = {
            "ST": [
                make_st_row("1", None),
                make_st_row("2", 0.0),
                make_st_row("3", 4.5),
                make_st_row("4", None, other_val=None),
            ]
        }
        with tempfile.TemporaryDirectory() as td:
            csv_dir = Path(td) / "csv"
            data_dir = Path(td) / "data"
            csv_dir.mkdir()
            data_dir.mkdir()
            build_moneyball._score_and_write_groups(pool, [], "2029-30", csv_dir, data_dir)
            payload = json.loads((data_dir / "ST.json").read_text(encoding="utf-8"))
            by_uid = {p["uid"]: p for p in payload["players"]}

            self.assertIsNone(by_uid["1"]["pressures_cmp_p90"])
            self.assertIsNone(by_uid["1"]["pct_pressures_cmp_p90"])
            self.assertEqual(by_uid["1"]["score_overall"], 50.0)
            self.assertEqual(by_uid["1"]["score_complete_forward"], 50.0)

            self.assertEqual(by_uid["2"]["pressures_cmp_p90"], 0.0)
            self.assertEqual(by_uid["2"]["pct_pressures_cmp_p90"], 25)
            self.assertEqual(by_uid["3"]["pct_pressures_cmp_p90"], 75)
            self.assertLess(by_uid["2"]["score_complete_forward"], by_uid["3"]["score_complete_forward"])

            self.assertIsNone(by_uid["4"]["score_overall"])
            self.assertIsNone(payload["players"][-1]["score_overall"])

    def test_percentile_score(self) -> None:
        vals = [1.0, 2.0, 2.0, 4.0]
        self.assertEqual(build_moneyball._percentile_score([], 5.0, True), 50)
        self.assertEqual(build_moneyball._percentile_score(vals, 1.0, True), 12)
        self.assertEqual(build_moneyball._percentile_score(vals, 2.0, True), 50)
        self.assertEqual(build_moneyball._percentile_score(vals, 4.0, True), 88)
        self.assertEqual(build_moneyball._percentile_score(vals, 4.0, False), 12)

    def test_atomic_write_helpers(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            target = Path(td) / "sub" / "data.json"
            build_moneyball._write_json_atomic(target, {"ok": True, "n": 2})
            self.assertTrue(target.is_file())
            self.assertEqual(json.loads(target.read_text(encoding="utf-8")), {"ok": True, "n": 2})
            self.assertEqual(len(list(target.parent.iterdir())), 1)

    def test_build_player_records_prefers_affiliate_team_club(self) -> None:
        def make_stats(minutes: float) -> dict[str, float]:
            raw: dict[str, float] = defaultdict(float)
            raw["minutes"] = minutes
            raw["starts"] = 10.0
            raw["_rating_sum"] = 70.0
            raw["_rating_apps"] = 10.0
            return raw

        def make_player(**overrides: object) -> SimpleNamespace:
            base = {
                "uid": 1,
                "unique_id": 1001,
                "name": "Test Player",
                "age": 20,
                "height_cm": 185,
                "nation_id": 170,
                "left_foot": 20,
                "right_foot": 10,
                "natural_positions": ("DC",),
                "accomplished_positions": (),
                "club_uid": 1686,
                "club_name": "Atlético de Madrid",
                "club_short_name": "Atlético de Madrid",
                "club_reputation": 8827,
                "team_club_uid": None,
                "team_club_name": None,
                "on_loan": False,
                "loan_parent_club_name": None,
                "transfer_value": 1_000_000,
                "transfer_value_state": "ok",
                "contract": None,
            }
            base.update(overrides)
            return SimpleNamespace(**base)

        clubs_by_uid = {
            1686: SimpleNamespace(
                uid=1686, unique_id=1687, name="Atlético de Madrid", short_name="Atlético de Madrid", nation_id=170, reputation=8827
            ),
            814105: SimpleNamespace(
                uid=814105, unique_id=814344, name="A. Madrid C", short_name="A. Madrid C", nation_id=170, reputation=2350
            ),
            1478: SimpleNamespace(
                uid=1478, unique_id=1478, name="FC Porto", short_name="Porto", nation_id=155, reputation=8000
            ),
            55000308: SimpleNamespace(
                uid=55000308, unique_id=55000308, name="FC Porto B", short_name="Porto B", nation_id=155, reputation=4200
            ),
            999001: SimpleNamespace(
                uid=999001, unique_id=999002, name="Unrated B", short_name="Unrated B", nation_id=170, reputation=None
            ),
        }

        players = {
            10: make_player(
                uid=10,
                unique_id=1010,
                name="Jorge Luis Delgado",
                club_uid=1686,
                team_club_uid=814105,
                team_club_name="A. Madrid C",
            ),
            11: make_player(
                uid=11,
                unique_id=1011,
                name="First Team CB",
                club_uid=1686,
                team_club_uid=None,
                team_club_name=None,
            ),
            12: make_player(
                uid=12,
                unique_id=1012,
                name="Porto B CB",
                club_uid=1478,
                club_name="FC Porto",
                club_short_name="Porto",
                club_reputation=8000,
                team_club_uid=55000308,
                team_club_name="FC Porto B",
            ),
            13: make_player(
                uid=13,
                unique_id=1013,
                name="Unrated Affiliate CB",
                club_uid=1686,
                team_club_uid=999001,
                team_club_name="Unrated B",
            ),
            14: make_player(
                uid=14,
                unique_id=1014,
                name="Free Agent CB",
                club_uid=None,
                club_name=None,
                club_short_name=None,
                club_reputation=None,
                team_club_uid=None,
                team_club_name=None,
            ),
        }

        snapshot = {
            "clubs_by_uid": clubs_by_uid,
            "club_reps": {1686: 8827, 814105: 2350, 1478: 8000, 55000308: 4200},
            "nations_by_id": {170: "Spain", 155: "Portugal"},
            "resolved_leagues": {
                1686: ("LALIGA EA SPORTS", "67"),
                1478: ("Liga Portugal Betclic", "60"),
                55000308: ("Liga Portugal 2 Meu Super", "61"),
            },
            "players_by_uid": players,
            "stats_agg": {uid: make_stats(900.0) for uid in players},
            "managed_uid": "1686",
        }

        pool_records, squad_records, _search_rows, club_catalog = build_moneyball._build_player_records(snapshot)
        by_name = {r["name"]: r for r in pool_records["CB"]}

        delgado = by_name["Jorge Luis Delgado"]
        self.assertEqual(delgado["club"], "A. Madrid C")
        self.assertEqual(delgado["club_uid"], "814105")
        self.assertEqual(delgado["club_img_id"], "814344")
        self.assertEqual(delgado["club_rep"], 2350)
        self.assertEqual(delgado["league"], "Spain (Other)")
        self.assertEqual(delgado["league_id"], "")
        self.assertTrue(delgado["is_hull"])

        first_team = by_name["First Team CB"]
        self.assertEqual(first_team["club"], "Atlético de Madrid")
        self.assertEqual(first_team["club_uid"], "1686")
        self.assertEqual(first_team["club_img_id"], "1687")
        self.assertEqual(first_team["club_rep"], 8827)
        self.assertEqual(first_team["league"], "LALIGA EA SPORTS")
        self.assertEqual(first_team["league_id"], "67")
        self.assertTrue(first_team["is_hull"])

        porto_b = by_name["Porto B CB"]
        self.assertEqual(porto_b["club"], "Porto B")
        self.assertEqual(porto_b["club_uid"], "55000308")
        self.assertEqual(porto_b["club_rep"], 4200)
        self.assertEqual(porto_b["league"], "Liga Portugal 2 Meu Super")
        self.assertEqual(porto_b["league_id"], "61")
        self.assertFalse(porto_b["is_hull"])

        unrated_b = by_name["Unrated Affiliate CB"]
        self.assertEqual(unrated_b["club"], "Unrated B")
        self.assertEqual(unrated_b["club_rep"], 0)

        free_agent = by_name["Free Agent CB"]
        self.assertEqual(free_agent["club"], "Free Agent")
        self.assertEqual(free_agent["club_uid"], "")
        self.assertEqual(free_agent["club_rep"], 0)
        self.assertEqual(free_agent["league"], "Free Agent")

        self.assertEqual(club_catalog["814105"]["club"], "A. Madrid C")
        self.assertEqual(club_catalog["814105"]["league"], "Spain (Other)")
        self.assertEqual(club_catalog["55000308"]["club"], "Porto B")
        self.assertEqual(club_catalog["55000308"]["league"], "Liga Portugal 2 Meu Super")
        self.assertEqual({r["name"] for r in squad_records}, {"Jorge Luis Delgado", "First Team CB", "Unrated Affiliate CB"})

    def test_build_player_records_own_club_reserves_and_youth(self) -> None:
        def make_stats(minutes: float) -> dict[str, float]:
            raw: dict[str, float] = defaultdict(float)
            raw["minutes"] = minutes
            raw["starts"] = 12.0
            raw["_rating_sum"] = 84.0
            raw["_rating_apps"] = 12.0
            return raw

        def make_player(**overrides: object) -> SimpleNamespace:
            base = {
                "uid": 1,
                "unique_id": 1001,
                "name": "Player",
                "age": 20,
                "height_cm": 185,
                "nation_id": 143,
                "left_foot": 10,
                "right_foot": 20,
                "natural_positions": ("STC",),
                "accomplished_positions": (),
                "club_uid": 886,
                "club_name": "Toulouse FC",
                "club_short_name": "Toulouse",
                "club_reputation": 6768,
                "team_id": 686,
                "team_slot": 0,
                "team_club_uid": None,
                "team_club_name": None,
                "on_loan": False,
                "loan_parent_club_name": None,
                "transfer_value": 5000,
                "transfer_value_state": "ok",
                "contract": None,
            }
            base.update(overrides)
            return SimpleNamespace(**base)

        clubs_by_uid = {
            886: SimpleNamespace(uid=886, unique_id=886, name="Toulouse FC", short_name="Toulouse", nation_id=143, reputation=6768),
            1135: SimpleNamespace(uid=1135, unique_id=1135, name="FC Internazionale Milano", short_name="Inter", nation_id=150, reputation=8420),
            665: SimpleNamespace(uid=665, unique_id=665, name="Hull City AFC", short_name="Hull City", nation_id=139, reputation=6782),
        }
        players = {
            1: make_player(uid=1, name="Toulouse First Team", club_uid=886, team_id=686, team_slot=0),
            2: make_player(uid=2, name="Enzo Faty", club_uid=886, team_id=17585, team_slot=1),
            3: make_player(uid=3, name="Toulouse U19 ST", club_uid=886, team_id=35248, team_slot=2),
            4: make_player(
                uid=4,
                name="Inter U23 ST",
                club_uid=1135,
                club_name="FC Internazionale Milano",
                club_short_name="Inter",
                club_reputation=8420,
                team_id=34147,
                team_slot=1,
            ),
            5: make_player(
                uid=5,
                name="Hull U21 ST",
                club_uid=665,
                club_name="Hull City AFC",
                club_short_name="Hull City",
                club_reputation=6782,
                team_id=35041,
                team_slot=1,
            ),
        }
        snapshot = {
            "clubs_by_uid": clubs_by_uid,
            "club_reps": {886: 6768, 1135: 8420, 665: 6782},
            "nations_by_id": {143: "France", 150: "Italy", 139: "England"},
            "resolved_leagues": {886: ("Ligue 1 McDonald's", "16"), 1135: ("Serie A Enilive", "32"), 665: ("Premier League", "11")},
            "resolved_team_leagues": {
                686: ("Ligue 1 McDonald's", "16"),
                35248: ("French Under 19 National - Group D", "9001"),
                34147: ("Serie BKT", "33"),
                35041: ("Premier League 2 Division 2", "9002"),
            },
            "players_by_uid": players,
            "stats_agg": {uid: make_stats(1200.0) for uid in players},
            "managed_uid": "665",
        }

        pool_records, squad_records, _search_rows, club_catalog = build_moneyball._build_player_records(snapshot)
        by_name = {r["name"]: r for r in pool_records["ST"]}

        self.assertEqual(by_name["Toulouse First Team"]["club"], "Toulouse")
        self.assertEqual(by_name["Toulouse First Team"]["club_uid"], "886")
        self.assertEqual(by_name["Toulouse First Team"]["league"], "Ligue 1 McDonald's")
        self.assertEqual(by_name["Toulouse First Team"]["club_rep"], 6768)

        faty = by_name["Enzo Faty"]
        self.assertEqual(faty["club"], "Toulouse 2")
        self.assertEqual(faty["club_uid"], "886:t1")
        self.assertEqual(faty["club_img_id"], "886")
        self.assertEqual(faty["league"], "France (Reserves)")
        self.assertEqual(faty["club_rep"], 0)

        u19 = by_name["Toulouse U19 ST"]
        self.assertEqual(u19["club"], "Toulouse U19")
        self.assertEqual(u19["club_uid"], "886:t2")
        self.assertEqual(u19["league"], "French Under 19 National - Group D")
        self.assertEqual(u19["club_rep"], 0)

        inter_b = by_name["Inter U23 ST"]
        self.assertEqual(inter_b["club"], "Inter II")
        self.assertEqual(inter_b["club_uid"], "1135:t1")
        self.assertEqual(inter_b["league"], "Serie BKT")
        self.assertEqual(inter_b["club_rep"], 0)

        hull_u21 = by_name["Hull U21 ST"]
        self.assertEqual(hull_u21["club"], "Hull City U21")
        self.assertEqual(hull_u21["club_uid"], "665:t1")
        self.assertEqual(hull_u21["league"], "Premier League 2 Division 2")
        self.assertTrue(hull_u21["is_hull"])
        self.assertEqual([r["name"] for r in squad_records], ["Hull U21 ST"])

        self.assertEqual(club_catalog["886"]["club"], "Toulouse")
        self.assertEqual(club_catalog["886:t1"]["club"], "Toulouse 2")
        self.assertEqual(club_catalog["886:t1"]["league"], "France (Reserves)")

    def test_resolve_leagues_from_tables_supports_mixed_slot_senior_leagues(self) -> None:
        clubs = {
            1: SimpleNamespace(uid=1, nation_id=150, gender=SimpleNamespace(raw=0)),
            2: SimpleNamespace(uid=2, nation_id=150, gender=SimpleNamespace(raw=0)),
            3: SimpleNamespace(uid=3, nation_id=150, gender=SimpleNamespace(raw=0)),
            4: SimpleNamespace(uid=4, nation_id=150, gender=SimpleNamespace(raw=0)),
        }
        comps = {
            33: SimpleNamespace(id=33, database_id=33),
            99: SimpleNamespace(id=99, database_id=99),
        }
        serie_b = SimpleNamespace(
            competition_id=33,
            competition_name="Serie BKT",
            club_count=4,
            rows=[
                SimpleNamespace(club_uid=1, team_id=101, team_slot=0, played=30, rounds_per_venue=19),
                SimpleNamespace(club_uid=2, team_id=102, team_slot=0, played=30, rounds_per_venue=19),
                SimpleNamespace(club_uid=3, team_id=103, team_slot=0, played=30, rounds_per_venue=19),
                SimpleNamespace(club_uid=4, team_id=401, team_slot=1, played=30, rounds_per_venue=19),
            ],
        )
        small_cup = SimpleNamespace(
            competition_id=99,
            competition_name="National League Cup",
            club_count=4,
            rows=[
                SimpleNamespace(club_uid=1, team_id=101, team_slot=0, played=4, rounds_per_venue=None),
                SimpleNamespace(club_uid=2, team_id=102, team_slot=0, played=4, rounds_per_venue=None),
                SimpleNamespace(club_uid=3, team_id=301, team_slot=1, played=4, rounds_per_venue=None),
                SimpleNamespace(club_uid=4, team_id=401, team_slot=1, played=4, rounds_per_venue=None),
            ],
        )

        club_leagues, team_leagues = build_moneyball._resolve_leagues_from_tables([small_cup, serie_b], clubs, comps)
        self.assertEqual(club_leagues[1], ("Serie BKT", "33"))
        self.assertNotIn(4, club_leagues)
        self.assertEqual(team_leagues[401], ("Serie BKT", "33"))
        self.assertNotIn(301, team_leagues)

    def test_build_player_records_preserves_zero_vs_missing_wage_and_value(self) -> None:
        def make_stats(minutes: float) -> dict[str, float]:
            raw: dict[str, float] = defaultdict(float)
            raw["minutes"] = minutes
            raw["starts"] = 10.0
            raw["_rating_sum"] = 68.0
            raw["_rating_apps"] = 10.0
            return raw

        def make_player(**overrides: object) -> SimpleNamespace:
            base = {
                "uid": 1,
                "unique_id": 1001,
                "name": "Player",
                "age": 20,
                "height_cm": 182,
                "nation_id": 139,
                "left_foot": 10,
                "right_foot": 20,
                "natural_positions": ("STC",),
                "accomplished_positions": (),
                "club_uid": 665,
                "club_name": "Hull City AFC",
                "club_short_name": "Hull City",
                "club_reputation": 6782,
                "team_club_uid": None,
                "team_club_name": None,
                "on_loan": False,
                "loan_parent_club_name": None,
                "transfer_value": 500_000,
                "transfer_value_state": "ok",
                "contract": None,
            }
            base.update(overrides)
            return SimpleNamespace(**base)

        clubs_by_uid = {
            665: SimpleNamespace(uid=665, unique_id=665, name="Hull City AFC", short_name="Hull City", nation_id=139, reputation=6782),
        }
        players = {
            1: make_player(uid=1, name="Zero Wage Player", transfer_value=0, contract=SimpleNamespace(wage=0, end=None, squad_status=None)),
            2: make_player(uid=2, name="Missing Wage Player", transfer_value=None, transfer_value_state="unknown", contract=None),
            3: make_player(uid=3, name="Paid Wage Player", transfer_value=1_250_000, contract=SimpleNamespace(wage=15_000, end=date(2029, 6, 30), squad_status=None)),
        }
        snapshot = {
            "clubs_by_uid": clubs_by_uid,
            "club_reps": {665: 6782},
            "nations_by_id": {139: "England"},
            "resolved_leagues": {665: ("Premier League", "11")},
            "players_by_uid": players,
            "stats_agg": {uid: make_stats(900.0) for uid in players},
            "managed_uid": "665",
        }

        pool_records, _, _, _ = build_moneyball._build_player_records(snapshot)
        by_name = {r["name"]: r for r in pool_records["ST"]}

        self.assertEqual(by_name["Zero Wage Player"]["wage"], 0)
        self.assertIsNotNone(by_name["Zero Wage Player"]["wage"])
        self.assertEqual(by_name["Zero Wage Player"]["value"], 0)

        self.assertIsNone(by_name["Missing Wage Player"]["wage"])
        self.assertIsNone(by_name["Missing Wage Player"]["value"])

        self.assertEqual(by_name["Paid Wage Player"]["wage"], 15_000)
        self.assertEqual(by_name["Paid Wage Player"]["contract_end"], "2029-06-30")

    def test_tier1_derived_metrics_none_vs_real_zero_vs_nonzero(self) -> None:
        base_zero: dict[str, float | None] = {field: 0.0 for field in build_moneyball.SUM_COUNT_FIELDS}
        base_zero.update({"minutes": 900.0, "starts": 10.0, "substitute_appearances": 0.0, "_rating_sum": 70.0, "_rating_apps": 10.0})

        m_zero = build_moneyball._compute_metrics(dict(base_zero))
        for key in (
            "npxg_xa_p90",
            "npg_minus_npxg_p90",
            "a_minus_xa_p90",
            "npxg_per_shot",
            "box_shot_pct",
            "xa_per_key_pass",
            "op_key_pass_pct",
            "op_cross_share_pct",
            "prog_pass_pct",
            "net_poss_p90",
            "poss_win_pct",
            "def_actions_p90",
            "pressure_pct",
            "clean_tackle_pct",
            "net_fouls_p90",
            "gk_catch_pct",
            "xg_prev_per_sot",
        ):
            self.assertEqual(m_zero[key], 0.0, f"Expected real 0.0 for {key}")
            self.assertIsNotNone(m_zero[key])
        self.assertEqual(m_zero["start_pct"], 100.0)
        self.assertEqual(m_zero["mins_per_app"], 90.0)

        missing = dict(base_zero)
        missing.update(
            {
                "non_penalty_expected_goals": None,
                "expected_assists": None,
                "shots_outside_box": None,
                "key_passes": None,
                "open_play_crosses_attempted": None,
                "progressive_passes": None,
                "possession_won": None,
                "blocks": None,
                "pressures_completed": None,
                "fouls_made": None,
                "saves_held": None,
                "expected_goals_prevented": None,
                "substitute_appearances": None,
            }
        )
        m_none = build_moneyball._compute_metrics(missing)
        for key in (
            "npxg_xa_p90",
            "npg_minus_npxg_p90",
            "a_minus_xa_p90",
            "npxg_per_shot",
            "box_shot_pct",
            "xa_per_key_pass",
            "op_key_pass_pct",
            "op_cross_share_pct",
            "prog_pass_pct",
            "net_poss_p90",
            "poss_win_pct",
            "def_actions_p90",
            "pressure_pct",
            "clean_tackle_pct",
            "net_fouls_p90",
            "gk_catch_pct",
            "xg_prev_per_sot",
            "start_pct",
            "mins_per_app",
        ):
            self.assertIsNone(m_none[key], f"Expected None for {key} when source unavailable")

        nz = dict(base_zero)
        nz.update(
            {
                "minutes": 900.0,
                "starts": 8.0,
                "substitute_appearances": 2.0,
                "goals": 8.0,
                "penalties_taken": 2.0,
                "penalties_scored": 2.0,
                "assists": 2.0,
                "expected_goals": 6.5,
                "non_penalty_expected_goals": 4.5,
                "expected_assists": 3.5,
                "shots": 22.0,
                "shots_outside_box": 4.0,
                "key_passes": 20.0,
                "open_play_key_passes": 15.0,
                "crosses_attempted": 10.0,
                "open_play_crosses_attempted": 6.0,
                "passes_completed": 200.0,
                "progressive_passes": 40.0,
                "possession_won": 30.0,
                "possession_lost": 20.0,
                "tackles_completed": 15.0,
                "interceptions": 10.0,
                "blocks": 5.0,
                "pressures_attempted": 50.0,
                "pressures_completed": 20.0,
                "fouls_made": 5.0,
                "fouls_against": 15.0,
                "saves_held": 6.0,
                "saves_parried": 2.0,
                "saves_tipped": 2.0,
                "shots_on_target_faced": 20.0,
                "expected_goals_prevented": 2.0,
            }
        )
        m_nz = build_moneyball._compute_metrics(nz)
        self.assertEqual(m_nz["npxg_xa_p90"], 0.8)
        self.assertEqual(m_nz["npg_minus_npxg_p90"], 0.15)
        self.assertEqual(m_nz["a_minus_xa_p90"], -0.15)
        self.assertEqual(m_nz["npxg_per_shot"], 0.225)
        self.assertEqual(m_nz["box_shot_pct"], 81.82)
        self.assertEqual(m_nz["xa_per_key_pass"], 0.175)
        self.assertEqual(m_nz["op_key_pass_pct"], 75.0)
        self.assertEqual(m_nz["op_cross_share_pct"], 60.0)
        self.assertEqual(m_nz["prog_pass_pct"], 20.0)
        self.assertEqual(m_nz["net_poss_p90"], 1.0)
        self.assertEqual(m_nz["poss_win_pct"], 60.0)
        self.assertEqual(m_nz["def_actions_p90"], 3.0)
        self.assertEqual(m_nz["pressure_pct"], 40.0)
        self.assertEqual(m_nz["clean_tackle_pct"], 75.0)
        self.assertEqual(m_nz["net_fouls_p90"], 1.0)
        self.assertEqual(m_nz["gk_catch_pct"], 60.0)
        self.assertEqual(m_nz["xg_prev_per_sot"], 0.1)
        self.assertEqual(m_nz["start_pct"], 80.0)
        self.assertEqual(m_nz["mins_per_app"], 90.0)

    def test_clauses_triggers_injuries_splits_traits_consistency_and_padj(self) -> None:
        # 1. Clauses + league table triggers
        def make_clause(name: str, val: int | None) -> SimpleNamespace:
            return SimpleNamespace(kind=SimpleNamespace(label=SimpleNamespace(name=name)), value=val)

        c_rel = SimpleNamespace(
            clauses=(
                make_clause("MINIMUM_FEE_RELEASE", 12_000_000),
                make_clause("RELEGATION_RELEASE", 4_000_000),
                make_clause("OPTIONAL_EXTENSION_BY_CLUB", None),
            )
        )
        rel_info = build_moneyball._extract_contract_clauses(
            c_rel,
            {"pos": 19, "size": 20, "rel_places": 3, "prom_places": 0, "playoff_places": 0},
            transfer_value=8_000_000,
        )
        self.assertEqual(rel_info["release_clause"], 4_000_000)
        self.assertEqual(rel_info["release_clause_type"], "Relegation")
        self.assertEqual(rel_info["clause_active_trigger"], "Relegation Zone")
        self.assertTrue(rel_info["bargain_clause"])
        self.assertEqual(rel_info["clause_discount_pct"], 50.0)
        self.assertTrue(rel_info["club_option_ext"])

        no_clause = build_moneyball._extract_contract_clauses(None, None, transfer_value=5_000_000)
        self.assertIsNone(no_clause["release_clause"])
        self.assertIsNone(no_clause["clause_discount_pct"])
        self.assertFalse(no_clause["bargain_clause"])

        # 2. Injuries aggregation (unavailable vs zero vs non-zero)
        inj_rows = [
            SimpleNamespace(
                player_uid=1,
                date=date(2030, 1, 10),
                severity=SimpleNamespace(label=SimpleNamespace(name="MAJOR")),
                cause=SimpleNamespace(label=SimpleNamespace(name="IN_MATCH")),
                type_name="Torn Hamstring",
            ),
            SimpleNamespace(
                player_uid=1,
                date=date(2029, 8, 5),
                severity=SimpleNamespace(label=SimpleNamespace(name="MODERATE")),
                cause=SimpleNamespace(label=SimpleNamespace(name="IN_TRAINING")),
                type_name=None,
            ),
            SimpleNamespace(
                player_uid=1,
                date=date(2029, 10, 1),
                severity=SimpleNamespace(label=SimpleNamespace(name="MODERATE")),
                cause=SimpleNamespace(label=SimpleNamespace(name="IN_TRAINING")),
                type_name=None,
            ),
        ]
        inj_map = build_moneyball._aggregate_injuries(inj_rows, date(2030, 3, 1))
        self.assertEqual(inj_map[1]["total"], 3)
        self.assertEqual(inj_map[1]["major"], 3)
        self.assertEqual(inj_map[1]["last_12m"], 3)
        self.assertEqual(inj_map[1]["risk"], "High")
        self.assertIn("Torn Hamstring", inj_map[1]["last_injury"])

        # 3. Traits (skip UNKNOWN)
        pl_traits = SimpleNamespace(
            traits=(
                SimpleNamespace(label=SimpleNamespace(name="UNKNOWN")),
                SimpleNamespace(label=SimpleNamespace(name="DICTATES_TEMPO")),
                SimpleNamespace(label=SimpleNamespace(name="MOVES_INTO_CHANNELS")),
            )
        )
        self.assertEqual(
            build_moneyball._extract_player_traits(pl_traits),
            "Dictates Tempo;Moves Into Channels",
        )

        # 4. Multi-comp splits & career history
        clubs = {10: SimpleNamespace(uid=10, unique_id=10, name="Club A", short_name="Club A", nation_id=1, reputation=7000, gender=SimpleNamespace(raw=0))}
        cont_rows = [
            SimpleNamespace(
                player_uid=1,
                club_uid=10,
                kind="continental",
                minutes=450,
                starts=5,
                substitute_appearances=0,
                goals=2,
                assists=1,
                non_penalty_expected_goals=1.5,
                expected_assists=1.0,
                rated_appearances=5,
                average_rating=7.4,
            )
        ]
        cont = build_moneyball._aggregate_split_stats(cont_rows, clubs, "continental")
        self.assertEqual(cont[1]["minutes"], 450)
        self.assertEqual(cont[1]["avg_rating"], 7.4)
        self.assertEqual(cont[1]["npxg_xa_p90"], 0.5)
        self.assertNotIn(2, cont)

        # 5. Match consistency (<5 matches -> None, >=5 -> std, >=3 big games -> avg)
        match_rows = [
            SimpleNamespace(player_uid=1, rating=7.0, minutes=90, opponent_club_uid=20),
            SimpleNamespace(player_uid=1, rating=7.0, minutes=90, opponent_club_uid=20),
            SimpleNamespace(player_uid=1, rating=8.0, minutes=90, opponent_club_uid=20),
            SimpleNamespace(player_uid=1, rating=8.0, minutes=90, opponent_club_uid=21),
            SimpleNamespace(player_uid=1, rating=7.5, minutes=90, opponent_club_uid=21),
            SimpleNamespace(player_uid=2, rating=7.2, minutes=90, opponent_club_uid=20),
        ]
        mc = build_moneyball._aggregate_match_consistency(
            match_rows,
            {1: SimpleNamespace(uid=1, club_uid=10, team_club_uid=None), 2: SimpleNamespace(uid=2, club_uid=10, team_club_uid=None)},
            {10: 6000, 20: 7500, 21: 4000},
            {},
        )
        self.assertIn(1, mc)
        self.assertIsNotNone(mc[1]["rating_std"])
        self.assertGreater(mc[1]["rating_std"], 0.0)
        self.assertEqual(mc[1]["big_game_rating"], 7.33)
        self.assertNotIn(2, mc)

    def test_padj_bayesian_shrinkage_age_peer_and_value_efficiency(self) -> None:
        # Build 4 clubs in one league with distinct pass volumes -> verify PAdj scaling + group scores
        clubs_by_uid = {}
        club_reps = {}
        resolved_leagues = {}
        players_by_uid = {}
        stats_agg = {}
        pass_per_player = {101: 600.0, 102: 450.0, 103: 400.0, 104: 250.0}
        uid = 1
        for cid, p_cmp in pass_per_player.items():
            clubs_by_uid[cid] = SimpleNamespace(
                uid=cid, unique_id=cid, name=f"Club {cid}", short_name=f"Club {cid}", nation_id=1, reputation=6000 + (cid - 100) * 100
            )
            club_reps[cid] = 6000 + (cid - 100) * 100
            resolved_leagues[cid] = ("Premier League", "11")
            for idx in range(5):
                players_by_uid[uid] = SimpleNamespace(
                    uid=uid,
                    unique_id=uid,
                    name=f"Player {uid}",
                    age=22,
                    height_cm=180,
                    nation_id=1,
                    left_foot=10,
                    right_foot=20,
                    natural_positions=("MC",),
                    accomplished_positions=(),
                    club_uid=cid,
                    club_name=f"Club {cid}",
                    club_short_name=f"Club {cid}",
                    club_reputation=club_reps[cid],
                    team_id=cid,
                    team_slot=0,
                    team_club_uid=None,
                    team_club_name=None,
                    on_loan=False,
                    loan_parent_club_name=None,
                    transfer_value=1_000_000 * (idx + 1) if uid != 20 else None,
                    transfer_value_state="ok" if uid != 20 else "unknown",
                    contract=SimpleNamespace(wage=10_000, end=date(2030, 6, 30), squad_status=None, clauses=()),
                )
                raw = {field: 0.0 for field in build_moneyball.SUM_COUNT_FIELDS}
                raw.update(
                    {
                        "minutes": 900.0 if idx > 0 else 450.0,
                        "starts": 10.0 if idx > 0 else 5.0,
                        "substitute_appearances": 0.0,
                        "_rating_sum": 70.0,
                        "_rating_apps": 10.0,
                        "passes_attempted": p_cmp * 1.2,
                        "passes_completed": p_cmp,
                        "progressive_passes": 40.0 + idx * 5.0,
                        "tackles_attempted": 25.0,
                        "tackles_completed": 20.0,
                        "interceptions": 15.0,
                        "blocks": 5.0,
                        "non_penalty_expected_goals": 2.0 + idx * 0.5,
                        "expected_assists": 2.0 + idx * 0.5,
                    }
                )
                stats_agg[uid] = raw
                uid += 1

        snapshot = {
            "game_date": date(2030, 4, 1),
            "clubs_by_uid": clubs_by_uid,
            "club_reps": club_reps,
            "nations_by_id": {1: "England"},
            "resolved_leagues": resolved_leagues,
            "players_by_uid": players_by_uid,
            "stats_agg": stats_agg,
            "managed_uid": "101",
            "has_injuries_data": False,
        }
        pool_records, squad_records, _, _ = build_moneyball._build_player_records(snapshot)
        build_moneyball._score_groups(pool_records, squad_records)

        by_uid = {r["uid"]: r for r in pool_records["CM"]}
        # Club 101 has highest pass volume -> higher est possession -> higher PAdj tackles than Club 104
        self.assertGreater(by_uid["2"]["club_est_poss_pct"], by_uid["17"]["club_est_poss_pct"])
        self.assertGreater(by_uid["2"]["padj_tackles_p90"], by_uid["17"]["padj_tackles_p90"])
        # Injuries table unavailable -> None, NOT 0
        self.assertIsNone(by_uid["2"]["injuries_total"])
        # Age-peer score and value efficiency populated for known values, None for missing value
        self.assertIsNotNone(by_uid["2"]["age_peer_score"])
        self.assertIsNotNone(by_uid["2"]["value_efficiency"])
        self.assertIsNone(by_uid["20"]["value_efficiency"])
        # Bayesian shrinkage pulls 450m outlier closer to baseline mean than raw rate
        self.assertNotEqual(by_uid["1"]["adj_npxg_xa_p90"], by_uid["1"]["npxg_xa_p90"])
        # Managed club squad mirrored group-level derived metrics
        self.assertIsNotNone(squad_records[0]["adj_npxg_xa_p90"])
        self.assertIsNotNone(squad_records[0]["age_peer_score"])
        self.assertIsNotNone(squad_records[0]["strength_adj_score"])
        self.assertIsNotNone(by_uid["2"]["score_progressive_engine"])

    def test_phase2_home_away_strength_wage_efficiency_and_injury_causes(self) -> None:
        # 1. Home vs Away match split joined with fixtures (neutral venue excluded)
        fixtures = [
            SimpleNamespace(date=date(2030, 1, 1), competition_id=8, home_team_id=10, away_team_id=20, home_club_uid=10, away_club_uid=20, is_neutral_venue=False),
            SimpleNamespace(date=date(2030, 1, 8), competition_id=8, home_team_id=10, away_team_id=21, home_club_uid=10, away_club_uid=21, is_neutral_venue=False),
            SimpleNamespace(date=date(2030, 1, 15), competition_id=8, home_team_id=10, away_team_id=22, home_club_uid=10, away_club_uid=22, is_neutral_venue=False),
            SimpleNamespace(date=date(2030, 1, 22), competition_id=8, home_team_id=20, away_team_id=10, home_club_uid=20, away_club_uid=10, is_neutral_venue=False),
            SimpleNamespace(date=date(2030, 1, 29), competition_id=8, home_team_id=21, away_team_id=10, home_club_uid=21, away_club_uid=10, is_neutral_venue=False),
            SimpleNamespace(date=date(2030, 2, 5), competition_id=8, home_team_id=22, away_team_id=10, home_club_uid=22, away_club_uid=10, is_neutral_venue=False),
            SimpleNamespace(date=date(2030, 2, 12), competition_id=8, home_team_id=10, away_team_id=23, home_club_uid=10, away_club_uid=23, is_neutral_venue=True),
        ]
        match_rows = [
            # Player 1: 3 home (7.0 avg), 3 away (7.6 avg), 1 neutral (9.9 ignored for H/A)
            SimpleNamespace(player_uid=1, date=date(2030, 1, 1), competition_id=8, opponent_team_id=20, opponent_club_uid=20, rating=7.0, minutes=90),
            SimpleNamespace(player_uid=1, date=date(2030, 1, 8), competition_id=8, opponent_team_id=21, opponent_club_uid=21, rating=7.0, minutes=90),
            SimpleNamespace(player_uid=1, date=date(2030, 1, 15), competition_id=8, opponent_team_id=22, opponent_club_uid=22, rating=7.0, minutes=90),
            SimpleNamespace(player_uid=1, date=date(2030, 1, 22), competition_id=8, opponent_team_id=20, opponent_club_uid=20, rating=7.6, minutes=90),
            SimpleNamespace(player_uid=1, date=date(2030, 1, 29), competition_id=8, opponent_team_id=21, opponent_club_uid=21, rating=7.6, minutes=90),
            SimpleNamespace(player_uid=1, date=date(2030, 2, 5), competition_id=8, opponent_team_id=22, opponent_club_uid=22, rating=7.6, minutes=90),
            SimpleNamespace(player_uid=1, date=date(2030, 2, 12), competition_id=8, opponent_team_id=23, opponent_club_uid=23, rating=9.9, minutes=90),
            # Player 2: only 2 home matches -> None for home/away
            SimpleNamespace(player_uid=2, date=date(2030, 1, 1), competition_id=8, opponent_team_id=20, opponent_club_uid=20, rating=7.5, minutes=90),
            SimpleNamespace(player_uid=2, date=date(2030, 1, 8), competition_id=8, opponent_team_id=21, opponent_club_uid=21, rating=7.5, minutes=90),
        ]
        mc = build_moneyball._aggregate_match_consistency(match_rows, {}, {10: 6500, 20: 7000}, {}, fixtures)
        self.assertEqual(mc[1]["home_rating"], 7.0)
        self.assertEqual(mc[1]["away_rating"], 7.6)
        self.assertEqual(mc[1]["home_away_diff"], 0.6)
        self.assertNotIn(2, mc)

        # 2. Multi-factor value/wage efficiency, strength_adj_score, injury causes (None vs 0 vs non-zero)
        clubs_by_uid = {
            10: SimpleNamespace(uid=10, unique_id=10, name="Strong Club", short_name="Strong", nation_id=1, reputation=8000),
            11: SimpleNamespace(uid=11, unique_id=11, name="Weak Club", short_name="Weak", nation_id=1, reputation=4500),
        }
        players = {}
        stats_agg = {}
        for idx in range(12):
            uid = idx + 1
            cid = 10 if idx < 6 else 11
            wage_val = None if uid == 12 else (0 if uid == 11 else 5_000 * (idx + 1))
            val_amt = None if uid == 12 else 500_000 * (idx + 1)
            players[uid] = SimpleNamespace(
                uid=uid,
                unique_id=uid,
                name=f"Striker {uid}",
                age=20 + (idx % 6),
                height_cm=182,
                nation_id=1,
                left_foot=10,
                right_foot=20,
                natural_positions=("STC",),
                accomplished_positions=(),
                club_uid=cid,
                club_name=clubs_by_uid[cid].name,
                club_short_name=clubs_by_uid[cid].short_name,
                club_reputation=clubs_by_uid[cid].reputation,
                team_id=cid,
                team_slot=0,
                team_club_uid=None,
                team_club_name=None,
                on_loan=False,
                loan_parent_club_name=None,
                transfer_value=val_amt,
                transfer_value_state="ok" if val_amt is not None else "unknown",
                contract=SimpleNamespace(wage=wage_val, end=date(2030, 6, 30), squad_status=None, clauses=()),
            )
            raw = {field: 0.0 for field in build_moneyball.SUM_COUNT_FIELDS}
            raw.update(
                {
                    "minutes": 1000.0,
                    "starts": 11.0,
                    "substitute_appearances": 0.0,
                    "_rating_sum": 77.0,
                    "_rating_apps": 11.0,
                    "goals": 5.0 + (idx % 4),
                    "non_penalty_expected_goals": 4.0 + (idx % 3),
                    "expected_goals": 4.0 + (idx % 3),
                    "expected_assists": 2.0,
                    "shots": 25.0,
                    "shots_on_target": 12.0,
                }
            )
            stats_agg[uid] = raw

        snapshot = {
            "game_date": date(2030, 4, 1),
            "clubs_by_uid": clubs_by_uid,
            "club_reps": {10: 8000, 11: 4500},
            "nations_by_id": {1: "England"},
            "resolved_leagues": {10: ("Premier League", "11"), 11: ("League Two", "14")},
            "club_table_ctx": {
                10: {"pos": 1, "size": 20, "played": 30, "ppg": 2.5, "gd_p90": 1.5, "gf": 60, "ga": 15, "comp_id": 11, "rel_places": 3, "prom_places": 0, "playoff_places": 0},
                11: {"pos": 19, "size": 20, "played": 30, "ppg": 0.8, "gd_p90": -0.9, "gf": 25, "ga": 52, "comp_id": 14, "rel_places": 2, "prom_places": 3, "playoff_places": 4},
            },
            "players_by_uid": players,
            "stats_agg": stats_agg,
            "managed_uid": "10",
            "has_injuries_data": True,
            "injuries_by_uid": {
                1: {"total": 3, "major": 1, "last_12m": 1, "in_match": 2, "in_training": 1, "last_injury": "2030-01-01 · Major", "risk": "Moderate"}
            },
        }
        pool_records, squad_records, _, _ = build_moneyball._build_player_records(snapshot)
        build_moneyball._score_groups(pool_records, squad_records)
        by_uid = {r["uid"]: r for r in pool_records["ST"]}

        # Injury cause counts: non-zero vs real 0 when injuries loaded
        self.assertEqual(by_uid["1"]["injuries_match"], 2)
        self.assertEqual(by_uid["1"]["injuries_training"], 1)
        self.assertEqual(by_uid["2"]["injuries_match"], 0)
        self.assertEqual(by_uid["2"]["injuries_training"], 0)
        # Strength-adjusted score & wage efficiency
        self.assertIsNotNone(by_uid["1"]["strength_adj_score"])
        self.assertIsNotNone(by_uid["1"]["wage_efficiency"])
        self.assertIsNone(by_uid["11"]["wage_efficiency"])  # real 0 wage -> not in log-wage regression
        self.assertIsNone(by_uid["12"]["wage_efficiency"])  # missing wage -> None
        self.assertIsNone(by_uid["12"]["value_efficiency"])
        # New built-in ST Clinical Striker role score computed while score_overall stays intact
        self.assertIsNotNone(by_uid["1"]["score_clinical_striker"])
        self.assertIsNotNone(squad_records[0]["wage_efficiency"])


class ServerUnitTests(unittest.TestCase):
    def test_parse_config_records_xml_and_fallback(self) -> None:
        xml = b'<record><list id="maps"><record from="100" to="graphics/pictures/person/100/portrait"/></list></record>'
        self.assertEqual(server._parse_config_records(xml), [("100", "graphics/pictures/person/100/portrait")])

        broken = b'<record><record from="200" to="a&amp;b"/></unclosed'
        self.assertEqual(server._parse_config_records(broken), [("200", "a&b")])

    def test_validate_save_path_rejects_outside_and_non_fm(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            games_dir = Path(td) / "games"
            games_dir.mkdir()
            valid_fm = games_dir / "career.fm"
            valid_fm.write_bytes(b"fm")
            bad_txt = games_dir / "notes.txt"
            bad_txt.write_text("hi", encoding="utf-8")

            outside_dir = Path(td) / "outside"
            outside_dir.mkdir()
            outside_fm = outside_dir / "evil.fm"
            outside_fm.write_bytes(b"fm")

            with (
                mock.patch.object(build_moneyball, "DEFAULT_GAMES_DIR", games_dir),
                mock.patch.object(build_moneyball, "list_fm_saves", return_value=[]),
            ):
                self.assertEqual(server._validate_save_path(str(valid_fm)), valid_fm.resolve())
                with self.assertRaises(ValueError):
                    server._validate_save_path(str(bad_txt))
                with self.assertRaises(ValueError):
                    server._validate_save_path(str(outside_fm))
                with self.assertRaises(ValueError):
                    server._validate_save_path(str(games_dir / "missing.fm"))

    def test_trigger_build_async_lifecycle(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            games_dir = Path(td) / "games"
            games_dir.mkdir()
            save_file = games_dir / "test.fm"
            save_file.write_bytes(b"fm")

            fake_meta = {
                "season": "2027-28",
                "in_game_date": "2028-05-01",
                "save_file": "test.fm",
                "club_name": "Test FC",
            }
            with (
                mock.patch.object(build_moneyball, "DEFAULT_GAMES_DIR", games_dir),
                mock.patch.object(build_moneyball, "list_fm_saves", return_value=[]),
                mock.patch.object(build_moneyball, "build_from_save", return_value=fake_meta),
                mock.patch.dict(server._STATE, {"building": False, "last_error": None, "last_built": None}),
            ):
                code, payload = server._trigger_build(str(save_file))
                self.assertEqual(code, HTTPStatus.ACCEPTED)
                self.assertTrue(payload["started"])

                deadline = time.monotonic() + 2.0
                while server._STATE["building"] and time.monotonic() < deadline:
                    time.sleep(0.01)

                self.assertFalse(server._STATE["building"])
                self.assertIsNone(server._STATE["last_error"])
                self.assertIsNone(server._STATE["stage"])
                self.assertIsNone(server._STATE["target_save"])
                self.assertEqual(server._STATE["last_built"]["club_name"], "Test FC")

    def test_server_http_refresh_validation_image_etag_and_json_404(self) -> None:
        import http.client
        import threading

        with tempfile.TemporaryDirectory() as td:
            gfx_dir = Path(td) / "gfx"
            gfx_dir.mkdir()
            (gfx_dir / "c1.png").write_bytes(b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR")
            (gfx_dir / "config.xml").write_text(
                '<record><list id="maps"><record from="c1" to="graphics/pictures/club/777/logo"/></list></record>',
                encoding="utf-8",
            )
            gfx_index = server.GraphicsIndex(gfx_dir, refresh_interval=0.0)
            gfx_index._run_refresh(is_initial=True)

            srv = server.ScoutHTTPServer(("127.0.0.1", 0), server.ScoutHandler, graphics_index=gfx_index)
            port = srv.server_address[1]
            thread = threading.Thread(target=srv.serve_forever, daemon=True)
            thread.start()
            try:
                def req(method: str, path: str, body: bytes | None = None, headers: dict[str, str] | None = None):
                    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
                    try:
                        conn.request(method, path, body=body, headers=headers or {})
                        resp = conn.getresponse()
                        hdrs = {k.lower(): v for k, v in resp.getheaders()}
                        return resp.status, hdrs, resp.read()
                    finally:
                        conn.close()

                # /api/status exposes graphics.generation, stage, target_save
                st, _, body = req("GET", "/api/status")
                self.assertEqual(st, 200)
                status_json = json.loads(body.decode("utf-8"))
                self.assertIn("stage", status_json)
                self.assertIn("target_save", status_json)
                self.assertIsInstance(status_json["graphics"]["generation"], int)
                self.assertGreaterEqual(status_json["graphics"]["generation"], 1)

                # Malformed JSON and non-dict JSON on POST /api/refresh -> 400 (must not trigger build)
                with (
                    mock.patch.object(build_moneyball, "build_from_save") as mock_build,
                    mock.patch.dict(server._STATE, {"building": False, "stage": None, "target_save": None, "last_error": None}),
                ):
                    for bad_body in (b"{badjson", b'["array"]', b"\xff\xfe"):
                        st, _, body = req("POST", "/api/refresh", body=bad_body, headers={"Content-Type": "application/json"})
                        self.assertEqual(st, 400)
                        self.assertEqual(json.loads(body.decode("utf-8"))["error"], "Invalid JSON body")
                        self.assertIsNone(server._STATE["last_error"])

                    st, _, body = req("POST", "/api/refresh", body=b"4\r\n{}\r\n0\r\n\r\n", headers={"Transfer-Encoding": "chunked"})
                    self.assertEqual(st, 400)
                    self.assertIn("Chunked", json.loads(body.decode("utf-8"))["error"])

                    # Bad save_path -> 400 without polluting global _STATE["last_error"]
                    st, _, body = req("POST", "/api/refresh", body=b'{"save_path":"/nonexistent/fake.fm"}', headers={"Content-Type": "application/json"})
                    self.assertEqual(st, 400)
                    self.assertFalse(json.loads(body.decode("utf-8"))["started"])
                    self.assertIsNone(server._STATE["last_error"])
                    mock_build.assert_not_called()

                # /api/img/* uses Cache-Control: no-cache + ETag + 304 Not Modified (both SVG fallback & file)
                for img_path in ("/api/img/person/999999?name=Test", "/api/img/club/777?name=Test"):
                    st, hdrs, data = req("GET", img_path)
                    self.assertEqual(st, 200)
                    self.assertEqual(hdrs.get("cache-control"), "no-cache")
                    etag = hdrs.get("etag")
                    self.assertTrue(etag)
                    self.assertGreater(len(data), 0)

                    st304, hdrs304, data304 = req("GET", img_path, headers={"If-None-Match": etag})
                    self.assertEqual(st304, 304)
                    self.assertEqual(hdrs304.get("cache-control"), "no-cache")
                    self.assertEqual(data304, b"")

                # Missing .json returns JSON 404 instead of HTML
                st, hdrs, body = req("GET", "/seasons/nonexistent/data/ST.json")
                self.assertEqual(st, 404)
                self.assertIn("application/json", hdrs.get("content-type", ""))
                self.assertEqual(json.loads(body.decode("utf-8"))["error"], "Not found")
            finally:
                srv.shutdown()
                srv.server_close()

    def test_status_runtime_staleness_fields(self) -> None:
        with mock.patch.object(build_moneyball, "list_fm_saves", return_value=[]):
            fresh = server._read_status()
            self.assertEqual(fresh["server_pid"], server._SERVER_PID)
            self.assertEqual(fresh["fmsave_version"], server._SERVER_FMSAVE_VERSION)
            self.assertFalse(fresh["runtime_stale"])

            with mock.patch.object(server, "_runtime_fingerprint", return_value=(1, 2, 3)):
                stale = server._read_status()
                self.assertTrue(stale["runtime_stale"])

    def test_subprocess_build_propagates_success_and_error_without_wrapping(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            save_path = Path(td) / "dummy.fm"
            save_path.write_bytes(b"fm")

            def fake_ok(cmd, capture_output=True, text=True, check=False):
                meta_out = Path(cmd[cmd.index("--meta-out") + 1])
                meta_out.write_text(
                    json.dumps(
                        {
                            "ok": True,
                            "meta": {
                                "season": "2030-31",
                                "in_game_date": "2031-03-29",
                                "save_file": "dummy.fm",
                                "club_name": "Hull City AFC",
                            },
                        }
                    ),
                    encoding="utf-8",
                )
                return mock.Mock(returncode=0, stderr="", stdout="")

            with (
                mock.patch.object(server, "_DEFAULT_BUILD_FROM_SAVE", build_moneyball.build_from_save),
                mock.patch.object(server.subprocess, "run", side_effect=fake_ok),
                mock.patch.dict(server._STATE, {"building": True, "last_error": None, "last_built": None}),
            ):
                server._run_build_job(save_path)
                self.assertFalse(server._STATE["building"])
                self.assertIsNone(server._STATE["last_error"])
                self.assertEqual(server._STATE["last_built"]["in_game_date"], "2031-03-29")

            def fake_err(cmd, capture_output=True, text=True, check=False):
                meta_out = Path(cmd[cmd.index("--meta-out") + 1])
                meta_out.write_text(
                    json.dumps({"ok": False, "error": "ReaderCheckError: missing table"}),
                    encoding="utf-8",
                )
                return mock.Mock(returncode=1, stderr="ReaderCheckError: missing table\n", stdout="")

            with (
                mock.patch.object(server, "_DEFAULT_BUILD_FROM_SAVE", build_moneyball.build_from_save),
                mock.patch.object(server.subprocess, "run", side_effect=fake_err),
                mock.patch.dict(server._STATE, {"building": True, "last_error": None, "last_built": None}),
            ):
                server._run_build_job(save_path)
                self.assertFalse(server._STATE["building"])
                self.assertEqual(server._STATE["last_error"], "ReaderCheckError: missing table")

    def test_build_moneyball_cli_meta_out_on_missing_save_and_success(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            meta_err = Path(td) / "err.json"
            missing = Path(td) / "missing.fm"
            with (
                mock.patch.object(sys, "argv", ["build_moneyball.py", "--save", str(missing), "--meta-out", str(meta_err)]),
                self.assertRaises(FileNotFoundError),
            ):
                build_moneyball.main()
            err_payload = json.loads(meta_err.read_text(encoding="utf-8"))
            self.assertFalse(err_payload["ok"])
            self.assertTrue(err_payload["error"].startswith("FileNotFoundError:"))

            meta_ok = Path(td) / "ok.json"
            fake_meta = {
                "season": "2030-31",
                "in_game_date": "2031-03-29",
                "save_file": "ok.fm",
                "club_name": "Hull City AFC",
                "positions": {},
            }
            with (
                mock.patch.object(sys, "argv", ["build_moneyball.py", "--save", str(missing), "--meta-out", str(meta_ok)]),
                mock.patch.object(build_moneyball, "build_from_save", return_value=fake_meta),
            ):
                build_moneyball.main()
            ok_payload = json.loads(meta_ok.read_text(encoding="utf-8"))
            self.assertTrue(ok_payload["ok"])
            self.assertEqual(ok_payload["meta"]["save_file"], "ok.fm")

    def test_parse_nation_tad_supports_four_and_five_string_layouts(self) -> None:
        def pack_str(s: str, tagged: bool = True) -> bytes:
            b = s.encode("utf-8")
            return struct.pack("<I", len(b)) + b + (b"\xff" if tagged else b"")

        four_str = (
            build_moneyball._TAD_MAGIC
            + b"\xae\x0e"
            + struct.pack("<I", 1)
            + struct.pack("<I", 5)
            + pack_str("Algeria", True)
            + pack_str("Algeria", True)
            + pack_str("ALG", False)
            + pack_str("Algerian", True)
        )
        self.assertEqual(build_moneyball._parse_nation_tad(four_str), {5: ["Algeria", "Algeria"]})

        five_str = four_str + pack_str("Les Fennecs", True)
        self.assertEqual(build_moneyball._parse_nation_tad(five_str), {5: ["Algeria", "Algeria"]})

    def test_league_translation_fit_and_metric_qa(self) -> None:
        # 1. Empirical slope calibration from cross-league transfer pairs
        resolved_leagues = {
            10: ("League One", "10"),
            20: ("Premier League", "20"),
        }
        league_avg_rep = {
            "League One": 5500.0,
            "Premier League": 8000.0,
        }
        career_history = {
            101: [
                {
                    "year": 2029,
                    "club": "Town",
                    "club_uid": 10,
                    "minutes": 1800,
                    "avg_rating": 7.40,
                    "npxg_xa_p90": 0.60,
                }
            ]
        }
        current_by_uid = {
            101: {
                "uid": "101",
                "league": "Premier League",
                "league_avg_rep": 8000.0,
                "minutes": 1800,
                "avg_rating": 6.90,
                "npxg_xa_p90": 0.36,
            }
        }
        model = build_moneyball._fit_league_translation_model(
            managed_league="Premier League",
            managed_league_avg_rep=8000.0,
            managed_rep=7800,
            career_history=career_history,
            current_by_uid=current_by_uid,
            current_start_year=2030,
            resolved_leagues=resolved_leagues,
            league_avg_rep=league_avg_rep,
        )
        self.assertEqual(model["target_league"], "Premier League")
        self.assertEqual(model["target_rep"], 8000.0)
        self.assertEqual(model["sample_transfers"], 1)
        self.assertLess(model["rating_slope"], 0.0)
        self.assertLess(model["output_log_slope"], 0.0)
        self.assertLess(model["score_slope"], 0.0)

        # 2. Metric QA: unavailable rep/metric vs real zero vs step-up vs same-league vs step-down
        r_missing_rep = {
            "league": "Other",
            "league_avg_rep": None,
            "club_rep": 0,
            "score_overall": 75.0,
            "npxg_xa_p90": 0.45,
            "avg_rating": 7.20,
        }
        build_moneyball._project_record_to_league(r_missing_rep, model)
        self.assertIsNone(r_missing_rep["proj_league_score"])
        self.assertIsNone(r_missing_rep["proj_league_delta"])
        self.assertIsNone(r_missing_rep["proj_npxg_xa_p90"])
        self.assertIsNone(r_missing_rep["proj_avg_rating"])

        r_missing_gx = {
            "league": "League One",
            "league_avg_rep": 5500.0,
            "club_rep": 5500,
            "score_overall": 75.0,
            "npxg_xa_p90": None,
            "avg_rating": None,
        }
        build_moneyball._project_record_to_league(r_missing_gx, model)
        self.assertIsNotNone(r_missing_gx["proj_league_score"])
        self.assertIsNone(r_missing_gx["proj_npxg_xa_p90"])
        self.assertIsNone(r_missing_gx["proj_avg_rating"])

        r_real_zero = {
            "league": "League One",
            "league_avg_rep": 5500.0,
            "club_rep": 5500,
            "score_overall": 75.0,
            "npxg_xa_p90": 0.0,
            "avg_rating": 7.20,
        }
        build_moneyball._project_record_to_league(r_real_zero, model)
        self.assertEqual(r_real_zero["proj_npxg_xa_p90"], 0.0)
        self.assertLess(r_real_zero["proj_league_score"], 75.0)
        self.assertLess(r_real_zero["proj_league_delta"], 0.0)
        self.assertLess(r_real_zero["proj_avg_rating"], 7.20)

        r_step_up = {
            "league": "League One",
            "league_avg_rep": 5500.0,
            "club_rep": 5500,
            "score_overall": 80.0,
            "npxg_xa_p90": 0.60,
            "avg_rating": 7.30,
        }
        build_moneyball._project_record_to_league(r_step_up, model)
        self.assertLess(r_step_up["proj_league_score"], 80.0)
        self.assertLess(r_step_up["proj_npxg_xa_p90"], 0.60)
        self.assertGreater(r_step_up["proj_npxg_xa_p90"], 0.0)
        self.assertLess(r_step_up["proj_avg_rating"], 7.30)

        r_same_league = {
            "league": "Premier League",
            "league_avg_rep": 8000.0,
            "club_rep": 8000,
            "score_overall": 80.0,
            "npxg_xa_p90": 0.60,
            "avg_rating": 7.30,
        }
        build_moneyball._project_record_to_league(r_same_league, model)
        self.assertEqual(r_same_league["proj_league_score"], 80.0)
        self.assertEqual(r_same_league["proj_league_delta"], 0.0)
        self.assertEqual(r_same_league["proj_npxg_xa_p90"], 0.60)
        self.assertEqual(r_same_league["proj_avg_rating"], 7.30)

        r_step_down = {
            "league": "Super League",
            "league_avg_rep": 9000.0,
            "club_rep": 9000,
            "score_overall": 70.0,
            "npxg_xa_p90": 0.40,
            "avg_rating": 7.00,
        }
        build_moneyball._project_record_to_league(r_step_down, model)
        self.assertGreater(r_step_down["proj_league_score"], 70.0)
        self.assertGreater(r_step_down["proj_league_delta"], 0.0)
        self.assertGreater(r_step_down["proj_npxg_xa_p90"], 0.40)
        self.assertGreater(r_step_down["proj_avg_rating"], 7.00)


if __name__ == "__main__":
    unittest.main()
