# WP3 demonstration: failure recovery

How to show, in the production applications, that a temporary failure **interrupts** a dispatched train but
does not **end its journey**. The train stops short of the failure, waits safely, and after the repair it gets
authority again through the normal CTC → Track Controller → Track Model → Train Model → Train Controller path.
It then moves on and completes its original schedule, with no redispatch, no re-plan, no reset and no harness
messages.

The same sequences are automated (real physics, every production module) in
`tests/Integration.Tests/FailureRecoveryIntegrationTests.cs`. Run that class before the presentation:
`dotnet test tests/Integration.Tests --filter FullyQualifiedName~FailureRecoveryIntegrationTests`.

## 1. Setup

| Item | Setting |
| --- | --- |
| Modules | Launcher, then from it **Track Controller**, **CTC Office**, **Track Model**, **Train Model**, **Train Controller** (any order; close every TestUI first, since they host the same pipes). |
| Track Controller | Default deployment: *Course network · 16 waysides* (`course-territories-all-pc.deployment.json`) with the bundled `wayside.plc`. It loads automatically. Leave maintenance mode **off** and resume it so it evaluates automatically. |
| Train Controller | Use **Train 001** (odd-numbered trains are software-controlled; even numbers are the Raspberry Pi trains and hold a fail-safe emergency brake when no Pi is connected). Keep the startup gains (Kp 100 000, Ki 10 000) or use the automated tests' Kp = 20 000, Ki = 0. Mode **Automatic**. |
| Clock | Set the shared clock's start time to **09:00:00** from CTC. Run at **5x** (1x and 10x also work; see §5). |
| Line and route | Green Line from the yard: **GREEN-63 → GREEN-76** (1600 m, no switches, signals or crossings). Glenbury (GREEN-65, CTC `K65`) and Dormont (GREEN-73, `L73`) are intermediate stops; GREEN-76 (`M76`) is the destination. |
| Schedule | Import `docs/integration/failure-recovery-demo-schedule.csv` in CTC's Schedule Builder and queue it: Train 001, GREEN-63 09:00:30, Glenbury 09:01:15 (20 s dwell), Dormont 09:03:50 (20 s dwell), GREEN-76 09:05:00. Automatic Mode dispatches it at 09:00:30. Manual Mode works too: dispatch Train 001 from GREEN-63 to GREEN-76 by hand. |

Before injecting anything, confirm normal operation: the train appears in the Train Model at GREEN-63. CTC shows
*Detected on track* and then the Track Controller's grant. The train stops at Glenbury, departs, and CTC follows it
block by block.

## 2. Track failures ahead of a moving train (broken rail, track circuit, power)

**When:** after the train has **left Glenbury** and CTC shows it in **GREEN-66** (`K66`).
**Where:** Track Model → Green Line → block **GREEN-69** → *Failures*: tick **Broken rail** (or **Track circuit**, or **Power**).
That is at least 200 m ahead, which is enough to stop from line speed.

| Subsystem | Expected while the failure is active |
| --- | --- |
| Track Model | GREEN-69 listed under *Active Failures*; it reports the block **occupied** (the fault is indistinguishable from a train); its speed/authority code is zero. |
| Track Controller | GREEN-69 occupied; no grant covers it. The train's request is first withdrawn to **zero**. This is the designed genuine revocation: authority is never shortened in place. CTC's shorter request (through GREEN-68) is then granted. |
| CTC | GREEN-69 (`L69`) occupied; **the train stays in its own block**: it is never advanced into GREEN-69, and tracking stays *Tracking*. The movement request covers only up to GREEN-68. |
| Train Model / Train Controller | One emergency brake at the moment authority is revoked (authority-violation cause, released automatically once stopped), then the train continues on the shortened authority. It stops **inside GREEN-68**, about 5 m before GREEN-69, and is held with the service brake. Speed 0. |

**Clear it:** untick the failure. No other action.

| Subsystem | Expected after the repair |
| --- | --- |
| Track Model / Track Controller | GREEN-69 clear; a new grant covers GREEN-69 onward. |
| CTC | Status line: *…movement request at block GREEN-68 was extended … the previous grant stays in force…* (or *…route beyond … is safe again…* when the movement itself had been cut short). The request again runs to GREEN-76. |
| Train Controller | Commanded authority rises; service brake released; **power > 0**; no emergency brake. |
| Train Model | Speed rises; the train passes GREEN-69, stops at Dormont, dwells and finishes at GREEN-76 (see §8 on the stop at the destination). CTC phase *Completed*. |

Power failure: also note the *Unknown* signal/heater state on GREEN-69 while it is unpowered. Authority returns only
after power **and** fresh equipment feedback are back.

## 3. Maintenance closure and reopening

**When:** train in GREEN-66, as above. **Where:** CTC → **Maintenance Mode: ON** → select `L69` (GREEN-69) → **Close Block**.

- CTC shows the request, then **Closed** once the Track Controller confirms it. The Track Controller's map shows the closure.
- The train never receives authority into GREEN-69. It stops in GREEN-68 and waits.
- **Reopen Block** on `L69`. When the Track Controller confirms *Open*, CTC extends the request, and the train continues and completes its plan.

