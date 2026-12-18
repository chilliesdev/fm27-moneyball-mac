# Moneyball 5.8.3 feature audit

The [control guide](README.md#web-app-features-in-fm27) shows where to find each action. This audit covers the scouting workflows in `scouting/app/index.html`, `app.js` and `modules/`. The standalone app remains available. The table combines earlier in-game checks with automated tests. The [5.8.3 retest](PERFORMANCE.md) covered the scan, Continue, background updates, Squad and the league menu.

| Workflow | FM27 implementation | Check |
| --- | --- | --- |
| Select a save, refresh data and switch seasons | The career supplies live totals. Update Archive lists saves, asks for confirmation and runs one background import at a time. | Read five seasons. Tested import scheduling and completion with a simulated process. |
| First scan, reload and match updates | FM27 supplies the player list and fixture calendar. The worker accepts changes before anyone opens scouting. | Measured a first minute without caches and a reload of 171,442 players. Checked 3,266 players after Continue. |
| Position tabs, search suggestions and squad profiles | All eight groups, full player search, other profiles and club rosters | Queried all groups against Hull City data. Tested players outside the filters. |
| Multiple filters, counts, numeric limits and squad exceptions | Edit Search, Quick Filters, removable conditions and saved searches | Checked the Premier League preview and results in FM27. Tested the squad limit at 299 and 300 minutes. |
| Gender and league groups | Men and Women use separate comparison groups. League filters include playable leagues, regions and division levels. | Tested gender separation, direct player reports, promotion links and league and club choices. |
| Competition totals | All competitions uses live club data. The other competition choices use a matching season archive. | Tested missing, zero and nonzero values and rejection of future archive dates. |
| Role selection and custom formulas | Position and role defaults, three scoring methods, weighted metrics, inverted direction, availability, preview and presets | Changed a weight in FM27 and checked the preview. Tested missing, zero and nonzero values. |
| Peer groups and league translation | Dynamic pool, age peers, rate adjustment, target league and projected ranking | Checked the same role in the table and report. Tested missing projections and same-league results. |
| Table layout, sorting and CSV | Column sets by position, percentiles, multiple sort keys, expanded table and two CSV modes | Checked numbered sort priorities and selected-column export in FM27. The automated Shift-click replaced the first sort. Use the Multi-sort switch to add keys. |
| Scatter graph | Presets, axis controls, group means, quadrants, benchmark, legend, labels, hover, zoom, table below and PNG | Matched preset lists against the web source. Tested zoom, label placement and missing values. Checked the split display in FM27. |
| Player dialog, comparisons and history | Ordered navigation, profile facts, copy name, role fit, statistics, pins, radar and progression | Stepped between players in FM27 and compared two players across seasons. Tested missing years and duplicate IDs. |
| Shortlist, notes and recovery | Saved player details, search, position, sort, selection, compare, clear, undo and CSV | Tested restoring a cleared list, missing players and note export. |
| Views and preferences | Named views, update, rename, restore, undo deletion, theme, keyboard help and FM navigation | Tested saved state and checked theme switching and report navigation in FM27. |

## Data and navigation

- Live club totals and dated league totals can differ. To reproduce a web ranking, select the same archive, position, role, filters and scoring settings. A missing value has no percentile and contributes nothing to a role score. A measured zero remains zero.
- FM27 provides navigation, portraits and badges. Saved views hold search settings in place of browser links. Existing browser notes, shortlists and preferences stay in browser storage.
- Old archives without a search index expose the players present in their position files. Moneyball skips ambiguous IDs to avoid attaching another player's record.

## Repeat the checks

Run these checks from the repository root after [installing Moneyball](README.md#setup). The Python tests need permission to open a temporary loopback port. The installation checks compare the Release DLL with the installed DLL, expect Moneyball to be the only DLL directly in `BepInEx/plugins/`, and use `/usr/bin/python3` with Pillow for image checks. For a custom install, set `FM27_BEPINEX_DIR` as for the build.

```sh
.venv/bin/python -m unittest discover -s tests/unit
.venv/bin/python tests/e2e/test_m1_mod.py
dotnet run --project tests/native
```

On the configured Mac, 95 Python tests, 37 installation checks and 19 native checks passed. The .NET SDK warned that the native test target `net6.0` is out of support. These commands do not launch FM27, measure frame rates or run the standalone browser suite.

## Check a career in FM27

Use a separate copy of the career for tests that advance time. Keep the original save unchanged. Check `FM27-BepInEx/BepInEx/LogOutput.log` after each run.

1. **First scan** — Look for `World start` with zero restored players, then `Finding players`. `World ready` means the worker responded. It can show zero players while discovery is still running. Check `World pass` for the player count, incomplete records and errors. Incomplete records trigger retries.
2. **Reload** — With a complete matching cache, look for `Fixture restore` with `0 world player checks`. Compare the player count with `World ready`. A separate `Fixture calendar restored` line gives the team count. Moneyball can rebuild a missing calendar without repeating the player scan.
3. **Background updates** — With the scouting tab closed, click **Continue** on the copy before a set of fixtures. Look for `Continue · pausing scouting`, then `Fixture updates` and `World pass` after the game clock advances. Compare the candidates, checked players, changed records, incomplete records and errors. A clock change without a match can yield zero changes.
4. **Scouting** — Open **MONEYBALL**. Check the date and minutes filter. Compare a league's preview count with the applied results. Open a player report and compare the live club totals with FM27 for the same competitions.

For the frame measurements and their limits, see the [performance report](PERFORMANCE.md).
