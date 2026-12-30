# Advanced Inverted Wing-Back (AIWB)

The BepInEx plugin registers AIWB as a separate in-possession role in guarded FM27 clients. The native Tactics dropdown and planner accept it at DL, DR, WBL and WBR. Both full-backs kept AIWB through a save, reload and full match. Both wing-backs completed a match with AIWB and kept the role through a save and reload. The visualiser passed all three phases on both sides. In the sixth replay both backs ran forward and inside past the DM. Profiles showed native stars on both sides at full-back and wing-back. Stability and several behaviours still need work.

**Keep AIWB saves separate.** Stock FM cannot reliably read the trial role identifiers. Only macOS ARM64 FM27 27.2.1.2536568 has been tested. Keep AIWB saves and tactics out of Steam Cloud and stock FM.

## Steam with Moneyball

Use **Steam → Football Manager 27 → Play**. Select **Load Game → Local** or the most recent career. The names match the original local careers. Progress goes to independent copies in `~/Library/Application Support/FM27 AIWB/Steam/games`. The original saves stay in the Sports Interactive folder. Only use Local. Never move an AIWB career back to the original folder.

The launcher checks the client version, game files, plugin hashes, free space and memory. It backs up local saves in `~/Library/Application Support/FM27 AIWB/Steam Backups` before starting the game. It retains the prior backup in `previous` when a file changes. The game process cannot write to the original profile or backups. The plugin releases the career folder after Moneyball loads and the role checks pass. A failed startup can leave the copies in `.awaiting-aiwb`. Leave that folder in place for the next compatible launch. If Steam stops at launch, check `FM27-BepInEx/AIWB/launch.log`, `FM27-BepInEx/launch.log` and `BepInEx/LogOutput.log`. Revalidate the integration after game or plugin updates.

Save locally and wait for completion before quitting. An intermittent crash on the Backtrace breadcrumbs thread can occur after Unity shutdown, including after returning to the start screen. The AIWB workaround for reflection rendering also applies in this profile.

### Update an existing Steam AIWB installation

Quit FM27. With both Release builds available, run [Update AIWB and Moneyball.command](../../tools/aiwb-trace/Update%20AIWB%20and%20Moneyball.command). The updater backs up both plugins and the manifest before replacement. It leaves the career folders alone.

FM27 has separate readers for compact roles and whole formations. The formation reader can discard AIWB before the position check assigns FB or WB. The plugin restores the saved AIWB index only for the matching back position. If you saved a tactic after FM had already changed the role to FB, select AIWB again and save a new copy.

**Change Formation** rebuilds the roles in the selected tactic. The plugin keeps AIWB if the same back position occurs once in each shape and the new shape supplies a default role. It does not transfer AIWB between saved tactics or from a full-back to a wing-back. You can still select FB yourself.

On 30 December, the isolated Hull test retained the right AIWB when switching from 4-3-3 DM Wide to 4-2-3-1 DM Wide. Both the pitch and team sheet showed AIWB. The left IFB reverted to FM’s default FB. Loading an AIWB tactic and switching away and back in a match also kept the role.

Two tests faulted in the CoreCLR garbage collector. In the second, the application thread was compiling the role selection callback while the crash reporter stalled. The plugin now calls the selection, lookup and formation callbacks with empty inputs before installing them. This moves their first compilation to startup. It does not guarantee stability.

In the next Auto 44 run, changing formation and selecting AP both succeeded. The 4-2-3-1 DM Wide preview showed Fabbian at AM(C) in the left half-space and Van Der Brempt in the right half-space. The in-match preview showed the same shape at 01:59. The match engine set the AP's lateral target 13.6 m left of centre. This measures the target only. After switching back to 4-3-3 DM Wide, the pitch and team sheet still showed AIWB at 04:59. The tester used Instant Result for the remainder, returned to the start screen without saving and exited normally. The test career file matched its backup.

With one AIWB and one central midfielder at M(C) or AM(C), the midfielder moves into the opposite half-space in progression and the final third when there is room. This includes the Advanced Playmaker above two DMs in a 4-2-3-1. The match adjustment retains FM's forward target and applies off the ball. Two AIWBs or a midfield pair keep FM's midfield positioning.

### Install or restore the pinned Moneyball launcher

Requires the existing Moneyball Steam launch option and supported launcher. Close FM. From the repository root run the following commands for a fresh install.

```sh
dotnet build tools/aiwb-trace -c Release
xcrun clang -arch arm64 -dynamiclib tools/aiwb-trace/RoleScore.S tools/aiwb-trace/Inversion.c -o tools/aiwb-trace/bin/Release/net6.0/libAiwbScore.dylib
python3 -B tools/aiwb-trace/install_steam.py
```

With FM closed, run `python3 -B tools/aiwb-trace/install_steam.py --rollback` to restore the prior Moneyball launcher. This keeps the separate AIWB careers and backups. The installer refuses to overwrite an existing profile.

## Play in a separate career

1. Start Steam. Leave FM closed. Double-click [Play AIWB.command](../../tools/aiwb-trace/Play%20AIWB.command) in Finder.
2. Enter the number beside **AIWB Hull Kickoff** for the Hull–Newcastle match. This save starts with both full-backs set to AIWB in a 4-3-3. For a 5-3-2 after the match, choose **AIWB Wing Match 48760**.
3. Select **Load Game → Local → Live Test**. Check **Tactics → In Possession**. Use **Save Game As** with a new local name to keep progress.
4. Use **Quit to Start Screen**, then **Quit**. Leave Terminal open until it confirms the archive in `~/Documents/FM27 AIWB Tests`. The next launch lists the new saves. If FM faults on exit, the launcher checks for a current log ending in Unity input shutdown. Only a segmentation fault with this marker can start recovery. The launcher checks the archive and keeps the failed client beside the test folder. Other failures leave the test folder in place.

