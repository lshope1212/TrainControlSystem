# Scenario test results

Branch **Luke_CTC**, commit **a0b2b24** ("Throughput fix"), uncommitted teammate changes preserved
(`claude_setup_prompt.txt`, `docs/integration/WP3_plan.pdf`). Windows 11, .NET SDK 10.0.401, 20 logical CPUs.
2026-12-06.

## How the scenarios were executed

| Method | What it exercises | Where |
| --- | --- | --- |
| **Production-path dry run** (primary) | `Wp3PresentationDryRunTests` in `tests/Integration.Tests`: the real CTC service + its **Manual Dispatch** and **Schedule Builder** view models, the Launcher's **SimulationClockHost** (Run, Pause, 1x/10x, Set Time, Reset System), the **Track Controller operator view model** with the WP3 deployment (GL-H executed by `PiRuntimeServer` over TCP), the production Track Model connection (simulated ticket sales on, as `TrackModel.Wpf` does), the **Train Model view model** (real physics, its Murphy and passenger buttons), and the Train Controller subsystem + pipe receiver with the **Pi hardware Train Controller program** (`HardwareControllerServer`) behind the production TCP backend. Isolated pipes; nothing moves a train or sets a switch/signal/crossing/occupancy/authority | `Test_Evidence/dry_run/*.log`, TRX |
| **Live UI** | The five real WPF windows started by the Launcher, driven by UI Automation (Scenario 0) | `Test_Evidence/live_ui/` |
| **Existing suites** | Baseline of all seven test projects | `Test_Evidence/baseline/` |

"Simulated" Pi = the same program code on loopback TCP on this PC; **not** the physical Raspberry Pi.

## Baseline (before any change)

`dotnet build TrainControlSystem.sln -c Debug`: 0 errors, 52 analyzer warnings. Tests run per project, sequentially:

| Project | Passed | Failed | Failures (all pre-existing, identical to the recorded baselines on 961cd9c…bfb826a) |
| --- | --- | --- | --- |
| TrainControl.Tests | 1155 | 3 | CourseLayout_LoadsTheThreeLinesTogether_WithBlueUnchanged, WorkbookImport_OfTheVf5Format_…, BeaconRequiresExplicitStoppingMetadata_… |
| TrackController.Tests | 336 | 8 | Blue-line map/data and signal-6 expectations (Blue block 3 signal data change) |
| TrackController.Wpf.Tests | 59 | 1 | SendMovementCommand_BlueLine_UsesBlueDraftsAndSwitchRoute |
| TrainController.Wpf.Tests | 15 | 1 | MainUi_EngineerGains_ArePerTrain_AndValidated (expects the old default gains) |
| CTC.Wpf.Tests | 125 | 0 | - |
| TrackModel.Wpf.Tests | 38 | 0 | - |
| Integration.Tests | 98 | 18 | 6 AuthorityContinuity, 4 UnsafeProtectionZone rows, RerouteWhileApproaching, 2 CourseNetworkData, RouteWithoutSignals, AfterTheGrant_BrokenRail, 2 ExistingTrainModelReceivesDemand, MovingTrain_CrossesABlockBoundary (Blue-line fixture/data drift) — 44 min |

None of the failing tests covers the Green Line presentation path; they are Blue-line data/fixture drift and one
outdated default-gain expectation (WP3-19).

## Scenario 0 — Startup

| Check | Expected | Actual | Result |
| --- | --- | --- | --- |
| Launcher → Launch All (live) | Five module windows | All five windows within 3 s: "Track Model — Control Dashboard", "Train Model Console", "CTC Office", "Train Controller — Main UI (Driver / Engineer)", "Track Controller"; Launcher shows all *Running*, clock delivered to CTC, Train Model, Track Model (`live_ui/s0-*.png`, `live-s0.log`) | ✅ UI |
| Clock initialisation | 12:00:00, paused, 1x | Dry run S0.2; live: Launcher "Paused, 1x" | ✅ |
| Set Time 09:00:00 (live and dry run) | Clock and start time 09:00:00 | Live: "System Time · Paused · 1x · Start 09:00:00"; dry run S0.3 | ✅ UI |
| Reset System (live and dry run) | All five confirm; clock at start, paused, 1x | Live: Launcher "System reset … complete: every module confirmed; clock at its start time, paused, 1x"; Track Controller "System reset: 16 territories restarted with the current deployment … Waiting for fresh track feedback" then 241/241 current; dry run S0.4 "All 5 modules confirmed their reset". **Live UI glitch:** CTC header also showed a stale "The clock did not start the system reset…" line next to "System reset complete" (P3, see Continuous results) | ✅ UI |
| Run 1x (live and dry run) | 1 s per s | Live: 09:00:11 after 11.4 s wall (read ~1 s before the screenshot); dry run 1.00 s/s, CTC and Train Model follow (S0.7, S0.8) | ✅ UI |
| Green layout loaded | All three course lines | Track Model loads the course at start-up; CTC and the Track Controller receive it (S0.1, S0.5) | ✅ |
| Track Controller territories | 16 waysides, GL-H on the Pi | WP3 deployment loaded through the operator view model; GL-H fresh over TCP (S0.1, S0.6) | ✅ (Pi simulated) |
| Software and hardware Train Controller init | Odd IDs software, even IDs Pi | TRAIN-002 ControllerType Hardware via `TrainFleet`; Pi link Active once 002 runs (S1.10) | ✅ (Pi simulated) |

