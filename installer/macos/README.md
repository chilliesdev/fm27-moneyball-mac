# Build the optional Moneyball installer

Use an Apple silicon Mac with Xcode command line tools, Python 3.14 and pip. These tools are for packaging only. Run the commands from the repository root.

```bash
work="$(mktemp -d)"
python3.14 installer/macos/build.py --cache "$work/cache" --output "$work/out"
bash tests/installer/test.sh "$work/out/Moneyball-5.8.3-Installer-macOS.zip"
```

The first build downloads the published 5.8.3 DLL, Astral's standalone CPython and license notices, fmsave and Pillow. The build checks the SHA-256 of each input. Reuse the cache for offline builds. The worker and icon come from this checkout. Keep them in sync with the release DLL.

The app targets macOS 13 or later. The build uses an ad hoc signature. It does not sign with Developer ID or submit the app for notarization. BepInEx is a separate download.

The test checks the extracted app signature, then compiles the same Swift installation code against temporary FM27 folders. It covers missing files, launcher permissions, installation, upgrades, worker queries and recovery after a failed plugin write. It does not start FM27 or change Steam settings.