The movement hook assumes Balanced mentality. FM chooses passes and shots. Recovery uses FM's own defensive target. The tests have not established exact turnover timing, trait effects, suitability across leagues or long-term training results. Profiles without scouting knowledge can lack stars.

### Manual launch and archive

From the repository root, with FM closed, use the installed BepInEx interop files, Xcode tools, .NET SDK and Python 3. The shared launcher checks the client, memory and disk, then clones the selected save. It stops if the last test directory still exists.

```sh
bash tools/visualiser/launch.sh "/absolute/path/to/test.fm" --aiwb-role
```

For a full 2D test at 10× from kickoff, prefix that command with `FM27_AIWB_2D=1`. This changes only the disposable client.

1. Load **Local → Live Test**. In Tactics, select **In Possession** and choose **Advanced Inverted Wing-Back** for a full-back or wing-back. Keep a separate defensive role.
2. Use **Save Game As** with a new local name. Quit the isolated client normally. Wait for the launcher to exit.
3. Run `python3 tools/aiwb-trace/archive.py`. It checks the client has stopped, copies the local games and logs into a new folder under `~/Documents/FM27 AIWB Tests`, compares file hashes, clears the test preference domain and moves the disposable client to Trash. If any check fails, keep the test folder for inspection.
4. For the next session, use the same command with the archived .fm path. The launcher always names the new copy **Live Test**.

## Progression and spacing revision

The earlier Hull preview placed the right AIWB at (15, 9.40) without checking the MPM. The earlier match trace also showed a recycle request at 0.05 m beyond halfway when the ball was 15.27 m beyond halfway. A midfielder only 3 m beyond the pivot could cancel the underlap.

The [spacing tests](../../tests/aiwb/ProgressionChecks.cs) replace one eligible back at a time in 225 recorded FM projections. They hold the other ten positions fixed. Using 12 m horizontal and 6 m vertical clearance for badges and names on the supplied board, 1,047 of 2,124 progression and final-third placements conflicted before the change. None conflicted after it. In all 24 comparable middle-third projections, AIWB was higher than PWB. A separate replay of middle-third teammate positions through the match adapter tested both directions. All 2,124 requested targets kept at least 4 m clear. On the live Hull board, Armstrong (MPM) and Van Der Brempt (AIWB) displayed separate badges and names. McAtee (AP) and Salinas (AIWB) also had clearance. Other screen scales remain unverified.

The ARM64 test sends 648 native inversion results to the C# adapter for both directions and all four slots. Four synthetic teammate arrangements exercise 2,592 decisions as the ball advances and recedes. For a live check use the isolated kickoff copy, watch open play and run `python3 tests/aiwb/observations.py "<session>/LogOutput.log"` on the archived log. The first table counts off-ball observations in the middle third, at most once per four simulation seconds per slot and direction after tick 1,080. It separates requested positions from actual positions inside the same-side channel ahead of a measured pivot. Missing pivot data contributes only to the sample count. FM can simulate ahead or recalculate an interval. Use one fixture per launch.

The second table checks the next sample on the same flank in the same direction. It requires adjacent four-second bins in log order, 3–5 seconds apart, a known pivot and an underlap, recycle or wait on both observations. It does not establish continuous possession. The separate `follow` analysis discards contradictory endpoints and counts exact duplicates once.

### Hull v Newcastle, 4-3-3

Both trials used copies of **AIWB Hull Kickoff** with Armstrong set to Midfield Playmaker, McAtee as Advanced Playmaker and Eichhorn as the pivot. Both backs used AIWB in possession and PFB out of possession.

In the first trial (0–2), 211 of 370 eligible positions were inside the same-side half-space and ahead of the pivot. Of 141 repeat checks, 126 met both conditions. At tick 1520 Van Der Brempt started 24.43 m wide and 22.43 m behind halfway. After 2.5 s he had advanced 17.37 m but was still 21.27 m wide. Full Match and 2D Classic were selected at 02:08.

The new underlap aims up to a quarter of a lane farther inside (3.4 m on a 68 m pitch). The adjustment fades as the player reaches the half-space or draws level with the target. It keeps the same phase trigger, target depth and teammate clearance. FM controls movement speed.

In the second trial (1–2), Full Match ran in 2D Classic at 10× from kickoff. Both players finished as AIWB. Van Der Brempt scored in the 16th minute. Of 555 middle-third observations with a known pivot, 121 were holds. For the other 434, 430 requested positions and 259 actual positions were inside and ahead. The four exceptions in the targets occurred when the pivot was beyond the 29.5 m progression limit. Both backs stayed short of the pocket in those requests.

Repeat checks met both conditions 79/90 times on the right and 79/89 on the left. For wide starts (at least 20.4 m out on the same side), the counts were 32/43 in the first match and 34/45 in the second. The fixtures developed differently. These counts do not show a reliable speed gain. Salinas moved from 29.30 m wide to 18.29 m wide in four seconds at ticks 1648–1664 in the second match.

Direct exit after the first match faulted on the Backtrace breadcrumbs thread after Unity input shutdown. Returning to the start screen and then quitting succeeded in the second trial. The launcher can retain a completed session after this fault. The underlying crash remains unresolved.

## Previous full match

In session 12, the launcher opened a copy of **AIWB Hull Kickoff**. The [replay log](../../tests/aiwb/fixtures/replay-27.2.1.2536568.txt) shows all 79 original roles and match ID 17 for both full-backs. Hull replaced the injured Muñoz with Buonanotte. Both backs kept AIWB and PFB with three combined stars. Hull beat Newcastle 2–0 at 90+2. Salinas and Van Der Brempt finished as AIWB with ratings of 6.6. FM returned to the inbox and exited with code 0. The archive passed verification. The original save and kickoff copy were unchanged. This result was not saved over the kickoff.

