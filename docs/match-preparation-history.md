# Historical measurements

This is a record of the former offline method. The plugin no longer reads these tables. These coverage results do not apply to the live board.


## Coverage

In an unsaved copy of a tactic in FM27 27.2.1.2536568, we changed formation and selected roles from the native Tactics menus. We compared the selections with `Tactic.PositionAvailableRoles` and `Tactic.TacticalPositions` for each selection index and possession state. We requested `Tactic.ProjectedTacticalPositions` for all nine ball zones after changes.

The first two count columns include every role offered for each of the eleven slots in that formation. The last two columns count complete eleven-player layouts retained after checks. A layout can cover several role choices at once.

| In possession | Out of possession | IP choices | OOP choices | IP layouts | OOP layouts |
| --- | --- | ---: | ---: | ---: | ---: |
| 4-1-2-3 DM Wide | 4-2-3-1 DM Wide | 52 | 39 | 43 | 28 |
| 3-2-4-1 | 4-1-4-1 DM | 55 | 35 | 48 | 30 |
| 5-2-1-2 DM WB | 5-2-1-2 DM WB | 54 | 45 | 43 | 35 |
| 4-2-2-2 DM | 4-3-2-1 DM Narrow | 51 | 37 | 40 | 27 |
| 4-1-1-3-1 DM Wide (DM left) | 4-1-1-3-1 DM Wide (DM left) | 52 | 36 | 45 | 30 |
| **Total** | | **264** | **192** | **219** | **150** |

Across formations, the recordings cover 118 attacking and 90 defending combinations of role, position and side. These include 40 attacking roles and 39 defending roles. The five pairs do not cover every formation, team instruction, player instruction or mix of team roles.

For the fifth pair, we used the native drop target to move a defensive midfielder to the central MC slot in both shapes. FM offered CM, AM, AP, CHM and MPM in possession and CM, PCM and SCM out of possession. All eight choices have complete readings. With a Tracking Winger on the left, FM returned a point 1.66 m outside the pitch in one setup. We rejected that layout. Changing the left defensive midfielder to a Dropping Defensive Midfielder moved that point 10 m inward in FM. We kept that separate, valid setup.

`FMPositionHelper.PosIDToPosMask` maps STR to 2113536 and STL to 1064960. Both are sided ST positions. The 24-slot grid has no other wide striker positions.

The active RolesData asset lists all 40 attacking and 39 defensive roles tested. Ten additional attacking flags exist only in the enum for this check. No-Nonsense Full-Back, Ball-Winning Midfielder, Anchor, Enganche, Regista, Mezzala, Segundo Volante, Defensive Winger, Wide Target Forward and Complete Forward were absent from the active role catalogue and menus.

## Shared positions across teams

We also measured 4-2-3-1 DM Wide in possession with 4-2-2-2 DM or 4-1-4-1 DM out of possession. These checks added eight layouts. They tested transfers between teams and changes in the way the two shapes connect. The table above covers the original role menus only.

Changing a centre-back from Humphreys to Muharemović kept all 198 points identical. In another test we exchanged the defensive assignments of the attacking midfielder and left winger. Both formations and all roles at each pitch position stayed the same. Only 22 of 99 attacking points and 13 of 99 defending points stayed identical. A repeat after the exchange matched all 198 points. For example, the right Full-Back in the middle third with the ball central went from 3.227 m to 3.255 m beyond halfway.

### Hull v Bournemouth

**Opposition Report** uses the next opponent’s `TeamReportExpectedTactic` with the managed team as `TeamRequestingReport`. FM supplies a formation label and two lists of players, positions and roles. The board joins the lists by person ID and requires the same eleven distinct players and eleven unique sided positions in each state. The report has no selection indices or zone coordinates. Only the visualiser supplies positions. A complete board does not guarantee the starting lineup.

For Hull on 7 February 2032, we reproduced all 22 reported assignments in an unsaved tactic using 4-2-3-1 DM Wide and 4-2-2-2 DM Wide. Two runs returned identical points in all 18 frames. We also tested the previous attacking shape with a Channel Midfielder and two defensive Full-Backs. These two tests added four layouts. Counts below exclude manual moves.

