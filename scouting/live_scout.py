"""Private FM27 plugin worker. Reads published data and receives current FM UI stats over stdin."""
from __future__ import annotations

import subprocess
from collections import defaultdict
from collections.abc import Mapping
import csv
import gc
import gzip
import json
import math
import marshal
import os
import statistics
import sys
import tempfile
import time
import unicodedata
import zlib
from datetime import date
from pathlib import Path

if __package__:
    from . import auto_archive, build_moneyball as mb, competition_data as splits
else:
    import auto_archive, build_moneyball as mb, competition_data as splits


def read(path):
    return json.loads(path.read_bytes())


def normal(text):
    if isinstance(text, str) and text.isascii():
        return text.lower()
    return "".join(c for c in unicodedata.normalize("NFKD", str(text).casefold()) if not unicodedata.combining(c))


def number(value):
    if isinstance(value, (int, float)) and math.isfinite(value):
        return value
    return None


def weighted(scores, weights):
    values = [(scores.get(k), w) for k, w in weights.items() if scores.get(k) is not None and w]
    if not values:
        return None
    return round(sum((s if w > 0 else 100 - s) * abs(w) for s, w in values) / sum(abs(w) for _, w in values), 1)


def scale(values, value, higher, method, moments=None):
    if value is None or not values:
        return None
    if values[-1] == values[0]:
        return 50
    if method == "Z-score":
        mean, std = moments or (statistics.fmean(values), statistics.pstdev(values))
        score = 50 + (value - mean) * 50 / (3 * std)
    elif method == "Min-max":
        score = 100 * (value - values[0]) / (values[-1] - values[0])
    else:
        return mb._percentile_score(values, value, higher)
    return round(max(0, min(100, score if higher else 100 - score)), 1)


# Names in PersonReference. Count is the observation count, not the stat.
SOURCES = {
    "StartingAppearances": "starts", "SubAppearances": "substitute_appearances",
    "Minutes": "minutes", "OverallGoals": "goals", "OverallAssists": "assists",
    "ManOfMatch": "player_of_the_match", "ExpectedGoals": "expected_goals",
    "NonPenaltyExpectedGoals": "non_penalty_expected_goals", "ExpectedAssists": "expected_assists",
    "ShotAttempts": "shots", "ShotsOnTarget": "shots_on_target", "FreeKickShots": "free_kick_shots",
    "PenaltiesTaken": "penalties_taken", "PenaltiesScored": "penalties_scored",
    "PassAttempts": "passes_attempted", "PassCompleted": "passes_completed",
    "ProgressivePasses": "progressive_passes", "KeyPasses": "key_passes",
    "OpenPlayKeyPasses": "open_play_key_passes", "ChancesCreated": "clear_cut_chances_created",
    "CrossAttempts": "crosses_attempted", "CrossesCompleted": "crosses_completed",
    "OpenPlayCrossesAttempted": "open_play_crosses_attempted", "OpenPlayCrossesCompleted": "open_play_crosses_completed",
    "DribblesMade": "dribbles", "Offsides": "offsides", "DistanceRan": "distance_km",
    "HeaderAttempts": "aerial_challenges_attempted", "HeaderCompleted": "headers_won",
    "KeyHeaders": "key_headers", "TackleAttempts": "tackles_attempted", "TackleCompleted": "tackles_completed",
    "KeyTackles": "key_tackles", "Interceptions": "interceptions",
    "PossessionWon": "possession_won", "PossessionLost": "possession_lost",
    "PressuresAttempted": "pressures_attempted", "PressuresCompleted": "pressures_completed",
    "Blocks": "blocks", "ShotsBlockedDefending": "shots_blocked", "Clearances": "clearances",
    "FoulsMade": "fouls_made", "FoulsAgainst": "fouls_against", "YellowCards": "yellow_cards",
    "RedCards": "red_cards", "GoalMistakes": "mistakes_leading_to_goal", "CleanSheets": "clean_sheets",
    "Conceded": "goals_allowed", "SavesHeld": "saves_held", "SavesParried": "saves_parried",
    "SavesTipped": "saves_tipped", "ExpectedGoalsPrevented": "expected_goals_prevented",
}


def club_counts(stats, player):
    # Older checkpoints and split tables contain rates only. Fresh
    # observations preserve the exact totals before per-90 rounding.
    if "_totals" in player:
        return dict(player["_totals"], goals=stats.get("goals"))
    factor = stats["minutes"] / 90
    counts = {"goals": stats.get("goals")}
    for name, rate in (("npxg", "npxg_p90"), ("xa", "xa_p90"), ("passes", "passes_cmp_p90")):
        value = stats.get(rate)
        counts[name] = value * factor if value is not None else None
    return counts


def live_metrics(stats):
    raw = {key: number(stats.get(source)) for source, key in SOURCES.items()}
    mins = raw["minutes"]
    if mins:
        for key, src in (("high_intensity_sprints", "SprintsPer90"), ("shots_outside_box", "ShotsOutsideBoxPer90")):
            rate = number(stats.get(src))
            if rate is not None:
                raw[key] = round(rate * mins / 90)
    values = mb._compute_metrics(raw)
    rating = number(stats.get("OverallAverageRating"))
    values["avg_rating"] = round(rating, 2) if rating is not None and rating > 0 else None
    if stats.get("IsGoalkeeper") == "True":
        pct = number(stats.get("TotalSavePercentage"))
        # A zero percentage without a recorded save or shot count is ambiguous.
        values["save_pct"] = pct if pct else None
    return values


LABELS = {k: label for k, label, *_ in mb.ALL_METRICS_CATALOG}
CATEGORIES = {k: category for k, _, _, category in mb.ALL_METRICS_CATALOG}
GUIDE = read(Path(__file__).with_name("scout_guide.json"))
PRESETS = read(Path(__file__).with_name("scatter_presets.json"))
GENERAL = [
    dict(label=label, x=x, y=y) for label,x,y in [
        ("Appearances vs Moneyball", "apps", "score"),
        ("Appearances vs Average Rating", "apps", "avg_rating"),
        ("Minutes vs Moneyball", "minutes", "score"),
        ("Age vs Moneyball", "age", "score"),
        ("Transfer Value vs Moneyball", "value", "score"),
        ("Weekly Wage vs Moneyball", "wage", "score"),
        ("Chance Creation", "op_key_passes_p90", "xa_p90"),
        ("Progressive Passing", "prog_passes_p90", "pass_pct"),
        ("Defensive Activity", "interceptions_p90", "tackles_cmp_p90"),
    ]
]
# FM's live player binding has no shots-on-target-faced count. These pairs
# must use the same competition scope on both axes, including after a swap.
KEEPER_PAIRS = ({"sot_faced_p90","goals_allowed_p90"}, {"xg_prev_per_sot","gk_catch_pct"})
KEEPER_FIELDS = set.union(*KEEPER_PAIRS)


def charts_for(group):
    # Put this position first, then general and other position charts.
    general = [GENERAL[2],*GENERAL[:2],*GENERAL[3:]] if group in ("Search","Shortlist") else GENERAL
    charts = PRESETS.get(group, []) + general + [p for ps in PRESETS.values() for p in ps]
    return list({p["label"]:p for p in charts}.values())


GROUPS = list(mb.POSITION_GROUPS)
DEFAULTS = {g: [m[0] for m in ms] for g, ms in mb.POSITION_METRICS.items()}
SEARCH = ["name", "club", "nation", "second_nations", "positions", "league", "traits"]
FACETS = ["league", "club", "nation", "positions", "foot", "traits", "status"]
BOUNDS = {"minutes": "Minutes", "age": "Age", "value": "Value (£)", "wage": "Wage (£/wk)",
          "club_rep": "Club reputation", "release_clause": "Release clause (£)", "injuries_12m": "Injuries (12 months)",
          "contract": "Contract year", "height_cm": "Height (cm)", "score": "Score",
          "avg_rating": "Average rating", "apps": "Appearances", "goals": "Goals", "assists": "Assists"}


ARCHIVE_FACTS = mb.ARCHIVE_FACTS
METADATA = mb.LIVE_METADATA


def statuses(p, year):
    fields = {"On loan": p.get("on_loan"), "Not on loan": not p.get("on_loan"),
              "Free agent": not p.get("club_uid"), "Bargain clause": p.get("bargain_clause"),
              "Release clause": p.get("release_clause"), "Active clause trigger": p.get("clause_active_trigger"),
              "HG nation": p.get("hg_managed_nation"), "HG club": p.get("hg_managed_club"),
              "Low injury risk": p.get("injury_risk") == "Low", "High injury risk": p.get("injury_risk") == "High",
              "Continental experience": p.get("cont_minutes"), "Expiring soon": (p.get("contract") or 9999) <= year}
    return ";".join(k for k,v in fields.items() if v)


def facet_parts(field,value):
    text=str(value or "")
    if field=="positions":
        text=text.replace(", ",";")
    return [part.strip() for part in text.split(";") if part.strip()]


def squad_minutes(minutes, params):
    # The web scout lets squad players through a higher minutes limit once
    # they have played 300 minutes. Keep lower limits and roster searches usable.
    floor = params.get("bounds", {}).get("minutes", [None])[0]
    return not floor or (minutes is not None and minutes >= min(300, floor))


def matches(p, params):
    if any(t not in p["_search"] for t in normal(params.get("search", "")).split()):
        return False
    for field in FACETS:
        choices = params.get(field, [])
        if choices and not any(v in facet_parts(field,p.get(field)) for v in choices):
            return False
    if params.get("include") and p.get("managed"):
        return squad_minutes(p.get("minutes"), params)
    for key, bounds in params.get("bounds", {}).items():
        value = number(p.get(key))
        lo, hi = bounds
        if value is None:
            return False
        inside = (lo is None or value>=lo) and (hi is None or value<=hi)
        if inside == (params.get("ranges",{}).get(key)=="Is Not Between"):
            return False
    return True


ADJUSTED = {"adj_npxg_xa_p90": "npxg_xa_p90", "adj_def_actions_p90": "def_actions_p90"}
CONTEXT_SCORES = ("score_within_lg", "age_peer_score", "strength_adj_score")
POSITION_FIELDS = set(ADJUSTED).union(CONTEXT_SCORES)


def needs_position(options):
    return (options.get("_detail") or options.get("_project") or
            not POSITION_FIELDS.isdisjoint((options.get("sort"), options.get("x"), options.get("y"),
                                            *options.get("columns", ()), *options.get("bounds", {}),
                                            *(k.lstrip("+-") for k in options.get("then", ())))))


class Pool:
    def __init__(self, rows, group, options):
        self.g = group
        self.options = options
        self.role = options.get("role", "Overall")
        self.roles = {"Overall": DEFAULTS[group], **mb.ROLE_PROFILES[group]}
        self.weights = options.get("weights", dict.fromkeys(self.roles.get(self.role, DEFAULTS[group]), 1))
        mins = options.get("bounds", {}).get("minutes", [None])[0] or 0
        rep = options.get("bounds", {}).get("club_rep", [None])[0] or 0
        base = [p for p in rows if (p.get("minutes") or 0) >= 900]
        if len(base) < 20:
            base = rows
        loaded = [p for p in base if p.get("league_tier") == "loaded"]
        self.base = loaded if len(loaded) >= 20 else base
        if options.get("dynamic"):
            peers = [p for p in rows if (p.get("minutes") or 0) >= mins and
                     ((p.get("club_rep") or 0) >= rep or p.get("managed"))]
            if len(peers) >= 10:
                self.base = peers
        self.groups = {None: self.base}
        self.priors = {}
        self.dists = {}
        self.score_cache = {}
        self.context = None
        self.means = {}

    def value(self, row, key):
        # The same row can play multiple positions. Never write position
        # estimates into the shared player or the live snapshot.
        if self.context is not None:
            if key in ADJUSTED:
                source = ADJUSTED[key]
                if source not in self.means:
                    data = [r[source] for r in self.base if r.get(source) is not None]
                    self.means[source] = statistics.fmean(data) if data else None
                return mb.adjusted_rate(row.get(source), self.means[source], row.get("minutes"))
            if key in CONTEXT_SCORES:
                return self.context().get(row.get("img_id"), {}).get(key)
        return row.get(key)

    def player_score(self,p):
        image=p["img_id"]
        if image not in self.score_cache:
            self.score_cache[image]=self.score(p)
        return self.score_cache[image]

    def residual(self, player, key):
        if not player.get(key):
            return None
        def features(p):
            return (math.log10(max(p[key],50000 if key=="value" else 500)),p.get("age") or 24,
                    (p.get("league_avg_rep") or p.get("league_rep_proxy") or 5500) / 1000)
        if key not in self.dists:
            samples = [(features(p), self.score(p)) for p in self.base if p.get(key)]
            samples = [(f,s) for f,s in samples if s is not None]
            self.dists[key] = mb._fit_ridge_ols([x[0] for x in samples],[x[1] for x in samples])
        if not self.dists[key]:
            return None
        intercept,weights = self.dists[key]
        return round(player["score"] - intercept - sum(a*b for a,b in zip(features(player),weights)),1)

    def displayed(self, p, key):
        value = self.metric(p, key)
        if value is not None and self.weights.get(key, 1) < 0:
            return round(100-value, 1)
        return value

    def metric(self, p, key):
        v = number(self.value(p, key))
        if v is None:
            return None
        age = p.get("age") if self.options.get("agePeer") else None
        if age:
            age = max(21, age)
            if age not in self.groups:
                group = [x for x in self.base if x.get("age") and
                         (x["age"] <= 21 if age == 21 else abs(x["age"]-age) <= 1)]
                self.groups[age] = group if len(group) >= 10 else self.base
        shrink=self.options.get("shrink") and key.endswith("_p90") and not key.startswith("adj_")
        if shrink and key not in self.priors:
            values=[p[key] for p in self.base if number(p.get(key)) is not None]
            self.priors[key]=statistics.fmean(values) if values else None
        prior=self.priors.get(key)
        def adjusted(row,raw):
            if prior is None:
                return raw
            mins=row.get("minutes") or 0
            return (raw*mins+450*prior)/(mins+450)
        pair = (age, key)
        if pair not in self.dists:
            peers = self.groups.get(age, self.base)
            dist = tuple(sorted(adjusted(x, raw) for x in peers
                                if (raw := number(self.value(x, key))) is not None))
            std = statistics.pstdev(dist) if dist and self.options.get("method") == "Z-score" else None
            self.dists[pair] = dist, statistics.fmean(dist) if dist else None, std
        dist, mean, std = self.dists[pair]
        v=adjusted(p,v)
        return scale(dist, v, mb.ALL_METRICS_DIRECTION.get(key, True), self.options.get("method"), (mean,std))

    def score(self, p, weights=None):
        if not p.get("minutes"):
            return None
        weights = weights or self.weights
        return weighted({k: self.metric(p,k) for k in weights}, weights)


def guess_position(text):
    text = str(text).upper().replace(" ", "")
    for token, group in (("GK","GK"),("ST","ST"),("DM","DM"),("WB","FB_WB"),("D(C","CB"),
                         ("DC","CB"),("D","FB_WB"),("AM(C","AM"),("AMC","AM"),("AM","W"),
                         ("M(C","CM"),("MC","CM"),("M","W")):
        if text.startswith(token):
            return [group]
    return []