Both backs retained FM's own targets in the sampled build-up, defensive shape and recovery calls. The hook changed off-ball targets for waiting behind a winger, recycling and attacking the far post. In 52 of 58 underlap samples, 51 of 64 pocket samples and four of nine counter-press samples, the player moved closer to the requested position. The continuous samples did not establish a run past the DM in this match. The sixth match recorded one on each side. A far-post target does not prove arrival or a cross.

## First full match

In a copy of the Hull career, both full-backs used the native AIWB dropdown. The defensive role stayed PFB. A new save loaded with both AIWB choices intact. Team Selection showed three stars for each player. Hull beat Newcastle 2–1 at full time (90+5) on 21 March 2032. Salinas and Van Der Brempt finished as AIWB with ratings of 6.6. FM returned to the inbox and exited normally. The source save and the initial test copy remained byte-identical.

The [fixture session log](../../tests/aiwb/fixtures/match-27.2.1.2536568.txt) records the two role masks, compiled instructions and assignment of match ID 17 on both sides. It contains no AIWB inversion or target samples. Assignment alone cannot confirm a run. The score and ratings come from the full-time screen.

## Repeat matches and training

The second replay ended 1–1. Both AIWBs finished on 6.6. The match hooks did not record any AIWB target changes. FM included substitutes in its 20-player list. The next build checked the active index of each player before applying the 11-player limit.

The third replay finished 0–0. The team still had AIWB and PFB in both back slots on returning to Tactics. The [recorded positions](../../tests/aiwb/fixtures/observed-27.2.1.2536568.txt) include repeated simulation intervals. The [comparison script](../../tests/aiwb/observations.py) excludes the first 1,080 ticks and counts repeated identical intervals once. Of 18 remaining samples, two of eight counter-press samples moved closer to the target. Both underlap samples came from the left. One moved inside but dropped back. The other advanced from a narrower position. Neither showed a simultaneous inward and forward run. These bounded samples are diagnostics, not match statistics.

The fourth replay ended 2–1 at 90+8. Both AIWBs finished on 6.6 after Fabbian replaced McAtee. The [fourth log](../../tests/aiwb/fixtures/underlap-27.2.1.2536568.txt) has 12 distinct intervals. Across ticks 18218–18243 the left-back advanced 22.33 m and moved 6.83 m inside. These are three samples of one run. They do not show a pass beyond the pivot. FM can simulate ahead of the displayed clock and recalculate after a tactical change. The test process exited with signal 11 after Leave Match. The crash stack included Unity's exception handler and FM's lighting probe cancellation. The starting test save and original file were unchanged.

The fifth replay ended 1–0 at 90+4. Both AIWBs finished on 6.6. FM's native IWB routine can return zero for a cached DM allocation. The new bridge calls the phase calculation at `0x4802b24` separately when the player is eligible and the ball is out of the deep third. It never writes the rotation cache. The normal attack, busy and state checks remain in place.

The [fifth log](../../tests/aiwb/fixtures/timing-27.2.1.2536568.txt) contains 143 distinct intervals after filtering. In 55 of 67 underlap samples and 35 of 42 pocket samples, the player moved closer to the original target. In 13 underlap samples on each flank, the team was still attacking and the player closed the gap, moved inside and forward, and finished ahead of the observed DM. These counts describe samples, not runs. Joining consecutive samples by flank, direction, tick and player coordinates shows one underlap past the DM. From tick 5174 to 5183 the left-back moved from 7.23 m behind to 0.29 m ahead of the DM. He advanced 5.79 m and moved 5.38 m inside. The DM dropped 1.73 m. The left-back moved towards the far post on one request. Neither that sample nor the cutback sample ended within 3 m of the target. Only two of 13 counter-press samples approached the initial target.

The fourth and fifth crash reports both show `WaitForProbeRender.MoveNext` during cancellation, followed by a fault in libunwind. Waiting on the team talk screen did not prevent the second crash. The [test workaround](../../tools/aiwb-trace/ProbeRendering.cs) skips dynamic reflection rendering in the role trial. It can change reflections in the test client.

The sixth replay finished 1–1 at 90+3. Salinas and Van Der Brempt both finished as AIWB with 6.6. The reflection workaround ran. Leave Match returned to the inbox. The [sixth log](../../tests/aiwb/fixtures/crossings-27.2.1.2536568.txt) shows two forward, inward underlaps past the DM. The right-back advanced 9.78 m and moved inside 6.93 m in ticks 10655–10663. The left-back advanced 10.05 m and moved inside 2.61 m in ticks 14242–14250. A separate right-back run reached the box at tick 11720, about 4.1 m from the cutback target. This does not establish that a cutback was played. Only two of 14 counter-press samples ended closer to the initial target.

After the sixth match, a new post-match save reloaded at 18:15 on 21 March 2032. Tactics showed AIWB and PFB with three combined stars for both players. A second new save also reloaded with both wing-back training choices intact. FM crashed on Quit after those reloads. The crash report named the Backtrace breadcrumbs thread. The address in GameAssembly maps to BacktraceStorageLogManager.RunWriter waiting on its queue. This differs from the lighting failures on Leave Match.

The same session showed AIWB for both backs on the Squad Planner pitch. Opening either slot showed a generic Player subtitle and a list of players with stars. The centre-back control showed Centre-Back. Salinas's D(L) profile still showed only five roles. Player Database and Recruitment Focus each offered Any and the five original D(L) roles.

The training menu uses spare capacity in FM's own paired name and role lists. It requires a complete list of the original full-back or wing-back choices. In the third test, both full-backs kept Advanced Inverted Wing-Back training through a new save and reload. When changing training position, check the resulting label. In the sixth test FM initially selected Wing-Back. Selecting AIWB again worked on both sides. The defensive training choices remained Pressing Full-Back and Holding Full-Back. Training assignment alone does not verify the attribute changes over time.

Two starts before the fourth replay crashed in Unity Addressables during assembly loading. The macOS asset settings requested Android Play Asset Delivery. The Android assembly was absent. The [launcher helper](../../tools/aiwb-trace/mac_assets.py) now omits that initializer in the disposable macOS role test only. The next launch reached the match. The stock settings still contained the Android entry. This result alone does not establish the cause of the crashes.

