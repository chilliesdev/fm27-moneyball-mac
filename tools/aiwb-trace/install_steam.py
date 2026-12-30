"""Install the tested AIWB build into an existing Moneyball Steam launcher."""
from datetime import datetime
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

import steam
from steam import MOD, ORIGINAL, PROFILE, check_folder, digest, require

HERE = Path(__file__).resolve().parent
VIS = HERE.parent / "visualiser"
sys.path.insert(0, str(VIS))
import launch_guard

LAUNCHER = MOD / "run_fm27_bepinex.sh"
BASE_SHA = "5bcf1fe89c2a880f5177d6aafef15f34cf5f8cf99ea8ec003eae933e2a6d9918"
GUARD = MOD / "AIWB"
PLUGINS = MOD / "BepInEx/plugins"
PLUGIN = PLUGINS / "AIWB"
RUNNER = MOD / "run_fm27_moneyball.sh"
BACKUPS = PROFILE.parent / "Steam Backups"
BUILT = HERE / "bin/Release/net6.0"


def copy(src, dst):
    require(not src.is_symlink() and not dst.exists() and not dst.is_symlink(), str(src))
    subprocess.run(["/bin/cp", "-cRp", src, dst], check=True)
    if src.is_file():
        require(not src.samefile(dst) and digest(src) == digest(dst), f"Copy failed: {src}")


def prepare_profile(src, data, live):
    data.mkdir()
    (data / "Temporary").mkdir()
    prefs = steam.preferences_root(data)
    prefs.mkdir(parents=True)
    for name in ["Preferences", "CustomGridCompositions", "TacticTeamSelectionTableViewCollectionOverview"]:
        if (src / name).exists():
            copy(src / name, prefs / name)
    for name in ["games", "editor data", "exported teams", "languages", "matches",
                 "player search filters", "tactics"]:
        if (src / name).exists():
            copy(src / name, data / name)
    if (src / "graphics").is_dir():
        (data / "graphics").symlink_to((src / "graphics").resolve())
    for item in (prefs / "Preferences").rglob("last_*.xml"):
        require(not item.is_symlink() and item.resolve() == item, "Redirected preference")
        raw = item.read_bytes()
        updated = raw.replace(os.fsencode(src / "games"), os.fsencode(live / "games"))
        if item.stem in ("last_save_method", "last_saved_career_method", "last_saved_career_like_method"):
            updated = b'<record><integer id="value" value="0"/></record>\n'
        if updated != raw:
            item.write_bytes(updated)
    hashes = {}
    for save in (src / "games").iterdir():
        clone = data / "games" / save.name
        require(not save.samefile(clone) and digest(save) == digest(clone), "Bad career copy")
        hashes[save.name] = digest(clone)
    (data / ".aiwb-profile").write_text(steam.VERSION + "\n")
    return hashes


def make_launchers(original, stage):
    # Preserve the stock QA launcher for scripts which clone it and rewrite the shadow name.
    anchor = 'MOD_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"\n'
    require(original.count(anchor) == 1, "Unsupported launcher")
    block = '''if [[ "$MOD_DIR" != /private/tmp/mb-prep-9e6f/auto44 ]]; then
  exec /bin/bash "$MOD_DIR/AIWB/launch.sh" --steam "$@" >>"$MOD_DIR/AIWB/launch.log" 2>&1
  exit 1
fi
'''
    entry = original.replace(anchor, anchor + block)
    # The pinned client can use only the existing Moneyball shadow.
    start = original.index("# Clear the download quarantine")
    end = original.index("# --- 4)", start)
    runner = original[:start] + '''[ "${FM27_AIWB_PROFILE:-}" != "" ] || exit 73
RUN_APP="$MOD_DIR/shadow/fm.app"
EXE="$RUN_APP/Contents/MacOS/$EXE_NAME"
[ -x "$EXE" ] || exit 74
''' + original[end:]
    for path, body in [(stage / LAUNCHER.name, entry), (stage / RUNNER.name, runner)]:
        path.write_text(body)
        path.chmod(0o755)
        subprocess.run(["/bin/bash", "-n", path], check=True)


