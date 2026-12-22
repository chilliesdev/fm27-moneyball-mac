"""Watch FM's local saves and publish only complete, matching season imports."""
from __future__ import annotations

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time

if __package__:
    from . import build_moneyball as mb, competition_data as splits
else:
    import build_moneyball as mb, competition_data as splits

POLL_SECONDS = 3
SETTLE_SECONDS = 9
SKIPPED = 3
BUSY = 4
FUTURE = 5


def fingerprint(path):
    stat = path.stat()
    return stat.st_mtime_ns, stat.st_size, stat.st_ino


def latest(folder):
    path = folder / "index.json"
    if not path.exists():
        return {}
    index = json.loads(path.read_bytes())
    if not index["seasons"]:
        return {}
    for row in index["seasons"]:
        if row["season"] == index["latest_season"]:
            return row
    raise ValueError("Cannot identify the latest archive")


class SaveWatcher:
    """Runs on the worker's event loop, even when the game sends no requests."""

    def __init__(self, games=None):
        self.games = games or mb.DEFAULT_GAMES_DIR
        self.pending = None
        self.ignored = set()
        self.running = None
        self.deferred = {}
        self.started_on = None
        self.failures = {}
        self.next_poll = 0
        self.revision = None

    def poll(self, scout, now=None):
        now = time.monotonic() if now is None else now
        if now < self.next_poll:
            return
        self.next_poll = now + POLL_SECONDS
        try:
            self._poll(scout, now)
        except (OSError, ValueError, KeyError, TypeError) as exc:
            # A missing directory or a transient file-system error must not
            # interrupt live queries or trigger a tight loop.
            self.next_poll = now + 30
            print(f"Archive watch: {exc}", file=sys.stderr)

    def _poll(self, scout, now):
        scout.archive_status()
        if scout.archive_job is not None or not scout.date or not scout.club or len(scout.squad) < 3:
            return
        folder = scout.folder
        index = folder / "index.json"
        revision = fingerprint(index) if index.exists() else ()
        if revision != self.revision:
            # A previous worker may have finished its import after FM reloaded.
            if self.revision is not None:
                scout.invalidate_archive()
            self.revision = revision
            self.ignored.clear()
            self.deferred.clear()
            self.failures.clear()
        current = latest(folder)
        if current and current["in_game_date"] > scout.date:
            return
        for save in mb.list_fm_saves(self.games):
            if save["mtime"] <= current.get("save_mtime", 0):
                break
            path = Path(save["path"])
            stamp = fingerprint(path)
            key = (path, stamp, scout.club)
            if not stamp[1] or key in self.ignored or self.deferred.get(key, "") >= scout.date:
                continue
            if not self.pending or self.pending[0] != key:
                self.pending = key, now
            elif now - self.pending[1] >= SETTLE_SECONDS:
                args = dict(date=scout.date, club=scout.club, squad=sorted(scout.squad), stamp=stamp)
                scout.archive_job = subprocess.Popen(
                    [sys.executable, str(Path(__file__).resolve()), str(path), json.dumps(args)],
                    stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=sys.stderr)
                self.running = key
                self.started_on = scout.date
                scout.archive_name = path.name
                scout.archive_start = now
                self.pending = None
            return
        self.pending = None

    def finished(self, code):
        key = self.running
        self.running = None
        if code == BUSY:
            return
        if code == FUTURE:
            # FM can finish an autosave before the new day's statistics
            # arrive. Reconsider the file once the live date advances.
            self.deferred[key] = self.started_on
        elif code == SKIPPED:
            self.ignored.add(key)
        elif code:
            self.failures[key] = self.failures.get(key, 0) + 1
            if self.failures[key] >= 3:
                self.ignored.add(key)
            else:
                self.next_poll = time.monotonic() + 30