Exit the test through FM. Check the launcher exit code before archiving the log. A window query after Quit can start a client outside the guard. Do not open the disposable app directly.

## Build and test

Use the .NET SDK and FM27 BepInEx interop files. For a custom library, set `FM27_BEPINEX_DIR` to the BepInEx folder that contains `core` and `interop`. From the repository root run

```sh
dotnet build mod/AdvancedInvertedWingBack -c Release
dotnet build tools/aiwb-trace -c Release
dotnet run --project tests/aiwb -c Release
dotnet run --project tests/native -c Release -- --preparation
python3 -m unittest discover -s tests/aiwb -p 'test_*.py'
python3 -m unittest discover -s tools/visualiser -p test_launch_guard.py
python3 tests/aiwb/observations.py tests/aiwb/fixtures/replay-27.2.1.2536568.txt
```

The tests read local FM enum definitions and archived FM27 visualiser coordinates. They do not launch FM, install files or open a save.

## Inputs and decisions

Use a separate `Runner` for each player. Supply the actual pitch size in metres and an FM position mask. Pass enabled optional player instructions to the constructor. Start a new runner after a discontinuity in play. For each `Step`, supply a frame in simulation time. The centre is (0, 0). Positive depth points towards the opposing goal. Negative across points to the team's left. Supply the wide build-up and actual defensive anchors from the formation.

The first frame assumes settled possession or defence. A loss starts one press within 12.5 m for up to 3 s. A switch, bypass or exit from the radius ends the press. A regain needs a completed pass and clearance of the first press. A second pass can satisfy this if the first did not. The player stays wide in the own third.

`Step(frame, phase)` follows a supplied phase even if the ball stays still. It rejects a phase that conflicts with possession. The phase names come from FM27's `TeamInstructionPhaseID`. This UI enum does not provide live IWB timing. The replay overload `Step(frame)` infers the phase from equal pitch thirds.

`Preview` returns three baseline targets without changing the runner. The model uses five lanes. In progression it aims 10 m beyond the pivot with a minimum of 8 m beyond halfway. The moving target also aims at least 6 m beyond the ball. The target stops 5 m short of the pocket before spacing adjustments. The pocket is 1.5 m outside the box. An exposed opposite flank delays the run by 1 s. These distances and timings are design choices.

## FM27 instruction choices

The installed `PlayerInstructionEntry` in `ui-staticdataentries_assets_all.bundle` puts Sit Narrower (26) and Move Into Channels (27) in Attacking Width (0). The role uses the alternative from section 5 of the spec. It locks Cut Inside With Ball (16) in Dribbling Direction (1), Move Into Channels (27) in Attacking Width (0) and Make More Runs (22) in Forward Runs (3).

`Runner.Selected` holds one choice per group. A missing optional choice leaves the group at its normal default. During a late run, `Decision.BoxDepth` requests Arrive Late in Box (42). `Decision.BoxSide` requests the left (37) or right (38) lane for a cutback, or the far post (40) for a delivery from the opposite side. Both return to `PI_NONE` outside a run. These are decision outputs. No changes are sent to a tactic.

`TacticInstructions` holds the combined AIWB settings. `FromTactic` rejects missing locks, disabled choices, unknown bits and transient runs. Use `InPossessionInstructions` for the IP row. Use `OutOfPossessionFor` on a copy of the defensive row. Neutral choices retain existing pressing, tackling and marking. `InPossessionFor` adds box choices for one decision only.

## Verification by specification section

| Section | Tested here | Outstanding in FM |
| --- | --- | --- |
| 1–3, 8 | FM assigned ID 17 on both flanks. Both backs moved forward and inside past the DM in the sixth match. | Verify movement in match footage and traces, exact timing, on-ball decisions and regains. |
| 4 | Synthetic teammate positions and cover checks. Both backs received wait and recycle targets in the kickoff replay. | Check against observed teammate positions, deliveries, team mentality and pressure. |
| 5 | Locks and exclusions, instruction compilation, two optional edits retained after role changes | Check optional choices after reload and their effect in play. |
| 6, 7.2 | Native weighted scoring and familiarity on detached records. Stars visible in Team Selection. | Verify squad, league, staff and trait effects. |
| 7.1 | Four Tactics and profile positions, native ability stars and highlights, Recruitment Focus selection, Player Database results at all four positions, unchanged defence | Compare search results with fresh scout reports and verify recruitment results. |
| 9.1 | FM displayed both AIWB dots at full-back and wing-back in all three phases. Offline tests cover nine zones for each of ten IWB examples. | Check other formations and pitch sizes. |
| 9.2–9.3 | Full-back and wing-back training saved and reloaded on both sides. Native checks for 15 eligible attributes and five English strings. | Verify the training effect and movement tooltip. The description was visible in Role Selection. |

## Integration limit

The installed FM27 27.2.1.2536568 `FM.UI` assembly exposes `InPossessionRole`, `RolesData.GetEntry` and display metadata in `RoleDataEntry`. The game provides available choices via `PositionAvailableRoles`. `FM.GamePlugin` exposes selection and quick-change events. The exported match interfaces inspected in `game_plugin` provide playback and state. No inspected interface registers a new role with the simulation, suitability and training systems. A display entry alone cannot establish those behaviours.

The `editor.fmf` records inspected reference existing role enums for staff preferences and player attribute balancing. The IP and OOP score tables belong to player records. The `training.fmf` data describes sessions and schedules. None of these records provided an AIWB definition point.

The trial extends individual functions in memory. It leaves built-in role names intact and adds no custom widgets. FM26 compatibility is unknown.

## Native role investigation on macOS ARM64

On FM27 27.2.1.2536568, the UI and a native role conversion path use different representations.

