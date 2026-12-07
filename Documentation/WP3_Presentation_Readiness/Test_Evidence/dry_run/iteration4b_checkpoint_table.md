| Step | Rubric | Result | Sim time | Took | Check |
| --- | --- | --- | --- | --- | --- |
| S0.1 | 9.0 | PASS | 12:00:00 | 0.0 s | All five module components run and the Track Controller loaded the WP3 deployment (16 waysides, GL-H on the Pi) |
| S0.2 | 1.2 | PASS | 12:00:00 | 0.0 s | Clock starts paused at 12:00:00, CTC receives it |
| S0.3 | 1.2 | PASS | 09:00:00 | 0.1 s | CTC Set Time 09:00:00 moves the clock and makes it the start time |
| S0.4 | - | PASS | 09:00:00 | 0.0 s | Reset System completes with all five modules confirming (stage Completed: All 5 modules confirmed their reset.) |
| S0.5 | 6.3 | PASS | 09:00:00 | 0.3 s | After the reset CTC has fresh Green feedback again (GREEN-63 clear) |
| S0.6 | 6.9 | PASS | 09:00:00 | 0.0 s | The Pi territory GL-H (crossing GREEN-108) reports fresh feedback over TCP |
| S2.1 | 6.7/6.6 | PASS | 09:00:00 | 0.0 s | The demo PLC file (Boolean only) loads into GL-F (switches 77/85) in maintenance mode, before any train runs |
| S2.1b | 6.7 | PASS | 09:00:00 | 0.1 s | Track Controller leaves maintenance mode; GL-F evaluates the new PLC |
| S0.7 | 1.2 | PASS | 09:00:04 | 0.0 s | Run at 1x advances at wall-clock speed (measured 1.00 simulated s per wall s) |
| S0.8 | 1.2 | PASS | 09:00:04 | 0.0 s | CTC and the Train Model follow the shared clock |
| S1.1a | 2.0 | PASS | 09:00:05 | 0.0 s | Manual Dispatch offers Train 001 first (offered 001) |
| S1.1 | 2.0 | PASS | 09:00:05 | 0.7 s | Train 001 dispatched with destination station and arrival time; detected on track |
| S1.2 | 2.1/6.0 | PASS | 09:00:06 | 0.6 s | CTC's suggested speed is within the civil limits and its authority within the route; the Track Controller holds the same request and grants no more |
| S1.3 | 2.5/3.4/6.3/6.4 | PASS | 09:00:31 | 25.3 s | GREEN-64 turns occupied in the Track Model, the Track Controller and CTC (one block, three UIs) |
| S1.3b | 2.5 | PASS | 09:00:51 | 19.9 s | CTC tracks Train 001 into GREEN-65 (block-by-block tracking from occupancy) |
| S1.4a | 2.3 | PASS | 09:00:51 | 0.0 s | Manual Dispatch offers 002 by default for the second train: the operator must pick 003 |
| S1.4 | 2.3 | PASS | 09:00:52 | 0.6 s | Train 003 dispatched to a specific block (RED-6) and detected |
| S1.5 | 2.2/2.6 | PASS | 09:00:52 | 0.0 s | Automatic mode + schedule file: Train 002 queued at 09:06:00 from GREEN-63 |
| S1.6 | 2.8/3.2 | PASS | 09:01:00 | 7.8 s | Throughput: Green tickets/hour > 0, equals the sum of its stations, and the Track Model's station counts match CTC |
| S1.7 | 1.3 | PASS | 09:01:00 | 0.0 s | Pause: clock, CTC time, Train Model positions and the Train Controller's time all stop |
| S1.7b | 1.3 | PASS | 09:01:00 | 0.1 s | Run resumes: time and the trains move again |
| S1.8 | 1.4 | PASS | 09:01:41 | 0.0 s | 10x advances ten times faster (measured 10.0 simulated s per wall s) |
| S1.8b | 1.4 | PASS | 09:03:39 | 0.0 s | Back to 1x |
| S1.11 | 2.0/4.9 | PASS | 09:04:24 | 45.5 s | Train 001 stops at Dormont (GREEN-73), CTC shows it arrived/dwelling |
| S5.8a | 4.9/4.8/5.6 | PASS | 09:04:24 | 0.1 s | At Dormont the right-side (platform) doors open and the left stay closed |
| S3.5 | 3.3/5.2 | PASS | 09:04:39 | 0.1 s | Passengers board at Dormont (automatic or the Train Model's exchange button) and the Track Model shows the boarding count |
| S1.12 | - | PASS | 09:05:10 | 30.9 s | After its final dwell Train 001 returns to the yard automatically (purpose ReturnToYard) and moves |
| S1.9 | 2.6/4.10 | PASS | 09:06:06 | 5.6 s | Train 002 is dispatched automatically by the schedule (09:06:00) and detected on track |
| S1.10 | 4.10 | PASS | 09:06:08 | 0.2 s | Train 002 is a Hardware train driven by the Pi controller program over TCP (link active, not fail-safe, power commanded) |
| S2.2 | 6.1/3.8 | PASS | 09:18:10 | 72.2 s | PLC moves switch GREEN-85 to Reverse for Train 001's return through the loop; Track Model and CTC show Reverse |
| S2.2b | 6.1/3.8 | PASS | 09:18:10 | 0.0 s | PLC moves switch GREEN-77 to Reverse for Train 001's return toward GREEN-101 |
| S2.4 | 6.5 | PASS | 09:36:11 | 108.1 s | Crossing GREEN-108 (Pi territory) is closed (lights/gates down) when Train 001 reaches it |
| S2.4b | 6.5 | PASS | 09:37:11 | 6.0 s | Crossing GREEN-108 reopens after Train 001 has passed |
| S2.3 | 6.2/3.8 | PASS | 09:37:11 | 0.0 s | Signal at GREEN-108 changes aspect around Train 001's passage (Track Model reports it; the Train Controller's traffic light shows aspects) |
| S2.6 | 2.4 | PASS | 09:37:15 | 0.3 s | CTC closes GREEN-115: the Track Controller confirms Closed and CTC shows it |
| S2.6b | 2.4/6.9 | PASS | 09:39:41 | 14.6 s | Train 001 stops in the block before GREEN-115 (stands for 2 s) and never enters it |
| S2.7 | 2.7 | PASS | 09:40:16 | 0.0 s | CTC sets switch RED-52 (block in maintenance) Reverse through the Track Controller; the Track Model throws it and CTC receives the report |
| S2.8 | 6.8 | PASS | 09:40:20 | 0.3 s | Manual switch RED-52 Reverse -> Normal from the Track Controller UI in maintenance mode; the Track Model throws it and CTC shows it |
| S2.8c | - | PASS | 09:40:23 | 0.0 s | With every train standing, the Track Controller maintenance window emergency-brakes no train |
| S2.9 | 2.4 | PASS | 09:40:27 | 0.2 s | Reopen GREEN-115: confirmed Open in CTC and Train 001 continues past it |
| S3.2 | 3.1 | PASS | 09:40:27 | 0.0 s | Track Model block data: length, grade, elevation, speed limit, direction, crossing, heater (GREEN-108) |
| S3.3 | 3.5/5.3 | PASS | 09:40:28 | 1.0 s | Track circuit: the speed and authority on Train 001's head block in the Track Model are what the Train Model received |
| S3.4 | 3.2 | PASS | 09:40:28 | 0.0 s | Stations have ticket sales and waiting passengers in the Track Model |
| S3.6 | 3.6/3.7 | PASS | 09:40:30 | 0.0 s | 20 °F on the Green Line (Send-TrackModelTemperature.ps1 message): every heated Green block's heater turns on |
| S3.6b | 3.7 | PASS | 09:40:32 | 0.0 s | Back to 68 °F: heaters turn off |
| S3.7-BrokenRail | 3.9 | PASS | 09:40:33 | 0.5 s | broken rail on GREEN-40 (no train): Track Model lists it, the Track Controller and CTC show it occupied/unsafe |
| S3.7-BrokenRail-auth | 3.9 | PASS | 09:40:33 | 0.0 s | No authority reaches into GREEN-40 while it has a broken rail |
| S3.7-BrokenRail-clear | 3.9 | PASS | 09:40:33 | 0.4 s | broken rail cleared: GREEN-40 clear again in the Track Model, the Track Controller and CTC |
| S3.7-TrackCircuit | 3.9 | PASS | 09:40:34 | 0.6 s | track circuit failure on GREEN-40 (no train): Track Model lists it, the Track Controller and CTC show it occupied/unsafe |
| S3.7-TrackCircuit-auth | 3.9 | PASS | 09:40:34 | 0.0 s | No authority reaches into GREEN-40 while it has a track circuit failure |
| S3.7-TrackCircuit-clear | 3.9 | PASS | 09:40:34 | 0.4 s | track circuit failure cleared: GREEN-40 clear again in the Track Model, the Track Controller and CTC |
| S3.7-Power | 3.9 | PASS | 09:40:35 | 0.5 s | power failure on GREEN-40 (no train): Track Model lists it, the Track Controller and CTC show it occupied/unsafe |
| S3.7-Power-auth | 3.9 | PASS | 09:40:35 | 0.0 s | No authority reaches into GREEN-40 while it has a power failure |
| S3.7-Power-clear | 3.9 | PASS | 09:40:35 | 0.5 s | power failure cleared: GREEN-40 clear again in the Track Model, the Track Controller and CTC |
| S4.1 | 5.0 | PASS | 09:40:35 | 0.0 s | Train 001 under power: P > 0, v > 0 and acceleration reported by the Train Model |
| S4.2 | 5.1/5.2 | PASS | 09:40:35 | 0.0 s | Train Model shows length, height, mass, crew and passenger count for Train 001 |
| S4.5 | 5.7 | PASS | 09:40:35 | 0.0 s | Beacon information received by Train 001 (station name and platform side) |
| S4.8 | 5.8 | PASS | 09:40:35 | 0.1 s | Passenger emergency brake: Train 001 stops with the emergency brake |
| S4.8b | 5.8/4.2 | PASS | 09:40:38 | 1.2 s | Driver's E-brake reset releases it once stopped and Train 001 moves again |
| S4.10-engine | 5.95 | PASS | 09:40:40 | 1.7 s | engine failure: the Train Controller detects it (failure lamp) and stops Train 001 |
| S4.10-engine-reset | 5.95 | PASS | 09:40:44 | 0.7 s | engine failure fixed in the Train Model (still latched before the reset: True), Reset failures: Train 001 resumes |
| S4.10-signal | 5.95 | PASS | 09:40:46 | 0.5 s | signal pickup failure: the Train Controller detects it (failure lamp) and stops Train 001 |
| S4.10-signal-reset | 5.95 | PASS | 09:40:49 | 0.7 s | signal pickup failure fixed in the Train Model (still latched before the reset: True), Reset failures: Train 001 resumes |
| S4.10-brake | 5.95 | PASS | 09:40:51 | 1.2 s | brake failure: the Train Controller detects it (failure lamp) and stops Train 001 |
| S4.10-brake-reset | 5.95 | PASS | 09:40:54 | 0.7 s | brake failure fixed in the Train Model (still latched before the reset: True), Reset failures: Train 001 resumes |
| S5.1 | 4.0/4.6 | PASS | 09:40:55 | 0.0 s | Automatic: setpoint follows the commanded speed; remaining authority > 0 and shown |
| S5.3 | 4.4 | PASS | 09:40:55 | 0.0 s | Engineer sets Kp/Ki and they apply |
| S5.3b | 4.4 | PASS | 09:40:55 | 0.0 s | Gains restored to 100 000 / 10 000 |
| S5.4 | 4.5 | PASS | 09:40:55 | 0.1 s | Manual: driver requests 3 m/s (6.7 mph); setpoint 3 m/s |
| S5.4b | 4.5 | PASS | 09:40:55 | 0.0 s | Manual: an excessive request is capped at the commanded speed (safety limit enforced) |
| S5.5 | 4.3 | PASS | 09:40:55 | 0.1 s | Driver service brake applied |
| S5.5b | 4.2 | PASS | 09:40:56 | 0.1 s | Driver emergency brake applied |
| S5.5c | 4.2 | PASS | 09:40:57 | 1.2 s | E-brake reset once stopped; back in Automatic Train 001 moves again |
| S5.7 | 4.8 | PASS | 09:40:59 | 0.0 s | Door interlock: a door request while moving keeps the doors closed |
| S5.6 | 4.1/5.4 | PASS | 09:41:03 | 3.8 s | Cabin setpoint 64.4 °F reaches the Train Model and the cabin temperature moves toward it |
| S5.7b | 4.7/5.5 | PASS | 09:41:03 | 0.0 s | Exterior lights toggle reaches the Train Model |
| S5.8 | 4.9/5.7 | PASS | 09:42:53 | 109.6 s | Approaching GREEN-132: beacon received and station announced |
| S5.8b | 4.9/4.8 | PASS | 09:45:34 | 161.7 s | Train 001 stops at GREEN-132 with the platform-side doors open, dwells and departs |
| S5.9a | 4.10 | PASS | 09:45:34 | 0.0 s | Train 002 waits at Dormont under the Pi controller (link active, not fail-safe) |
| S5.9 | 4.10 | PASS | 09:45:36 | 0.2 s | Pi link lost: Train 002 fails safe (emergency brake, power 0) within the timeout |
| S5.9b | 4.10 | PASS | 09:45:39 | 0.0 s | Train 001 keeps running normally during Train 002's link loss (no new emergency brake) |
| S5.9c | 4.10 | PASS | 09:45:43 | 0.0 s | Pi back (still latched before Reset failures: True) + Reset failures: Train 002 leaves fail-safe under the Pi |
| S5.9d | 4.10 | PASS | 09:45:46 | 2.8 s | Train 002 departs Dormont under the Pi controller after its dwell is shortened |
| S5.10 | 6.9 | PASS | 09:45:46 | 0.0 s | GL-H (Pi runtime) still reports fresh feedback at the end of the presentation |
| R.1 | - | PASS | 09:00:00 | 0.0 s | Reset System completes after the full run with failures, a closure and two trains on the line (Completed: All 5 modules confirmed their reset.) |
| R.2 | - | PASS | 09:00:00 | 0.0 s | No train remains in CTC, the Track Model or the Train Model; queue and schedule empty; the clock is back at 09:00:00, paused, 1x |
| R.3 | - | PASS | 09:00:00 | 0.0 s | Track failures, closures and heaters are cleared by Reset System (failures left: 0, closed: 0, heaters on: 0) |
| R.3b | - | PASS | 09:00:00 | 0.0 s | CTC shows GREEN-140 open again after the reset (maintenance cleared) |
| R.4 | - | PASS | 09:00:00 | 0.0 s | Train Controller failure latches are clean after Reset System |
| R.5 | - | PASS | 09:00:00 | 0.0 s | After the reset the Green feedback is fresh again |
| R.6 | - | PASS | 09:00:49 | 5.0 s | Second run: Train 001 dispatched again with the same ID and reaches GREEN-65 |
| R.7 | - | PASS | 09:06:03 | 31.4 s | Second run: the schedule reloads and Train 002 is dispatched again by the Pi controller |