**Required start-up / loading order (verified):** Launcher (hosts the clock) → Launch All → Track Controller loads
the deployment (**before** any dispatch; it requires maintenance mode only for PLC/placement changes) → PLC load in
maintenance mode, then maintenance off → CTC Set Time → Reset System → Run. Track Model layout loads itself. The
schedule is loaded after the manual dispatches (train IDs are allocated at upload).

Plan open issues re-checked: Launcher tabs — still open (WP3-16). Reset confirmation — implemented and verified
(all five modules confirm; failures are named). Hardware territories/Pi controllers come back clean after reset —
verified with the simulated Pi programs (S0.6 after the reset; R.5-R.7 after the second reset); physical check open.

## Scenario 1 — Morning service

| # | Expected | Actual (iterations 3, 4a) | Result |
| --- | --- | --- | --- |
| 1 Manual dispatch with destination + arrival | Train 001 to Dormont, arriving clock + 4 min | Manual Dispatch offered 001; route GREEN-63 → GREEN-73 (1300 m); detected on track within 1 s | ✅ |
| 2 Route, speed, authority | Within limits | Suggested 5.00 m/s (route minimum limit 11.11), authority 1300 m = route length | ✅ |
| 3 Sent to the Track Controller | Same request, within limits | Same request ID at GREEN-63; authorized 5.00 m/s / 1300 m | ✅ |
| 4-5 Leaves the yard; occupancy propagation | One block, three modules | GREEN-64 occupied in Track Model, Track Controller and CTC 25 s after the dispatch; CTC followed 63 → 64 → 65 | ✅ |
| 6 Manual dispatch to a block | Second train to a block | Train 003 RED-9 → RED-6 on the Red Line (keeps the Green loop free); Manual Dispatch offered **002** by default (WP3-12) | ✅ (runbook: pick 003) |
| 7 Manual → automatic | Mode changes, queue held/released | Manual for 001/003, Automatic released 002 | ✅ |
| 8 Load schedule | Valid demo CSV | `wp3-green-schedule.csv` → "Queued 1 train(s) for Green Line. Train 002: GREEN-63 → … → GREEN-73" | ✅ |
| 9 Automatic dispatch | 002 at 09:06 | Dispatched 09:06:05, detected; stopped Glenbury, parked Dormont | ✅ |
| 10 Train 002 on the hardware controller | Pi, not software | ControllerType Hardware, Pi link Active, Pi output not fail-safe with power > 0. With the Pi stopped it stays fail-safe — no software fallback (S5.9) | ✅ (simulated Pi) |
| 11 Throughput | Tickets/hour per line | Green > 0 after the first simulated minute, = sum of its stations = Track Model per station; Red separate; 0 after reset | ✅ |
| 12-13 Pause / resume | Everything stops/continues | Clock, CTC time, Train Model positions, Train Controller time unchanged over 3 s; resumed | ✅ |
| 14-15 10x and back to 1x | Clock 10x, trains run | 10.0 s/s; trains kept running; back to 1x | ✅ with caution (WP3-07) |

**Throughput convention (implemented):** a line's throughput (tickets/hour) is the sum, over the line's physical
stations, of the tickets sold in the preceding 60 **simulated** minutes; each station draws 0-3 tickets per simulated
minute (`TicketSalesOptions`); nothing accrues while paused or for deliberate clock jumps; CTC replaces (never adds)
the per-station values from complete Track Model snapshots, so nothing is double counted; Red and Green are separate;
Reset System retires the old run so it cannot repopulate (verified: Green throughput 0 after the reset).

**Exact demo values:** see the runbook (001 → GREEN-73 arriving clock + 4 min; 003 RED-9 → RED-6 arriving clock + 2
min; schedule 002 GREEN-63 09:06:00, Glenbury 09:07:30 dwell 20, Dormont 09:10:30 dwell 7200).