| Bournemouth lineup | IP | OOP | Live player | Live role and slot | Recorded | Missing |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Opposition Report | 99 | 99 | 0 | 162 | 36 | 0 |
| Projected XI | 99 | 72 | 18 | 54 | 99 | 27 |
| Visualiser XI | 99 | 99 | 198 | 0 | 0 | 0 |
| Last XI | 99 | 99 | 144 | 45 | 9 | 0 |

The report uses measured defaults for Addai (AMR/WFD), Reijnders (AMC/AP and ST-R/CFD) and Banzuzi (DM-L/DDM). Each assignment covers nine zones. The remaining points match live roles at the same pitch slots.

**Last XI** reads both states from `LastFixture.PastMatchPlayerTacticData` with the opponent as `team` when `PastMatchOOPPlayerDataAvailable` is true. Each state must have eleven distinct starters with the same player at each selection index, eleven distinct sided slots and no substitute. The eleven IDs must also match the first eleven in `LastFixture.ContextTeamLineup`. If FM supplies no match tactic data, the separate `TeamReportLastTactic` summary still requires both valid states and the same starters. Never combine individual roles from the two sources.

For Manchester United v Bournemouth on 31 January the fixture included 16 participants. The match data excluded all five substitutes. The summary had assigned incompatible defensive roles to five players. The actual match data showed Reijnders and Wright as defensive midfielders, Rayan and Fellows as wide midfielders, and Aaronson as tracking centre-forward. Giay and Nichols played pressing and holding full-back respectively. Rayan’s attacking Wide Forward role uses the nine recorded points. All other slots match live visualiser points. These are the starting roles in the visualiser, not tracking data from the match.

### Fixture news and profiles

The board reads `NextFixture.TeamNewsLong` from the manager’s fixture separately with each side as the `team` context. It preserves the wording and strips embedded link metadata. It uses `CurrentInjuryList` only to offer a profile link for an unambiguous name. An injury alone never puts a player on the absence list. A missing response is distinct from an empty list.

Each player’s `PlayerTraitsVisible` must be true before requesting `PlayerTraits`. Hold the pointer over a trait to see FM’s hint. The board checks the live person’s unique ID before opening FM’s own player panel. Returning through FM history restores the board in the original host and career clock.

### Projected XI

**Projected XI** preserves the projected starters’ identities, roles and sided slots. The board never substitutes roles from another lineup. Conflicts remain visible in the player panel. The original plan key keeps existing projected moves and drawings separate from other lineups.

| Bournemouth source | In possession | Out of possession |
| --- | ---: | ---: |
| Live player and role | 9 | 9 |
| Live role and pitch slot | 18 | 36 |
| Recorded FM role default | 72 | 27 |
| Unavailable | 0 | 27 |

The predicted left midfielder had selection index 8. The visualiser used 9 for the same position and Wide Midfielder role. All nine live points transfer. At right-back the visualiser had an Inside Full-Back in possession and a Pressing Full-Back out of possession. The prediction specified Full-Back in both states, so the board uses the recorded Full-Back points.

### Defensive role conflicts

In Projected XI these roles exist in FM27. The projected assignments conflict with the menus FM supplies for those same slots. The board checks each projected slot with `ProjectedLineup.PositionAvailableRoles`. A verified conflict colours the assigned role amber and blocks zone placement. Formation still shows its original slot. The unplaced strip and the lineup keep the player available for manual placement.

| Player | Projected defensive slot and role | Role menu | Separate visualiser XI | Separate opposition report |
| --- | --- | --- | --- | --- |
| Ezechiel Banzuzi | DM-R / WMF | DM, DDM, PDM, SDM, WDM | Absent | DM-L / DDM |
| Tijjani Reijnders | DM-L / CM | DM, DDM, PDM, SDM, WDM | DM-R / DM | ST-R / CFD |
| Tom Fellows | MR / CM | WMF, TWM, WOM | MR / WMF | Absent |

