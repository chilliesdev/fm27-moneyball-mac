"""Build progressive season Moneyball CSVs and JSON datasets directly from FM27 .fm saves."""

from __future__ import annotations

import argparse
import bisect
import csv
import fcntl
from contextlib import contextmanager
import json
import math
import os
import re
import shutil
import statistics
import struct
import tempfile
import warnings
from collections import Counter, defaultdict
from datetime import date, datetime, timedelta
from pathlib import Path
from typing import Any, Iterable, Mapping

try:
    from compression import zstd as _zstd
except ImportError:  # Python < 3.14 fallback
    try:
        from backports import zstd as _zstd  # type: ignore[no-redef]
    except ImportError:
        _zstd = None  # type: ignore[assignment]

import fmsave

ROOT_DIR = Path(__file__).resolve().parent.parent
SCOUTING_DIR = Path(__file__).resolve().parent
SEASONS_DIR = SCOUTING_DIR / "seasons"
APP_DATA_DIR = SCOUTING_DIR / "app" / "data"
DEFAULT_GAMES_DIR = Path.home() / "Library/Application Support/Sports Interactive/Football Manager 27/games"
DEFAULT_FM27_INSTALL_DIR = (
    Path.home() / "Library/Application Support/Steam/steamapps/common/Football Manager 27"
)
USER_LNC_DIR = Path.home() / "Library/Application Support/Sports Interactive/Football Manager 27/lnc"

_FMF_MAGIC = b"\x02\x01fmf."
_TAD_MAGIC = b"\x03\x01tad."
_LNC_LINE_RE = re.compile(
    r'^"(COMP_LONG_NAME_CHANGE|COMP_SHORT_NAME_CHANGE|NATION_LONG_NAME_CHANGE|NATION_SHORT_NAME_CHANGE)"'
    r'\s+(\d+)\s+"([^"]*)"(?:\s+(?:"([^"]*)"|([^\s"#/]+)))?'
)
_SUPPORTED_LNC_LANGS = frozenset({"", "english", "8"})

MIN_MINUTES_DATASET = 450
MIN_MINUTES_BASELINE = 900

POSITION_GROUPS: dict[str, tuple[str, ...]] = {
    "GK": ("GK",),
    "CB": ("DC",),
    "FB_WB": ("DL", "DR", "WBL", "WBR"),
    "DM": ("DM",),
    "CM": ("MC",),
    "AM": ("AMC",),
    "W": ("AML", "AMR", "ML", "MR"),
    "ST": ("STC",),
}

SUM_COUNT_FIELDS: tuple[str, ...] = (
    "starts",
    "substitute_appearances",
    "minutes",
    "rated_appearances",
    "player_of_the_match",
    "goals",
    "assists",
    "expected_goals",
    "non_penalty_expected_goals",
    "expected_assists",
    "shots",
    "shots_on_target",
    "shots_outside_box",
    "free_kick_shots",
    "penalties_taken",
    "penalties_scored",
    "passes_attempted",
    "passes_completed",
    "progressive_passes",
    "key_passes",
    "open_play_key_passes",
    "clear_cut_chances_created",
    "crosses_attempted",
    "crosses_completed",
    "open_play_crosses_attempted",
    "open_play_crosses_completed",
    "dribbles",
    "offsides",
    "distance_km",
    "high_intensity_sprints",
    "aerial_challenges_attempted",
    "headers_won",
    "key_headers",
    "tackles_attempted",
    "tackles_completed",
    "key_tackles",
    "interceptions",
    "possession_won",
    "possession_lost",
    "pressures_attempted",
    "pressures_completed",
    "blocks",
    "shots_blocked",
    "clearances",
    "fouls_made",
    "fouls_against",
    "yellow_cards",
    "red_cards",
    "mistakes_leading_to_goal",
    "clean_sheets",
    "goals_allowed",
    "saves_held",
    "saves_parried",
    "saves_tipped",
    "shots_on_target_faced",
    "expected_goals_prevented",
)

PER90_SOURCE_MAP: dict[str, str] = {
    "potm_p90": "player_of_the_match",
    "goals_p90": "goals",
    "assists_p90": "assists",
    "xg_p90": "expected_goals",
    "npxg_p90": "non_penalty_expected_goals",
    "xa_p90": "expected_assists",
    "shots_p90": "shots",
    "sot_p90": "shots_on_target",
    "shots_outside_box_p90": "shots_outside_box",
    "free_kick_shots_p90": "free_kick_shots",
    "penalties_taken_p90": "penalties_taken",
    "penalties_scored_p90": "penalties_scored",
    "passes_att_p90": "passes_attempted",
    "passes_cmp_p90": "passes_completed",
    "prog_passes_p90": "progressive_passes",
    "key_passes_p90": "key_passes",
    "op_key_passes_p90": "open_play_key_passes",
    "ccc_p90": "clear_cut_chances_created",
    "crosses_att_p90": "crosses_attempted",
    "crosses_cmp_p90": "crosses_completed",
    "op_crosses_att_p90": "open_play_crosses_attempted",
    "op_crosses_cmp_p90": "open_play_crosses_completed",
    "dribbles_p90": "dribbles",
    "offsides_p90": "offsides",
    "distance_p90": "distance_km",
    "sprints_p90": "high_intensity_sprints",
    "aerial_att_p90": "aerial_challenges_attempted",
    "headers_won_p90": "headers_won",
    "key_headers_p90": "key_headers",
    "tackles_att_p90": "tackles_attempted",
    "tackles_cmp_p90": "tackles_completed",
    "key_tackles_p90": "key_tackles",
    "interceptions_p90": "interceptions",
    "poss_won_p90": "possession_won",
    "poss_lost_p90": "possession_lost",
    "pressures_att_p90": "pressures_attempted",
    "pressures_cmp_p90": "pressures_completed",
    "blocks_p90": "blocks",
    "shots_blocked_p90": "shots_blocked",
    "clearances_p90": "clearances",
    "fouls_made_p90": "fouls_made",
    "fouls_against_p90": "fouls_against",
    "yellow_cards_p90": "yellow_cards",
    "red_cards_p90": "red_cards",
    "mistakes_p90": "mistakes_leading_to_goal",
    "saves_held_p90": "saves_held",
    "saves_parried_p90": "saves_parried",
    "saves_tipped_p90": "saves_tipped",
    "sot_faced_p90": "shots_on_target_faced",
    "goals_allowed_p90": "goals_allowed",
    "xg_prevented_p90": "expected_goals_prevented",
}

ALL_METRICS_CATALOG: tuple[tuple[str, str, bool, str], ...] = (
    # Summary
    ("avg_rating", "Avg Rating", True, "Summary"),
    ("minutes", "Minutes", True, "Summary"),
    ("starts", "Starts", True, "Summary"),
    ("apps", "Appearances", True, "Summary"),
    ("start_pct", "Start %", True, "Summary"),
    ("mins_per_app", "Mins / App", True, "Summary"),
    ("avail_mins_pct", "Available Mins %", True, "Summary"),
    ("career_seasons", "Career Seasons", True, "Summary"),
    ("yoy_rating_delta", "YoY Rating Δ", True, "Summary"),
    ("goals", "Goals", True, "Summary"),
    ("assists", "Assists", True, "Summary"),
    ("potm_p90", "Player of the Match / 90", True, "Summary"),
    # Attacking
    ("goals_p90", "Goals / 90", True, "Attacking"),
    ("npxg_p90", "np-xG / 90", True, "Attacking"),
    ("npxg_xa_p90", "np-xG + xA / 90", True, "Attacking"),
    ("adj_npxg_xa_p90", "Adj np-xG+xA / 90", True, "Attacking"),
    ("yoy_npxg_xa_delta", "YoY np-xG+xA Δ", True, "Attacking"),
    ("npg_minus_npxg_p90", "Finishing vs xG / 90", True, "Attacking"),
    ("xg_p90", "xG / 90", True, "Attacking"),
    ("shots_p90", "Shots / 90", True, "Attacking"),
    ("sot_p90", "Shots on Target / 90", True, "Attacking"),
    ("sot_pct", "Shot Accuracy %", True, "Attacking"),
    ("conversion_pct", "Conversion %", True, "Attacking"),
    ("xg_per_shot", "xG / Shot", True, "Attacking"),
    ("npxg_per_shot", "np-xG / Shot", True, "Attacking"),
    ("box_shot_pct", "Box Shot %", True, "Attacking"),
    ("team_goal_share_pct", "Team Goal Share %", True, "Attacking"),
    ("team_xg_share_pct", "Team np-xG Share %", True, "Attacking"),
    ("shots_outside_box_p90", "Shots Outside Box / 90", True, "Attacking"),
    ("free_kick_shots_p90", "Free Kick Shots / 90", True, "Attacking"),
    ("penalties_taken_p90", "Penalties Taken / 90", True, "Attacking"),
    ("penalties_scored_p90", "Penalties Scored / 90", True, "Attacking"),
    ("penalty_pct", "Penalty %", True, "Attacking"),
    ("dribbles_p90", "Dribbles / 90", True, "Attacking"),
    ("offsides_p90", "Offsides / 90", False, "Attacking"),
    ("fouls_against_p90", "Fouls Won / 90", True, "Attacking"),
    # Passing & Creation
    ("assists_p90", "Assists / 90", True, "Passing & Creation"),
    ("xa_p90", "xA / 90", True, "Passing & Creation"),
    ("a_minus_xa_p90", "Assists vs xA / 90", True, "Passing & Creation"),
    ("xa_per_key_pass", "xA / Key Pass", True, "Passing & Creation"),
    ("key_passes_p90", "Key Passes / 90", True, "Passing & Creation"),
    ("op_key_passes_p90", "OP Key Passes / 90", True, "Passing & Creation"),
    ("op_key_pass_pct", "OP Key Pass %", True, "Passing & Creation"),
    ("ccc_p90", "Chances Created / 90", True, "Passing & Creation"),
    ("team_xa_share_pct", "Team xA Share %", True, "Passing & Creation"),
    ("passes_att_p90", "Passes Att / 90", True, "Passing & Creation"),
    ("passes_cmp_p90", "Passes Cmp / 90", True, "Passing & Creation"),
    ("pass_pct", "Pass %", True, "Passing & Creation"),
    ("prog_passes_p90", "Prog Passes / 90", True, "Passing & Creation"),
    ("prog_pass_pct", "Prog Pass Share %", True, "Passing & Creation"),
    ("crosses_att_p90", "Crosses Att / 90", True, "Passing & Creation"),
    ("crosses_cmp_p90", "Crosses Cmp / 90", True, "Passing & Creation"),
    ("cross_pct", "Cross %", True, "Passing & Creation"),
    ("op_crosses_att_p90", "OP Crosses Att / 90", True, "Passing & Creation"),
    ("op_crosses_cmp_p90", "OP Crosses / 90", True, "Passing & Creation"),
    ("op_cross_pct", "OP Cross %", True, "Passing & Creation"),
    ("op_cross_share_pct", "OP Cross Share %", True, "Passing & Creation"),
    # Defending & Aerial
    ("tackles_att_p90", "Tackles Att / 90", True, "Defending & Aerial"),
    ("tackles_cmp_p90", "Tackles / 90", True, "Defending & Aerial"),
    ("tackle_pct", "Tackle %", True, "Defending & Aerial"),
    ("clean_tackle_pct", "Clean Tackle %", True, "Defending & Aerial"),
    ("key_tackles_p90", "Key Tackles / 90", True, "Defending & Aerial"),
    ("interceptions_p90", "Interceptions / 90", True, "Defending & Aerial"),
    ("def_actions_p90", "Def Actions / 90", True, "Defending & Aerial"),
    ("adj_def_actions_p90", "Adj Def Actions / 90", True, "Defending & Aerial"),
    ("padj_tackles_p90", "PAdj Tackles / 90", True, "Defending & Aerial"),
    ("padj_interceptions_p90", "PAdj Interceptions / 90", True, "Defending & Aerial"),
    ("padj_def_actions_p90", "PAdj Def Actions / 90", True, "Defending & Aerial"),
    ("poss_won_p90", "Poss Won / 90", True, "Defending & Aerial"),
    ("poss_lost_p90", "Poss Lost / 90", False, "Defending & Aerial"),
    ("net_poss_p90", "Net Poss / 90", True, "Defending & Aerial"),
    ("poss_win_pct", "Poss Retention %", True, "Defending & Aerial"),
    ("pressures_att_p90", "Pressures Att / 90", True, "Defending & Aerial"),
    ("pressures_cmp_p90", "Pressures / 90", True, "Defending & Aerial"),
    ("pressure_pct", "Pressure %", True, "Defending & Aerial"),
    ("blocks_p90", "Blocks / 90", True, "Defending & Aerial"),
    ("shots_blocked_p90", "Shots Blocked / 90", True, "Defending & Aerial"),
    ("clearances_p90", "Clearances / 90", True, "Defending & Aerial"),
    ("aerial_att_p90", "Aerials Att / 90", True, "Defending & Aerial"),
    ("headers_won_p90", "Headers Won / 90", True, "Defending & Aerial"),
    ("headers_lost_p90", "Headers Lost / 90", False, "Defending & Aerial"),
    ("headers_won_pct", "Headers Won %", True, "Defending & Aerial"),
    ("key_headers_p90", "Key Headers / 90", True, "Defending & Aerial"),
    ("fouls_made_p90", "Fouls Made / 90", False, "Defending & Aerial"),
    ("net_fouls_p90", "Net Fouls / 90", True, "Defending & Aerial"),
    ("yellow_cards_p90", "Yellow Cards / 90", False, "Defending & Aerial"),
    ("red_cards_p90", "Red Cards / 90", False, "Defending & Aerial"),
    ("mistakes_p90", "Mistakes / 90", False, "Defending & Aerial"),
    # Physical
    ("distance_p90", "Distance km / 90", True, "Physical"),
    ("sprints_p90", "Sprints / 90", True, "Physical"),
    # Goalkeeping
    ("xg_prevented_p90", "xG Prevented / 90", True, "Goalkeeping"),
    ("xg_prev_per_sot", "xG Prev / SoT", True, "Goalkeeping"),
    ("save_pct", "Save %", True, "Goalkeeping"),
    ("gk_catch_pct", "GK Catch %", True, "Goalkeeping"),
    ("saves_p90", "Saves / 90", True, "Goalkeeping"),
    ("saves_held_p90", "Saves Held / 90", True, "Goalkeeping"),
    ("saves_parried_p90", "Saves Parried / 90", True, "Goalkeeping"),
    ("saves_tipped_p90", "Saves Tipped / 90", True, "Goalkeeping"),
    ("sot_faced_p90", "Shots Faced / 90", False, "Goalkeeping"),
    ("goals_allowed_p90", "Goals Allowed / 90", False, "Goalkeeping"),
    ("clean_sheet_pct", "Clean Sheet %", True, "Goalkeeping"),
    # Context & Value
    ("proj_league_score", "Proj League Score", True, "Context & Value"),
    ("proj_league_delta", "Proj League Δ", True, "Context & Value"),
    ("proj_npxg_xa_p90", "Proj np-xG+xA / 90", True, "Context & Value"),
    ("proj_avg_rating", "Proj Avg Rating", True, "Context & Value"),
    ("strength_adj_score", "Strength-Adj Score", True, "Context & Value"),
    ("score_within_lg", "Within-League Score", True, "Context & Value"),
    ("value_efficiency", "Value Efficiency", True, "Context & Value"),
    ("wage_efficiency", "Wage Efficiency", True, "Context & Value"),
    ("age_peer_score", "Age-Peer Score", True, "Context & Value"),
    ("clause_discount_pct", "Clause Discount %", True, "Context & Value"),
    ("club_est_poss_pct", "Club Est Poss %", True, "Context & Value"),
    ("club_ppg", "Club PPG", True, "Context & Value"),
    ("league_avg_rep", "League Avg Rep", True, "Context & Value"),
    ("club_tenure_yrs", "Club Tenure (Yrs)", True, "Context & Value"),
    # Availability & Consistency
    ("injuries_total", "Career Injuries", False, "Availability & Consistency"),
    ("injuries_major", "Major/Mod Injuries", False, "Availability & Consistency"),
    ("injuries_12m", "Injuries (12m)", False, "Availability & Consistency"),
    ("injuries_match", "Match Injuries", False, "Availability & Consistency"),
    ("injuries_training", "Training Injuries", False, "Availability & Consistency"),
    ("rating_std", "Rating Volatility", False, "Availability & Consistency"),
    ("big_game_rating", "Big-Game Rating", True, "Availability & Consistency"),
    ("home_rating", "Home Rating", True, "Availability & Consistency"),
    ("away_rating", "Away Rating", True, "Availability & Consistency"),
    ("home_away_diff", "Away vs Home Δ", True, "Availability & Consistency"),
    # Step-Up Splits
    ("cont_minutes", "Continental Mins", True, "Step-Up Splits"),
    ("cont_avg_rating", "Continental Rating", True, "Step-Up Splits"),
    ("cont_npxg_xa_p90", "Cont np-xG+xA / 90", True, "Step-Up Splits"),
    ("intl_minutes", "Intl Mins", True, "Step-Up Splits"),
    ("intl_avg_rating", "Intl Rating", True, "Step-Up Splits"),
)

TRAIT_LABELS: dict[str, str] = {
    "RUNS_WITH_BALL_DOWN_LEFT": "Runs With Ball Down Left",
    "RUNS_WITH_BALL_DOWN_RIGHT": "Runs With Ball Down Right",
    "RUNS_WITH_BALL_THROUGH_CENTRE": "Runs With Ball Through Centre",
    "RUNS_WITH_BALL_OFTEN": "Runs With Ball Often",
    "MOVES_INTO_CHANNELS": "Moves Into Channels",
    "GETS_FORWARD_WHENEVER_POSSIBLE": "Gets Forward Whenever Possible",
    "TRIES_KILLER_BALLS_OFTEN": "Tries Killer Balls Often",
    "SHOOTS_FROM_DISTANCE": "Shoots From Distance",
    "LIKES_TO_TRY_TO_BEAT_OFFSIDE_TRAP": "Beats Offside Trap",
    "COMES_DEEP_TO_GET_BALL": "Comes Deep To Get Ball",
    "DICTATES_TEMPO": "Dictates Tempo",
    "KNOCKS_BALL_PAST_OPPONENT": "Knocks Ball Past Opponent",
    "AVOIDS_USING_WEAKER_FOOT": "Avoids Weaker Foot",
    "DIVES_INTO_TACKLES": "Dives Into Tackles",
    "TRIES_LONG_RANGE_PASSES": "Tries Long Range Passes",
    "CROSSES_EARLY": "Crosses Early",
}

STANDARD_RELEASE_CLAUSE_LABELS: dict[str, str] = {
    "MINIMUM_FEE_RELEASE": "Min Fee",
    "MINIMUM_FEE_RELEASE_FOREIGN": "Foreign",
    "MINIMUM_FEE_RELEASE_DOMESTIC": "Domestic",
    "MINIMUM_FEE_RELEASE_DOMESTIC_HIGHER_DIVISION": "Higher Div",
}

SHRINKAGE_PRIOR_MINUTES = 450.0
MIN_CLUB_SQUAD_PLAYERS = 5
MIN_CLUB_SQUAD_MINUTES = 2700.0
MIN_LEAGUE_CLUBS_FOR_POSS = 4
MIN_MATCHES_CONSISTENCY = 5
MIN_MATCHES_BIG_GAME = 3
MIN_AGE_PEERS = 10
MIN_VALUE_REGRESSION_PEERS = 10
MIN_TRANSLATION_MINUTES = 600
MIN_TRANSLATION_REP_GAP = 150.0
MAX_TRANSLATION_STEP_K = 4.0
DEFAULT_RATING_SLOPE = -0.14
DEFAULT_OUTPUT_LOG_SLOPE = -0.14
DEFAULT_SCORE_SLOPE = -4.5
TRANSLATION_PRIOR_SXX = 100.0
POSITION_FAMILIES: dict[str, str] = {
    "GK": "GK",
    "CB": "DEF",
    "FB_WB": "DEF",
    "DM": "MID",
    "CM": "MID",
    "AM": "ATT",
    "W": "ATT",
    "ST": "ATT",
}
DEFAULT_SCORE_MODEL: dict[str, Any] = {
    "b0": 0.04,
    "b_s": 0.48,
    "dk_by_fam": {"ATT": -0.24, "MID": -0.03, "DEF": 0.03, "GK": -0.24},
    "b_c1": -0.18,
    "b_c2": 0.37,
    "mins_prior": 450.0,
}
DEFAULT_RATING_PRIOR_W: tuple[float, ...] = (0.0, 0.35, -0.025, 0.0, 0.044)
DEFAULT_RATING_PRIOR_DIAG: tuple[float, ...] = (50.0, 20.0, 50.0, 50.0, 50.0)
DEFAULT_HIST_MU_RAT = 6.801
DEFAULT_GX_EPS = 0.03
DEFAULT_GX_PRIOR_W: tuple[float, ...] = (0.0, 0.51, -0.089, -0.040, 0.066)
DEFAULT_GX_PRIOR_DIAG: tuple[float, ...] = (50.0, 20.0, 50.0, 50.0, 50.0)
DEFAULT_HIST_MU_GX = 0.218

_QUICK_ME_PRIMARY_KEYS: tuple[str, ...] = (
    "prog_passes_p90",
    "op_key_passes_p90",
    "dribbles_p90",
    "sprints_p90",
    "distance_p90",
    "pressures_att_p90",
    "pressures_cmp_p90",
    "headers_won_p90",
    "interceptions_p90",
    "clearances_p90",
    "blocks_p90",
    "poss_won_p90",
)
_QUICK_ME_SECONDARY_KEYS: tuple[str, ...] = (
    "aerial_att_p90",
    "key_headers_p90",
    "key_tackles_p90",
    "shots_blocked_p90",
    "poss_lost_p90",
)
_QUICK_ME_DEPENDENT_INPUTS: dict[str, tuple[str, ...]] = {
    "headers_lost_p90": ("aerial_att_p90", "headers_won_p90"),
    "headers_won_pct": ("aerial_att_p90", "headers_won_p90"),
    "op_key_pass_pct": ("op_key_passes_p90",),
    "prog_pass_pct": ("prog_passes_p90",),
    "net_poss_p90": ("poss_won_p90", "poss_lost_p90"),
    "poss_win_pct": ("poss_won_p90", "poss_lost_p90"),
    "def_actions_p90": ("interceptions_p90", "blocks_p90"),
    "adj_def_actions_p90": ("interceptions_p90", "blocks_p90"),
    "padj_interceptions_p90": ("interceptions_p90",),
    "padj_def_actions_p90": ("interceptions_p90", "blocks_p90"),
    "pressure_pct": ("pressures_cmp_p90", "pressures_att_p90"),
}


def _clamp(val: float, lo: float, hi: float) -> float:
    return max(lo, min(hi, val))


def _robust_rep(reps: Iterable[int | float]) -> tuple[float | None, str]:
    """Compute 10% trimmed mean (n>=10) or median (1<=n<10) of positive club reputations."""
    pos = sorted(float(r) for r in reps if r is not None and float(r) > 0)
    n = len(pos)
    if n == 0:
        return None, "none"
    if n >= 10:
        k = max(1, int(round(0.10 * n)))
        if 2 * k < n:
            return round(statistics.mean(pos[k : n - k]), 1), "trimmed_mean"
    return round(statistics.median(pos), 1), "median"

