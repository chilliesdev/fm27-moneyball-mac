# Capture FM27 role positions on a Mac

The catalogue and replay utilities below are for historical analysis only. Their data lives under `tools/visualiser/replay`. The live plugin does not load their exports. For the current checks see [live Match Preparation](../../docs/match-preparation.md).


This is a QA tool for build 27.2.1.2536568. It changes tactics in one disposable client. The normal Moneyball DLL contains the measurements and reader only. It never runs the capture driver.

## Start a test client

Use the repository root. The Mac needs Steam running, the existing FM27 BepInEx APFS shadow, a .NET SDK, Python 3 and an **absolute** path to a local test career. Run one QA client at a time. Use a disposable copy. The launcher creates a private app ID, home, user data directory and preferences. It denies writes to the normal game data, mod, Steam user data and FM preference file. It stops if the disposable directory or test preferences exist.

```sh
bash tools/visualiser/launch.sh "$TEST_CAREER"
```

The launcher holds one shared lock across test copies. It stops if FM27 is running, another launch is in progress, memory pressure is above green, free space in `/private/tmp` is 8 GiB or less, or a check fails. It never closes a game. Wait for normal exit and repeat the checks. Never delete the lock file. Run `python3 tools/visualiser/launch_guard.py --check` to check without starting a client.

For a new private launcher such as Skydive, copy the guard entry from `launch.sh` before any preparation. Set `guard` to the absolute path of `launch_guard.py` before changing HOME. Run `python3 "$guard" --recheck` immediately before launch. Keep the existing save, signing and isolation checks.

Auto 44 opens windowed at the available desktop size, allowing for the menu bar, Dock and title bar. Only for small responsive layout tests, append `--responsive` to request 1152 × 720.

In the clone load **Live Test**, open **Tactics**, select **Both** and leave both pitches visible. Use a complete starting XI. Do not save or advance. Run the following in a second shell. Use live team reference indices from this session, one integer per line in the clubs file. The source team is the subject. Its next opponent is the requester of the scout report. The tool never changes manager.

```sh
Q=/private/tmp/mb-prep-9e6f/auto44
cp "$CLUB_IDS" "$Q/clubs"
grep 'active=True' "$Q/results"
echo snapshot > "$Q/request"
# Wait for original and the eleven selection IDs in results.
test -s "$Q/original"
touch "$Q/crosscheck"
echo sweep > "$Q/request"
```

Wait for four rows per club in sweep.tsv. Check the player IDs, roles, fixtures and team IDs before capture. Use audit.HEAD for the header. If a source is absent, investigate before generating jobs. Preserve the original baseline for repeat audits. Reusing a changed baseline can skip already covered roles.

```sh
PYTHONPATH=tools/visualiser python3 -c 'from audit import HEAD; print(*HEAD, sep="\\t")' > "$Q/source.tsv"
cat "$Q/sweep.tsv" >> "$Q/source.tsv"
python3 tools/visualiser/jobs.py "$Q/source.tsv" > "$Q/ordered"
python3 tools/visualiser/run.py "$Q/ordered" --restore "$Q/original" --long-subjects $(awk -F '\t' '$22==105 {print $1}' "$Q/source.tsv" | sort -u)
```

The run drives the native drag targets and role menus. Each assignment contains IP position, IP role, OOP position and OOP role. A zero means that there is no valid assignment to apply. The tool never requests that role. It verifies all eleven applied rows before both reads of the grid. It repeats the paired jobs in reverse order and repeats the independent attacking jobs from other defensive contexts. Control jobs use complete source tactics. A new request never overwrites a raw file. A pause file in the QA directory stops the driver between operations. Remove the file to resume within the timeout.

For this audit, use the archived original baseline and pass `--long-subjects 533 526` to reproduce the 105 m checks. The live reader switches dimensions for both sides only when FM sends an out-of-bounds projection. Measurements at other dimensions cannot be reused.

## Validate and export

Use the files produced in this run. Omit optional batches that were never requested. Keep raw recordings separate from the shipped catalogue. Never include reset jobs, exploratory runs or unverified lineups.

```sh
python3 tools/visualiser/test_capture.py "$Q/ordered" "$Q/pairs.raw"
python3 tools/visualiser/export.py "$Q/ordered" "$Q/verified.tsv" \
  "$Q"/{pairs,repeat,single,reverse,long,long-repeat,context,long-context}.raw \
  --source "$Q/source.tsv" --controls "$Q/control-jobs"
```

Review every exclusion. The export replaces a catalogue, so retain the baseline and raw runs for any earlier layouts that you want to keep. Use a separate worktree for a new batch. Copy the verified TSV to mod/FM27MoneyballButton/PreparationCaptures.tsv and run the native tests. Rebuild the QA candidate with build.py. With the test client closed, replace only its plugins/MatchQA.dll with staging/MatchQA.dll. Launch the same isolated client under the same guard, or use a fresh test copy. Run a second sweep with the new reader. Archive each sweep before starting another.

```sh
python3 tools/visualiser/audit.py "$Q/source.tsv" "$Q/new-sweep.tsv" "$Q/clubs.csv" "$Q/verified-sources.tsv"
dotnet run --project tests/native/ArchiveTests.csproj
dotnet build mod/FM27MoneyballButton -c Release
```

