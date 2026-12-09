# WP3 presentation runbook (implementation-verified)

Operator procedure for recording the WP3 presentation on the current build (Luke_CTC @ a0b2b24). It follows the
storyline of `docs/integration/WP3_plan.pdf` (one day on the Green Line, Scenarios 0-6) with the **minimum
adjustments** the dry run showed are necessary (see "Changes from the plan" at the end). Every step below was executed
by the automated dry run `Wp3PresentationDryRunTests.ContinuousPresentation_Scenarios0To5_ThenResetAndRunAgain` on the
production modules (the Pi programs simulated over loopback TCP); steps marked **(UI only)** are display checks the
test cannot see and must be confirmed in the rehearsal.

Simulated times below are from the dry run with the clock started at 09:00:00; at 1x they are also real minutes.

## Golden rules for the day

1. **Only Train 001 moves on the Green loop.** Never release a second Green train into GREEN-74..101 while 001 is
   there (two Green trains on the loop can deadlock, Remaining_Issues WP3-01). Train 002 stays parked at Dormont.
2. **Never enter Track Controller maintenance mode while a train is moving** (it emergency-brakes every moving train,
   WP3-06). Load the PLC in Scenario 0; do the manual switch only while Train 001 waits at the closed block.
3. **Demonstrate at 1x.** Use 10x only for (a) the 10x rubric moment in Scenario 1 and (b) the Scenario 2 transit of
   Train 001 to the loop and crossing (it runs at 15 km/h there). 10x near line speed causes authority emergency brakes
   (WP3-07).
4. **Second manual dispatch = Train 003 on the Red Line.** Change the Train ID from the offered 002 to **003**.
5. If anything gets stuck (two trains *Withheld*, a lamp that will not reset): **CTC → Reset System**, then follow
   "Fast re-start after a reset" at the end and continue from the current scenario.

## Before the presentation (not recorded)