POSITION_METRICS: dict[str, list[tuple[str, str, bool]]] = {
    "GK": [
        ("xg_prevented_p90", "xG Prevented / 90", True),
        ("save_pct", "Save %", True),
        ("goals_allowed_p90", "Goals Allowed / 90", False),
        ("pass_pct", "Pass %", True),
        ("passes_cmp_p90", "Passes Cmp / 90", True),
        ("clean_sheet_pct", "Clean Sheet %", True),
        ("avg_rating", "Avg Rating", True),
        ("poss_lost_p90", "Poss Lost / 90", False),
    ],
    "CB": [
        ("headers_won_pct", "Headers Won %", True),
        ("headers_won_p90", "Headers Won / 90", True),
        ("tackles_cmp_p90", "Tackles / 90", True),
        ("tackle_pct", "Tackle %", True),
        ("interceptions_p90", "Interceptions / 90", True),
        ("clearances_p90", "Clearances / 90", True),
        ("blocks_p90", "Blocks / 90", True),
        ("poss_won_p90", "Poss Won / 90", True),
        ("prog_passes_p90", "Prog Passes / 90", True),
        ("pass_pct", "Pass %", True),
    ],
    "FB_WB": [
        ("tackles_cmp_p90", "Tackles / 90", True),
        ("tackle_pct", "Tackle %", True),
        ("interceptions_p90", "Interceptions / 90", True),
        ("poss_won_p90", "Poss Won / 90", True),
        ("pressures_cmp_p90", "Pressures / 90", True),
        ("prog_passes_p90", "Prog Passes / 90", True),
        ("op_crosses_cmp_p90", "OP Crosses / 90", True),
        ("xa_p90", "xA / 90", True),
        ("op_key_passes_p90", "OP Key Passes / 90", True),
        ("dribbles_p90", "Dribbles / 90", True),
    ],
    "DM": [
        ("tackles_cmp_p90", "Tackles / 90", True),
        ("tackle_pct", "Tackle %", True),
        ("interceptions_p90", "Interceptions / 90", True),
        ("poss_won_p90", "Poss Won / 90", True),
        ("pressures_cmp_p90", "Pressures / 90", True),
        ("headers_won_pct", "Headers Won %", True),
        ("prog_passes_p90", "Prog Passes / 90", True),
        ("passes_cmp_p90", "Passes Cmp / 90", True),
        ("pass_pct", "Pass %", True),
        ("op_key_passes_p90", "OP Key Passes / 90", True),
    ],
    "CM": [
        ("prog_passes_p90", "Prog Passes / 90", True),
        ("passes_cmp_p90", "Passes Cmp / 90", True),
        ("pass_pct", "Pass %", True),
        ("op_key_passes_p90", "OP Key Passes / 90", True),
        ("xa_p90", "xA / 90", True),
        ("npxg_p90", "np-xG / 90", True),
        ("tackles_cmp_p90", "Tackles / 90", True),
        ("interceptions_p90", "Interceptions / 90", True),
        ("pressures_cmp_p90", "Pressures / 90", True),
        ("sprints_p90", "Sprints / 90", True),
    ],
    "AM": [
        ("npxg_p90", "np-xG / 90", True),
        ("goals_p90", "Goals / 90", True),
        ("xa_p90", "xA / 90", True),
        ("op_key_passes_p90", "OP Key Passes / 90", True),
        ("ccc_p90", "Chances Created / 90", True),
        ("prog_passes_p90", "Prog Passes / 90", True),
        ("sot_p90", "Shots on Target / 90", True),
        ("dribbles_p90", "Dribbles / 90", True),
        ("pressures_cmp_p90", "Pressures / 90", True),
        ("pass_pct", "Pass %", True),
    ],
    "W": [
        ("npxg_p90", "np-xG / 90", True),
        ("goals_p90", "Goals / 90", True),
        ("xa_p90", "xA / 90", True),
        ("op_key_passes_p90", "OP Key Passes / 90", True),
        ("ccc_p90", "Chances Created / 90", True),
        ("op_crosses_cmp_p90", "OP Crosses / 90", True),
        ("sot_p90", "Shots on Target / 90", True),
        ("dribbles_p90", "Dribbles / 90", True),
        ("sprints_p90", "Sprints / 90", True),
        ("pressures_cmp_p90", "Pressures / 90", True),
    ],
    "ST": [
        ("npxg_p90", "np-xG / 90", True),
        ("goals_p90", "Goals / 90", True),
        ("sot_p90", "Shots on Target / 90", True),
        ("conversion_pct", "Conversion %", True),
        ("xg_per_shot", "xG / Shot", True),
        ("xa_p90", "xA / 90", True),
        ("op_key_passes_p90", "OP Key Passes / 90", True),
        ("dribbles_p90", "Dribbles / 90", True),
        ("headers_won_p90", "Headers Won / 90", True),
        ("pressures_cmp_p90", "Pressures / 90", True),
    ],
}

ROLE_PROFILES: dict[str, dict[str, list[str]]] = {
    "GK": {
        "Shot Stopper": ["xg_prevented_p90", "save_pct", "goals_allowed_p90", "clean_sheet_pct"],
        "Sweeper Keeper": ["pass_pct", "passes_cmp_p90", "xg_prevented_p90", "poss_lost_p90"],
        "Safe Hands": ["xg_prev_per_sot", "gk_catch_pct", "save_pct", "xg_prevented_p90"],
    },
    "CB": {
        "Stopper": ["headers_won_pct", "headers_won_p90", "tackles_cmp_p90", "clearances_p90", "blocks_p90"],
        "Ball-Playing": ["prog_passes_p90", "pass_pct", "interceptions_p90", "poss_won_p90"],
        "PAdj Stopper": ["padj_def_actions_p90", "headers_won_pct", "clean_tackle_pct", "prog_pass_pct", "poss_win_pct"],
    },
    "FB_WB": {
        "Attacking WB": ["op_crosses_cmp_p90", "xa_p90", "op_key_passes_p90", "prog_passes_p90", "dribbles_p90"],
        "Defensive FB": ["tackles_cmp_p90", "tackle_pct", "interceptions_p90", "poss_won_p90", "pressures_cmp_p90"],
        "PAdj Two-Way WB": ["padj_def_actions_p90", "npxg_xa_p90", "prog_pass_pct", "op_cross_share_pct", "avail_mins_pct"],
    },
    "DM": {
        "Destroyer": ["tackles_cmp_p90", "tackle_pct", "interceptions_p90", "poss_won_p90", "pressures_cmp_p90"],
        "Deep Playmaker": ["prog_passes_p90", "passes_cmp_p90", "pass_pct", "op_key_passes_p90"],
        "PAdj Destroyer": ["padj_tackles_p90", "padj_interceptions_p90", "clean_tackle_pct", "poss_win_pct", "prog_pass_pct"],
    },
    "CM": {
        "Controller": ["prog_passes_p90", "passes_cmp_p90", "pass_pct", "op_key_passes_p90", "xa_p90"],
        "Box-to-Box": ["npxg_p90", "xa_p90", "tackles_cmp_p90", "pressures_cmp_p90", "sprints_p90"],
        "Progressive Engine": ["npxg_xa_p90", "prog_pass_pct", "padj_def_actions_p90", "poss_win_pct", "avail_mins_pct"],
    },
    "AM": {
        "Creator": ["xa_p90", "op_key_passes_p90", "ccc_p90", "prog_passes_p90", "pass_pct"],
        "Shadow Striker": ["npxg_p90", "goals_p90", "sot_p90", "dribbles_p90", "pressures_cmp_p90"],
        "High-Value Creator": ["npxg_xa_p90", "xa_per_key_pass", "op_key_pass_pct", "prog_pass_pct", "a_minus_xa_p90"],
    },
    "W": {
        "Inside Forward": ["npxg_p90", "goals_p90", "sot_p90", "dribbles_p90", "sprints_p90"],
        "Wide Creator": ["xa_p90", "op_key_passes_p90", "ccc_p90", "op_crosses_cmp_p90", "dribbles_p90"],
        "Dual-Threat Winger": ["npxg_xa_p90", "adj_npxg_xa_p90", "box_shot_pct", "xa_per_key_pass", "dribbles_p90"],
    },
    "ST": {
        "Finisher": ["npxg_p90", "goals_p90", "sot_p90", "conversion_pct", "xg_per_shot"],
        "Complete Forward": ["npxg_p90", "xa_p90", "op_key_passes_p90", "headers_won_p90", "pressures_cmp_p90"],
        "Clinical Striker": ["npxg_xa_p90", "npg_minus_npxg_p90", "npxg_per_shot", "box_shot_pct", "team_xg_share_pct"],
    },
}

ALL_METRICS_DIRECTION: dict[str, bool] = {
    key: higher for key, _, higher, _ in ALL_METRICS_CATALOG
}


def list_fm_saves(games_dir: Path = DEFAULT_GAMES_DIR) -> list[dict[str, Any]]:
    """Return non-backup .fm saves sorted newest-first."""
    if not games_dir.exists():
        return []
    saves: list[dict[str, Any]] = []
    for path in games_dir.glob("*.fm"):
        name_lower = path.name.lower()
        if "last save overwrite backup" in name_lower or name_lower.startswith(".") or path.is_symlink():
            continue
        try:
            if not path.is_file():
                continue
            stat = path.stat()
        except OSError:
            # FM replaces the file while saving.
            continue
        saves.append(
            {
                "name": path.name,
                "path": str(path),
                "mtime": stat.st_mtime,
                "modified": datetime.fromtimestamp(stat.st_mtime).strftime("%Y-%m-%d %H:%M"),
                "size_mb": round(stat.st_size / (1024 * 1024), 1),
            }
        )
    saves.sort(key=lambda item: float(item["mtime"]), reverse=True)
    return saves


def pick_latest_save(games_dir: Path = DEFAULT_GAMES_DIR) -> Path:
    saves = list_fm_saves(games_dir)
    if not saves:
        raise FileNotFoundError(f"No .fm save files found in {games_dir}")
    return Path(saves[0]["path"])


def season_key_for_date(game_date: Any) -> str:
    if game_date is None:
        return "unknown"
    year = int(game_date.year)
    month = int(game_date.month)
    start_year = year if month >= 7 else year - 1
    end_short = str((start_year + 1) % 100).zfill(2)
    return f"{start_year}-{end_short}"


def season_end_year_for(game_date: Any, season_key: str) -> int:
    if game_date is not None:
        year = int(game_date.year)
        month = int(game_date.month)
        start_year = year if month >= 7 else year - 1
        return start_year + 1
    if m := re.match(r"^(\d{4})-(\d{2})$", season_key):
        return int(m.group(1)) + 1
    if m := re.match(r"^(\d{4})-(\d{4})$", season_key):
        return int(m.group(2))
    if m := re.match(r"^(\d{4})$", season_key):
        return int(m.group(1))
    return datetime.now().year


def _find_lang_db_in_ver(ver_dir: Path) -> Path | None:
    if not ver_dir.is_dir() or not ver_dir.name.isdigit():
        return None
    fm_dir = ver_dir / f"{ver_dir.name}_fm"
    for fname in ("lang_db.dat", "lang_update_db.dat"):
        cand = fm_dir / fname
        if cand.is_file():
            return cand
    return None


def _resolve_fm27_lang_db() -> tuple[Path | None, Path | None]:
    env_db = os.environ.get("FM27_DB_DIR", "").strip()
    env_install = os.environ.get("FM27_INSTALL_DIR", "").strip()
    if env_db:
        base = Path(env_db).expanduser()
    elif env_install:
        base = Path(env_install).expanduser()
    else:
        base = DEFAULT_FM27_INSTALL_DIR

    if not base.exists():
        return None, None
    if base.is_file() and base.name in ("lang_db.dat", "lang_update_db.dat"):
        ver_dir = base.parent.parent if base.parent.name.endswith("_fm") else None
        return ver_dir, base

    if (direct := _find_lang_db_in_ver(base)) is not None:
        return base, direct

    candidates = (
        base / "fm.app/Contents/PlugIns/game_plugin.bundle/Contents/Resources/shared/data/database/db",
        base / "Contents/PlugIns/game_plugin.bundle/Contents/Resources/shared/data/database/db",
        base / "shared/data/database/db",
        base / "database/db",
        base,
    )
    for db_root in candidates:
        if not db_root.is_dir():
            continue
        ver_dirs = sorted(
            (d for d in db_root.iterdir() if d.is_dir() and d.name.isdigit()),
            key=lambda d: int(d.name),
            reverse=True,
        )
        for ver_dir in ver_dirs:
            lang_db = _find_lang_db_in_ver(ver_dir)
            if lang_db is not None:
                return ver_dir, lang_db
    return None, None


def _read_tad_string(buf: bytes, pos: int, has_tag: bool) -> tuple[str, int]:
    length = struct.unpack_from("<I", buf, pos)[0]
    pos += 4
    text = buf[pos : pos + length].decode("utf-8", errors="replace")
    pos += length
    if has_tag:
        pos += 1
    return text, pos


def _parse_nation_tad(raw: bytes) -> dict[int, list[str]]:
    """Parse 8_9.dat nation names, supporting both 4-string and FM27 5-string layouts."""
    if len(raw) < 12 or raw[:6] != _TAD_MAGIC:
        return {}
    count = struct.unpack_from("<I", raw, 8)[0]
    for has_nickname in (True, False):
        nations: dict[int, list[str]] = {}
        cur = 12
        ok = True
        try:
            for _ in range(count):
                if cur + 4 > len(raw):
                    ok = False
                    break
                db_id = struct.unpack_from("<I", raw, cur)[0]
                cur += 4
                long_name, cur = _read_tad_string(raw, cur, has_tag=True)
                short_name, cur = _read_tad_string(raw, cur, has_tag=True)
                _code3, cur = _read_tad_string(raw, cur, has_tag=False)
                _adj, cur = _read_tad_string(raw, cur, has_tag=True)
                if has_nickname:
                    _nick, cur = _read_tad_string(raw, cur, has_tag=True)
                nations[db_id] = [long_name, short_name]
        except (IndexError, struct.error):
            ok = False
        if ok and cur == len(raw):
            return nations
    return {}


def _parse_comp_tad(raw: bytes) -> dict[int, list[str]]:
    """Parse 8_25.dat competition names."""
    if len(raw) < 12 or raw[:6] != _TAD_MAGIC:
        return {}
    count = struct.unpack_from("<I", raw, 8)[0]
    comps: dict[int, list[str]] = {}
    cur = 12
    try:
        for _ in range(count):
            if cur + 4 > len(raw):
                break
            db_id = struct.unpack_from("<I", raw, cur)[0]
            cur += 4
            long_name, cur = _read_tad_string(raw, cur, has_tag=True)
            short_name, cur = _read_tad_string(raw, cur, has_tag=True)
            _code3, cur = _read_tad_string(raw, cur, has_tag=True)
            comps[db_id] = [long_name, short_name]
    except (IndexError, struct.error):
        return {}
    return comps


def _read_lang_db_entries(lang_db_path: Path) -> tuple[dict[int, list[str]], dict[int, list[str]]]:
    if _zstd is None:
        return {}, {}

    with lang_db_path.open("rb") as fh:
        head = fh.read(64)
        base = head.find(_FMF_MAGIC)
        if base < 0 or base + 17 > len(head):
            return {}, {}

        trailer_rel = struct.unpack_from("<Q", head, base + 9)[0]
        trailer_off = base + 9 + trailer_rel

        fh.seek(trailer_off)
        trailer_hdr = fh.read(9)
        if len(trailer_hdr) < 9 or trailer_hdr[:6] != _FMF_MAGIC:
            return {}, {}

        trailer_payload = _zstd.decompress(fh.read())
        if len(trailer_payload) < 8:
            return {}, {}

        save_name_len = struct.unpack_from("<I", trailer_payload, 0)[0]
        pos = 4 + save_name_len + 4

        targets: dict[str, tuple[int, int, int]] = {}
        while pos + 4 <= len(trailer_payload):
            name_len = struct.unpack_from("<I", trailer_payload, pos)[0]
            if name_len == 0 or name_len > 256:
                break
            pos += 4
            if pos + name_len + 4 > len(trailer_payload):
                break
            name = trailer_payload[pos : pos + name_len].decode("ascii", errors="replace")
            pos += name_len
            ext_len = struct.unpack_from("<I", trailer_payload, pos)[0]
            pos += 4
            if ext_len > 64 or pos + ext_len + 40 > len(trailer_payload):
                break
            ext = trailer_payload[pos : pos + ext_len].decode("ascii", errors="replace")
            pos += ext_len
            rel_off, csize, dsize, _t1, _t2 = struct.unpack_from("<5Q", trailer_payload, pos)
            pos += 40
            if ext:
                full_name = f"{name}{ext}" if ext.startswith(".") else f"{name}.{ext}"
            else:
                full_name = name
            if full_name in ("8_9.dat", "8_25.dat"):
                targets[full_name] = (rel_off, csize, dsize)
                if len(targets) == 2:
                    break

        nations: dict[int, list[str]] = {}
        comps: dict[int, list[str]] = {}

        if "8_9.dat" in targets:
            rel_off, csize, _dsize = targets["8_9.dat"]
            fh.seek(base + 26 + rel_off)
            nations = _parse_nation_tad(_zstd.decompress(fh.read(csize)))

        if "8_25.dat" in targets:
            rel_off, csize, _dsize = targets["8_25.dat"]
            fh.seek(base + 26 + rel_off)
            comps = _parse_comp_tad(_zstd.decompress(fh.read(csize)))

    return comps, nations


def _decode_lnc_bytes(raw: bytes) -> str:
    if raw.startswith((b"\xff\xfe", b"\xfe\xff")):
        return raw.decode("utf-16", errors="replace")
    if raw.startswith(b"\xef\xbb\xbf"):
        return raw.decode("utf-8-sig", errors="replace")
    try:
        return raw.decode("utf-8")
    except UnicodeDecodeError:
        return raw.decode("latin-1", errors="replace")


def _apply_lnc_dir(
    lnc_dir: Path,
    comps: dict[int, list[str]],
    nations: dict[int, list[str]],
) -> None:
    if not lnc_dir.is_dir():
        return
    lnc_files = sorted(
        (p for p in lnc_dir.glob("*.lnc") if p.is_file() and not p.name.startswith("._")),
        key=lambda p: p.name.lower(),
    )
    for path in lnc_files:
        try:
            text = _decode_lnc_bytes(path.read_bytes())
        except OSError:
            continue
        for line in text.splitlines():
            stripped = line.strip()
            if not stripped.startswith('"'):
                continue
            match = _LNC_LINE_RE.match(stripped)
            if not match:
                continue
            directive, id_str, val, lang_q, lang_u = match.groups()
            lang = (lang_q if lang_q is not None else (lang_u or "")).strip().lower()
            if lang not in _SUPPORTED_LNC_LANGS:
                continue
            cleaned_val = val.strip()
            if not cleaned_val:
                continue
            db_id = int(id_str)
            target = comps if directive.startswith("COMP_") else nations
            slot = 0 if directive.endswith("_LONG_NAME_CHANGE") else 1
            pair = target.setdefault(db_id, ["", ""])
            pair[slot] = cleaned_val


def load_fm27_names() -> tuple[dict[int, str], dict[int, str]]:
    """Load competition and nation names from FM27's lang_db.dat + .lnc overrides."""
    try:
        ver_dir, lang_db_path = _resolve_fm27_lang_db()
        if lang_db_path is None:
            return {}, {}
        comps, nations = _read_lang_db_entries(lang_db_path)
        if ver_dir is not None:
            _apply_lnc_dir(ver_dir / "lnc" / "all", comps, nations)
        _apply_lnc_dir(USER_LNC_DIR / "all", comps, nations)
        _apply_lnc_dir(USER_LNC_DIR, comps, nations)
    except Exception:
        return {}, {}

    comp_names = {
        db_id: (pair[0].strip() or pair[1].strip())
        for db_id, pair in comps.items()
        if isinstance(db_id, int) and not isinstance(db_id, bool) and (pair[0].strip() or pair[1].strip())
    }
    nation_names = {
        db_id: (pair[0].strip() or pair[1].strip())
        for db_id, pair in nations.items()
        if isinstance(db_id, int) and not isinstance(db_id, bool) and (pair[0].strip() or pair[1].strip())
    }
    return comp_names, nation_names


def _is_women_club(club: Any) -> bool:
    gender = getattr(club, "gender", None) if club is not None else None
    if gender is None:
        return False
    return getattr(gender, "raw", 0) == 1


_CUP_COMP_RE = re.compile(
    r"\b(?:cup|cupen|cups|trophy|coppa|ta[cç]a|coupe|pokal|pokalen|copa|beker|puchar|"
    r"kupa|kupas[iı]|cupa|poh[áa]r|kypello|kubok|supercoppa|supercopa|supercup|"
    r"supercupen|superpokal|shield|schaal|troph[ée]e|vase)\b",
    re.IGNORECASE,
)
_RESERVE_LEAGUE_SUFFIX_PATTERNS: tuple[tuple[re.Pattern[str], str], ...] = (
    (re.compile(r"\b(?:u-?17|under[- ]?17|sub[- ]?17)\b", re.IGNORECASE), "U17"),
    (re.compile(r"\b(?:u-?18|under[- ]?18|sub[- ]?18)\b", re.IGNORECASE), "U18"),
    (re.compile(r"\b(?:u-?19|under[- ]?19|sub[- ]?19|a-junioren|juvenil)\b", re.IGNORECASE), "U19"),
    (re.compile(r"\b(?:u-?20|under[- ]?20|sub[- ]?20|primavera)\b", re.IGNORECASE), "U20"),
    (re.compile(r"\b(?:u-?21|under[- ]?21|premier league 2)\b", re.IGNORECASE), "U21"),
    (re.compile(r"\b(?:u-?23|under[- ]?23|liga revela[cç][aã]o)\b", re.IGNORECASE), "U23"),
    (re.compile(r"\breserves?\b", re.IGNORECASE), "Reserves"),
)


def _reserve_team_suffix(team_slot: int, league_name: str, nation: str) -> str:
    for pattern, suffix in _RESERVE_LEAGUE_SUFFIX_PATTERNS:
        if league_name and pattern.search(league_name):
            return suffix
    if team_slot == 1:
        return "2" if nation == "France" else "II"
    return "Youth"


def _build_comp_rules_map(comp_rules: Iterable[Any]) -> dict[int, dict[str, int | None]]:
    """Index competition rule metadata by competition_id."""
    rules_by_comp: dict[int, dict[str, int | None]] = {}
    for rule in comp_rules:
        comp_id = getattr(rule, "competition_id", None)
        if comp_id is None:
            continue
        rel = getattr(rule, "relegation_places", None)
        prom = getattr(rule, "promotion_places", None)
        playoff = getattr(rule, "playoff_places", None)
        fpc = getattr(rule, "fixtures_per_club", None)
        prev = rules_by_comp.get(comp_id)
        if prev is None:
            rules_by_comp[comp_id] = {
                "rel_places": int(rel) if rel is not None else None,
                "prom_places": int(prom) if prom is not None else None,
                "playoff_places": int(playoff) if playoff is not None else None,
                "fixtures_per_club": int(fpc) if fpc is not None else None,
            }
        else:
            if ((rel or 0) > (prev["rel_places"] or 0)) or ((prom or 0) > (prev["prom_places"] or 0)):
                prev["rel_places"] = int(rel) if rel is not None else None
                prev["prom_places"] = int(prom) if prom is not None else None
                prev["playoff_places"] = int(playoff) if playoff is not None else None
            if fpc is not None:
                fpc_i = int(fpc)
                if prev["fixtures_per_club"] is None or fpc_i > prev["fixtures_per_club"]:
                    prev["fixtures_per_club"] = fpc_i
    return rules_by_comp


def _is_short_state_table(table: Any, rules_by_cid: Mapping[int, Any] | None) -> bool:
    """Return True for short regional/state sub-tournaments (1..12 played and <=14 fixtures)."""
    if not rules_by_cid:
        return False
    max_played = max((int(getattr(row, "played", None) or 0) for row in table.rows), default=0)
    if not (0 < max_played <= 12):
        return False
    rule = rules_by_cid.get(table.competition_id)
    if isinstance(rule, Mapping):
        fpc = rule.get("fixtures_per_club")
    else:
        fpc = getattr(rule, "fixtures_per_club", None) if rule is not None else None
    return fpc is None or int(fpc) <= 14


def _resolve_leagues_from_tables(
    tables: Iterable[Any],
    clubs_by_uid: Mapping[int, Any],
    comps_by_id: Mapping[int, Any],
    rules_by_cid: Mapping[int, Any] | None = None,
) -> tuple[dict[int, tuple[str, str]], dict[int, tuple[str, str]]]:
    best_club_score: dict[int, tuple[int, int, int, int]] = {}
    resolved_clubs: dict[int, tuple[str, str]] = {}
    best_team_score: dict[int, tuple[int, int, int, int]] = {}
    resolved_teams: dict[int, tuple[str, str]] = {}
    for table in tables:
        if table.competition_id is None or not table.competition_name or not table.rows:
            continue
        if _CUP_COMP_RE.search(table.competition_name):
            continue
        if _is_short_state_table(table, rules_by_cid):
            continue
        nat_counts: Counter[int] = Counter()
        slot0_count = 0
        for row in table.rows:
            if row.team_slot == 0:
                slot0_count += 1
            club = clubs_by_uid.get(row.club_uid) if row.club_uid is not None else None
            if club is not None and not _is_women_club(club) and club.nation_id is not None:
                nat_counts[club.nation_id] += 1
        if not nat_counts:
            continue
        dom_nat, dom_cnt = nat_counts.most_common(1)[0]
        if dom_cnt <= len(table.rows) / 2.0:
            continue
        has_rounds = 1 if any(row.rounds_per_venue is not None for row in table.rows) else 0
        comp = comps_by_id.get(table.competition_id)
        league_id = str(comp.database_id) if (comp and comp.database_id is not None) else ""
        club_count = int(table.club_count or len(table.rows))
        is_cup = 0
        is_senior_table = slot0_count > len(table.rows) / 2.0
        for row in table.rows:
            if row.club_uid is None:
                continue
            club = clubs_by_uid.get(row.club_uid)
            if club is None or _is_women_club(club) or club.nation_id != dom_nat:
                continue
            played = int(row.played or 0)
            score = (1 - is_cup, club_count, has_rounds, played)
            if is_senior_table and row.team_slot == 0:
                if row.club_uid not in best_club_score or score > best_club_score[row.club_uid]:
                    best_club_score[row.club_uid] = score
                    resolved_clubs[row.club_uid] = (table.competition_name, league_id)
            row_team_id = getattr(row, "team_id", None)
            if row_team_id is not None:
                if row_team_id not in best_team_score or score > best_team_score[row_team_id]:
                    best_team_score[row_team_id] = score
                    resolved_teams[row_team_id] = (table.competition_name, league_id)
    return resolved_clubs, resolved_teams


def _resolve_club_leagues(
    tables: Iterable[Any],
    clubs_by_uid: Mapping[int, Any],
    comps_by_id: Mapping[int, Any],
) -> dict[int, tuple[str, str]]:
    resolved_clubs, _ = _resolve_leagues_from_tables(tables, clubs_by_uid, comps_by_id)
    return resolved_clubs


