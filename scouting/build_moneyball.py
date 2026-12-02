"""Build progressive season Moneyball CSVs and JSON datasets directly from FM27 .fm saves."""

from __future__ import annotations

import argparse
import bisect
import csv
import json
import os
import re
import shutil
import struct
import tempfile
import warnings
from collections import Counter, defaultdict
from datetime import datetime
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
    ("goals", "Goals", True, "Summary"),
    ("assists", "Assists", True, "Summary"),
    ("potm_p90", "Player of the Match / 90", True, "Summary"),
    # Attacking
    ("goals_p90", "Goals / 90", True, "Attacking"),
    ("npxg_p90", "np-xG / 90", True, "Attacking"),
    ("xg_p90", "xG / 90", True, "Attacking"),
    ("shots_p90", "Shots / 90", True, "Attacking"),
    ("sot_p90", "Shots on Target / 90", True, "Attacking"),
    ("sot_pct", "Shot Accuracy %", True, "Attacking"),
    ("conversion_pct", "Conversion %", True, "Attacking"),
    ("xg_per_shot", "xG / Shot", True, "Attacking"),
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
    ("key_passes_p90", "Key Passes / 90", True, "Passing & Creation"),
    ("op_key_passes_p90", "OP Key Passes / 90", True, "Passing & Creation"),
    ("ccc_p90", "Chances Created / 90", True, "Passing & Creation"),
    ("passes_att_p90", "Passes Att / 90", True, "Passing & Creation"),
    ("passes_cmp_p90", "Passes Cmp / 90", True, "Passing & Creation"),
    ("pass_pct", "Pass %", True, "Passing & Creation"),
    ("prog_passes_p90", "Prog Passes / 90", True, "Passing & Creation"),
    ("crosses_att_p90", "Crosses Att / 90", True, "Passing & Creation"),
    ("crosses_cmp_p90", "Crosses Cmp / 90", True, "Passing & Creation"),
    ("cross_pct", "Cross %", True, "Passing & Creation"),
    ("op_crosses_att_p90", "OP Crosses Att / 90", True, "Passing & Creation"),
    ("op_crosses_cmp_p90", "OP Crosses / 90", True, "Passing & Creation"),
    ("op_cross_pct", "OP Cross %", True, "Passing & Creation"),
    # Defending & Aerial
    ("tackles_att_p90", "Tackles Att / 90", True, "Defending & Aerial"),
    ("tackles_cmp_p90", "Tackles / 90", True, "Defending & Aerial"),
    ("tackle_pct", "Tackle %", True, "Defending & Aerial"),
    ("key_tackles_p90", "Key Tackles / 90", True, "Defending & Aerial"),
    ("interceptions_p90", "Interceptions / 90", True, "Defending & Aerial"),
    ("poss_won_p90", "Poss Won / 90", True, "Defending & Aerial"),
    ("poss_lost_p90", "Poss Lost / 90", False, "Defending & Aerial"),
    ("pressures_att_p90", "Pressures Att / 90", True, "Defending & Aerial"),
    ("pressures_cmp_p90", "Pressures / 90", True, "Defending & Aerial"),
    ("blocks_p90", "Blocks / 90", True, "Defending & Aerial"),
    ("shots_blocked_p90", "Shots Blocked / 90", True, "Defending & Aerial"),
    ("clearances_p90", "Clearances / 90", True, "Defending & Aerial"),
    ("aerial_att_p90", "Aerials Att / 90", True, "Defending & Aerial"),
    ("headers_won_p90", "Headers Won / 90", True, "Defending & Aerial"),
    ("headers_lost_p90", "Headers Lost / 90", False, "Defending & Aerial"),
    ("headers_won_pct", "Headers Won %", True, "Defending & Aerial"),
    ("key_headers_p90", "Key Headers / 90", True, "Defending & Aerial"),
    ("fouls_made_p90", "Fouls Made / 90", False, "Defending & Aerial"),
    ("yellow_cards_p90", "Yellow Cards / 90", False, "Defending & Aerial"),
    ("red_cards_p90", "Red Cards / 90", False, "Defending & Aerial"),
    ("mistakes_p90", "Mistakes / 90", False, "Defending & Aerial"),
    # Physical
    ("distance_p90", "Distance km / 90", True, "Physical"),
    ("sprints_p90", "Sprints / 90", True, "Physical"),
    # Goalkeeping
    ("xg_prevented_p90", "xG Prevented / 90", True, "Goalkeeping"),
    ("save_pct", "Save %", True, "Goalkeeping"),
    ("saves_p90", "Saves / 90", True, "Goalkeeping"),
    ("saves_held_p90", "Saves Held / 90", True, "Goalkeeping"),
    ("saves_parried_p90", "Saves Parried / 90", True, "Goalkeeping"),
    ("saves_tipped_p90", "Saves Tipped / 90", True, "Goalkeeping"),
    ("sot_faced_p90", "Shots Faced / 90", False, "Goalkeeping"),
    ("goals_allowed_p90", "Goals Allowed / 90", False, "Goalkeeping"),
    ("clean_sheet_pct", "Clean Sheet %", True, "Goalkeeping"),
)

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
    },
    "CB": {
        "Stopper": ["headers_won_pct", "headers_won_p90", "tackles_cmp_p90", "clearances_p90", "blocks_p90"],
        "Ball-Playing": ["prog_passes_p90", "pass_pct", "interceptions_p90", "poss_won_p90"],
    },
    "FB_WB": {
        "Attacking WB": ["op_crosses_cmp_p90", "xa_p90", "op_key_passes_p90", "prog_passes_p90", "dribbles_p90"],
        "Defensive FB": ["tackles_cmp_p90", "tackle_pct", "interceptions_p90", "poss_won_p90", "pressures_cmp_p90"],
    },
    "DM": {
        "Destroyer": ["tackles_cmp_p90", "tackle_pct", "interceptions_p90", "poss_won_p90", "pressures_cmp_p90"],
        "Deep Playmaker": ["prog_passes_p90", "passes_cmp_p90", "pass_pct", "op_key_passes_p90"],
    },
    "CM": {
        "Controller": ["prog_passes_p90", "passes_cmp_p90", "pass_pct", "op_key_passes_p90", "xa_p90"],
        "Box-to-Box": ["npxg_p90", "xa_p90", "tackles_cmp_p90", "pressures_cmp_p90", "sprints_p90"],
    },
    "AM": {
        "Creator": ["xa_p90", "op_key_passes_p90", "ccc_p90", "prog_passes_p90", "pass_pct"],
        "Shadow Striker": ["npxg_p90", "goals_p90", "sot_p90", "dribbles_p90", "pressures_cmp_p90"],
    },
    "W": {
        "Inside Forward": ["npxg_p90", "goals_p90", "sot_p90", "dribbles_p90", "sprints_p90"],
        "Wide Creator": ["xa_p90", "op_key_passes_p90", "ccc_p90", "op_crosses_cmp_p90", "dribbles_p90"],
    },
    "ST": {
        "Finisher": ["npxg_p90", "goals_p90", "sot_p90", "conversion_pct", "xg_per_shot"],
        "Complete Forward": ["npxg_p90", "xa_p90", "op_key_passes_p90", "headers_won_p90", "pressures_cmp_p90"],
    },
}