def positions(text, best):
    import re
    groups=guess_position(best)
    for item in str(text).upper().replace(" ","").split(","):
        roles,_,sides=item.partition("(")
        for role in roles.split("/"):
            for side in sides.rstrip(")") or " ":
                for g in guess_position(role+"("+side+")"):
                    if g not in groups:
                        groups.append(g)
    return groups


BIOGRAPHY_FIELDS = {"DivisionIndex","IsPersonFemale","Name", "Club.ShortName", "Club.UniqueId", "ClubIndex", "Nation.Name",
                    "Division.Name", "Age", "Regenerated", "NaturalPositionShortString",
                    "BestPositionShortString", "League"}
# Save completed live rows only. The plugin supplies a career and roster
# fingerprint. A damaged file must never leave a partial directory in memory.
SNAPSHOT_VERSION = 2
SNAPSHOT_METRICS = tuple(live_metrics({"Minutes": 90}))
_METRIC_INDEX = {key: i for i, key in enumerate(SNAPSHOT_METRICS)}


class PackedStats(Mapping):
    """Keep the snapshot's column order and share one index across all players."""
    __slots__ = ("data",)

    def __init__(self, values):
        if not isinstance(values, list) or len(values) != len(SNAPSHOT_METRICS):
            raise ValueError("Invalid player statistics")
        self.data = values

    @classmethod
    def restore(cls, values):
        packed = cls(values)
        row = mb.clear_undefined_ratios(packed.copy())
        return cls([row[key] for key in SNAPSHOT_METRICS])

    def __len__(self):
        return len(self.data)

    def __iter__(self):
        return iter(SNAPSHOT_METRICS)

    def __getitem__(self, key):
        return self.data[_METRIC_INDEX[key]]

    def keys(self):
        return _METRIC_INDEX.keys()

    def copy(self):
        return dict(zip(SNAPSHOT_METRICS, self.data))

    @classmethod
    def from_live(cls, patch):
        values = live_metrics(patch)
        return cls([values[key] for key in SNAPSHOT_METRICS])


def compatible_snapshot(saved, current, *, loans_only=False):
    if saved == current:
        return True
    # Never preview results from the future. Require the same creation date,
    # club, player IDs and person indexes, even for adjacent days.
    try:
        old_created, old_club, old_clock, old_squad = saved.split("|")
        created, club, clock, squad = current.split("|")
        before = date.fromisoformat(old_clock.split("/")[0])
        after = date.fromisoformat(clock.split("/")[0])
        # FM ticks increase within the same calendar day. Do not restore
        # later match results over an earlier save.
        same_day = False
        if before == after:
            import re
            ticks = [re.search(r"Data1 = (\d+),", v) for v in (old_clock,clock)]
            same_day = all(ticks) and int(ticks[0][1]) < int(ticks[1][1])
        if loans_only:
            # A recall can change the roster. Only reuse individual observations
            # after checking the career, clock and other player/index pairs.
            if len(set(old_squad.split(",")) & set(squad.split(","))) < 3:
                return False
        elapsed = (after - before).days
        return ((old_created, old_club) == (created, club)
                and (loans_only or old_squad == squad)
                and (same_day or (loans_only and old_clock == clock)
                     or (elapsed > 0 and (loans_only or elapsed <= 7)))
                and mb.season_key_for_date(before) == mb.season_key_for_date(after))
    except (AttributeError, ValueError):
        return False


def loan_sample(row, index, club, day):
    """Keep the measured away spell separate from FM's current-club fingerprint."""
    team = row.get("club_img_id")
    stats = row.get("metrics", {})
    if (index and day and row.get("name") and row.get("club") and team
            and team not in (club, "0", "-1") and (number(stats.get("minutes")) or 0) > 0):
        return dict(index=index, name=row["name"], club=row["club"], team=team,
                    league=row.get("league"), date=row.get("_statsDate", day),
                    values=[stats.get(k) for k in SNAPSHOT_METRICS])
    return row.get("_loan")


def valid_loan(sample, row, index, club, day):
    """Check cached observations against the current FM profile before display."""
    try:
        return (row.get("club_img_id") == club != sample["team"]
                and index == sample["index"] and row["name"] == sample["name"]
                and row.get("minutes") is None and not row.get("apps")
                and sample["date"] <= day and sample["club"] and "league" in sample
                and mb.season_key_for_date(date.fromisoformat(sample["date"])) ==
                    mb.season_key_for_date(date.fromisoformat(day))
                and PackedStats(sample["values"])["minutes"] > 0)
    except (ValueError, TypeError, KeyError):
        return False


def squad_loans(stream, identity, key):
    # Never restore a mismatched directory. Decode only blocks containing
    # someone in the current squad, then require both game ID and person index.
    import re
    _, club, _, roster = key.split("|")
    day = identity.split("|")[2].split("/")[0]
    players = {image: int(index) for index, image in (pair.split("=") for pair in roster.split(","))}
    pattern = re.compile(rb'"img_id"\s*:\s*"(?:' + b"|".join(re.escape(i.encode()) for i in players) + rb')"')
    found = {}
    for line in stream:
        if not pattern.search(line):
            continue
        for index, row in json.loads(line):
            image = row["img_id"]
            if players.get(image) != index:
                continue
            if "metrics" in row:
                row["metrics"] = PackedStats.restore(row["metrics"])
            if sample := loan_sample(row, index, club, day):
                found[image] = sample
    return found