def install(stage):
    require(digest(LAUNCHER) == BASE_SHA, "Unrecognised or already modified launcher")
    check_folder(PLUGINS)
    for path in [GUARD, PLUGIN, RUNNER, PROFILE, BACKUPS]:
        require(not path.exists() and not path.is_symlink(), f"Already exists: {path}")
    rollback = PROFILE.parent / datetime.now().strftime("Rollback-%Y%m%d-%H%M%S")
    rollback.mkdir()
    copy(LAUNCHER, rollback / LAUNCHER.name)
    for path in [PLUGINS / "FM27MoneyballButton.dll", *PLUGINS.glob("moneyball.*"),
                 Path.home() / "Library/Preferences/com.SportsInteractive.FootballManager27.plist"]:
        if path.exists():
            copy(path, rollback / path.name)
    print("Rollback folder", rollback, flush=True)
    make_launchers(LAUNCHER.read_text(), stage)
    guard, plugin = stage / "guard", stage / "plugin"
    guard.mkdir()
    plugin.mkdir()
    for src in [VIS / "launch.sh", VIS / "launch_guard.py", HERE / "steam.py"]:
        copy(src, guard / src.name)
    for name in ["AiwbTrace.dll", "libAiwbScore.dylib"]:
        copy(BUILT / name, plugin / name)
    hashes = prepare_profile(ORIGINAL, stage / "profile", PROFILE)
    (rollback / "original-files.json").write_text(json.dumps(hashes, indent=2))
    steam.snapshot(stage / "profile/games", stage / "backups")
    subprocess.run(["/usr/bin/sandbox-exec", "-p", steam.policy(ORIGINAL, PROFILE, BACKUPS),
                    "/usr/bin/true"], check=True)
    launch_guard.check()
    published = []
    try:
        for source, target in [(stage / "profile", PROFILE), (stage / "backups", BACKUPS),
                               (stage / RUNNER.name, RUNNER), (guard, GUARD), (plugin, PLUGIN)]:
            source.rename(target)
            published.append((source, target))
        manifest = {name: digest(MOD / name) for name in steam.ARTIFACTS}
        steam.check_build(MOD, manifest)
        (GUARD / "manifest.json").write_text(json.dumps(manifest, indent=2))
        (GUARD / "rollback.txt").write_text(str(rollback))
        (rollback / "entry.sha256").write_text(digest(stage / LAUNCHER.name))
        require(digest(LAUNCHER) == BASE_SHA, "Launcher changed during installation")
        launch_guard.check()
        (stage / LAUNCHER.name).replace(LAUNCHER)
    except Exception:
        for source, target in reversed(published):
            target.rename(source)
        raise
    print("Installed Steam AIWB. Local profile", PROFILE)


def update_plugins(stage):
    """Replace just the two managed plugins on an existing pinned install."""
    manifest = GUARD / "manifest.json"
    digest(manifest)
    original = json.loads(manifest.read_text())
    steam.check_build(MOD, original)
    updated = original.copy()
    sources = {
        PLUGIN / "AiwbTrace.dll": BUILT / "AiwbTrace.dll",
        PLUGINS / "FM27MoneyballButton.dll": HERE.parents[1] / "mod/FM27MoneyballButton/bin/Release/net6.0/FM27MoneyballButton.dll",
    }
    for target, source in sources.items():
        key = str(target.relative_to(MOD))
        copy(source, stage / target.name)
        updated[key] = digest(stage / target.name)
    if updated == original:
        print("Both plugins are already up to date.")
        return
    (stage / manifest.name).write_text(json.dumps(updated, indent=2))
    backup = PROFILE.parent / datetime.now().strftime("Plugin-backup-%Y%m%d-%H%M%S")
    backup.mkdir(mode=0o700)
    for target in [*sources, manifest]:
        copy(target, backup / target.name)
    print("Plugin backup", backup, flush=True)
    steam.check_build(MOD, original)
    require(json.loads(manifest.read_text()) == original, "Installation changed")
    launch_guard.check()
    replaced = []
    try:
        for target in [*sources, manifest]:
            (stage / target.name).replace(target)
            replaced.append(target)
        steam.check_build(MOD, json.loads(manifest.read_text()))
    except BaseException:
        for target in reversed(replaced):
            copy(backup / target.name, stage / target.name)
            (stage / target.name).replace(target)
        raise
    print("Updated AIWB and Moneyball. Start FM27 through Steam.")


def rollback_install(stage):
    backup = Path((GUARD / "rollback.txt").read_text())
    check_folder(backup)
    require(backup.parent == PROFILE.parent and digest(backup / LAUNCHER.name) == BASE_SHA,
            "Invalid rollback")
    require(digest(LAUNCHER) == (backup / "entry.sha256").read_text(), "Launcher has changed")
    copy(backup / LAUNCHER.name, stage / LAUNCHER.name)
    dest = backup / "removed"
    dest.mkdir()
    launch_guard.check()
    (stage / LAUNCHER.name).replace(LAUNCHER)
    for src, name in [(PLUGIN, "plugin"), (RUNNER, RUNNER.name), (GUARD, "guard")]:
        src.rename(dest / name)
    print("Restored Moneyball. Kept AIWB careers and backups separate.")


def main():
    actions = {(): install, ("--rollback",): rollback_install, ("--update",): update_plugins}
    action = actions.get(tuple(sys.argv[1:]))
    require(action, "Use --update to update both plugins or --rollback to restore Moneyball")
    os.umask(0o077)
    fd = launch_guard.acquire()
    try:
        launch_guard.check()
        PROFILE.parent.mkdir(mode=0o700, exist_ok=True)
        check_folder(PROFILE.parent)
        with tempfile.TemporaryDirectory(dir=PROFILE.parent) as stage:
            action(Path(stage))
    finally:
        os.close(fd)


if __name__ == "__main__":
    try:
        main()
    except launch_guard.UnsafeLaunch as error:
        sys.exit(f"FM27 installation blocked. {error}. Quit FM27 before updating.")