def list_fm_saves(games_dir: Path = DEFAULT_GAMES_DIR) -> list[dict[str, Any]]:
    """Return non-backup .fm saves sorted newest-first."""
    if not games_dir.exists():
        return []
    saves: list[dict[str, Any]] = []
    for path in games_dir.glob("*.fm"):
        name_lower = path.name.lower()
        if "last save overwrite backup" in name_lower or name_lower.startswith("._"):
            continue
        stat = path.stat()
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
            raw = _zstd.decompress(fh.read(csize))
            if len(raw) >= 12 and raw[:6] == _TAD_MAGIC:
                count = struct.unpack_from("<I", raw, 8)[0]
                cur = 12
                for _ in range(count):
                    if cur + 4 > len(raw):
                        break
                    db_id = struct.unpack_from("<I", raw, cur)[0]
                    cur += 4
                    long_name, cur = _read_tad_string(raw, cur, has_tag=True)
                    short_name, cur = _read_tad_string(raw, cur, has_tag=True)
                    _code3, cur = _read_tad_string(raw, cur, has_tag=False)
                    _adj, cur = _read_tad_string(raw, cur, has_tag=True)
                    nations[db_id] = [long_name, short_name]

        if "8_25.dat" in targets:
            rel_off, csize, _dsize = targets["8_25.dat"]
            fh.seek(base + 26 + rel_off)
            raw = _zstd.decompress(fh.read(csize))
            if len(raw) >= 12 and raw[:6] == _TAD_MAGIC:
                count = struct.unpack_from("<I", raw, 8)[0]
                cur = 12
                for _ in range(count):
                    if cur + 4 > len(raw):
                        break
                    db_id = struct.unpack_from("<I", raw, cur)[0]
                    cur += 4
                    long_name, cur = _read_tad_string(raw, cur, has_tag=True)
                    short_name, cur = _read_tad_string(raw, cur, has_tag=True)
                    _code3, cur = _read_tad_string(raw, cur, has_tag=True)
                    comps[db_id] = [long_name, short_name]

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
    if club is None or club.gender is None:
        return False
    return getattr(club.gender, "raw", 0) == 1