def _resolve_scheduled_leagues(
    fixtures: Iterable[Any],
    clubs_by_uid: Mapping[int, Any],
    comps_by_id: Mapping[int, Any],
    season_start_year: int,
) -> tuple[dict[int, tuple[str, str]], dict[int, tuple[str, str]]]:
    stages: dict[tuple[str, str, int], set[tuple[int, int]]] = defaultdict(set)
    team_meta: dict[int, tuple[int, int]] = {}
    for match in fixtures:
        home_tid = getattr(match, "home_team_id", None)
        away_tid = getattr(match, "away_team_id", None)
        if (
            match.season_start_year != season_start_year
            or match.stage_id is None
            or not match.competition_name
            or _CUP_COMP_RE.search(match.competition_name)
            or match.round is not None
            or match.round_index is None
            or home_tid is None
            or away_tid is None
            or home_tid == away_tid
        ):
            continue
        home = clubs_by_uid.get(match.home_club_uid)
        away = clubs_by_uid.get(match.away_club_uid)
        if (
            home is None or away is None
            or home.nation_id is None or home.nation_id != away.nation_id
            or _is_women_club(home) or _is_women_club(away)
        ):
            continue
        comp = comps_by_id.get(match.competition_id)
        league_id = str(comp.database_id) if comp and comp.database_id is not None else ""
        stages[(match.competition_name, league_id, match.stage_id)].add((home_tid, away_tid))
        team_meta[home_tid] = (home.uid, int(match.home_team_slot or 0))
        team_meta[away_tid] = (away.uid, int(match.away_team_slot or 0))

    resolved_clubs: dict[int, tuple[str, str]] = {}
    resolved_teams: dict[int, tuple[str, str]] = {}
    for (league, league_id, _), pairs in sorted(stages.items(), key=lambda item: -len(item[1])):
        teams = {tid for pair in pairs for tid in pair}
        # Require a complete domestic home-and-away schedule before using it as a league.
        if len(teams) >= 6 and len(pairs) == len(teams) * (len(teams) - 1):
            slot0_count = sum(1 for tid in teams if team_meta[tid][1] == 0)
            is_senior_stage = slot0_count > len(teams) / 2.0
            for tid in teams:
                resolved_teams.setdefault(tid, (league, league_id))
                club_uid, slot = team_meta[tid]
                if is_senior_stage and slot == 0:
                    resolved_clubs.setdefault(club_uid, (league, league_id))
    return resolved_clubs, resolved_teams


def _resolve_scheduled_club_leagues(
    fixtures: Iterable[Any],
    clubs_by_uid: Mapping[int, Any],
    comps_by_id: Mapping[int, Any],
    season_start_year: int,
) -> dict[int, tuple[str, str]]:
    resolved_clubs, _ = _resolve_scheduled_leagues(fixtures, clubs_by_uid, comps_by_id, season_start_year)
    return resolved_clubs


def _raw_num(raw: Mapping[str, float | None], key: str) -> float | None:
    val = raw.get(key)
    return None if val is None else float(val)


def _safe_pct(num: float | None, den: float | None) -> float | None:
    if num is None or den is None or den <= 0:
        return None
    return round((num / den) * 100.0, 2)


def _season_totals(raw: Mapping[str, float | None]) -> dict[str, Any]:
    mins = _raw_num(raw, "minutes")
    starts = _raw_num(raw, "starts")
    subs = _raw_num(raw, "substitute_appearances")
    goals = _raw_num(raw, "goals")
    assists = _raw_num(raw, "assists")
    rating_sum = _raw_num(raw, "_rating_sum")
    rating_apps = _raw_num(raw, "_rating_apps")
    avg_rating = round(rating_sum / rating_apps, 2) if rating_sum is not None and rating_apps and rating_apps > 0 else None
    return {
        "minutes": int(round(mins)) if mins is not None else None,
        "starts": int(round(starts)) if starts is not None else None,
        "apps": int(round(starts + subs)) if (starts is not None and subs is not None) else None,
        "goals": int(round(goals)) if goals is not None else None,
        "assists": int(round(assists)) if assists is not None else None,
        "avg_rating": avg_rating,
    }


def _compute_metrics(raw: Mapping[str, float | None]) -> dict[str, Any]:
    mins = _raw_num(raw, "minutes")
    nineties = mins / 90.0 if (mins is not None and mins > 0) else 0.0
    m = _season_totals(raw)
    for out_key, src_key in PER90_SOURCE_MAP.items():
        src_val = _raw_num(raw, src_key)
        if mins is None or src_val is None:
            m[out_key] = None
        else:
            m[out_key] = round(src_val / nineties, 3) if nineties > 0 else None

    aerial_att = _raw_num(raw, "aerial_challenges_attempted")
    headers_won = _raw_num(raw, "headers_won")
    if mins is None or aerial_att is None or headers_won is None:
        m["headers_lost_p90"] = None
    else:
        headers_lost = max(0.0, aerial_att - headers_won)
        m["headers_lost_p90"] = round(headers_lost / nineties, 3) if nineties > 0 else None

    saves_held = _raw_num(raw, "saves_held")
    saves_parried = _raw_num(raw, "saves_parried")
    saves_tipped = _raw_num(raw, "saves_tipped")
    saves_total = (
        saves_held + saves_parried + saves_tipped
        if (saves_held is not None and saves_parried is not None and saves_tipped is not None)
        else None
    )
    if mins is None or saves_total is None:
        m["saves_p90"] = None
    else:
        m["saves_p90"] = round(saves_total / nineties, 3) if nineties > 0 else None

    shots = _raw_num(raw, "shots")
    shots_outside_box = _raw_num(raw, "shots_outside_box")
    expected_goals = _raw_num(raw, "expected_goals")
    npxg = _raw_num(raw, "non_penalty_expected_goals")
    xa = _raw_num(raw, "expected_assists")
    goals = _raw_num(raw, "goals")
    assists = _raw_num(raw, "assists")
    pen_taken = _raw_num(raw, "penalties_taken")
    pen_scored = _raw_num(raw, "penalties_scored")
    passes_cmp = _raw_num(raw, "passes_completed")
    prog_passes = _raw_num(raw, "progressive_passes")
    key_passes = _raw_num(raw, "key_passes")
    op_key_passes = _raw_num(raw, "open_play_key_passes")
    crosses_att = _raw_num(raw, "crosses_attempted")
    op_crosses_att = _raw_num(raw, "open_play_crosses_attempted")
    tackles_cmp = _raw_num(raw, "tackles_completed")
    interceptions = _raw_num(raw, "interceptions")
    blocks = _raw_num(raw, "blocks")
    poss_won = _raw_num(raw, "possession_won")
    poss_lost = _raw_num(raw, "possession_lost")
    pressures_att = _raw_num(raw, "pressures_attempted")
    pressures_cmp = _raw_num(raw, "pressures_completed")
    fouls_made = _raw_num(raw, "fouls_made")
    fouls_against = _raw_num(raw, "fouls_against")
    sot_faced = _raw_num(raw, "shots_on_target_faced")
    xg_prev = _raw_num(raw, "expected_goals_prevented")

    m["pass_pct"] = _safe_pct(passes_cmp, _raw_num(raw, "passes_attempted"))
    m["tackle_pct"] = _safe_pct(tackles_cmp, _raw_num(raw, "tackles_attempted"))
    m["headers_won_pct"] = _safe_pct(headers_won, aerial_att)
    m["sot_pct"] = _safe_pct(_raw_num(raw, "shots_on_target"), shots)
    m["conversion_pct"] = _safe_pct(goals, shots)
    if expected_goals is None or shots is None:
        m["xg_per_shot"] = None
    else:
        m["xg_per_shot"] = round(expected_goals / shots, 3) if shots > 0 else None
    if npxg is None or shots is None or pen_taken is None:
        m["npxg_per_shot"] = None
    else:
        np_shots = max(0.0, shots - pen_taken)
        m["npxg_per_shot"] = round(npxg / np_shots, 3) if np_shots > 0 else None
    if shots is None or shots_outside_box is None:
        m["box_shot_pct"] = None
    else:
        m["box_shot_pct"] = _safe_pct(max(0.0, shots - shots_outside_box), shots)

    if mins is None or npxg is None or xa is None:
        m["npxg_xa_p90"] = None
    else:
        m["npxg_xa_p90"] = round((npxg + xa) / nineties, 3) if nineties > 0 else None
    if mins is None or goals is None or pen_scored is None or npxg is None:
        m["npg_minus_npxg_p90"] = None
    else:
        m["npg_minus_npxg_p90"] = round(((goals - pen_scored) - npxg) / nineties, 3) if nineties > 0 else None
    if mins is None or assists is None or xa is None:
        m["a_minus_xa_p90"] = None
    else:
        m["a_minus_xa_p90"] = round((assists - xa) / nineties, 3) if nineties > 0 else None
    if xa is None or key_passes is None:
        m["xa_per_key_pass"] = None
    else:
        m["xa_per_key_pass"] = round(xa / key_passes, 3) if key_passes > 0 else None

    m["op_key_pass_pct"] = _safe_pct(op_key_passes, key_passes)
    m["op_cross_share_pct"] = _safe_pct(op_crosses_att, crosses_att)
    m["prog_pass_pct"] = _safe_pct(prog_passes, passes_cmp)

    m["cross_pct"] = _safe_pct(_raw_num(raw, "crosses_completed"), crosses_att)
    m["op_cross_pct"] = _safe_pct(_raw_num(raw, "open_play_crosses_completed"), op_crosses_att)
    m["penalty_pct"] = _safe_pct(pen_scored, pen_taken)

    if mins is None or poss_won is None or poss_lost is None:
        m["net_poss_p90"] = None
    else:
        m["net_poss_p90"] = round((poss_won - poss_lost) / nineties, 3) if nineties > 0 else None
    m["poss_win_pct"] = _safe_pct(
        poss_won,
        (poss_won + poss_lost) if (poss_won is not None and poss_lost is not None) else None,
    )
    if mins is None or tackles_cmp is None or interceptions is None or blocks is None:
        m["def_actions_p90"] = None
    else:
        m["def_actions_p90"] = round((tackles_cmp + interceptions + blocks) / nineties, 3) if nineties > 0 else None
    m["pressure_pct"] = _safe_pct(pressures_cmp, pressures_att)
    m["clean_tackle_pct"] = _safe_pct(
        tackles_cmp,
        (tackles_cmp + fouls_made) if (tackles_cmp is not None and fouls_made is not None) else None,
    )
    if mins is None or fouls_against is None or fouls_made is None:
        m["net_fouls_p90"] = None
    else:
        m["net_fouls_p90"] = round((fouls_against - fouls_made) / nineties, 3) if nineties > 0 else None

    m["save_pct"] = _safe_pct(saves_total, sot_faced)
    m["gk_catch_pct"] = _safe_pct(saves_held, saves_total)
    if xg_prev is None or sot_faced is None:
        m["xg_prev_per_sot"] = None
    else:
        m["xg_prev_per_sot"] = round(xg_prev / sot_faced, 3) if sot_faced > 0 else None

    starts = _raw_num(raw, "starts")
    subs = _raw_num(raw, "substitute_appearances")
    apps_total = (starts + subs) if (starts is not None and subs is not None) else None
    m["clean_sheet_pct"] = _safe_pct(_raw_num(raw, "clean_sheets"), apps_total)
    m["start_pct"] = _safe_pct(starts, apps_total)
    if mins is None or apps_total is None:
        m["mins_per_app"] = None
    else:
        m["mins_per_app"] = round(mins / apps_total, 1) if apps_total > 0 else None
    return m


# Migrate pre-fix archives, split tables and live checkpoints in memory.
_RATIO_BASES = {
    "shots_p90": ("conversion_pct", "box_shot_pct", "sot_pct", "xg_per_shot", "npxg_per_shot"),
    "key_passes_p90": ("xa_per_key_pass", "op_key_pass_pct"),
    "passes_att_p90": ("pass_pct",), "passes_cmp_p90": ("prog_pass_pct",),
    "penalties_taken_p90": ("penalty_pct",), "crosses_att_p90": ("cross_pct", "op_cross_share_pct"),
    "op_crosses_att_p90": ("op_cross_pct",), "aerial_att_p90": ("headers_won_pct",),
    "pressures_att_p90": ("pressure_pct",), "tackles_att_p90": ("tackle_pct",),
    "saves_p90": ("gk_catch_pct",), "sot_faced_p90": ("xg_prev_per_sot", "save_pct"),
    "apps": ("start_pct", "clean_sheet_pct", "mins_per_app"),
}


def clear_undefined_ratios(row):
    for base, keys in _RATIO_BASES.items():
        if row.get(base) == 0:
            for key in keys:
                if key in row:
                    row[key] = None
    if row.get("shots_p90") == row.get("penalties_taken_p90") and row.get("shots_p90") is not None:
        row["npxg_per_shot"] = None
    if row.get("poss_won_p90") == row.get("poss_lost_p90") == 0:
        row["poss_win_pct"] = None
    if row.get("tackles_cmp_p90") == row.get("fouls_made_p90") == 0:
        row["clean_tackle_pct"] = None
    if row.get("avg_rating") == 0:
        row["avg_rating"] = None
    return row


def _materialize_all_metrics(records: Iterable[dict[str, Any]]) -> list[dict[str, Any]]:
    rec_list = list(records)
    catalog: list[dict[str, Any]] = []
    for key, label, higher_is_better, category in ALL_METRICS_CATALOG:
        if rec_list and not any(r.get(key) is not None for r in rec_list):
            continue
        catalog.append(
            {
                "key": key,
                "label": label,
                "higher_is_better": higher_is_better,
                "category": category,
            }
        )
    return catalog


def _player_groups(natural_positions: tuple[str, ...]) -> list[str]:
    tokens = set(natural_positions)
    return [group for group, group_tokens in POSITION_GROUPS.items() if tokens.intersection(group_tokens)]


def _percentile_score(sorted_vals: list[float], val: float, higher_is_better: bool) -> int:
    if not sorted_vals:
        return 50
    idx_left = bisect.bisect_left(sorted_vals, val)
    idx_right = bisect.bisect_right(sorted_vals, val)
    mid_rank = (idx_left + idx_right) / 2.0
    pct = (mid_rank / len(sorted_vals)) * 100.0
    if not higher_is_better:
        pct = 100.0 - pct
    return max(0, min(100, int(round(pct))))


def _load_seasons_index() -> dict[str, Any]:
    idx_path = SEASONS_DIR / "index.json"
    if not idx_path.exists():
        return {"latest_season": None, "seasons": []}
    try:
        return json.loads(idx_path.read_text(encoding="utf-8"))
    except Exception:
        return {"latest_season": None, "seasons": []}


def _write_text_atomic(path: Path, payload: str) -> None:
    """Write text to a temporary file in the same directory and atomically replace target."""
    path.parent.mkdir(parents=True, exist_ok=True)
    file = tempfile.NamedTemporaryFile(mode="w", dir=path.parent, encoding="utf-8", delete=False)
    temporary = Path(file.name)
    try:
        with file:
            file.write(payload)
        temporary.replace(path)
    finally:
        temporary.unlink(missing_ok=True)


def _write_json_atomic(path: Path, data: Any, *, indent: int | None = None) -> None:
    kwargs: dict[str, Any] = {"ensure_ascii": False}
    if indent is None:
        kwargs["separators"] = (",", ":")
    else:
        kwargs["indent"] = indent
    _write_text_atomic(path, json.dumps(data, **kwargs))