The audit checks a fixed denominator and reports each source per club. P is a direct live match, S a live matching role and sided position, R a recording and a dash an unavailable position. Manual edits and formation diagrams have no value in these counts.

Exit only the test client without saving. Archive the job lists, results and raw measurements. Remove only the disposable directory and the private com.moneyball.auto44 preference domain after confirming that this client has stopped. Never install MatchQA.dll into the normal client.

## Reproduce an audit after predictions change

First compare two live sweeps. Compare both to the fixed baseline by fixture, team, person ID, role, sided slot and source. Keep any changed report as a separate job. The extended input file may use a distinct job label for that report, for example ReportB. This is an audit label only. Measure the new job twice with the original tactic restored between setups. Preserve results as new.raw and new-repeat.raw. For the December audit, run from the repository root with R set to the evidence directory.

```sh
python3 tools/visualiser/export.py "$R/auto-extended.tsv" "$Q/verified.tsv" \
  "$R"/auto-{pairs,repeat,single,reverse,long,long-repeat,context,long-context,new,new-repeat}.raw \
  --source "$R/auto-inputs.tsv" --controls "$R/auto-control-jobs.tsv"
cmp "$Q/verified.tsv" "$R/auto-catalogue.tsv"
python3 tools/visualiser/check_feeds.py "$R/auto-live.tsv" "$R/auto-alternatives.tsv" "$Q/feeds.csv"
python3 tools/visualiser/replay_reports.py "$R/exact-clubs.tsv" "$R/auto-live.tsv" \
  "$R/exact-frames.tsv" "$Q/fixed.tsv"
python3 tools/visualiser/audit.py "$R/exact-clubs.tsv" "$Q/fixed.tsv" "$Q/comparison.csv"
```

The replay tool accepts changed reports with a complete, unambiguous archived projection at 100.58 × 75 m. It checks the original count before using the new measurements. Report replay results separately from current live readings. The comparison preserves all 176 rows. It does not replace the game’s current report.

## Replay the follow-up checks

Use the archived December evidence directory as R. Run from the worktree root. delay.py verifies all nine controls, checks restoration, writes normalized copies of the five target samples and rebuilds the catalogue in memory. It compares the result with the production TSV. reconcile.py checks the fresh eight rows, finds all affected lineups in each 44-club snapshot and replays the affected sources with the production placement code. These commands rewrite derived audit files only.

```sh
python3 tools/visualiser/residual.py "$R" "$R/residual-points.csv"
python3 tools/visualiser/delay.py "$R"
python3 tools/visualiser/reconcile.py "$R"
python3 tools/visualiser/residual.py "$R" "$R/residual-updated.csv" --updated
```

To check a new session, first make a new isolated client and snapshot as above. Keep the original evidence separate. Use these two archived job lists only if the starting XI and bindings agree. The last job in each batch restores the test tactic. Run from the Tactics screen in Both mode.

```sh
cmp "$Q/original" "$R/residual-original"
touch "$Q/diagnose"
PYTHONPATH=tools/visualiser python3 - "$R" <<'PY'
from pathlib import Path
from run import ROOT, execute
from validate import require
import sys
archive = Path(sys.argv[1])
require((ROOT/'original').read_bytes() == (archive/'residual-original').read_bytes(), 'different tactic')
for batch, name in [('start','drift'), ('batch','after')]:
    execute(ROOT, name, (archive/('residual-' + batch)).read_text().splitlines())
PY
```

Keep context.tsv, results, original and both raw files. The diagnose flag adds a three-second delay before the second read. Compare each selection ID and both role links before reusing a sample. Check the starting and final states against the new snapshot. An unanswered instruction query means the instruction is unknown. Never replace prior readings with new ones. Include all matching runs in the export. A new session can invalidate an earlier result even if the delayed reads agree.

## Check causes of variation

Use a fresh guarded test client. After the snapshot, create diagnose and experiment in the disposable directory. The experiment reverses both possession and ball request order on the delayed read and logs player traits. To exchange two selected players in the attacking shape, send "exchange FROM TO" to request with the two occupied position masks. Wait for DONE. Check both IDs and the full tactic after every action. Repeat the exchange to restore. Never use a swapped XI as an independent repeat. The exporter now rejects a changed selection across setups for the same job.

For a controlled test record a baseline, change one native setting, capture again and restore the setting. Verify the control values in the instruction card. The team tactic bindings do not expose every instruction. Verify that all 18 zone callbacks arrive twice. A timeout or incomplete grid invalidates that attempt. Keep any partial file separate and retry in a fresh client. The December evidence includes the full controls, original source inputs and individual experiment labels.

```sh
python3 tools/visualiser/experiments.py "$R"
python3 tools/visualiser/check_feeds.py "$R/cause-live.tsv" "$R/cause-alternatives.tsv" "$R/cause-feeds.csv"
python3 tools/visualiser/replay_reports.py "$R/exact-clubs.tsv" "$R/cause-live.tsv" "$R/exact-frames.tsv" "$R/cause-fixed.tsv"
python3 tools/visualiser/audit.py "$R/residual-fixed.tsv" "$R/cause-fixed.tsv" "$R/cause-clubs.csv"
```

The experiment script checks the role masks, order, ball coordinates, IDs, dimensions, UI choices and delayed responses. It compares the catalogue with the same export plus the five new matching controls. Intervention measurements never supply board defaults.
