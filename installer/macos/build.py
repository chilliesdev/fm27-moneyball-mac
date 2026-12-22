"""Build the offline Apple silicon installer with Python 3.14 and Xcode tools."""
import argparse
from hashlib import sha256
from pathlib import Path
import plistlib
import shutil
import subprocess
import sys
import tarfile
import tempfile

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
VERSION = "5.8.3"
PLUGIN = "FM27MoneyballButton.dll"
NAME = f"Moneyball-{VERSION}-Installer-macOS"
PYTHON = ("https://github.com/astral-sh/python-build-standalone/releases/download/"
          "20261215/cpython-3.14.11%2B20261215-aarch64-apple-darwin-")
WHEELS = {
    "fmsave-0.21.0-py3-none-any.whl": "6dde712eaaed32b2cfdc034beac23dffd46342e8e2c44fbb6e93afc4fdd8ca64",
    "pillow-13.0.0-cp314-cp314-macosx_11_0_arm64.whl": "d9b0a2bee3f3e03e9f29057aedb807dbf1e1d96ee1b9d0f422d9db6c8583271d",
}


def run(*args):
    subprocess.run(args, check=True)


def fetch(path, url, digest):
    if not path.exists():
        run("curl", "--fail", "--location", "--retry", "2", "--output", path, url)
    if sha256(path.read_bytes()).hexdigest() != digest:
        raise ValueError(f"Unexpected SHA-256 for {path}")
    return path


def pack_runtime(cache, stage, output):
    archive = fetch(cache / "python.tar.gz", PYTHON + "install_only_stripped.tar.gz",
                    "31560ea435133f1f81691492e56a84471e618ce242a835eb87e24c79c57c993c")
    notices = fetch(cache / "full.tar.zst", PYTHON + "pgo%2Blto-full.tar.zst",
                    "3a6941beec77f6dae5163b514498f3e802557e9a19c1147d5c8654a327c7c273")
    with tarfile.open(archive) as tar:
        tar.extractall(stage, filter="data")
    with tarfile.open(notices, mode="r|zst") as tar:
        for entry in tar:
            if entry.name.startswith("python/licenses/") and entry.isfile():
                tar.extract(entry, stage, filter="data")
    if not (stage / "python/licenses/LICENSE.cpython.txt").is_file():
        raise ValueError("Python license notices missing")

    wheels = cache / "wheels"
    if not all((wheels / w).exists() for w in WHEELS):
        run(sys.executable, "-m", "pip", "download", "--only-binary=:all:", "--no-deps",
            "--dest", wheels, "fmsave==0.21.0", "Pillow==13.0.0")
    verified = stage / "wheels"
    verified.mkdir()
    for name, expected in WHEELS.items():
        path = verified / name
        shutil.copyfile(wheels / name, path)
        if sha256(path.read_bytes()).hexdigest() != expected:
            raise ValueError(f"Unexpected wheel {name}")
    run(stage / "python/bin/python3.14", "-I", "-m", "pip", "install", "--no-index",
        "--no-compile", "--no-deps", "--find-links", verified, "fmsave==0.21.0", "Pillow==13.0.0")

    scouting = stage / "scouting"
    scouting.mkdir()
    for name in ("build_moneyball.py", "live_scout.py", "competition_data.py", "auto_archive.py",
                 "scatter_presets.json", "scout_guide.json"):
        shutil.copyfile(REPO / "scouting" / name, scouting / name)
    shutil.copyfile(REPO / "LICENSE", stage / "LICENSE")

    def clean(info):
        if "__pycache__" in Path(info.name).parts:
            return None
        info.mtime = info.uid = info.gid = 0
        info.uname = info.gname = ""
        return info

    with tarfile.open(output, "w:gz", compresslevel=5) as tar:
        for name in ("python", "scouting", "LICENSE"):
            tar.add(stage / name, arcname=name, filter=clean)


def build(cache, output, bepinex=None):
    cache.mkdir(parents=True, exist_ok=True)
    output.mkdir(parents=True, exist_ok=True)
    dll = fetch(cache / PLUGIN,
                f"https://github.com/chilliesdev/fm27-moneyball-mac/releases/download/v{VERSION}/{PLUGIN}",
                "c2009767fa3a6a811d82149c91f885c98bc8f10171d5828375ef73678ff7596a")
    with tempfile.TemporaryDirectory() as td:
        temp = Path(td)
        app = temp / "Moneyball Installer.app"
        contents = app / "Contents"
        assets = contents / "Resources"
        assets.mkdir(parents=True)
        (contents / "MacOS").mkdir()
        (contents / "Info.plist").write_bytes(plistlib.dumps(dict(
            CFBundleExecutable="Installer", CFBundleName="Moneyball Installer",
            CFBundleIdentifier="com.fm27.moneyball.installer", CFBundlePackageType="APPL",
            CFBundleShortVersionString=VERSION, CFBundleVersion=VERSION,
            LSMinimumSystemVersion="13.0", NSHighResolutionCapable=True)))
        run("swiftc", "-swift-version", "5", "-target", "arm64-apple-macos13.0", "-O",
            "-module-cache-path", cache / "modules", HERE / "Install.swift", HERE / "Steam.swift", HERE / "main.swift",
            "-o", contents / "MacOS/Installer")
        if bepinex:
            # Never source this from a game directory. Only the original ZIP is accepted.
            if sha256(bepinex.read_bytes()).hexdigest() != "3e51b8a93d66991c13af2fe2d411b5cf6b7b4f43253fca0d9885b134d420d879":
                raise ValueError("Unexpected FM27 BepInEx archive")
            shutil.copyfile(bepinex, assets / "FM27-BepInEx-macOS-arm64-20261202.zip")
        shutil.copyfile(dll, assets / PLUGIN)
        shutil.copyfile(REPO / "mod/FM27MoneyballButton/moneyball-icon.png", assets / "moneyball-icon.png")
        pack_runtime(cache, temp / "payload", assets / "runtime.tar.gz")
        run("codesign", "--force", "--sign", "-", app)
        run("codesign", "--verify", "--deep", "--strict", app)
        dest = output / (NAME + ("-LocalWithBepInEx.zip" if bepinex else ".zip"))
        run("ditto", "-c", "-k", "--norsrc", "--keepParent", app, dest)
        print(dest, sha256(dest.read_bytes()).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--bepinex", type=Path, help="Include the original FM27 BepInEx ZIP for private use")
    args = parser.parse_args()
    build(args.cache.resolve(), args.output.resolve(), args.bepinex)