1. In `GameAssembly.dylib`, `RolesData.OnEnable` calls `Setup`. Setup clears and rebuilds separate IP and OOP dictionaries from the two arrays of role assets. It derives a numeric key from each entry's role ID string. Adding a name to the asset list cannot give it a distinct simulation identity.
2. `RolesData.GetEntry` checks the requested dictionary. On a miss this build returns the first stored IP asset. A non-null result alone does not confirm a role match.
3. The role option handler sends event `0x57785256` (`EventFmxSelectRole`) via `GameInteropSubsystem.SendEvent` to `GamePlugin.SendEvent`. The event confirms a request only.
4. The native `game_plugin` includes a conversion from an IP mask to a packed role field. One reader uses a signed seven-bit index with a bias of 31 and bounds of 0 to 50. The IP table has 50 distinct nonzero masks and one zero entry. The zero entry does not establish a free role.
5. The offline test ran the actual encoder and a reader fragment in ARM64 emulation. The 50 known single-bit roles retained their masks. The other 14 single bits, including bits 58–63 and standalone duty flags, came back as mask 1 (Goalkeeper). Input zero returned zero. This test covers that conversion path. It does not establish which paths handle match decisions, training or saving.

### Selection and instruction checks

The normal role selection event and the quick-change event (`0x57783975`) both reach the same native IP selection routine. OOP uses a separate branch. The IP routine clears the old role, filters the requested mask, sets internal duty flags and checks the stored instructions. It then notifies the tactic. The emulator starts after player lookup and stops before that notification.

| Check on synthetic tactic rows | Result on 27.2.1.2536568 |
| --- | --- |
| Select each single-bit mask at DL | 40 retained. The other 24 cleared to zero after removing duty flags. |
| Choose FB, WB, AWB, IWB, IFB and PWB at DL, DR, WBL and WBR | All 24 combinations retained Cut Inside With Ball and Make More Runs. All removed Move Into Channels and Arrive Late in Box. |
| Set Move Into Channels or Arrive Late in Box alone | Each instruction was still removed on all 24 combinations. |
| Set both on Channel Midfielder at AMC | Both survived. |
| Send both flags through the validator for all 40 active IP roles at all four wide back slots | None retained both. The UI offers only a subset of these combinations. |
| Pack each of the 780 pairs of active role masks | Each pair decoded as one of its members. IWB combined with AWB decoded as AWB. |

The selection and packed-record checks are **separate**. No end-to-end test has shown that assigning an unknown mask through a menu produces a goalkeeper. Selection can discard the mask before packing. The six existing back roles also cannot supply the required instructions through this path alone. No existing role has been changed.

### Synthetic XI and the two storage formats

The [ARM64 test](../../tests/aiwb/native_roles.py) runs with synthetic players, an in-memory stream and the installed game code in Unicorn. Its extended mode tests [a trial role key and compact index](Fm27TrialRole.cs). The standard BepInEx trace uses only the private registry key. The native trial is a separate launch mode.

| Path | Result |
| --- | --- |
| Full-width tactical position, version 68 | FM's writer and reader preserved bit 58, the instructions and each position. Re-encoding gave identical bytes for 256 IP/OOP pairs and eight built-in controls. This covers individual rows only. |
| Compact XI, original code | At all four back positions the resulting XI was byte-identical to one with a Goalkeeper role assigned at the same position. OOP stayed Full-Back. The binary contains 35 copies of the same 51-entry IP table. Their individual uses remain unverified. |
| Compact XI, private extension | Trial index 51 round-tripped through one extended writer and one extended reader. The original reader returned no role for it. No index is allocated in FM. Never write this value to a career. |
| Selection and team instructions, private extension | The test adds the key to the IP selector, accepts eligible AIWB instructions and routes backs through the Roam check for this key. With pre-populated settings, all 64 combinations at four slots produced the nine expected fields at Balanced mentality. All 160 built-in role and slot controls matched the original code. |
| Box choices | The native reader saw no run, then a same-side cutback, then a far-post run, then no run in each scenario. This checks 1,024 reads. A match has yet to demonstrate movement to these targets. |

The stock compiler ignores Move Into Channels and Roam for the trial back. The trial now creates a separate instruction row and enables both choices. Some native readers still use fixed lists. These tests do not show career save compatibility.

### Attribute highlights and raw calculation

The native IP attribute table has 58 slots and 50 records. Each 142-byte record has 69 attribute classifications, 69 bytes of ordered attribute IDs and four group boundaries. The test compares the IWB and IFB key order with the D(L) selector. It runs the native classifier after record lookup for each of the 69 attributes in all 50 records and in the [detached AIWB record](Fm27Attributes.cs).

The AIWB record has seven key and eight preferable attributes. The third group lowers the raw result when its attributes improve. The test confirmed this for all ten built-in records that use it.

The detached scoring input repeats each of the 21 attribute IDs by its weight in a single positive group. Use it only with the raw averaging routine after lookup. It cannot replace a role record. In the emulator, raising one input from 50 to 93 changed the result by 6, 4 or 2 points according to its weight. All 48 other inputs had zero effect. The test also checks five familiarity values. The test passes the AIWB key and synthetic values through the compiled ARM64 bridge. Club, league, staff and trait adjustments remain unverified. The 15 training attributes form a separate set. The source includes hooks for raw ability and highlights. Star scaling and role training still need in-game verification.

### Reproduce the native check

Use the Xcode command line tools and Python with `unicorn==2.1.4`. Build the Release test project first to generate the detached inputs on demand. The test reads the installed binary, checks its ARM64 UUID and maps the required code and data in the emulator. It checks the [recorded role trace](../../tests/aiwb/fixtures/fm27-27.2.1.2536568.txt) by default. It never opens a save or starts the game.

```sh
dotnet build tests/aiwb -c Release
python3 tests/aiwb/native_roles.py
```

### Trace the UI and game event boundary