The defensive role list includes two wide and two central midfielders, as in a flat 4-4-2. FM returned formation 22 (4-2-2-2 DM, labelled 4-4-2 2DM in its menu). Flat 4-4-2 is formation 3. The game gave indices 0–10 in order. Its individual slot queries, combined shape and separate possession rows agree. No permutation works because none of the eleven defensive menus accepts CM. FM did not identify a second formation for these role codes or explain why the data differs.

The native Opposition screen also uses a different XI. Its predicted positions match the staff report in this check. It shows Banzuzi at left DM, Reijnders at AMC and Addai at AMR. The staff report has no visualiser coordinates.

### Visualiser XI

Use **Opponent XI → Visualiser XI** for a separate comparison when FM supplies all 198 points. Each position comes from the visualiser row for that player and zone. The entire view is unavailable if a frame is incomplete, a point is invalid, selection identities change or a slot or role changes across zones in one possession state. Each lineup keeps separate moves and drawings. Six players were common to the projected and visualiser XIs for this fixture.

| Bournemouth, 7 February 2032 | Players |
| --- | --- |
| Both | Nichols, Milosavljević, Reijnders, Fellows, Gnonto, Tel |
| Projected only | Charles, McConville, Leroux, Banzuzi, Santos |
| Visualiser only | Van der Gouw, Giay, Doyle, Wright, Aaronson |

## When a position is available

1. Prefer a live FM point for the same player, selection index, position, side, role and ball zone.
2. To reuse a live point across players, require the same eleven distinct pitch positions with sides in that possession state. Match the role at the requested position. Player IDs, selection order and other players' roles may differ.
3. For recordings, require the same game build and pitch dimensions. First check the full pair of shapes, roles, selection order, style (10) and width (1111652208). Otherwise match the active formation and role at the sided position. Prefer the same active roles across the team. Within each match, prefer the same links between the two shapes when available. This shared default does not certify the opponent's instructions or tactical width.
4. Disagreement within the selected group blocks a point for that zone. A conflicting live point blocks the recorded track for that role. A malformed live formation blocks recorded positions for that zone. The board never borrows positions from another formation.
5. Leave unavailable points off the pitch. A manual move takes priority over all sources. Reset removes moves for the displayed board and retains drawings.

## Pitch geometry

