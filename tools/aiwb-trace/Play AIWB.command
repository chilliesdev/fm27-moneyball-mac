#!/usr/bin/env python3
"""Run a copy of a local AIWB test career through the shared launcher."""
from datetime import datetime
import filecmp
from pathlib import Path
import subprocess
import sys
import time


def main():
    repo = Path(__file__).resolve().parents[2]
    archive = Path.home() / "Documents/FM27 AIWB Tests"
    candidates = [p for p in archive.glob("session-*/*.fm")
                  if p.resolve() == p and p.is_file() and p.stat().st_size]
    candidates.sort(key=lambda p: (p.name == "Live Test.fm", -p.stat().st_mtime, p.name))
    saves = []
    for path in candidates:
        # Archives include the input copy. Keep any distinct manual saves
        # under that same name, even if the file sizes and dates coincide.
        if path.name == "Live Test.fm" and any(filecmp.cmp(path, p, shallow=False) for p in saves):
            continue
        saves.append(path)
    if not saves:
        sys.exit("No local AIWB test saves. See mod/AdvancedInvertedWingBack/README.md.")
    print("FM27 AIWB • isolated test careers")
    for number, path in enumerate(saves, 1):
        stamp = datetime.fromtimestamp(path.stat().st_mtime)
        print(f"{number:2}. {path.stem}   {stamp:%Y-%m-%d %H:%M}   {path.parent.name}")
    choice = input("Select a number or press Return to cancel. ").strip()
    if not choice:
        return
    if not choice.isdecimal() or not 1 <= int(choice) <= len(saves):
        sys.exit("No matching save. FM was not started.")
    print("Load Local → Live Test. Use Save Game As with a new local name.")
    print("Quit in FM and keep this window open until the archive check finishes.", flush=True)
    started = time.time_ns()
    archive = [sys.executable, "tools/aiwb-trace/archive.py"]
    try:
        subprocess.run(["/bin/bash", "tools/visualiser/launch.sh", str(saves[int(choice)-1]), "--aiwb-role"],
                       cwd=repo, check=True)
    except subprocess.CalledProcessError as error:
        if error.returncode not in (-11, 139):
            raise
        print("FM crashed. Checking for completed shutdown before recovery.", flush=True)
        subprocess.run([*archive, "--quit-fault", str(started)], cwd=repo, check=True)
        sys.exit("FM exited abnormally. Check the retained session above.")
    subprocess.run(archive, cwd=repo, check=True)


if __name__ == "__main__":
    try:
        main()
    except (EOFError, KeyboardInterrupt, OSError, subprocess.CalledProcessError):
        sys.exit("Stopped. Check the messages above. Keep any remaining test files.")