In observation mode the [BepInEx trace](../../tools/aiwb-trace/TracePlugin.cs) installs three Harmony postfixes in the isolated Auto 44 client. It reports IP asset IDs at setup, sampled IP lookups and tactic event IDs. It does not log event payloads or modify arguments or results. An asset loaded before plugin startup may have already run Setup. Missing logs are inconclusive.

After a tactic event, the [readback](../../tools/aiwb-trace/TacticReadback.cs) requests the manager's `Tactic.TacticalPositionsCombined` twice while the tactics planner is visible. It reports the four relevant IP slots present after two matching 11-row replies for the same team. New events invalidate older requests. It logs no player IDs. A stable planner result alone does not prove that the match engine used the role.

For a disposable test career only, use the [shared launcher](../../tools/visualiser/README.md) and its existing guard. The trace option replaces the automation driver for that run. Keep the game and save originals intact. Do not start another client while FM is running.

```sh
dotnet build tools/aiwb-trace -c Release
bash tools/visualiser/launch.sh "$TEST_CAREER" --aiwb-trace
```

### Live FM27 private registry test

At startup [RegistryProbe](../../tools/aiwb-trace/RegistryProbe.cs) creates a new Unity `RolesData` object with its own dictionaries and a new `RoleDataEntry`. The test adds references to the 79 existing entries and appends AIWB to its IP array. The decimal string for bit 58 parses as a numeric ID in this UI. This test key stays in the private registry. The emulated native selector clears that same bit.

The [startup trace](../../tests/aiwb/fixtures/registry-27.2.1.2536568.txt) recorded two successful calls to FM's `Setup`. Each time, `GetEntry` returned the exact AIWB object for IP only. All 79 built-in lookups kept their original object addresses. Removing AIWB and rebuilding cleared the entry. The game registry stayed at 40 IP and 39 OOP roles. The test destroyed both temporary objects.

The following checks use the same bit 58 in separate, offline ARM64 tests. No game event contained the test key.

| Native routine | Test key alone | Test key combined with a built-in mask |
| --- | --- | --- |
| IP selection and readback | Cleared at DL, DR, WBL and WBR | Only the built-in role remained in all 160 combinations. |
| Packed conversion | Returned mask 1 when sent directly to the encoder | Only the built-in role remained for all 40 active masks. |
| Raw attribute lookup and calculation | Returned the same zero as no role at all four slots with uniform inputs of 30, 50 and 80. AWB, IWB and PWB scored on the same inputs. | The raw result stayed unchanged for all 50 defined masks at all four slots with varied input. |

The raw test starts before role lookup. The direct table and the fallback scan both reference the same 50 records. The empty record has no attributes. The zero from this path means no AIWB score is available. It must never be displayed as a zero ability rating. Supplying the detached scoring input after lookup bypasses that missing link in the offline test only.

FM's `TranslationManager.Format` preserved the three English strings in a separate check. This does not bind them to a visible role. In this build the `TranslationID` constructor stores only the numeric ID. The later role trial adds a translation binding for the English text.

To repeat, use the trace launcher above and exit from the title screen without loading a career. Check the log before moving the QA copy.

```sh
python3 tests/aiwb/native_roles.py --registry /private/tmp/mb-prep-9e6f/auto44/BepInEx/LogOutput.log
```

### Live FM27 control test

The isolated client reported 40 IP and 39 OOP entries. All 40 IP masks matched the emulator's accepted set. Four sampled requests for absent IP masks returned the first asset, Advanced Playmaker. Two matching planner reads followed each of six native dropdown selections. The full role screen did not reliably emit the same event. Use the IP role dropdown and let each change settle.

| Step | Selection | Right after selection | Left after selection |
| --- | --- | --- | --- |
| 1 | D(L) Inside Wing-Back | IWB | IWB |
| 2 | D(R) Playmaking Wing-Back | PWB | IWB |
| 3 | D(L) Inside Full-Back | PWB | IFB |
| 4 | D(R) Inside Wing-Back | IWB | IFB |
| 5 | Switch to 5-2-1-2 DM AM with two WBs, then WB(R) Advanced Wing-Back | AWB | WB |
| 6 | WB(L) Inside Wing-Back | AWB | IWB |

Start with IWB on the right and IFB on the left. Exit without saving. Compare the trace with the native selection test from the repository root.

```sh
python3 tests/aiwb/native_roles.py --trace /private/tmp/mb-prep-9e6f/auto44/BepInEx/LogOutput.log
```

Both disposable sessions exited normally. Both save copies matched the source byte for byte. These results cover the UI and native planner for built-in roles only. The separate AIWB selection trial follows below.

### Detached XI test in FM27

Use the isolated Apple Silicon client on build 27.2.1.2536568. This test requires an unused Auto 44 directory and the existing BepInEx installation. The shared launcher checks running clients, disk and memory before startup. Stop if it blocks the launch.

```sh
bash tools/visualiser/launch.sh "/absolute/path/to/test.fm" --aiwb-native
```

At startup FM looks up bit 58 in its live IP dictionary. The plugin checks all 79 original entries, then calls FM's instruction compiler and compact formation routines on a separate XI. Without the hooks, packing bit 58 returns goalkeeper. The BepInEx hooks use compact index 51 on the test row. Neither identifier is reserved by FM.

The [recorded native test](../../tests/aiwb/fixtures/native-27.2.1.2536568.txt) checks 24 built-in cases and 64 instruction combinations at each of four positions. FM creates a separate instruction row and preserves both sets of choices when switching roles. The test verifies nine compiled instruction fields. It removes the trial dictionary entry and temporary hooks. Two observers can then trace built-in selections. Exit without saving.

```sh
python3 tests/aiwb/native_roles.py --client /private/tmp/mb-prep-9e6f/auto44/BepInEx/LogOutput.log
```


### Native AIWB selector in FM27

Run the guarded launcher with a disposable local career. Use the same client version as the detached test.

```sh
bash tools/visualiser/launch.sh "/absolute/path/to/test.fm" --aiwb-role
```

