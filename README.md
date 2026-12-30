# FM27 Moneyball Scout (macOS Apple Silicon)

[**Optional macOS installer**](https://github.com/chilliesdev/fm27-moneyball-mac/releases/download/v5.8.3/Moneyball-5.8.3-Installer-macOS.zip) · [**Moneyball 5.8.3 manual ZIP**](https://github.com/chilliesdev/fm27-moneyball-mac/releases/download/v5.8.3/Moneyball-5.8.3-macOS.zip) · [Latest release](https://github.com/chilliesdev/fm27-moneyball-mac/releases/latest)

Scout players, compare reports and track your shortlist inside FM27. You can play while the player list updates.

## Setup

### Optional installer app

Use an Apple silicon Mac with FM27 on Steam. The installer needs macOS 13 or later. The [FM27 BepInEx author](https://sortitoutsi.net/content/78080/fm27-bepinex-6-il2cpp-for-macos-apple-silicon-latest-macos-no-game-files-modified) recommends the latest macOS. Python is included. No Terminal commands are needed.

1. Quit FM27 and Steam. [Download the installer ZIP](https://github.com/chilliesdev/fm27-moneyball-mac/releases/download/v5.8.3/Moneyball-5.8.3-Installer-macOS.zip), unzip it and open **Moneyball Installer.app**.
2. Check the game folder and select **Install**. For a custom Steam library, use **Choose Folder** to select the folder that contains `fm.app`.
3. **If BepInEx is missing**, select [**Download BepInEx**](https://sortitoutsi.net/media/3998550/download) in the app, then **Slow Download** on Sortitoutsi. Leave the original ZIP in Downloads. Moneyball checks the file, unpacks it and installs both parts. If you saved it elsewhere, select **Choose ZIP**. Keep `FM27-BepInEx-macOS-arm64-20261202.zip` zipped, even if your browser offers to extract it.
4. Select **Set Launch Option** if offered. This backs up Steam settings and adds the FM27 command. If BepInEx already works, select **Done**. For manual setup, copy the command into **Steam → Football Manager 27 → Properties → General → Launch Options**. Save any existing options first.
5. Start FM27 through Steam. The first BepInEx launch needs internet access and can take several minutes. Load a career and select **MONEYBALL**.

The installer keeps existing BepInEx files and other mods. Automatic Steam setup needs one Steam profile, an existing FM27 entry and an empty launch option. The app offers manual setup if it cannot safely update Steam.

The app has an ad hoc signature and no Apple notarization. If macOS blocks it, use the manual ZIP below. You can delete the installer after setup. Keep `~/Library/Application Support/FM27 Moneyball/` in place.

### Manual ZIP

You need an Apple silicon Mac, FM27 on Steam, Python 3.12 or later and an internet connection for installation. If you use Homebrew, you can install Python with `brew install python@3.14`. The ZIP works without the .NET SDK.

1. If BepInEx is missing, [download FM27 BepInEx 6 for Apple silicon](https://sortitoutsi.net/media/3998550/download). Select **Slow Download** for the free ZIP. Follow the [one-time setup](#set-up-bepinex-once), then quit FM27.
2. Extract the [manual ZIP](https://github.com/chilliesdev/fm27-moneyball-mac/releases/download/v5.8.3/Moneyball-5.8.3-macOS.zip). Move the whole `Moneyball-5.8.3-macOS` folder to your home folder. In Finder, press **⌘⇧H** to open it.
3. Open Terminal and run these commands. For a custom Steam library, follow the [custom path instructions](#custom-steam-library) first.

   ```bash
   cd "$HOME/Moneyball-5.8.3-macOS"
   bash ./install.sh
   ```

4. Wait for **Installed Moneyball 5.8.3**. Start FM27 through Steam, load a career and select **MONEYBALL** on the top bar. For a player report, open a player in **Squad** and select **Moneyball**.

**Keep the extracted folder in place.** FM27 uses the Python worker in that folder. If you move it, quit FM27 and run the installer again from the new location.

[Screenshots](#screenshots) · [First scan and updates](#first-scan-and-updates) · [Controls](#controls) · [Troubleshooting](#troubleshooting) · [Performance tests](PERFORMANCE.md)

## Features

- **Moneyball** on the top bar shows your current first team, position rankings, player search and shortlist.
- **Moneyball** in the player navigation bar shows role scores, per-90 metrics, a radar chart, league totals, comparisons and career history.
- **Scouting tools** include filters, adjustable scoring, league projections, custom columns, saved views and CSV and PNG exports.
- **League archive** uses [fmsave](https://github.com/rhiever/fmsave) to read existing saves. Historical snapshots stay on this Mac. The standalone dashboard remains optional.

## Screenshots

Moneyball 5.8.3 inside FM27 during a Hull City career. Select any screenshot to see it at full size.

[![Moneyball report on Matteo Pérez Vinlöf’s FM27 profile with a radar chart, role scores and percentiles](docs/screenshots/5.8.3/player-report.jpg)](docs/screenshots/5.8.3/player-report.jpg)

| First team | Player rankings |
| --- | --- |
| [![Hull City’s first team with the 900-minute filter applied](docs/screenshots/5.8.3/squad.jpg)](docs/screenshots/5.8.3/squad.jpg) | [![Moneyball rankings for 1,132 full-backs and wing-backs in playable leagues](docs/screenshots/5.8.3/rankings.jpg)](docs/screenshots/5.8.3/rankings.jpg) |
| **Scatter graph** | **Player comparison** |
| [![Expected assists and tackles per 90 minutes for the same 1,132 players](docs/screenshots/5.8.3/scatter.jpg)](docs/screenshots/5.8.3/scatter.jpg) | [![Matteo Pérez Vinlöf and Jorge Salinas compared in the attacking wing-back role](docs/screenshots/5.8.3/compare.jpg)](docs/screenshots/5.8.3/compare.jpg) |

## Set up BepInEx once

These steps apply to the manual ZIP and source builds. The [installer app](#optional-installer-app) can install BepInEx and set the Steam launch option for you.

Skip this step if `FM27-BepInEx/BepInEx/interop/` already contains the FM27 assemblies.

1. [Download FM27 BepInEx 6 for Apple silicon](https://sortitoutsi.net/media/3998550/download) from Sortitoutsi. Select **Slow Download** for the free ZIP. [Publisher’s instructions](https://sortitoutsi.net/content/78080/fm27-bepinex-6-il2cpp-for-macos-apple-silicon-latest-macos-no-game-files-modified).
2. Unzip and place `FM27-BepInEx/` beside `fm.app` in your Steam FM27 directory. The default path is
   `~/Library/Application Support/Steam/steamapps/common/Football Manager 27/FM27-BepInEx/`
3. Make the launcher executable. The command below uses the default Steam library.
   ```bash
   chmod +x "$HOME/Library/Application Support/Steam/steamapps/common/Football Manager 27/FM27-BepInEx/run_fm27_bepinex.sh"
   ```
4. In **Steam → Football Manager 27 → Properties → General → Launch Options**, enter the full path in quotes followed by `%command%`. Replace `YOUR_USERNAME` with your Mac account name.
   ```text
   "/Users/YOUR_USERNAME/Library/Application Support/Steam/steamapps/common/Football Manager 27/FM27-BepInEx/run_fm27_bepinex.sh" %command%
   ```
5. Start FM27 through Steam with internet access. The first launch can take several minutes. Wait for the main menu, then quit FM27. Check for `Chainloader startup complete` in `FM27-BepInEx/BepInEx/LogOutput.log`.

Return to the [manual ZIP instructions](#manual-zip).

### Custom Steam library

For the manual ZIP or a source build outside the default Steam folder, set `FM27_BEPINEX_DIR` in the same Terminal window before running the installer. Replace the example path with the folder that contains `core` and `interop`.

```bash
export FM27_BEPINEX_DIR="/Volumes/Games/steamapps/common/Football Manager 27/FM27-BepInEx/BepInEx"
```

## Update or disable the plugin

- **Update** — Quit FM27 and repeat [setup](#setup). The app keeps preferences, player caches and its own archive. If you switch from a manual install, copy the contents of the old `scouting/seasons` folder into the empty `~/Library/Application Support/FM27 Moneyball/seasons/` folder before your first import. For manual upgrades, copy the old `scouting/seasons` folder into the new `scouting` folder.
- **Disable Moneyball** — Quit FM27 and move `FM27MoneyballButton.dll` out of `BepInEx/plugins/`. Restart FM27. Move the DLL back while FM27 is closed to enable it again.

## Build from source

Skip this section if you used either download. See [installer build and tests](installer/macos/README.md) to package the app. To build the plugin yourself, install the .NET SDK (`brew install dotnet`) and Python 3.12 or later (`brew install python@3.14`). [Set up BepInEx](#set-up-bepinex-once) first.

```bash
git clone https://github.com/chilliesdev/fm27-moneyball-mac.git
cd fm27-moneyball-mac
./install.sh --skip-build
```

The installer creates `.venv`, installs `fmsave` and Pillow, then builds and installs the plugin if it finds `interop` and `dotnet`. **`--skip-build` skips only the archive import during installation.** To import the most recently modified local save during installation, run `./install.sh` without the flag. You can also [choose a save in FM27](#season-archive) later.

If the installer reports `Skipping mod build`, check the SDK and the BepInEx path. Once both are ready, run the plugin build from the repository root.

```bash
./mod/FM27MoneyballButton/build.sh
```

## Usage

### First scan and updates

You can play during the scan. Your first team and the open profile have priority. The initial **900+ minutes** filter can hide players early in the season. Remove the minutes chip to see them. Players without minutes have no score. A dash means unavailable. A zero is an observed zero.

| What you see | What it means |
| --- | --- |
| **Finding players** or **Provisional** | The list or checks are incomplete. Rankings can change. A large career can take a long time to scan. |
| **Cached** | Moneyball is checking saved rankings. Open a report to check that player first. |
| **Live** | The latest scan is complete. Match checks continue with the tab closed. |
| **Last updated** | The date shows the last complete data. You can keep scouting while Moneyball checks for changes. |
| **Match results** or **Retrying** | No complete data is available yet. Moneyball is checking recent results or repeating incomplete reads. |

When you click **Continue**, Moneyball pauses new requests for two seconds. It waits while FM27 reports that it is processing. After the game clock settles, Moneyball checks teams due to play. It reads both lineups, removes duplicate players and checks minutes and appearances before requesting full statistics. It can check a roster if a lineup is missing or several days have passed. It checks teams without a scheduled fixture when the game date changes.

After **Continue**, rankings, reports, search and charts use the same complete data until all checks pass. Moneyball then updates all views together. If a check fails, the previous data stays available while Moneyball retries. The first scan still shows progress when there is no complete cache.

Your squad, the open report, visible players, shortlisted players and comparisons get priority. Open a report to check a transfer or a correction that did not change minutes or appearances. Player and fixture reads share a time limit. Moneyball reduces work after a slow frame.

**On reload**, a matching player cache restores players and league filters together. If an older cache lacks league groups, Moneyball loads them from FM27 when you open scouting. You can use **All leagues** and **Current league** while the other filters load. The selected filter applies automatically when ready. A new career or a new season in July can trigger a full scan. Moneyball retries silent ranges of person IDs. When the same career has an older player list, Moneyball checks those player IDs first. It then scans the gaps for new players. During a long scan, it saves completed statistics every 4,096 updates. After a restart, the count starts again. Moneyball checks each player against FM before reusing saved statistics.

In the [Hull City test](PERFORMANCE.md), 5.8.3 found 1,608 players in the first minute. On a normal restart it restored 171,442 cached players in 3.22 seconds. The test measured a small frame-time cost. It did not time a complete first scan.

### Season archive

Live rankings use all club competitions. While FM27 is running, Moneyball checks the local FM27 games folder every three seconds, even with the scouting page closed. It starts a background import after a new or changed `.fm` file stays the same size and modification time for nine seconds. This includes manual saves, **Save As** and rotating autosaves. It ignores FM's overwrite backup. If you save again during an import, Moneyball checks the newest save next. If you quit before detection, it checks again when you load the career.

Moneyball reads the save without changing it. It checks the active club, squad, manager and game date before replacing the season archive. An older game date or a different career needs a manual import. The existing archive stays available during processing. Open or refresh Moneyball to see progress and the updated date.

To select a save manually, choose **Actions → Update Archive** from the results table. Choose a local save and confirm **Replace the archive for this season?** Each import replaces that season's snapshot in `scouting/seasons/`. Other seasons remain available. Select a dated archive from **Current season**. To return to live data, select **Current season** again.

For live reports, Moneyball can store a compact `.profiles` file beside each position archive. It rebuilds that file when the archive changes or the file is unreadable. Dated season views use the full tables.

Adjusted attacking and defensive rates use the player's minutes and 450 minutes at the position average. Team shares use the current squad in the selected competition before search filters. Goal share requires five players. Expected goal and assist shares also require 2,700 squad minutes. The live calculation uses the team's archived possession when available. Otherwise, it estimates possession from completed passes if at least four teams in the league have enough data.

Save the game after upgrading to refresh the goalkeeper and match data. Shots faced and xG prevented per shot use the save's overall club figures only when the player, club, minutes, saves and goals conceded match. A new match can make these fields unavailable until the next import. If the live goalkeeper chart has no matched samples, it can use dated league data for both axes.

Available minutes and points per game need a league table. Rating volatility needs five rated matches. Home, away and big-game ratings each need three qualifying matches. FM retains detailed match histories for only some players. A missing denominator, including zero attempts, gives a dash and no score. A failed attempt can still give a real zero.

### Player filters and competitions

- After a loan recall, **All competitions** can show the last recorded stats from the loan club until FM reports an appearance for your club. The report footer identifies the club and date. These figures require a matching record from the same season. They do not count toward your club’s totals. The position rank is an estimate.
- On a player report, use **Score against** to select a league group. It starts with the Player Search group. Changing it keeps your search intact and recalculates scores for the displayed position. The peer count shows the scoring sample. Position rank includes all players with a score in that group. **Est.** shows where a player from outside the group would rank if included.
- In **Compare → Add player**, players in the same position appear in this order — your club, your shortlist, then everyone else. You can still compare players from outside the scoring group.
- Hover over a statistic name to see its meaning and scoring direction. For a per-90 rate, divide the total by minutes played and multiply by 90. In the projection row, the arrow leads from the current value to the estimate. **Change** is the difference in score points.
- **Men** or **Women** starts with your managed squad’s gender and defaults to Men. Rankings, role scores, position ranks, percentiles and comparisons use the player’s own gender. A direct FM profile uses that player’s gender even if search is set to the other group. Older caches collect missing gender data once in the background.
- **All leagues** includes your current league, the country of that league, playable leagues, Europe and outside Europe. **Europe · top 5** covers England, France, Germany, Italy and Spain. Choose their second divisions alone or both tiers together. **Europe · top divisions** and **Europe · second divisions** cover the wider region. Moneyball uses FM27’s division lists and promotion links. The highest-reputation league is the fallback for a nation without a list. Second tiers require a division entry or a promotion or relegation link.
- **Edit Search → League** lists leagues in the selected group. Search by country or league. Tick several leagues, select **Done**, then choose clubs within those leagues. Removing the league restriction keeps selected clubs. Changing to a different league removes incompatible clubs. **Cancel** discards edits. **Add Condition** includes appearances, goals, assists and average rating.
- **Project to** on a report, in the table or on the graph starts with the managed league. Choose another league to see the projected role score, change, average rating and non-penalty xG plus xA per 90. In your own league the model uses the managed club’s strength. In another league it uses average club strength. Changing the destination leaves the search population unchanged. A same-league projection keeps the current values. The model uses the matching men's archive and the current position and scoring settings. A dash means data is missing.
- Selecting a role in **Role suitability** keeps the displayed position. Use the position buttons to switch positions.
- **All competitions** shows live club totals. **League**, **Cup**, **Continental**, **International** and **Non-competitive** use the dated archive because FM27’s live competition rows lack minutes. Moneyball prepares the competition index in the background from a matching save. If the source file changed or the data is unavailable, use **Actions → Update Archive** and select a save from the current season at or before the current game date. If a cup search has no results, try **Any minutes**. No appearance in the selected competition means no grade.
- The league archive excludes women’s clubs. Archived market details can be missing for women. League projections use the men's archive only.

### Web app features in FM27

See the [feature audit and checks](MONEYBALL_PARITY.md) for the scope, data differences and test coverage.

| Task | In-game control |
| --- | --- |
| Use the web age, value, minutes and reputation limits | Select **Quick Filters → Web app defaults**. **Relax default caps** removes the age, value and reputation limits. |
| Find a player outside the results | Type at least two characters. Suggestions below **Other profiles** are outside the current criteria. Use **Squad profiles** after choosing a club or league to see players without enough minutes. |
| Choose who counts | **Edit Search** shows counts beside filter choices. Counts ignore the open condition. **Include my squad** caps the minimum minutes for your players at 300 and skips other numeric limits. Search terms, leagues, clubs and other selections still apply. **Exclude my squad** hides your players. Leave both off to apply all limits to everyone. |
| Sort on several fields | Select the first column, enable **Multi-sort**, then select the next column. The numbers show priority. Disable Multi-sort and select a column to start over. |
| See the graph and results together | Select **Scatter Graph → Table below**. Hover over a point for player details. Select **Actions → Expand table** to hide the filter rows. |
| Change appearance or recover work | **Actions** has light and dark themes, keyboard help, last view, and undo for the latest shortlist change or deleted view. **Overview** saves views. Applied columns are stored by position. |
| Change a formula | Select **Overall** or the active role. Search by metric name, filter by category, change direction and adjust weights in steps of 0.1. Use **Set** or Return after typing. Save under the same preset name to update the method and weights. |
| Compare profiles | Open a report from the table to use **Prev** and **Next**. Use **Copy name** and **Pin compare** in the report. Pins follow the position. **Compare** shows a value and score per player. **Position radar** adds position defaults. **Global scores** changes only the role breakdown. |
| Compare seasons | **Progression** shows two position metrics and the active score, or a chosen metric and the score. It compares the first other player. A dated position snapshot takes priority over basic career totals. Missing observations leave gaps. |
| Export results | **Actions → Export table columns** follows the selected columns. **Export CSV** includes all scalar fields. Shortlist exports include notes. A saved snapshot cannot contribute to current grades. |
| Check archive data | Save in FM27 for an automatic update. **Actions → Update Archive** opens the manual save picker. Choose a dated season for the full league dataset, including metrics absent from the live feed. |

Moneyball stores views, presets, notes, shortlist snapshots and appearance settings on this Mac under `BepInEx/plugins/moneyball.preferences.json`. Browser storage stays separate. FM27 handles player portraits, club badges and back/forward history.

### Match Preparation

In FM27, select **Tactics → Match Preparation** or **MONEYBALL → Match Preparation**. The board also opens from the Match Preparation card, Team Selection and Team News. Use **Refresh** for a new read. The board also checks for changes while open and on return from a profile.

Before kickoff the board reads the managed club's next match directly from FM27. It needs no save import. The home team attacks to the right. Use the lineup menu next to **Refresh** to change the opponent lineup. Each option shows its source. An asterisk marks a board number when FM has no shirt number. A dash means unavailable.

- **Opponent XI** uses **Fixture XI** once FM supplies the match lineup. Before that, it uses the first complete source in this order. **Opposition Report**, **Projected XI**, **Visualiser XI**, then **Last XI**. **Estimated XI** uses the squad when all four are incomplete.
- Select **Tactical data** in the opponent panel for FM’s expected formation, style and instructions. These describe the scouting report, including during a match.
- **Projected XI** keeps FM’s own projected starters, positions and roles. Amber badges in the lineup flag an FM role that conflicts with its slot menu. No other role replaces it.
- **Visualiser XI** lists the people and roles returned by FM’s Visualiser. Its own positions need two matching reads for each zone. A separate tactic is labelled on the board.
- **Last XI** reads the previous match’s starting tactic. The eleven player IDs must match FM’s starting lineup. Substitutes are excluded. Each lineup keeps separate moves and drawings. Existing edits remain under **Projected XI** or **Visualiser XI**. An **!** marks an unplaced player. Select the player to see any role conflict and the roles available in FM.
- During a match, open **Tactics → Match Preparation → Live pitch**. The board reads both teams and the ball from FM’s current match frame. Arrows show the direction of attack. The role selector changes the labels for both sides. It does not change play or infer possession.
- Pause for a stable frame. During a replay or a delay, **Last confirmed** shows the previous frame and its match time. A change of players or red cards replaces it with the current formation until FM verifies the new frame. **Refresh** keeps the lineup visible while it updates.
- Pause **Live pitch** and select **Tactics board**. The board copies both teams, the ball and the direction of play at the displayed engine time. Drag players and draw on that frame. The ball stays fixed. **Reset frame** clears the moves and drawings. **Undo** can reverse a reset.
- You can switch views during the same pause. The board keeps these edits in memory until play resumes, the frame changes, you refresh or you close the board. Phase preview keeps its own plans.
- Select **Phase preview** for [verified Visualiser positions](docs/match-preparation.md), manual moves and drawings. This is also the pre-match view. **Formation view** keeps the selected opponent XI on the pitch when the zone lacks verified positions. In a match, it also shows your current XI if FM supplies a distinct position for each player in that possession state. Live pitch and the preview keep separate positions.
- Select **In Possession** or **Out of Possession** for your club. **Build-up**, **Progression** (middle third) and **Final Third** pair with **High Press**, **Mid Block** and **Low Block** for the defending team. **Overview** removes the third highlight.
- Select **Zones** and click a pitch square to set the ball zone. Both teams move. Select **Whole third** or the same phase to return. On small screens, the grid icon selects a zone.
- **Names** and **Roles** switch each label independently. Turn both off to leave just team colours and numbers. The panel icon beside **Zones** hides or shows the lineups. Small windows use team tabs.
- Select a player on the pitch or in **Starting XI** to see both roles, available traits and season statistics. In career Tactics, use **Open profile** for the full FM27 player page. Use FM’s Back arrow to return. **Lineups** closes the player details.
- **Absentees & doubts** shows FM’s team news for this fixture. A missing report is marked unavailable. A player who appears in the previous match can be unavailable for the next one.
- Select a player to see the position source. **Formation view** stays fixed when the ball moves. **Estimated slots** identifies positions filled from the squad or an open formation slot. Reset shape removes manual moves.
- **Unplaced** lists players with no verified point. Drag a name from the strip onto the pitch to place it manually. **Moved** counts edits. When labels overlap, a line connects the label to the actual position.
- In **Move**, select a marker to see the player’s profile. Drag it to move. Clicking empty space does nothing.
- Select **Pass**, **Run**, **Curve** or **Line**, choose a colour and drag on the pitch or click two points. **Erase** removes the drawing you select. **Undo** reverses the last edit on this board.
- **Reset shape** returns the players to their starting positions and keeps the drawings. Moneyball stores edits separately for each fixture, phase, ball zone and team in possession in its local preferences when FM supplies the career identity.

Select **×** or press **Escape** to return to FM27. If the lineup menu is open, **Escape** closes it first. Board edits never change the game tactics, lineups or career.

#### Position sources

FM27 supplies a role and position for each possession state. The board requests all nine ball zones for each state. A whole third uses its central zone. Overview uses the middle zone. FM must supply the stadium pitch length and width in metres. Before Team News, the opposition is a prediction. From Team News onward, the board requires the current match tactic and on-field players.

FM27 27.2.1 lists 40 attacking roles and 39 defensive roles in its active role catalogue. Available roles depend on the slot and the formation. See the [Football Manager Visualiser guide](https://www.footballmanager.com/fm26/features/possession-out-possession-fm26s-new-tactical-evolution) for the nine zones and the separate roles. The formation diagram uses 24 measured FM slot centres.

### Controls

- Select a player's name or picture in the table to open their FM27 profile. Select the score or another data cell to open the Moneyball report. **View Profile** opens the FM27 profile from the report. Links need a matching player in the current career.
- Use FM27's **Back** and **Forward** arrows to move between screens. Use the page numbers or Page Up and Page Down to move through results.
- Press **?** for shortcuts. Press **⌘F** or **/** to search by player, club or nation. Suggestions appear after two characters. Select a suggestion to open a report or press Return to see results. Player Search uses name relevance by default. Select a column to sort. Use **Quick Filters** for presets or **Edit Search** for the position pitch, ranges, multi-select lists and additional conditions. Type an amount or use the dropdown. Your league appears first. Other leagues use FM nation coefficients, then reputation where available. Select **Apply** to keep edits or **Cancel** to discard them.
- Select **Overview** to choose Attacking, Defending or Transfers, customise columns or manage saved searches. **Overall** opens role scoring, metric weights and league projections. **Projected** sorts by target-league score. **Percentiles** adds scores to supported columns.
- Select the star to add a player to your Moneyball shortlist. Use **Save note** to keep a searchable scout note. Select the checkboxes for up to four players, then **Compare players**. Select **Clear selection** to start again.
- Hover over the player wheel or comparison radar for values. One or two available metrics use separate score rings. A gap marks missing data. Initials appear when a portrait is unavailable.
- In **Scatter Graph**, select the axes or a preset. Player Search and Shortlist start with minutes against Moneyball score. Squad starts with appearances. Players with the same appearance count align vertically. A position change resets both axes and zoom. Select **Benchmark** to highlight a player or select a legend item to hide a group. Lines show the filtered group averages. The four descriptions and counts use that group even when zoomed. Values equal to the mean go right or up. Scroll to zoom or select **Box zoom** and click two opposite corners. Use **Undo zoom** to go back one step. **Full range** includes distant outliers. Hover for values. Select a point to open the player's Moneyball report. **Export PNG** and **Actions → Export CSV** save files in `~/Documents/Moneyball Exports/`.

## Troubleshooting

Paths below start in `FM27-BepInEx/` inside the FM27 Steam folder.

| Problem | Check |
| --- | --- |
| No Moneyball tab | Load a career. In `BepInEx/LogOutput.log`, look for `Loading [FM27 Moneyball 5.8.3]` and `Added Moneyball to FM27 career navigation.` If missing, check the Steam launch option and the DLL in `BepInEx/plugins/`. |
| Tab opens but data does not load | Check the `python` and `worker` paths in `BepInEx/plugins/moneyball.config.txt`. If either is missing, rerun the installer and restart FM27. |
| Scan starts again | Moneyball checks the career creation date, club, squad IDs and player indexes. It can reuse a cache up to seven game days old in the same season. It rejects future dates and withholds later results from the same day until verified. See the [log checks](MONEYBALL_PARITY.md#check-a-career-in-fm27). |
| FM27 quit unexpectedly | The macOS window recovery prompt does not identify the cause. Check `launch.log`, `BepInEx/LogOutput.log` and the matching FM27 report in `~/Library/Logs/DiagnosticReports/`. To isolate Moneyball, [disable just the plugin](#update-or-disable-the-plugin) and retry the same launch. |

To force a fresh scan, quit FM27 and move **only** `moneyball.world.gz` (players), `moneyball.fixtures` (calendar) and `moneyball.live` (statistics) out of `BepInEx/plugins/`. Keep `moneyball.preferences.json` to preserve views, notes and your shortlist. A fresh scan does not rebuild the season archive.

## Optional standalone dashboard

The dashboard requires the [source folder](#build-from-source). Double-click `scouting/Launch_Scout.command` to start the local server and open the dashboard. To start it manually, run the command below from the repository root and open [the local dashboard](http://127.0.0.1:8727/).

```bash
./.venv/bin/python scouting/server.py
```

To choose a save for the archive in Terminal, run the following command. The dashboard uses the saved archive. Live updates run inside FM27.

```bash
./.venv/bin/python scouting/build_moneyball.py --pick
```

## Credits

- [`fmsave`](https://github.com/rhiever/fmsave) by Dr. Randal S. Olson (`rhiever`)
- macOS BepInEx 6 IL2CPP setup for FM26/FM27 by `sptndc` and `codexx01`
- Moneyball scouting workflow inspired by **MustermannFM**

## License

MIT
