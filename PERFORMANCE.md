# FM27 performance test on Apple silicon

**Moneyball 5.8.3 still has a small performance cost.** In the first minute, it found 1,608 players, up from 1,256 in 5.8.2. FM27 averaged 29.66 FPS during discovery and 29.74–29.90 FPS without Moneyball. With a matching cache, the longest frame after **Continue** took 232 ms. The two runs without Moneyball ranged from 231 to 699 ms.

This test covered one career on one Mac. It measured Unity frame intervals on a fixtures screen. It did not measure a complete first scan, 3D matches, input latency or GPU presentation. See the [usage guide](README.md#first-scan-and-updates) and [in-game checks](MONEYBALL_PARITY.md#check-a-career-in-fm27).

## Test setup

On 18 December 2026, FM27 27.2.1.2536568 ran in a window on macOS 27.2.1 with BepInEx 6.0.0-be.788. Each test used a copy of the same Hull City save from 26 November 2031. A temporary BepInEx plugin timed successive Unity Update calls with a monotonic clock in five-second batches. **Off** means the loader and meter ran without Moneyball.

- **First scan** — The player, statistics and fixture caches were set aside. The screen stayed on Europa League fixtures. Samples started about four seconds after discovery began, after the load screen. The player count comes from the scan's first one-minute progress report.
- **Continue** — One click advanced the copy from 19:30 to 21:45. The first 30 seconds include the screen change. The 4–30 second sample shows ongoing work after the transition. Each run simulates results again, so the number of changed players can differ.
- **Measurements** — P99 is the time within which 99% of frames finished. FM CPU is the FM27 process's CPU time divided by elapsed time, sampled about every two seconds by macOS. One core equals 100%. This excludes the Python worker. The meter's own CPU counter disagreed with macOS and was discarded.

## 5.8.3 retest

Both baseline runs and the first-scan test used fresh game processes. The last cached test used a new worker after returning to the FM title screen and restoring the original caches. One additional meter-only launch failed in CoreCLR garbage collection before loading a save. It produced no frame sample. The crash report does not establish the cause.

### Player discovery

The 5.8.3 scan shared a player reference across one-shot field reads. It released that reference after all replies arrived or the request expired. It limited full statistics requests to two rows per frame and kept the adaptive time limit.

| Build | Players at first minute report | Stat updates | FPS over 60 s | P99 ms | Worst ms | Frames over 50 ms | FM CPU |
|---|---:|---:|---:|---:|---:|---:|---:|
| Off, first run | — | — | 29.90 | 34.39 | 37.36 | 0 | 23.3% |
| Off, repeat | — | — | 29.74 | 36.10 | 38.23 | 0 | 22.4% |
| 5.8.2, earlier test | 1,256 | 1,016 | 29.72 | 40.09 | 60.61 | 2 | 29.2% |
| 5.8.3 | 1,608 | 1,318 | 29.66 | 39.62 | 51.18 | 1 | 27.2% |

The first minute produced 28% more players and 30% more stat updates than 5.8.2. Two biography requests still lacked a field after retry. They remained incomplete. These counts measure discovery and do not predict total scan time. The frame samples start about four seconds after discovery began. An intermediate build found 2,259 players but had four frames over 50 ms and used 31.3% FM CPU. Version 5.8.3 uses the tighter limit.

### Continue

Clicking Continue pauses Moneyball polling and dispatch for two seconds. The plugin checks FM's processing flag before resuming. With a matching fixture calendar, Moneyball defers the division lookup and duplicate squad profiles until scouting is used. The worker loads archive details when you first open scouting or a player profile. For an exact match with at least 10,000 players it keeps validated records in compact blocks until the first change or view.

In separate worker runs, peak memory before opening scouting fell from 932 to 544 MiB with the archive deferred and to 237 MiB with compact blocks. The first Squad query after startup took 3.31 seconds with compact blocks versus 2.36 seconds with only the archive deferred. The first page hashes for Squad, CM, ST and GK matched. The running worker used 224 MiB of resident memory before Continue.

| Run | FM resident memory before click, MiB | FPS over 30 s | P99 ms | Worst ms | Frames over 50 ms | FPS from 4–30 s | FM CPU over 30 s |
|---|---:|---:|---:|---:|---:|---:|---:|
| Off, first run | 1,768 | 29.37 | 36.41 | 231.04 | 6 | 29.83 | 21.5% |
| Off, repeat | 299 | 28.66 | 39.64 | 698.60 | 8 | 29.80 | 24.5% |
| 5.8.3 during discovery | 744 | 28.88 | 43.00 | 491.93 | 8 | 29.59 | 32.1% |
| 5.8.3 cached, before compact blocks | 789 | 28.72 | 52.19 | 533.22 | 9 | 29.56 | 34.4% |
| 5.8.3 cached, compact blocks | 2,253 | 29.23 | 55.83 | 232.25 | 9 | 29.69 | 26.9% |

The baseline varied by 468 ms. The longer baseline pause coincided with FM's resident memory growing by about 1 GiB during the transition. Both the memory and frame samples are observations. They do not establish causality. The intermediate build paused for 432 ms with a cache and 657 ms during discovery after a reload.

The final cached run restored 171,442 players in 2.90 seconds. Continue reached 21:45. The plugin checked all 3,266 candidates from 210 team results in 32.1 seconds, with zero incomplete records and zero errors. The worker received 1,019 updates. Comparing the saved caches confirmed 999 changed stat rows and 20 new ones. The first result reached the worker 2.20 seconds after the plugin observed the clock change.

The worst cached transition frame was within 2 ms of the faster baseline. Two additional frames took 56 and 65 ms during the first second of result checks. The measurements show a small residual frame-time cost and do not guarantee the same pause on every click. The compact-block change applies only to exact cache matches. The uncached test had no player, statistics or fixture cache.

### Normal launch after testing

With the frame meter and test copy removed, FM27 loaded only Moneyball 5.8.3. The original Hull City career opened at 19:30 on 26 November 2031. Its 171,442 players restored in 3.22 seconds. Opening Moneyball showed 13 squad results at 900+ minutes. The league menu included the Premier League and playable leagues. The league refresh completed in 11.0 seconds with zero errors. The original save checksum and preferences were unchanged. All 95 Python unit tests, 19 native checks and 37 installation checks passed.

## Earlier results for 5.8.1 and 5.8.2

The following measurements preceded 5.8.3. The 5.8.1 test ran the first scan before the cached test. The 5.8.2 test reversed that order. Each build ran once, with two runs without Moneyball. CPU use varied even between baseline runs.

### Changes in 5.8.2

- Player and fixture reads share a deadline on the game thread. A missed frame reduces work for at least eight frames. Large batches use part of the following frames' allowance.
- A lineup can return an entire team. Moneyball requests at most four lineups or rosters per frame. The update waits 1.2 seconds for the game clock to settle. Repeated failed reads wait progressively longer, up to four minutes. A new clock change resets the delay.
- Completed player reads reuse their dictionaries. The Python worker shares one index for 89 statistics across players. In an isolated restore test, peak worker memory through startup fell from 1,165 to 939 MiB. The first page of Squad, CM, ST and GK results matched before and after, including scores.

### First scan

The fixtures screen normally ran at about 30 FPS.

| Moneyball | Seconds | FPS | P99 ms | Worst ms | Frames over 50 ms | FM CPU |
|---|---:|---:|---:|---:|---:|---:|
| Off, first run | 30 | 29.87 | 34.36 | 35.30 | 0 | 9.0% |
| Off, repeat | 30 | 29.73 | 34.81 | 96.00 | 1 | 20.1% |
| 5.8.1 | 30 | 28.50 | 95.01 | 168.21 | 28 | 66.3% |
| 5.8.2 | 30 | 29.64 | 40.40 | 52.19 | 1 | 28.1% |
| Off, repeat | 60 | 29.78 | 34.72 | 96.00 | 1 | 20.6% |
| 5.8.1 | 60 | 28.73 | 74.19 | 168.21 | 50 | 66.9% |
| Intermediate build | 60 | 29.82 | 38.67 | 63.55 | 3 | 30.7% |
| 5.8.2 | 60 | 29.72 | 40.09 | 60.61 | 2 | 29.2% |

The change cut frames over 50 ms by 96% in the one-minute comparison. It also reduced throughput. At the first minute's progress report, 5.8.1 had found 7,848 players and requested 491,639 fields. Version 5.8.2 had found 1,256 and requested 94,332 fields. Two player biographies still had an unanswered field after retry. The test stopped before the end-of-scan repair pass. The Squad tab showed 11 provisional results with the 900-minute filter while discovery continued.

### Background updates

Version 5.8.2 restored 171,442 players in 8.05 seconds without a full player check. The first change reached the worker 1.50 seconds after the game clock changed. Moneyball checked 3,233 players from 210 team results and updated 1,008 in 39.5 seconds. The pass finished with zero errors and zero incomplete records. Version 5.8.1 took 39.0 seconds for 1,006 changes. An intermediate build took 80.8 seconds and left one record incomplete.

| Moneyball | Seconds after Continue | FPS | P99 ms | Worst ms | Frames over 50 ms | FM CPU |
|---|---:|---:|---:|---:|---:|---:|
| Off, first run | 0–30 | 29.50 | 34.69 | 199.37 | 7 | 8.6% |
| Off, repeat | 0–30 | 29.37 | 35.84 | 209.37 | 7 | 21.7% |
| 5.8.1 | 0–30 | 29.15 | 41.74 | 402.60 | 7 | 34.2% |
| Intermediate build | 0–30 | 28.33 | 66.78 | 642.06 | 12 | 38.4% |
| 5.8.2 | 0–30 | 28.45 | 66.06 | 538.63 | 12 | 41.3% |
| Off, first run | 4–30 | 29.88 | 34.44 | 35.23 | 0 | 8.6% |
| Off, repeat | 4–30 | 29.92 | 34.36 | 36.20 | 0 | 18.7% |
| 5.8.1 | 4–30 | 29.87 | 40.03 | 44.52 | 0 | 29.7% |
| 5.8.2 | 4–30 | 29.70 | 40.92 | 99.63 | 2 | 32.2% |

**In 5.8.2, Continue paused longer than in either baseline run.** The 539 ms frame ended 1.52 seconds after the click, before the game clock changed and before the fixture checks started. The timing does not identify the cause. After the first four seconds, the average was within 0.22 FPS of both baselines, but two frames still exceeded 50 ms.

### Normal launch with 5.8.2

With the meter removed and the original cache restored, FM27 loaded only Moneyball 5.8.2. The original career opened at 19:30 on 26 November 2031. Moneyball restored 171,442 players in 4.90 seconds and checked the fixture calendar in 9.1 seconds. The Squad tab showed 13 results with the 900-minute filter. The original save's SHA-256 checksum and Moneyball preferences stayed unchanged.

## Player discovery with an older directory, 30 December 2026

The local Moneyball build used a copy of the Hull City career dated 9 May 2032 on FM27 27.2.1.2536568. The earlier directory could guide the scan, but it was too old to restore rankings. Moneyball read known player IDs first, then checked gaps. It verified player data before reuse. Counts are provisional players found in the progress log.

| Run | 1 minute | 5 minutes | 10 minutes | Dispatch time per frame at 1 minute |
| --- | ---: | ---: | ---: | ---: |
| Earlier installed build, range across sessions | 3,236–3,896 | 15,609–16,701 | 26,805–30,850 | 0.81–0.88 ms |
| Test build with copied cache | 9,389 | 34,553 | — | 0.99 ms |
| Repeat with partial cache | 15,413 | — | — | 1.26 ms |
| Second repeat with partial cache | 15,395 | 72,128 | 130,893 | 1.41 ms |

A dash means the run did not reach that sample. The first test entered a match. The next client crashed during a formation change. The last run used the fixtures screen for the first ten minutes. It reached 155,062 players at twelve minutes with zero reported scan errors before the client stalled in role selection. Other activity on the Mac varied. These measurements show early progress and dispatch cost. They do not measure total frame time or guarantee the same speed on a new career.

The offline replay used 186,017 players with indices up to 337,330. The first 16,000 lookups found 16,000 known indices with the old directory and 912 in sequential order. The replay also checked empty ranges, retries and complete coverage.