_CUP_COMP_RE = re.compile(r"\b(?:cup|trophy|coppa|ta[cç]a|coupe|pokal|copa|supercoppa)\b", re.IGNORECASE)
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


def _resolve_leagues_from_tables(
    tables: Iterable[Any],
    clubs_by_uid: Mapping[int, Any],
    comps_by_id: Mapping[int, Any],
) -> tuple[dict[int, tuple[str, str]], dict[int, tuple[str, str]]]:
    best_club_score: dict[int, tuple[int, int, int, int]] = {}
    resolved_clubs: dict[int, tuple[str, str]] = {}
    best_team_score: dict[int, tuple[int, int, int, int]] = {}
    resolved_teams: dict[int, tuple[str, str]] = {}
    for table in tables:
        if table.competition_id is None or not table.competition_name or not table.rows:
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
        is_cup = 1 if _CUP_COMP_RE.search(table.competition_name) else 0
        is_senior_table = slot0_count > len(table.rows) / 2.0
        skip_small_cup = bool(is_cup and not has_rounds and club_count <= 8)
        for row in table.rows:
            if row.club_uid is None:
                continue
            club = clubs_by_uid.get(row.club_uid)
            if club is None or _is_women_club(club) or club.nation_id != dom_nat:
                continue
            played = int(row.played or 0)
            if is_senior_table and row.team_slot == 0 and not skip_small_cup:
                club_score = (1 - is_cup, club_count, has_rounds, played)
                if row.club_uid not in best_club_score or club_score > best_club_score[row.club_uid]:
                    best_club_score[row.club_uid] = club_score
                    resolved_clubs[row.club_uid] = (table.competition_name, league_id)
            row_team_id = getattr(row, "team_id", None)
            if row_team_id is not None and not skip_small_cup:
                team_score = (1 - is_cup, has_rounds, club_count, played)
                if row_team_id not in best_team_score or team_score > best_team_score[row_team_id]:
                    best_team_score[row_team_id] = team_score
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
    val = raw[key] if isinstance(raw, defaultdict) else raw.get(key)
    return None if val is None else float(val)


def _safe_pct(num: float | None, den: float | None) -> float | None:
    if num is None or den is None:
        return None
    return round((num / den) * 100.0, 2) if den > 0 else 0.0