## 4. Obstruction present before the movement is planned (the case that used to deadlock)

**Where/when:** before 09:00:30 (before the dispatch), set **Broken rail on GREEN-66** in the Track Model.

- CTC dispatches Train 001 with authority **only to the end of Glenbury (GREEN-65)**. The train runs to Glenbury and stops short of GREEN-66.
- Clear the failure. CTC reassesses the remaining route by itself, with no re-plan. Its log shows *Train 001's route beyond GREEN-65 is safe again: its movement may now continue to GREEN-76*. It then requests the additional authority. The train continues to GREEN-76.

The same works when the obstruction is directly after the yard block (GREEN-64), where the train gets only its start block.

## 5. Other demonstrations

| Demonstration | How | Expected |
| --- | --- | --- |
| Failure under the train | When the whole train is in GREEN-66, set **Track circuit** (or **Broken rail**) on GREEN-66. | Code on the train's block becomes zero: the train stops (one authority emergency brake). CTC keeps it in GREEN-66, never lost or duplicated. Clear it: the train resumes and completes. |
| Delayed past the schedule | Hold the GREEN-69 failure (§2) until after **09:04:10** (Dormont's arrival time has passed), then clear it. | The plan keeps Dormont and GREEN-76 with their **original** times and dwell. The arrival at Dormont is recorded late and the full 20 s dwell still applies. The last leg shows *"…requested arrival at GREEN-76 (09:05:00) has already passed; suggested the maximum permitted speed…"*, which never exceeds the civil limit. The train completes. |
| Two trains | Add a second train in the Schedule Builder: **Train 003**, GREEN-63 09:01:10, Glenbury 09:01:55 (20 s), Dormont 09:04:30. Set a broken rail on GREEN-72 when Train 001 is in GREEN-68. | Train 001 waits in GREEN-71. Train 003 closes up and waits behind it with at least one clear block between them. Clear the rail: Train 001 goes on, and Train 003 receives more authority as each block clears behind it and follows to Dormont. |
| Simulation speed | Repeat §2 at 1x, 5x and 10x. | Same behavior at every speed. |

## 6. Onboard (Train Model) failures need the driver's reset

**When:** train running in GREEN-66. **Where:** Train Model → Murphy panel → Train 001 → **Engine**, **Signal pickup** or **Brake** failure.

| Failure | While active | After clearing it in the Train Model |
| --- | --- | --- |
| Engine | No traction; the Train Controller detects *ENGINE FAILURE* after ~1 s of power without acceleration, cuts power and applies the service brake. | Still latched and stopped. In the Train Controller press **Reset failures** (accepted once stopped): traction resumes. |
| Signal pickup | *Track signal lost*: service brake at once; *SIGNAL PICKUP FAILURE* latches after 0.5 s. | Stays latched until **Reset failures** (accepted once the signal is valid). |
| Brake | Shows only when the service brake is used. Also set a broken rail on GREEN-69 so the train must brake: the controller detects weak deceleration (*BRAKE FAILURE*) and applies the **emergency** brake. | Clear both failures, then **Reset failures** once stopped. |

These resets are intentional safety requirements; nothing releases them automatically. Driver- and
passenger-activated emergency brakes likewise still need the driver's **E-brake reset**.

## 7. Confirming each step

- **Authority restored:** Track Controller movement row for the train's block shows *Approved/Restricted* with a
  nonzero authority that covers the repaired block. The CTC train row shows *authorized by the Track Controller*.
  The Train Controller shows the commanded and remaining authority increasing.
- **Physically resumed:** Train Model speed above 0 and position increasing. The Track Model footprint moves on.
- **Original destination reached:** CTC train row *Completed at GREEN-76*. The dispatch queue has no second entry for Train 001.

## 8. Known limitations

- **Arrival at the final destination (pre-existing, not caused by failures).** When CTC tracks the train's front
  into its destination block it marks the plan *Completed* and cancels the request, including the handoff successor
  the Track Controller has just promoted. The train is still rolling into that block, so it gets zero authority and
  stops there with an authority emergency brake, inside the block. This happens on every arrival, with or without a
  failure. Fixing it means a completed train keeps authority within its last block until it stands, which changes
  CTC's documented "no request after completion" rule; it is left to the CTC owner.
- **Revocation is a zero, not a shortening.** By the Track Controller's design, a failure inside an issued
  authority withdraws it to zero before CTC's shorter request is granted. A moving train therefore makes one
  authority emergency brake when a failure appears ahead of it.
- **Block-entry authority on a standing train.** Authority is measured from the entry of the train's block. A
  train restarting mid-block counts it from where it stands until it enters the next block, which then
  recalibrates it. Keep failures at least one block beyond the train's next block, as in this procedure.
- **Rejected requests are not resent.** A request the Track Controller rejects as invalid (not merely
  withheld) is not resent until the plan changes, so the pipeline is never flooded.
- Failures on a switch's protection zone also arm the existing switch approach locking. Recovery then waits the
  approach-lock time before the switch may move. The demonstration route has no switches.
- A failure injected on an occupied block can be masked: the Track Model reports the block occupied either way.
