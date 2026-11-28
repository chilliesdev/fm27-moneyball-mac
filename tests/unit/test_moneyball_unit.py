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

        with (
            mock.patch.object(build_moneyball.fmsave, "open", return_value=_Ctx()),
            mock.patch.object(build_moneyball, "_club_reputation_map", return_value={10: 5000}),
            mock.patch("fmsave.readers.season_stats.find_season_stats_layout", return_value=FM27_SEASON_STATS),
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


if __name__ == "__main__":
    unittest.main()