class Scout:
    def __init__(self, folder=mb.SEASONS_DIR):
        self.folder = folder
        self.season = None
        self.live = {}
        self._deferred_rows = []
        self.date = ""
        self.squad = set()
        self.club = ""
        self.history = None
        self.archive_job=None
        self.watcher = auto_archive.SaveWatcher()
        self.archive_note=""
        self.save_check=0
        self.newer_save=False
        self.roster_position = None
        self.exclude_squad = False
        self.trends = {}
        self.sequences = {}
        self.sequence_id = 0
        self.pools = {}
        self.by_position = {g: set() for g in GROUPS}
        self.directory = {}
        self.eligible = set()
        self.snapshot_dirty = True
        self.snapshot_key = None
        self.gender_available = self.await_gender = False
        self._search_index = None
        self._withheld = {}
        self._restored_loans = {}
        self.pending = set()
        self._staged = None
        self._choices = None
        self.coefficients = {}
        self.keeper_charts = {}
        self.league_groups = {}
        self.division_names = {}
        self.league_aliases = {}
        self._managed_league = None
        self._aliases_for = None
        self.gender = self.league_filter = self.competition = None
        self.split_folder = self.importing = self._gender_folder = None
        self._split_genders = {}
        self.split_rows = {}
        self.archive_genders = {}
        self._pages = {}
        self._pool_tokens = {}
        self._search_pages = {}
        self._pooled_rows = {}
        self._position_scores = {}
        self._clubs = None
        self.live_context = {}

    def home_league(self):
        home = self.meta.get("club_league")
        if not self.active:
            return home
        candidates=[self.live[i]["league"] for i in sorted(self.squad) if self.live.get(i,{}).get("league")
                    and self.live[i].get("club_img_id")==self.club]
        return statistics.mode(candidates) if candidates else home if self.compatible else None

    def match_leagues(self):
        # FM short names and licensed save names can differ. Require agreement
        # from multiple distinct clubs, not one transferred or loaned player.
        token=(self.season,self.active,self.compatible,len(self.live),self.club)
        if token==self._aliases_for:
            return
        if self.active and self.compatible and self.leagues:
            votes=defaultdict(lambda:defaultdict(set))
            for image,old in self.players.items():
                name=old.get("league")
                if name not in self.leagues or not old.get("club_img_id"):
                    continue
                live=self.live.get(image)
                if live and live.get("league") and old["club_img_id"]==live.get("club_img_id"):
                    votes[live["league"]][name].add(old["club_img_id"])
            aliases={}
            for live,names in votes.items():
                winner=max(names,key=lambda name:len(names[name]))
                count=len(names[winner])
                if live!=winner and live not in self.leagues and count>=3 and count*2>sum(map(len,names.values())):
                    aliases[live]=winner
            if aliases!=self.league_aliases:
                self.league_aliases=aliases
                self.reset_scores()
        self._aliases_for=token

    def archive_league(self,name):
        return self.league_aliases.get(name,name) if self.active else name

    def divisions(self):
        groups={k:v for k,v in self.league_groups.items() if bool(v.get("women"))==(self.gender=="Women")}
        if not self.active:
            groups={self.league_aliases.get(k,k):v for k,v in groups.items()}
        nations=defaultdict(list)
        for name,info in groups.items():
            if info.get("nation"):
                nations[info["nation"]].append(name)
        levels={}
        for names in nations.values():
            # Split second divisions can share a promotion destination.
            top=next((k for k in names if groups[k].get("level")==1),None)
            if not top and not any(groups[k].get("level") for k in names):
                top=max(names,key=lambda k:self.coefficients.get(k,(None,None))[1] or 0)
                if not self.coefficients.get(top,(None,None))[1]:
                    top=None
            for name in names:
                entry=groups[name]
                level=entry.get("level")
                if name==top:
                    level=1
                elif not level and top and ((entry.get("up",-1)>=0 and entry["up"]==groups[top].get("id"))
                         or (groups[top].get("down",-1)>=0 and groups[top]["down"]==entry.get("id"))):
                    level=2
                if level:
                    levels[name]=level
        return groups,levels

    def league_scope(self, choice):
        if not choice or choice=="All leagues":
            return None
        if choice=="Current league":
            return {self.home_league()} - {None}
        groups,levels=self.divisions()
        if choice=="Current nation":
            nation=groups.get(self.home_league(),{}).get("nation")
            return {k for k,v in groups.items() if nation and v.get("nation")==nation}
        if choice=="Playable leagues":
            return {k for k,v in groups.items() if v.get("playable")}
        if choice=="Outside Europe":
            return {k for k,v in groups.items() if v.get("europe") is False}
        europe={k for k,v in groups.items() if v.get("europe")}
        if choice=="Europe":
            return europe
        if choice=="Europe · top divisions":
            return {k for k in europe if levels.get(k)==1}
        if choice=="Europe · second divisions":
            return {k for k in europe if levels.get(k)==2}
        if choice in ("Top 5 leagues","Europe · top 5","Top 5 · second divisions","Top 5 · divisions 1 + 2"):
            tiers={"Top 5 · second divisions":(2,),"Top 5 · divisions 1 + 2":(1,2)}.get(choice,(1,))
            return {k for k,v in groups.items() if v.get("nation") in ("England","France","Spain","Germany","Italy")
                    and levels.get(k) in tiers}
        return None

    def reset_scores(self):
        self._results = None
        self._pages.clear()
        self._search_pages.clear()
        self._pooled_rows.clear()
        self._position_scores.clear()
        self._clubs = None
        self.pools.clear()

    def prepare_splits(self, competition):
        # Only use a matched, non-future archive. Never substitute the overall
        # totals for a missing competition or a player's missing observations.
        folder = None
        if (self.active and self.has_archive and self.club==str(self.meta["club_img_id"]) and self.meta.get("save_path")
                and self.meta.get("in_game_date","") <= self.date
                and self.season == mb.season_key_for_date(date.fromisoformat(self.date))):
            folder = splits.location(self.path,self.meta)
            if not folder.exists():
                if self.importing!=folder:
                    self.importing=folder
                    path=Path(self.meta["save_path"])
                    if path.is_file() and path.stat().st_mtime==self.meta.get("save_mtime"):
                        self.builder=subprocess.Popen([sys.executable,splits.__file__,str(self.path)],
                            stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL)
                folder=None
        # Women's clubs are absent from the older league export. The splits
        # have their own all-player directory for matching a managed squad.
        if folder!=self._gender_folder:
            self._gender_folder=folder
            self._split_genders={}
            if folder:
                with gzip.open(folder/"gender.gz") as stream:
                    self._split_genders=json.load(stream)
        if folder and not self.compatible and len(self.squad.intersection(self._split_genders))<3:
            folder=None
        if folder!=self.split_folder:
            self.archive_genders=self._split_genders if folder else {}
            self.split_folder=folder
            self.competition=None
            self.table=None
            self.split_rows={}
            self._choices=None
            self.reset_scores()
        if self.competition!=competition:
            self.competition=competition
            self.split_rows={}
            if competition and folder:
                self.table=splits.Table(folder/splits.KINDS[competition])
                self.split_rows=self.table.offset
            else:
                self.table=None
            self.reset_scores()

    def gender_of(self,image):
        if not self.active:
            # Do not grade an archived free agent with the men's cohort
            # if FM has supplied a different gender for this person.
            return self.live.get(image,{}).get("gender") or self.players.get(image,{}).get("gender","Men")
        return self.live.get(image,{}).get("gender") or self.archive_genders.get(image)

    def managed(self,image):
        if self.active:
            return image in self.squad
        return self.players.get(image,{}).get("club_uid")==self.meta.get("club_uid")

    def in_scope(self,image):
        if self.gender_of(image)!=self.gender:
            return False
        if self.competition and image not in self.split_rows:
            return False
        if self.roster_position:
            source=self.live if self.active else self.players
            if self.roster_position not in (source.get(image,{}).get("position_groups") or []):
                return False
        if self.exclude_squad and self.managed(image):
            return False
        if self.league_filter is None:
            return True
        row=(self.live if self.active else self.players).get(image,{})
        return row.get("league") in self.league_filter

    def stats(self,image):
        if not self.competition:
            return self.live[image].get("metrics",{})
        return self.table.row(image) if self.split_rows else {}

    def minutes(self,image):
        if not self.active:
            return self.players[image].get("minutes")
        if self.competition:
            return self.table.minutes(image) if self.split_rows else None
        return self.live[image].get("metrics",{}).get("minutes")

    def order_leagues(self, names):
        home = self.home_league()
        def key(name):
            coeff, rep = self.coefficients.get(name, (None, None)) if self.active else (None,None)
            return (name != home, coeff is None, -(coeff or 0), -(rep or 0),
                    -self.leagues.get(name,0), normal(name))
        return sorted(names, key=key)

    def _expand_rows(self):
        if not self._deferred_rows:
            return
        # Only unpack private in-memory blocks built below, never file bytes.
        # A block holds at most 1,024 players in snapshots written here.
        live = {}
        for line in self._deferred_rows:
            for _, row in marshal.loads(line):
                if "metrics" in row:
                    row["metrics"] = PackedStats.restore(row["metrics"])
                live[row["img_id"]] = row
        self.live = live
        self._deferred_rows.clear()

    def restore(self, path, key, fingerprints=False, *, fixtures=False):
        self._restored_loans = {}
        if not key or not path.is_file():
            return []
        live, directory, eligible, entries = {}, {}, set(), []
        deferred, leagues, missing = [], {}, []
        self._division_samples, self._missing_gender = [], []
        groups = {g: set() for g in GROUPS}
        try:
            with gzip.open(path, "rb") as stream:
                version, identity, count, columns, *extra = json.loads(next(stream))
                # Loading an earlier time on the same day may reuse the
                # directory, but never display statistics from a later game.
                rollback = False
                if fingerprints and not compatible_snapshot(identity,key):
                    rollback = (compatible_snapshot(key,identity) and
                                identity.split("|")[2].split("/")[0] == key.split("|")[2].split("/")[0])
                if (version != SNAPSHOT_VERSION or tuple(columns) != SNAPSHOT_METRICS
                        or not 0 < count <= 1_000_000):
                    return []
                if not (rollback or compatible_snapshot(identity, key)):
                    if compatible_snapshot(identity, key, loans_only=True):
                        self._restored_loans = squad_loans(stream, identity, key)
                    return []
                # Older snapshots contain player division IDs but no filter data.
                catalog = extra[0] if extra and not rollback else {}
                league_groups = catalog.get("groups", {})
                division_names = {v["id"]: k for k, v in league_groups.items() if "id" in v}
                coefficients = catalog.get("coefficients", {})
                # A matched calendar can monitor results using the directory
                # alone. Keep compact blocks until the first change
                # or interactive view. Rollback always uses the full verifier.
                compact = fixtures and fingerprints and identity == key and count >= 10000
                for line in stream:
                    rows = json.loads(line)
                    if compact:
                        deferred.append(marshal.dumps(rows))
                    for index, row in rows:
                        image = row["img_id"]
                        if (not image.isdigit() or not row.get("name") or type(index) is not int
                                or not 0 < index <= 2**31-1 or type(row.get("_clubIndex")) is not int
                                or not 0 <= row["_clubIndex"] <= 2**31-1):
                            return []
                        if rollback:
                            row.pop("_loan", None)
                            row.pop("_statsDate", None)
                        if "metrics" in row:
                            row["metrics"] = PackedStats.restore(row["metrics"])
                        if not compact:
                            live[image] = row
                        directory[image] = index
                        if "gender" not in row:
                            missing.append(index)
                        if fixtures and row.get("league"):
                            # Resolve Division from the player, not the parent
                            # club of a loan. Old snapshots may lack the ID.
                            raw = row.get("_fmLeague", row["league"])
                            division = row.get("_division", (row["_clubIndex"], raw))
                            leagues.setdefault(division, (index, raw))
                        if fingerprints:
                            stats = row.get("metrics", {})
                            entries.append((index, image, row["_clubIndex"], stats.get("apps",0),
                                            stats.get("minutes"), stats.get("avg_rating")))
                        else:
                            entries.append((index, image, row["_clubIndex"] if identity == key else -1))
                        for g in row.get("position_groups", []):
                            groups[g].add(image)
                        if row.get("metrics", {}).get("minutes"):
                            eligible.add(image)
            if len(directory) != count or len(entries) != count or len(set(directory.values())) != count:
                return []
        except (OSError, EOFError, ValueError, KeyError, TypeError, AttributeError, StopIteration, zlib.error) as exc:
            print(f"Ignoring incomplete player cache ({exc})", file=sys.stderr)
            return []
        self._deferred_rows = deferred
        self.league_groups, self.division_names, self.coefficients = league_groups, division_names, coefficients
        self._aliases_for = None
        self._division_samples = list(leagues.values())
        self._missing_gender = missing
        self._withheld = {}
        if rollback:
            self._withheld = live
            groups = {g:set() for g in GROUPS}
            live, eligible = {}, set()
        self.live, self.directory, self.by_position, self.eligible = live, directory, groups, eligible
        self._search_index = self._choices = None
        self.gender_available = len(missing) < count
        self.await_gender=fingerprints
        self.snapshot_key, self.snapshot_dirty = identity, False
        self.pending = set(directory)
        self.reset_scores()
        return entries

    def checkpoint(self, path, key, count):
        if self._staged is not None or not key or not count or count != len(self.live) or self.pending:
            return
        if not self.snapshot_dirty and self.snapshot_key == key:
            return
        tmp = None
        try:
            with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as out:
                tmp = Path(out.name)
                with gzip.GzipFile(fileobj=out, mode="wb", compresslevel=1) as stream:
                    def write(rows):
                        stream.write(json.dumps(rows, ensure_ascii=False, allow_nan=False,
                                                separators=(",",":")).encode() + b"\n")
                    header = [SNAPSHOT_VERSION, key, count, SNAPSHOT_METRICS]
                    if self.league_groups:
                        header.append(dict(groups=self.league_groups, coefficients=self.coefficients))
                    write(header)
                    block = []
                    for image, row in self.live.items():
                        if not row.get("name") or "_clubIndex" not in row or image not in self.directory:
                            return
                        if "metrics" in row:
                            metrics = row["metrics"]
                            row = dict(row, metrics=metrics.data if isinstance(metrics, PackedStats)
                                       else [metrics.get(k) for k in SNAPSHOT_METRICS])
                        block.append((self.directory[image], row))
                        if len(block) == 1024:
                            write(block)
                            block.clear()
                    if block:
                        write(block)
            tmp.replace(path)
            self.snapshot_key, self.snapshot_dirty = key, False
        except (OSError, ValueError) as exc:
            print(f"Cannot save player cache ({exc})", file=sys.stderr)
        finally:
            if tmp:
                tmp.unlink(missing_ok=True)

    def load(self, season, day, club):
        path = self.folder / "index.json"
        index = read(path) if path.exists() else {"seasons": [], "latest_season": None}
        self.seasons = [s["season"] for s in index["seasons"]]
        selected = season if season in self.seasons else index["latest_season"]
        self.latest = not season
        if not selected:
            self.keeper_charts.clear()
            when = date.fromisoformat(day) if day else date.today()
            self.season = mb.season_key_for_date(when)
            self.path = self.folder / self.season / "data"
            self.has_archive = False
            self.meta = dict(club_img_id=club, club_short_name="First Team", in_game_date="—",
                             season_end_year=mb.season_end_year_for(when, self.season))
            self.groups = {g: [] for g in GROUPS}
            self.ambiguous = set()
            self.players, self.leagues, self.pools = {}, {}, {}
            return
        if self.season == selected and self.has_archive and self.loaded_for_live == self.latest:
            return
        self.reset_scores()
        self._choices=self._search_index=None
        self.path = self.folder / selected / "data"
        self.meta = read(self.path / "meta.json")
        self.live_context = {}
        context_path = self.path / "live_context.json"
        if self.latest and context_path.is_file():
            try:
                context = read(context_path)
                if (context["date"] == self.meta["in_game_date"] and context["club"] == self.meta["club_img_id"]
                        and context["save_mtime"] == self.meta["save_mtime"]):
                    self.live_context = context["players"]
            except (KeyError, TypeError, ValueError, OSError) as exc:
                print(f"Ignoring unreadable live context ({exc})", file=sys.stderr)
        self.players = {}
        self.keeper_charts.clear()
        self.groups = {g: [] for g in GROUPS}
        self.leagues = {name:info["rep"] for name, info in self.meta.get("loaded_leagues",{}).items()
                        if (number(info.get("rep")) or 0)>0}
        self.history = None
        index_file=self.path/"player_search.json"
        search=read(index_file) if index_file.is_file() else {"rows":[]}
        ambiguous = set()
        for row in search["rows"]:
            p = dict(zip(search["fields"], row))
            image = p["img_id"]
            if image in self.players:
                ambiguous.add(image)
            self.players[image] = p
        del search
        for group in GROUPS:
            source = self.path / f"{group}.json"
            rows = mb.live_profiles(source) if self.latest else read(source)["players"]
            for row in rows:
                image = row["img_id"]
                p = self.players.setdefault(image, dict(img_id=image,name=row.get("name"),uid=row["uid"],
                                                        position_groups=[],has_scouting_stats=True))
                if group not in p.setdefault("position_groups",[]):
                    p["position_groups"].append(group)
                if p.get("uid", row["uid"]) != row["uid"]:
                    ambiguous.add(image)
                    continue
                if self.latest:
                    p.update((k,row[k]) for k in METADATA if k in row)
                    if group=="GK":
                        self.keeper_charts[image] = {k:row.get(k) for k in KEEPER_FIELDS}
                else:
                    p.update(clean(mb.clear_undefined_ratios(row)))
                self.groups[group].append(image)
                if row.get("league") and row.get("league_avg_rep"):
                    self.leagues[row["league"]] = row["league_avg_rep"]
        for key in ambiguous:
            self.players.pop(key, None)
        if ambiguous:
            for group,ids in self.groups.items():
                self.groups[group]=[image for image in ids if image not in ambiguous]
            for image in ambiguous:
                self.keeper_charts.pop(image,None)
        self.ambiguous = ambiguous
        self.season = selected
        self.has_archive = True
        self.loaded_for_live = self.latest
        self.pools = {}
        for p in self.players.values():
            self.prepare(p,searchable=not (self.latest and day))

    def prepare(self, p, searchable=True):
        p["contract"] = int(p["contract_end"][:4]) if p.get("contract_end") else None
        p["status"] = statuses(p, self.meta["season_end_year"])
        # Live search uses the normalised string from FM's own directory.
        if searchable:
            p["_search"] = normal(" ".join(str(p.get(k) or "") for k in SEARCH))

    def index_divisions(self, groups, order):
        # Competition names are not unique. Keep the primary playable name
        # stable for saved searches and qualify other divisions by nation.
        by_name=defaultdict(list)
        clubs={}
        for item in groups.values():
            by_name[item["name"]].append(item)
            for club in item["clubs"]:
                clubs[club,item["name"]]=item["id"]
        names={}
        mapped={}
        coefficients={}
        for raw,items in by_name.items():
            def priority(item):
                _,rep=order.get(str(item["id"]),(None,None))
                return (not item.get("playable"),item.get("women",False),-(rep or 0),item["id"])
            for pos,item in enumerate(sorted(items,key=priority)):
                label=raw
                if pos:
                    label+=" · "+(item.get("nation") or str(item["id"]))
                    if item.get("women"):
                        label+=" · Women"
                if label in mapped:
                    label+=f' ({item["id"]})'
                names[item["id"]]=label
                mapped[label]=item
                coefficients[label]=order.get(str(item["id"]),(None,None))
        if self.league_groups!=mapped or self.coefficients!=coefficients:
            self.snapshot_dirty=True
        self.league_groups=mapped
        self.coefficients=coefficients
        self.division_names=names
        self._aliases_for=None
        changed=False
        for image,row in self.live.items():
            raw=row.get("_fmLeague",row.get("league"))
            if not raw:
                continue
            division=row.get("_division",clubs.get((row.get("_clubIndex"),raw)))
            label=names.get(division)
            if label and (row.get("league")!=label or row.get("_division")!=division):
                # Checkpoints can share these rows. Publish a new dictionary.
                updated=dict(row,league=label,_division=division)
                if raw!=label:
                    updated["_fmLeague"]=raw
                self.live[image]=updated
                changed=True
        if changed:
            self.snapshot_dirty=True
            self._search_index=None
            self.reset_scores()
        return changed

    def update_leagues(self, req):
        groups=req.get("leagueGroups")
        if not groups and not req.get("leagues"):
            return False
        if groups and "clubs" in next(iter(groups.values())):
            self.index_divisions(groups,req.get("leagues") or {})
        else:
            if groups:
                self.league_groups=groups
            self.coefficients.update(req.get("leagues") or {})
            self.snapshot_dirty=True
        self._choices=None
        self._search_pages.clear()
        self._pages.clear()
        self._results=None
        return True

    def ingest(self, req):
        """Apply FM deltas even while the scouting page is closed or viewing history."""
        previous_day = self.date
        if not previous_day and self.snapshot_key and self.snapshot_key.count("|") == 3:
            previous_day = self.snapshot_key.split("|")[2].split("/")[0]
        if (self.date, self.club) != (req["date"], req["club"]):
            self.reset_scores()
        self.date, self.club = req["date"], req["club"]
        squad=set(req["squad"])
        changed = self.update_leagues(req) or self.squad!=squad
        self.squad=squad
        if changed: self._choices = None
        # A successful fingerprint check needs only an ID, no metric patch.
        if self._withheld:
            for image in req.get("verified", ()):
                if image in self._withheld:
                    row = self.live[image] = self._withheld.pop(image)
                    if row.get("metrics",{}).get("minutes"):
                        self.eligible.add(image)
                    for group in row.get("position_groups",[]):
                        self.by_position[group].add(image)
                    changed = True
        self.pending.difference_update(req.get("verified", ()))
        for image in req.get("removed", []):
            self._restored_loans.pop(image, None)
            self.pending.discard(image)
            self._withheld.pop(image,None)
            if self.live.pop(image, None) is not None:
                self.directory.pop(image, None)
                self.eligible.discard(image)
                for group in self.by_position.values():
                    group.discard(image)
                changed = True
        for image, patch in req["changes"].items():
            if image in self._withheld and "Minutes" in patch:
                # Keep only identity for a changed player. Future league
                # totals must not survive a rollback.
                old = self._withheld.pop(image)
                old.pop("metrics",None)
                old.pop("leagueStats",None)
                old.update(self.live.get(image,{}))
                self.live[image]=old
                for group in old.get("position_groups",[]):
                    self.by_position[group].add(image)
            # A queued disk checkpoint can still reference the old dictionary.
            # Publish a replacement and never mutate its nested metric objects.
            previous = self.live.get(image,{"img_id":image})
            row = previous.copy()
            old_index = self.directory.get(image)
            # Verifying an unchanged player must not discard every score,
            # peer distribution and sort order on each background batch.
            # A squad or open report can already have supplied live totals
            # by the time the background scan reaches that player.
            has_totals = "Minutes" in patch and not patch.get("NoGames")
            metrics = PackedStats.from_live(patch) if has_totals else None
            totals = {name: number(patch.get(field)) for name, field in
                      (("npxg", "NonPenaltyExpectedGoals"), ("xa", "ExpectedAssists"),
                       ("passes", "PassCompleted"))} if has_totals else None
            if ("Minutes" in patch and row.get("source") == "Live" and totals == row.get("_totals")
                    and self.directory.get(image) == patch.get("Index")
                    and not patch.keys() & BIOGRAPHY_FIELDS):
                prior = row.get("metrics")
                if (metrics.data == prior.data if metrics is not None and isinstance(prior, PackedStats)
                        else metrics == prior):
                    if image in self.pending:
                        self.pending.remove(image)
                        if not self.pending:
                            self._results = None
                    continue
            if patch.get("IsPersonFemale") in ("True","False",True,False):
                self.gender_available=True
                row["gender"]="Women" if patch["IsPersonFemale"] in ("True",True) else "Men"
            if "ClubIndex" in patch:
                row["_clubIndex"] = patch["ClubIndex"]
            if "Index" in patch:
                self.directory[image] = patch["Index"]
            for field, key in (("Name","name"),("Club.ShortName","club"),("Nation.Name","nation"),
                               ("Club.UniqueId","club_img_id"),("Division.Name","league"),("Age","age")):
                if field in patch:
                    v = patch[field]
                    row[key] = v.split("\x02")[-1].strip("\x01") if isinstance(v,str) else v
            if "DivisionIndex" in patch or "Division.Name" in patch:
                raw=row.get("league") if "Division.Name" in patch else row.get("_fmLeague",row.get("league"))
                row.pop("_fmLeague",None)
                if "DivisionIndex" in patch:
                    row["_division"]=patch["DivisionIndex"]
                elif raw!=previous.get("_fmLeague",previous.get("league")):
                    row.pop("_division",None)
                label=self.division_names.get(row.get("_division"),raw)
                if label!=raw:
                    row["_fmLeague"]=raw
                row["league"]=label
            if "BestPositionShortString" in patch:
                row["positions"] = patch.get("NaturalPositionShortString") or row.get("positions") or patch["BestPositionShortString"]
                groups = positions(row["positions"],patch["BestPositionShortString"])
                for key, ids in self.by_position.items():
                    if key in groups:
                        ids.add(image)
                    else:
                        ids.discard(image)
                row["position_groups"] = groups
            if "Regenerated" in patch:
                row["newgen"] = patch["Regenerated"]=="True"
            if any(k in patch for k in ("Name","Club.ShortName","Division.Name","Nation.Name","BestPositionShortString")):
                row["_search"] = normal(" ".join(str(row.get(k) or "") for k in SEARCH))
            if image in self.squad:
                # Biography and no-games replies can arrive in either order.
                # Preserve the old sample before either part is overwritten.
                loan = self._restored_loans.pop(image, None)
                if "Minutes" in patch or "Club.UniqueId" in patch:
                    loan = loan_sample(previous, old_index, self.club, previous_day) or loan
                if loan:
                    row["_loan"] = loan
                    if "Minutes" not in patch and row.get("club_img_id") == self.club != previous.get("club_img_id"):
                        row.pop("metrics", None)
                        row.pop("_totals", None)
                        row["leagueStats"] = None
                        self.eligible.discard(image)
                if metrics and (metrics["minutes"] is not None or metrics["apps"]):
                    row.pop("_loan", None)
                    if row.get("club_img_id") != self.club:
                        row["_statsDate"] = self.date
            if "Minutes" in patch:
                self.pending.discard(image)
                if patch.get("NoGames"):
                    row.pop("metrics", None)
                    row.pop("_totals", None)
                    self.eligible.discard(image)
                    row["leagueStats"] = None
                else:
                    if patch.get("Minutes"):
                        self.eligible.add(image)
                    else:
                        self.eligible.discard(image)
                    before=row.get("metrics",{}).get("minutes")
                    row["metrics"] = metrics
                    row["_totals"] = totals
                    if "League" in patch or before!=patch.get("Minutes"):
                        row["leagueStats"] = patch.get("League")
                row["source"] = "Live"
            self.live[image]=row
            if previous != row or old_index != self.directory.get(image):
                if patch.keys() <= {"Index","IsPersonFemale"} and row.get("gender")==self.archive_genders.get(image):
                    self.snapshot_dirty=True
                else:
                    changed = True
        if changed:
            if req.get("removed") or req.get("verified") or any(BIOGRAPHY_FIELDS.intersection(change) - {"League"}
                                         for change in req["changes"].values()):
                self._choices = self._search_index = None
            if req.get("changes") or req.get("removed"):
                self.snapshot_dirty = True
            self.reset_scores()
        return changed

    def archive_metadata(self, image, current):
        if not self.compatible:
            return {}
        old = self.players.get(image, {})
        # Older exports substitute the save UID when the game ID is missing.
        # A fallback UID can belong to an entirely different player in FM.
        if old.get("uid")==image and normal(old.get("name"))!=normal(current.get("name")):
            return {}
        return old

    def team_key(self, image):
        player = self.live.get(image, {})
        club = player.get("club_img_id")
        if not club or club in ("0", "-1") or self.competition == "International":
            return None
        return self.gender_of(image), player.get("league"), club

    def team_context(self):
        # Sum the selected competition once per refresh, before any user
        # filters. A missing observation invalidates only its own total.
        teams = {}
        for image in self.split_rows if self.competition else self.eligible:
            key = self.team_key(image)
            if key is None:
                continue
            stats = self.stats(image)
            minutes = stats.get("minutes")
            if not minutes or minutes <= 0:
                continue
            totals = teams.setdefault(key, dict(players=0, minutes=0, goals=0, npxg=0, xa=0, passes=0))
            totals["players"] += 1
            totals["minutes"] += minutes
            for field, value in club_counts(stats, self.live[image] if not self.competition else {}).items():
                if totals[field] is not None:
                    totals[field] = totals[field] + value if value is not None else None
        leagues = defaultdict(list)
        for key, totals in teams.items():
            if (key[1] and totals["players"] >= mb.MIN_CLUB_SQUAD_PLAYERS
                    and totals["minutes"] >= mb.MIN_CLUB_SQUAD_MINUTES and totals["passes"]):
                totals["ppm"] = totals["passes"] * 990 / totals["minutes"]
                leagues[key[:2]].append(totals["ppm"])
        medians = {k: statistics.median(v) for k,v in leagues.items()
                   if len(v) >= mb.MIN_LEAGUE_CLUBS_FOR_POSS}
        for key, totals in teams.items():
            median = medians.get(key[:2])
            ppm = totals.get("ppm")
            if median and ppm:
                totals["possession"] = round(max(30, min(70, 100 * ppm / (ppm + median))), 1)
        return teams

    def add_team_metrics(self, row, image):
        if not row.get("minutes") or not (key := self.team_key(image)):
            return
        if self._clubs is None:
            self._clubs = self.team_context()
        team = self._clubs.get(key)
        if not team or team["players"] < mb.MIN_CLUB_SQUAD_PLAYERS:
            return
        row["team_goal_share_pct"] = mb._safe_pct(row.get("goals"), team["goals"])
        if team["minutes"] >= mb.MIN_CLUB_SQUAD_MINUTES:
            counts = club_counts(row, self.live[image] if not self.competition else {})
            row["team_xg_share_pct"] = mb._safe_pct(counts["npxg"], team["npxg"])
            row["team_xa_share_pct"] = mb._safe_pct(counts["xa"], team["xa"])
            if row.get("club_est_poss_pct") is None and "possession" in team:
                row["club_est_poss_pct"] = team["possession"]

    def current_row(self, image):
        current = self.live.get(image)
        if not current or not current.get("name"):
            return None
        old = self.archive_metadata(image,current)
        # Archive-only context is dated separately from live totals.
        row = {k:old[k] for k in METADATA if k in old}
        dated = self.compatible and (not self.has_archive or (
            self.meta["in_game_date"] <= self.date
            and self.season == mb.season_key_for_date(date.fromisoformat(self.date))))
        if not dated:
            for key in ARCHIVE_FACTS:
                row.pop(key,None)
        row.update(current)
        row.pop("metrics",None)
        stats=self.stats(image)
        if isinstance(stats, PackedStats):
            row.update(zip(SNAPSHOT_METRICS,stats.data))
        else:
            row.update(stats)
        row["gender"]=self.gender_of(image)
        if self.competition:
            row.pop("leagueStats",None)
            row["source"]=self.competition+" · "+self.meta["in_game_date"]
        row.setdefault("uid","")
        if self.competition:
            for key in ("avail_mins_pct","yoy_rating_delta","yoy_npxg_xa_delta"):
                row.pop(key,None)
        row.setdefault("source","Updating")
        if image in self.pending and not self.competition:
            row["source"] = "Cached"
        row.setdefault("club",old.get("club"))
        row.setdefault("league",old.get("league"))
        row.setdefault("nation",old.get("nation"))
        row["managed"] = image in self.squad
        if row.get("club_img_id")!=old.get("club_img_id"):
            row["club_uid"]=row.get("club_img_id")
            row.pop("club_rep",None)
            row.pop("club_est_poss_pct",None)
            row.pop("club_ppg", None)
            row.pop("avail_mins_pct", None)
        if not dated:
            row.pop("club_est_poss_pct", None)
            row.pop("club_ppg", None)
        facts = self.live_context.get(image) if dated and image not in self.ambiguous else None
        if facts and facts["club_img_id"] == current.get("club_img_id"):
            for key, value in facts.items():
                if key in ("club_ppg", "club_est_poss_pct") or (key in ARCHIVE_FACTS and not self.competition):
                    row[key] = value
            if self.competition == "League":
                row["avail_mins_pct"] = facts.get("avail_mins_pct")
            # Only reuse Overall (Club) counts while the live goalkeeper
            # still has the exact same sample. Never mix in league totals.
            keeper = facts.get("keeper")
            if keeper and not self.competition and all(
                    keeper[k] is not None and keeper[k] == row.get(k)
                    for k in ("minutes", "saves_p90", "goals_allowed_p90")):
                faced = keeper["sot_faced_p90"]
                if faced and faced >= row["saves_p90"]:
                    row["sot_faced_p90"] = faced
                    row["xg_prev_per_sot"] = keeper["xg_prev_per_sot"]
                    if row["saves_p90"] == 0:
                        row["save_pct"] = 0
                elif faced == row["saves_p90"] == row["goals_allowed_p90"] == 0:
                    row["sot_faced_p90"] = 0
                    row["save_pct"] = None
        if row.get("save_pct") == 0 and not row.get("sot_faced_p90"):
            row["save_pct"] = None
        if self.competition == "International":
            row.pop("club_est_poss_pct", None)
        self.add_team_metrics(row, image)
        possession = number(row.get("club_est_poss_pct"))
        if possession is not None and 0 <= possession < 100 and row.get("club_img_id"):
            for source,target in (("tackles_cmp_p90","padj_tackles_p90"),
                                  ("interceptions_p90","padj_interceptions_p90"),
                                  ("def_actions_p90","padj_def_actions_p90")):
                if number(row.get(source)) is not None:
                    row[target]=round(row[source]*50/(100-possession),3)
        league = self.archive_league(row.get("league"))
        if league in self.leagues:
            row["league_avg_rep"] = self.leagues[league]
        # Display only in All competitions. Never credit the home club with
        # away minutes, include them in its peer pool or overwrite live totals.
        loan = current.get("_loan")
        if (loan and not self.competition and row["managed"] and self.date
                and valid_loan(loan, row, self.directory.get(image), self.club, self.date)):
            row.update(PackedStats.restore(loan["values"]))
            row.update(source=f'{loan["club"]} · {loan["date"]}', _statsLeague=loan["league"])
            row.pop("leagueStats", None)
            row.update(on_loan=False, loan_parent="")
        row["status"]=statuses(row,self.meta["season_end_year"])
        row["_search"]=self.search_text(current,old)
        return row

    def row(self, image):
        if self.active:
            return self.current_row(image)
        p = self.players.get(image)
        return dict(p, managed=p.get("club_uid")==self.meta.get("club_uid"), source="Archive") if p else None

    def members(self, g):
        if self.active:
            return self.by_position[g] & (self.split_rows.keys() if self.competition else self.eligible)
        return self.groups[g]

    def peers(self,g,leagues=None):
        if self.gender is None and (self.gender_available or self.archive_genders or self.await_gender):
            return iter(())
        source = self.live if self.active else self.players
        return (i for i in self.members(g) if self.gender_of(i)==self.gender
                and (leagues is None or source[i].get("league") in leagues))

    def pool(self, g, options):
        # Ranking a table can call pool tens of thousands of times. Serialize
        # the scoring controls only once per request, ignoring display filters.
        if id(options) not in self._pool_tokens:
            keys = ("role","weights","method","dynamic","shrink","agePeer")
            config={key:options.get(key) for key in keys}
            if options.get("dynamic"):
                config["bounds"]=options.get("bounds")
            self._pool_tokens[id(options)]=(options,json.dumps(config,sort_keys=True))
        leagues = options.get("_peerLeagues")
        token = (g,self.gender,self.active,leagues,self._pool_tokens[id(options)][1])
        if token not in self.pools:
            if len(self.pools)>=24:
                self.pools.pop(next(iter(self.pools)))
            rows=[]
            candidates=[img for img in self.peers(g,leagues) if self.minutes(img)]
            # Apply the same reference-population rules as Pool before
            # materialising rates. A common league needs only its regulars.
            if self.active and not options.get("dynamic"):
                regulars=[i for i in candidates if self.minutes(i)>=900]
                if len(regulars)>=20:
                    candidates=regulars
                if self.compatible:
                    loaded=[i for i in candidates if self.archive_metadata(i,self.live[i]).get("league_tier")=="loaded"]
                    if len(loaded)>=20:
                        candidates=loaded
            for img in candidates:
                if self.active:
                    if img in self._pooled_rows:
                        rows.append(self._pooled_rows[img])
                        continue
                    # Match the report exactly, including club shares, keeper
                    # counts and context for players outside the league export.
                    row = self.row(img)
                    self._pooled_rows[img]=row
                else:
                    row=self.row(img)
                if row:
                    rows.append(row)
            self.pools[token]=Pool(rows,g,options)
            if self.active:
                self.pools[token].context = lambda: self.position_scores(g)
        return self.pools[token]

    def position_scores(self, group):
        # These describe the standard overall grade. Using the active custom
        # formula here would let a score depend on itself.
        key = (self.gender, group)
        if key not in self._position_scores:
            pool = self.pool(group, {})
            records = []
            for image in self.peers(group):
                if not self.minutes(image):
                    continue
                source = self._pooled_rows.get(image) or self.row(image)
                # Never mutate a row shared by other position pools.
                row = {k:source.get(k) for k in (*DEFAULTS[group], "age", "minutes", "img_id",
                       "league", "league_tier", "league_avg_rep", "league_rep_proxy", "club_ppg", "club_rep")}
                league = self.archive_league(row.get("league"))
                if league in self.leagues or self.league_groups.get(row.get("league"), {}).get("playable"):
                    row["league_tier"] = "loaded"
                row["score_overall"] = pool.player_score(source)
                records.append(row)
            mb._within_league_scores(records, mb.POSITION_METRICS[group])
            mb._age_peer_scores(records)
            anchor = self.meta.get("loaded_median_rep") if self.compatible else None
            if not anchor:
                reps = [r.get("league_avg_rep") or r.get("league_rep_proxy") for r in pool.base]
                reps = [v for v in reps if v and v > 0]
                anchor = statistics.median(reps) if reps else None
            result = {}
            for row in records:
                rep = row.get("league_avg_rep") or row.get("league_rep_proxy")
                row["strength_adj_score"] = mb._strength_score(row, row["score_overall"], rep, anchor)
                result[row["img_id"]] = {k: row.get(k) for k in CONTEXT_SCORES}
            self._position_scores[key] = result
        return self._position_scores[key]

    def score(self, p, g, options):
        if not g:
            p.update(group="", score=None)
            return p
        pool = self.pool(g, options)
        p["group"] = g
        if self.active:
            for key in (POSITION_FIELDS if needs_position(options) else pool.weights.keys() & POSITION_FIELDS):
                p[key] = pool.value(p, key)
        p["score"] = p["score_overall"] = pool.player_score(p)
        extra_sorts=[k.lstrip("+-") for k in options.get("then",[])]
        if self.active and p["score"] is not None and (options.get("_detail") or
                any(k in ("value_efficiency","wage_efficiency") for k in
                    [options.get("sort"),options.get("x"),options.get("y"),*options.get("columns",[]),*extra_sorts])):
            for key in ("value","wage"):
                p[key+"_efficiency"] = pool.residual(p,key)
        if options.get("_detail") or options.get("_project") or any(
                str(k).startswith("proj_") for k in [options.get("sort"),options.get("x"),options.get("y"),
                                                     *options.get("columns",[]),*extra_sorts]):
            self.project(p,g,pool,options)
        return p

    def target_league(self, opts):
        target=opts.get("target")
        return self._managed_league if target in (None,"","Home league") else target

    def score_input(self, image, pool):
        if (self.active and pool.g != "GK" and not pool.options.get("agePeer")
                and pool.weights.keys() <= self.stats(image).keys()):
            return self.stats(image)
        return self.row(image)

    def anchors(self, g, pool):
        # One distribution per scoring configuration. A change of destination
        # only translates the score, and never rebuilds the reference pool.
        if not hasattr(pool,"anchors"):
            sample=[]
            for image in self.peers(g):
                mins=self.minutes(image)
                if not mins or mins<mb.MIN_TRANSLATION_MINUTES:
                    continue
                source=(self.live if self.active else self.players)[image]
                league=self.archive_league(source.get("league"))
                tier="loaded" if league in self.leagues else (
                    self.archive_metadata(image,source) if self.active else source).get("league_tier")
                if tier not in ("loaded","other"):
                    continue
                row=self.score_input(image,pool)
                if image not in pool.score_cache:
                    pool.score_cache[image]=pool.score(row)
                sample.append(dict(minutes=mins,league=league,league_tier=tier,score_overall=pool.score_cache[image]))
            pool.anchors=mb._translation_anchors(sample,sample)
        return pool.anchors

    def project(self,p,g,pool,opts):
        # Archived rows may have a projection from a different role or league.
        p.pop("projection_step",None)
        p.pop("projection_proxy",None)
        p.pop("projection_target",None)
        for key in ("proj_league_score","proj_league_delta","proj_avg_rating","proj_npxg_xa_p90"):
            p[key]=None
        target=self.archive_league(self.target_league(opts))
        rep=self.leagues.get(target)
        if self.gender!="Men" or (self.active and not self.compatible) or not rep or not p.get("minutes"):
            return
        league=self.archive_league(p.get("_statsLeague", p.get("league")))
        if league in self.leagues:
            origin=self.leagues[league]
        else:
            if p.get("league_tier") in ("free_agent","reserves"):
                return
            if self.active:
                old=self.archive_metadata(p["img_id"],p)
                if not p.get("club_img_id") or old.get("club_img_id")!=p["club_img_id"]:
                    return
            origin=p.get("league_rep_proxy")
        if not origin:
            return
        model=dict(self.meta.get("league_translation") or {},target_league=target,target_rep=rep)
        club_rep=self.meta.get("club_reputation") if target==self.archive_league(self._managed_league) else rep
        translated=dict(p,league=league,league_avg_rep=self.leagues.get(league),
                        league_tier="loaded" if league in self.leagues else "other")
        mb._project_record_to_league(translated,model,pos_group=g,target_club_rep=club_rep or rep,
                                     score_anchors=self.anchors(g,pool) if league!=target else None)
        p.update((key,value) for key,value in translated.items() if key.startswith("proj_"))
        p["projection_target"]=self.target_league(opts)
        p["projection_step"]=round(rep-origin)
        p["projection_proxy"]=league not in self.leagues
        if opts.get("_detail"):
            step=p["projection_step"]
            p.update(origin_rep=origin, target_rep=rep, sample_transfers=model.get("sample_transfers"),
                     verdict="Same league" if league==target else "Step down" if step<=-250 else
                     "Similar tier" if step<250 else "Small step up" if step<1200 else
                     "Moderate step up" if step<2200 else "Big step risk")

    def group_for(self, p, g, options):
        groups = p.get("position_groups") or guess_position(self.live.get(p["img_id"],{}).get("BestPositionShortString"))
        p["position_groups"] = groups
        if g in GROUPS:
            return g
        # A role selected from an automatic profile belongs to its displayed
        # position. Never compare that role against a different overall score.
        if options.get("role") not in (None,"Overall","Custom"):
            valid=[k for k in groups if options["role"] in mb.ROLE_PROFILES[k]]
            if valid:
                groups=valid
        if len(groups) < 2:
            return next(iter(groups), "")
        def rank(k):
            score = self.pool(k,options).player_score(p)
            return score if score is not None else -1
        return max(groups,key=rank)

    @staticmethod
    def search_text(current,old):
        return current.get("_search","")+" "+normal(f'{old.get("traits") or ""} {old.get("second_nations") or ""}')

    def filter_catalog(self):
        if self._choices is None:
            self._choices={}
        if self.gender not in self._choices:
            rows=self.live if self.active else self.players
            choices={k:set() for k in FACETS}
            clubs=defaultdict(set)
            keys=("positions","nation","foot","traits","status")
            for image,row in rows.items():
                if self.gender_of(image)!=self.gender or not row.get("name"):
                    continue
                ref=self.archive_metadata(image,row) if self.active else {}
                league=row.get("league",ref.get("league")) or ""
                club=row.get("club",ref.get("club"))
                if club:
                    clubs[league].add(club)
                    choices["club"].add(club)
                if league:
                    choices["league"].add(league)
                for key in keys:
                    val=row.get(key,ref.get(key))
                    if val:
                        choices[key].add(val)
                if self.active:
                    choices["status"].add("Free agent" if not row.get("club_img_id") else "Not on loan")
            for key in keys:
                choices[key]={part for value in choices[key] for part in facet_parts(key,value)}
            choices={key:sorted(values) for key,values in choices.items()}
            choices["league"]=self.order_leagues(choices["league"])
            groups,levels=self.divisions()
            info={}
            for name in choices["league"]:
                item=groups.get(name,{})
                info[name]="   ·   ".join(x for x in (
                    item.get("nation"),f"Tier {levels[name]}" if name in levels else "",
                    "My league" if name==self.home_league() else "Playable" if item.get("playable") else "") if x)
            self._choices[self.gender]=dict(choices=choices,leagueInfo=info,
                                             clubsByLeague={k:sorted(v) for k,v in clubs.items()})
        catalog=self._choices[self.gender]
        if self.league_filter is None:
            return catalog
        leagues=[k for k in catalog["choices"]["league"] if k in self.league_filter]
        clubs={k:catalog["clubsByLeague"].get(k,[]) for k in leagues}
        return dict(choices=dict(catalog["choices"],league=leagues,club=sorted({v for c in clubs.values() for v in c})),
                    leagueInfo={k:catalog["leagueInfo"][k] for k in leagues},clubsByLeague=clubs)

    def facet_counts(self, group, opts, key):
        """Count matches ignoring the open facet, including zero-result choices in the UI."""
        criteria={k:v for k,v in opts.items() if k!=key}
        if group=="Search":
            ids=self.search_ids(opts.get("search",""),group,criteria)
        else:
            ids=(p["img_id"] for p in self._rank(dict(group=group,options=criteria)))
        counts=defaultdict(int)
        source=self.live if self.active else self.players
        for image in ids:
            row=source.get(image)
            if not row:
                continue
            value=row.get(key)
            if self.active and key in ("status","traits","foot"):
                value=self.row(image).get(key) if key=="status" else self.archive_metadata(image,row).get(key)
            for item in set(facet_parts(key,value)):
                counts[item]+=1
        return counts

    def search_ids(self, text, group, opts, suggest=False):
        token=(self.active,self.gender,group,text,suggest,json.dumps({key:opts[key] for key in
               (*FACETS,"bounds","ranges","include","leagueGroup","roster","rosterPosition","exclude") if key in opts},sort_keys=True))
        cache=group=="Search" and "score" not in opts.get("bounds",{})
        if cache and token in self._search_pages:
            return self._search_pages[token]
        # Keep the hot path to substring tests on already normalised strings.
        # Do not allocate 171k merged player dictionaries for a short query.
        source = self.live if self.active else self.players
        if not text.strip() and group=="Search" and self.active and not suggest:
            ids = self.split_rows if self.competition else source
            bounds=opts.get("bounds",{})
            # Check cheap directory fields first. Do not materialise full
            # player profiles for an entire career to filter one club.
            direct={k:set(opts[k]) for k in ("league","club","nation") if opts.get(k)}
            more=set(bounds)-{"minutes","age"} or any(opts.get(k) for k in ("foot","traits","status","positions"))
            if not more or direct or bounds:
                keep=opts.get("include")
                limits={k:v for k,v in bounds.items() if k in ("minutes","age")}
                inverted=opts.get("ranges",{})
                result=[]
                for i in ids:
                    item=source.get(i)
                    if not item or not item.get("name") or not self.in_scope(i):
                        continue
                    if direct and any(item.get(k) not in values for k,values in direct.items()):
                        continue
                    if keep and i in self.squad:
                        if matches(self.row(i),opts):
                            result.append(i)
                        continue
                    for k,(lo,hi) in limits.items():
                        value=self.minutes(i) if k=="minutes" else item.get(k)
                        if value is None or (((lo is None or value>=lo) and (hi is None or value<=hi))
                                          == (inverted.get(k)=="Is Not Between")):
                            break
                    else:
                        if more:
                            candidate=self.row(i)
                            if "score" in bounds or not POSITION_FIELDS.isdisjoint(bounds):
                                self.score_row(candidate,group,opts)
                            if not matches(candidate,opts):
                                continue
                        result.append(i)
                result.sort(key=lambda i:normal(source[i]["name"]))
                if cache:
                    if len(self._search_pages)>=12:
                        self._search_pages.pop(next(iter(self._search_pages)))
                    self._search_pages[token]=result
                return result
        if self._search_index is None:
            self._search_index = [(i,normal(p["name"]),self.search_text(p,self.archive_metadata(i,p))
                                   if self.active else p["_search"])
                                  for i,p in source.items() if p.get("name")]
            self._search_index.sort(key=lambda item:item[1])
        allowed = self.members(group) if group in GROUPS else (
            set(opts.get("shortlist",())) if group=="Shortlist" else None)
        query=normal(text).strip()
        tokens=query.split()
        # The default minute floor must not rebuild every player on each keystroke.
        only_minutes = set(opts.get("bounds",{})) == {"minutes"} and not any(opts.get(k) for k in FACETS)
        filtered=not only_minutes and any(opts.get(k) for k in (*FACETS,"bounds"))
        criteria=dict(opts,search="")
        buckets=[[],[],[],[]]
        for i,name,haystack in self._search_index:
            if allowed is not None and i not in allowed:
                continue
            if group=="Shortlist":
                if opts.get("shortPosition") and opts["shortPosition"] not in (source[i].get("position_groups") or []):
                    continue
                haystack+=" "+normal(opts.get("notes",{}).get(i,""))
            if tokens and (tokens[0] not in haystack or
                           (len(tokens)>1 and not all(t in haystack for t in tokens[1:]))):
                continue
            if not self.in_scope(i):
                continue
            if not self.active and not tokens and not opts.get("roster") and not source[i].get("has_scouting_stats"):
                continue
            rank=0 if not tokens or name==query else 1 if name.startswith(query) else 2 if query in name else 3
            if suggest and len(buckets[rank])>=8:
                continue
            if only_minutes and opts.get("include") and self.managed(i):
                if not squad_minutes(self.minutes(i),opts):
                    continue
            elif only_minutes:
                lo,hi=opts["bounds"]["minutes"]
                minutes=self.minutes(i)
                if minutes is None or (((lo is None or minutes>=lo) and (hi is None or minutes<=hi))
                                      == (opts.get("ranges",{}).get("minutes")=="Is Not Between")):
                    continue
            if filtered:
                candidate=self.row(i)
                if not (POSITION_FIELDS | {"score"}).isdisjoint(opts.get("bounds",{})):
                    self.score_row(candidate,group,opts)
                if not matches(candidate,criteria):
                    continue
            buckets[rank].append(i)
        result=[i for bucket in buckets for i in bucket]
        if cache:
            if len(self._search_pages)>=12:
                self._search_pages.pop(next(iter(self._search_pages)))
            self._search_pages[token]=result
        return result

    def score_row(self,p,g,opts):
        if not p.get("minutes") or (not self.active and p.get("has_scouting_stats") is False):
            p["group"]=next(iter(p.get("position_groups") or []),"")
            p["score"]=None
        else:
            self.score(p,self.group_for(p,g,opts),opts)
        return p

    def saved_player(self, image, opts):
        saved=opts.get("snapshots",{}).get(image)
        if not saved or image not in opts.get("shortlist",[]) or saved.get("gender","Men")!=self.gender:
            return None
        row=dict(saved,source="Shortlist snapshot",managed=False,saved_score=saved.get("score"),score=None)
        self.prepare(row)
        return row

    def ranking(self, req):
        # Reuse a sorted result while scrolling. Any FM delta invalidates the result.
        # Graph controls, bookmarks and display preferences do not change rank.
        ignored = {"compare", "percentiles", "names", "zoom", "panX", "panY", "progress",
                   "fullRange", "portraits", "benchmark", "zoomHistory", "hiddenSeries"}
        for key in ("x","y"):
            if req["options"].get(key) not in (*POSITION_FIELDS,"value_efficiency","wage_efficiency","proj_league_score","proj_avg_rating","proj_npxg_xa_p90","proj_league_delta"):
                ignored.add(key)
        if req["group"] != "Shortlist":
            ignored.update(("shortlist","shortPosition","notes","snapshots"))
        options = {k:v for k,v in req["options"].items() if k not in ignored}
        token=(self.active, self.season, self.gender, req["group"], json.dumps(options,sort_keys=True))
        if getattr(self,"_results",None) and self._results[0]==token:
            return self._results[1]
        rows=self._pages.get(token)
        if rows is None:
            rows=self._rank(req)
            if len(rows)<=12000:
                if len(self._pages)>=4:
                    self._pages.pop(next(iter(self._pages)))
                self._pages[token]=rows
        self._results=(token,rows)
        return rows

    def _rank(self, req):
        opts = req["options"]
        g = req["group"]
        if g == "Squad":
            ids = self.squad if self.active else [i for i,p in self.players.items() if p.get("club_uid")==self.meta["club_uid"]]
        elif g == "Shortlist":
            ids = list(reversed(opts.get("shortlist",[])))
        elif g in GROUPS:
            ids = self.members(g)
        else:
            ids = self.live.keys() if self.active else self.players.keys()
        rows = []
        query = normal(opts.get("search","")).split()
        if query and g!="Shortlist":
            scope=set(ids) if g=="Squad" else None
            ids=self.search_ids(opts["search"],g,opts)
            if scope is not None:
                ids=[i for i in ids if i in scope]
        prefiltered=bool(query) and g!="Shortlist"
        if g=="Search" and not query and self.active:
            ids=self.search_ids("",g,opts)
            prefiltered=True
        for image in ids:
            if g=="Shortlist":
                p=self.row(image)
                if not p:
                    p=self.saved_player(image,opts)
                    if not p or self.competition or (self.league_filter is not None and p.get("league") not in self.league_filter):
                        continue
                elif self.in_scope(image):
                    self.score_row(p,g,opts)
                else:
                    continue
                p["_search"]+=" "+normal(opts.get("notes",{}).get(image,""))
                if opts.get("shortPosition") and opts["shortPosition"] not in (p.get("position_groups") or []):
                    continue
                if matches(p,opts):
                    rows.append(p)
                continue
            if not self.in_scope(image):
                continue
            if g=="Search" and not query and not self.active and not opts.get("roster") and not self.players.get(image,{}).get("has_scouting_stats"):
                continue
            p = self.row(image)
            if not p:
                continue
            score_first = not (POSITION_FIELDS | {"score"}).isdisjoint(opts.get("bounds",{}))
            if not prefiltered and not score_first and not matches(p,opts):
                continue
            self.score_row(p,g,opts)
            if prefiltered or not score_first or matches(p,opts):
                rows.append(p)
        if g=="Search" and "sort" not in opts:
            if not prefiltered:
                rows.sort(key=lambda p:normal(p.get("name","")))
            return rows
        if g=="Shortlist" and opts.get("sort","added")=="added":
            order={image:i for i,image in enumerate(opts.get("shortlist",[]))}
            rows.sort(key=lambda p:order[p["img_id"]],reverse=True)
            return rows
        rows.sort(key=lambda p:normal(p.get("name") or ""))
        # Stable least-significant-first sorting keeps unavailable cells last
        # independently of the direction of each column.
        order = [(opts.get("sort","score"), opts.get("ascending",False))]
        order.extend((key.lstrip("+-"),key.startswith("+")) for key in opts.get("then",[]))
        for key,ascending in reversed(order):
            def value(row):
                item = row.get(key)
                return (item is not None, normal(item) if isinstance(item,str) else item)
            rows.sort(key=value, reverse=not ascending)
            if ascending:
                rows.sort(key=lambda p:p.get(key) is None)
        return rows

    def details(self, player, req):
        opts = req["options"]
        # A report can benchmark a player outside the chosen leagues. Keep
        # the player, comparison picker and search filters independent.
        choice = opts.get("profileLeague", opts.get("leagueGroup", "All leagues"))
        leagues = self.league_scope(choice)
        if leagues is not None:
            opts = dict(opts, _peerLeagues=frozenset(leagues))
        g = self.group_for(player, req["position"], opts)
        if g and opts.get("role","Overall") not in ("Overall","Custom",*mb.ROLE_PROFILES[g]):
            opts={k:v for k,v in opts.items() if k not in ("role","weights")}
        if not self.active and player.get("has_scouting_stats") is False:
            player.update(score=None,group=g)
            return dict(player=clean(player),metrics=[],roles={},history=[],compare=[],targets=[],rosterOnly=True)
        self.score(player,g,dict(opts,_detail=req["view"]!="Score"))
        result = dict(player=clean(player), activeRole=opts.get("role","Overall"), metrics=[], roles={}, history=[], compare=[],
                      profileLeague=choice, peerPending=leagues is not None and not self.league_groups and choice!="Current league")
        if not g:
            return result
        pool = self.pool(g,opts)
        keys = list(dict.fromkeys(list(pool.weights)+DEFAULTS[g]+list(LABELS)))
        comparisons = []
        others=list(opts.get("compare", []))
        pin = opts.get("pin")
        if pin and pin != player["img_id"]:
            pinned=self.row(pin)
            if pinned and self.gender_of(pin)==self.gender:
                result["pinnedName"]=pinned["name"]
                if opts.get("pinGroup")==g:
                    others=[pin]+[i for i in others if i!=pin]
                else:
                    result["crossPin"]=True
        benchmark=opts.get("benchmark")
        if benchmark and benchmark not in others and len(others)<4:
            others.append(benchmark)
        for i in others:
            other = self.row(i)
            if other and i != player["img_id"] and self.gender_of(i)==self.gender:
                comparisons.append(self.score(other,g,dict(opts,_detail=True)))
        comparisons=comparisons[:4]
        result["compare"] = [clean(x) for x in comparisons]
        role_pool=self.pool(g,{}) if opts.get("globalRoles") else pool
        result["roles"] = {role:role_pool.score(player,dict.fromkeys(items,1)) for role,items in pool.roles.items()}
        if player.get("score") is not None and req["view"] != "Score":
            if not hasattr(pool,"ordered"):
                pool.ordered=sorted(value for image in self.peers(g,leagues) if (item:=self.score_input(image,pool))
                                    and (value:=pool.score(item)) is not None)
            from bisect import bisect_right
            outside = "_statsLeague" in player or (leagues is not None and player.get("league") not in leagues)
            result["estimatedRank"]=outside
            result["positionCount"]=len(pool.ordered)+int(outside)
            result["positionRank"]=len(pool.ordered)-bisect_right(pool.ordered,player["score"])+1
        for k in keys:
            result["metrics"].append(dict(key=k, label=LABELS.get(k,k), value=player.get(k), pct=pool.displayed(player,k),
                scores=[pool.displayed(p,k) for p in comparisons],
                weight=pool.weights.get(k), others=[p.get(k) for p in comparisons]))
        age=player.get("age") if opts.get("agePeer") else None
        result["peers"]=len(pool.groups.get(max(21,age),pool.base)) if age else len(pool.base)
        if req["view"]=="Progression":
            result.update(self.progression([player]+comparisons[:1],g,opts))
        if req["view"] in ("Report","Compare"):
            axes=list(pool.weights)
            if opts.get("positionRadar") or len(axes)>12:
                defaults=DEFAULTS[g]
                extras=sorted((k for k in axes if k not in defaults),key=lambda k:-abs(pool.weights[k]))
                axes=([k for k in defaults if k in pool.weights]+extras+
                      [k for k in defaults if k not in pool.weights])[:12]
            if not axes:
                axes=DEFAULTS[g]
            result["axes"]=[dict(key=k,label=LABELS.get(k,k)) for k in axes]
            result["defaultAxes"]=axes != list(pool.weights)
            result["series"]=[[pool.displayed(p,k) for k in axes] for p in [player]+comparisons]
            result["axisValues"]=[[p.get(k) for k in axes] for p in [player]+comparisons]
        if req["view"]=="Compare":
            shortlist = set(opts.get("shortlist", ()))
            candidates = []
            for i in self.peers(g):
                if i == player["img_id"]:
                    continue
                p = self.row(i)
                if not p:
                    continue
                club = p.get("managed") or (self.active and self.club and p.get("club_img_id")==self.club)
                tier = 0 if club else 1 if i in shortlist else 2
                label = f"{p['name']}   ·   {p.get('club') or '—'}"
                candidates.append((tier, label.casefold(), i, label))
            prefixes = ("My club   ·   ", "Shortlist   ·   ", "")
            result["candidates"] = {i:prefixes[tier]+label for tier,_,i,label in sorted(candidates)}
        return result

    def progression(self, people, group, opts):
        """Prefer position snapshots to sparse save history. Keep the live season authoritative."""
        current = mb.season_key_for_date(date.fromisoformat(self.date)) if self.active else self.season
        timelines=[{current:dict(clean(p),season=current)} for p in people]
        seasons={current}
        if (not self.active or self.compatible) and self.gender=="Men" and self.has_archive:
            if self.history is None:
                file=self.path/"career_history.json"
                self.history=read(file) if file.exists() else {}
            for person,timeline in zip(people,timelines):
                for values in self.history.get("by_uid",{}).get(str(person.get("uid")),[]):
                    item=dict(zip(self.history["fields"],values))
                    if item["season"]<current:
                        timeline[item["season"]]=item
            config={key:opts.get(key) for key in ("role","weights","dynamic","bounds","shrink","method","agePeer")}
            scope = opts.get("_peerLeagues")
            leagues = None if scope is None else frozenset(self.archive_league(k) for k in scope)
            signature=(current,group,leagues,tuple(p["img_id"] for p in people),json.dumps(config,sort_keys=True))
            if signature not in self.trends:
                snapshots=[]
                for season in self.seasons:
                    if season>=current:
                        continue
                    path=self.folder/season/"data"/f"{group}.json"
                    if not path.is_file():
                        continue
                    seasons.add(season)
                    data=read(path)["players"]
                    wanted={p["img_id"]:p for p in people}
                    found={}
                    for row in data:
                        mb.clear_undefined_ratios(row)
                        image=row.get("img_id")
                        if image not in wanted or str(row.get("uid"))!=str(wanted[image].get("uid")):
                            continue
                        if row.get("gender","Men")!="Men":
                            continue
                        found[image]=None if image in found else row
                    if found:
                        pool=Pool([row for row in data if row.get("gender","Men")=="Men"
                                   and (leagues is None or row.get("league") in leagues)],group,opts)
                        for image,item in found.items():
                            if item:
                                snapshots.append((image,dict(clean(item),score=pool.score(item),season=season)))
                        del pool
                    del data
                if len(self.trends)>=12:
                    self.trends.pop(next(iter(self.trends)))
                self.trends[signature]=(snapshots,seasons.copy())
            snapshots,known=self.trends[signature]
            seasons.update(known)
            for person,timeline in zip(people,timelines):
                for image,item in snapshots:
                    if image==person["img_id"]:
                        timeline[item["season"]]=item
        seasons.update(key for line in timelines for key in line)
        ordered=sorted(seasons,reverse=True)
        def series(line):
            return [line.get(key,dict(season=key)) for key in ordered]
        return dict(history=series(timelines[0]),pair=GUIDE["pairs"][group],
                    comparisonHistory=series(timelines[1]) if len(timelines)>1 else [])

    def overview_points(self, ids, opts):
        # A large minutes/appearances plot needs only a score and two coordinates.
        # Avoid computing contracts, projections and text for every dot.
        rows=[]
        for image in ids:
            player=self.live[image]
            stats=player.get("metrics",{})
            if not stats.get("minutes"):
                rows.append({})
                continue
            point=dict(img_id=image,club=player.get("club"),league=player.get("league"),name=player["name"],managed=image in self.squad,
                       minutes=stats["minutes"],apps=stats.get("apps"),
                       position_groups=player.get("position_groups"),age=player.get("age"))
            positions=point["position_groups"] or []
            group=positions[0] if len(positions)==1 else self.group_for(self.row(image),"Search",opts)
            if not group:
                rows.append(point)
                continue
            pool=self.pool(group,opts)
            if image not in pool.score_cache:
                if pool.options.get("agePeer") or not pool.weights.keys() <= stats.keys() or group == "GK":
                    pool.player_score(self.row(image))
                else:
                    pool.score_cache[image]=pool.score(stats)
            point["score"]=pool.score_cache[image]
            rows.append(point)
        return rows

    def chart_rows(self, rows, opts):
        if self.competition:
            return rows,self.competition+" · "+self.meta["in_game_date"]
        if not self.active or {opts["x"],opts["y"]} not in KEEPER_PAIRS:
            return rows, ""
        if any(r.get("sot_faced_p90") is not None for r in rows):
            return rows, "All competitions · matched goalkeeper totals"
        day = self.meta.get("in_game_date")
        if not (self.compatible and self.keeper_charts and day and day <= self.date
                and self.season == mb.season_key_for_date(date.fromisoformat(self.date))):
            return [], "Shots faced requires a league archive for this season."
        def pair(p):
            image = p["img_id"]
            old = self.archive_metadata(image,p)
            if old and old.get("club_img_id")==p.get("club_img_id"):
                return self.keeper_charts.get(image,{})
            return {}
        # Keep the live search selection. Never modify the cached rankings.
        return [dict(p, **{k:values.get(k) for k in (opts["x"],opts["y"])})
                for p in rows for values in (pair(p),)], "League archive · " + day

    def invalidate_archive(self):
        self.season = None
        self.trends.clear()
        self._aliases_for = None
        self.save_check = 0
        self.newer_save = False

    def archive_status(self):
        if self.archive_job is None:
            return
        code=self.archive_job.poll()
        if code is None:
            return
        self.archive_job=None
        if self.watcher.running is not None:
            self.watcher.finished(code)
            if code in (auto_archive.SKIPPED, auto_archive.BUSY, auto_archive.FUTURE):
                return
        if code:
            self.archive_note="Archive update failed. Check the save and retry."
        else:
            self.archive_note="League archive updated from "+self.archive_name
            self.invalidate_archive()

    def _stage(self, req):
        # Retain deltas only. The plugin may send the final batch with Publish,
        # or send no rows at all after a day with no matches.
        if self._staged is None:
            self._staged = dict(changes={}, removed=set())
        batch = self._staged
        for key in ("leagueGroups", "leagues"):
            if req.get(key) is not None:
                batch[key] = req[key]
        for image in req.get("removed", ()):
            batch["removed"].add(image)
            batch["changes"].pop(image, None)
        for image, patch in req["changes"].items():
            changes = batch["changes"]
            if image not in changes:
                changes[image] = patch.copy()
                continue
            old = changes[image]
            if "Minutes" in patch and "Minutes" in old:
                # Each statistics read replaces the previous totals. Never
                # carry a missing metric forward from an earlier clock tick.
                keep = BIOGRAPHY_FIELDS | {"Index"}
                if old["Minutes"] != patch["Minutes"]:
                    keep.discard("League")
                changes[image] = {k: v for k, v in old.items() if k in keep}
            changes[image].update(patch)

    def _publish(self, req):
        self._stage(req)
        batch = self._staged
        batch.update(date=req["date"], club=req["club"], squad=req["squad"])
        # ingest replaces rows rather than editing them. Copy the indexes, not
        # the player data. If conversion fails, both the active version and the
        # pending batch survive so a later correction can be retried.
        if batch["changes"] or batch["removed"] or batch.get("leagueGroups") or batch.get("leagues"):
            self._expand_rows()
            candidate = Scout(self.folder)
            candidate.date = self.date
            candidate._restored_loans = self._restored_loans.copy()
            candidate.live = self.live.copy()
            candidate.directory = self.directory.copy()
            candidate.by_position = {k: ids.copy() for k, ids in self.by_position.items()}
            candidate.eligible = self.eligible.copy()
            candidate.coefficients = self.coefficients.copy()
            candidate.division_names = self.division_names
            candidate.league_groups = self.league_groups
            candidate.gender_available = self.gender_available
            candidate.squad = self.squad
            candidate.ingest(batch)
            self._restored_loans = candidate._restored_loans
            self.live, self.directory = candidate.live, candidate.directory
            self.by_position, self.eligible = candidate.by_position, candidate.eligible
            self.coefficients, self.division_names = candidate.coefficients, candidate.division_names
            self.league_groups, self.gender_available = candidate.league_groups, candidate.gender_available
            self.snapshot_dirty = True
            self._aliases_for = self._choices = self._search_index = None
            self.reset_scores()
        elif (self.date, self.club, self.squad) != (req["date"], req["club"], set(req["squad"])):
            self._choices = self._search_index = None
            self.reset_scores()
        self.date, self.club, self.squad = req["date"], req["club"], set(req["squad"])
        self._staged = None
        return dict(ack=True, published=True)

    def respond(self, req):
        if req.get("view") == "Restore":
            self._staged = None
            path = Path(req["snapshot"])
            entries = self.restore(path, req["identity"], req.get("fingerprints", False), fixtures=req.get("fixtures", False))
            # Fixture mode starts with a complete same-career checkpoint.
            # A rollback must still withhold and verify every future row.
            if req.get("fixtures") and entries and not self._withheld:
                self.pending.clear()
                _, self.club, clock, roster = self.snapshot_key.split("|")
                self.date = clock.split("/")[0]
                self.squad = {pair.partition("=")[2] for pair in roster.split(",")}
            missing = self._missing_gender if entries else []
            if missing:
                active_ids={self.directory[i] for i in self.eligible}
                missing.sort(key=lambda idx:idx not in active_ids)
            return dict(ack=True, genderChecks=missing, directory=entries, previous=self.snapshot_key,rollback=bool(self._withheld),
                        fixtures=bool(entries and req.get("fixtures") and not self._withheld),divisionSamples=self._division_samples if entries else [])
        if req.get("view") == "Publish":
            return self._publish(req)
        if req.get("stage"):
            self._stage(req)
            # Fill the missing catalogue on a legacy restore. Once populated,
            # keep it paired with the visible players until the next Publish.
            if (not self.league_groups and req.get("leagueGroups") and self.date
                    and self.club == req["club"] and mb.season_key_for_date(date.fromisoformat(self.date))
                    == mb.season_key_for_date(date.fromisoformat(req["date"]))):
                self._expand_rows()
                self.update_leagues(req)
                if req["view"] == "Sync":
                    return dict(ack=True, updated=True)
            if req["view"] == "Sync":
                return dict(ack=True)
            # Every view, including suggestions, chart points and exports,
            # must agree on the same date, roster and competition filters.
            req = dict(req, date=self.date, club=self.club, squad=self.squad,
                       changes={}, removed=[], verified=[], leagues=None, leagueGroups=None,
                       synced=True, provisional=False)
        if self._deferred_rows:
            if (req.get("view") == "Warm" and req.get("date") and
                    not any(req.get(k) for k in ("changes","export","verified","removed","leagues","leagueGroups"))):
                self.date, self.club, self.squad = req["date"], req["club"], set(req["squad"])
                return dict(ack=True, ready=True, active=True, observed=len(self.directory), ranked=len(self.eligible))
            self._expand_rows()
        if req.get("view") == "Checkpoint":
            if self._staged is not None:
                return dict(ack=True, saved=False)
            self.checkpoint(Path(req["snapshot"]), req["identity"], req["count"])
            return dict(ack=True, saved=not self.snapshot_dirty and self.snapshot_key==req["identity"])

        if req.get("view")=="Sync":
            changed = self.ingest(req)
            return dict(ack=True,updated=changed,observed=len(self.live),ranked=len(self.eligible))
        if req.get("view") == "Warm" and req.get("date") and not req.get("export"):
            # No scouting UI is visible. Keep the live feed current without
            # expanding the archive into a second player directory in memory.
            changed = self.ingest(req)
            return dict(ack=True, ready=True, active=True, updated=changed,
                        observed=len(self.live), ranked=len(self.eligible))
        opts = req["options"]
        if req["view"]=="Scatter":
            presets = charts_for(req["group"])
            opts = dict(opts)
            if not opts.get("x") or not opts.get("y") or opts["x"]==opts["y"]:
                opts.update(x=presets[0]["x"],y=presets[0]["y"])
            req = dict(req,options=opts)
        action = req.get("export","")
        if action in ("csv","columns"):
            opts=dict(opts,_project=True)
            req=dict(req,options=opts)
        self.archive_status()
        saves = {}
        save_info={}
        if action=="list" or action.startswith("archive:"):
            save_info={s["name"]:s for s in mb.list_fm_saves()}
            saves = {name:s["path"] for name,s in save_info.items()}
        if action.startswith("archive:"):
            # Manual imports still require an explicit selection from the save picker.
            target = Path(saves[action.removeprefix("archive:")]).resolve()
            if target.parent != mb.DEFAULT_GAMES_DIR.resolve() or target.suffix != ".fm":
                raise ValueError("Invalid archive source")
            if self.archive_job is None:
                self.archive_name=target.name
                self.archive_job=subprocess.Popen([sys.executable,mb.__file__,"--save",str(target)],
                    stdin=subprocess.DEVNULL,stdout=sys.stderr,stderr=sys.stderr)
                self.archive_start=time.monotonic()
        self.load(opts.get("season"),req["date"],req["club"])
        self.ingest(req)
        mode = self.latest and bool(self.date)
        if mode!=getattr(self,"active",None):
            self._search_index=self._choices=None
        self.active = mode
        compatible = self.club==str(self.meta["club_img_id"]) and len(self.squad.intersection(self.players))>=3
        if compatible!=getattr(self,"compatible",None):
            self._search_index=self._choices=None
            self.reset_scores()
        self.compatible=compatible
        self._pool_tokens.clear()
        self._managed_league=self.home_league()
        competition=opts.get("competition") if self.active else None
        self.prepare_splits(competition if competition in splits.KINDS else None)
        managed=next((v for i in sorted(self.squad) if (v:=self.gender_of(i))),"Men")
        self.gender=opts.get("gender") or managed
        if req.get("image"):
            self.gender=self.gender_of(req["image"]) or opts.get("snapshots",{}).get(req["image"],{}).get("gender")
        elif self.active and not self.archive_genders and not self.gender_available:
            # A legacy checkpoint has an isolated unclassified population until
            # FM supplies its first gender. Never include it among known peers.
            if not opts.get("gender"):
                self.gender=None
        if req["view"] not in ("Warm","Score","Suggest","Point") and (not self.active or req.get("synced",True)):
            self.match_leagues()
        self.roster_position=opts.get("rosterPosition") if opts.get("roster") else None
        self.exclude_squad=opts.get("exclude",False)
        self.league_filter=self.league_scope(opts.get("leagueGroup"))
        league_pending = (not self.league_groups and self.league_filter is not None
                          and opts.get("leagueGroup") != "Current league")
        names={v:k for k,v in self.league_aliases.items()} if self.active else {}
        targets=[names.get(k,k) for k in self.leagues]
        if not league_pending and opts.get("reconcileClubs") and opts.get("club"):
            catalog=self.filter_catalog()
            available=set(catalog["choices"]["club"])
            opts=dict(opts,club=[club for club in opts["club"] if club in available])
            req=dict(req,options=opts)
        base = dict(selectedClubs=opts.get("club",[]),managedGender=managed,gender=self.gender,season=self.season, seasons=self.seasons, date=self.date if self.active else self.meta["in_game_date"],
                    archiveDate=self.meta["in_game_date"], club=self.meta["club_short_name"], active=self.active,
                    groups=GROUPS, labels=LABELS, defaults=DEFAULTS, profiles=mb.ROLE_PROFILES,
                    homeLeague=self.home_league(),targetLeague=self.target_league(opts),leaguePending=league_pending,
                    targetReps={names.get(k,k):v for k,v in self.leagues.items()},
                    targets=self.order_leagues(targets) if self.gender=="Men" and (not self.active or self.compatible) else [],
                    bounds=BOUNDS, facets=FACETS, requests={}, rows=[],
                    count=0, page=0, ready=True, chooseSave=action=="list", saves=list(saves), clubImage=self.club,
                    observed=len(self.live),ranked=len(self.eligible), pending=len(self.pending),
                    provisional=bool(self.pending) or req.get("provisional",False))
        if req["view"] not in ("Warm","Score","Suggest","Point"):
            base.update(tips=GUIDE["tips"], lower=[k for k,v in mb.ALL_METRICS_DIRECTION.items() if not v])
        if self.active:
            if not self.split_folder and (not self.compatible or not self.has_archive):
                base["archiveDate"]="unavailable"
            club=next((self.live[i]["club"] for i in self.squad if self.live.get(i,{}).get("club_img_id")==self.club and self.live[i].get("club")),None)
            base["club"]=club or (base["club"] if self.compatible else "Squad")
        if action=="list":
            base["saveInfo"]={name:(info.get("modified","")+
                ("   ·   Newer" if info.get("mtime",0)>self.meta.get("save_mtime",0)+1 else ""))
                for name,info in save_info.items()}
        if req["view"] not in ("Suggest","Score","Warm") and req.get("checkSave"):
            if time.monotonic()>=self.save_check:
                self.save_check=time.monotonic()+30
                newest=mb.list_fm_saves()
                self.newer_save=bool(newest and newest[0].get("mtime",0)>self.meta.get("save_mtime",0)+1)
            base["newerSave"]=self.newer_save
        if self.archive_job is not None:
            base["building"]=True
            base["file"]=f"Updating archive   ·   {int(time.monotonic()-self.archive_start)}s   ·   {self.archive_name}"
        elif self.archive_note and req["view"] not in ("Suggest","Score","Warm"):
            base["file"]=self.archive_note
            self.archive_note=""
        view=req["view"]
        if self.competition and not self.split_folder:
            building=getattr(self,"builder",None) and self.builder.poll() is None
            base["error"]=("Preparing competition data in the background. Retry shortly." if building else
                           "Competition data unavailable. Use All competitions or update this season’s archive.")
            return base
        if view=="Warm":
            return base
        if view=="Point":
            p=self.row(req["point"])
            if p:
                self.score_row(p,req["group"],dict(opts,_project=True))
            return dict(ack=True,point=req["point"],player=clean(p) if p else {})
        if view=="Suggest":
            ids=self.search_ids(req["text"],req["group"],opts,True)
            source=self.live if self.active else self.players
            def suggestions(keys):
                return [[i,source[i]["name"],source[i].get("club") or "—"] for i in keys]
            extra=[]
            if req["group"]!="Shortlist" and len(ids)<8:
                extra=[i for i in self.search_ids(req["text"],"Search",{},True)
                       if i not in ids][:8-len(ids)]
            return dict(ack=True,query=req["text"],suggestions=suggestions(ids[:8]),profiles=suggestions(extra))
        base["selection"] = {i:p["name"] for i in opts.get("compare",[]) if self.gender_of(i)==self.gender and (p:=self.row(i))}
        if view=="Views":
            return base
        if view=="Filters":
            base.update(self.filter_catalog())
            key=opts.get("countFacet")
            if key in FACETS:
                base["facetCounts"]=self.facet_counts(req["group"],opts,key)
        elif view=="Scoring":
            base["categories"]=CATEGORIES
            group = req["group"] if req["group"] in GROUPS else opts.get("model","ST")
            pool=self.pool(group,opts)
            base["available"] = sorted({key for row in pool.base for key,v in row.items()
                                        if key in LABELS and v is not None})
            if self.active:
                present = {k for k in POSITION_FIELDS if any(pool.value(r, k) is not None for r in pool.base)}
                base["available"] = sorted(set(base["available"]) | present)
            base["peers"]=len(pool.base)
            if opts.get("weights")=={}:
                return base
            preview = self.ranking(dict(req,group=group,options=dict(opts,sort="score",ascending=False,then=[])))
            if not preview:
                base["previewFallback"]=True
                preview=self.ranking(dict(req,group=group,options={k:v for k,v in opts.items() if
                    k in ("weights","role","method","agePeer","shrink","dynamic")}))
            base["rows"] = [clean(r) for r in preview[:5]]
        elif req["image"]:
            p = self.row(req["image"])
            if p:
                base.update(self.details(p,req))
                if "_statsLeague" in p:
                    base.setdefault("file", "Last recorded club stats   ·   " + p["source"])
                order=self.sequences.get(opts.get("sequence"),())
                if req["image"] in order:
                    index=order.index(req["image"])
                    base.update(rowNumber=index+1, totalRows=len(order),
                                previous=order[index-1] if index else "",
                                following=order[index+1] if index+1<len(order) else "")
            elif saved:=self.saved_player(req["image"],opts):
                base.update(player=clean(saved),targets=[],metrics=[],roles={},compare=[],history=[clean(saved)])
            else:
                base["error"]="Player unavailable in this season." if not self.active else "Waiting for FM27 to supply this player."
        else:
            size = req.get("size",24)
            quick_chart=(view=="Scatter" and self.active and not self.competition and
                         opts["x"] in ("minutes","apps") and opts["y"]=="score" and
                         not opts.get("weights") and not opts.get("sort") and req["group"]=="Search" and not action)
            page_only = (req["group"]=="Search" and (view=="Rankings" or quick_chart) and not action
                         and not opts.get("sort"))
            rows = self.search_ids(opts.get("search",""),"Search",opts) if page_only else self.ranking(req)
            page = min(max(0,(len(rows)-1)//size),req["page"])
            visible=rows[page*size:(page+1)*size]
            if page_only:
                visible=[self.score_row(self.row(i),"Search",opts) for i in visible]
            base.update(rows=[clean(r) for r in visible],count=len(rows),page=page)
            if view in ("Rankings","Scatter"):
                # Keep a frozen order for stepping across pages while live
                # changes invalidate the ranking caches. No large IPC payload.
                self.sequence_id+=1
                order=rows if page_only else [r["img_id"] for r in rows]
                self.sequences[self.sequence_id]=order
                if len(self.sequences)>8:
                    self.sequences.pop(next(iter(self.sequences)))
                base["sequence"]=self.sequence_id
            if opts.get("percentiles"):
                for row in base["rows"]:
                    if row.get("group"):
                        pool = self.pool(row["group"],opts)
                        row["percentiles"] = {k:pool.displayed(row,k) for k in opts.get("columns") or
                                             ("minutes","goals","assists","avg_rating") if k in LABELS or k=="avg_rating"}
            if view=="Scatter":
                if quick_chart:
                    rows=self.overview_points(rows,opts)
                squad=self.squad if self.active else [i for i,p in self.players.items() if p.get("club_uid")==self.meta["club_uid"]]
                base["benchmarks"]={i:p["name"] for i in sorted(squad) if self.gender_of(i)==self.gender and (p:=self.row(i))}
                benchmark=opts.get("benchmark")
                if benchmark in base["benchmarks"] and not any(p["img_id"]==benchmark for p in rows):
                    rows=rows+[self.score_row(self.row(benchmark),req["group"],opts)]
                chart_rows,source = self.chart_rows(rows,opts)
                base.update(presets=presets,x=opts["x"],y=opts["y"],chartSource=source,
                            **scatter(chart_rows,dict(opts,chartSource=source),render=action=="png"))
            if action in ("csv","columns"):
                if self.active:
                    for row in rows:
                        if row.get("source") == "Cached" and row["img_id"] not in self.pending:
                            row["source"] = "Live"
                cols=opts.get("exportColumns") or opts.get("columns") if action=="columns" else None
                if req["group"]=="Shortlist":
                    rows=[dict(p,note=opts.get("notes",{}).get(p["img_id"],"")) for p in rows]
                    if cols:
                        cols=[*cols,"note"]
                base["file"]=export_table(rows,cols)
            if req.get("export")=="png" and base.get("chart"):
                base["file"]=export_png(base["chart"])
        if self.active:
            for p in base["rows"] + base.get("compare",[]) + ([base["player"]] if "player" in base else []):
                image = p["img_id"]
                if image in self.directory:
                    if p.get("source") == "Cached" and image not in self.pending:
                        p["source"] = "Live"
                    p["index"] = self.directory[image]
                    if image not in self.squad and (p.get("source")=="Updating" or image==req["image"] or view=="Compare"):
                        base["requests"][image] = p["index"]
        return base


def clean(p):
    return {k:v for k,v in p.items() if k == "score_within_lg" or not k.startswith(("_","pct_","score_"))}


def destination(suffix):
    from datetime import datetime
    folder=Path.home()/"Documents"/"Moneyball Exports"
    folder.mkdir(parents=True,exist_ok=True)
    return folder / ("Moneyball "+datetime.now().strftime("%Y-%m-%d %H.%M.%S.%f")+suffix)


def export_table(rows,columns=None):
    path=destination(".csv")
    with path.open("x",encoding="utf-8-sig",newline="") as out:
        cols=columns or list(dict.fromkeys(["name","club","group","score","source","minutes","goals","assists","avg_rating"]+
             [k for row in rows for k,v in clean(row).items() if not isinstance(v,(list,dict))]))
        writer=csv.writer(out)
        writer.writerow([LABELS.get(k,{"group":"Position","score":"Role Score"}.get(k,k.replace("_"," ").title()))
                         for k in cols] if columns else cols)
        for p in rows:
            writer.writerow(["'"+v if isinstance(v,str) and v.lstrip().startswith(("=","-","+","@")) else v
                             for k in cols for v in [p.get(k)]])
    return str(path)


def export_png(data):
    import base64
    path=destination(".png")
    with path.open("xb") as out:
        out.write(base64.b64decode(data))
    return str(path)


def chart(width,height):
    from PIL import Image,ImageDraw,ImageFont
    image=Image.new("RGB",(width,height),"#17191f")
    draw=ImageDraw.Draw(image)
    try:
        draw.font=ImageFont.truetype("/System/Library/Fonts/Supplemental/Arial.ttf",22)
    except OSError:
        draw.font=ImageFont.load_default(size=22)
    return image,draw


def encode(image):
    import io,base64
    buf=io.BytesIO()
    image.save(buf,format="PNG")
    return base64.b64encode(buf.getvalue()).decode("ascii")


PALETTE=["#5eeabd","#f08aff","#ffbc60","#7bc3ff","#ff928c"]


def label_position(x, y, width, occupied):
    """Try both sides of a point. Dense clusters can still be inspected on hover."""
    for top in (y-27, y+5, y-12):
        for left in (x+13, x-width-13):
            right, bottom = left+width, top+25
            if left<98 or right>1492 or top<44 or bottom>707:
                continue
            if any(left<b and right>a and top<d and bottom>c for a,c,b,d in occupied):
                continue
            occupied.append((left-3,top-2,right+3,bottom+2))
            return left,top
    return None


def quadrants(valid, x, y):
    mx=statistics.fmean(p[x] for p in valid)
    my=statistics.fmean(p[y] for p in valid)
    counts=[0]*4
    for p in valid:
        counts[(p[x]>=mx)+2*(p[y]<my)]+=1
    descriptions = {
        "apps": ("Fewer appearances", "More appearances"),
        "minutes": ("Less playing time", "More playing time"),
        "score": ("Lower Moneyball score", "Higher Moneyball score"),
        "avg_rating": ("Lower average rating", "Higher average rating"),
        "age": ("Younger player", "Older player"),
        "value": ("Lower transfer value", "Higher transfer value"),
        "wage": ("Lower wage", "Higher wage"),
        "xa_p90": ("Creates fewer chances", "Creates more chances"),
        "npxg_p90": ("Lower goal threat", "Higher goal threat"),
        "prog_passes_p90": ("Progresses play less often", "Often progresses play"),
        "tackles_cmp_p90": ("Wins fewer tackles", "Wins more tackles"),
        "interceptions_p90": ("Intercepts less often", "Intercepts more often"),
        "headers_won_pct": ("Wins fewer aerial duels", "Wins more aerial duels"),
        "save_pct": ("Lower save rate", "Higher save rate"),
        "xg_prevented_p90": ("Prevents fewer goals", "Prevents more goals"),
        "goals_allowed_p90": ("Concedes fewer goals", "Concedes more goals"),
        "poss_lost_p90": ("Reliable in possession", "Loose in possession"),
        "poss_won_p90": ("Infrequently wins ball", "Frequently wins ball"),
        "pass_pct": ("Less accurate passing", "More accurate passing"),
        "shots_p90": ("Shoots less often", "Shoots more often"),
        "goals_p90": ("Scores less often", "Scores more often"),
        "sot_faced_p90": ("Faces fewer shots on target", "Faces more shots on target"),
        "xg_prev_per_sot": ("Prevents less per shot", "Prevents more per shot"),
        "gk_catch_pct": ("Catches a smaller share", "Catches a larger share"),
        "clean_sheet_pct": ("Fewer clean sheets", "More clean sheets"),
        "passes_cmp_p90": ("Completes fewer passes", "Completes more passes"),
        "dribbles_p90": ("Dribbles less often", "Dribbles more often"),
        "op_crosses_cmp_p90": ("Completes fewer open-play crosses", "Completes more open-play crosses"),
        "headers_won_p90": ("Wins fewer headers", "Wins more headers"),
        "prog_pass_pct": ("Smaller share of progressive passes", "Larger share of progressive passes"),
        "tackle_pct": ("Lower tackle success", "Higher tackle success"),
        "value_efficiency": ("Less output for the fee", "More output for the fee"),
        "op_key_passes_p90": ("Fewer key passes in open play", "More key passes in open play"),
        "key_passes_p90": ("Plays fewer key passes", "Plays more key passes"),
        "ccc_p90": ("Creates fewer clear chances", "Creates more clear chances"),
        "distance_p90": ("Covers less ground", "Covers more ground"),
        "xg_per_shot": ("Lower quality shots", "Higher quality shots"),
        "xa_per_key_pass": ("Creates lower quality chances", "Creates higher quality chances"),
        "npxg_xa_p90": ("Lower attacking threat", "Higher attacking threat"),
        "npg_minus_npxg_p90": ("Lower finishing return vs xG", "Higher finishing return vs xG"),
        "a_minus_xa_p90": ("Lower assist return vs xA", "Higher assist return vs xA"),
    }
    higher={k:better for k,_,better,*_ in mb.ALL_METRICS_CATALOG}
    higher.update(value=False,age=False,wage=False)
    def caption(key,high):
        if key in descriptions:
            return descriptions[key][high]
        return ("Higher " if high else "Lower ")+LABELS.get(key,key).replace(" / 90","")
    def corner(i,count):
        right,top=i%2==1,i<2
        a,b=caption(y,top),caption(x,right)
        quality=int(right==higher.get(x,True))+int(top==higher.get(y,True))
        return dict(label=a+" · "+b, vertical=a, horizontal=b, quality=quality, count=count)
    return dict(mean=[mx,my],quadrants=[corner(i,n) for i,n in enumerate(counts)])


def scatter(rows,opts,render=True):
    x,y=opts.get("x","npxg_p90"),opts.get("y","xa_p90")
    valid=[p for p in rows if number(p.get(x)) is not None and number(p.get(y)) is not None]
    if not valid:
        return dict(points=[], chart="", note="No players have both metrics.")
    summary=quadrants(valid,x,y)
    mx,my=summary["mean"]
    def extent(k):
        values=[p[k] for p in valid]
        lo,hi=min(values),max(values)
        # Preserve every observation in the group means and counts. Isolate
        # implausibly long tails from tiny samples only in the initial viewport.
        if len(values)>=100 and not opts.get("fullRange"):
            ordered=sorted(values)
            a,b=ordered[len(values)//100],ordered[-1-len(values)//100]
            width=b-a
            if width>0 and hi-lo>2.5*width:
                focus=[p[k] for p in valid if p["managed"] or p["img_id"] in opts.get("compare",())
                       or p["img_id"]==opts.get("benchmark")]
                mid=mx if k==x else my
                lo=min(max(lo,a-.25*width),mid,*focus)
                hi=max(min(hi,b+.25*width),mid,*focus)
        # Six equally spaced ticks. Keep non-negative statistics above zero,
        # and leave room for the outermost player and their label.
        span=hi-lo or max(1,abs(hi)*.1)
        if lo==hi:
            return lo-span*.5,span
        if k=="score" and 0<=lo<hi<=100:
            # Leave space for portraits at the extremes, with whole-number
            # tick labels and no empty half-chart for a highly rated squad.
            tick=max(1,math.ceil((span+4)/5))
            start=max(0,min(100-5*tick,math.floor(lo-2)))
            return start,min(100,5*tick)
        if k.endswith("_pct") and 0<=lo<hi<=100 and (hi-lo>=60 or hi>96):
            return 0,100
        start=lo-.04*span
        if lo>=0:
            start=max(0,start)
        end=hi+.04*span if lo!=hi else hi+.5*span
        step=10**math.floor(math.log10((end-start)/5))
        for factor in (1,1.25,1.5,2,2.5,3,4,5,6,7.5,8,10,12.5,15):
            tick=step*factor
            left=math.floor(start/tick)*tick
            if left+5*tick>=end:
                return left,5*tick
        return start,end-start
    left,w=extent(x)
    low,h=extent(y)
    zoom=opts.get("zoom",1)
    left+=w*opts.get("panX",0)
    low+=h*opts.get("panY",0)
    w/=zoom
    h/=zoom
    if render:
        image,draw=chart(1500,864)
        draw.rectangle((0,0,1500,864),fill="#252830")
        cx=105+1335*(mx-left)/w
        cy=700-630*(my-low)/h
        for i in range(6):
            xx=105+267*i
            yy=700-126*i
            draw.text((xx,778),f"{left+i*w/5:.3g}",anchor="mm")
            draw.text((89,yy),f"{low+i*h/5:.3g}",anchor="rm")
        if 105<cx<1440:
            draw.line([(cx,70),(cx,700)],fill="#babac1")
        if 70<cy<700:
            draw.line([(105,cy),(1440,cy)],fill="#babac1")
        for i,desc in enumerate(summary["quadrants"]):
            if (i%2==0 and cx<=105 or i%2==1 and cx>=1440 or i<2 and cy<=70 or i>=2 and cy>=700):
                continue
            for j,field in enumerate(("vertical","horizontal")):
                draw.text((1440 if i%2 else 105,(18 if i<2 else 720)+j*23),desc[field],
                          anchor="rm" if i%2 else "lm",fill=("#ff5757","#ffeb43","#8eea59")[desc["quality"]])
        draw.text((780,32),LABELS.get(y,"Moneyball" if y=="score" else y.title()),anchor="mm")
        draw.text((780,825),LABELS.get(x,x.title()),anchor="mm")
        if opts.get("chartSource"):
            draw.text((1440,825),opts["chartSource"],anchor="rm")
    points=[]
    labels=[]
    occupied=[]
    comparison=set(opts.get("compare",()))
    shortlist=set(opts.get("shortlist",()))
    def kind(p):
        i=p["img_id"]
        return 4 if i==opts.get("benchmark") else 2 if i in comparison else 1 if p["managed"] else 3 if i in shortlist else 0
    hidden=set(opts.get("hiddenSeries",()))
    series=set()
    concealed=0
    for p in sorted(valid,key=kind):
        xx=105+1335*(p[x]-left)/w
        yy=700-630*(p[y]-low)/h
        if not 105<=xx<=1440 or not 70<=yy<=700:
            continue
        marker=kind(p)
        series.add(marker)
        if str(marker) in hidden:
            concealed+=1
            continue
        marked=marker in (2,3,4)
        color=("#bdbdc7","#c259ef","#ffbd55","#7faefd","#55efbf")[marker]
        if render:
            draw.circle((xx,yy),9 if marked or p["managed"] else 2 if len(valid)>1000 else 5,fill=color)
        if render and (marked or p["managed"] or opts.get("names") and len(points)<30):
            labels.append((xx,yy,p["name"] or "Unknown",color,marked))
            occupied.append((xx-11,yy-11,xx+11,yy+11))
        points.append([round(xx/1500,5),round(yy/800,5),p["img_id"],p["name"],p[x],p[y],marker])
    for xx,yy,name,color,_ in sorted(labels,key=lambda item:item[-1],reverse=True):
        pos=label_position(xx,yy,draw.textlength(name),occupied)
        if pos:
            draw.text(pos,name,fill=color,anchor="lt",stroke_width=2,stroke_fill="#17191f")
    elite=next(q["count"] for q in summary["quadrants"] if q["quality"]==2)
    return dict(points=points,elite=elite,series=sorted(series),hidden=concealed,
                omitted=len(rows)-len(valid),outside=len(valid)-len(points)-concealed,
                extent=[left,w,low,h],**summary,chart=encode(image) if render else "")


class CheckpointWriter:
    """Serialize a stable snapshot without stalling an interactive query."""

    def __init__(self):
        from concurrent.futures import ThreadPoolExecutor
        self.executor=ThreadPoolExecutor(max_workers=1,thread_name_prefix="Moneyball cache")
        self.last=None

    def submit(self, scout, request):
        if scout._staged is not None:
            return dict(ack=True, saved=False)
        key=request["identity"]
        count=request["count"]
        if scout._deferred_rows:
            if key == scout.snapshot_key and count == len(scout.directory):
                return dict(ack=True, saved=True)
            scout._expand_rows()
        if not key or not count or count!=len(scout.live) or scout.pending:
            return dict(ack=True,saved=False)
        if not scout.snapshot_dirty and scout.snapshot_key==key:
            return dict(ack=True,saved=True)
        # Only keep the newest waiting snapshot if the clock moves again.
        if self.last:
            self.last.cancel()
        frozen=Scout(scout.folder)
        frozen.live=scout.live.copy()
        frozen.directory=scout.directory.copy()
        frozen.league_groups=scout.league_groups.copy()
        frozen.coefficients=scout.coefficients.copy()
        self.last=self.executor.submit(frozen.checkpoint,Path(request["snapshot"]),key,count)
        return dict(ack=True,queued=True)


def worker_requests(stream, scout):
    # FM can leave its pipe open without sending a request for an entire
    # match. Only this thread touches the scout or starts an importer.
    from queue import Queue, Empty
    from threading import Thread

    lines = Queue(maxsize=2)

    def read_requests():
        try:
            for line in stream:
                lines.put(line)
        finally:
            lines.put(None)

    Thread(target=read_requests, daemon=True, name="FM requests").start()
    while True:
        try:
            line = lines.get(timeout=auto_archive.POLL_SECONDS)
        except Empty:
            scout.watcher.poll(scout)
            continue
        if line is None:
            return
        yield line
        scout.watcher.poll(scout)


if __name__ == "__main__":
    import traceback
    # Let FM win scheduler contention, including during a large restore.
    if hasattr(os, "nice"):
        try:
            os.nice(5)
        except OSError:
            # Some application sandboxes lock scheduling priority.
            pass
    # Bulk JSON creates many short-lived acyclic objects. Avoid a cyclic
    # collection every few hundred allocations in this private worker.
    gc.set_threshold(100_000, 10, 10)
    scout=Scout()
    writer=CheckpointWriter()
    for line in worker_requests(sys.stdin, scout):
        try:
            request=json.loads(line)
            response=writer.submit(scout,request) if request.get("view")=="Checkpoint" else scout.respond(request)
            print(json.dumps(response,ensure_ascii=False,allow_nan=False,separators=(",",":")),flush=True)
        except Exception:
            traceback.print_exc()
            print(json.dumps({"error":"Cannot read scouting data. Check the Moneyball log."}),flush=True)
