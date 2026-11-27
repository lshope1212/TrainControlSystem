# Recommended updates to Section 7.1 (CTC Office) of the system Test Plan

**Document reviewed:** *Software Test Plan, Train Control System*, Rev. 0.3, 13 Nov 2026 (`Test Plan Train Control System.docx`)
**Evidence used:** the CTC unit and integration runs of 15 Nov 2026 on commit `935f623` (see `CTC_Test_Summary.md`)
**The original document has not been modified.** These are suggestions for the next revision (Rev. 0.4).

## Summary

| Question | Answer |
|---|---|
| CTC scenarios with **no** matching automated test | **None.** Every item CTC-01 to CTC-15 has passing automated tests. |
| Expected outcomes only **partly** verified | **CTC-02** (maintenance-closed start block). CTC-09's unit-level gaps are closed by integration tests that passed (item 3). |
| Earlier *Pass* statuses that **cannot be reproduced** now | **None of CTC-01 to CTC-15:** all 460 CTC unit results passed again on 15 Nov 2026. However, 11 of the 64 CTC-related **integration** results fail on the same code, reproducibly. That affects the Section 7.6 interaction items **INT-01** (CourseNetworkDataTests), **INT-04 / INT-05** (LiveMovementIntegrationTests), **INT-08 / INT-10 / INT-15** (AuthorityContinuityIntegrationTests) and **INT-19** (SignalledRouteIntegrationTests). They are marked Pass in Rev. 0.3, but that cannot be reproduced on commit `935f623`. See item 11. |
| Scenarios that need **manual** verification | **CTC-15.** Its procedure says "Open the CTC window, territory map and CTC Test UI", but the automated tests are non-visual. No manual UI check was recorded. |
| Wording that does not match the implementation | CTC-07 (CSV is keyed by block, not station; errors do not always name a row). CTC-11 (the tests use `BlockStatusMessage` with `ReportedAtUtc`, not `BlockStatusBatchMessage`). Test-class lists in CTC-01, CTC-06 and CTC-10. |

## Item-by-item suggestions

### 1. CTC-01 — Dispatch a train
- **Issue:** the procedure says *Green*. The tests that assert `AwaitingPlacement`, "one message" and "resent with the same request ID" use the Blue fixture. Green-yard dispatch (GREEN-63) is checked in `CtcGreenLineRoutingTests` and `CtcYardEntryStartTests`.
- **Suggestion:** change the inputs to "Schedule Train 001 from a yard entry (Blue A1 in the unit tests; Green GREEN-63 in the routing tests)". Add `CtcGreenLineRoutingTests` to the class list. Status can stay **Pass**.

### 2. CTC-02 — Reject an invalid dispatch
- **Issue:** the inputs list a start block that is "occupied, unknown or **closed**". `Dispatch_UnsafeStartBlock_KeepsTrainQueuedWithoutSending` runs only Occupied and Unknown. No test dispatches from a maintenance-closed start block. The failure text mentions "closed for maintenance", and `IsUnsafe_ClosedOrPendingMaintenance_IsUnsafe` shows closed blocks are unsafe, but the dispatch refusal itself is not asserted for that case.
- **Suggestion (choose one):**
  a. Set the status to **Partial** until a test is added. One extra case is enough: a test that sets the start block's `ConfirmedMaintenanceState = Closed` and asserts the train stays queued with nothing sent. Or
  b. Reword the expected outcome so it is clear that "closed" is covered through the shared unsafe-block rule, and keep **Pass**.
- Also add `CtcScheduleTests` and `CtcYardEntryStartTests` to the class list. They contain the unknown-block and wrong-line rejections.

### 3. CTC-09 — Close and reopen a block
- **Issue:** the unit tests (`CtcCloseBlockTests`, `CtcReopenBlockTests`) use the Blue fixture only. They cannot show that "closure of an occupied block stays pending", because that is the Track Controller's decision. Those parts are covered only by the integration tests `ThreeLineIntegrationTests.Maintenance_CloseAndReopenOnEachLine_IsAcknowledgedAndConfirmed_WithoutCrossTalk` and `ThreeLineIntegrationTests.Maintenance_OnOccupiedBlocks_StaysPendingUntilClear`.
- **Suggestion:** add those two integration tests to the CTC-09 class list. Both **passed** on 15 Nov 2026, as did `LiveBlockStatusIntegrationTests.MaintenanceClose_IsAcknowledgedAndConfirmedByTheRealTrackController`. With them cited, CTC-09 is fully supported and stays **Pass**.

### 4. CTC-06 — Schedules and dwell time
- **Issue:** `ScheduleBuilderStartBlockTests` is listed, but it checks start-block (yard-entry) selection, not dwell.
- **Suggestion:** move it to CTC-01 or CTC-15. Status stays **Pass**, based on `CtcDwellTimeTests` and `CtcScheduleTests`.

### 5. CTC-07 — Import a schedule from CSV
- **Issue:** the expected outcome says "each bad file is rejected naming the row" and the inputs mention "unknown stations". In the code:
  - the CSV is keyed by **block** (Line, Section, Block Number, Train N), not by station;
  - errors name the **block** ("Block Z999 does not exist on Blue Line.", "Block B10 appears more than once."). Only the column-count error gives a row number ("Row 2 has 4 column(s), but the header has 5.");
  - a bad time is accepted by the importer and rejected when the schedule is **converted/queued** ("invalid departure time '12:8' at its starting block A1").
- **Suggestion:** reword the expected outcome to: "Valid file produces the expected schedule. Each malformed file is rejected with a message that names the offending block, column or row. A bad time is rejected when the schedule is converted." Change "unknown stations" to "unknown blocks". Status stays **Pass**.

