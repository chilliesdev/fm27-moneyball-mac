#!/bin/bash
# Use the installed mod's existing APFS shadow and launcher.
set -euo pipefail
# Keep the normal FM preferences intact. Only layout tests request a small window.
if [[ "${1:-}" == --steam ]]; then
    mode=--steam
    export PATH=/usr/bin:/bin:/usr/sbin:/sbin PYTHONDONTWRITEBYTECODE=1
else
    case "$#" in
        1) mode=desktop ;;
        2) mode=$2; [[ "$mode" == --responsive || "$mode" == --aiwb-trace || "$mode" == --aiwb-native || "$mode" == --aiwb-role || "$mode" == --aiwb-steam ]] || exit 2 ;;
        *) echo "Usage: bash tools/visualiser/launch.sh /absolute/test.fm [--responsive|--aiwb-trace|--aiwb-native|--aiwb-role|--aiwb-steam]" >&2; exit 2 ;;
    esac
    test -f "$1"
fi
guard="$(cd "$(dirname "$0")" && pwd)/launch_guard.py"
if [[ "${FM27_QA_LAUNCH_PID:-}" != "$$" ]]; then
    exec python3 "$guard" "$0" "$@"
fi
if [[ "$mode" == --steam ]]; then
    shift
    exec /usr/bin/python3 -B "$(dirname "$guard")/steam.py" "$@"
fi
unset FM27_AIWB_PROFILE
if [[ "$mode" == --responsive ]]; then
    width=1152 height=720
else
    # AppKit reports points. Unity's Retina window dimensions use backing pixels.
    dimensions=$(/usr/bin/osascript -l JavaScript <<'JS'
ObjC.import("AppKit")
const display = $.NSScreen.mainScreen
const frame = display.visibleFrame
if (!frame) throw Error("No visible macOS desktop for FM27 Auto 44")
const content = $.NSWindow.contentRectForFrameRectStyleMask(frame, $.NSWindowStyleMaskTitled)
const scale = display.backingScaleFactor;
[Math.floor(content.size.width * scale), Math.floor(content.size.height * scale)].join(" ")
JS
    )
    read -r width height <<< "$dimensions"
    [[ "$width" =~ ^[1-9][0-9]*$ && "$height" =~ ^[1-9][0-9]*$ ]] || exit 2
fi
echo "FM27 Auto 44 window: ${width}x${height} ($mode)"
Q=/private/tmp/mb-prep-9e6f/auto44
GAME="$HOME/Library/Application Support/Steam/steamapps/common/Football Manager 27"
MOD="$GAME/FM27-BepInEx"
DATA="$HOME/Library/Application Support/Sports Interactive/Football Manager 27"
test -d "$MOD/shadow/fm.app"
test ! -e "$HOME/Library/Preferences/com.moneyball.auto44.plist"
test ! -L /private/tmp/mb-prep-9e6f
umask 077
mkdir -p /private/tmp/mb-prep-9e6f
test "$(stat -f %u /private/tmp/mb-prep-9e6f)" = "$(id -u)"
mkdir "$Q"
mkdir -p "$Q"/{home,BepInEx/plugins,data/games,data/Temporary}
cp -cR "$MOD"/{shadow,dotnet,run_fm27_bepinex.sh,fm27_doorstop.dylib} "$Q/"
cp -cR "$MOD/BepInEx"/{core,config,interop,patchers,unity-libs} "$Q/BepInEx/"
cp -c "$1" "$Q/data/games/Live Test.fm"
cp "$DATA/games/config.xml" "$Q/data/games/"
cat >"$Q/guard.sb" <<EOF
(version 1)
(allow default)
(deny file-write* (subpath "$Q/data/cloud") (subpath "$Q/backups") (subpath "$DATA") (subpath "$MOD") (subpath "$HOME/Library/Application Support/FM27 AIWB") (subpath "$HOME/Library/Application Support/Steam/userdata") (literal "$HOME/Library/Preferences/com.SportsInteractive.FootballManager27.plist"))
EOF
APP="$Q/shadow/FMAuto44.app"
mv "$Q/shadow/fm.app" "$APP"
plutil -replace CFBundleIdentifier -string com.moneyball.auto44 "$APP/Contents/Info.plist"
plutil -replace CFBundleName -string 'FM27 Auto 44' "$APP/Contents/Info.plist"
if [[ "$mode" == --aiwb-role || "$mode" == --aiwb-steam ]]; then
    # Unity's SerializedType.get_Value tries to load an absent Android
    # assembly on this Mac build. Avoid that startup exception in the clone.
    python3 tools/aiwb-trace/mac_assets.py "$APP" "$Q/BepInEx/interop"
fi
codesign --force --sign - --entitlements "$Q/shadow/ents.plist" "$APP"
sed -i '' '/^xattr -dr/d;s|SHADOW_APP="$SHADOW_DIR/$(basename "$APP")"|SHADOW_APP="$SHADOW_DIR/FMAuto44.app"|; /if \[ -n "$REASON" \]; then/a\
    exit 73
