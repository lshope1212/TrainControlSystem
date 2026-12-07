# WP3 demonstration: ticket sales and line throughput

How to show, in the production applications, that **line throughput (tickets/hour) is the sum of the tickets sold
at each of the line's physical stations during the preceding simulation hour**. The Track Model generates the
sales, sends a complete station snapshot per line to CTC, and CTC adds the stations up. Red and Green are
independent.

The same behaviour is automated in:

- `tests/TrainControl.Tests/TrackModel/SimulatedTicketSalesTests.cs` (generation, rolling hour, clock handling)
- `tests/TrainControl.Tests/CTC/CtcThroughputTests.cs` (CTC aggregation, ordering, reset)
- `tests/CTC.Wpf.Tests/MainWindowViewModelTicketSalesTests.cs` (Line Summary bindings)
- `tests/Integration.Tests/SimulatedTicketSalesIntegrationTests.cs` (real pipes, including the Launcher's clock and Reset System)

Run before the presentation:
`dotnet test tests/Integration.Tests --filter FullyQualifiedName~SimulatedTicketSalesIntegrationTests`.

## 1. Setup

| Item | Setting |
| --- | --- |
| Modules | **Launcher** first (it hosts the shared clock), then **Track Controller**, **Track Model**, **CTC Office**, **Train Model**, **Train Controller**. Close every TestUI (they host the same pipes). Reset System needs all five modules running. |
| Where to look in CTC | Right-hand panel → **Line Summary — <line>**: *Throughput (tickets/hour)*, the per-station *Tickets/hour* table and the *Line total (tickets/hour)* row. Hover the throughput for its tooltip. The **line selector** in the top bar picks the line. |
| Where to look in the Track Model | Pick the line → *Stations* grid → **Tickets/hr** column (the station's rolling-hour sales; every platform block of one station shows the same value). |
| Defaults | Every physical station sells **0-3 tickets per simulated minute** (random, independent per station). Window: the preceding **60 simulated minutes**. Set in `TrackModel.Core/Services/TicketSalesOptions.cs`. |

## Scenario A: basic throughput

1. Start the system as above. The clock starts **paused** at 12:00:00.
2. In CTC select **Red Line**, then **Green Line**: *Throughput (tickets/hour)* is **0** and every station is listed with **0**.
3. Press **Run** (1x).
4. Let several simulated minutes pass.
5. Each minute some stations go up by 1-3; stations that drew 0 stay unchanged. The Track Model's *Tickets/hr* column shows the same numbers.
6. For the selected line, add up the *Tickets/hour* column: it equals *Throughput* and the *Line total* row. Switch lines: the other line has its own values, which also kept updating while it was not selected.

Expected after *n* simulated minutes: each station shows at most 3n tickets/hour; Green's throughput never includes a Red station.

## Scenario B: simulation acceleration

1. Press **10** (10x).
2. Values now change about every 6 real seconds: one batch per **simulated** minute, not per real minute.
3. Compare with 1x: ten times as many real seconds per batch. Generation follows the clock in the CTC header, not the wall clock.
4. Leave it running for **more than one simulated hour** (about 6 real minutes at 10x).
5. After the first simulated hour the totals stop growing and level off around 1.5 x 60 = 90 tickets/hour per station on average. Each minute the oldest minute's sales expire while a new minute's are added, so a station's value can go **down** as well as up.

## Scenario C: pause and resume

1. Press **Pause**.
2. Write down the Red and Green throughput values and a few station values.
3. Wait 30 s or more: **nothing changes** (no new sales and no expiry while paused).
4. Press **Run**.
5. Values change again from the next simulated minute on. There is no burst for the paused period, and sales that were inside the window when you paused expire exactly one simulated hour after they were made.

Also: **Set Time** to a later time (e.g. 17:00) while running. Nothing jumps: a deliberate clock change is not passenger activity, so no sales are generated for the skipped hours and nothing expires early.

## Scenario D: simultaneous train operation

1. Dispatch trains on **both lines** (e.g. Manual Mode: Train **001** on Green from GREEN-63 to Glenbury, Train **003** on Red from the Red yard to Shadyside; use odd IDs, since even trains are the Raspberry Pi trains).
2. While they run, throughput keeps updating every simulated minute on both lines. Ticket sales do not depend on where trains are, and boarding or alighting at a stop does not change a station's ticket count.
3. Let the trains finish their service and return to the yard. CTC moves them to the retired list.
4. Retiring a train does not change any station's sales or either line's throughput; they continue to accumulate and expire as before.

## Scenario E: system reset

1. Let the throughput become nonzero (Scenario A or B).
2. Press **Reset System** in CTC and confirm. Wait for *System reset … complete* (the Launcher shows each module confirming).
3. Every station and both lines show **0**. The Track Model's *Tickets/hr* column is 0 too. The clock is back at its start time, paused, 1x.
4. Press **Run**.
5. Sales start again from zero with the first simulated minute of the new run. Nothing from before the reset comes back, even though the Track Model's old snapshots may still have been in flight when CTC reset.

## What is automated vs. manual

| Check | Automated | Manual (this procedure) |
| --- | --- | --- |
| Generation per physical station, range, multi-block stations, no trains | unit | A |
| Repeated/skipped/accelerated clock states, pause, midnight, Set Time | unit + integration (pipes, Launcher clock at 10x) | B, C |
| Rolling-hour boundary and expiry | unit | B |
| Complete snapshots over the real pipes, zero stations, duplicates, stale and lost snapshots, CTC restart | integration | A |
| CTC sum, line independence, replacement, unknown/duplicate/negative stations, conflicting totals | unit | A |
| Line Summary bindings, line switching, overview, reset | view-model unit | A, E |
| Reset System clears and the old run cannot repopulate | unit + integration (Launcher clock, CTC + Track Model) | E |
| Train retirement leaves sales untouched | unit (CTC + Track Model on the real course layout) | D |
| Look and feel of the CTC panel, real-time pacing at 1x/10x with every module | none | A-E |