### 6. CTC-10 — Acknowledgements
- **Issue:** only `CtcRequestAcknowledgementTests` is listed, and it covers maintenance and switch acknowledgements. The *movement* half ("a rejected request … is not renewed", "acceptance and authorization are separate") is in `CtcMovementRequestTests`.
- **Suggestion:** add `CtcMovementRequestTests` to the class list.

### 7. CTC-11 — Block status freshness
- **Issue:** the inputs say "BlockStatusBatchMessage". The unit tests apply individual `BlockStatusMessage`s with `ReportedAtUtc` and advance a `ManualClock` past the 3 s limit (`CTCService.BlockStatusStaleAfter`). No CTC test names `BlockStatusBatchMessage`.
- **Suggestion:** change the inputs to "Live block status (`BlockStatusMessage` with `ReportedAtUtc`) stops for more than 3 s; an older report arrives late." Or cite `LiveBlockStatusIntegrationTests.DisconnectedTrackController_MakesCtcStatusStale` for the batched path.

### 8. CTC-15 — Dispatcher UI
- **Issue:** the procedure says to open the windows, but every listed test is non-visual: XAML markup checks, view models, the layout engine, and the map control measured off-screen. That is consistent with Section 3 (styling is out of scope). However, the item reads as if someone opened the UI, and no manual check was recorded.
- **Suggestion:** either (a) change the inputs to "Automated, non-visual checks of the CTC window markup, view models, territory map control and layout engine", or (b) do and record a short manual check: launch CTC.Wpf and CTC.TestUI.Wpf, confirm all three lines appear on the territory map, and save a screenshot. If (b), give the manual check its own Tester and Date.

### 9. Suggested new item CTC-16 — Throughput from ticket sales
- Section 2 lists "throughput from ticket sales" as a CTC feature, but no 7.1 item covers it. `CtcStationTicketSalesTests` (5) and `MainWindowViewModelTicketSalesTests` (1) already test it, and both passed on 15 Nov 2026.
- **Suggested row:** *Inputs:* station ticket-sales snapshots for each line, including an invalid snapshot and an unknown station. *Expected:* per-station and line totals update for the right line and replace stale values; invalid snapshots are rejected without changing state; unknown stations are ignored; the dispatcher breakdown follows the selected line. *(CtcStationTicketSalesTests, MainWindowViewModelTicketSalesTests)*

### 10. Status / Tester / Date columns
- Every row now shows **Pass / Luke / 11/13/26**. For Rev. 0.4, consider:
  - **Date:** 11/15/26 for the CTC rerun recorded here (or keep 11/13/26 and add a change-history line for the 15 Nov rerun);
  - **Tester:** state that the runs are automated, e.g. "Luke (automated, dotnet test)". The CTC results here come from an automated `dotnet test` session run with an AI coding assistant (Claude Code) in Luke's workspace, not from hands-on testing;
  - **Status:** CTC-02 → *Partial* unless item 2(a) is done. CTC-09 → *Pass*, with the integration tests cited (item 3). CTC-15 → keep *Pass* only for the automated checks (item 8).
- The Change History line for Rev. 0.3 says "all test items run and passed on November 13, 2026". That is true for the CTC unit tests. It is **not** reproducible for the integration items listed in item 11, on the same commit (`935f623`, dated 12 Nov 2026). Rev. 0.4 should record the 15 Nov rerun and its failures.

### 11. Integration items in Section 7.6 that currently fail (for the team, not only CTC)

The CTC-related integration run on 15 Nov 2026 gave **53 / 64 passed, 11 failed**. The rerun showed the failures are **not** flaky. Following Section 4 of the plan ("a failed test is recorded with Status = Fail and a GitHub issue number"), suggested actions:

| System-plan item | Failing tests | Cause | Suggested owner / action |
|---|---|---|---|
| INT-08, INT-10, INT-15 | 6 × `AuthorityContinuityIntegrationTests` | **Confirmed by experiment:** commit `5b1400a` added a signal to **Blue block 3** (`course-lines.json`, `blue-line-track-map.json`). The tests assume blocks 1–4 have no signal. All 6 pass when that one flag is reverted in a scratch copy. | Track Model / Track Controller owners and the test author: decide whether block 3's signal is correct per the course workbook. Then either revert the data or update the tests' routes and assumptions. Set Status = Fail with an issue until then. |
| INT-04 / INT-05 | `LiveMovementIntegrationTests.RouteWithoutSignals_…` | Same Blue block 3 signal (confirmed the same way) | Same as above |
| INT-01 | 2 × `CourseNetworkDataTests` | Track Model course data no longer matches the independent CTC and Track Controller fixtures (signal flags, e.g. RED-11) | Track Model owner: reconcile the data with the fixtures |
| INT-19 | `SignalledRouteIntegrationTests.AfterTheGrant_BrokenRailBeyondSignal6_…` | The Track Controller commands signal 6 Yellow instead of Red after a broken rail | Track Controller owner. Possibly related to `63230d2` ("Report track faults through occupied track circuits"); not verified. |
| INT-10 / INT-15 | `AuthorityContinuityIntegrationTests.FaultAheadDuringPreparation_…` | Not root-caused. With the block 3 signal reverted it still times out at "CTC follows the train" after a broken rail is reported in block 3. `63230d2` now reports faults as occupancy, which may interact with CTC's occupancy-based tracking. | **CTC owner (Luke)** together with the Track Model owner: investigate before marking CTC-12 / INT-10 as fully verified end to end |

Not all of Section 7.6 was run here: only the integration classes that exercise CTC (filter in `Test Results/Integration/filter.txt`).