' "$Q/run_fm27_bepinex.sh"
grep -q 'SHADOW_APP="$SHADOW_DIR/FMAuto44.app"' "$Q/run_fm27_bepinex.sh"
grep -q 'exit 73' "$Q/run_fm27_bepinex.sh"
sed -i '' '/^# --- 4)/i\
[ "$RUN_APP" = "$MOD_DIR/shadow/FMAuto44.app" ] || exit 74
' "$Q/run_fm27_bepinex.sh"
grep -q 'exit 74' "$Q/run_fm27_bepinex.sh"
unset FM27_AIWB_NATIVE FM27_AIWB_ROLE
if [[ "$mode" == --aiwb-trace || "$mode" == --aiwb-native || "$mode" == --aiwb-role || "$mode" == --aiwb-steam ]]; then
    # Do not stage the tactic automation driver for AIWB clients.
    if [[ "$mode" != --aiwb-trace ]]; then export FM27_AIWB_NATIVE=1; fi
    if [[ "$mode" == --aiwb-role || "$mode" == --aiwb-steam ]]; then export FM27_AIWB_ROLE=1; fi
    FM27_BEPINEX_DIR="$Q/BepInEx" dotnet build tools/aiwb-trace -c Release -o "$Q/staging" \
        -p:UseSharedCompilation=false -p:NuGetAudit=false --disable-build-servers
    if [[ "$mode" != --aiwb-trace ]]; then
        xcrun clang -arch arm64 -dynamiclib tools/aiwb-trace/RoleScore.S tools/aiwb-trace/Inversion.c -o "$Q/staging/libAiwbScore.dylib"
    fi
    if [[ "$mode" == --aiwb-steam ]]; then
        mkdir "$Q/BepInEx/plugins/AIWB"
        cp "$Q/staging/"{AiwbTrace.dll,libAiwbScore.dylib} "$Q/BepInEx/plugins/AIWB/"
        cp "$MOD/BepInEx/plugins/moneyball.config.txt" "$Q/BepInEx/plugins/"
        if [[ "${FM27_QA_LOCAL_MONEYBALL:-}" == 1 ]]; then
            # Test both working-tree builds before updating the Steam install.
            FM27_BEPINEX_DIR="$Q/BepInEx" dotnet build mod/FM27MoneyballButton -c Release -o "$Q/staging/moneyball" \
                -p:UseSharedCompilation=false -p:NuGetAudit=false --disable-build-servers
            cp "$Q/staging/moneyball/FM27MoneyballButton.dll" "$Q/BepInEx/plugins/"
            for cache in moneyball.world.gz moneyball.live moneyball.fixtures; do
                file="$MOD/BepInEx/plugins/$cache"
                if [[ -f "$file" && ! -L "$file" ]]; then cp -c "$file" "$Q/BepInEx/plugins/"; fi
            done
            if [[ -n "${FM27_QA_TACTIC:-}" ]]; then
                test -f "$FM27_QA_TACTIC" && test ! -L "$FM27_QA_TACTIC" || exit 73
                mkdir -p "$Q/data/tactics"
                cp -c "$FM27_QA_TACTIC" "$Q/data/tactics/Live Test.fmf"
            fi
            shasum -a 256 "$Q/BepInEx/plugins/"{AIWB/AiwbTrace.dll,FM27MoneyballButton.dll}
        else
            cp "$MOD/BepInEx/plugins/FM27MoneyballButton.dll" "$Q/BepInEx/plugins/"
        fi
        export FM27_AIWB_PROFILE="$Q/data" PYTHONDONTWRITEBYTECODE=1
        printf '%s\n' 27.2.1.2536568 > "$Q/data/.aiwb-profile"
        PYTHONPATH=tools/aiwb-trace python3 -B -c 'import steam,sys; q=steam.Path(sys.argv[1]); steam.lock_games(q/"data", q/"backups")' "$Q"
    else
        cp "$Q/staging/AiwbTrace.dll" "$Q/BepInEx/plugins/"
    fi
else
    python3 tools/visualiser/build.py
    cp "$Q/staging/MatchQA.dll" "$Q/BepInEx/plugins/"
fi
python3 "$guard" --recheck
defaults export com.SportsInteractive.FootballManager27 "$Q/original.plist"
defaults import com.moneyball.auto44 "$Q/original.plist"
if [[ "$mode" == --aiwb-role && "${FM27_AIWB_2D:-}" == 1 ]]; then
    # Match QA only. Use the 2D Classic and Full Match settings observed
    # on 27.2.1 in the disposable client, including at kickoff.
    defaults write com.moneyball.auto44 CameraModeKey -string 8d33f29f-443b-420f-babb-70c5b0a288a4
    defaults write com.moneyball.auto44 HighlightModeKey -int 0
    defaults write com.moneyball.auto44 DynamicHighlightModeKey -int 0
    defaults write com.moneyball.auto44 ShowReplaysKey -int 0
    defaults write com.moneyball.auto44 LiveDuringHighlightSpeedKey -float 10
fi
export FM27_GAME="$GAME" CFFIXED_USER_HOME="$Q/home" HOME="$Q/home" TMPDIR="$Q/data/Temporary"
cd "$Q"
exec sandbox-exec -f "$Q/guard.sb" "$Q/run_fm27_bepinex.sh" --user_data_location="$Q/data" -logFile "$Q/player.log" -screen-fullscreen 0 -screen-width "$width" -screen-height "$height"
