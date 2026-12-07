# Remaining issues

Found during the WP3 dry run on Luke_CTC @ a0b2b24 (2026-12-06). No production code was changed; every item lists
the smallest recommended fix for the team to review and prioritise. Evidence files are in `Test_Evidence/`.

Priorities: **P0** prevents the presentation or compromises safety behaviour · **P1** prevents earning a rubric
point · **P2** makes the presentation unreliable, confusing or difficult · **P3** cosmetic / non-essential.

| ID | P | Module | Summary | Rubric affected | Workaround in the runbook |
| --- | --- | --- | --- | --- | --- |
| WP3-01 | **P0** | Track Controller + CTC | Two trains with conflicting requests on the Green loop withhold each other forever (deadlock) | 2.6, 4.10, 6.1, storyline | Only one Green train runs the loop at a time; Reset System to recover |
| WP3-02 | **P1** | Train Controller | Spurious latched failures at 10x / under load: Pi link (Train 002) and engine (Train 001) | 4.10, 5.95, storyline | 1x for every demonstration; Reset failures |
| WP3-03 | **P1** | Train Model | Automatic passenger exchange never happens at a service stop | 3.3, 5.2 | Train Model **Exchange passengers** button during the dwell |
| WP3-04 | **P1** | Train Model | UI shows no tractive force, no live acceleration, no width | 5.0, 5.1 | Say F = P/v from the shown power and speed; quote the datasheet width |
| WP3-05 | **P1** | Track Model | No control to set the environment temperature | 3.6, 3.7 | `Demo_Assets/Send-TrackModelTemperature.ps1` |
| WP3-06 | P2 | Track Controller | Maintenance mode (needed for PLC load and manual switch) emergency-brakes every moving train on every line | 6.7, 6.8 | Load the PLC in Scenario 0; manual switch only while all trains stand |
| WP3-07 | P2 | CTC / Track Controller / Train Controller timing | At 10x, trains near line speed (and close followers) make authority-violation emergency brakes at block boundaries | 1.4, 4.0, storyline | 10x only for slow transits (Train 001 at 4.2 m/s in Scenario 2) |
| WP3-08 | P2 | CTC | Yard return runs the whole loop at the slowest civil limit (15 km/h); GREEN-85/GREEN-108 are ~15/30 simulated min after Dormont | 6.1, 6.5, 3.8 timing | 10x during Scenario 2 transit |
| WP3-09 | P2 | Track Controller | Crossing GREEN-108 closes when a granted route covers it (km before the train), and flaps during start-up/maintenance | 6.5 (explanation) | Narrate "gates go down when the route is set" |
| WP3-10 | P2 | Train Model / Train Controller | −0.0 m/s at standstill is rejected as invalid input → fail-safe emergency brake on a held train | storyline | None needed when trains are not held for long; Reset System |
| WP3-11 | P2 | CTC / Track Controller | Every Green switch is reserved while Train 001's route covers it, so a CTC switch command on Green has no effect during Scenario 2 | 2.7, 6.8 | Use **RED-52** for the switch demonstrations |
| WP3-12 | P2 | CTC (UI) | Manual Dispatch offers Train **002** (a hardware train) for the second dispatch | 2.3, 4.10 | Select **003** explicitly |
| WP3-13 | P2 | Track Model (UI) | Direction of travel is not displayed (view-model property exists, unbound) | 3.1 | Say it from the layout ("one-way, Forward") |
| WP3-14 | P2 | Track Controller / deployment | No Green deployment with a Pi territory existed | 6.9 | `Demo_Assets/wp3-green-pi.deployment.json` (GL-H on the Pi) |
| WP3-15 | P2 | Track Controller | A lone train at 10x ended "A wayside withdrew part of the issued route…" withheld (not confirmed permanent) | storyline | 1x; Reset System |
| WP3-20 | P2 | Track Controller | Closing a block ahead of a moving train gives an **emergency** stop (authority revoked to zero before the shorter grant), not the plan's service-brake stop | 2.4 (narration) | Narrate it; close the block ≥ 4 blocks ahead |
| WP3-16 | P3 | Launcher | Not a tabbed window (plan open issue 1 still open) | 1.0 (presentation) | Fixed window layout agreed beforehand |
| WP3-17 | P3 | Train Controller | The latched-link error is logged on every tick (41 453 lines in one run) | - | Clear the event log before Scenario 5 |
| WP3-18 | P3 | Train Model | A retired train stays in the roster with a frozen speed | - | Ignore / select the active train |
| WP3-19 | P3 | Docs / tests | README clock section is stale; 31 pre-existing automated test failures (fixture/data drift) | - | - |

---

## WP3-01 (P0) Conflicting requests on the Green loop deadlock both trains