def _season_totals(raw: Mapping[str, float | None]) -> dict[str, Any]:
    mins = _raw_num(raw, "minutes")
    starts = _raw_num(raw, "starts")
    subs = _raw_num(raw, "substitute_appearances")
    goals = _raw_num(raw, "goals")
    assists = _raw_num(raw, "assists")
    rating_sum = _raw_num(raw, "_rating_sum")
    rating_apps = _raw_num(raw, "_rating_apps")
    if rating_sum is None or rating_apps is None:
        avg_rating: float | None = None
    elif rating_apps > 0:
        avg_rating = round(rating_sum / rating_apps, 2)
    else:
        avg_rating = 0.0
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
            m[out_key] = round(src_val / nineties, 3) if nineties > 0 else 0.0

    aerial_att = _raw_num(raw, "aerial_challenges_attempted")
    headers_won = _raw_num(raw, "headers_won")
    if mins is None or aerial_att is None or headers_won is None:
        m["headers_lost_p90"] = None
    else:
        headers_lost = max(0.0, aerial_att - headers_won)
        m["headers_lost_p90"] = round(headers_lost / nineties, 3) if nineties > 0 else 0.0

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
        m["saves_p90"] = round(saves_total / nineties, 3) if nineties > 0 else 0.0

    shots = _raw_num(raw, "shots")
    expected_goals = _raw_num(raw, "expected_goals")
    m["pass_pct"] = _safe_pct(_raw_num(raw, "passes_completed"), _raw_num(raw, "passes_attempted"))
    m["tackle_pct"] = _safe_pct(_raw_num(raw, "tackles_completed"), _raw_num(raw, "tackles_attempted"))
    m["headers_won_pct"] = _safe_pct(headers_won, aerial_att)
    m["sot_pct"] = _safe_pct(_raw_num(raw, "shots_on_target"), shots)
    m["conversion_pct"] = _safe_pct(_raw_num(raw, "goals"), shots)
    if expected_goals is None or shots is None:
        m["xg_per_shot"] = None
    else:
        m["xg_per_shot"] = round(expected_goals / shots, 3) if shots > 0 else 0.0
    m["cross_pct"] = _safe_pct(_raw_num(raw, "crosses_completed"), _raw_num(raw, "crosses_attempted"))
    m["op_cross_pct"] = _safe_pct(
        _raw_num(raw, "open_play_crosses_completed"),
        _raw_num(raw, "open_play_crosses_attempted"),
    )
    m["penalty_pct"] = _safe_pct(_raw_num(raw, "penalties_scored"), _raw_num(raw, "penalties_taken"))

    m["save_pct"] = _safe_pct(saves_total, _raw_num(raw, "shots_on_target_faced"))
    starts = _raw_num(raw, "starts")
    subs = _raw_num(raw, "substitute_appearances")
    apps_total = (starts + subs) if (starts is not None and subs is not None) else None
    m["clean_sheet_pct"] = _safe_pct(_raw_num(raw, "clean_sheets"), apps_total)
    return m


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


_SEARCH_FIELDS: tuple[str, ...] = (
    "uid", "name", "img_id", "club_uid", "club_img_id", "club", "league", "age", "height_cm", "nation",
    "foot", "positions", "value", "wage", "contract_end", "on_loan", "loan_parent", "minutes",
    "apps", "starts", "goals", "assists", "avg_rating",
)


