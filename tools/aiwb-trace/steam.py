"""Local AIWB career protection for the existing FM27 Moneyball launcher."""
import hashlib
import json
import os
from pathlib import Path
import plistlib
import subprocess
import sys
import tempfile

SUPPORT = Path.home() / "Library/Application Support"
MOD = SUPPORT / "Steam/steamapps/common/Football Manager 27/FM27-BepInEx"
ORIGINAL = SUPPORT / "Sports Interactive/Football Manager 27"
PROFILE = SUPPORT / "FM27 AIWB/Steam"
VERSION = "27.2.1.2536568"
PENDING = ".awaiting-aiwb"
NATIVE = "Contents/PlugIns/game_plugin.bundle/Contents/MacOS/game_plugin"
ARTIFACTS = (
    "BepInEx/plugins/AIWB/AiwbTrace.dll", "BepInEx/plugins/AIWB/libAiwbScore.dylib",
    "BepInEx/plugins/FM27MoneyballButton.dll", "BepInEx/core/BepInEx.Unity.IL2CPP.dll",
    "shadow/fm.app/" + NATIVE, "shadow/fm.app/Contents/Frameworks/GameAssembly.dylib",
    "run_fm27_moneyball.sh", "fm27_doorstop.dylib", "AIWB/launch.sh",
    "AIWB/launch_guard.py", "AIWB/steam.py",
)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    require(path.is_file() and path.resolve() == path, f"Missing or redirected file: {path}")
    sha = hashlib.sha256()
    with path.open("rb") as src:
        for block in iter(lambda: src.read(1024 * 1024), b""):
            sha.update(block)
    return sha.hexdigest()


def check_build(mod, manifest):
    for app in [mod.parent / "fm.app", mod / "shadow/fm.app"]:
        info = plistlib.loads((app / "Contents/Info.plist").read_bytes())
        require(info["CFBundleShortVersionString"] == VERSION, "Unsupported FM27 version")
    require(not subprocess.check_output(["/usr/bin/find", mod.parent / "fm.app", "-newer",
                                         mod / "shadow/.stamp", "-print", "-quit"]),
            "FM27 updated. Check role compatibility before using AIWB careers.")
    for name in ARTIFACTS:
        require(manifest[name] == digest(mod / name), f"Changed FM27 component: {name}")


def check_folder(path):
    require(path.is_dir() and path.resolve() == path and path.stat().st_uid == os.getuid(),
            f"Untrusted directory: {path}")


def snapshot(games, backups):
    # Keep two pre-launch revisions so one partial game save cannot displace both.
    backups.mkdir(mode=0o700, exist_ok=True)
    check_folder(backups)
    for save in games.iterdir():
        require(not save.is_symlink() and save.is_file() and save.stat().st_nlink == 1,
                f"Unexpected games entry: {save.name}")
        if save.suffix.lower() != ".fm":
            continue
        require(save.stat().st_size > 0, f"Empty career: {save.name}")
        target = backups / save.name
        if target.exists() and digest(target) == digest(save):
            continue
        # Never overwrite a previous backup until the new clone is verified.
        with tempfile.TemporaryDirectory(dir=backups) as temp:
            clone = Path(temp) / save.name
            subprocess.run(["/bin/cp", "-cnp", save, clone], check=True)
            require(digest(clone) == digest(save), "Backup verification failed")
            if target.exists():
                previous = backups / "previous"
                previous.mkdir(mode=0o700, exist_ok=True)
                check_folder(previous)
                old = Path(temp) / "older"
                subprocess.run(["/bin/cp", "-cnp", target, old], check=True)
                require(digest(old) == digest(target), "Previous backup verification failed")
                old.replace(previous / save.name)
            clone.replace(target)


def lock_games(data, backups):
    check_folder(data)
    require((data / ".aiwb-profile").read_text().strip() == VERSION, "Unknown AIWB profile")
    games, pending = data / "games", data / PENDING
    require(not games.is_symlink() and not pending.is_symlink(), "Redirected careers")
    if pending.exists():
        # The last launch stopped before the plugin activated. Never merge
        # another set of saves into that session or erase unexpected files.
        check_folder(pending)
        if games.exists():
            check_folder(games)
            require(all(p.name == "config.xml" and p.is_file() and not p.is_symlink()
                        for p in games.iterdir()), "Two career folders. Both were preserved.")
        snapshot(pending, backups)
        return
    check_folder(games)
    snapshot(games, backups)
    games.rename(pending)


def preferences_root(data):
    return data / "home/Library/Application Support/Sports Interactive/Football Manager 27"


def policy(original, data, backup):
    def protected(path):
        return "(deny file-write* (subpath " + json.dumps(str(path), ensure_ascii=False) + "))"
    saves = json.dumps(str(data / "games"), ensure_ascii=False)
    pending = json.dumps(str(data / PENDING), ensure_ascii=False)
    backups = json.dumps(str(backup), ensure_ascii=False)
    originals = json.dumps(str(original / "games"), ensure_ascii=False)
    return "\n".join([
        "(version 1)", "(allow default)", protected(original), protected(backup),
        protected(data / "cloud"), protected(preferences_root(data) / "cloud"),
        protected(SUPPORT / "Steam/userdata"), protected((original / "graphics").resolve()),
        f"(deny file-read* (subpath {originals}) (subpath {backups}))",
        f'(deny file-read-data (require-all (subpath {pending}) (regex #"[.][fF][mM]$")))',
        f'(deny file-write* (require-all (regex #"[.][fF][mM]$") (require-not (subpath {saves}))))',
    ]) + "\n"


def main(args):
    import launch_guard
    require(Path(__file__).resolve() == MOD / "AIWB/steam.py", "Unexpected launcher location")
    require(not os.environ.get("FM27_NO_SHADOW"), "Moneyball shadow is required")
    require(not any("user_data_location" in arg.lower() or arg.lower().endswith(".fm")
                    for arg in args), "Open local careers from the FM menu")
    manifest = json.loads((MOD / "AIWB/manifest.json").read_text())
    check_build(MOD, manifest)
    backup = PROFILE.parent / "Steam Backups"
    for folder in (PROFILE / "home", PROFILE / "Temporary", preferences_root(PROFILE)):
        check_folder(folder)
    rules = policy(ORIGINAL, PROFILE, backup)
    # Reuse the inherited guard including its second process/resource check.
    launch_guard.main(["--recheck"])
    lock_games(PROFILE, backup)
    launch_guard.main(["--recheck"])
    os.environ.update(FM27_AIWB_NATIVE="1", FM27_AIWB_ROLE="1", FM27_AIWB_PROFILE=str(PROFILE),
                      FM27_GAME=str(MOD.parent), PYTHONDONTWRITEBYTECODE="1",
                      FM27_AIWB_REAL_HOME=str(Path.home()), HOME=str(PROFILE / "home"),
                      CFFIXED_USER_HOME=str(PROFILE / "home"), TMPDIR=str(PROFILE / "Temporary"))
    os.execv("/usr/bin/sandbox-exec", ["sandbox-exec", "-p", rules, "/bin/bash",
             str(MOD / "run_fm27_moneyball.sh"), *args, "--user_data_location=" + str(PROFILE)])


if __name__ == "__main__":
    import launch_guard
    try:
        main(sys.argv[1:])
    except (ValueError, KeyError, OSError, subprocess.SubprocessError, launch_guard.UnsafeLaunch) as error:
        sys.exit(f"FM27 AIWB launch stopped. {error}")
