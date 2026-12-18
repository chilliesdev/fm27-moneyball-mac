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

## Test BepInEx setup

Use the original [FM27 BepInEx ZIP](https://sortitoutsi.net/media/3998550/download) from codexx01. Keep it zipped. Pass it as the second test argument to check the real archive, a modified copy, a fresh install and a second install with another plugin present.

```bash
loader="$HOME/Downloads/FM27-BepInEx-macOS-arm64-20261202.zip"
bash tests/installer/test.sh "$work/out/Moneyball-5.8.3-Installer-macOS.zip" "$loader"
```

The public build contains no BepInEx binaries. The app opens the author's download page and checks the ZIP size and SHA-256 before extraction. When updating the accepted ZIP, check its contents and update the package name and digest in both the app and build script. Update the size in the app and test both builds.

For a private offline installer, add `--bepinex "$loader"` to the build command. This produces a separate `-LocalWithBepInEx.zip`. Keep that file local. First launch still needs internet access.

Steam tests use temporary profiles. The app writes only after the user selects **Set Launch Option** with Steam closed. It saves the old file beside the original as `localconfig.vdf.moneyball-<id>.bak`. To undo the launcher setting, clear the FM27 launch option in Steam.