def matches_career(snapshot, expected, previous):
    if snapshot["managed_club_img_id"] != expected["club"]:
        return False
    if previous and (previous["club_img_id"] != expected["club"] or
                     previous.get("manager_name") != snapshot["manager_name"]):
        return False
    roster = set(expected["squad"])
    players = snapshot["split_sources"][1]
    matches = {str(p.unique_id) for p in players.values()
               if str(mb._player_effective_club_uid(p)) == snapshot["managed_uid"]
               and str(p.unique_id) in roster}
    return len(matches) >= 3


def publish(stage, save, stat, snapshot):
    """Install generated files only. Roll back failed writes before removing staging."""
    source = stage / "season"
    target = mb.SEASONS_DIR / snapshot["season_key"]
    files = [(p, target / p.relative_to(source)) for p in source.rglob("*") if p.is_file()]
    files += [(p, mb.APP_DATA_DIR / p.name) for p in (stage / "app").glob("*.json")]
    # Install metadata after the data it describes and commit the index last.
    files.sort(key=lambda pair: pair[0].name == "meta.json")
    backups = stage / "previous"
    backups.mkdir()
    installed = []
    try:
        for i, (new, dest) in enumerate(files):
            dest.parent.mkdir(parents=True, exist_ok=True)
            old = None
            if dest.exists():
                old = backups / str(i)
                os.link(dest, old)
            new.replace(dest)
            installed.append((dest, old))
        mb._update_seasons_index(save, stat, snapshot)
    except BaseException:
        for dest, old in reversed(installed):
            if old is None:
                dest.unlink(missing_ok=True)
            else:
                old.replace(dest)
        raise


def import_save(save, expected):
    if (save.is_symlink() or save.parent.resolve() != mb.DEFAULT_GAMES_DIR.resolve()
            or save.suffix.lower() != ".fm" or fingerprint(save) != tuple(expected["stamp"])):
        return SKIPPED
    stat = save.stat()
    current = latest(mb.SEASONS_DIR)
    if stat.st_mtime <= current.get("save_mtime", 0):
        return SKIPPED
    previous = {}
    if current:
        previous = json.loads((mb.SEASONS_DIR / current["season"] / "data" / "meta.json").read_bytes())
        if previous["club_img_id"] != expected["club"]:
            return SKIPPED
    with mb.fmsave.open(save) as fm:
        day = fm.info.game_date
        if not day or day.isoformat() < current.get("in_game_date", ""):
            return SKIPPED
        if day.isoformat() > expected["date"]:
            return FUTURE
    snapshot = mb._load_save_snapshot(save, *mb.load_fm27_names(), include_splits=True)
    if not matches_career(snapshot, expected, previous):
        return SKIPPED
    if not snapshot["players_by_uid"] or (not snapshot["stats_agg"] and
                                            current.get("season") == snapshot["season_key"]):
        raise ValueError("Incomplete season data")
    with tempfile.TemporaryDirectory(prefix=".building-", dir=mb.SEASONS_DIR) as folder:
        stage = Path(folder)
        meta = mb.write_archive(save, stat, snapshot, stage / "season", stage / "app")
        data = stage / "season" / "data"
        tables = splits.location(data, meta)
        tables.mkdir()
        clubs, players, stats = snapshot.pop("split_sources")
        splits.write_tables(tables, clubs.values(), players.values(), stats)
        if fingerprint(save) != tuple(expected["stamp"]):
            return SKIPPED
        publish(stage, save, stat, snapshot)
        # A split index is a regenerable cache of one save, about 140 MB.
        # Retain the current version and never remove other seasons or backups.
        if previous.get("season") == meta["season"]:
            live = mb.SEASONS_DIR / meta["season"] / "data"
            old = splits.location(live, previous)
            if old != splits.location(live, meta) and old.is_dir() and not old.is_symlink():
                shutil.rmtree(old, ignore_errors=True)
    return 0


if __name__ == "__main__":
    try:
        os.nice(10)
    except OSError:
        pass
    try:
        with mb.archive_lock(wait=False):
            sys.exit(import_save(Path(sys.argv[1]), json.loads(sys.argv[2])))
    except BlockingIOError:
        sys.exit(BUSY)