The plugin verifies the image, entry points and detached XI before it keeps bit 58 in the live IP lookup. It extends the native position list and uses FM’s text, instruction and tactic functions. It adds no UI widgets. Compact index 51 is experimental. Keep all output inside the isolated client.

The [selector trace](../../tests/aiwb/fixtures/selector-27.2.1.2536568.txt) records 14 changes. The native dropdown selected AIWB on both sides of the back four and at both wing-back positions. The planner returned the separate key after each selection. All four positions switched back to built-in roles. The first trial displayed the three defaults. Optional edits failed to persist in that trial. The original and test career files matched after exit.

The instruction editor expands an unspecified role to a built-in list. The [editor test](../../tests/aiwb/fixtures/editor-27.2.1.2536568.txt) sent the explicit AIWB key during each edit and passed 32 changes on a detached team inside FM. In the [career retest](../../tests/aiwb/fixtures/reselection-27.2.1.2536568.txt), Roam and Shoot More remained enabled after switching D(L) from AIWB to IFB and back. The instruction mask changed from 138477568 to 155516928. The planner uses reason 3 for locked instructions and reason 2 for conflicts. The XI compiler needs the active bits for the same choices.

The latest [registry code](../../tools/aiwb-trace/RegistryProbe.cs) appends AIWB to a copy of the stored IP list as well as the lookup. This lets FM rebuild the lookup from the list. On removal the plugin restores the original list. The [live startup check](../../tests/aiwb/fixtures/registration-27.2.1.2536568.txt) confirmed 41 IP entries, 39 OOP entries and all 79 original lookups. FM resolved the role description, movement tooltip and three instruction labels.

### Profile and recruitment menus

The [profile hooks](../../tools/aiwb-trace/NativeProfile.cs) read the original position mask from the cache at `0x4ab4898`. The two recruitment loops test all 64 bits. The IP profile builder at `0x1550840` excludes bit 58. Its four back lists have bit 57 clear. Only this caller uses that bit for one extra iteration. The row constructor receives the AIWB key before packing and scoring. FM owns the rows, sorting and star calculation. The role property at `0x1551ef0` inlines a reader capped at index 50. The hook supplies the AIWB mask for index 51 on an eligible IP row only. Other consumers keep their original masks. The ARM64 test checks all three native filters.

The [seventh session](../../tests/aiwb/fixtures/profile-27.2.1.2536568.txt) started from the saved wing-back training career. Both full-backs retained AIWB with PFB after restarting FM. Salinas and Van Der Brempt each showed 2½ AIWB stars at both full-back and wing-back. The profile clipped the long name to fit its normal column. Selecting the role showed seven green and eight blue attributes. The defensive tabs showed the normal three options at WB(L) and D(R). Recruitment Focus accepted the full role name for D(L) and enabled proficiency selection. The draft was discarded. Nine existing focuses remained. Player Database still omitted AIWB at D(L) and WB(R). The client exited with code 0 and the starting files matched.

Player Database builds FilterRuleIpRole.Items with its own inline position masks. Only the four back positions include Playmaking Wing-Back. The eighth build calls the original item builder with a separate AIWB value after that role. The builder checks for an existing ID before insertion. The ARM64 test checks all 14 position masks used by the database.

In the eighth session the search dropdown displayed AIWB once at D(L) and WB(R). Centre-back kept its normal list. Applying Role (IP) Is AIWB returned no players at either position. Switching D(L) to Inside Wing-Back returned 40 with the other filters in place. This verifies the menu and filter submission only. Search accuracy is unresolved.

### Wing-back match

The [eighth session](../../tests/aiwb/fixtures/wingbacks-27.2.1.2536568.txt) used 5-1-2-2 DM WB against Newcastle. The native planner kept AIWB at both wing-back positions. The visualiser held the wide targets at ±27 m and −14.11 m depth. Both moved to ±15 m across and 11.53 m depth in progression, then 32.29 m depth in the final third. Both received match ID 17. Salinas and Van Der Brempt kept AIWB at half-time and finished on 6.6 in a 0–0 draw at 90+3. Leave Match returned to the inbox. The new local save reloaded with a 5-3-2 DM WB custom shape, Balanced mentality and AIWB/WB with three combined stars on each flank. The right wing-back's role panel showed 2½ stars, the English description, all seven key attributes and three player instructions. Its row title showed Player. FM exited with code 0. The source and starting saves passed their file checks.

The right wing-back advanced 3.48 m and moved inside 6.82 m past the DM over ticks 12340–12348. At tick 11353 the left wing-back was 1.06 m from the requested cutback position, inside the penalty area. This does not establish a pass. Of the sampled intervals, 50 of 68 underlaps, 32 of 39 pocket movements and two of nine counter-presses finished closer to the initial target.

### Role Selection and Squad Planner

The ninth session reloaded the wing-back career after a restart. Both sides kept three combined stars. FM displayed its own Gets Further Forward and Runs Into Channels labels. The title above the pitch and the selected row still read Player. The same issue affected Squad Planner.

The [tenth session](../../tests/aiwb/fixtures/titles-27.2.1.2536568.txt) verified the fix. The renderer at `0x2ee2420` asks for a concept before formatting the name. FM gives bit 58 the generic concept ID 15. Only for that title request, the hook returns a missing concept ID. FM then uses its mask formatter. The right wing-back's full role screen showed Advanced Inverted Wing-Back in both places. Squad Planner showed the full role name at WB(L) and WB(R) and AIWB on the pitch. Goalkeeper and the four original wing-back labels were intact. The ninth and tenth sessions exited normally.

### Player Database comparison

In session ten, clearing the scouting and interest limits gave a baseline of 28,518 players. With the natural left-back and IP role conditions active, the built-in Inside Wing-Back returned 77 players. AIWB returned zero. Removing the position and including the Hull squad still gave zero. The selected role survived reopening Edit Search. The filter title alone cannot establish that the results are correct.

