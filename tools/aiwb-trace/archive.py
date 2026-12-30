"""Retain AIWB test saves after the isolated client exits. Never start FM."""
from contextlib import closing
import hashlib
import os
from pathlib import Path
import plistlib
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "visualiser"))
import launch_guard

ROOT = Path("/private/tmp/mb-prep-9e6f/auto44")
DOMAIN = "com.moneyball.auto44"


def digest(path):
    result = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            result.update(chunk)
    return result.hexdigest()


def regular(root, path):
    if (not path.is_file() or path.resolve() != path or not path.is_relative_to(root)
            or path.stat().st_uid != os.getuid()):
        raise ValueError(f"Unexpected file {path}")
    return path


def sources(root):
    if root.resolve() != root or root.stat().st_uid != os.getuid():
        raise ValueError("Unexpected test directory")
    plugin = regular(root, root / "BepInEx/plugins/AiwbTrace.dll")
    log = regular(root, root / "BepInEx/LogOutput.log")
    if not plugin.stat().st_size or b"AIWB selector active in isolated client." not in log.read_bytes():
        raise ValueError("Cannot confirm an AIWB role session")
    games = root / "data/games"
    regular(root, games / "Live Test.fm")
    if games.resolve() != games or any(not p.is_file() for p in games.iterdir()):
        raise ValueError("Unexpected games directory. Preserve the test copy for inspection.")
    return [regular(root, p) for p in games.iterdir()] + [log, regular(root, root / "player.log")]


def retain(root, destination):
    files = sources(root)
    destination.mkdir(parents=True, exist_ok=True, mode=0o700)
    folder = Path(tempfile.mkdtemp(prefix="session-", dir=destination))
    print("Archive", folder, flush=True)
    for path in files:
        target = folder / path.name
        subprocess.run(["/bin/cp", "-cn", path, target], check=True)
        if target.is_symlink() or digest(target) != digest(path):
            raise ValueError(f"Copy check failed for {path.name}")
    return folder


def check_stopped():
    launch_guard.check_clients(subprocess.check_output(
        ["/bin/ps", "-axww", "-o", "pid=,comm="], text=True, timeout=5))


def main():
    with closing(os.fdopen(launch_guard.acquire(), "r+b")):
        check_stopped()
        folder = retain(ROOT, Path.home() / "Documents/FM27 AIWB Tests")
        check_stopped()
        pref = Path.home() / f"Library/Preferences/{DOMAIN}.plist"
        if pref.exists():
            subprocess.run(["/usr/bin/defaults", "delete", DOMAIN], check=True)
            if pref.exists():
                if pref.is_symlink() or plistlib.loads(pref.read_bytes()) != {}:
                    raise ValueError("Test preferences still in use")
                pref.rename(folder / "empty.plist")
        subprocess.run(["/usr/bin/trash", ROOT], check=True)
        print("Verified archive. Test client moved to Trash.")


if __name__ == "__main__":
    try:
        main()
    except (launch_guard.UnsafeLaunch, ValueError, OSError, subprocess.SubprocessError) as error:
        sys.exit(f"Stopped archive. {error}")