| # | Window → control | Values / action | Expected |
| --- | --- | --- | --- |
| P1 | Laptop / Pi | Complete `Hardware_Verification_Checklist.md` sections A-C (build, network, services). `ping 192.168.50.2` | Replies |
| P2 | Windows Explorer | Copy `Documentation\WP3_Presentation_Readiness\Demo_Assets` somewhere short, e.g. `C:\WP3\` | Files ready |
| P3 | (no action) | The Launcher starts the Train Controller without its Test UI, so Test Mode stays **off** | Checked in P4 |
| P4 | Launcher | **Launch All Modules** | Five module windows open (no Test UI); Train Controller Main UI badge "INPUT: TRAIN MODEL"; Launcher shows CTC, Train Model, Track Model receiving the clock |
| P5 | Track Controller → **Controller setup** | Layout selector **Saved setup file…** → `C:\WP3\wp3-green-pi.deployment.json` → **Load layout** | Status "… loaded"; *Wayside territories*: 16; **GL-H · Dormont return & crossing** shows **Pi 192.168.50.2 : 11405**, connected |
| P6 | Arrange windows | Agreed fixed layout (the Launcher is not tabbed) | Everything readable on the projector |

## Scenario 0 - The system comes up (~3 min, 1x) — rubric 1.2, 9.0, 9.1, 6.7, 6.6 (+ 1.0/1.1 framing)

| # | Window → control | Exact values | Expected visible result | Rubric | If it does not happen | Then |
| --- | --- | --- | --- | --- | --- | --- |
| 0.1 | Slide | System diagram, owners | - | 1.0, 1.1 | - | Switch to the windows |
| 0.2 | Each module window | Show the five UIs briefly (Launcher started them) | CTC, Track Controller, Track Model, Train Model, Train Controller all open on Windows | 9.0, 9.1 | Launch the missing module from the Launcher | |
| 0.3 | Track Controller → **Maintenance mode** ON → *Controller setup* → select **GL-F · Mt Lebanon junctions** → **Advanced → Replace selected PLC…** | `C:\WP3\wp3-wayside.plc` | Status "PLC sent to GL-F…"; PLC status "Program loaded" | 6.7 | Check the file path; the file must start with `plc boolean_v1` | **View PLC source**: scroll a few lines: only `and / or / not`, `true / false` Boolean assignments (6.6). **Maintenance mode OFF** |
| 0.4 | CTC header | Time box `09:00:00` → **Set Time** | CTC clock 09:00:00 (paused) | - | Type hh:mm:ss | |
| 0.5 | CTC header | **Reset System** → **OK** | Status "System reset … complete"; Launcher lists all five modules confirmed; clock 09:00:00, paused, 1x; CTC blocks Unknown then Clear within ~2 s | (plan "clean start") | A module named as failed: make sure it runs, press Reset System again | |
| 0.6 | CTC header | **Run** (speed **1x**) | CTC clock advances 1 s per second next to a real clock; Train Controller *Simulation time* advances once trains run | 1.2 | Clock not connected: the Launcher must be running | Transition line |

Dry run: S0.1-S0.8, S2.1, S2.1b PASS (Reset System: "All 5 modules confirmed their reset"; measured 1.00 s per s).

## Scenario 1 - Morning service (~6-7 min) — rubric 2.0, 2.1, 6.0, 2.5, 6.3, 6.4, 3.4, 2.3, 2.2, 2.6, 2.8, 1.3, 1.4

| # | Window → control | Exact values | Expected visible result | Rubric | If it does not happen | Then |
| --- | --- | --- | --- | --- | --- | --- |
| 1.1 | CTC → *Current Line* **Green**; *Dispatch Mode* **Manual** → **Manual Dispatch** tab | Train ID **001** (offered), Starting Block **GREEN-63** (yard), Destination **GREEN-73 — Dormont**, Requested Arrival = clock + 4 min (e.g. `09:04:30`) | Route Preview: GREEN-63 → GREEN-73, 1300 m (4 265 ft), suggested speed ≈ 5 m/s (11 mph), validity OK | 2.0 | "Start block not available": wait until GREEN-63 shows Clear | **Dispatch Train** |
| 1.2 | CTC → **Dispatched Trains** | Train 001 row | Release "Awaiting placement" → "Detected on track"; Suggested Speed ≈ 11 mph, Suggested Authority ≈ 4 265 ft | 2.1 | Stays Awaiting placement > 10 s: Track Model running? | |
| 1.3 | Track Controller → Line **Green**, Territory **GL-D · Yard to Dormont** → **Movement permissions** | Row for Train 001 | Same request: suggested mph/ft; **Authorized** mph ≤ suggested and ≤ the block limit; authorized limit ≤ suggested authority | 2.1, 6.0 | Status Withheld with a reason: read it out (it is the safety logic) | |
| 1.4 | Track Model (block list) → **GREEN-64**; Track Controller **Territory map**; CTC map | ~25 s after the dispatch | GREEN-64 occupied in all three windows (one block, three UIs); CTC *Current Block* follows GREEN-63 → 64 → 65 | 2.5, 3.4, 6.3, 6.4 | - | |
| 1.5 | CTC → *Current Line* **Red** → **Manual Dispatch** | Train ID: change **002 → 003**; Starting Block **RED-9**; Destination **RED-6**; Requested Arrival = clock + 2 min | Train 003 dispatched to a specific block, detected on the Red Line | 2.3 | Never accept 002 here (it is a Pi train; the schedule would then get 004) | *Current Line* back to **Green** |
| 1.6 | CTC → *Dispatch Mode* **Automatic** → **Schedule Builder** | *Current Line* Green → **Upload Schedule** → `C:\WP3\wp3-green-schedule.csv` → review → **Queue Schedule** | Status "Queued 1 train(s) … Train 002: GREEN-63 → … → GREEN-73"; **Dispatch Queue**: Train 002, 09:06:00 | 2.2, 2.6 | The column became 004: an ID was taken by mistake; Reset System and redo Scenario 1 | |
| 1.7 | CTC right panel → **Line Summary — Green Line** | (after the first simulated minute) | *Throughput (tickets/hour)* > 0 and = sum of the station rows; Track Model *Tickets/hr* shows the same per station. Throughput = tickets sold at the line's stations in the preceding simulated hour | 2.8 | 0 after a minute: the clock is paused | |
| 1.8 | CTC → **Pause** | Wait 5 s | CTC clock stops; Train Model speeds/positions frozen; Train Controller *Simulation time* frozen | 1.3 | - | **Run** |
| 1.9 | CTC → **10x** | ~10 s | CTC clock runs 10 s per second; trains keep running | 1.4 | - | **1x** (before Train 001 reaches Dormont) |
| 1.10 | Train Model → *Running Trains* **001**; Track Model station **Dormont (GREEN-73)** | 001 arrives ≈ 09:04:20 | Train 001 stops at Dormont; **right** doors open, left closed; CTC phase Arrived/Dwelling (45 s) | (2.0, 4.9) | - | **Train Model presenter: Alighting `0` → Exchange Passengers** during the 45 s dwell → "001: N boarded / 0 alighted"; Track Model Dormont *Boarding* N, *Waiting* 0 (3.3, 5.2 — the automatic exchange does not fire, WP3-03) |
| 1.11 | CTC → Dispatched Trains | ≈ 09:05:10 | Train 001 status *Returning to Yard* (destination GREEN-57 (yard, auto)) and departs | - | - | |
| 1.12 | CTC → Dispatch Queue / Dispatched Trains; Train Controller → *Selected train* **TRAIN-002** | 09:06:00 | Train 002 dispatched by itself; Train Controller badge **HW**, Status *Pi link Active*; it stops at Glenbury (20 s) and **parks at Dormont** (7200 s dwell) | 2.6, (4.10) | PI LINK red: link down → see 5.9 recovery; Train 002 must not be left in fail-safe on the line | Transition line |

Dry run: S1.1a-S1.12, S1.9, S1.10, S3.5, S5.8a PASS (iterations 3-4).

## Scenario 2 - Wayside safety (~7 min) — rubric 6.6, 6.1, 3.8, 6.2, 6.5, 6.9, 2.4, 2.7, 6.8

| # | Window → control | Exact values | Expected visible result | Rubric | If it does not happen | Then |
| --- | --- | --- | --- | --- | --- | --- |
| 2.1 | Track Controller → **Controller setup → View PLC source** | GL-F | The program loaded in Scenario 0; Boolean variables only | 6.6 (6.7 shown in 0.3) | - | |
| 2.2 | CTC → **10x** (transit) | Train 001 runs the yard return at 15 km/h | Narrate the safety architecture (vital PLC + independent checks, authority only on confirmed Track Model feedback, authority validity window, GL-H on the Pi) while it travels | 6.9 | - | |
| 2.3 | Track Model blocks **GREEN-85**, **GREEN-77**; CTC map | When Train 001 is near **GREEN-87** (≈ 09:18) | The PLC sets GREEN-85 **and** GREEN-77 (and GREEN-28) **Reverse** for the return; Track Model *Switch direction* Reverse; CTC shows Reverse | 6.1, 3.8 | Not moving: check no other Green train is on GREEN-74..100 (rule 1) | Keep 10x |
| 2.4 | Track Model **GREEN-108**; Track Controller *Wayside equipment* (Line Green, Territory **GL-H**) | From ≈ 09:18 | Crossing **Closed** (lights/gates) and signal **Green** as soon as the route through it is granted (km before the train, WP3-09); Train Controller signal head shows the aspect | 6.2, 3.8, 6.5 | - | When Train 001 reaches **GREEN-104** (≈ 09:34) → **1x** |
| 2.5 | Same | Train 001 passes GREEN-108 (≈ 09:36) | Gates down when it arrives, **Open** again after it has passed | 6.5 | - | |
| 2.6 | CTC → **Maintenance Mode ON** → select a block **4 blocks ahead** of Train 001, not a station or switch (dry run: 001 in GREEN-111 → **GREEN-115**) → **Close Block** | | CTC: Closed once the Track Controller confirms; Track Controller map: maintenance; Train 001 stops **short** of it with the service brake (authority ends before it) | 2.4 | - | Keep it closed. **Wait until Train 001 stands** (Train Model speed 0) in the block before the closure before step 2.8 — entering Track Controller maintenance mode while it still rolls gave it an authority emergency brake (iteration 4a) |
| 2.7 | CTC → *Current Line* **Red** → select **RED-52** → **Close Block** → **Toggle Switch** | | Track Model RED-52 *Switch direction* **Reverse**; CTC shows Reverse (sent through the Track Controller). (Every Green switch is reserved by Train 001's route now, WP3-11) | 2.7 | - | |
| 2.8 | Track Controller → **Maintenance mode** ON (all trains are standing now) → *Manual equipment controls*: Block **RED-52**, action **Switch normal** → **Send manual command** → **Maintenance mode** OFF | | Track Model and CTC: RED-52 **Normal** | 6.8 | Refused: maintenance mode must be ON | CTC: **Reopen Block** RED-52; *Current Line* **Green** |
| 2.9 | CTC → select the closed Green block → **Reopen Block** → **Maintenance Mode OFF** | | Confirmed Open; Train 001 gets authority again and continues | 2.4 | - | Transition line |

Dry run: S2.2, S2.2b, S2.3, S2.4, S2.4b, S2.6, S2.6b, S2.7, S2.8, S2.8c, S2.9 PASS (iterations 3-4).

## Scenario 3 - The track and its environment (~6 min, **1x**) — rubric 3.0, 3.1, 3.5, 5.3, 3.2, 3.3, 3.6, 3.7, 3.9

| # | Window → control | Exact values | Expected visible result | Rubric | If it does not happen | Then |
| --- | --- | --- | --- | --- | --- | --- |
| 3.1 | Track Model | Show the loaded course (or **Restore course lines**) and pick the Green Line | Green Line layout | 3.0 | - | |
| 3.2 | Track Model → block **GREEN-108**, then **GREEN-104** (block before Dormont: beacon) | | *Block Information*: length 100 m, grade, elevation 0.5 m, speed limit 28 km/h, crossing, heater, beacon. Direction of travel is **not displayed** (WP3-13): say "Forward, one-way" | 3.1 | - | |
| 3.3 | Track Model → block under Train 001 (Train column) → Train Information; Train Model → 001 → *Track Model Interface* | | Same commanded speed and authority in both (track circuit sent / received) | 3.5, 5.3 | - | |
| 3.4 | Track Model → *Stations* | e.g. Dormont, Glenbury | *Tickets/hr* and *Waiting* per station | 3.2 | - | |
| 3.5 | Track Model → station **Dormont** | | *Boarding* N / *Disembarking* 0 from Train 001's stop in Scenario 1 (and the Train Model's 001 shows N passengers) | 3.3 | Values reset? Repeat the exchange at the next stop (5.8) | |
| 3.6 | PowerShell in `C:\WP3` | `powershell -ExecutionPolicy Bypass -File .\Send-TrackModelTemperature.ps1 -Fahrenheit 20` | Every Green block shows 20 °F and **Track heater On** | 3.6, 3.7 | "Track Model is not running": start it | `… -Fahrenheit 68` → heaters Off |
| 3.7 | Track Model → block **GREEN-40** (no train is near) → *Failures*: **Broken rail** | | *Active Failures* lists GREEN-40; Track Controller and CTC show it occupied/unsafe; no authority is granted into it | 3.9 | - | Untick → clear everywhere |
| 3.8 | Same block | **Track circuit**, then **Power** (one at a time) | Same; power failure also shows Unknown signal/heater | 3.9 | - | Untick each; transition line |

Dry run: S3.2-S3.7 (all three failures and clears) PASS.

## Scenario 4 - Inside the train (~6 min, **1x**, Train 001) — rubric 5.0-5.95

| # | Window → control | Exact values | Expected visible result | Rubric | If it does not happen | Then |
| --- | --- | --- | --- | --- | --- | --- |
| 4.1 | Train Model → 001 → *Telemetry Summary* | While 001 accelerates | Power command, actual speed. **Force and acceleration are not displayed** (WP3-04): compute F = P / v out loud from the two shown values; a = (F − resistance)/m | 5.0 | - | |
| 4.2 | Train Model → *Train Configuration Specs* | | Length, height, empty/total weight, max speed/power/accel/decel, capacity **/ crew**; width not shown (2.65 m, datasheet) | 5.1, 5.2 | - | |
| 4.3 | Train Model → *Onboard* | | N passengers after Dormont | 5.2 | - | |
| 4.4 | Train Model → *Train Controller Interface* rows | | Commanded speed and authority (5.3), **Beacon Information** "Station: …" when it passes the block before a station (5.7), cabin temperature (5.4), lights (5.5), doors (5.6) | 5.3, 5.4, 5.5, 5.6, 5.7 | No beacon yet: wait for the next station block | |
| 4.5 | Train Model → **ACTIVATE PASSENGER EMERGENCY BRAKE REQUEST** | While moving | Emergency brake, train stops | 5.8 | - | Train Controller → **E-brake reset** once stopped → train moves again |
| 4.6 | Train Controller → 001 | While braking for a speed change | Service brake lamp; Train Model *Service brake* Applied | 5.9 | - | |
| 4.7 | Train Model → **ENGINE FAIL** | Right after 4.5 while it accelerates | Train Controller **ENGINE** lamp within ~1 s; power cut, service brake, stops | 5.95 | - | **ENGINE FAIL** again (fixed) → Train Controller **RESET FAILURES** (once stopped) → resumes |
| 4.8 | Train Model → **SIGNAL FAIL** | Moving | **SIGNAL PICKUP** lamp; service-brake stop | 5.95 | - | Untoggle → **RESET FAILURES** → resumes |
| 4.9 | Train Model → **BRAKE FAIL**; Train Controller → **Service brake** ON | Moving | **BRAKE** lamp (weak deceleration) → emergency brake | 5.95 | - | Untoggle, Service brake OFF → **RESET FAILURES** (and **E-brake reset** if latched) → resumes |

Dry run: S4.1, S4.2, S4.5, S4.8, S4.8b, S4.10-engine/-signal/-brake and their resets PASS (each failure stayed latched until Reset failures).

## Scenario 5 - In the cab (~7 min, **1x**) — rubric 4.0-4.10

| # | Window → control | Exact values | Expected visible result | Rubric | If it does not happen | Then |
| --- | --- | --- | --- | --- | --- | --- |
| 5.1 | Train Controller → TRAIN-001, *CONTROL MODE* **Automatic** | | Setpoint = commanded speed, "limited by …" shown; actual speed settles | 4.0 | - | |
| 5.2 | Same → distance bar | | Commanded speed and **remaining authority** counting down, recalibrated at each block | 4.6 | - | |
| 5.3 | *Engineer* Kp/Ki → **Apply** | Kp `50000`, Ki `5000` | Accepted; response changes | 4.4 | - | Restore `100000` / `10000` → **Apply** |
| 5.4 | *CONTROL MODE* **Manual** → *REQUESTED SPEED* | `6.7` mph → **Set**; then `60` mph → **Set** | Setpoint 6.7 mph; the 60 mph request is capped at the commanded speed | 4.5 | - | **Clear** |
| 5.5 | **Service brake** ON/OFF; **EMERGENCY BRAKE** | | Brake lamps; emergency stop | 4.3, 4.2 | - | **E-brake reset** once stopped |
| 5.6 | *CABIN TEMPERATURE* | `64` °F | Train Model cabin temperature moves toward 64 °F | 4.1 | - | |
| 5.7 | **Exterior lights**; **Left doors** while moving | | Lights follow; doors stay closed while moving (door interlock) | 4.7, 4.8 | - | *CONTROL MODE* **Automatic** |
| 5.8 | CTC → **Dispatched Trains** → Train 001 → its stop → *Destination* = next station ≥ 600 m ahead (dry run: **GREEN-132 Inglewood**, left side) → *Arrival* = clock + 4 min → *Dwell* `20` → **Apply Changes** | | Train Controller: beacon → "Next station: Inglewood. Doors will open on the left." → station braking → stops at the platform → **left** doors open → 20 s dwell → departs (returns to the yard) | 4.9, 4.8, 5.7 | No station ahead within reach: pick the next one on 001's route | Train Model presenter may press Exchange Passengers with Alighting `5` (disembarking) |
| 5.9 | Train Controller → **TRAIN-002** (parked at Dormont, HW) | Explain: two implementations (software and Pi) checked by `SoftwareHardwareEquivalenceTests`; fail-safe on invalid input; latched emergency brake; no departure without authority. **Unplug the Pi Ethernet cable** | Within ~0.2 s: **PI LINK** lamp red, fail-safe (power 0, **emergency brake**) on Train 002; **Train 001 keeps running** | 4.10 | Cable re-plug unreliable on the dock: use `sudo systemctl stop train-controller` instead (same effect) | **Plug in** (or `systemctl start`), wait ~5 s → **RESET FAILURES** on TRAIN-002 → fail-safe clears, PI LINK green |
| 5.10 | (optional) | Do **not** release Train 002 onto the loop (rule 1) | - | - | - | Transition line |

Dry run: S5.1-S5.8b, S5.9a, S5.9, S5.9b, S5.9c PASS (fail-safe 7-114 ms after the simulated Pi stopped; Train 001 unaffected).

## Scenario 6 - Closing (~5 min, slides) — rubric 8.1, 9.2, 9.4, 10.0-10.3

Team items, not verifiable by software tests: cost analysis (9.4), estimated vs actual hours (10.0), bug counts
from GitHub (10.1), lessons (10.2, 10.3), advertisements (9.2), class observations (8.1). Finish with **Reset System**
if questions need a fresh run.

## Recovery procedures

| Situation | What you see | Recovery |
| --- | --- | --- |
| Track failure demonstrated | Block occupied/unsafe | Untick the failure in the Track Model; nothing else. A train waiting before it resumes by itself |
| Maintenance closure | Train waiting before the block | CTC **Reopen Block** (Maintenance Mode ON) |
| Onboard failure (engine, signal, brake) | Lamp latched, train stopped | Fix it in the Train Model (toggle off), then Train Controller **RESET FAILURES** once stopped (+ **E-brake reset** if the emergency brake is latched) |
| Passenger / driver emergency brake | Emergency brake latched | Train Controller **E-brake reset** once stopped |
| Pi link lost (Train 002) | PI LINK red, fail-safe | Restore the link (cable or `systemctl start train-controller`), wait ~5 s, **RESET FAILURES** |
| Unexpected lamp (spurious latch at 10x, WP3-02) | ENGINE or PI LINK lamp with no failure injected | Back to 1x; once stopped **RESET FAILURES** |
| Train left in fail-safe after Track Controller maintenance mode | Emergency brake, authority 0 | Leave maintenance mode; trains resume (the authority emergency brake releases once stopped) |
| Two Green trains *Withheld 0 m* ("Conflicting active movement requests…" / "A wayside withdrew part of the issued route…") | Nothing moves | **Reset System** (WP3-01), then the fast re-start below |
| A module window closed or crashed | Launcher shows it Stopped | Launch it again from the Launcher, then **Reset System** |

**Fast re-start after a reset** (verified twice in the dry run, R.1-R.7): Reset System clears trains, queue, schedule,
closures, failures, heaters, ticket sales and returns the clock to 09:00:00 paused 1x; the Track Controller deployment,
its PLC assignment and the Train Controller gains are kept. Then: **Run** → *Dispatch Mode* Manual → Train 001 to
GREEN-73 → *Automatic* → Upload + Queue `wp3-green-schedule.csv` (Train 002 at 09:06). Use 10x to get back to the
scenario you were in.

## Changes from the plan (smallest adjustments, rubric coverage unchanged)

| Plan | Runbook | Why |
| --- | --- | --- |
| Scenario 2 step 1 loads the PLC | PLC loaded in Scenario 0 (0.3) and only shown in Scenario 2 | PLC load needs Track Controller maintenance mode, which emergency-brakes every moving train (WP3-06) |
| Train 001 to "a station", then followed through switches and a crossing | Train 001 to **Dormont GREEN-73**; its automatic yard return provides the switches (85/77/28 Reverse) and crossing GREEN-108 | No other destination gives a stop early in Scenario 1 **and** the loop later |
| Second manual train to "a block" on Green | **Train 003 on the Red Line, RED-9 → RED-6** | Keeps the Green loop for Train 001 alone (WP3-01) |
| Scheduled Train 002 runs | Train 002 stops at Glenbury and **parks at Dormont (7200 s dwell)**; the Pi demonstration happens with it standing | Two Green trains on the loop deadlock (WP3-01) |
| CTC/Track Controller manual switch on Green | **RED-52** (Red Line, block in maintenance) | Every Green switch is reserved by Train 001's route during Scenario 2 (WP3-11) |
| 10x "to save time" anywhere | 10x only in 1.9 and the Scenario 2 transit | WP3-02 / WP3-07 |
| Boarding shown in Scenario 3 | Exchange done at Dormont in Scenario 1 (button), numbers shown again in Scenario 3; optional disembarking at the 5.8 stop | Train 001's only early stop is Dormont; automatic exchange does not fire (WP3-03) |
| Station stop in Scenario 5 "after the beacon" | Dispatcher gives Train 001 a new destination (next station) | A yard-returning train passes every station |
| Temperature from the Track Model UI | `Send-TrackModelTemperature.ps1` | No temperature control in the Track Model window (WP3-05) |