def _load_save_snapshot(
    save_path: Path,
    comp_names: dict[int, str],
    nation_names: dict[int, str],
) -> dict[str, Any]:
    with fmsave.open(save_path, competition_names=comp_names or None) as career_save:
        info = career_save.info
        game_date = info.game_date
        game_date_str = game_date.isoformat() if game_date else ""
        season_key = season_key_for_date(game_date)
        season_end_year = season_end_year_for(game_date, season_key)

        managed_list = list(career_save.managed_clubs())
        managed = managed_list[0] if managed_list else None
        managed_uid = str(managed.club_uid) if managed else ""
        managed_name = managed.club_name if managed else "Unknown Club"
        managed_short = managed.club_short_name if managed else managed_name

        clubs_in_order = list(career_save.clubs())
        clubs_by_uid = {c.uid: c for c in clubs_in_order}
        club_reps = _club_reputation_map(save_path, info, clubs_in_order)
        managed_club_obj = clubs_by_uid.get(managed.club_uid) if managed else None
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
        table_club_leagues, table_team_leagues = _resolve_leagues_from_tables(
            career_save.league_tables(), clubs_by_uid, comps_by_id
        )
        scheduled_club_leagues, scheduled_team_leagues = _resolve_scheduled_leagues(
            career_save.fixtures(), clubs_by_uid, comps_by_id, season_end_year - 1
        )
        resolved_leagues = scheduled_club_leagues | table_club_leagues
        resolved_team_leagues = scheduled_team_leagues | table_team_leagues

        players_by_uid: dict[int, Any] = {}
        for pl in career_save.players():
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
            season_end_year - 1,
            recovered_pressures,
        )

    return {
        "game_date_str": game_date_str,
        "season_key": season_key,
        "season_end_year": season_end_year,
        "managed_uid": managed_uid,
        "managed_name": managed_name,
        "managed_short": managed_short,
        "managed_rep": managed_rep,
        "managed_club_img_id": managed_club_img_id,
        "manager_name": managed.manager_name if managed else "",
        "clubs_by_uid": clubs_by_uid,
        "club_reps": club_reps,
        "nations_by_id": nations_by_id,
        "resolved_leagues": resolved_leagues,
        "resolved_team_leagues": resolved_team_leagues,
        "players_by_uid": players_by_uid,
        "stats_agg": stats_agg,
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

    clubs_by_uid = snapshot["clubs_by_uid"]
    club_reps = snapshot["club_reps"]
    nations_by_id = snapshot["nations_by_id"]
    resolved_leagues = snapshot["resolved_leagues"]
    resolved_team_leagues = snapshot.get("resolved_team_leagues") or {}
    players_by_uid = snapshot["players_by_uid"]
    stats_agg = snapshot["stats_agg"]
    managed_uid = snapshot["managed_uid"]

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

        base_record: dict[str, Any] = {
            "uid": str(uid),
            "img_id": img_id,
            "name": pl.name,
            "age": pl.age,
            "height_cm": pl.height_cm,
            "nation": nation,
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
            "on_loan": bool(pl.on_loan),
            "loan_parent": pl.loan_parent_club_name or "",
            "value": pl.transfer_value,
            "value_state": str(getattr(pl.transfer_value_state, "value", pl.transfer_value_state or "")),
            "wage": contract.wage if contract else None,
            "contract_end": contract.end.isoformat() if (contract and contract.end) else "",
            "squad_status": squad_status,
            # Legacy key kept for client/test schema compatibility.
            "is_hull": is_managed,
        }
        if raw_stats:
            base_record.update(_compute_metrics(raw_stats) if has_scouting_stats else _season_totals(raw_stats))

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

    return pool_records, squad_records, search_rows, club_catalog


def _score_and_write_groups(
    pool_records: dict[str, list[dict[str, Any]]],
    all_metrics: list[dict[str, Any]],
    season_key: str,
    csv_dir: Path,
    data_dir: Path,
) -> dict[str, dict[str, int]]:
    summary: dict[str, dict[str, int]] = {}
    for group, records in pool_records.items():
        baseline = [r for r in records if int(r.get("minutes") or 0) >= MIN_MINUTES_BASELINE]
        if len(baseline) < 20:
            baseline = records

        metric_defs = POSITION_METRICS[group]
        sorted_dist: dict[str, list[float]] = {
            key: sorted(float(r[key]) for r in baseline if r.get(key) is not None)
            for key, _, _ in metric_defs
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

            for role_name, role_keys in ROLE_PROFILES[group].items():
                slug = role_name.lower().replace(" ", "_").replace("-", "_")
                avail = [pcts[k] for k in role_keys if pcts.get(k) is not None]
                r[f"score_{slug}"] = round(sum(avail) / len(avail), 1) if avail else None
            avail_all = [p for p in pcts.values() if p is not None]
            r["score_overall"] = round(sum(avail_all) / len(avail_all), 1) if avail_all else None

        records.sort(
            key=lambda r: (
                r["score_overall"] is not None,
                float(r["score_overall"]) if r["score_overall"] is not None else -1.0,
            ),
            reverse=True,
        )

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
        _write_json_atomic(data_dir / f"{group}.json", payload)
        summary[group] = {
            "total_450": len(records),
            "baseline_900": len(baseline),
            "hull_count": sum(1 for r in records if r["is_hull"]),
        }
    return summary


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


def build_from_save(save_path: Path) -> dict[str, Any]:
    """Read a .fm save directly, archive its season snapshot, and update latest app data."""
    save_path = Path(save_path).expanduser().resolve()
    if not save_path.exists():
        raise FileNotFoundError(f"Save file not found: {save_path}")

    save_stat = save_path.stat()
    warnings.simplefilter("ignore")
    comp_names, nation_names = load_fm27_names()
    snapshot = _load_save_snapshot(save_path, comp_names, nation_names)
    season_key = snapshot["season_key"]

    season_dir = SEASONS_DIR / season_key
    csv_dir = season_dir / "csv"
    data_dir = season_dir / "data"
    csv_dir.mkdir(parents=True, exist_ok=True)
    data_dir.mkdir(parents=True, exist_ok=True)
    APP_DATA_DIR.mkdir(parents=True, exist_ok=True)

    pool_records, squad_records, search_rows, club_catalog = _build_player_records(snapshot)
    all_metrics = _materialize_all_metrics(
        [r for recs in pool_records.values() for r in recs] + squad_records
    )
    summary = _score_and_write_groups(pool_records, all_metrics, season_key, csv_dir, data_dir)

    squad_records.sort(key=lambda r: int(r["minutes"]), reverse=True)
    if squad_records:
        with (csv_dir / "managed_club_squad.csv").open("w", encoding="utf-8", newline="") as f:
            writer = csv.DictWriter(f, fieldnames=list(squad_records[0].keys()))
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
    }
    search_filename = "player_search.json"
    search_payload = json.dumps(
        {"fields": (*_SEARCH_FIELDS, "position_groups", "has_scouting_stats"), "rows": search_rows},
        separators=(",", ":"),
        ensure_ascii=False,
    )
    _write_text_atomic(data_dir / search_filename, search_payload)
    _write_text_atomic(APP_DATA_DIR / search_filename, search_payload)
    _write_json_atomic(data_dir / "meta.json", meta)

    # Sync latest season to app/data/ fallback
    for json_file in data_dir.glob("*.json"):
        if json_file.name != search_filename:
            shutil.copy2(json_file, APP_DATA_DIR / json_file.name)

    _update_seasons_index(save_path, save_stat, snapshot)
    return meta


def main() -> None:
    parser = argparse.ArgumentParser(description="Build Moneyball scouting data from FM27 .fm save.")
    parser.add_argument("--save", help="Path to a .fm save file (defaults to newest FM27 save)")
    parser.add_argument("--pick", action="store_true", help="Interactively choose from local .fm saves")
    args = parser.parse_args()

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
    print(f"Built season {meta['season']} ({meta['in_game_date']}) for {meta['club_name']} from {meta['save_file']}")
    for pos, counts in meta["positions"].items():
        print(f"  {pos:6s}: {counts['total_450']:5d} (>=450m), {counts['baseline_900']:5d} (>=900m), Club={counts['hull_count']}")


if __name__ == "__main__":
    main()
