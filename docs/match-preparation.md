# Live Match Preparation

Open **Tactics → Match Preparation**. Before kickoff, you can also open it from Team Selection and Team News. In a match, open Tactics again after FM confirms a change. Pause play for a stable view.

Match Preparation stays visible and dimmed behind FM dialogs. To return to the board, select **Cancel** if FM asks whether to save before quitting. Select **No** if FM only asks whether to quit. A drag still in progress is cancelled. Completed edits remain subject to the same pause and fixture checks.

## Board controls

Home players use blue. Away players use red. The same colour identifies a player’s number, name and role on the pitch. A yellow outline marks the selected player. Amber role text warns of a slot conflict.

Hover over a tool for help. The name card and formation icons switch names and roles on or off independently. The grid selects a ball zone. The panel icon hides or shows the lineups. In player details, the arrow returns to the lineup and the person icon opens the FM profile when available.

## Live pitch

In Match Tactics, **Live pitch** shows the current match engine frame. The reader checks both teams against the match panel and links the on-field player references to the engine entities by unique player ID. A sent-off player can still have an entity. Only the confirmed on-field list supplies markers. The ball and each active player must agree with FM’s 2D positions after the game converts the engine coordinates to pitch coordinates. Both teams use the same pitch axes. The direction indicator follows FM when the teams change ends.

During a replay or a delay, **Last confirmed** shows the most recent verified frame and its match time. A change of fixture, players or red cards ends that display. Before the first verified frame, **Formation view** shows the lineups. Pause the match if FM advances faster than the lineup checks. **In possession** and **Out of possession** select which role labels to read for both teams. Select a marker for details.

## Edit a paused frame

Pause FM in **Live pitch**, then select **Tactics board**. FM must confirm the local pause and stop playback. The board checks a fresh read against the displayed frame. The match, period, slice, clock, direction, pitch dimensions, players and every position must agree. The button stays disabled until a verified pause is available.

Drag a player to move them. Selecting empty space never moves a player. The ball stays at its original point. Use the drawing tools, **Erase** and **Undo** as usual. **Reset frame** restores all markers and removes drawings. You can undo this reset.

Switch to **Live pitch** for the original frame or **Phase preview** for the separate tactical plans. Switch back to **Tactics board** during the same pause to recover your edits. A background update keeps edits only if FM confirms the same frame and lineup. Resuming play, changing or losing the verified frame, selecting **Refresh** or closing the board clears these temporary edits. A later pause starts from its own verified frame. No snapshot is written to disk.

## Which tactic FM supplies for Phase preview

- Before the team sheets, the board checks the next fixture on each club, both team IDs, match date, pitch dimensions and next opponent. It requests the full TeamTacticReference on both sides. The opposition is a prediction. An opposition report must also agree with the tactical style and the supplied instruction options.
- At Team News and in Match Tactics, MatchReference supplies a separate MatchTacticReference for each team. The board checks the current players, pending changes, submitted and draft instructions, selection indices and both linked roles. A dismissal can reduce the team size. An empty padding row is valid only with no player, indices −1 and position zero.
- For a match the reader compares mentality, 29 team instruction options and 17 individual instruction groups per active player against FM’s baseline. It also reads personalised instruction flags. A pending change or a tactical tweak the reader cannot verify blocks projected movement.
- The scouting panel continues to show the scout’s prediction. It does not describe the live instructions.

## How preview positions qualify

The Visualiser accepts a native tactic, pitch length and width, ball X and Y and possession. The board requests signed ball coordinates at −66, 0 and 66 percent of each half-axis. It reverses both axes for the defending team. Both teams see the same ball location. FM returns metre coordinates from the centre of the pitch.

Each request uses a fresh tactic handle for all instructions and positions. The board repeats the read and checks for the same context and identical points by player. It checks the echoed ball, pitch boundaries, person, selection index, sided position and role for every player in all 18 grids.

Each ball zone needs two matching reads for every player. A bad point affects that zone alone. **FM Visualiser · separate tactic** identifies positions from the separate Visualiser XI. Select the **ⓘ** on a team card to see lineup details and any differences in players or roles. This keeps the current lineup. To switch to FM’s separate lineup, select **Visualiser XI** in the opponent menu above the pitch.

When a zone lacks verified points, **Formation view** uses the selected opponent XI and FM’s measured formation slots. The shape stays fixed as the ball moves. **Estimated slots** identifies missing assignments filled from player positions or open slots. The formation never contributes to the verified zone count.

During a match, the board can also show your current XI as a fixed shape. FM must confirm who is on the pitch and supply a distinct formation slot for every player in the selected possession state. The board keeps your manual moves and uses verified phase coordinates when they become available. The **AIWB** badge identifies the Advanced Inverted Wing-Back in possession. The defensive role stays separate.

An amber dot inside **Refresh** means FM is updating the lineup. The current lineup stays visible. Background checks that finish within half a second show no dot. Before kickoff, the default order is Fixture XI, Opposition Report, Projected XI, Visualiser XI and Last XI. When all are incomplete, **Estimated XI** uses the opponent’s squad, known injuries, best positions, recent starters and minutes. An open slot means FM supplied too few names.

Drag a player or select **Place on pitch** in their details and choose a point. Manual placements are labelled separately. A move made before FM supplies a unique ID stays with that player object for this session. If a saved point could come from the former diagram, place that player again to confirm it. Each lineup, phase, lane and possession has a separate plan. The selected phase follows lineup changes and reopens with the fixture. Undo history lasts until the board closes. Reset shape keeps drawings.

The [historical capture audit](match-preparation-history.md) is separate. Its coordinates and static formation diagrams are excluded from the mod build.