def _club_reputation_map(
    save_path: Path,
    info: Any,
    clubs_in_order: Iterable[Any],
) -> dict[int, int]:
    """Return {club_uid: reputation}, recovering from game_db if fmsave status walk missed the table."""
    clubs = list(clubs_in_order)
    reps = {c.uid: int(c.reputation) for c in clubs if c.reputation}
    if len(reps) >= max(10, len(clubs) // 4):
        return reps

    try:
        from fmsave._container import read_index, read_section
        from fmsave._layouts import ClubStatusLayout, find_layout

        game_db_schema = (getattr(info, "section_schemas", None) or {}).get("game_db")
        build = getattr(info, "build", "") or ""
        layout = find_layout(ClubStatusLayout, "game_db", game_db_schema, build).layout
        idx = read_index(save_path)
        gdb = read_section(idx, "game_db")
    except Exception:
        return reps

    buf_len = len(gdb)
    zero_prefix = b"\x00" * layout.confirmation_zero_bytes
    zero_rel_offset = layout.ordinal_offset - layout.confirmation_zero_bytes
    window_span = layout.search_window_bytes + 8
    recovered: dict[int, int] = {}
    cursor = 0
    prev_ordinal = -1
    started = False
    leading_misses = 0

    for club in clubs:
        if club.uid <= 0:
            continue
        stored_uid = club.uid - 1
        pat = struct.pack("<II", stored_uid, stored_uid)
        search_end = min(buf_len, cursor + window_span) if started else buf_len
        hit = gdb.find(pat, cursor, search_end)
        accepted = False
        while hit >= 0:
            ord_at = hit + layout.ordinal_offset
            kind_at = hit + layout.kind_offset
            zero_at = hit + zero_rel_offset
            if 0 <= ord_at and kind_at < buf_len and (started or (zero_at >= 0 and gdb.startswith(zero_prefix, zero_at))):
                ordinal = struct.unpack_from("<I", gdb, ord_at)[0]
                kind = gdb[kind_at]
                if prev_ordinal < ordinal < layout.ordinal_limit and kind in (layout.normal_kind, layout.stub_kind):
                    accepted = True
                    prev_ordinal = ordinal
                    cursor = kind_at
                    if kind == layout.normal_kind:
                        rep_at = hit + layout.reputation_offset
                        if rep_at + 2 <= buf_len:
                            rep = struct.unpack_from("<H", gdb, rep_at)[0]
                            lo_rep, hi_rep = layout.reputation_range
                            if lo_rep <= rep <= hi_rep:
                                recovered[club.uid] = rep
                    break
            hit = gdb.find(pat, hit + 1, search_end)
        if accepted:
            started = True
        elif not started:
            leading_misses += 1
            if leading_misses >= layout.maximum_leading_misses:
                break

    return recovered if len(recovered) > len(reps) else reps


def _recover_league_pressures(
    career_save: Any,
    info: Any,
) -> dict[tuple[int, int | None], list[tuple[int, float, float]]]:
    """Recover FM27 pressures counts directly when fmsave omits them as unsupported_fields."""
    container_index = getattr(career_save, "_container_index", None)
    context = getattr(career_save, "_context", None)
    build = getattr(info, "build", "") or ""
    if container_index is None or context is None or not build:
        return {}

    try:
        from fmsave.readers.season_stats import find_season_stats_layout, read_season_stats_section

        layout = find_season_stats_layout(build)
        unsupported = frozenset(getattr(layout, "unsupported_fields", ()) or ())
        if "pressures_attempted" not in unsupported and "pressures_completed" not in unsupported:
            return {}
        if "league" not in layout.slot_kinds:
            return {}
        league_slot = layout.slot_kinds.index("league")
        field_specs = {name: (offset, code, unit) for name, offset, code, unit in layout.fields}
        if not {"minutes", "pressures_attempted", "pressures_completed"}.issubset(field_specs):
            return {}

        min_off, min_code, min_unit = field_specs["minutes"]
        pa_off, pa_code, pa_unit = field_specs["pressures_attempted"]
        pc_off, pc_code, pc_unit = field_specs["pressures_completed"]

        body, walk = read_season_stats_section(container_index, layout)
        player_records = context.player_records()
        players = career_save.players()
        pindex_to_player = {
            player_records.pindexes[player_records.position_by_uid[pl.uid]]: (pl.uid, getattr(pl, "team_id", None))
            for pl in players
        }

        recovered: dict[tuple[int, int | None], list[tuple[int, float, float]]] = {}
        keys_seen: set[int] = set()
        for rec in walk.records:
            if rec.key in keys_seen:
                continue
            keys_seen.add(rec.key)
            player_info = pindex_to_player.get(rec.key - 1)
            if player_info is None:
                continue
            uid, own_team_id = player_info
            for team_id, team_lines in ((own_team_id, rec.own_lines), *rec.other_teams):
                if league_slot >= len(team_lines):
                    continue
                line_offset = team_lines[league_slot]
                if line_offset is None:
                    continue
                mins_raw = struct.unpack_from(f"<{min_code}", body, line_offset + min_off)[0]
                pa_raw = struct.unpack_from(f"<{pa_code}", body, line_offset + pa_off)[0]
                pc_raw = struct.unpack_from(f"<{pc_code}", body, line_offset + pc_off)[0]
                mins = int(round(mins_raw / min_unit)) if min_unit != 1 else int(mins_raw)
                pa = float(pa_raw) / pa_unit if pa_unit != 1 else float(pa_raw)
                pc = float(pc_raw) / pc_unit if pc_unit != 1 else float(pc_raw)
                recovered.setdefault((uid, team_id), []).append((mins, pa, pc))
        return recovered
    except Exception:
        return {}


def _player_effective_club_uid(pl: Any) -> int | None:
    team_club_uid = getattr(pl, "team_club_uid", None)
    return team_club_uid if team_club_uid is not None else getattr(pl, "club_uid", None)


def _is_filtered_reserve_row(pl: Any, row: Any, row_club: Any) -> bool:
    if pl is None:
        return False
    pl_is_first_team = (
        getattr(pl, "team_club_uid", None) is None
        and getattr(pl, "team_slot", None) in (None, 0)
    )
    if not pl_is_first_team:
        return False
    row_slot = getattr(row, "team_slot", None)
    is_reserve_slot = row_slot is not None and row_slot > 0
    is_child_affiliate = (
        pl.club_uid is not None
        and row_club is not None
        and getattr(row_club, "parent_club_uid", None) == pl.club_uid
    )
    return is_reserve_slot or is_child_affiliate


def _accumulate_stat_row(
    bucket: dict[str, float | None],
    row: Any,
    recovered_pair: tuple[float, float] | None = None,
) -> None:
    for field in SUM_COUNT_FIELDS:
        val = getattr(row, field, None)
        if val is None and recovered_pair is not None:
            if field == "pressures_attempted":
                val = recovered_pair[0]
            elif field == "pressures_completed":
                val = recovered_pair[1]
        if val is None:
            bucket[field] = None
        elif field not in bucket:
            bucket[field] = float(val)
        elif bucket[field] is not None:
            bucket[field] += float(val)
    rated = float(getattr(row, "rated_appearances", None) or 0)
    avg = float(getattr(row, "average_rating", None) or 0)
    if rated > 0 and avg > 0:
        bucket["_rating_sum"] = (bucket["_rating_sum"] or 0.0) + avg * rated
        bucket["_rating_apps"] = (bucket["_rating_apps"] or 0.0) + rated


# Nations whose calendar-year season has already completed archive same-club rows
# for non-transferred players (~40%-100% same-club ratio vs <2% for ongoing leagues).
_COMPLETED_NATION_MIN_SAME_CLUB_ROWS = 2
_COMPLETED_NATION_MIN_SAME_CLUB_RATIO = 0.20


def _aggregate_league_stats(
    season_stats: Iterable[Any],
    season_history: Iterable[Any],
    players_by_uid: Mapping[int, Any],
    clubs_by_uid: Mapping[int, Any],
    season_start_year: int,
    recovered_pressures: Mapping[tuple[int, int | None], list[tuple[int, float, float]]] | None = None,
) -> dict[int, dict[str, float | None]]:
    recovered_map = recovered_pressures or {}
    pressure_cursor: Counter[tuple[int, int | None]] = Counter()
    stats_agg: dict[int, dict[str, float | None]] = {}
    seen_clubs_by_uid: dict[int, set[int]] = defaultdict(set)
    seen_teams_by_uid: dict[int, set[int]] = defaultdict(set)

    for st in season_stats:
        kind_str = str(getattr(st.kind, "value", st.kind))
        if kind_str != "league":
            continue
        rec_key = (st.player_uid, getattr(st, "team_id", None))
        rec_entries = recovered_map.get(rec_key)
        rec_idx = pressure_cursor[rec_key]
        recovered_pair: tuple[float, float] | None = None
        if rec_entries and rec_idx < len(rec_entries):
            pressure_cursor[rec_key] = rec_idx + 1
            rec_mins, rec_pa, rec_pc = rec_entries[rec_idx]
            if rec_mins == int(st.minutes or 0):
                recovered_pair = (rec_pa, rec_pc)
        st_club = clubs_by_uid.get(st.club_uid)
        if _is_women_club(st_club):
            continue
        mins = float(st.minutes or 0)
        if mins <= 0:
            continue
        pl = players_by_uid.get(st.player_uid)
        if _is_filtered_reserve_row(pl, st, st_club):
            continue
        if st.club_uid is not None:
            seen_clubs_by_uid[st.player_uid].add(st.club_uid)
        st_team_id = getattr(st, "team_id", None)
        if st_team_id is not None:
            seen_teams_by_uid[st.player_uid].add(st_team_id)
        bucket = stats_agg.setdefault(st.player_uid, {"_rating_sum": 0.0, "_rating_apps": 0.0})
        _accumulate_stat_row(bucket, st, recovered_pair)

    history_candidates: list[Any] = []
    same_by_nation: Counter[int] = Counter()
    total_by_nation: Counter[int] = Counter()
    for hist in season_history:
        if getattr(hist, "season_year", None) != season_start_year:
            continue
        kind_str = str(getattr(hist.kind, "value", hist.kind))
        if kind_str != "league":
            continue
        if float(getattr(hist, "minutes", None) or 0) <= 0:
            continue
        hist_club = clubs_by_uid.get(hist.club_uid)
        if _is_women_club(hist_club):
            continue
        history_candidates.append(hist)
        if hist_club is not None and hist_club.nation_id is not None:
            total_by_nation[hist_club.nation_id] += 1
            pl = players_by_uid.get(hist.player_uid)
            if pl is not None and hist.club_uid is not None and hist.club_uid == _player_effective_club_uid(pl):
                same_by_nation[hist_club.nation_id] += 1

    completed_nations = {
        nat_id
        for nat_id, total in total_by_nation.items()
        if same_by_nation[nat_id] >= _COMPLETED_NATION_MIN_SAME_CLUB_ROWS
        and (same_by_nation[nat_id] / total) >= _COMPLETED_NATION_MIN_SAME_CLUB_RATIO
    }

    for hist in history_candidates:
        hist_club = clubs_by_uid.get(hist.club_uid)
        if hist_club is not None and hist_club.nation_id in completed_nations:
            continue
        pl = players_by_uid.get(hist.player_uid)
        if pl is None:
            continue
        eff_club_uid = _player_effective_club_uid(pl)
        if hist.club_uid is not None and hist.club_uid == eff_club_uid:
            continue
        if hist.club_uid is not None and hist.club_uid in seen_clubs_by_uid.get(hist.player_uid, ()):
            continue
        hist_team_id = getattr(hist, "team_id", None)
        if hist_team_id is not None and hist_team_id in seen_teams_by_uid.get(hist.player_uid, ()):
            continue
        if _is_filtered_reserve_row(pl, hist, hist_club):
            continue
        bucket = stats_agg.setdefault(hist.player_uid, {"_rating_sum": 0.0, "_rating_apps": 0.0})
        _accumulate_stat_row(bucket, hist)

    return stats_agg


_CAREER_HISTORY_FIELDS: tuple[str, ...] = (
    "season",
    "club",
    "minutes",
    "apps",
    "goals",
    "assists",
    "avg_rating",
    "npxg_p90",
    "xa_p90",
    "npxg_xa_p90",
    "prog_passes_p90",
    "tackles_cmp_p90",
    "headers_won_p90",
    "xg_prevented_p90",
    "goals_allowed_p90",
)

_SEARCH_FIELDS: tuple[str, ...] = (
    "uid", "name", "img_id", "club_uid", "club_img_id", "club", "league", "age", "height_cm", "nation",
    "foot", "positions", "value", "wage", "contract_end", "on_loan", "loan_parent", "minutes",
    "apps", "starts", "goals", "assists", "avg_rating",
)


def _extract_league_table_context(
    tables: Iterable[Any],
    clubs_by_uid: Mapping[int, Any],
    comp_rules: Iterable[Any] = (),
    *, women: bool = False,
) -> tuple[dict[int, dict[str, Any]], dict[int, dict[str, Any]]]:
    """Return domestic league table context keyed by club_uid (senior) and team_id."""
    rules_by_comp = _build_comp_rules_map(comp_rules)

    best_club_score: dict[int, tuple[int, int, int, int]] = {}
    club_ctx: dict[int, dict[str, Any]] = {}
    best_team_score: dict[int, tuple[int, int, int, int]] = {}
    team_ctx: dict[int, dict[str, Any]] = {}

    for table in tables:
        if table.competition_id is None or not table.competition_name or not table.rows:
            continue
        if _CUP_COMP_RE.search(table.competition_name):
            continue
        if _is_short_state_table(table, rules_by_comp):
            continue
        nat_counts: Counter[int] = Counter()
        slot0_count = 0
        for row in table.rows:
            if row.team_slot == 0:
                slot0_count += 1
            club = clubs_by_uid.get(row.club_uid) if row.club_uid is not None else None
            if club is not None and _is_women_club(club) == women and club.nation_id is not None:
                nat_counts[club.nation_id] += 1
        if not nat_counts:
            continue
        dom_nat, dom_cnt = nat_counts.most_common(1)[0]
        if dom_cnt <= len(table.rows) / 2.0:
            continue
        has_rounds = 1 if any(getattr(row, "rounds_per_venue", None) is not None for row in table.rows) else 0
        club_count = int(table.club_count or len(table.rows))
        is_cup = 0
        is_senior_table = slot0_count > len(table.rows) / 2.0

        rule_entry = rules_by_comp.get(table.competition_id) or {}
        rel_places = rule_entry.get("rel_places")
        prom_places = rule_entry.get("prom_places")
        playoff_places = rule_entry.get("playoff_places")
        for row in table.rows:
            if row.club_uid is None:
                continue
            club = clubs_by_uid.get(row.club_uid)
            if club is None or _is_women_club(club) != women or club.nation_id != dom_nat:
                continue
            played = int(getattr(row, "played", None) or 0)
            points = getattr(row, "points", None)
            gf = getattr(row, "goals_for", None)
            ga = getattr(row, "goals_against", None)
            pos = getattr(row, "position", None)
            info_dict: dict[str, Any] = {
                "pos": int(pos) if pos is not None else None,
                "size": club_count,
                "played": played,
                "ppg": round(float(points) / played, 2) if (played > 0 and points is not None) else None,
                "gd_p90": round((float(gf) - float(ga)) / played, 2)
                if (played > 0 and gf is not None and ga is not None)
                else None,
                "gf": int(gf) if gf is not None else None,
                "ga": int(ga) if ga is not None else None,
                "comp_id": table.competition_id,
                "rel_places": rel_places,
                "prom_places": prom_places,
                "playoff_places": playoff_places,
            }
            score = (1 - is_cup, club_count, has_rounds, played)
            if is_senior_table and row.team_slot == 0:
                if row.club_uid not in best_club_score or score > best_club_score[row.club_uid]:
                    best_club_score[row.club_uid] = score
                    club_ctx[row.club_uid] = info_dict
            row_team_id = getattr(row, "team_id", None)
            if row_team_id is not None:
                if row_team_id not in best_team_score or score > best_team_score[row_team_id]:
                    best_team_score[row_team_id] = score
                    team_ctx[row_team_id] = info_dict
    return club_ctx, team_ctx


def _aggregate_split_stats(
    season_stats: Iterable[Any],
    clubs_by_uid: Mapping[int, Any],
    kind_target: str,
) -> dict[int, dict[str, Any]]:
    """Aggregate continental or international season stats per player."""
    buckets: dict[int, dict[str, float | None]] = {}
    for st in season_stats:
        kind_str = str(getattr(st.kind, "value", st.kind))
        if kind_str != kind_target:
            continue
        st_club = clubs_by_uid.get(getattr(st, "club_uid", None))
        if _is_women_club(st_club):
            continue
        mins = float(getattr(st, "minutes", None) or 0)
        if mins <= 0:
            continue
        b = buckets.setdefault(
            st.player_uid,
            {
                "minutes": 0.0,
                "starts": 0.0,
                "subs": 0.0,
                "goals": 0.0,
                "assists": 0.0,
                "npxg": 0.0,
                "xa": 0.0,
                "rating_sum": 0.0,
                "rating_apps": 0.0,
            },
        )
        b["minutes"] = float(b["minutes"] or 0.0) + mins
        for dst, src in (
            ("starts", "starts"),
            ("subs", "substitute_appearances"),
            ("goals", "goals"),
            ("assists", "assists"),
            ("npxg", "non_penalty_expected_goals"),
            ("xa", "expected_assists"),
        ):
            val = getattr(st, src, None)
            if val is None:
                b[dst] = None
            elif b[dst] is not None:
                b[dst] = float(b[dst]) + float(val)
        rated = float(getattr(st, "rated_appearances", None) or 0)
        avg = float(getattr(st, "average_rating", None) or 0)
        if rated > 0 and avg > 0:
            b["rating_sum"] = float(b["rating_sum"] or 0.0) + avg * rated
            b["rating_apps"] = float(b["rating_apps"] or 0.0) + rated

    out: dict[int, dict[str, Any]] = {}
    for uid, b in buckets.items():
        mins = float(b["minutes"] or 0.0)
        if mins <= 0:
            continue
        nineties = mins / 90.0
        npxg = b["npxg"]
        xa = b["xa"]
        r_apps = float(b["rating_apps"] or 0.0)
        r_sum = float(b["rating_sum"] or 0.0)
        starts = b["starts"]
        subs = b["subs"]
        out[uid] = {
            "minutes": int(round(mins)),
            "apps": int(round(starts + subs)) if (starts is not None and subs is not None) else None,
            "goals": int(round(b["goals"])) if b["goals"] is not None else None,
            "assists": int(round(b["assists"])) if b["assists"] is not None else None,
            "avg_rating": round(r_sum / r_apps, 2) if r_apps > 0 else None,
            "npxg_xa_p90": round((npxg + xa) / nineties, 3) if (npxg is not None and xa is not None) else None,
        }
    return out


def _compute_hist_comp_context(
    season_history: Iterable[Any],
    clubs_by_uid: Mapping[int, Any],
    comps_by_id: Mapping[int, Any],
    club_reps: Mapping[int, int],
) -> tuple[dict[tuple[int, int], int], dict[tuple[int, int], float]]:
    """Resolve per-(club_uid, season_year) mode competition_reference and robust historical comp reps."""
    club_comp_counts: dict[tuple[int, int], Counter[int]] = defaultdict(Counter)
    club_comp_mins: dict[tuple[int, int], Counter[int]] = defaultdict(Counter)

    for hist in season_history:
        yr = getattr(hist, "season_year", None)
        if yr is None:
            continue
        kind_str = str(getattr(hist.kind, "value", hist.kind))
        if kind_str != "league":
            continue
        mins = float(getattr(hist, "minutes", None) or 0)
        if mins < 300:
            continue
        tslot = getattr(hist, "team_slot", None)
        if tslot not in (None, 0):
            continue
        c_uid = getattr(hist, "club_uid", None)
        if c_uid is None:
            continue
        club = clubs_by_uid.get(c_uid)
        if _is_women_club(club):
            continue
        comp_ref = getattr(hist, "competition_reference", None)
        if comp_ref is None or int(comp_ref) == 65535:
            continue
        comp_ref_i = int(comp_ref)
        comp = comps_by_id.get(comp_ref_i)
        comp_name = (getattr(comp, "name", None) or "").strip() if comp is not None else ""
        if not comp_name or _CUP_COMP_RE.search(comp_name):
            continue
        key = (int(c_uid), int(yr))
        club_comp_counts[key][comp_ref_i] += 1
        club_comp_mins[key][comp_ref_i] += mins

    hist_club_comp: dict[tuple[int, int], int] = {}
    comp_year_reps: dict[tuple[int, int], list[int]] = defaultdict(list)
    for (c_uid, yr), counts in club_comp_counts.items():
        mins_map = club_comp_mins[(c_uid, yr)]
        best_comp = max(counts, key=lambda cref: (counts[cref], mins_map[cref], -cref))
        hist_club_comp[(c_uid, yr)] = best_comp
        club = clubs_by_uid.get(c_uid)
        rep = club_reps.get(c_uid) or (int(club.reputation) if (club is not None and getattr(club, "reputation", None)) else 0)
        if rep > 0:
            comp_year_reps[(best_comp, yr)].append(int(rep))

    hist_comp_rep: dict[tuple[int, int], float] = {}
    for key, reps in comp_year_reps.items():
        if len(reps) >= 8:
            rep_val, _ = _robust_rep(reps)
            if rep_val is not None:
                hist_comp_rep[key] = rep_val

    return hist_club_comp, hist_comp_rep


def _aggregate_career_history(
    season_history: Iterable[Any],
    clubs_by_uid: Mapping[int, Any],
    season_start_year: int,
    *,
    comps_by_id: Mapping[int, Any] | None = None,
    hist_comp_rep: Mapping[tuple[int, int], float] | None = None,
) -> dict[int, list[dict[str, Any]]]:
    """Aggregate prior-season league stats from FM27 player_season_history."""
    grouped: dict[tuple[int, int], dict[str, Any]] = {}
    for hist in season_history:
        yr = getattr(hist, "season_year", None)
        if yr is None or int(yr) >= season_start_year:
            continue
        kind_str = str(getattr(hist.kind, "value", hist.kind))
        if kind_str != "league":
            continue
        mins = float(getattr(hist, "minutes", None) or 0)
        if mins <= 0:
            continue
        hist_club = clubs_by_uid.get(getattr(hist, "club_uid", None))
        if _is_women_club(hist_club):
            continue
        key = (hist.player_uid, int(yr))
        b = grouped.get(key)
        if b is None:
            b = {
                "raw": {"_rating_sum": 0.0, "_rating_apps": 0.0},
                "club_mins": Counter(),
                "comp_mins": Counter(),
                "slot_mins": Counter(),
            }
            grouped[key] = b
        _accumulate_stat_row(b["raw"], hist)
        h_club_uid = getattr(hist, "club_uid", None)
        cname = (
            (hist_club.short_name or hist_club.name)
            if hist_club is not None
            else (getattr(hist, "club_short_name", None) or getattr(hist, "club_name", None) or "")
        )
        if cname:
            b["club_mins"][(cname, h_club_uid)] += mins
        comp_ref = getattr(hist, "competition_reference", None)
        if comp_ref is not None and int(comp_ref) != 65535:
            b["comp_mins"][int(comp_ref)] += mins
        tslot = getattr(hist, "team_slot", None)
        b["slot_mins"][int(tslot) if tslot is not None else 0] += mins

    by_uid: dict[int, list[dict[str, Any]]] = defaultdict(list)
    for (uid, yr), entry in grouped.items():
        raw = entry["raw"]
        mins = _raw_num(raw, "minutes")
        if mins is None or mins <= 0:
            continue
        m = _compute_metrics(raw)
        end_short = str((yr + 1) % 100).zfill(2)
        top_club, top_club_uid = (
            entry["club_mins"].most_common(1)[0][0] if entry["club_mins"] else ("", None)
        )
        top_comp_ref = entry["comp_mins"].most_common(1)[0][0] if entry["comp_mins"] else None
        top_team_slot = entry["slot_mins"].most_common(1)[0][0] if entry["slot_mins"] else 0
        comp_obj = comps_by_id.get(top_comp_ref) if (comps_by_id and top_comp_ref is not None) else None
        comp_name = (getattr(comp_obj, "name", None) or "").strip() if comp_obj is not None else ""
        comp_rep: float | None = None
        if hist_comp_rep and top_comp_ref is not None:
            comp_rep = hist_comp_rep.get((top_comp_ref, yr))
            if comp_rep is None:
                cands = [
                    (abs(y - yr), -y, rep)
                    for (cref, y), rep in hist_comp_rep.items()
                    if cref == top_comp_ref and y < season_start_year and rep is not None
                ]
                if cands:
                    comp_rep = min(cands)[2]

        by_uid[uid].append(
            {
                "season": f"{yr}-{end_short}",
                "year": yr,
                "club": top_club,
                "club_uid": top_club_uid,
                "team_slot": top_team_slot,
                "competition_reference": top_comp_ref,
                "competition_name": comp_name,
                "competition_rep": comp_rep,
                "minutes": m.get("minutes"),
                "apps": m.get("apps"),
                "goals": m.get("goals"),
                "assists": m.get("assists"),
                "avg_rating": m.get("avg_rating"),
                "npxg_p90": m.get("npxg_p90"),
                "xa_p90": m.get("xa_p90"),
                "npxg_xa_p90": m.get("npxg_xa_p90"),
                "prog_passes_p90": m.get("prog_passes_p90"),
                "tackles_cmp_p90": m.get("tackles_cmp_p90"),
                "headers_won_p90": m.get("headers_won_p90"),
                "xg_prevented_p90": m.get("xg_prevented_p90"),
                "goals_allowed_p90": m.get("goals_allowed_p90"),
            }
        )
    for rows in by_uid.values():
        rows.sort(key=lambda item: int(item["year"]))
    return dict(by_uid)


def _aggregate_injuries(
    injuries: Iterable[Any],
    game_date: Any,
) -> dict[int, dict[str, Any]]:
    """Aggregate career & recent injury risk metrics per player."""
    cutoff_12m: date | None = None
    if isinstance(game_date, datetime):
        cutoff_12m = game_date.date() - timedelta(days=365)
    elif isinstance(game_date, date):
        cutoff_12m = game_date - timedelta(days=365)

    buckets: dict[int, dict[str, Any]] = {}
    for rec in injuries:
        uid = getattr(rec, "player_uid", None)
        if uid is None:
            continue
        b = buckets.setdefault(
            uid,
            {
                "total": 0,
                "major": 0,
                "last_12m": 0,
                "in_match": 0,
                "in_training": 0,
                "latest_date": None,
                "latest_desc": "",
            },
        )
        b["total"] += 1
        sev_obj = getattr(rec, "severity", None)
        sev_label = getattr(sev_obj, "label", sev_obj)
        sev_name = getattr(sev_label, "name", str(sev_label or "")).upper()
        if sev_name in ("MODERATE", "MAJOR"):
            b["major"] += 1
        cause_obj = getattr(rec, "cause", None)
        cause_label = getattr(cause_obj, "label", cause_obj)
        cause_name = getattr(cause_label, "name", str(cause_label or "")).upper()
        if cause_name == "IN_MATCH":
            b["in_match"] += 1
        elif cause_name == "IN_TRAINING":
            b["in_training"] += 1

        rec_date = getattr(rec, "date", None)
        if isinstance(rec_date, datetime):
            rec_date = rec_date.date()
        if rec_date is not None and cutoff_12m is not None and rec_date >= cutoff_12m:
            b["last_12m"] += 1

        type_name = str(getattr(rec, "type_name", None) or "").strip()
        sev_pretty = sev_name.title() if sev_name and sev_name != "UNKNOWN" and sev_name != "NONE" else ""
        desc = type_name or sev_pretty
        prev_date = b["latest_date"]
        if rec_date is not None and (
            prev_date is None or rec_date > prev_date or (rec_date == prev_date and type_name and not b["latest_desc"])
        ):
            b["latest_date"] = rec_date
            b["latest_desc"] = desc

    out: dict[int, dict[str, Any]] = {}
    for uid, b in buckets.items():
        total = int(b["total"])
        major = int(b["major"])
        last_12m = int(b["last_12m"])
        if major >= 3 or last_12m >= 3 or total >= 6:
            risk = "High"
        elif major >= 1 or last_12m >= 2 or total >= 3:
            risk = "Moderate"
        else:
            risk = "Low"
        latest_date = b["latest_date"]
        latest_desc = b["latest_desc"]
        if latest_date is not None:
            last_str = f"{latest_date.isoformat()} · {latest_desc}" if latest_desc else latest_date.isoformat()
        else:
            last_str = latest_desc
        out[uid] = {
            "total": total,
            "major": major,
            "last_12m": last_12m,
            "in_match": int(b["in_match"]),
            "in_training": int(b["in_training"]),
            "last_injury": last_str,
            "risk": risk,
        }
    return out


def _aggregate_match_consistency(
    match_stats: Iterable[Any],
    players_by_uid: Mapping[int, Any],
    club_reps: Mapping[int, int],
    club_table_ctx: Mapping[int, dict[str, Any]],
    fixtures: Iterable[Any] = (),
) -> dict[int, dict[str, float | None]]:
    """Compute rating volatility, big-game avg rating, and Home/Away splits from match logs."""
    # Map (date, competition_id, opponent_team_id) -> "home" | "away" for non-neutral fixtures
    side_by_team_opp: dict[tuple[Any, int, int], str] = {}
    side_by_club_opp: dict[tuple[Any, int, int], str] = {}
    for fx in fixtures:
        if getattr(fx, "is_neutral_venue", False):
            continue
        f_date = getattr(fx, "date", None)
        comp_id = getattr(fx, "competition_id", None)
        if f_date is None or comp_id is None:
            continue
        if isinstance(f_date, datetime):
            f_date = f_date.date()
        h_tid = getattr(fx, "home_team_id", None)
        a_tid = getattr(fx, "away_team_id", None)
        if h_tid is not None and a_tid is not None:
            side_by_team_opp[(f_date, int(comp_id), int(a_tid))] = "home"
            side_by_team_opp[(f_date, int(comp_id), int(h_tid))] = "away"
        h_cid = getattr(fx, "home_club_uid", None)
        a_cid = getattr(fx, "away_club_uid", None)
        if h_cid is not None and a_cid is not None:
            side_by_club_opp[(f_date, int(comp_id), int(a_cid))] = "home"
            side_by_club_opp[(f_date, int(comp_id), int(h_cid))] = "away"

    ratings_by_uid: dict[int, list[float]] = defaultdict(list)
    big_ratings_by_uid: dict[int, list[float]] = defaultdict(list)
    home_ratings_by_uid: dict[int, list[float]] = defaultdict(list)
    away_ratings_by_uid: dict[int, list[float]] = defaultdict(list)

    for row in match_stats:
        uid = getattr(row, "player_uid", None)
        if uid is None:
            continue
        rating = getattr(row, "rating", None)
        mins = getattr(row, "minutes", None)
        if rating is None or mins is None or float(mins) <= 0 or float(rating) <= 0:
            continue
        r_val = float(rating)
        ratings_by_uid[uid].append(r_val)

        # Home vs Away venue join via fixtures
        r_date = getattr(row, "date", None)
        if isinstance(r_date, datetime):
            r_date = r_date.date()
        r_comp = getattr(row, "competition_id", None)
        opp_tid = getattr(row, "opponent_team_id", None)
        opp_club_uid = getattr(row, "opponent_club_uid", None)
        venue: str | None = None
        if r_date is not None and r_comp is not None:
            if opp_tid is not None:
                venue = side_by_team_opp.get((r_date, int(r_comp), int(opp_tid)))
            if venue is None and opp_club_uid is not None:
                venue = side_by_club_opp.get((r_date, int(r_comp), int(opp_club_uid)))
        if venue == "home":
            home_ratings_by_uid[uid].append(r_val)
        elif venue == "away":
            away_ratings_by_uid[uid].append(r_val)

        if opp_club_uid is None:
            continue
        opp_rep = club_reps.get(opp_club_uid, 0)
        opp_pos = (club_table_ctx.get(opp_club_uid) or {}).get("pos")
        pl = players_by_uid.get(uid)
        pl_club = _player_effective_club_uid(pl) if pl is not None else None
        pl_rep = club_reps.get(pl_club, 0) if pl_club is not None else 0
        is_big_game = (
            opp_rep >= 6500
            or (opp_pos is not None and opp_pos <= 6)
            or (pl_rep > 0 and opp_rep >= pl_rep)
        )
        if is_big_game:
            big_ratings_by_uid[uid].append(r_val)

    out: dict[int, dict[str, float | None]] = {}
    for uid, ratings in ratings_by_uid.items():
        r_std = round(statistics.pstdev(ratings), 3) if len(ratings) >= MIN_MATCHES_CONSISTENCY else None
        bg = big_ratings_by_uid.get(uid) or []
        bg_avg = round(sum(bg) / len(bg), 2) if len(bg) >= MIN_MATCHES_BIG_GAME else None
        h_vals = home_ratings_by_uid.get(uid) or []
        a_vals = away_ratings_by_uid.get(uid) or []
        h_avg = round(sum(h_vals) / len(h_vals), 2) if len(h_vals) >= MIN_MATCHES_BIG_GAME else None
        a_avg = round(sum(a_vals) / len(a_vals), 2) if len(a_vals) >= MIN_MATCHES_BIG_GAME else None
        ha_diff = round(a_avg - h_avg, 2) if (h_avg is not None and a_avg is not None) else None
        if any(v is not None for v in (r_std, bg_avg, h_avg, a_avg)):
            out[uid] = {
                "rating_std": r_std,
                "big_game_rating": bg_avg,
                "home_rating": h_avg,
                "away_rating": a_avg,
                "home_away_diff": ha_diff,
            }
    return out


def _extract_team_match_possession(team_match_stats: Iterable[Any]) -> dict[int, float]:
    """Average real match possession_percent per team_id when supported by fmsave."""
    by_team: dict[int, list[float]] = defaultdict(list)
    for row in team_match_stats:
        tid = getattr(row, "team_id", None)
        poss = getattr(row, "possession_percent", None)
        if tid is not None and poss is not None and 0 < float(poss) < 100:
            by_team[tid].append(float(poss))
    return {
        tid: round(sum(vals) / len(vals), 1)
        for tid, vals in by_team.items()
        if len(vals) >= 3
    }


def _extract_player_traits(pl: Any) -> str:
    """Return semicolon-joined named player traits (spoiler-free, skips UNKNOWN)."""
    raw_traits = getattr(pl, "traits", None) or ()
    labels: set[str] = set()
    for t in raw_traits:
        lbl = getattr(t, "label", t)
        name = getattr(lbl, "name", str(lbl or ""))
        if name in TRAIT_LABELS:
            labels.add(TRAIT_LABELS[name])
    return ";".join(sorted(labels))


def _extract_contract_clauses(
    contract: Any,
    table_ctx: Mapping[str, Any] | None,
    transfer_value: Any,
) -> dict[str, Any]:
    """Extract release clauses, active table triggers, and bargain discount %."""
    release_clause: int | None = None
    release_clause_type = ""
    relegation_clause: int | None = None
    non_promotion_clause: int | None = None
    club_option_ext = False

    if contract is not None:
        for cl in getattr(contract, "clauses", None) or ():
            kind_obj = getattr(cl, "kind", None)
            kind_label = getattr(kind_obj, "label", kind_obj)
            kind_name = getattr(kind_label, "name", str(kind_label or ""))
            val = getattr(cl, "value", None)
            num_val = int(round(float(val))) if (val is not None and float(val) > 0) else None
            if kind_name in STANDARD_RELEASE_CLAUSE_LABELS and num_val is not None:
                if release_clause is None or num_val < release_clause:
                    release_clause = num_val
                    release_clause_type = STANDARD_RELEASE_CLAUSE_LABELS[kind_name]
            elif kind_name == "RELEGATION_RELEASE" and num_val is not None:
                if relegation_clause is None or num_val < relegation_clause:
                    relegation_clause = num_val
            elif kind_name == "NON_PROMOTION_RELEASE" and num_val is not None:
                if non_promotion_clause is None or num_val < non_promotion_clause:
                    non_promotion_clause = num_val
            elif kind_name == "OPTIONAL_EXTENSION_BY_CLUB":
                club_option_ext = True

    active_trigger = ""
    triggered_fee: int | None = None
    if table_ctx:
        pos = table_ctx.get("pos")
        size = table_ctx.get("size")
        rel_places = table_ctx.get("rel_places")
        prom_places = table_ctx.get("prom_places")
        playoff_places = table_ctx.get("playoff_places") or 0
        if (
            relegation_clause is not None
            and pos is not None
            and size is not None
            and rel_places is not None
            and rel_places > 0
            and pos > (size - rel_places)
        ):
            active_trigger = "Relegation Zone"
            triggered_fee = relegation_clause
        elif (
            non_promotion_clause is not None
            and pos is not None
            and prom_places is not None
            and prom_places > 0
            and pos > (prom_places + playoff_places)
        ):
            active_trigger = "Outside Promotion"
            triggered_fee = non_promotion_clause

    eff_clause: int | None = release_clause
    eff_type = release_clause_type
    if triggered_fee is not None and (eff_clause is None or triggered_fee < eff_clause):
        eff_clause = triggered_fee
        eff_type = "Relegation" if active_trigger == "Relegation Zone" else "Non-Promotion"

    val_num = float(transfer_value) if (transfer_value is not None and float(transfer_value) > 0) else None
    bargain_clause = bool(eff_clause is not None and val_num is not None and eff_clause < val_num)
    clause_discount_pct: float | None = (
        round((1.0 - (float(eff_clause) / val_num)) * 100.0, 1)
        if (eff_clause is not None and val_num is not None)
        else None
    )
    return {
        "release_clause": eff_clause,
        "release_clause_type": eff_type,
        "relegation_clause": relegation_clause,
        "non_promotion_clause": non_promotion_clause,
        "club_option_ext": club_option_ext,
        "clause_active_trigger": active_trigger,
        "bargain_clause": bargain_clause,
        "clause_discount_pct": clause_discount_pct,
    }


def _compute_loaded_leagues(
    clubs_by_uid: Mapping[int, Any],
    club_reps: Mapping[int, int],
    resolved_leagues: Mapping[int, tuple[str, str]],
    club_table_ctx: Mapping[int, Mapping[str, Any]] | None = None,
) -> tuple[dict[str, dict[str, Any]], dict[str, int | None], float | None]:
    """Compute robust league reputations and metadata for loaded senior domestic leagues."""
    league_reps: dict[str, list[int]] = defaultdict(list)
    league_ppgs: dict[str, list[float]] = defaultdict(list)
    league_nats: dict[str, Counter[int]] = defaultdict(Counter)
    table_ctx = club_table_ctx or {}

    for uid, (lg_name, _) in resolved_leagues.items():
        if not lg_name:
            continue
        club = clubs_by_uid.get(uid)
        if _is_women_club(club):
            continue
        if club is not None and getattr(club, "nation_id", None) is not None:
            league_nats[lg_name][int(club.nation_id)] += 1
        rep = club_reps.get(uid) or (int(club.reputation) if (club is not None and getattr(club, "reputation", None)) else 0)
        if rep > 0:
            league_reps[lg_name].append(int(rep))
        ctx = table_ctx.get(uid)
        if ctx is not None and ctx.get("ppg") is not None:
            league_ppgs[lg_name].append(float(ctx["ppg"]))

    min_clubs = 8 if len(resolved_leagues) >= 20 else 1
    loaded_leagues: dict[str, dict[str, Any]] = {}
    loaded_league_nation: dict[str, int | None] = {}
    for lg_name, reps in league_reps.items():
        if len(reps) < min_clubs:
            continue
        rep_val, tier_source = _robust_rep(reps)
        if rep_val is None:
            continue
        ppgs = league_ppgs.get(lg_name) or []
        avg_ppg = round(sum(ppgs) / len(ppgs), 2) if ppgs else None
        loaded_leagues[lg_name] = {
            "rep": rep_val,
            "club_count": len(reps),
            "tier_source": tier_source,
            "avg_ppg": avg_ppg,
        }
        nat_ctr = league_nats.get(lg_name)
        loaded_league_nation[lg_name] = nat_ctr.most_common(1)[0][0] if nat_ctr else None

    loaded_median_rep = (
        round(statistics.median(v["rep"] for v in loaded_leagues.values()), 1)
        if loaded_leagues
        else None
    )
    return loaded_leagues, loaded_league_nation, loaded_median_rep


def _build_other_league_proxy_context(
    clubs_by_uid: Mapping[int, Any],
    club_reps: Mapping[int, int],
    loaded_leagues: Mapping[str, Mapping[str, Any]],
    loaded_league_nation: Mapping[str, int | None],
) -> tuple[dict[int, float], dict[int, list[int]]]:
    """Precompute nation 12+-club loaded min-rep caps and sorted per-nation club reputations."""
    nat_12plus_min_rep: dict[int, float] = {}
    for lg_name, info in loaded_leagues.items():
        if int(info.get("club_count") or 0) >= 12:
            nid = loaded_league_nation.get(lg_name)
            if nid is not None:
                rep_v = float(info["rep"])
                if nid not in nat_12plus_min_rep or rep_v < nat_12plus_min_rep[nid]:
                    nat_12plus_min_rep[nid] = rep_v

    nat_club_reps: dict[int, list[int]] = defaultdict(list)
    for club in clubs_by_uid.values():
        if _is_women_club(club) or getattr(club, "nation_id", None) is None:
            continue
        rep = club_reps.get(club.uid) or (int(club.reputation) if getattr(club, "reputation", None) else 0)
        if rep > 0:
            nat_club_reps[int(club.nation_id)].append(int(rep))
    for reps in nat_club_reps.values():
        reps.sort(reverse=True)

    return nat_12plus_min_rep, dict(nat_club_reps)


def _resolve_other_proxy(
    club_uid: int | None,
    club_obj: Any,
    club_rep: int | float,
    *,
    season_start_year: int | None,
    hist_club_comp: Mapping[tuple[int, int], int],
    hist_comp_rep: Mapping[tuple[int, int], float],
    loaded_comp_ids: set[int] | frozenset[int],
    comps_by_id: Mapping[int, Any],
    nat_12plus_min_rep: Mapping[int, float],
    nat_club_reps: Mapping[int, list[int]],
) -> tuple[float | None, str, str | None]:
    """Resolve 4-tier league_rep_proxy for unloaded '(Other)' clubs without leaking raw club_rep."""
    c_rep = float(club_rep or 0)
    if club_uid is not None and season_start_year is not None and hist_club_comp:
        for yr in (season_start_year, season_start_year - 1, season_start_year - 2):
            comp_ref = hist_club_comp.get((int(club_uid), yr))
            if comp_ref is None or comp_ref in loaded_comp_ids:
                continue
            rep = hist_comp_rep.get((comp_ref, yr))
            if rep is None and yr == season_start_year:
                rep = hist_comp_rep.get((comp_ref, season_start_year - 1))
            if rep is not None and rep > 0:
                comp_obj = comps_by_id.get(comp_ref)
                comp_name = (getattr(comp_obj, "name", None) or "").strip() if comp_obj is not None else ""
                if comp_name:
                    return float(rep), "hist_comp", comp_name

    nid = int(club_obj.nation_id) if (club_obj is not None and getattr(club_obj, "nation_id", None) is not None) else None
    if nid is not None and nid in nat_12plus_min_rep:
        cap_rep = float(nat_12plus_min_rep[nid]) - 250.0
        if cap_rep > 0:
            proxy = round(min(c_rep, cap_rep), 1) if c_rep > 0 else round(cap_rep, 1)
            return proxy, "loaded_nat_cap", None

    if nid is not None and nid in nat_club_reps and len(nat_club_reps[nid]) >= 2:
        reps_desc = nat_club_reps[nid]
        top18_slice = reps_desc[:18]
        top18_rep, _ = _robust_rep(top18_slice)
        if top18_rep is not None:
            if c_rep <= 0 or c_rep >= top18_slice[-1]:
                return top18_rep, "nat_top", None
            all_rep, _ = _robust_rep(reps_desc)
            if all_rep is not None:
                return round(min(top18_rep, 0.5 * c_rep + 0.5 * all_rep), 1), "nat_lower", None

    if c_rep > 0:
        return round(c_rep, 1), "club_fallback", None
    return None, "none", None


def _mask_untracked_quick_me(
    pool_records: Mapping[str, list[dict[str, Any]]],
    squad_records: list[dict[str, Any]] | None = None,
) -> None:
    """Mask untracked Quick-ME metrics to None for non-loaded clubs (AGENTS.md)."""
    all_tracking_keys = _QUICK_ME_PRIMARY_KEYS + _QUICK_ME_SECONDARY_KEYS
    total_records = sum(len(records) for records in pool_records.values())
    club_outfield_by_uid: dict[str, dict[str, dict[str, Any]]] = defaultdict(dict)
    club_all_records: dict[str, list[tuple[dict[str, Any], bool]]] = defaultdict(list)

    def _mask_all_tracking(rec: dict[str, Any]) -> None:
        rec["tracking_reliable"] = False
        for k in all_tracking_keys:
            rec[k] = None
        for dep_k in _QUICK_ME_DEPENDENT_INPUTS:
            rec[dep_k] = None

    def _propagate_dependents(rec: dict[str, Any]) -> None:
        for dep_k, req_inputs in _QUICK_ME_DEPENDENT_INPUTS.items():
            if any((rk in rec and rec[rk] is None) for rk in req_inputs):
                rec[dep_k] = None

    for group, records in pool_records.items():
        is_gk = group == "GK"
        for r in records:
            tier = r.get("league_tier")
            cuid = str(r.get("club_uid") or "")
            if not cuid or tier in ("loaded", "free_agent"):
                continue
            club_all_records[cuid].append((r, is_gk))
            mins = r.get("minutes")
            if not is_gk and mins is not None and float(mins) >= MIN_MINUTES_DATASET:
                uid_s = str(r.get("uid") or "")
                if uid_s and uid_s not in club_outfield_by_uid[cuid]:
                    club_outfield_by_uid[cuid][uid_s] = r

    if squad_records:
        for sr in squad_records:
            tier = sr.get("league_tier")
            cuid = str(sr.get("club_uid") or "")
            if cuid and tier not in ("loaded", "free_agent"):
                pos_str = str(sr.get("positions") or "")
                sr_groups = _player_groups(tuple(tok for tok in pos_str.split(";") if tok)) if pos_str else ()
                club_all_records[cuid].append((sr, sr_groups == ["GK"] or sr_groups == ("GK",)))

    for cuid, rec_entries in club_all_records.items():
        outfield = list(club_outfield_by_uid.get(cuid, {}).values())
        club_untracked = False
        if (total_records >= 50 and len(outfield) >= 1) or len(outfield) >= 4:
            dist_vals = [float(u["distance_p90"]) for u in outfield if u.get("distance_p90") is not None]
            if dist_vals and statistics.median(dist_vals) < 6.5:
                club_untracked = True

        if club_untracked:
            for r, _ in rec_entries:
                _mask_all_tracking(r)
            continue

        masked_keys: set[str] = set()
        if len(outfield) >= 4:
            for k in all_tracking_keys:
                vals = [float(u[k]) for u in outfield if u.get(k) is not None]
                if vals and max(vals) == 0.0:
                    masked_keys.add(k)

        for r, is_gk in rec_entries:
            dist_val = r.get("distance_p90")
            if total_records >= 50 and dist_val is not None:
                dist_f = float(dist_val)
                if (not is_gk and dist_f < 3.0) or (is_gk and dist_f == 0.0):
                    _mask_all_tracking(r)
                    continue
            if masked_keys:
                r["tracking_reliable"] = False
                for k in masked_keys:
                    r[k] = None
            _propagate_dependents(r)


def _compute_club_squad_context(
    stats_agg: Mapping[int, Mapping[str, float | None]],
    players_by_uid: Mapping[int, Any],
    clubs_by_uid: Mapping[int, Any],
    nations_by_id: Mapping[int, str],
    resolved_leagues: Mapping[int, tuple[str, str]],
    resolved_team_leagues: Mapping[int, tuple[str, str]],
    club_reps: Mapping[int, int],
    team_match_poss: Mapping[int, float],
) -> tuple[dict[str, dict[str, Any]], dict[str, float]]:
    """Aggregate squad totals, estimated possession %, and robust league avg club reputation."""
    squad_totals: dict[str, dict[str, Any]] = {}
    loaded_leagues, _, _ = _compute_loaded_leagues(
        clubs_by_uid, club_reps, resolved_leagues
    )

    for uid, raw in stats_agg.items():
        pl = players_by_uid.get(uid)
        if pl is None:
            continue
        mins = _raw_num(raw, "minutes")
        if mins is None or mins <= 0:
            continue
        parent_club_uid = pl.club_uid
        team_club_uid = getattr(pl, "team_club_uid", None)
        team_id = getattr(pl, "team_id", None)
        team_slot = getattr(pl, "team_slot", None)
        is_own_reserve = (
            team_club_uid is None
            and parent_club_uid is not None
            and team_slot is not None
            and team_slot > 0
        )
        eff_club_uid = team_club_uid if team_club_uid is not None else parent_club_uid
        if eff_club_uid is None:
            continue
        base_str = str(eff_club_uid)
        club_key = f"{base_str}:t{team_slot}" if is_own_reserve else base_str

        club_obj = clubs_by_uid.get(eff_club_uid)
        club_nation = (
            nations_by_id.get(club_obj.nation_id, "")
            if (club_obj and club_obj.nation_id is not None)
            else ""
        )
        if is_own_reserve:
            league = resolved_team_leagues[team_id][0] if (team_id is not None and team_id in resolved_team_leagues) else ""
        elif team_id is not None and team_id in resolved_team_leagues:
            league = resolved_team_leagues[team_id][0]
        elif eff_club_uid in resolved_leagues:
            league = resolved_leagues[eff_club_uid][0]
        else:
            league = f"{club_nation} (Other)" if club_nation else "Other"

        b = squad_totals.setdefault(
            club_key,
            {
                "league": league,
                "team_id": team_id,
                "players": 0,
                "minutes": 0.0,
                "goals": 0.0,
                "goals_valid": True,
                "npxg": 0.0,
                "npxg_valid": True,
                "xa": 0.0,
                "xa_valid": True,
                "passes_cmp": 0.0,
                "passes_valid": True,
                "est_poss_pct": None,
            },
        )
        b["players"] += 1
        b["minutes"] += mins
        g = _raw_num(raw, "goals")
        if g is None:
            b["goals_valid"] = False
        else:
            b["goals"] += g
        npxg = _raw_num(raw, "non_penalty_expected_goals")
        if npxg is None:
            b["npxg_valid"] = False
        elif b["npxg_valid"]:
            b["npxg"] += npxg
        xa = _raw_num(raw, "expected_assists")
        if xa is None:
            b["xa_valid"] = False
        elif b["xa_valid"]:
            b["xa"] += xa
        pcmp = _raw_num(raw, "passes_completed")
        if pcmp is None:
            b["passes_valid"] = False
        elif b["passes_valid"]:
            b["passes_cmp"] += pcmp

    league_passes_per_match: dict[str, list[float]] = defaultdict(list)
    club_passes_per_match: dict[str, float] = {}
    for club_key, b in squad_totals.items():
        if (
            b["players"] >= MIN_CLUB_SQUAD_PLAYERS
            and b["minutes"] >= MIN_CLUB_SQUAD_MINUTES
            and b["passes_valid"]
            and b["passes_cmp"] > 0
            and b["league"]
        ):
            ppm = float(b["passes_cmp"]) / (float(b["minutes"]) / 990.0)
            club_passes_per_match[club_key] = ppm
            league_passes_per_match[b["league"]].append(ppm)

    league_median_ppm: dict[str, float] = {
        lg: statistics.median(vals)
        for lg, vals in league_passes_per_match.items()
        if len(vals) >= MIN_LEAGUE_CLUBS_FOR_POSS
    }

    for club_key, b in squad_totals.items():
        tid = b.get("team_id")
        if tid is not None and tid in team_match_poss:
            b["est_poss_pct"] = team_match_poss[tid]
        elif club_key in club_passes_per_match and b["league"] in league_median_ppm:
            med = league_median_ppm[b["league"]]
            ppm = club_passes_per_match[club_key]
            if med > 0:
                est = 100.0 * (ppm / (ppm + med))
                b["est_poss_pct"] = round(max(30.0, min(70.0, est)), 1)

    league_avg_rep = {
        lg: float(info["rep"])
        for lg, info in loaded_leagues.items()
    }
    return squad_totals, league_avg_rep


def _live_context(players, clubs, stats, tables, team_tables, consistency, possession):
    """Keep dated facts even for players outside the 450-minute league export."""
    images = Counter(str(p.unique_id) for p in players.values() if getattr(p, "unique_id", None))
    keepers = {}
    league_minutes = defaultdict(int)
    for item in stats:
        player = players.get(item.player_uid)
        if not player or not item.minutes or item.club_uid != _player_effective_club_uid(player):
            continue
        if getattr(player, "team_id", None) is not None and getattr(item, "team_id", None) != player.team_id:
            continue
        kind = getattr(item.kind, "value", item.kind)
        if kind == "league":
            league_minutes[item.player_uid] += item.minutes
        if kind == "overall" and getattr(item, "shots_on_target_faced", None) is not None:
            keeper = _compute_metrics({key: getattr(item, key, None) for key in SUM_COUNT_FIELDS})
            keepers[item.player_uid] = {key: keeper[key] for key in
                ("minutes", "saves_p90", "goals_allowed_p90", "sot_faced_p90", "xg_prev_per_sot")}
    result = {}
    for uid, player in players.items():
        image = str(getattr(player, "unique_id", None))
        if images[image] != 1:
            continue
        club = _player_effective_club_uid(player)
        team = getattr(player, "team_id", None)
        table = team_tables.get(team)
        if table is None and not getattr(player, "team_slot", None):
            table = tables.get(club)
        fields = dict(consistency.get(uid, {}))
        if table and table["played"]:
            fields["club_ppg"] = table["ppg"]
            if uid in league_minutes:
                fields["avail_mins_pct"] = round(min(100, league_minutes[uid] / (90 * table["played"]) * 100), 1)
        if team in possession:
            fields["club_est_poss_pct"] = possession[team]
        if uid in keepers:
            fields["keeper"] = keepers[uid]
        club_image = getattr(clubs.get(club), "unique_id", None)
        if fields and club_image:
            result[image] = dict(fields, club_img_id=str(club_image))
    return result


def _load_save_snapshot(
    save_path: Path,
    comp_names: dict[int, str],
    nation_names: dict[int, str],
    *, include_splits: bool = False,
) -> dict[str, Any]:
    with fmsave.open(save_path, competition_names=comp_names or None) as career_save:
        info = career_save.info
        game_date = info.game_date
        game_date_str = game_date.isoformat() if game_date else ""
        season_key = season_key_for_date(game_date)
        season_end_year = season_end_year_for(game_date, season_key)
        season_start_year = season_end_year - 1

        managed_list = list(career_save.managed_clubs())
        managed = managed_list[0] if managed_list else None
        managed_uid = str(managed.club_uid) if managed else ""
        managed_name = managed.club_name if managed else "Unknown Club"
        managed_short = managed.club_short_name if managed else managed_name

        clubs_in_order = list(career_save.clubs())
        clubs_by_uid = {c.uid: c for c in clubs_in_order}
        club_reps = _club_reputation_map(save_path, info, clubs_in_order)
        managed_club_obj = clubs_by_uid.get(managed.club_uid) if managed else None
        managed_nation_id = managed_club_obj.nation_id if managed_club_obj else None
        managed_rep = club_reps.get(managed.club_uid, 0) if managed else 0
        managed_club_img_id = (
            str(
                managed_club_obj.unique_id
                if (managed_club_obj and managed_club_obj.unique_id is not None)
                else managed_uid
            )
            if managed_uid
            else ""
        )

        nations_by_id = {
            n.nation_id: nation_names.get(n.database_id, "")
            for n in career_save.nations()
        }
        comps_by_id = {c.id: c for c in career_save.competitions()}
        rules_fn = getattr(career_save, "competition_rules", None)
        comp_rules: list[Any] = []
        if callable(rules_fn):
            try:
                comp_rules = list(rules_fn())
            except Exception:
                comp_rules = []
        rules_by_cid = _build_comp_rules_map(comp_rules)

        league_tables = list(career_save.league_tables())
        table_club_leagues, table_team_leagues = _resolve_leagues_from_tables(
            league_tables, clubs_by_uid, comps_by_id, rules_by_cid=rules_by_cid
        )
        fixtures_list = list(career_save.fixtures())
        scheduled_club_leagues, scheduled_team_leagues = _resolve_scheduled_leagues(
            fixtures_list, clubs_by_uid, comps_by_id, season_start_year
        )
        resolved_leagues = {**scheduled_club_leagues, **table_club_leagues}
        resolved_team_leagues = {**scheduled_team_leagues, **table_team_leagues}

        resolved_name_ids = set(resolved_leagues.values())
        resolved_by_db_id: dict[str, str] = {}
        resolved_names_no_db: set[str] = set()
        for lg_name, lid_str in resolved_name_ids:
            if not lg_name:
                continue
            if lid_str:
                resolved_by_db_id.setdefault(lid_str, lg_name)
            else:
                resolved_names_no_db.add(lg_name)

        comp_id_to_league: dict[int, str] = {}
        for cid, comp in comps_by_id.items():
            db_id = getattr(comp, "database_id", None)
            if db_id is not None and str(db_id) in resolved_by_db_id:
                comp_id_to_league[int(cid)] = resolved_by_db_id[str(db_id)]
            elif getattr(comp, "name", None) in resolved_names_no_db:
                comp_id_to_league[int(cid)] = str(comp.name)
        for table in league_tables:
            if (
                table.competition_id is not None
                and table.competition_name
                and not _CUP_COMP_RE.search(table.competition_name)
                and not _is_short_state_table(table, rules_by_cid)
            ):
                comp = comps_by_id.get(table.competition_id)
                lid_str = str(comp.database_id) if (comp and comp.database_id is not None) else ""
                if (table.competition_name, lid_str) in resolved_name_ids:
                    comp_id_to_league.setdefault(int(table.competition_id), table.competition_name)

        club_table_ctx, team_table_ctx = _extract_league_table_context(
            league_tables, clubs_by_uid, comp_rules
        )

        women_tables, women_teams = _extract_league_table_context(
            league_tables, clubs_by_uid, comp_rules, women=True
        )
        players_by_uid: dict[int, Any] = {}
        all_players = {pl.uid: pl for pl in career_save.players()}
        for pl in all_players.values():
            team_club_uid = getattr(pl, "team_club_uid", None)
            if _is_women_club(clubs_by_uid.get(pl.club_uid)) or (
                team_club_uid is not None and _is_women_club(clubs_by_uid.get(team_club_uid))
            ):
                continue
            players_by_uid[pl.uid] = pl

        season_stats = list(career_save.player_season_stats())
        history_fn = getattr(career_save, "player_season_history", None)
        if callable(history_fn):
            try:
                season_history = list(history_fn())
            except Exception:
                season_history = []
        else:
            season_history = []
        recovered_pressures = _recover_league_pressures(career_save, info)
        stats_agg = _aggregate_league_stats(
            season_stats,
            season_history,
            players_by_uid,
            clubs_by_uid,
            season_start_year,
            recovered_pressures,
        )
        cont_stats = _aggregate_split_stats(season_stats, clubs_by_uid, "continental")
        intl_stats = _aggregate_split_stats(season_stats, clubs_by_uid, "international")
        hist_club_comp, hist_comp_rep = _compute_hist_comp_context(
            season_history, clubs_by_uid, comps_by_id, club_reps
        )
        career_history = _aggregate_career_history(
            season_history,
            clubs_by_uid,
            season_start_year,
            comps_by_id=comps_by_id,
            hist_comp_rep=hist_comp_rep,
        )

        injuries_fn = getattr(career_save, "injuries", None)
        has_injuries_data = False
        injuries_by_uid: dict[int, dict[str, Any]] = {}
        if callable(injuries_fn):
            try:
                injuries_rows = list(injuries_fn())
                has_injuries_data = True
                injuries_by_uid = _aggregate_injuries(injuries_rows, game_date)
            except Exception:
                has_injuries_data = False
                injuries_by_uid = {}

        match_fn = getattr(career_save, "player_match_stats", None)
        match_consistency: dict[int, dict[str, float | None]] = {}
        if callable(match_fn):
            try:
                match_rows = list(match_fn())
                match_consistency = _aggregate_match_consistency(
                    match_rows, all_players, club_reps, club_table_ctx | women_tables, fixtures_list
                )
            except Exception:
                match_consistency = {}

        team_match_fn = getattr(career_save, "team_match_stats", None)
        team_match_poss: dict[int, float] = {}
        if callable(team_match_fn):
            try:
                team_match_poss = _extract_team_match_possession(team_match_fn())
            except Exception:
                team_match_poss = {}

    return {
        "game_date": game_date,
        "game_date_str": game_date_str,
        "season_key": season_key,
        "season_end_year": season_end_year,
        "season_start_year": season_start_year,
        "managed_uid": managed_uid,
        "managed_name": managed_name,
        "managed_short": managed_short,
        "managed_nation_id": managed_nation_id,
        "managed_rep": managed_rep,
        "managed_club_img_id": managed_club_img_id,
        "manager_name": managed.manager_name if managed else "",
        "clubs_by_uid": clubs_by_uid,
        "club_reps": club_reps,
        "nations_by_id": nations_by_id,
        "comps_by_id": comps_by_id,
        "resolved_leagues": resolved_leagues,
        "resolved_team_leagues": resolved_team_leagues,
        "comp_id_to_league": comp_id_to_league,
        "hist_club_comp": hist_club_comp,
        "hist_comp_rep": hist_comp_rep,
        "club_table_ctx": club_table_ctx,
        "team_table_ctx": team_table_ctx,
        "players_by_uid": players_by_uid,
        "stats_agg": stats_agg,
        "cont_stats": cont_stats,
        "intl_stats": intl_stats,
        "career_history": career_history,
        "has_injuries_data": has_injuries_data,
        "injuries_by_uid": injuries_by_uid,
        "split_sources": (clubs_by_uid, all_players, season_stats) if include_splits else None,
        "live_context": _live_context(all_players, clubs_by_uid, season_stats, club_table_ctx | women_tables,
                                      team_table_ctx | women_teams, match_consistency, team_match_poss),
        "match_consistency": match_consistency,
        "team_match_poss": team_match_poss,
    }


def _build_player_records(
    snapshot: dict[str, Any],
) -> tuple[
    dict[str, list[dict[str, Any]]],
    list[dict[str, Any]],
    list[list[Any]],
    dict[str, dict[str, Any]],
]:
    pool_records: dict[str, list[dict[str, Any]]] = {group: [] for group in POSITION_GROUPS}
    squad_records: list[dict[str, Any]] = []
    club_fields = ("club_uid", "club_img_id", "club", "league")
    club_catalog: dict[str, dict[str, Any]] = {}
    search_rows: list[list[Any]] = []

    game_date = snapshot.get("game_date")
    if isinstance(game_date, datetime):
        game_date_only: date | None = game_date.date()
    elif isinstance(game_date, date):
        game_date_only = game_date
    else:
        game_date_only = None

    clubs_by_uid = snapshot["clubs_by_uid"]
    club_reps = snapshot["club_reps"]
    nations_by_id = snapshot["nations_by_id"]
    comps_by_id = snapshot.get("comps_by_id") or {}
    resolved_leagues = snapshot["resolved_leagues"]
    resolved_team_leagues = snapshot.get("resolved_team_leagues") or {}
    comp_id_to_league = snapshot.get("comp_id_to_league") or {}
    hist_club_comp = snapshot.get("hist_club_comp") or {}
    hist_comp_rep = snapshot.get("hist_comp_rep") or {}
    club_table_ctx = snapshot.get("club_table_ctx") or {}
    team_table_ctx = snapshot.get("team_table_ctx") or {}
    players_by_uid = snapshot["players_by_uid"]
    stats_agg = snapshot["stats_agg"]
    cont_stats = snapshot.get("cont_stats") or {}
    intl_stats = snapshot.get("intl_stats") or {}
    career_history = snapshot.get("career_history") or {}
    has_injuries_data = bool(snapshot.get("has_injuries_data", False))
    injuries_by_uid = snapshot.get("injuries_by_uid") or {}
    match_consistency = snapshot.get("match_consistency") or {}
    team_match_poss = snapshot.get("team_match_poss") or {}
    managed_uid = snapshot["managed_uid"]
    managed_uid_int = int(managed_uid) if str(managed_uid).isdigit() else None
    managed_nation_id = snapshot.get("managed_nation_id")
    current_start_year = snapshot.get("season_start_year")
    if current_start_year is None and snapshot.get("season_end_year"):
        current_start_year = int(snapshot["season_end_year"]) - 1

    squad_totals, _ = _compute_club_squad_context(
        stats_agg,
        players_by_uid,
        clubs_by_uid,
        nations_by_id,
        resolved_leagues,
        resolved_team_leagues,
        club_reps,
        team_match_poss,
    )
    loaded_leagues, loaded_league_nation, loaded_median_rep = _compute_loaded_leagues(
        clubs_by_uid, club_reps, resolved_leagues, club_table_ctx
    )
    loaded_comp_ids: set[int] = {
        int(cid)
        for cid, lg in comp_id_to_league.items()
        if lg in loaded_leagues
    }
    nat_12plus_min_rep, nat_club_reps = _build_other_league_proxy_context(
        clubs_by_uid, club_reps, loaded_leagues, loaded_league_nation
    )
    other_proxy_cache: dict[tuple[int | None, int], tuple[float | None, str, str | None]] = {}

    for uid in dict.fromkeys((*stats_agg, *players_by_uid)):
        pl = players_by_uid.get(uid)
        if pl is None:
            continue
        raw_stats = stats_agg.get(uid)
        groups = _player_groups(pl.natural_positions or ())
        has_scouting_stats = bool(groups and raw_stats and (raw_stats.get("minutes") or 0) >= MIN_MINUTES_DATASET)
        contract = pl.contract
        squad_status = ""
        if contract and contract.squad_status:
            squad_status = str(getattr(contract.squad_status, "label", contract.squad_status))

        parent_club_uid = pl.club_uid
        team_club_uid = getattr(pl, "team_club_uid", None)
        team_id = getattr(pl, "team_id", None)
        team_slot = getattr(pl, "team_slot", None)
        is_own_reserve_team = (
            team_club_uid is None
            and parent_club_uid is not None
            and team_slot is not None
            and team_slot > 0
        )
        effective_club_uid = team_club_uid if team_club_uid is not None else parent_club_uid
        parent_club_uid_str = str(parent_club_uid) if parent_club_uid is not None else ""
        base_club_uid_str = str(effective_club_uid) if effective_club_uid is not None else ""
        club_uid_str = (
            f"{base_club_uid_str}:t{team_slot}" if is_own_reserve_team else base_club_uid_str
        )
        club_obj = clubs_by_uid.get(effective_club_uid) if effective_club_uid is not None else None
        is_managed = bool(managed_uid and managed_uid in (parent_club_uid_str, base_club_uid_str))

        img_id = str(pl.unique_id if pl.unique_id is not None else pl.uid)
        club_img_id = (
            str(
                club_obj.unique_id
                if (club_obj and club_obj.unique_id is not None)
                else base_club_uid_str
            )
            if base_club_uid_str
            else ""
        )
        nation = nations_by_id.get(pl.nation_id, "") if pl.nation_id is not None else ""
        left_foot = int(pl.left_foot) if pl.left_foot is not None else 10
        right_foot = int(pl.right_foot) if pl.right_foot is not None else 10
        foot = (
            "Both"
            if (left_foot >= 15 and right_foot >= 15)
            else ("Left" if left_foot > right_foot else "Right")
        )
        club_nation = (
            nations_by_id.get(club_obj.nation_id, "")
            if (club_obj and club_obj.nation_id is not None)
            else ""
        )

        resolved_reserve_league = ""
        if effective_club_uid is None:
            league, league_id = "Free Agent", ""
        elif is_own_reserve_team:
            if team_id is not None and team_id in resolved_team_leagues:
                league, league_id = resolved_team_leagues[team_id]
                resolved_reserve_league = league
            else:
                tier_label = "Reserves" if team_slot == 1 else "Youth"
                league = f"{club_nation} ({tier_label})" if club_nation else tier_label
                league_id = ""
        elif team_id is not None and team_id in resolved_team_leagues:
            league, league_id = resolved_team_leagues[team_id]
        elif effective_club_uid in resolved_leagues:
            league, league_id = resolved_leagues[effective_club_uid]
        else:
            league = f"{club_nation} (Other)" if club_nation else "Other"
            league_id = ""

        if team_club_uid is not None:
            club_name = (
                (club_obj.short_name if club_obj else None)
                or (club_obj.name if club_obj else None)
                or getattr(pl, "team_club_name", None)
                or pl.club_short_name
                or pl.club_name
                or "Free Agent"
            )
        else:
            base_club_name = (
                pl.club_short_name
                or pl.club_name
                or (club_obj.short_name if club_obj else None)
                or (club_obj.name if club_obj else None)
                or "Free Agent"
            )
            if is_own_reserve_team and base_club_name != "Free Agent":
                suffix = _reserve_team_suffix(int(team_slot), resolved_reserve_league, club_nation)
                club_name = f"{base_club_name} {suffix}"
            else:
                club_name = base_club_name

        if effective_club_uid is None or is_own_reserve_team:
            club_rep = 0
        elif effective_club_uid in club_reps:
            club_rep = club_reps[effective_club_uid]
        elif club_obj and club_obj.reputation is not None:
            club_rep = int(club_obj.reputation)
        elif team_club_uid is None:
            club_rep = pl.club_reputation or 0
        else:
            club_rep = 0

        if effective_club_uid is None:
            league_tier = "free_agent"
            league_avg_rep_val: float | None = None
            league_rep_proxy: float | None = None
            league_rep_source = "none"
            inferred_league: str | None = None
        elif is_own_reserve_team:
            if team_id is not None and team_id in resolved_team_leagues and league in loaded_leagues:
                league_tier = "loaded"
                league_avg_rep_val = float(loaded_leagues[league]["rep"])
                league_rep_proxy = league_avg_rep_val
                league_rep_source = "loaded"
                inferred_league = None
            else:
                league_tier = "reserves"
                league_avg_rep_val = None
                league_rep_proxy = None
                league_rep_source = "none"
                inferred_league = None
        elif league in loaded_leagues:
            league_tier = "loaded"
            league_avg_rep_val = float(loaded_leagues[league]["rep"])
            league_rep_proxy = league_avg_rep_val
            league_rep_source = "loaded"
            inferred_league = None
        else:
            league_tier = "other"
            league_avg_rep_val = None
            cache_key = (int(effective_club_uid), int(club_rep))
            cached_proxy = other_proxy_cache.get(cache_key)
            if cached_proxy is None:
                cached_proxy = _resolve_other_proxy(
                    effective_club_uid,
                    club_obj,
                    club_rep,
                    season_start_year=current_start_year,
                    hist_club_comp=hist_club_comp,
                    hist_comp_rep=hist_comp_rep,
                    loaded_comp_ids=loaded_comp_ids,
                    comps_by_id=comps_by_id,
                    nat_12plus_min_rep=nat_12plus_min_rep,
                    nat_club_reps=nat_club_reps,
                )
                other_proxy_cache[cache_key] = cached_proxy
            league_rep_proxy, league_rep_source, inferred_league = cached_proxy

        # Resolve league table context (prefer team_id match, else senior club_uid)
        table_ctx: dict[str, Any] | None = None
        if team_id is not None and team_id in team_table_ctx:
            table_ctx = team_table_ctx[team_id]
        elif not is_own_reserve_team and effective_club_uid is not None and effective_club_uid in club_table_ctx:
            table_ctx = club_table_ctx[effective_club_uid]

        # Clauses + table triggers (check parent club table too when on loan)
        clause_table_ctx = table_ctx
        if pl.on_loan and parent_club_uid is not None and parent_club_uid in club_table_ctx:
            clause_table_ctx = club_table_ctx[parent_club_uid]
        clause_info = _extract_contract_clauses(contract, clause_table_ctx, pl.transfer_value)

        # Registration, traits, tenure, suspensions
        second_nations = ";".join(
            sorted(
                {
                    nations_by_id[nid]
                    for nid in (getattr(pl, "second_nation_ids", None) or ())
                    if nid in nations_by_id and nations_by_id[nid]
                }
            )
        )
        hg_nation_ids = tuple(getattr(pl, "home_grown_nation_ids", None) or ())
        hg_nations = ";".join(
            sorted(
                {
                    nations_by_id[nid]
                    for nid in hg_nation_ids
                    if nid in nations_by_id and nations_by_id[nid]
                }
            )
        )
        hg_club_uids = tuple(getattr(pl, "home_grown_club_uids", None) or ())
        hg_managed_club = bool(managed_uid_int is not None and managed_uid_int in hg_club_uids)
        hg_managed_nation = bool(managed_nation_id is not None and managed_nation_id in hg_nation_ids)
        traits_str = _extract_player_traits(pl)
        join_date = getattr(pl, "club_join_date", None)
        if isinstance(join_date, datetime):
            join_date = join_date.date()
        join_date_str = join_date.isoformat() if isinstance(join_date, date) else ""
        club_tenure_yrs: float | None = (
            round(max(0.0, (game_date_only - join_date).days / 365.25), 2)
            if (game_date_only is not None and isinstance(join_date, date))
            else None
        )
        suspended = bool(getattr(pl, "suspensions", None))

        # Injury data (strictly None if injuries() not loaded, real 0 if loaded with no records)
        if has_injuries_data:
            inj = injuries_by_uid.get(uid)
            injuries_total: int | None = inj["total"] if inj else 0
            injuries_major: int | None = inj["major"] if inj else 0
            injuries_12m: int | None = inj["last_12m"] if inj else 0
            injuries_match: int | None = inj["in_match"] if inj else 0
            injuries_training: int | None = inj["in_training"] if inj else 0
            last_injury = inj["last_injury"] if inj else ""
            injury_risk = inj["risk"] if inj else "Low"
        else:
            injuries_total = None
            injuries_major = None
            injuries_12m = None
            injuries_match = None
            injuries_training = None
            last_injury = ""
            injury_risk = ""

        # Continental & International splits (None if player has 0 mins in that split)
        c_split = cont_stats.get(uid)
        i_split = intl_stats.get(uid)

        # Match consistency (None if < threshold matches or reader unavailable)
        mc = match_consistency.get(uid) or {}

        base_record: dict[str, Any] = {
            "uid": str(uid),
            "img_id": img_id,
            "name": pl.name,
            "age": pl.age,
            "height_cm": pl.height_cm,
            "nation": nation,
            "second_nations": second_nations,
            "hg_nations": hg_nations,
            "hg_managed_club": hg_managed_club,
            "hg_managed_nation": hg_managed_nation,
            "traits": traits_str,
            "left_foot": left_foot,
            "right_foot": right_foot,
            "foot": foot,
            "positions": ";".join(pl.natural_positions or ()),
            "accomplished": ";".join(pl.accomplished_positions or ()),
            "club_uid": club_uid_str,
            "club_img_id": club_img_id,
            "club": club_name,
            "club_rep": club_rep,
            "league": league,
            "league_id": league_id,
            "club_league_pos": table_ctx["pos"] if table_ctx else None,
            "club_league_size": table_ctx["size"] if table_ctx else None,
            "club_ppg": table_ctx["ppg"] if table_ctx else None,
            "club_gd_p90": table_ctx["gd_p90"] if table_ctx else None,
            "league_avg_rep": league_avg_rep_val,
            "league_tier": league_tier,
            "league_rep_proxy": league_rep_proxy,
            "league_rep_source": league_rep_source,
            "inferred_league": inferred_league,
            "tracking_reliable": True,
            "score_within_lg": None,
            "club_join_date": join_date_str,
            "club_tenure_yrs": club_tenure_yrs,
            "suspended": suspended,
            "on_loan": bool(pl.on_loan),
            "loan_parent": pl.loan_parent_club_name or "",
            "value": pl.transfer_value,
            "value_state": str(getattr(pl.transfer_value_state, "value", pl.transfer_value_state or "")),
            "wage": contract.wage if contract else None,
            "contract_end": contract.end.isoformat() if (contract and contract.end) else "",
            "squad_status": squad_status,
            **clause_info,
            "injuries_total": injuries_total,
            "injuries_major": injuries_major,
            "injuries_12m": injuries_12m,
            "injuries_match": injuries_match,
            "injuries_training": injuries_training,
            "last_injury": last_injury,
            "injury_risk": injury_risk,
            "rating_std": mc.get("rating_std"),
            "big_game_rating": mc.get("big_game_rating"),
            "home_rating": mc.get("home_rating"),
            "away_rating": mc.get("away_rating"),
            "home_away_diff": mc.get("home_away_diff"),
            "cont_minutes": c_split["minutes"] if c_split else None,
            "cont_avg_rating": c_split["avg_rating"] if c_split else None,
            "cont_npxg_xa_p90": c_split["npxg_xa_p90"] if c_split else None,
            "intl_minutes": i_split["minutes"] if i_split else None,
            "intl_avg_rating": i_split["avg_rating"] if i_split else None,
            # Group-level derived fields initialized to None for consistent CSV/JSON schemas.
            "adj_npxg_xa_p90": None,
            "adj_def_actions_p90": None,
            "age_peer_score": None,
            "strength_adj_score": None,
            "proj_league_score": None,
            "proj_league_delta": None,
            "proj_npxg_xa_p90": None,
            "proj_avg_rating": None,
            "value_efficiency": None,
            "wage_efficiency": None,
            # Legacy key kept for client/test schema compatibility.
            "is_hull": is_managed,
        }
        if raw_stats:
            metrics_out = _compute_metrics(raw_stats) if has_scouting_stats else _season_totals(raw_stats)
            base_record.update(metrics_out)

            if has_scouting_stats:
                mins_val = _raw_num(raw_stats, "minutes")
                club_played = table_ctx["played"] if table_ctx else 0
                base_record["avail_mins_pct"] = (
                    round(min(100.0, (mins_val / (club_played * 90.0)) * 100.0), 1)
                    if (mins_val is not None and club_played and club_played > 0)
                    else None
                )

                # Club squad share & PAdj defending
                sq = squad_totals.get(club_uid_str)
                club_gf = table_ctx["gf"] if (table_ctx and table_ctx.get("gf") is not None) else None
                sq_goals = sq["goals"] if (sq and sq["goals_valid"] and sq["players"] >= MIN_CLUB_SQUAD_PLAYERS) else None
                team_goals_den = club_gf if club_gf is not None else sq_goals
                base_record["team_goal_share_pct"] = _safe_pct(_raw_num(raw_stats, "goals"), team_goals_den)
                if sq and sq["players"] >= MIN_CLUB_SQUAD_PLAYERS and sq["minutes"] >= MIN_CLUB_SQUAD_MINUTES:
                    base_record["team_xg_share_pct"] = (
                        _safe_pct(_raw_num(raw_stats, "non_penalty_expected_goals"), sq["npxg"])
                        if sq["npxg_valid"]
                        else None
                    )
                    base_record["team_xa_share_pct"] = (
                        _safe_pct(_raw_num(raw_stats, "expected_assists"), sq["xa"])
                        if sq["xa_valid"]
                        else None
                    )
                else:
                    base_record["team_xg_share_pct"] = None
                    base_record["team_xa_share_pct"] = None

                est_poss = sq.get("est_poss_pct") if sq else None
                base_record["club_est_poss_pct"] = est_poss
                if est_poss is not None and est_poss < 100.0:
                    padj_factor = 50.0 / (100.0 - est_poss)
                    tkl = base_record.get("tackles_cmp_p90")
                    inter = base_record.get("interceptions_p90")
                    d_act = base_record.get("def_actions_p90")
                    base_record["padj_tackles_p90"] = round(float(tkl) * padj_factor, 3) if tkl is not None else None
                    base_record["padj_interceptions_p90"] = (
                        round(float(inter) * padj_factor, 3) if inter is not None else None
                    )
                    base_record["padj_def_actions_p90"] = (
                        round(float(d_act) * padj_factor, 3) if d_act is not None else None
                    )
                else:
                    base_record["padj_tackles_p90"] = None
                    base_record["padj_interceptions_p90"] = None
                    base_record["padj_def_actions_p90"] = None

                # Career history summary & YoY deltas
                prior_seasons = [
                    h for h in (career_history.get(uid) or [])
                    if (h.get("minutes") or 0) >= MIN_MINUTES_DATASET
                ]
                base_record["career_seasons"] = len(prior_seasons) + 1
                prev_season = prior_seasons[-1] if prior_seasons else None
                cur_rat = base_record.get("avg_rating")
                prev_rat = prev_season.get("avg_rating") if prev_season else None
                base_record["yoy_rating_delta"] = (
                    round(float(cur_rat) - float(prev_rat), 2)
                    if (cur_rat is not None and prev_rat is not None and float(cur_rat) > 0 and float(prev_rat) > 0)
                    else None
                )
                cur_gx = base_record.get("npxg_xa_p90")
                prev_gx = prev_season.get("npxg_xa_p90") if prev_season else None
                base_record["yoy_npxg_xa_delta"] = (
                    round(float(cur_gx) - float(prev_gx), 3)
                    if (cur_gx is not None and prev_gx is not None)
                    else None
                )

        if pl.name:
            # Store field names once so searching the full save uses a compact download.
            search_rows.append([base_record.get(field) for field in _SEARCH_FIELDS] + [groups, has_scouting_stats])
        club_catalog.setdefault(club_uid_str, {field: base_record[field] for field in club_fields})

        if not has_scouting_stats:
            continue

        if is_managed:
            squad_records.append(base_record)
        for group in groups:
            pool_records[group].append(dict(base_record))

    for uid, (league, _) in resolved_leagues.items():
        key = str(uid)
        if key in club_catalog:
            continue
        club = clubs_by_uid[uid]
        club_catalog[key] = {
            "club_uid": key,
            "club_img_id": str(club.unique_id) if club.unique_id is not None else key,
            "club": club.short_name or club.name,
            "league": league,
        }

    _mask_untracked_quick_me(pool_records, squad_records)

    managed_league = ""
    if managed_uid_int is not None and managed_uid_int in resolved_leagues:
        cand_lg = resolved_leagues[managed_uid_int][0] or ""
        if cand_lg in loaded_leagues or not loaded_leagues:
            managed_league = cand_lg
    if not managed_league:
        for sr in squad_records:
            lg = sr.get("league") or ""
            if lg and lg in loaded_leagues:
                managed_league = lg
                break
    managed_league_avg_rep = float(loaded_leagues[managed_league]["rep"]) if managed_league in loaded_leagues else None
    league_avg_rep_map = {lg: float(info["rep"]) for lg, info in loaded_leagues.items()}
    current_by_uid: dict[int, dict[str, Any]] = {}
    for recs in pool_records.values():
        for rec in recs:
            uid_s = str(rec.get("uid") or "")
            if uid_s.isdigit():
                current_by_uid.setdefault(int(uid_s), rec)
    for rec in squad_records:
        uid_s = str(rec.get("uid") or "")
        if uid_s.isdigit():
            current_by_uid.setdefault(int(uid_s), rec)

    league_translation = _fit_league_translation_model(
        managed_league=managed_league,
        managed_league_avg_rep=managed_league_avg_rep,
        managed_rep=snapshot.get("managed_rep"),
        career_history=career_history,
        current_by_uid=current_by_uid,
        current_start_year=current_start_year,
        resolved_leagues=resolved_leagues,
        league_avg_rep=league_avg_rep_map,
        players_by_uid=players_by_uid,
        clubs_by_uid=clubs_by_uid,
        club_reps=club_reps,
        loaded_comp_ids=loaded_comp_ids,
        comp_id_to_league=comp_id_to_league,
    )
    snapshot["loaded_leagues"] = loaded_leagues
    snapshot["loaded_median_rep"] = loaded_median_rep
    snapshot["managed_league"] = managed_league
    snapshot["managed_league_avg_rep"] = managed_league_avg_rep
    snapshot["league_translation"] = league_translation

    return pool_records, squad_records, search_rows, club_catalog


def _fit_prior_ridge(
    features: Iterable[Iterable[float]],
    targets: Iterable[float],
    prior_w: Iterable[float],
    prior_diag: Iterable[float],
) -> list[float]:
    """Solve (X^T X + diag(prior_diag)) w = X^T y + diag(prior_diag) * prior_w."""
    pw = [float(v) for v in prior_w]
    pd = [float(v) for v in prior_diag]
    d = len(pw)
    feat_list = [list(row) for row in features]
    targ_list = [float(y) for y in targets]
    if not feat_list or not targ_list:
        return pw

    mat = [[0.0] * (d + 1) for _ in range(d)]
    for i in range(d):
        lam = pd[i]
        mat[i][i] = lam
        mat[i][d] = lam * pw[i]

    for row, y in zip(feat_list, targ_list):
        for i in range(d):
            xi = float(row[i])
            mat[i][d] += xi * y
            for j in range(d):
                mat[i][j] += xi * float(row[j])

    for col in range(d):
        pivot_row = max(range(col, d), key=lambda r: abs(mat[r][col]))
        if abs(mat[pivot_row][col]) < 1e-12:
            return pw
        if pivot_row != col:
            mat[col], mat[pivot_row] = mat[pivot_row], mat[col]
        pivot = mat[col][col]
        for j in range(col, d + 1):
            mat[col][j] /= pivot
        for r in range(d):
            if r == col:
                continue
            factor = mat[r][col]
            if factor == 0.0:
                continue
            for j in range(col, d + 1):
                mat[r][j] -= factor * mat[col][j]

    return [mat[i][d] for i in range(d)]


def _fit_league_translation_model(
    *,
    managed_league: str,
    managed_league_avg_rep: float | None,
    managed_rep: int | float | None,
    career_history: Mapping[int, list[dict[str, Any]]],
    current_by_uid: Mapping[int, Mapping[str, Any]],
    current_start_year: int | None,
    resolved_leagues: Mapping[int, tuple[str, str]],
    league_avg_rep: Mapping[str, float],
    players_by_uid: Mapping[int, Any] | None = None,
    clubs_by_uid: Mapping[int, Any] | None = None,
    club_reps: Mapping[int, int] | None = None,
    loaded_comp_ids: set[int] | frozenset[int] | None = None,
    comp_id_to_league: Mapping[int, str] | None = None,
) -> dict[str, Any]:
    """Fit empirical v2 prior-ridge cross-league translation models from loaded seasons."""

    def _get_club_rep(c_uid: int | None) -> float:
        if c_uid is None:
            return 0.0
        if club_reps and c_uid in club_reps and club_reps[c_uid] > 0:
            return float(club_reps[c_uid])
        if clubs_by_uid and c_uid in clubs_by_uid:
            rep_v = getattr(clubs_by_uid[c_uid], "reputation", None)
            if rep_v and float(rep_v) > 0:
                return float(rep_v)
        return 0.0

    def _resolve_uid_pos(uid: int) -> str | None:
        if players_by_uid and uid in players_by_uid:
            groups = _player_groups(getattr(players_by_uid[uid], "natural_positions", None) or ())
            return groups[0] if groups else None
        cur_r = current_by_uid.get(uid)
        if cur_r is not None:
            pos_val = cur_r.get("pos")
            if pos_val in POSITION_FAMILIES:
                return str(pos_val)
            pos_str = str(cur_r.get("positions") or "")
            if pos_str:
                groups = _player_groups(tuple(tok for tok in pos_str.split(";") if tok))
                if groups:
                    return groups[0]
        return None

    uid_seasons: dict[
        int,
        tuple[str, dict[int, tuple[str, float, float, float, float | None, float | None, Any]]],
    ] = {}
    all_rat_vals: list[float] = []
    all_gx_vals: list[float] = []
    pos_rat_vals: dict[str, list[float]] = defaultdict(list)
    pos_lg_rat_vals: dict[str, dict[str, list[float]]] = defaultdict(lambda: defaultdict(list))
    pos_gx_vals: dict[str, list[float]] = defaultdict(list)
    pos_lg_gx_vals: dict[str, dict[str, list[float]]] = defaultdict(lambda: defaultdict(list))

    comp_map = comp_id_to_league or {}
    all_uids = set(career_history.keys()) | set(current_by_uid.keys())
    for uid in all_uids:
        pos = _resolve_uid_pos(uid)
        if not pos:
            continue
        seasons: dict[int, tuple[str, float, float, float, float | None, float | None, Any]] = {}

        for item in career_history.get(uid, ()):
            yr = item.get("year")
            mins = item.get("minutes")
            c_uid = item.get("club_uid")
            if yr is None or mins is None or float(mins) < MIN_TRANSLATION_MINUTES:
                continue
            tslot = item.get("team_slot", 0)
            if tslot not in (None, 0):
                continue
            comp_ref = item.get("competition_reference")
            lg = ""
            rep: float | None = None
            comp_key: Any = None
            if loaded_comp_ids is not None:
                if comp_ref is None or int(comp_ref) not in loaded_comp_ids:
                    continue
                comp_ref_i = int(comp_ref)
                rep_raw = item.get("competition_rep")
                if rep_raw is None or float(rep_raw) <= 0:
                    continue
                rep = float(rep_raw)
                lg = comp_map.get(comp_ref_i) or str(item.get("competition_name") or "")
                comp_key = comp_ref_i
            else:
                if comp_ref is not None and item.get("competition_rep") is not None:
                    comp_ref_i = int(comp_ref)
                    rep = float(item["competition_rep"])
                    lg = comp_map.get(comp_ref_i) or str(item.get("competition_name") or "")
                    comp_key = comp_ref_i
                elif c_uid is not None:
                    lg_info = resolved_leagues.get(int(c_uid))
                    if lg_info:
                        lg = lg_info[0]
                        rep = league_avg_rep.get(lg)
                        comp_key = lg
            if not lg or rep is None or float(rep) <= 0:
                continue
            cr = _get_club_rep(int(c_uid)) if c_uid is not None else 0.0
            if cr <= 0 and item.get("club_rep") is not None:
                cr = float(item["club_rep"] or 0.0)
            if cr <= 0:
                continue
            rat = item.get("avg_rating")
            rat_f = float(rat) if (rat is not None and float(rat) > 0) else None
            gx = item.get("npxg_xa_p90")
            gx_f = float(gx) if gx is not None else None
            seasons[int(yr)] = (lg, float(rep), float(cr), float(mins), rat_f, gx_f, comp_key)
            if rat_f is not None:
                all_rat_vals.append(rat_f)
                pos_rat_vals[pos].append(rat_f)
                pos_lg_rat_vals[pos][lg].append(rat_f)
            if pos != "GK" and gx_f is not None:
                all_gx_vals.append(gx_f)
                pos_gx_vals[pos].append(gx_f)
                pos_lg_gx_vals[pos][lg].append(gx_f)

        cur = current_by_uid.get(uid)
        if cur is not None and current_start_year is not None:
            cur_mins = cur.get("minutes")
            cur_lg = str(cur.get("league") or "")
            cur_rep = cur.get("league_avg_rep")
            cur_tier = cur.get("league_tier")
            tier_ok = (cur_tier == "loaded") if cur_tier is not None else bool(cur_lg and cur_lg in league_avg_rep)
            cur_cr = float(cur.get("club_rep") or 0.0)
            if (
                tier_ok
                and cur_mins is not None
                and float(cur_mins) >= MIN_TRANSLATION_MINUTES
                and cur_lg
                and cur_rep is not None
                and float(cur_rep) > 0
                and cur_cr > 0
            ):
                cur_rat = cur.get("avg_rating")
                rat_f = float(cur_rat) if (cur_rat is not None and float(cur_rat) > 0) else None
                cur_gx = cur.get("npxg_xa_p90")
                gx_f = float(cur_gx) if cur_gx is not None else None
                cur_comp_key = next(
                    (cid for cid, lname in comp_map.items() if lname == cur_lg),
                    cur_lg,
                )
                seasons[int(current_start_year)] = (
                    cur_lg,
                    float(cur_rep),
                    cur_cr,
                    float(cur_mins),
                    rat_f,
                    gx_f,
                    cur_comp_key,
                )
                if rat_f is not None:
                    all_rat_vals.append(rat_f)
                    pos_rat_vals[pos].append(rat_f)
                    pos_lg_rat_vals[pos][cur_lg].append(rat_f)
                if pos != "GK" and gx_f is not None:
                    all_gx_vals.append(gx_f)
                    pos_gx_vals[pos].append(gx_f)
                    pos_lg_gx_vals[pos][cur_lg].append(gx_f)

        if len(seasons) >= 2:
            uid_seasons[uid] = (pos, seasons)

    global_mu_rat = (sum(all_rat_vals) / len(all_rat_vals)) if all_rat_vals else DEFAULT_HIST_MU_RAT
    pos_means_rat: dict[str, float] = {}
    lg_pos_means_rat: dict[str, dict[str, float]] = {}
    for p in POSITION_GROUPS:
        vals = pos_rat_vals.get(p) or []
        pos_mu = (sum(vals) / len(vals)) if vals else global_mu_rat
        pos_means_rat[p] = round(pos_mu, 3)
        lg_map_rat: dict[str, float] = {}
        for lg, lvals in (pos_lg_rat_vals.get(p) or {}).items():
            n_l = len(lvals)
            m_l = sum(lvals) / n_l
            lg_map_rat[lg] = round((n_l * m_l + 5.0 * pos_mu) / (n_l + 5.0), 3)
        lg_pos_means_rat[p] = lg_map_rat

    global_mu_gx = (sum(all_gx_vals) / len(all_gx_vals)) if all_gx_vals else DEFAULT_HIST_MU_GX
    pos_means_gx: dict[str, float] = {}
    lg_pos_means_gx: dict[str, dict[str, float]] = {}
    for p in POSITION_GROUPS:
        if p == "GK":
            continue
        vals = pos_gx_vals.get(p) or []
        pos_mu = (sum(vals) / len(vals)) if vals else global_mu_gx
        pos_means_gx[p] = round(pos_mu, 4)
        lg_map_gx: dict[str, float] = {}
        for lg, lvals in (pos_lg_gx_vals.get(p) or {}).items():
            n_l = len(lvals)
            m_l = sum(lvals) / n_l
            lg_map_gx[lg] = round((n_l * m_l + 5.0 * pos_mu) / (n_l + 5.0), 4)
        lg_pos_means_gx[p] = lg_map_gx

    rating_features: list[tuple[float, ...]] = []
    rating_targets: list[float] = []
    gx_features: list[tuple[float, ...]] = []
    gx_targets: list[float] = []
    transfer_count = 0

    for uid, (pos, seasons) in uid_seasons.items():
        ordered_years = sorted(seasons)
        for y1, y2 in zip(ordered_years, ordered_years[1:]):
            if not (1 <= (y2 - y1) <= 2):
                continue
            lg1, rep1, cr1, m1, rat1, gx1, comp1 = seasons[y1]
            lg2, rep2, cr2, _m2, rat2, gx2, comp2 = seasons[y2]
            if lg1 == lg2 or comp1 == comp2 or abs(rep2 - rep1) < MIN_TRANSLATION_REP_GAP:
                continue
            if cr1 <= 0 or cr2 <= 0:
                continue
            transfer_count += 1
            dk = _clamp((rep2 - rep1) / 1000.0, -MAX_TRANSLATION_STEP_K, MAX_TRANSLATION_STEP_K)
            c1 = _clamp((cr1 - rep1) / 1000.0, -2.5, 2.5)
            c2 = _clamp((cr2 - rep2) / 1000.0, -2.5, 2.5)
            wm = m1 / (m1 + SHRINKAGE_PRIOR_MINUTES)

            if rat1 is not None and rat2 is not None and rat1 > 0 and rat2 > 0:
                mu1_r = lg_pos_means_rat.get(pos, {}).get(lg1, pos_means_rat.get(pos, DEFAULT_HIST_MU_RAT))
                mu2_r = lg_pos_means_rat.get(pos, {}).get(lg2, pos_means_rat.get(pos, DEFAULT_HIST_MU_RAT))
                rating_features.append((1.0, (rat1 - mu1_r) * wm, dk, c1, c2))
                rating_targets.append(rat2 - mu2_r)

            if pos != "GK" and gx1 is not None and gx2 is not None and gx1 > 0 and gx2 > 0:
                mu1_g = lg_pos_means_gx.get(pos, {}).get(lg1, pos_means_gx.get(pos, DEFAULT_HIST_MU_GX))
                mu2_g = lg_pos_means_gx.get(pos, {}).get(lg2, pos_means_gx.get(pos, DEFAULT_HIST_MU_GX))
                lx1 = math.log((gx1 + DEFAULT_GX_EPS) / (mu1_g + DEFAULT_GX_EPS))
                lx2 = math.log((gx2 + DEFAULT_GX_EPS) / (mu2_g + DEFAULT_GX_EPS))
                gx_features.append((1.0, lx1 * wm, dk, c1, c2))
                gx_targets.append(lx2)

    w_rat = _fit_prior_ridge(rating_features, rating_targets, DEFAULT_RATING_PRIOR_W, DEFAULT_RATING_PRIOR_DIAG)
    w_gx = _fit_prior_ridge(gx_features, gx_targets, DEFAULT_GX_PRIOR_W, DEFAULT_GX_PRIOR_DIAG)

    target_rep: float | None = None
    if managed_league_avg_rep is not None and float(managed_league_avg_rep) > 0:
        target_rep = float(managed_league_avg_rep)
    elif managed_rep is not None and float(managed_rep) > 0:
        target_rep = float(managed_rep)

    score_model = {
        "b0": float(DEFAULT_SCORE_MODEL["b0"]),
        "b_s": float(DEFAULT_SCORE_MODEL["b_s"]),
        "dk_by_fam": dict(DEFAULT_SCORE_MODEL["dk_by_fam"]),
        "b_c1": float(DEFAULT_SCORE_MODEL["b_c1"]),
        "b_c2": float(DEFAULT_SCORE_MODEL["b_c2"]),
        "mins_prior": float(DEFAULT_SCORE_MODEL["mins_prior"]),
    }

    return {
        "model_version": 2,
        "target_league": managed_league or "",
        "target_rep": round(target_rep, 1) if target_rep is not None else None,
        "sample_transfers": transfer_count,
        "rating_transfers": len(rating_features),
        "output_transfers": len(gx_features),
        "score_model": score_model,
        "rating_model": {
            "b0": round(_clamp(w_rat[0], -0.05, 0.05), 4),
            "b_s": round(_clamp(w_rat[1], 0.20, 0.75), 4),
            "b_dk": round(_clamp(w_rat[2], -0.15, 0.0), 4),
            "b_c1": round(_clamp(w_rat[3], -0.05, 0.05), 4),
            "b_c2": round(_clamp(w_rat[4], 0.0, 0.12), 4),
            "mins_prior": SHRINKAGE_PRIOR_MINUTES,
            "pos_means": pos_means_rat,
            "lg_pos_means": lg_pos_means_rat,
        },
        "gx_model": {
            "eps": DEFAULT_GX_EPS,
            "b0": round(_clamp(w_gx[0], -0.08, 0.08), 4),
            "b_s": round(_clamp(w_gx[1], 0.25, 0.85), 4),
            "b_dk": round(_clamp(w_gx[2], -0.25, 0.0), 4),
            "b_c1": round(_clamp(w_gx[3], -0.15, 0.05), 4),
            "b_c2": round(_clamp(w_gx[4], 0.0, 0.20), 4),
            "mins_prior": SHRINKAGE_PRIOR_MINUTES,
            "pos_means": pos_means_gx,
            "lg_pos_means": lg_pos_means_gx,
        },
    }


def _translation_anchors(records, baseline):
    # Position score_overall (mu, sd) anchors for universal z2 translation
    anchor_rows = [
        r for r in records
        if r.get("league_tier") == "loaded"
        and int(r.get("minutes") or 0) >= MIN_TRANSLATION_MINUTES
        and r.get("score_overall") is not None
    ]
    if len(anchor_rows) < 10:
        anchor_rows = [r for r in baseline if r.get("score_overall") is not None]
    if anchor_rows:
        pool_scores = [float(r["score_overall"]) for r in anchor_rows]
        mu_pool = sum(pool_scores) / len(pool_scores)
        var_pool = sum((s - mu_pool) ** 2 for s in pool_scores) / len(pool_scores)
        sd_pool = max(1.0, math.sqrt(var_pool))
    else:
        mu_pool, sd_pool = 50.0, 12.0

    by_lg_scores: dict[str, list[float]] = defaultdict(list)
    for r in anchor_rows:
        if r.get("league_tier") == "loaded" and r.get("league"):
            by_lg_scores[str(r["league"])].append(float(r["score_overall"]))
    other_scores = [
        float(r["score_overall"])
        for r in records
        if r.get("league_tier") == "other"
        and int(r.get("minutes") or 0) >= MIN_TRANSLATION_MINUTES
        and r.get("score_overall") is not None
    ]

    lg_anchors: dict[str, tuple[float, float]] = {}
    for lg_name, scs in by_lg_scores.items():
        n_l = len(scs)
        if n_l >= 3:
            mean_l = sum(scs) / n_l
            var_l = sum((s - mean_l) ** 2 for s in scs) / n_l
            mu_l = (n_l * mean_l + 5.0 * mu_pool) / (n_l + 5.0)
            sd_l = max(1.0, math.sqrt((n_l * var_l + 5.0 * (sd_pool ** 2)) / (n_l + 5.0)))
            lg_anchors[lg_name] = (mu_l, sd_l)

    if len(other_scores) >= 3:
        n_o = len(other_scores)
        mean_o = sum(other_scores) / n_o
        var_o = sum((s - mean_o) ** 2 for s in other_scores) / n_o
        mu_oth = (n_o * mean_o + 10.0 * mu_pool) / (n_o + 10.0)
        sd_oth = max(1.0, math.sqrt((n_o * var_o + 10.0 * (sd_pool ** 2)) / (n_o + 10.0)))
        other_anchor = (mu_oth, sd_oth)
    else:
        other_anchor = (mu_pool, sd_pool)

    return {
        "pool": (mu_pool, sd_pool),
        "by_league": lg_anchors,
        "other": other_anchor,
    }


def _project_record_to_league(
    r: dict[str, Any],
    league_translation: Mapping[str, Any] | None,
    *,
    pos_group: str | None = None,
    score_anchors: Mapping[str, Any] | None = None,
    target_club_rep: int | float | None = None,
) -> None:
    """Populate v2 proj_league_* fields projecting player output to target league."""
    if not league_translation:
        r["proj_league_score"] = None
        r["proj_league_delta"] = None
        r["proj_npxg_xa_p90"] = None
        r["proj_avg_rating"] = None
        return

    target_rep = league_translation.get("target_rep")
    target_league = str(league_translation.get("target_league") or "")
    origin_rep = (
        r.get("league_avg_rep")
        if r.get("league_avg_rep") is not None
        else r.get("league_rep_proxy")
    )

    if target_rep is None or float(target_rep) <= 0 or origin_rep is None or float(origin_rep) <= 0:
        r["proj_league_score"] = None
        r["proj_league_delta"] = None
        r["proj_npxg_xa_p90"] = None
        r["proj_avg_rating"] = None
        return

    tier = r.get("league_tier")
    is_loaded = (tier == "loaded") or (tier is None and r.get("league_avg_rep") is not None)

    if is_loaded and target_league and r.get("league") == target_league:
        sc = r.get("score_overall")
        gx = r.get("npxg_xa_p90")
        rat = r.get("avg_rating")
        r["proj_league_score"] = round(float(sc), 1) if sc is not None else None
        r["proj_league_delta"] = 0.0 if sc is not None else None
        r["proj_npxg_xa_p90"] = round(float(gx), 3) if gx is not None else None
        r["proj_avg_rating"] = round(float(rat), 2) if rat is not None else None
        return

    pos = pos_group
    if not pos:
        pos_str = str(r.get("positions") or "")
        if pos_str:
            groups = _player_groups(tuple(tok for tok in pos_str.split(";") if tok))
            if groups:
                pos = groups[0]
    if not pos or pos not in POSITION_FAMILIES:
        pos = "CM"
    fam = POSITION_FAMILIES[pos]

    mins_raw = r.get("minutes")
    mins = float(mins_raw) if mins_raw is not None else 900.0
    dk = _clamp((float(target_rep) - float(origin_rep)) / 1000.0, -MAX_TRANSLATION_STEP_K, MAX_TRANSLATION_STEP_K)
    c_rep = r.get("club_rep")
    c1 = (
        _clamp((float(c_rep) - float(origin_rep)) / 1000.0, -2.5, 2.5)
        if (c_rep is not None and float(c_rep) > 0)
        else 0.0
    )
    t_club_rep = target_club_rep if target_club_rep is not None else league_translation.get("target_club_rep")
    c2 = (
        _clamp((float(t_club_rep) - float(target_rep)) / 1000.0, -2.5, 2.5)
        if (t_club_rep is not None and float(t_club_rep) > 0)
        else 0.0
    )

    score_model = league_translation.get("score_model") or DEFAULT_SCORE_MODEL
    mins_prior_s = float(score_model.get("mins_prior") or SHRINKAGE_PRIOR_MINUTES)
    wm_s = (mins / (mins + mins_prior_s)) if mins > 0 else 0.0
    sc = r.get("score_overall")
    if sc is not None:
        anchors = score_anchors or {}
        mu_pool, sd_pool = anchors.get("pool", (50.0, 12.0))
        by_lg = anchors.get("by_league") or {}
        if is_loaded:
            mu1, sd1 = by_lg.get(str(r.get("league") or ""), (mu_pool, sd_pool))
        elif tier == "other":
            mu1, sd1 = anchors.get("other", (mu_pool, sd_pool))
        else:
            mu1, sd1 = (mu_pool, sd_pool)
        mu2, sd2 = by_lg.get(target_league, (mu_pool, sd_pool))
        z1 = (float(sc) - float(mu1)) / max(float(sd1), 1.0)
        b0_s = float(score_model.get("b0", DEFAULT_SCORE_MODEL["b0"]))
        bs_s = float(score_model.get("b_s", DEFAULT_SCORE_MODEL["b_s"]))
        dk_map = score_model.get("dk_by_fam") or DEFAULT_SCORE_MODEL["dk_by_fam"]
        bdk_s = float(dk_map.get(fam, -0.03))
        bc1_s = float(score_model.get("b_c1", DEFAULT_SCORE_MODEL["b_c1"]))
        bc2_s = float(score_model.get("b_c2", DEFAULT_SCORE_MODEL["b_c2"]))
        z2_hat = b0_s + bs_s * z1 * wm_s + bdk_s * dk + bc1_s * c1 + bc2_s * c2
        proj_sc = _clamp(float(mu2) + max(float(sd2), 1.0) * z2_hat, 0.0, 100.0)
        r["proj_league_score"] = round(proj_sc, 1)
        r["proj_league_delta"] = round(r["proj_league_score"] - float(sc), 1)
    else:
        r["proj_league_score"] = None
        r["proj_league_delta"] = None

    rat = r.get("avg_rating")
    if rat is not None:
        rm = league_translation.get("rating_model") or {}
        rm_pos_means = rm.get("pos_means") or {}
        rm_lg_means = (rm.get("lg_pos_means") or {}).get(pos) or {}
        pos_mu_r = float(rm_pos_means.get(pos, DEFAULT_HIST_MU_RAT))
        mu1_r = float(rm_lg_means.get(str(r.get("league") or ""), pos_mu_r)) if is_loaded else pos_mu_r
        mu2_r = float(rm_lg_means.get(target_league, pos_mu_r))
        mins_prior_r = float(rm.get("mins_prior") or SHRINKAGE_PRIOR_MINUTES)
        wm_r = (mins / (mins + mins_prior_r)) if mins > 0 else 0.0
        b0_r = float(rm.get("b0", DEFAULT_RATING_PRIOR_W[0]))
        bs_r = float(rm.get("b_s", DEFAULT_RATING_PRIOR_W[1]))
        bdk_r = float(rm.get("b_dk", DEFAULT_RATING_PRIOR_W[2]))
        bc1_r = float(rm.get("b_c1", DEFAULT_RATING_PRIOR_W[3]))
        bc2_r = float(rm.get("b_c2", DEFAULT_RATING_PRIOR_W[4]))
        pred_r = mu2_r + b0_r + bs_r * (float(rat) - mu1_r) * wm_r + bdk_r * dk + bc1_r * c1 + bc2_r * c2
        r["proj_avg_rating"] = round(_clamp(pred_r, 5.0, 9.5), 2)
    else:
        r["proj_avg_rating"] = None

    gx = r.get("npxg_xa_p90")
    if gx is None:
        r["proj_npxg_xa_p90"] = None
    elif float(gx) == 0.0:
        r["proj_npxg_xa_p90"] = 0.0
    elif pos == "GK":
        r["proj_npxg_xa_p90"] = round(float(gx), 3)
    else:
        gm = league_translation.get("gx_model") or {}
        eps = float(gm.get("eps") or DEFAULT_GX_EPS)
        gm_pos_means = gm.get("pos_means") or {}
        gm_lg_means = (gm.get("lg_pos_means") or {}).get(pos) or {}
        pos_mu_g = float(gm_pos_means.get(pos, DEFAULT_HIST_MU_GX))
        mu1_g = float(gm_lg_means.get(str(r.get("league") or ""), pos_mu_g)) if is_loaded else pos_mu_g
        mu2_g = float(gm_lg_means.get(target_league, pos_mu_g))
        mins_prior_g = float(gm.get("mins_prior") or SHRINKAGE_PRIOR_MINUTES)
        wm_g = (mins / (mins + mins_prior_g)) if mins > 0 else 0.0
        b0_g = float(gm.get("b0", DEFAULT_GX_PRIOR_W[0]))
        bs_g = float(gm.get("b_s", DEFAULT_GX_PRIOR_W[1]))
        bdk_g = float(gm.get("b_dk", DEFAULT_GX_PRIOR_W[2]))
        bc1_g = float(gm.get("b_c1", DEFAULT_GX_PRIOR_W[3]))
        bc2_g = float(gm.get("b_c2", DEFAULT_GX_PRIOR_W[4]))
        lx1 = math.log((float(gx) + eps) / (mu1_g + eps))
        lx2 = b0_g + bs_g * lx1 * wm_g + bdk_g * dk + bc1_g * c1 + bc2_g * c2
        proj_gx = (mu2_g + eps) * math.exp(_clamp(lx2, -3.0, 3.0)) - eps
        r["proj_npxg_xa_p90"] = round(max(0.0, proj_gx), 3)


def _fit_ridge_ols(
    features: list[tuple[float, ...]],
    targets: list[float],
    ridge: float = 1e-4,
) -> tuple[float, list[float]] | None:
    """Fit small multi-feature ridge linear regression y = intercept + dot(w, x)."""
    n = len(features)
    if n < MIN_VALUE_REGRESSION_PEERS or not features:
        return None
    d = len(features[0])
    # Center features & targets for numerical stability
    x_means = [sum(row[j] for row in features) / n for j in range(d)]
    y_mean = sum(targets) / n

    # Build normal equations (X^T X + ridge * I) w = X^T y
    mat = [[0.0] * (d + 1) for _ in range(d)]
    for row, y in zip(features, targets):
        dy = y - y_mean
        dx = [row[j] - x_means[j] for j in range(d)]
        for i in range(d):
            mat[i][d] += dx[i] * dy
            for j in range(d):
                mat[i][j] += dx[i] * dx[j]
    if mat[0][0] <= 1e-9:
        return None
    for i in range(d):
        mat[i][i] += ridge

    # Gaussian elimination with partial pivoting
    for col in range(d):
        pivot_row = max(range(col, d), key=lambda r: abs(mat[r][col]))
        if abs(mat[pivot_row][col]) < 1e-12:
            return None
        if pivot_row != col:
            mat[col], mat[pivot_row] = mat[pivot_row], mat[col]
        pivot = mat[col][col]
        for j in range(col, d + 1):
            mat[col][j] /= pivot
        for r in range(d):
            if r == col:
                continue
            factor = mat[r][col]
            if factor == 0.0:
                continue
            for j in range(col, d + 1):
                mat[r][j] -= factor * mat[col][j]

    weights = [mat[i][d] for i in range(d)]
    intercept = y_mean - sum(weights[j] * x_means[j] for j in range(d))
    return intercept, weights


def adjusted_rate(raw, prior, minutes):
    if raw is None or prior is None or not minutes or minutes <= 0:
        return None
    return round((raw * minutes + prior * SHRINKAGE_PRIOR_MINUTES) / (minutes + SHRINKAGE_PRIOR_MINUTES), 3)


def _within_league_scores(records, metric_defs):
    # Within-league role-score percentiles for loaded leagues
    loaded_by_lg: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for r in records:
        if r.get("league_tier") == "loaded" and r.get("league"):
            loaded_by_lg[str(r["league"])].append(r)
    for lg_recs in loaded_by_lg.values():
        lg_900 = [x for x in lg_recs if int(x.get("minutes") or 0) >= MIN_MINUTES_BASELINE]
        lg_450 = [x for x in lg_recs if int(x.get("minutes") or 0) >= MIN_MINUTES_DATASET]
        lg_base = lg_900 if len(lg_900) >= 15 else lg_450
        if len(lg_base) < 5:
            continue
        lg_sorted_dist = {
            key: sorted(float(x[key]) for x in lg_base if x.get(key) is not None)
            for key, _, _ in metric_defs
        }
        for r in lg_recs:
            lg_pcts = [
                _percentile_score(lg_sorted_dist[key], float(r[key]), higher)
                for key, _, higher in metric_defs
                if r.get(key) is not None and lg_sorted_dist[key]
            ]
            r["score_within_lg"] = round(sum(lg_pcts) / len(lg_pcts), 1) if lg_pcts else None


def _age_peer_scores(records):
    # Age-peer score: percentile of score_overall within similar-age peers in this position
    age_scores: list[tuple[int, float]] = [
        (int(r["age"]), float(r["score_overall"]))
        for r in records
        if r.get("age") is not None and r.get("score_overall") is not None
    ]
    age_bucket_cache: dict[int, list[float]] = {}

    for r in records:
        sc, age = r.get("score_overall"), r.get("age")
        if sc is not None and age is not None:
            age_int = int(age)
            bucket_key = 21 if age_int <= 21 else age_int
            if bucket_key not in age_bucket_cache:
                if age_int <= 21:
                    peers = sorted(s for a, s in age_scores if a <= 21)
                else:
                    peers = sorted(s for a, s in age_scores if abs(a - age_int) <= 1)
                age_bucket_cache[bucket_key] = peers
            peers = age_bucket_cache[bucket_key]
            r["age_peer_score"] = (
                _percentile_score(peers, float(sc), True) if len(peers) >= MIN_AGE_PEERS else None
            )
        else:
            r["age_peer_score"] = None


def _strength_score(r, sc, eff_rep, anchor_rep):
    if sc is not None and eff_rep is not None and float(eff_rep) > 0 and anchor_rep is not None:
        ppg = r.get("club_ppg")
        ppg_adj = 0.0
        if ppg is not None:
            ppg_f = float(ppg)
            if ppg_f < 1.35:
                ppg_adj = min(4.0, (1.35 - ppg_f) * 4.0)
            elif ppg_f > 2.1:
                ppg_adj = max(-3.0, (2.1 - ppg_f) * 3.0)
        c_rep_val = r.get("club_rep")
        c_rel = (
            _clamp((float(c_rep_val) - float(eff_rep)) / 1000.0, -2.5, 2.5)
            if (c_rep_val is not None and float(c_rep_val) > 0)
            else 0.0
        )
        lg_adj = _clamp(((float(eff_rep) - anchor_rep) / 1000.0) * 3.5, -10.0, 10.0)
        club_adj = _clamp(1.5 * c_rel + ppg_adj, -3.0, 4.0)
        return round(_clamp(float(sc) + lg_adj + club_adj, 0.0, 100.0), 1)
    else:
        return None


def _score_groups(
    pool_records: dict[str, list[dict[str, Any]]],
    squad_records: list[dict[str, Any]] | None = None,
    *,
    league_translation: Mapping[str, Any] | None = None,
    loaded_median_rep: float | None = None,
    target_club_rep: int | float | None = None,
) -> dict[str, list[dict[str, Any]]]:
    """Compute per-group percentiles, role scores, Bayesian shrinkage, age-peer, strength & value scores."""
    baselines: dict[str, list[dict[str, Any]]] = {}
    squad_updates: dict[str, dict[str, Any]] = {}

    for group, records in pool_records.items():
        baseline = [r for r in records if int(r.get("minutes") or 0) >= MIN_MINUTES_BASELINE]
        if len(baseline) < 20:
            baseline = records
        loaded_baseline = [r for r in baseline if r.get("league_tier") == "loaded"]
        if len(loaded_baseline) >= 20:
            baseline = loaded_baseline
        baselines[group] = baseline

        metric_defs = POSITION_METRICS[group]
        default_keys = {key for key, _, _ in metric_defs}
        extra_role_keys: list[str] = sorted(
            {
                k
                for role_keys in ROLE_PROFILES[group].values()
                for k in role_keys
                if k not in default_keys
            }
        )

        # Baseline priors for Bayesian shrinkage (computed before extra role percentiles so adj_* can be scored!)
        prior_means: dict[str, float | None] = {}
        for src_key in ("npxg_xa_p90", "def_actions_p90"):
            vals = [float(r[src_key]) for r in baseline if r.get(src_key) is not None]
            prior_means[src_key] = (sum(vals) / len(vals)) if vals else None

        for r in records:
            mins_val = r.get("minutes")
            for dst_key, src_key in (("adj_npxg_xa_p90", "npxg_xa_p90"), ("adj_def_actions_p90", "def_actions_p90")):
                raw_v = r.get(src_key)
                prior = prior_means.get(src_key)
                r[dst_key] = adjusted_rate(raw_v, prior, mins_val)

        sorted_dist: dict[str, list[float]] = {
            key: sorted(float(r[key]) for r in baseline if r.get(key) is not None)
            for key, _, _ in metric_defs
        }
        extra_dist: dict[str, list[float]] = {
            key: sorted(float(r[key]) for r in baseline if r.get(key) is not None)
            for key in extra_role_keys
        }

        for r in records:
            pcts: dict[str, int | None] = {}
            for key, _, higher in metric_defs:
                val = r.get(key)
                if val is None or not sorted_dist[key]:
                    pct: int | None = None
                    r[f"pct_{key}"] = None
                else:
                    pct = _percentile_score(sorted_dist[key], float(val), higher)
                    r[f"pct_{key}"] = pct
                pcts[key] = pct

            role_pcts: dict[str, int | None] = dict(pcts)
            for key in extra_role_keys:
                val = r.get(key)
                dist = extra_dist[key]
                if val is None or not dist:
                    role_pcts[key] = None
                else:
                    higher = ALL_METRICS_DIRECTION.get(key, True)
                    role_pcts[key] = _percentile_score(dist, float(val), higher)

            for role_name, role_keys in ROLE_PROFILES[group].items():
                slug = role_name.lower().replace(" ", "_").replace("-", "_")
                avail = [role_pcts[k] for k in role_keys if role_pcts.get(k) is not None]
                r[f"score_{slug}"] = round(sum(avail) / len(avail), 1) if avail else None
            avail_all = [p for p in pcts.values() if p is not None]
            r["score_overall"] = round(sum(avail_all) / len(avail_all), 1) if avail_all else None
            r["score_within_lg"] = None

        _within_league_scores(records, metric_defs)

        group_anchors = _translation_anchors(records, baseline)

        # Median reputation for strength-adjusted score and regression defaults
        rep_vals = [
            float(r.get("league_avg_rep") if r.get("league_avg_rep") is not None else r.get("league_rep_proxy"))
            for r in baseline
            if (r.get("league_avg_rep") is not None and float(r.get("league_avg_rep")) > 0)
            or (r.get("league_rep_proxy") is not None and float(r.get("league_rep_proxy")) > 0)
        ]
        if not rep_vals:
            rep_vals = [
                float(r.get("club_rep"))
                for r in baseline
                if r.get("league_tier") is None and (r.get("club_rep") or 0) > 0
            ]
        median_rep: float | None = statistics.median(rep_vals) if rep_vals else None
        anchor_rep: float | None = (
            float(loaded_median_rep)
            if (loaded_median_rep is not None and float(loaded_median_rep) > 0)
            else median_rep
        )
        age_vals = [float(r["age"]) for r in baseline if r.get("age") is not None]
        mean_age = (sum(age_vals) / len(age_vals)) if age_vals else 24.0

        _age_peer_scores(records)

        # Multi-factor Market Inefficiency: OLS residual of score_overall vs (log10(cost), age, league_rep)
        val_feats: list[tuple[float, ...]] = []
        val_targets: list[float] = []
        wage_feats: list[tuple[float, ...]] = []
        wage_targets: list[float] = []
        default_rep = anchor_rep if anchor_rep is not None else 5500.0
        for r in baseline:
            sc = r.get("score_overall")
            if sc is None:
                continue
            r_age = float(r["age"]) if r.get("age") is not None else mean_age
            r_rep_raw = (
                r.get("league_avg_rep")
                if r.get("league_avg_rep") is not None
                else (r.get("league_rep_proxy") if r.get("league_rep_proxy") is not None else default_rep)
            )
            r_rep_scaled = float(r_rep_raw) / 1000.0
            val = r.get("value")
            if val is not None and float(val) > 0:
                val_feats.append((math.log10(max(float(val), 50_000.0)), r_age, r_rep_scaled))
                val_targets.append(float(sc))
            wage = r.get("wage")
            if wage is not None and float(wage) > 0:
                wage_feats.append((math.log10(max(float(wage), 500.0)), r_age, r_rep_scaled))
                wage_targets.append(float(sc))

        val_model = _fit_ridge_ols(val_feats, val_targets)
        wage_model = _fit_ridge_ols(wage_feats, wage_targets)

        for r in records:
            sc = r.get("score_overall")
            age = r.get("age")
            # Re-anchored strength-adjusted score (league tier/proxy + club relative strength + PPG)
            eff_rep = (
                r.get("league_avg_rep")
                if r.get("league_avg_rep") is not None
                else r.get("league_rep_proxy")
            )
            r["strength_adj_score"] = _strength_score(r, sc, eff_rep, anchor_rep)

            r_age = float(age) if age is not None else mean_age
            r_rep_scaled = float(eff_rep if (eff_rep is not None and float(eff_rep) > 0) else default_rep) / 1000.0

            val = r.get("value")
            if sc is not None and val is not None and float(val) > 0 and val_model is not None:
                v_int, v_w = val_model
                expected = v_int + v_w[0] * math.log10(max(float(val), 50_000.0)) + v_w[1] * r_age + v_w[2] * r_rep_scaled
                r["value_efficiency"] = round(float(sc) - expected, 1)
            else:
                r["value_efficiency"] = None

            wage = r.get("wage")
            if sc is not None and wage is not None and float(wage) > 0 and wage_model is not None:
                w_int, w_w = wage_model
                expected_w = w_int + w_w[0] * math.log10(max(float(wage), 500.0)) + w_w[1] * r_age + w_w[2] * r_rep_scaled
                r["wage_efficiency"] = round(float(sc) - expected_w, 1)
            else:
                r["wage_efficiency"] = None

            _project_record_to_league(
                r,
                league_translation,
                pos_group=group,
                score_anchors=group_anchors,
                target_club_rep=target_club_rep,
            )

            uid_key = str(r.get("uid") or "")
            if uid_key and uid_key not in squad_updates:
                squad_updates[uid_key] = {
                    "adj_npxg_xa_p90": r.get("adj_npxg_xa_p90"),
                    "adj_def_actions_p90": r.get("adj_def_actions_p90"),
                    "age_peer_score": r.get("age_peer_score"),
                    "score_within_lg": r.get("score_within_lg"),
                    "strength_adj_score": r.get("strength_adj_score"),
                    "proj_league_score": r.get("proj_league_score"),
                    "proj_league_delta": r.get("proj_league_delta"),
                    "proj_npxg_xa_p90": r.get("proj_npxg_xa_p90"),
                    "proj_avg_rating": r.get("proj_avg_rating"),
                    "value_efficiency": r.get("value_efficiency"),
                    "wage_efficiency": r.get("wage_efficiency"),
                }

        records.sort(
            key=lambda r: (
                r["score_overall"] is not None,
                float(r["score_overall"]) if r["score_overall"] is not None else -1.0,
            ),
            reverse=True,
        )

    if squad_records:
        for sr in squad_records:
            upd = squad_updates.get(str(sr.get("uid") or ""))
            if upd:
                sr.update(upd)
    return baselines


ARCHIVE_FACTS = ("injuries_total injuries_match injuries_training clause_discount_pct "
                 "home_rating away_rating big_game_rating rating_std cont_minutes cont_avg_rating "
                 "intl_minutes intl_avg_rating cont_npxg_xa_p90 home_away_diff career_seasons "
                 "avail_mins_pct yoy_rating_delta yoy_npxg_xa_delta").split()
LIVE_METADATA = ("value_state tracking_reliable inferred_league league_rep_source club_league_size uid club_uid club_img_id height_cm second_nations foot traits accomplished hg_nations "
            "club_rep league_avg_rep league_rep_proxy league_tier value wage contract contract_end on_loan "
            "loan_parent squad_status injury_risk injuries_12m injuries_major last_injury suspended "
            "release_clause release_clause_type relegation_clause non_promotion_clause club_option_ext "
            "bargain_clause clause_active_trigger hg_managed_nation hg_managed_club club_league_pos "
            "club_ppg club_join_date club_tenure_yrs club_est_poss_pct").split()+ARCHIVE_FACTS


# The FM tab uses current statistics. Keep a compact projection next to each
# archive so startup does not parse the full season tables. The complete JSON
# remains authoritative for season browsing, scoring and progression.
_PROFILE_FIELDS = tuple(dict.fromkeys(["img_id", "name", "league", *LIVE_METADATA,
                                        "sot_faced_p90", "goals_allowed_p90", "xg_prev_per_sot", "gk_catch_pct"]))


def _profile_version(source: Path) -> list[Any]:
    stat = source.stat()
    return [stat.st_ino, stat.st_mtime_ns, stat.st_size, list(_PROFILE_FIELDS)]


def _write_profiles(source: Path, records: list[dict[str, Any]], version: list[Any]) -> None:
    # Keep only fields actually present. An omitted property must not
    # overwrite an existing search-index value with a synthetic null.
    try:
        fields = [key for key in _PROFILE_FIELDS if records and key in records[0]]
        values = [[row[k] for k in fields] for row in records]
        missing = set(_PROFILE_FIELDS).difference(fields)
        if any(not missing.isdisjoint(row) for row in records):
            return
        _write_json_atomic(source.with_suffix(".profiles"), [version, fields, values])
    except (KeyError, OSError, ValueError):
        # Inconsistent legacy rows or a read-only archive can skip this cache.
        return


def live_profiles(source: Path) -> list[dict[str, Any]]:
    version = _profile_version(source)
    try:
        saved, fields, values = json.loads(source.with_suffix(".profiles").read_bytes())
        if saved == version and (fields == values == [] or
                                 {"name", "uid", "img_id"}.issubset(fields) and set(fields).issubset(_PROFILE_FIELDS)):
            return [dict(zip(fields, row, strict=True)) for row in values]
    except (OSError, ValueError, TypeError):
        pass
    records = json.loads(source.read_bytes())["players"]
    _write_profiles(source, records, version)
    return records


def _write_scored_groups(
    pool_records: dict[str, list[dict[str, Any]]],
    baselines: Mapping[str, list[dict[str, Any]]],
    all_metrics: list[dict[str, Any]],
    season_key: str,
    csv_dir: Path,
    data_dir: Path,
) -> dict[str, dict[str, int]]:
    summary: dict[str, dict[str, int]] = {}
    for group, records in pool_records.items():
        metric_defs = POSITION_METRICS[group]
        baseline = baselines.get(group, records)
        csv_path = csv_dir / f"{group}.csv"
        if records:
            with csv_path.open("w", encoding="utf-8", newline="") as f:
                writer = csv.DictWriter(f, fieldnames=list(records[0].keys()))
                writer.writeheader()
                writer.writerows(records)

        payload = {
            "position": group,
            "season": season_key,
            "baseline_minutes": MIN_MINUTES_BASELINE,
            "metrics": [
                {"key": key, "label": label, "higher_is_better": higher}
                for key, label, higher in metric_defs
            ],
            "all_metrics": all_metrics,
            "roles": {
                role_name.lower().replace(" ", "_").replace("-", "_"): {
                    "label": role_name,
                    "metrics": role_keys,
                }
                for role_name, role_keys in ROLE_PROFILES[group].items()
            },
            "players": records,
        }
        source = data_dir / f"{group}.json"
        _write_json_atomic(source, payload)
        _write_profiles(source, records, _profile_version(source))
        summary[group] = {
            "total_450": len(records),
            "baseline_900": len(baseline),
            "hull_count": sum(1 for r in records if r["is_hull"]),
        }
    return summary


def _score_and_write_groups(
    pool_records: dict[str, list[dict[str, Any]]],
    all_metrics: list[dict[str, Any]],
    season_key: str,
    csv_dir: Path,
    data_dir: Path,
) -> dict[str, dict[str, int]]:
    baselines = _score_groups(pool_records)
    return _write_scored_groups(pool_records, baselines, all_metrics, season_key, csv_dir, data_dir)


def _update_seasons_index(
    save_path: Path,
    save_stat: os.stat_result,
    snapshot: dict[str, Any],
) -> None:
    season_key = snapshot["season_key"]
    index = _load_seasons_index()
    entries: list[dict[str, Any]] = [
        e for e in index.get("seasons", []) if e.get("season") != season_key
    ]
    entries.append(
        {
            "season": season_key,
            "in_game_date": snapshot["game_date_str"],
            "save_file": save_path.name,
            "save_path": str(save_path),
            "save_mtime": save_stat.st_mtime,
            "club_name": snapshot["managed_name"],
            "club_short_name": snapshot["managed_short"],
            "club_uid": snapshot["managed_uid"],
            "updated_at": datetime.now().isoformat(timespec="seconds"),
        }
    )
    entries.sort(key=lambda e: str(e.get("season", "")), reverse=True)
    _write_json_atomic(SEASONS_DIR / "index.json", {"latest_season": season_key, "seasons": entries}, indent=2)


@contextmanager
def archive_lock(*, wait=True):
    """Serialize the in-game worker, command line and dashboard importers."""
    SEASONS_DIR.mkdir(parents=True, exist_ok=True)
    with (SEASONS_DIR / ".import.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | (0 if wait else fcntl.LOCK_NB))
        yield


def build_from_save(save_path: Path) -> dict[str, Any]:
    """Read a .fm save directly, archive its season snapshot, and update latest app data."""
    save_path = Path(save_path).expanduser().resolve()
    if not save_path.exists():
        raise FileNotFoundError(f"Save file not found: {save_path}")

    with archive_lock():
        save_stat = save_path.stat()
        warnings.simplefilter("ignore")
        snapshot = _load_save_snapshot(save_path, *load_fm27_names())
        meta = write_archive(save_path, save_stat, snapshot,
                             SEASONS_DIR / snapshot["season_key"], APP_DATA_DIR)
        _update_seasons_index(save_path, save_stat, snapshot)
        return meta


def write_archive(save_path, save_stat, snapshot, season_dir, app_dir):
    """Render one complete archive. Publication is the caller's responsibility."""
    season_key = snapshot["season_key"]
    csv_dir = season_dir / "csv"
    data_dir = season_dir / "data"
    csv_dir.mkdir(parents=True, exist_ok=True)
    data_dir.mkdir(parents=True, exist_ok=True)
    app_dir.mkdir(parents=True, exist_ok=True)

    pool_records, squad_records, search_rows, club_catalog = _build_player_records(snapshot)
    baselines = _score_groups(
        pool_records,
        squad_records,
        league_translation=snapshot.get("league_translation"),
        loaded_median_rep=snapshot.get("loaded_median_rep"),
        target_club_rep=snapshot.get("managed_rep"),
    )
    all_metrics = _materialize_all_metrics(
        [r for recs in pool_records.values() for r in recs] + squad_records
    )
    summary = _write_scored_groups(pool_records, baselines, all_metrics, season_key, csv_dir, data_dir)

    # Compact columnar per-player prior-season history for scouting/squad players (Day-1 progression)
    active_uids = {
        int(r["uid"])
        for recs in (*pool_records.values(), squad_records)
        for r in recs
        if str(r.get("uid", "")).isdigit()
    }
    raw_career = snapshot.get("career_history") or {}
    compact_career_rows: dict[str, list[list[Any]]] = {}
    for uid in active_uids:
        rows = raw_career.get(uid)
        if not rows:
            continue
        packed = [
            [item.get(field) for field in _CAREER_HISTORY_FIELDS]
            for item in rows
            if (item.get("minutes") or 0) >= 90
        ]
        if packed:
            compact_career_rows[str(uid)] = packed
    career_filename = "career_history.json"
    career_payload = {"fields": list(_CAREER_HISTORY_FIELDS), "by_uid": compact_career_rows}
    _write_json_atomic(data_dir / career_filename, career_payload)
    _write_json_atomic(app_dir / career_filename, career_payload)

    squad_records.sort(key=lambda r: int(r["minutes"]), reverse=True)
    squad_fieldnames: list[str] = []
    if squad_records:
        squad_fieldnames = list(squad_records[0].keys())
    else:
        for recs in pool_records.values():
            if recs:
                squad_fieldnames = list(recs[0].keys())
                break
    if squad_fieldnames:
        with (csv_dir / "managed_club_squad.csv").open("w", encoding="utf-8", newline="") as f:
            writer = csv.DictWriter(f, fieldnames=squad_fieldnames, extrasaction="ignore")
            writer.writeheader()
            writer.writerows(squad_records)

    meta = {
        "season": season_key,
        "season_end_year": snapshot["season_end_year"],
        "club_name": snapshot["managed_name"],
        "club_short_name": snapshot["managed_short"],
        "club_uid": snapshot["managed_uid"],
        "club_img_id": snapshot["managed_club_img_id"],
        "club_reputation": snapshot["managed_rep"],
        "club_league": snapshot.get("managed_league") or "",
        "club_league_avg_rep": snapshot.get("managed_league_avg_rep"),
        "loaded_leagues": snapshot.get("loaded_leagues") or {},
        "loaded_median_rep": snapshot.get("loaded_median_rep"),
        "league_translation": snapshot.get("league_translation"),
        "manager_name": snapshot["manager_name"],
        "in_game_date": snapshot["game_date_str"],
        "save_file": save_path.name,
        "save_path": str(save_path),
        "save_mtime": save_stat.st_mtime,
        "positions": summary,
        "all_metrics": all_metrics,
        "hull_squad": squad_records,
        "club_catalog": list(club_catalog.values()),
        "has_player_search": True,
        "has_career_history": bool(compact_career_rows),
    }
    search_filename = "player_search.json"
    search_payload = json.dumps(
        {"fields": (*_SEARCH_FIELDS, "position_groups", "has_scouting_stats"), "rows": search_rows},
        separators=(",", ":"),
        ensure_ascii=False,
    )
    _write_text_atomic(data_dir / search_filename, search_payload)
    _write_text_atomic(app_dir / search_filename, search_payload)
    _write_json_atomic(data_dir / "live_context.json", {
        "date": meta["in_game_date"], "club": meta["club_img_id"], "save_mtime": meta["save_mtime"],
        "players": snapshot.get("live_context", {}),
    })
    _write_json_atomic(data_dir / "meta.json", meta)

    # Sync latest season to app/data/ fallback
    for json_file in data_dir.glob("*.json"):
        if json_file.name not in (search_filename, career_filename):
            shutil.copy2(json_file, app_dir / json_file.name)

    return meta


def main() -> None:
    parser = argparse.ArgumentParser(description="Build Moneyball scouting data from FM27 .fm save.")
    parser.add_argument("--save", help="Path to a .fm save file (defaults to newest FM27 save)")
    parser.add_argument("--pick", action="store_true", help="Interactively choose from local .fm saves")
    parser.add_argument("--meta-out", help=argparse.SUPPRESS)
    args = parser.parse_args()
    meta_out = Path(args.meta_out) if args.meta_out else None

    try:
        if args.save:
            save_path = Path(args.save)
        elif args.pick:
            saves = list_fm_saves()
            if not saves:
                raise SystemExit(f"No .fm saves found in {DEFAULT_GAMES_DIR}")
            for idx, s in enumerate(saves, start=1):
                print(f"[{idx}] {s['name']} ({s['modified']}, {s['size_mb']} MB)")
            choice = input("Select save number [1]: ").strip() or "1"
            save_path = Path(saves[int(choice) - 1]["path"])
        else:
            save_path = pick_latest_save()

        meta = build_from_save(save_path)
    except Exception as exc:
        if meta_out is not None:
            _write_json_atomic(meta_out, {"ok": False, "error": f"{type(exc).__name__}: {exc}"})
        raise

    if meta_out is not None:
        _write_json_atomic(
            meta_out,
            {
                "ok": True,
                "meta": {
                    "season": meta["season"],
                    "in_game_date": meta["in_game_date"],
                    "save_file": meta["save_file"],
                    "club_name": meta["club_name"],
                },
            },
        )
    print(f"Built season {meta['season']} ({meta['in_game_date']}) for {meta['club_name']} from {meta['save_file']}")
    for pos, counts in meta["positions"].items():
        print(f"  {pos:6s}: {counts['total_450']:5d} (>=450m), {counts['baseline_900']:5d} (>=900m), Club={counts['hull_count']}")


if __name__ == "__main__":
    main()