Attention points checked: unique IDs (CTC refuses a duplicate; schedule columns take the lowest free ID), no
conflict between manual and scheduled trains as long as only 001 runs the loop (WP3-01), start block availability
(002 was released only when GREEN-63 was clear), no authority gaps on Green at 1x (only at 10x near line speed),
no stale occupancy seen in CTC (tracking stayed *Tracking*), schedule timing on time.

## Scenario 2 — Wayside safety

| Check | Expected | Actual | Result |
| --- | --- | --- | --- |
| Load PLC | Demo PLC loads | Loaded into GL-F; "Program loaded. Automatic evaluation active." — **only possible in Track Controller maintenance mode**, which emergency-braked every moving train when done mid-run (iterations 2, 3: 001, 002 and Red 003 at the same second) → moved to Scenario 0 | ✅ (in Scenario 0) |
| Boolean only | Only Boolean variables | `plc boolean_v1`; every statement a Boolean assignment of AND/OR/NOT (asset test) | ✅ |
| Automatic switch | PLC sets the switch for the train | GREEN-85, GREEN-77 and GREEN-28 set Reverse at 09:18 for Train 001's return (Train 001 at GREEN-87); Track Model and CTC show Reverse | ✅ |
| Traffic signal | Changes when the route clears; same in all modules | GREEN-108 Red → Green when the route was granted; Train Controller traffic light shows aspects | ✅ |
| Crossing GREEN-108 | Down on approach, up after | Closed when Train 001 reached it (09:35:37), open after it passed (09:36:36). Closes as soon as the route is granted (~2.4 km early) and toggled during start-up/maintenance (WP3-09) | ✅ |
| Crossing GREEN-19 | (plan mentions it) | Not reached in the presentation window (it is ~20 simulated minutes further at 15 km/h); same Track Controller logic, no Pi | Not demonstrated |
| PLC + independent checks; authority withholding | Unsafe → no authority | Closures and all three track failures withheld authority (S2.6b, S3.7-*-auth); conflicting requests withheld (WP3-01) | ✅ |
| Close block for maintenance | Confirmed, train stops short | GREEN-115 closed; Train 001 stopped in GREEN-114/before it with the service brake | ✅ |
| CTC switch command through the TC | Applied | RED-52 (block in maintenance) Reverse → Track Model and CTC Reverse. GREEN-13 (on Train 001's route) stayed Normal — reserved (WP3-11) | ✅ (RED-52) |
| Manual switch from the Track Controller UI | Applied in maintenance mode | RED-52 → Normal in Track Model and CTC. Iteration 4a entered maintenance mode while Train 001 was still rolling toward the closure → one authority emergency brake; with all trains standing: none | ✅ (trains standing) |
| Reopen | Normal operation resumes | Train 001 continued past GREEN-115 | ✅ |
| Trains not stranded | - | Train 001 continued; 002 parked by design | ✅ |

Exact elements for the presentation: switches GREEN-85/77 (PLC, automatic), crossing/signal GREEN-108 (Pi territory
GL-H), maintenance block 4 blocks ahead of Train 001 (GREEN-115 in the dry run), switch RED-52 for 2.7/6.8.

## Scenario 3 — Track and environment

| Check | Expected | Actual | Result |
| --- | --- | --- | --- |
| Layout loaded and displayed | Green Line | Course lines loaded at start-up (live and dry run) | ✅ |
| Track properties | Length, grade, elevation, limit, direction, crossing, heater, beacon | GREEN-108: 100 m, 0 %, 0.5 m, 28 km/h, Forward, crossing, heater. **Direction of travel not displayed** in the window (WP3-13) | 🟡 |
| Track circuit sent = received | Same | Track Model head block commanded speed = Train Model commanded speed; authority > 0 both | ✅ |
| Ticket sales / waiting | Per station | Tickets/hour and waiting > 0 at Green stations | ✅ |
| Boarding / disembarking | Numbers at the stop | **Automatic exchange never fired** (15 s into the 45 s dwell, iterations 2, 3, 4a). The Train Model *Exchange Passengers* button: 24 boarded / 0 alighted; Track Model Boarding 24, Waiting 0; train carries 24 (WP3-03) | 🟡 (button) |
| Temperature + heaters | Heaters on below freezing | Through `Send-TrackModelTemperature.ps1`'s message: all heated Green blocks On at 20 °F, Off at 68 °F; no UI control (WP3-05) | 🟡 / ✅ |
| Broken rail / track circuit / power | Indicated, propagated, no authority, cleared, resumes | On GREEN-120 (it. 2), GREEN-40 (it. 3, 4a): Track Model lists it; Track Controller and CTC show it occupied/unsafe; no grant reaches into it; cleared everywhere within 5 s | ✅ |

Failure blocks for the presentation: **GREEN-40** (no train reaches it during the presentation). Train-path failure
demonstrations (failure ahead of a moving train) are covered by `FailureRecoveryIntegrationTests` (GREEN-69 on the
GREEN-63..76 route) and `docs/integration/FAILURE_RECOVERY_DEMO.md`.

## Scenario 4 — Inside the train (Train 001, 1x)

| Check | Expected | Actual | Result |
| --- | --- | --- | --- |
| Power → force, acceleration, velocity | Shown, consistent | Physics consistent (P > 0, v, a in the Train Model state; `TrainPhysicsTests`); **window shows power and speed only** — no force, no live acceleration (WP3-04) | 🟡 |
| Properties and dimensions | Length, height, width, mass… | Length, height, weights, max values shown; **width missing** | 🟡 |
| Crew and passengers | Counts, change after stop | "capacity / N crew"; 0 → 24 after Dormont | ✅ |
| Track circuit speed/authority | Received | as Scenario 3 | ✅ |
| Beacon | Station, distance, side | "Dormont/Right", "Inglewood/Left" etc. received | ✅ |
| Cabin temperature, lights, doors | Follow the controller | Setpoint 18 °C reached the Train Model, cabin cooling; lights toggled; right doors at Dormont | ✅ |
| Passenger emergency brake | Stops; reset by the driver | EB stop; driver E-brake reset after stop; moved again | ✅ |
| Service brake | Applied by the controller | On station braking / closure stop / driver | ✅ |
| Engine failure | Detected ~1 s, stop, latched, Reset failures | Detected, stopped, still latched after the fix, cleared by Reset failures, resumed | ✅ |
| Signal pickup failure | same | same | ✅ |
| Brake failure (with service brake) | same | same (brake lamp → emergency brake) | ✅ |

Train 001 stayed usable for Scenario 5 after every failure (it resumed each time at 1x). At 10x one **spurious**
engine-failure latch occurred (iteration 3, WP3-02) — keep Scenario 4 at 1x.

## Scenario 5 — Driver and engineer (1x)

| Check | Expected | Actual | Result |
| --- | --- | --- | --- |
| Automatic regulation, commanded speed/authority, remaining authority | Setpoint = commanded; authority counts down | Setpoint ≤ commanded speed; remaining authority > 0, recalibrated per block (log) | ✅ |
| Manual speed up/down, safety limit | Request followed, capped | 3 m/s → setpoint 3 m/s; 100 m/s capped at the commanded speed | ✅ |
| Kp/Ki change + restore | Applied | 50 000/5 000, restored 100 000/10 000 | ✅ |
| Service / emergency brake, reset | Applied; reset when stopped | Applied; E-brake reset after stop; moved again | ✅ |
| Cabin setpoint, lights, doors, interlock | Work; doors closed while moving | All as expected; door request while moving refused | ✅ |
| Announcement, station approach braking, stop, platform-side doors, dwell, departure | At a station | Train 001 re-planned to Inglewood (GREEN-132): "Next station: Inglewood. Doors will open on the left." → station braking → stopped → left doors → 20 s dwell → departed (iteration 3; 4a/4b see Continuous results) | ✅ |
| Train 002 really on the Pi | Not software | Hardware backend only; Pi link Active; no software fallback when the Pi is down | ✅ (simulated) |
| Pi communication loss | Train 002 fail-safe; Train 001 unaffected | Pi program stopped → Train 002 fail-safe (power 0, EB) in 7-114 ms; Train 001 no new emergency brake | ✅ (simulated) |
| Recovery | Reset failures after the link returns | Link back within the 2 s reconnect; fail-safe stayed latched until Reset failures; then cleared | ✅ (simulated) |

Physical Raspberry Pi: **not tested** (no device here). See `Hardware_Verification_Checklist.md` E1-E8.

## Additional diagnostics

| Test | Result |
| --- | --- |
| `TwoGreenTrainsReturningToTheYard_BothLeaveTheLoop("GREEN-66")` (follower in the same direction) | **Passed** (3 m 51 s); follower made 20 authority emergency brakes on GREEN-77..85 |
| `TwoGreenTrainsReturningToTheYard_BothLeaveTheLoop("GREEN-86")` (second train requests the loop while the first is in it) | **Deadlock**: both *Withheld — Conflicting active movement requests overlap this route* from 09:22:31; Train 001 did not leave the loop within 8 min (WP3-01) |
| `SingleTrainNearLineSpeed_EmergencyBrakesAtOneAndTenTimes` | 0 emergency brakes at 1x (2.5 min), 10 at 10x (10 simulated min); train finally withheld (WP3-07, WP3-15) |
