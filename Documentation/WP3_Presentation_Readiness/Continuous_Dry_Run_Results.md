# Continuous dry run results (Scenario 0 → 5, one running system)

Test: `tests/Integration.Tests/Wp3PresentationDryRunTests.cs` →
`ContinuousPresentation_Scenarios0To5_ThenResetAndRunAgain`. One system for the whole run, no reset between scenarios;
then Reset System with failures still active and a second run. All production modules over isolated pipes, the
Launcher's clock host, the Track Controller with the WP3 deployment (GL-H in the Pi runtime over TCP) and the Pi
Train Controller program over TCP for Train 002 (**simulated Pi**). Every presentation step is a checkpoint; a
background observer samples every module every 100 ms (positions, speeds, authority, brakes, doors, beacons,
announcements, switches, crossings, signals, CTC phase/requests and the Track Controller's movement status/reason)
and flags safety violations (a train entering a closed or failed block, a train above every occupied block's limit).

State tracked through the run (per the task): simulation time, train IDs/locations/destinations, movement plans,
schedule, occupancies, suggested and granted authority, speeds, switches, signals, closures, failures, passengers,
tickets/throughput, Pi link state — see the `STATE` lines in the logs.

## Iterations

| # | Storyline | Result | Duration | Log |
| --- | --- | --- | --- | --- |
| 1 | Plan as written: 001 → Dormont; 003 → GREEN-70 on Green; 002 scheduled 20 s dwells | **Stuck from Scenario 2**: 001 at GREEN-99/100 and 003 in GREEN-76 withheld forever (WP3-01); throughput 0 (harness did not enable simulated ticket sales — fixed; production does); spurious Pi latch on Train 002 (WP3-02). Timed out in Scenario 4 (40 min) | 40 min | `dry_run/iteration1_original_storyline.log` |
| 2 | 003 on the Red Line; 002 dwells 900 s at Dormont | Scenarios 0-3 pass. When 002's dwell ended (09:25:30) its yard return conflicted with 001 in the loop → both withheld (WP3-01). PLC load in maintenance mode emergency-braked all moving trains (WP3-06). Spurious Pi latch again. Reset System recovered everything (R.1-R.7 pass) | 26 min | `dry_run/iteration2_adjusted_storyline_900s_dwell.log` |
| 3 | 002 dwells 3600 s; switch demos on RED-52; observer fixes | Scenarios 0-5.9a pass (incl. crossing GREEN-108, all failures, station stop at Inglewood). Then a **spurious engine-failure latch** on 001 at 10x (GREEN-7) and 002's overlapping request → both withheld (WP3-01/02). Reset + second run pass | 14 min | `dry_run/iteration3_runbook_storyline.log` |
| 4a | **Runbook storyline**: PLC in Scenario 0; 10x only for the Scenario 2 transit; Scenarios 3-5 at 1x; Pi loss with 002 standing | **All checkpoints pass except S2.8c** (the test entered Track Controller maintenance mode while 001 was still rolling toward the closure → one authority emergency brake; runbook now says wait until it stands). **No safety violation.** Reset + second run pass | 12 min | `dry_run/iteration4a_final_runbook.log` |
| 4b | Same as 4a with the stricter "stands before the closure" check | **PASSED — all 92 checkpoints**, no safety violation, no emergency brake in the Track Controller maintenance window, Pi fail-safe 222 ms after the stop, Reset + second run pass. Overlapped the end of 4a and the 2-minute live UI check | 12 min 28 s | `dry_run/iteration4b_final_runbook.log`, `dry_run/iteration4b_checkpoint_table.md`, `trx/dryrun4b.trx` |

Iterations 1-3 ran partly in parallel with other test processes (baseline suite, diagnostics); iteration 4a ran
alongside one loop test. The spontaneous Pi latch (WP3-02) appeared only in the loaded iterations 1 and 2.

## Iteration 4a timeline (simulated time; the runbook's reference)

| Sim time | Clock | Event | Checkpoints |
| --- | --- | --- | --- |
| 12:00:00 | paused | Modules up, WP3 deployment (16 waysides, GL-H Pi) | S0.1, S0.2 |
| 09:00:00 | paused | Set Time 09:00:00; Reset System (all 5 confirmed); GL-H fresh; PLC loaded into GL-F in maintenance mode ("Program loaded. Automatic evaluation active.") | S0.3-S0.6, S2.1, S2.1b |
| 09:00:05 | 1x | Run; 1.00 s/s; Manual Dispatch 001 GREEN-63 → GREEN-73 arriving 09:04:05; suggested/authorized 5.00 m/s, 1300 m | S0.7-S1.2 |
| 09:00:31 | 1x | GREEN-64 occupied in Track Model, Track Controller, CTC | S1.3 |
| 09:00:51 | 1x | 001 in GREEN-65; Manual Dispatch offers 002 → 003 chosen: RED-9 → RED-6 | S1.3b, S1.4a, S1.4 |
| 09:00:52 | 1x | Automatic; schedule loaded and queued (002 at 09:06:00) | S1.5 |
| 09:01:00 | 1x | Throughput Green > 0 = station sum = Track Model; Red > 0 | S1.6 |
| 09:01:00 | paused → 1x | Pause: everything frozen for 3 s; Run | S1.7, S1.7b |
| 09:01:40 | 10x | 10.0 s/s | S1.8 |
| 09:03:38 | 1x | 001 at GREEN-71: back to 1x | S1.8b |
| 09:04:24 | 1x | 001 stopped at Dormont, right doors open; automatic exchange did not fire in 15 s; Exchange Passengers: 24 boarded; Track Model Boarding 24 | S1.11, S5.8a, S3.5 |
| 09:05:10 | 1x→10x | 001 returns to the yard automatically (15 km/h) | S1.12 |
| 09:06:05 | 10x | 002 dispatched by the schedule; Hardware, Pi link Active, Pi output not fail-safe | S1.9, S1.10 |
| 09:18:10 | 10x | 001 at GREEN-87: GREEN-85, -77, -28 set Reverse by the PLC; crossing GREEN-108 closes, signal Red → Green | S2.2, S2.2b |
| 09:35:37 | 10x | 001 reaches GREEN-108 with the crossing closed; 09:36:36 crossing open after it passed | S2.4, S2.4b, S2.3 |
| 09:36:40 | 10x | GREEN-115 closed (CTC → Track Controller confirmed) | S2.6 |
| 09:37:16 | 10x | RED-52 Reverse from CTC (block closed); GREEN-13 command had no effect (reserved) | S2.7 |
| 09:37:17 | 10x | Track Controller maintenance mode while 001 was still rolling → authority emergency brake (S2.8c FAIL); RED-52 Normal from the Track Controller | S2.8 |
| 09:39:08 | 10x | GREEN-115 reopened; 001 continued | S2.9 |
| 09:39:08-09:39:15 | 1x | Track properties, track circuit, tickets/waiting, 20 °F heaters on, 68 °F off; broken rail / track circuit / power on GREEN-40, each cleared | S3.2-S3.7 |
| 09:39:15-09:39:34 | 1x | Power/speed/acceleration, specs, beacon, passenger EB + reset, engine / signal pickup / brake failures each detected, latched, Reset failures, resumed | S4.1-S4.10 |
| 09:39:35-09:39:43 | 1x | Automatic, Kp/Ki change/restore, manual speed 3 m/s and cap, service/emergency brake + reset, door interlock, cabin setpoint, lights | S5.1-S5.7b |
| 09:39:43-09:44:08 | 1x | 001 re-planned to Inglewood (GREEN-132): announcement, station braking, stop, left doors, 20 s dwell, departure | S5.8, S5.8b |
| 09:44:09 | 1x | Pi stopped: 002 fail-safe in 214 ms (EB, power 0); 001 no new EB; Pi restarted; latched until Reset failures; cleared | S5.9a-S5.9c |
| 09:44:20 | 1x | 002's dwell shortened → departs under the Pi (001 got an authority EB at GREEN-133 at that moment — overlap, WP3-01) | S5.9d |
| reset | - | Broken rail on a free block, engine failure on 001, GREEN-140 closed, 20 °F; Reset System: all 5 confirmed | R.1 |
| 09:00:00 | paused 1x | No trains anywhere; queue/schedule empty; failures, closures, heaters, ticket sales cleared; switches Normal; Train Controller latches clean; Track Controller not in maintenance; mode Automatic | R.2-R.4 |
| 09:00:51 | 10x | Second run: 001 dispatched again (same ID) and reaches GREEN-65; schedule reloaded; 002 dispatched again under the Pi | R.5-R.7 |

## Emergency brakes observed in iteration 4a (Train 001 / 002)

| Where / when | Cause | Explanation | Presentation impact |
| --- | --- | --- | --- |
| GREEN-87 09:18:05, GREEN-99 09:21:45 (10x) | AuthorityViolation | Segment hand-over at the loop (new request replaces the old) at 10x (WP3-07) | Brief stop during the Scenario 2 transit; resumes |
| GREEN-110 09:36:38 (10x) | AuthorityViolation | Closing GREEN-115 ahead: the Track Controller revokes the issued authority to zero before granting the shorter one (documented limitation "revocation is a zero, not a shortening") | The closure stop is an **emergency** stop, not a service-brake stop as the plan says. Narrate it |
| GREEN-111/112 09:37 (10x) | AuthorityViolation | Track Controller maintenance mode entered while 001 still rolled (WP3-06) | Avoided by the runbook (wait until it stands) |
| GREEN-115 09:39:15-36 (1x) | Passenger, BrakeFailure, Driver | Deliberate Scenario 4/5 demonstrations | Expected |
| GREEN-115/116 09:39:43-59 (1x) | AuthorityViolation | Right after the emergency-brake reset in Scenario 5; most likely the documented limitation that a train restarting mid-block re-measures authority from the block entry (not confirmed) | Short stop; resumes |
| GREEN-73 09:44:09 (002) | HardwareCommunication (fail-safe) | Deliberate Pi stop | Expected |
| GREEN-133 09:44:20 | AuthorityViolation | 002 released onto the same route (overlap, WP3-01) | Do not release 002 (runbook rule 1) |

## Transitions between scenarios

| Transition | State handed over | Verified |
| --- | --- | --- |
| 0 → 1 | Clock 09:00 running 1x, PLC loaded, no trains | ✅ |
| 1 → 2 | 001 on its yard return (15 km/h) heading for the loop; 002 parked at Dormont; 003 retiring on Red | ✅ |
| 2 → 3 | 001 past the crossing and the closure, running toward GREEN-120+; GREEN-40 free for failures | ✅ |
| 3 → 4 | 001 running at 1x with 24 passengers | ✅ |
| 4 → 5 | 001 running after every failure reset | ✅ |
| 5 → 6 | 001 continues to the yard; 002 parked (not released) | ✅ (release causes WP3-01 risk) |

## Reset sequences (task section 11)

| Sequence | Result |
| --- | --- |
| **Normal reset**: start → dispatch → run → Reset System → reload → dispatch again | ✅ Iterations 2, 3, 4a: Reset System completes, every module clean, same train IDs dispatched again, schedule reloads (R.1-R.7) |
| **Failure reset**: start → dispatch → inject failures → Reset System → reload → dispatch | ✅ Track failure, onboard engine failure, maintenance closure and 20 °F active at the reset: all cleared (Track Model failures 0, closed 0, heaters 0; CTC GREEN-140 Open; Train Controller failures None) |
| **Deadlock recovery**: two trains withheld forever → Reset System | ✅ Iteration 2 (and 3): Reset System completed with both trains stuck and everything ran again |
| **Repeated presentation**: complete scenarios → Reset System → again | ✅ for Scenario 0-1 of the second run (R.5-R.7); a complete second Scenario 0-5 pass was not automated |

What persists across Reset System (observed): the clock's start time (09:00:00), the Track Controller deployment and
its PLC assignment, the Train Controller gains, the Track Model layout. Cleared: trains in every module, dispatch
queue, schedule and template, movement requests and reservations, maintenance closures, track failures, block
temperatures (back to the layout's), switch positions (Normal), ticket sales/throughput, clock time (start, paused,
1x), Train Controller runtime and failure latches, the Pi Train Controller train states, the Track Controller
maintenance mode. Operating mode returns to Automatic.

## Nondeterministic / intermittent behaviour seen

| Behaviour | Seen in | Notes |
| --- | --- | --- |
| Spontaneous Pi link latch for Train 002 (200 ms request timeout after a PC-side stall) | it. 1, 2 (machine loaded) | Not in it. 3, 4a. WP3-02 |
| Spurious engine-failure latch after authority emergency brakes at 10x | it. 3 | WP3-02 |
| Deadlock timing (same direction passes, opposite direction / overlap deadlocks) | it. 1, 2, 3, loop test | WP3-01 |
| Authority emergency brakes at 10x near line speed | all; diagnostic 0 at 1x vs 10 at 10x | WP3-07 |
| Crossing GREEN-108 Closed/Open toggling at start-up and during maintenance | it. 2, 3 | WP3-09 |
| Live UI: stale "The clock did not start the system reset…" shown next to "System reset complete." in the CTC header | live run | P3; the reset did complete (Launcher confirms) |