FM can use cached role IDs or a ranked report. Its two IP report loops at `0x1281608` reject a compact role index above 50. The [search checks](../../tests/aiwb/native_roles.py) exercise 120 combinations against the installed loops and tables. The trial requests FM's report path for AIWB and reads only the leading rows that FM includes for the requested position, rank and ties. FM handles the inverse comparison. This does not update old scout reports or write a player's best roles.

In the [eleventh session](../../tests/aiwb/fixtures/search-27.2.1.2536568.txt), with Scouted players only off and Player’s interest set to Not considered, Role (IP) Is AIWB returned 40 natural D(L), 26 D(R), 36 WB(L) and 18 WB(R) matches. These are separate searches. Inside Wing-Back still returned 77 at D(L). With the original transfer or loan interest setting and Scouted players only off, D(L) returned 37 exact matches and 183 partial matches. With scouting required and interest off, the partial role condition without a position returned six players. Requiring natural WB(R) returned zero. The first exact D(L) and first scouted partial result had no visible profile stars. Comparison with individual scout ratings remains open. These are test career results, not benchmarks for other saves.

The launcher opened the selected test career as Live Test, FM exited with code 0 and the automatic archive verified the hashes. The numbered menu omits identical Live Test inputs if a named save is available.

### Individual training

The [attribute hook](../../tools/aiwb-trace/NativeAttributes.cs) distinguishes the training selector from the profile by the calling instruction. Training includes Agility and Crossing. The profile highlights Teamwork and Composure in their place. The offline test executes the native selection loop and eligibility checks with the AIWB response supplied by the test. It checks all 47 flags and both adjacent bytes in normal and reverse order for AIWB and 50 stock records. See the training results above.

### Match assignment and inversion

The match player stores its own integer role ID. On this build, the native converters use 1 through 96 except 17. Bit 58 survives in the match player's two IP rows but converts to 0. The [trial hook](../../tools/aiwb-trace/NativeMatch.cs) checks both converters and assigns 17 only for an exact AIWB match in an eligible slot. This ID is experimental. It is separate from compact formation index 51.

The [ARM64 match test](../../tests/aiwb/match_roles.py) executes the installed assignment function and the native IWB movement calculation on synthetic records. It runs all four slots, both directions, three built-in controls and AIWB. The native trigger returned no inversion at −19.5 m and an inside DM position at −19 m for the 105 m setup. The hook waits until the middle third before requesting a same-side CM position, then a same-side AM position in the final third. The phase boundary for the latter uses a third of the pitch. The tests preserve the defensive Full-Back and check the defensive switch.

FM first asks whether to invert. That call tests the DM bit, so it must keep the original result. The following call reads the target slot. The dispatcher changes only that second answer. Other consumers, including the teammate count and rotation cache, retain the native answer.

The tests cover 128 ID conversions, 32 assignments and 224 inversion calls. They also enter two fragments of the attacking routine. Of 192 requests, 96 reached the target lookup and stored the expected position. These tests model the hooks in the emulator. They do not run the C# callbacks inside a match. Some callers test for IWB or PWB before invoking the routine. Only a played match can confirm that AIWB reaches the movement path.

The [spacing hook](../../tools/aiwb-trace/MatchSpacing.cs) reads active teammates for the current request. It uses the player's physical flank and the highest DM as the pivot. Without a DM it uses halfway. AIWB stays on the CM line during progression. A cutting winger or a high midfielder can delay the move to AM. The [target calculation](HalfSpace.cs) checks teammates in the channel and looks for a clear passing lane. A high midfielder can leave room to stagger behind them, and a dropping midfielder leaves space to run beyond them. Live spacing, deliveries, counter-pressing and regains need match verification. The standalone runner still handles several decisions that the hook cannot make.

### Revised match targets and tactical preview

The [match hooks](../../tools/aiwb-trace/NativeTargets.cs) read the results of FM's attack and defence position routines. They require both the full role key and match ID 17. They preserve FM's height field and keep its target during build-up, normal defence, recovery and possession by the player. The [movement adapter](../../tools/aiwb-trace/MatchPlay.cs) checks the native inversion result and the ball's third. It uses a four-tick-per-second clock, estimates passes from carrier changes and treats a wide carrier near goal as a possible delivery. These estimates need live verification. The adapter currently assumes Balanced mentality. FM still chooses the ball carrier's actions.

The [visualiser hook](../../tools/aiwb-trace/Visualiser.cs) passes a private copy of the projection to FM's renderer. It preserves the deep target and adjusts eligible AIWBs and the balancing central midfielder on the manager's side. The preview uses the ball’s third, the highest defensive midfielder and the other projected teammates. It leaves more space for badges and names than the match calculation.

The earlier [recorded projection](../../tests/aiwb/fixtures/preview-27.2.1.2536568.txt) matches the three phases shown on Hull's tactics board. In build-up the backs stayed 27 m from the centre line at −27.74 m depth. In progression they moved inside to 15 m on each side at 8.98 m depth, 6 m beyond the pivot. In the final third both reached 32.29 m depth on the 100.58 m preview pitch. A preview uses a short simulation of its own. Do not count those assignment or positioning calls as fixture evidence.

The [bridge test](../../tests/aiwb/bridge/BridgeTest.cs) uses the installed Dobby library on four local C functions. It checks 160,000 calls and restoration across two attach and detach cycles. The emulator checks both native argument lists and the coordinates the dispatcher consumes. Neither test runs a match.

For the next guarded replay, check the detached target controls at startup. Verify the three visualiser phases on both sides. Compare the logged `vector` and `aim` samples with the match view. The `follow` lines report the start, requested target and measured position 8 to 12 ticks later. They include missed targets. Both axes use the team's attacking direction. Each flank and direction has a separate sample limit.

Check for unchanged build-up targets, inward runs past the pivot, advanced pockets, box runs and recovery. A changed target alone cannot establish that a player completed the movement.