**What happens.** The Green Line from the yard uses GREEN-77..85 twice: outbound 77→85, then around the one-way loop
GREEN-86..100, then inbound 85→77 to GREEN-101. When a second train's movement request overlaps a train already in
(or committed to) the loop, the Track Controller withholds **both** requests and never resolves it; CTC keeps
renewing both unchanged. Both trains stand forever with zero authority. Only **Reset System** recovers.

**Reproduced four times (production modules, no harness intervention):**

| Run | Trains | Track Controller answer (both trains) | Stuck for |
| --- | --- | --- | --- |
| Dry run iteration 1 (`dry_run/iteration1_original_storyline.log`) | 001 at GREEN-99/100 needing 85+77 Reverse; 003 standing in GREEN-76 (switch 77's zone) waiting to enter 77→85 | (not logged in that build) switch history empty: 85 never moved | 3 simulated hours, until the test ended |
| Iteration 2 (`iteration2_adjusted_storyline_900s_dwell.log`, from 09:26:52) | 001 at GREEN-94/95 in the loop; 002 still **dwelling** at Dormont GREEN-73 when its yard return was requested | both `Withheld 0 m` | 3.5 simulated hours, until Reset System |
| Iteration 3 (`iteration3_runbook_storyline.log`, from 10:24:19) | 001 at GREEN-7 (yard return, after a spurious engine-failure latch, WP3-02); 002 at GREEN-87 behind it on the same route | 002: *Conflicting active movement requests overlap this route.* 001: *A wayside withdrew part of the issued route; authority is zero until the full grant is safe again.* | until Reset System |
| Regression test `TwoGreenTrainsReturningToTheYard_BothLeaveTheLoop("GREEN-86")` | 001 at GREEN-99 in the loop; 003 completes at GREEN-70 and requests its yard return | both *Conflicting active movement requests overlap this route.* (09:22:31) | until the test timed out |

The same test with `"GREEN-66"` (003 dispatched while 001 is still before Dormont, so it follows in the same
direction) **passes**: the conflict is timing-dependent, which is what makes it dangerous on presentation day.

**Root cause (observed).** The Track Controller treats overlapping active requests as a route conflict
(`route_conflict` input in `wayside.plc`; *Conflicting active movement requests overlap this route*), sets the session
unsafe for the newcomer **and** withdraws the existing train's grant (*A wayside withdrew part of the issued route*).
CTC's automatic yard return (`YardReturnPlanner`) issues one request around the whole loop to GREEN-57 and does not
hold the second train short of the contested section. Neither side yields.

**Smallest fix (recommended, medium, safety-critical review needed).**
1. Track Controller: when two requests conflict, keep the earlier **granted** request and withhold only the newcomer
   (first-come priority), instead of withdrawing both. Add a unit test in `TrackController.Tests` for the
   GREEN-86 timing.
2. CTC: when a train's next request would overlap another train's active request in the opposite direction, request
   only up to the last block before the contested switch zone (GREEN-75) and extend it when the other train has
   passed GREEN-101.
3. Keep `TwoGreenTrainsReturningToTheYard_BothLeaveTheLoop` (both rows) as the regression test.

**Presentation workaround (verified in iterations 3-4):** only Train 001 runs the loop. Train 003 is dispatched on
the Red Line; Train 002 parks at Dormont with a 7200 s dwell (in `wp3-green-schedule.csv`) and is released only after
Train 001 has passed GREEN-101. If two Green trains ever both show *Withheld 0 m* with one of these reasons, press
**Reset System** and continue from the current scenario.

## WP3-02 (P1) Spurious latched failures at 10x or under CPU load

- **Pi link (Train 002).** Iterations 1 and 2, with no Pi stop: `Output TRAIN-003: Failed to deliver commands to the
  Train Model: The operation has timed out.` followed by `TRAIN-002: no ControllerResponse within 200 ms` →
  *Hardware link failure detected (latched; Reset failures required)*. Train 002 then sits in fail-safe (emergency
  brake) until the driver presses Reset failures. Not seen in iterations 3 and 4. The PC-side stall alone exceeded the
  provisional 200 ms request timeout (`HardwareLinkOptions.RequestTimeout`); the real Pi adds network latency.
- **Engine failure (Train 001).** Iteration 3 at 10x: five authority-violation emergency brakes on the GREEN-12..7
  descent, then *Engine failure detected (latched)* with no failure injected. Same class as the known Edgebrook
  BrakeFailure flake (detection windows are simulated time, i.e. 0.1 s of wall time at 10x, evaluated right after an
  emergency-brake release).
- **Fix:** Pi request timeout 500-1000 ms or latch only after N consecutive timeouts; suppress engine/brake detection
  while an emergency brake or authority protection is active and for a short time after release; consider wall-time
  minimum windows at high multipliers. **Workaround:** demonstrations at 1x; if a lamp lights unexpectedly, press
  **Reset failures** once the train stands.

## WP3-03 (P1) No automatic passenger exchange at service stops

Iterations 2-4: Train 001 stopped at Dormont (beacon Dormont/Right, service stop, 45 s dwell); after 15 s
`LastExchangeStation` was still empty. Pressing the Train Model's **Exchange passengers** button (Alighting 0) gave
"001: 24 boarded / 0 alighted", the Track Model showed Boarding 24 / Waiting 0 and the train carried 24. The automatic
path (`TrainModel.Wpf` `MainWindowViewModel`, stop target re-armed every tick, see the earlier note in the Train Model
code) never fires. **Fix (small):** arm the stop target once per service-stop beacon and trigger the exchange when the
train has been stopped for ~1 s. **Workaround:** the Train Model presenter presses the button during the dwell.

## WP3-04 (P1) Train Model UI: no force, no live acceleration, no width

`PhysicsService` computes tractive, grade and resistive forces and the net acceleration, `TrainState` carries
`AccelerationMetersPerSecondSquared`, `TrainSpecs` has `WidthMeters` (2.65 m), but the window shows only power command,
speed, weight, length, height, max acceleration. Rubric 5.0 asks to show power, force, acceleration and velocity;
5.1 lists width. **Fix (small):** expose the last tractive force from `PhysicsService` and bind three text fields.

## WP3-05 (P1) Track Model UI: environment temperature cannot be set

The production window shows each block's *Environment temperature* and *Track heater* but has no input. Only the
Track Model TestUI sends `TrackModelTemperatureCommandMessage`, and the TestUI cannot run with the real modules (it
listens on the CTC, Track Controller, Train Model and Train Controller pipes). **Workaround (verified):**
`Send-TrackModelTemperature.ps1 -Fahrenheit 20` → every heated Green block's heater turns on; `-Fahrenheit 68` → off.
**Fix (small):** a temperature box + Apply on the Track Model window calling `ApplyTemperature` for the line.

## WP3-06 (P2) Track Controller maintenance mode brakes every moving train

Loading a PLC and sending a manual switch command both require Track Controller maintenance mode, which withholds
all automatic authority on every line. Iterations 2 and 3: entering it to load the PLC with trains running gave
`001 EB at GREEN-76`, `003 EB at RED-22` (Red Line!) and `002 EB at GREEN-63`, all *AuthorityViolation*, in the same
second; the trains resumed after leaving maintenance mode. **Workaround:** load the PLC in Scenario 0 before any
dispatch (verified iteration 4) and do the manual switch while all trains stand (verified: no emergency brake).
**Fix (medium):** per-territory maintenance mode, or stop trains with a service-brake profile.

## WP3-07 (P2) 10x produces authority-violation emergency brakes

`SingleTrainNearLineSpeed_EmergencyBrakesAtOneAndTenTimes` (one train alone on the Red Line, ~11 m/s): **0** emergency
brakes in 2.5 min at 1x, **10** in 10 simulated min at 10x, then the train was withheld (WP3-15). A follower closing
up behind a leader made 20 (one per block on GREEN-77..85). The Track Controller cycle (500 ms) and CTC renewals are
wall-clock, so at 10x authority recalibration lags ~5 simulated seconds. **Workaround:** 10x only to move the slow
yard-returning Train 001 (4.2 m/s; no emergency brake in the loop at 10x in iterations 3-4). **Fix:** scale the cycles
with the multiplier or brake with the service brake on late authority.

## WP3-08 (P2) Yard return at 15 km/h

CTC plans one speed per movement: the lowest civil limit on its route (`SpeedPlanner.GetMaxPermittedSpeedMetersPerSecond`).
The automatic yard return covers almost the whole Green Line, so it runs at 15 km/h (4.2 m/s): Dormont 09:05 →
switch 85 Reverse ~09:18 → crossing GREEN-108 ~09:36. At 1x the crossing would be reached in Scenario 3. Use 10x for
about 3 real minutes in Scenario 2. **Fix (design):** per-segment speeds.

## WP3-09 (P2) Crossing timing

GREEN-108 closed when Train 001's granted route first covered it (Train 001 at GREEN-87, ~2.4 km away) and reopened
after the train passed (iteration 3: closed at arrival 09:36:05, open again 09:37:04). It also toggled
Closed/Open several times at 09:00:00 during start-up/reset and for 4 s while the Track Controller entered maintenance
mode. Correct and safe, but the gates are down ~15 simulated minutes before the train arrives.

## WP3-10 (P2) Negative-zero speed rejected by the Train Controller

Iteration 2, Train 001 held at GREEN-94: 1 297 × *Invalid controller input: Model.ActualSpeedMetersPerSecond must be
finite and >= 0* and the train shown FAILSAFE (emergency brake) while standing. The Train Model reported −0.0 m/s.
**Fix (small):** clamp |v| < 1e-9 to 0 in the Train Model publisher, or accept −0.0 in validation.

## WP3-11 (P2) Green switches cannot be commanded during Scenario 2

From Train 001's yard-return grant (Train 001 at GREEN-87) every Green switch (13, 28, 77, 85) is reserved; a CTC
switch command on GREEN-13 left it unchanged (iterations 3-4). This is correct interlocking, but the plan's step
"CTC sends a switch command" cannot be shown on Green then. **Runbook:** use RED-52 (no train route) for 2.7 and 6.8,
verified: CTC Reverse → Track Model Reverse → CTC shows Reverse; Track Controller manual Normal → Normal everywhere.

## WP3-12 (P2) Manual Dispatch default train ID

The ID list offers the lowest free ID, so after Train 001 it offers **002**, a Raspberry Pi train. If accepted, the
schedule's train becomes 004 (also a Pi train) and the plan's "Train 002 from the schedule" storyline breaks.
**Runbook:** pick 003. **Fix (optional):** prefer software IDs in Manual Dispatch.

## WP3-13 (P2) Track Model: direction of travel not shown

`BlockViewModel.TravelDirection` exists but no element binds it. **Fix (small):** one more row in Block Information.

## WP3-14 (P2) Pi deployment for the Green Line

No sample deployment assigned a Green territory to the Pi. `Demo_Assets/wp3-green-pi.deployment.json` puts GL-H
(GREEN-102..109, Dormont return and crossing GREEN-108) on 192.168.50.2:11405. Verified in-process over loopback TCP
(Pi runtime fresh after both resets; Train 001 passed GREEN-108 with the crossing closed). Needs the physical Pi check
(`Hardware_Verification_Checklist.md` D1-D5).

## WP3-15 (P2) Lone train withheld after 10x running

End of the 1x/10x diagnostic: Train 003 alone on the Red Line, yard return, *A wayside withdrew part of the issued
route; authority is zero until the full grant is safe again.* The test ended there, so it is not known whether it
would have recovered. Investigate with WP3-07.

## WP3-20 (P2) Maintenance closure stops the train with an emergency brake

Iteration 4a: closing GREEN-115 four blocks ahead of Train 001 gave `001 EB at GREEN-110 … AuthorityViolation` at
09:36:38, then the train ran on to the block before the closure and stood. This is the documented Track Controller
design ("authority is never shortened in place": a revocation to zero precedes CTC's shorter request,
`docs/integration/FAILURE_RECOVERY_DEMO.md` §8). The plan says "the train stops short of it with the service brake".
**Narration:** "the wayside withdraws the authority at once, the train makes a safety stop, then gets the shorter
authority up to the closed block." **Fix (medium, Track Controller):** allow shortening a granted authority when the
new end is still beyond the train's braking distance.

## WP3-16..19 (P3)

- **WP3-16** Launcher still opens five separate windows (plan open issue 1).
- **WP3-17** `TrainController` logs the latched-link error on every tick (41 453 lines in iteration 2), which floods
  the event log the audience sees.
- **WP3-18** A retired train stays in the Train Model's roster showing its last speed (Train 003: 7.7 m/s).
- **Live UI (P3):** after Reset System the CTC header showed a stale "The clock did not start the system reset…" line next to "System reset complete." (`Test_Evidence/live_ui/s0-ctc-after-reset.png`). The CTC also starts on the Blue Line.
- **WP3-19** README "Simulation timing" still says the Train Controller and Track Controller keep their own clocks.
  Pre-existing failing tests on this commit (unchanged by this work): TrainControl.Tests 3, TrackController.Tests 8,
  TrackController.Wpf.Tests 1, TrainController.Wpf.Tests 1, Integration.Tests 18 (`Test_Evidence/baseline/`).

## Plan "open system-level issues" re-checked

| Plan item | Status on a0b2b24 |
| --- | --- |
| 1. Launcher as one tabbed window | **Still open** (WP3-16). |
| 2. System reset needs finishing | **Largely done.** Reset System waits for a confirmation from all five modules ("All 5 modules confirmed their reset"), names a module that fails, and after the reset the Pi Track Controller territory and the Pi Train Controller came back clean (dry run R.1-R.7, twice). Reload order verified: deployment/PLC persist, re-queue the schedule, dispatch again. Physical Pi still to check (checklist F). |
| 3. Recovering after a failure | **Defined for single-train failures** (`docs/integration/FAILURE_RECOVERY_DEMO.md`, verified again here: track failures, maintenance, onboard failures with Reset failures). Multi-train recovery is limited by WP3-01; the fallback is Reset System. |