The canvas fits the measured pitch aspect ratio inside the viewport. Markings, FM anchors and zone selection share the same touchline margins. The penalty area extends 16.5 m, the spot is 11 m from the goal line and the penalty arc has a 9.15 m radius. Its end angle is computed from the intersection with the box. [IFAB Law 1](https://www.theifab.com/laws/latest/the-field-of-play/)

## Data format

[PreparationZones.tsv](../tools/visualiser/replay/PreparationZones.tsv) stores FM coordinates in metres from the centre of a 100.58 × 75 m pitch. Each XY row contains nine pairs of across and forward coordinates. Positive across is right for the team. The ball's depth changes in the outer loop and width in the inner loop. Both use −66, 0 and +66 percent of the respective half-axis. An IP or OOP row contains the 22 position/role labels (IP first) and eleven zero-based XY row indices. The board turns the defending ball zone through 180 degrees. It turns the away team to face the home goal.

We excluded incomplete or out-of-bounds replies, intermediate formation changes and entire layouts with differing repeat readings. [PreparationConflicts.tsv](../tools/visualiser/replay/PreparationConflicts.tsv) contains no coordinates. Each of its eleven masks marks disputed zones for one slot, starting at bit zero in XY order. This blocks reuse of conflicting positions through a broader match. No averaging, interpolation or spacing correction applies to FM points. The native tests replay all 37,719 retained player points with new player IDs.

## Example with the ball in the centre lane

In the first formation pair, FM gave the following depths in metres from halfway. Negative values are in the team's own half.

| Role at the single DM slot | Build-up | Progression | Final third |
| --- | ---: | ---: | ---: |
| Defensive Midfielder | −25.32 | +5.37 | +20.47 |
| Deep-Lying Playmaker | −27.40 | +3.45 | +23.44 |
| Half-Back | −27.74 | +1.54 | +19.44 |

A right Box-to-Box Midfielder was 15.21 m right of centre during progression in one 3-2-4-1 setup and 10.26 m in a 5-2-1-2. The right Inside Forward in the first setup moved from 27.00 m wide to 24.19 m and then 12.96 m. A role alone cannot determine a position.

## Club and match coverage

The board uses live fixture, team and person references. Each source keeps its own player identities, slots and roles. The opponent’s **Tactical data** tab reads the separate scouting report through `ExpectedTactic` and `ExpectedTacticalStyle` with `TeamRequestingReport`. FM’s instruction asset resolves each option ID to its localised `FullContextName`.

For a reduced-detail previous match, FM can repeat attacking slots in the defensive summary. The board suppresses defensive assignments when FM reports no defensive data. If FM returns an out-of-bounds point, the reader can request a new 105 × 75 m pitch for both teams. It never clamps or combines results across sizes.

[PreparationPairs.tsv](../tools/visualiser/replay/PreparationPairs.tsv) holds two additional paired layouts measured twice in the native Tactics screen. Each block has eleven rows. Each row has attacking position and role masks, defensive position and role masks, then nine attacking and nine defensive metre pairs in the same order as the XY table. All 22 roles, positions, sides and links must match, in the same selection order, independent of player identity. A different build, pitch size, unresolved role, disputed zone or changed link blocks reuse. A disagreement with a live point blocks that track. These measurements do not expand the less specific role catalogue.

[PreparationCaptures.tsv](../tools/visualiser/replay/PreparationCaptures.tsv) contains the [automated captures](../tools/visualiser/README.md). Each header records build, pitch length in metres and coverage type. Width is 75 m. PAIR requires all 22 roles and links. IP requires an attacking lineup with no defensive match data. IP-LINKS requires both sets of slots, the known roles and the same menu conflicts. A role marked with ! identifies a rejected input. It was never applied or measured. Each dash is an unavailable coordinate. Unknown defensive roles cannot produce defensive coordinates.

The reader uses selection index order where available. Otherwise it uses the order of the report’s attacking rows and joins the defensive rows by person ID. Rebuilding a tactic can change points even when all roles and slots match. The exporter compares raw coordinates across setups, including any reused controls. For attacking-only jobs it also requires different defensive contexts. It discards differences without averaging. A measured role default describes the test setup. It cannot certify a particular opponent’s hidden instructions.

In controlled FM27 tests, changing attacking width or defensive line changed both grids. Swapping selected players also changed both grids with all 22 roles fixed. Each reversal restored every point. This means the same formation and role labels do not identify a unique player projection. A swap changes many properties together, so these tests cannot attribute the effect to traits alone. The capture tool checks the selected test players across repeats. Use the Visualiser XI for the complete player-specific grid when FM supplies it. For a different XI, check the position source in each player’s panel.

A complete Visualiser with a different formation can coexist with a measured report pair. The pair must match the report’s own roles and links. Malformed projections and disputed zones remain blocked.

In the match Tactics panel the reader requests the current Match reference, teams, time, pending changes, players on the pitch and both teams’ tactical positions. An incoming substitute can retain a selection index above ten. A confirmed on-pitch identity and unique selection index are required. The view is a snapshot. Refresh after changes. On-pitch positions are tactical Visualiser positions, not player tracking from match footage.


### Formation view

The static diagram uses 24 neutral slot centres measured twice from FM27’s positional `FMTacticsPanel`. The board rotates one diagram onto each half. Each player uses the active lineup’s own sided slot. This view shows assignments independently of ball movement. Its edits use a separate plan. A missing slot stays unplaced. Static positions and manual edits count as zero Visualiser samples.

On a dismissal, the on-field list defines the team size. The board never restores a missing eleventh player from another XI. A complete short-handed formation can reuse a point only at the same sided slot and role. Use drag and drop for manual placement. A click on the pitch cannot move the selected player.
