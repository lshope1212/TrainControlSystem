# CTC Office — Lab #10 Test Summary

| | |
|---|---|
| **Module** | CTC Office (`CTC.Core`, `CTC.Wpf`, `CTC.TestUI.Wpf`) |
| **Module owner** | Luke Shope |
| **System test plan** | *Software Test Plan, Train Control System*, Rev. 0.3, 13 Nov 2026, Section 7.1 (CTC-01 to CTC-15) |
| **Execution date** | 15 Nov 2026, 21:47–21:48 EST (unit tests); integration run started 21:48 EST |
| **Repository / branch** | TrainControlSystem, branch `Luke_CTC` |
| **Commit tested** | `935f6239041b1eb2fc36228e4ba9ec34fd59983b` (*Merge pull request #40: bounded simulated ticket sales*). No source or test changes. The only working-tree differences are a modified task note (`claude_setup_prompt.txt`, not code) and this new submission folder. |
| **Overall result (unit)** | **CTC Core 412 / 412 passed · CTC WPF 48 / 48 passed · 0 failed · 0 skipped** |

---

## 1. Purpose

These tests show that the CTC Office does what Section 7.1 of the system Test Plan says it must do:

- dispatch trains from the yard,
- plan routes on the Blue, Red and Green lines,
- calculate suggested speed and authority,
- build and import schedules,
- request switch positions and block closures,
- track trains from anonymous block occupancy,
- treat stale track data as unsafe,
- follow the shared simulation clock,
- show all of this correctly to the dispatcher.

The system-wide Test Plan covers QA planning for the whole team. This package gives the CTC-specific evidence: the test code, the real results, and how each result maps to CTC-01 to CTC-15.

## 2. Quality assurance approach

- **Automated, repeatable unit tests.** Every CTC behaviour in Section 7.1 has MSTest tests that run in about a second, with no hardware, other modules or named pipes needed.
- **Isolation by test doubles.** `FakeMessageSender` records every outgoing message (and can simulate a send failure). `ManualClock` controls wall-clock time. So each test can assert exactly what CTC sent, and when.
- **Real data and the real wire format.** Several tests load the production Track Model course layout (`CourseTrackLayout`, 15 + 76 + 150 blocks). The shared-clock tests serialize every `SystemTimeMessage` through the production `MessageSerializer`.
- **Safety-first assertions.** Many tests check *restrictive* outcomes, matching the system plan's pass/fail rule that a permissive output is never allowed when a restrictive one is expected. Examples: unknown or stale occupancy is unsafe, authority stops before an obstruction, a rejected request is never shown as authorized, and a request is not the same as a confirmed state.
- **Presentation tests separated from logic.** `CTC.Wpf.Tests` checks the view models, the territory map layout engine and the Test UI sample layout without pixel comparison, as Section 3 of the plan allows ("visual styling is not tested").
- **Integration tests** (in `tests/Integration.Tests`) run the production CTC against the production Track Controller and Track Model over real named pipes. They are reported separately (Section 8), because they depend on other teammates' modules.
- **Pass/fail rule used here** (from Section 4 of the system plan): an item passes only when every listed test method reports *Passed*. Skipped or inconclusive counts as not run.

## 3. Test environment

| Item | Value |
|---|---|
| OS | Windows 11 Home 10.0.26200 (x64) |
| .NET SDK | 10.0.401 |
| Runtimes | Microsoft.NETCore.App 10.0.12, Microsoft.WindowsDesktop.App 10.0.12 |
| Test framework | MSTest 4.0.2 (metapackage), VSTest runner via `dotnet test` |
| Target frameworks | `net10.0` (TrainControl.Tests), `net10.0-windows` + WPF (CTC.Wpf.Tests) |
| Build | Debug, `dotnet build TrainControlSystem.sln` — 0 warnings, 0 errors |
| Parallelism | TrainControl.Tests: method-level parallel (20 workers). CTC.Wpf.Tests: `[assembly: DoNotParallelize]` |

## 4. Test projects and files

| Project | Location | CTC test classes | Methods | Results* |
|---|---|---:|---:|---:|
| CTC Core | `tests/TrainControl.Tests/CTC/` | 24 (+ helpers `BlueLine.cs`, `FakeMessageSender.cs`, `ManualClock.cs`) | 376 | 412 |
| CTC WPF | `tests/CTC.Wpf.Tests/` | 7 | 44 | 48 |
| Supporting | `tests/TrainControl.Tests/Common/TrainIdConventionTests.cs` (cited by CTC-02) | 1 | 12 | 43 |

\* MSTest reports each `[DataRow]` of a data-driven method as its own result, so there are more results than methods.

Copies of every file are in `Unit Tests/`. The originals are unchanged.

## 5. Testing procedure

1. Check out `Luke_CTC` at commit `935f623` and confirm the working tree is clean.
2. Build: `dotnet build TrainControlSystem.sln -c Debug`.
3. Run CTC Core:
   `dotnet test tests/TrainControl.Tests/TrainControl.Tests.csproj --no-build --filter "FullyQualifiedName~TrainControl.Tests.CTC." --logger "trx;LogFileName=CTC_Core_Results.trx" --logger "console;verbosity=normal"`
4. Run CTC WPF:
   `dotnet test tests/CTC.Wpf.Tests/CTC.Wpf.Tests.csproj --no-build --logger "trx;LogFileName=CTC_WPF_Results.trx" --logger "console;verbosity=normal"`
5. Run the supporting train-ID convention tests (filter `TrainControl.Tests.Common.TrainIdConventionTests`).
6. Run the CTC-related integration classes (see Section 8).
7. Turn each TRX file into a readable summary (`Test Results/*/..._Summary.md`), then map the results to CTC-01 to CTC-15 by reading each test's assertions.

## 6. Overall execution results

| Run | Started (EST) | Discovered | Executed | Passed | Failed | Skipped | Duration† | Outcome |
|---|---|---:|---:|---:|---:|---:|---|---|
| CTC Core | 2026-11-15 21:47:47 | 412 | 412 | 412 | 0 | 0 | 1.29 s (2.8 s wall) | **Passed** |
| CTC WPF | 2026-11-15 21:47:57 | 48 | 48 | 48 | 0 | 0 | 1.57 s (2.9 s wall) | **Passed** |
| Supporting (TrainIdConventionTests) | 2026-11-15 21:47:59 | 43 | 43 | 43 | 0 | 0 | 0.81 s (2.1 s wall) | **Passed** |
| CTC-related integration (reported separately, §8) | 2026-11-15 21:48:13 | 64 | 64 | 53 | 11 | 0 | 13.8 min | **Failed** (11 failures reproduce; causes in §8) |
| Rerun of the 11 integration failures | 2026-11-15 22:02:34 | 11 | 11 | 0 | 11 | 0 | — | Failed (not flaky) |
| Console screenshot runs (`Screenshots/auto_*`) | 2026-11-15 22:10 | 412 / 48 | 412 / 48 | 412 / 48 | 0 | 0 | ~1 s each | **Passed** (confirmation runs) |

† "Total time" reported by `dotnet test`; wall time includes test host start-up.

Per-class counts are in `Test Results/CTC Core/CTC_Core_Results_Summary.md` and `Test Results/CTC WPF/CTC_WPF_Results_Summary.md`.

## 7. Results by Test Plan item (CTC-01 to CTC-15)

**Tester / execution context.** All results below come from one automated `dotnet test` session on Luke Shope's development PC, on 15 Nov 2026. Luke asked Claude Code (an AI coding assistant) to run it. No manual (hands-on UI) testing was done in this session, and none is claimed.

**Status key.**
- **Pass** — every part of the expected outcome is checked by assertions in tests that passed in this run.
- **Partial Coverage** — the listed tests pass, but some part of the expected outcome is not directly asserted. The gap is named.
- **Not Run** — no test was run.

Expected outcomes are quoted from Section 7.1 of the system Test Plan (Rev. 0.3).

| Test ID | Test description | Test class / method (evidence) | Expected outcome (Test Plan 7.1) | Actual result (15 Nov 2026) | Status | Tester | Date |
|---|---|---|---|---|---|---|---|
| CTC-01 | Physical train dispatch | `CtcDispatchTests.ExactDeparture_ReleasesTrainAwaitingPlacement_SendingOnlyItsPhysicalDispatch`; `CtcPhysicalDispatchTests.Release_SendsOnePhysicalDispatch_AndNothingElse`, `.RepeatedClockTicks_NeverDuplicateTheTrainOrItsDispatch_AndRetriesKeepTheRequestId`, `.TrackControllerUnavailable_TheDispatchIsKeptAndRetried_NotLost`; `CtcDispatchTests.LaterTicks_DoNotDispatchAgain`; `CtcYardEntryStartTests.DispatchRequest_CarriesTheSelectedStartBlock`, `.CourseLayout_YardEntries_AreBlue1_Red9_AndGreen63Only`; `CtcGreenLineRoutingTests.Requests_AreBoundedSegments_…` (Green dispatch from GREEN-63) | Train becomes AwaitingPlacement; one TrainDispatchRequestMessage is sent and resent with the same request ID until placed; repeated clock ticks never create a second train. | All 12 + 24 + 22 results in these classes passed. Release sets `AwaitingPlacement` and sends exactly one `TrainDispatchRequestMessage`. 20 ticks give 1 train and 1 message; after the retry interval it is resent with the **same** request ID. The Green yard entry is GREEN-63 and a Green train is dispatched and placed there. | **Pass** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-02 | Reject invalid dispatches | `CtcDispatchTests.Dispatch_UnsafeStartBlock_KeepsTrainQueuedWithoutSending` (Occupied, Unknown), `.Dispatch_NoStatusYet_KeepsTrainQueued`, `.UnsafeStartForOneTrain_DoesNotStopOtherDueTrains`; `CtcScheduleTests.QueueSchedule_BlockNotOnLine_Throws`, `.QueueSchedule_InvalidTrain_ChangesNothing`; `CtcYardEntryStartTests.NonYardStart_CannotBeQueued`, `.StartBlockOnAnotherLine_IsRejected`; `CtcTrainIdTests.Create_WithRepeatedId_IsRejected`, `.QueueSchedule_UnsupportedId_IsRejected_AndNothingIsQueued`, `.QueueSchedule_IdScheduledOnAnotherLine_IsRejected`; `TrainIdConventionTests.OtherIds_AreNotDispatchable` | Release refused with the reason shown; nothing sent; state unchanged. (Start block occupied, unknown or closed; duplicate or malformed train ID.) | Passed. An occupied or unknown-occupancy start block keeps the train queued, sends nothing, and raises `DispatchFailed` with the reason "its start block A1 is occupied, has unknown occupancy, or is closed for maintenance." Unknown blocks, duplicate IDs and malformed IDs are rejected with nothing queued. **Gap:** no test dispatches from a *maintenance-closed* start block. Closed blocks are shown to be unsafe (`CtcSpeedAndAuthorityTests.IsUnsafe_ClosedOrPendingMaintenance_IsUnsafe`), but the dispatch refusal for that case is not asserted directly. | **Partial Coverage** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-03 | Suggested speed and authority | `CtcDispatchTests.PlacedTrain_FirstRequestCarriesCompleteRouteContext`; `CtcSpeedAndAuthorityTests` (30 methods, e.g. `MaxPermittedSpeed_UsesLowerOfCurrentAndNextBlockLimits`, `InitialSpeed_RequiredAboveLimit_IsCappedAtPermittedMaximum`, `Authority_OccupiedBlock_StopsAtPrecedingBoundary`, `Authority_StaleStatus_IsTreatedAsUnsafe`); `CtcMovementRequestTests.EveryActiveRequest_CarriesCompleteRouteContext`, `.HazardAhead_ShortensTheRequest_AndClearingRestoresOnlyUpToTheOriginalEnd` | MovementSuggestionMessage carries a request ID; speed never exceeds a block limit; authority ends at the stop or before an obstruction. | All 32 + 13 results passed. The first suggestion has a non-blank request ID, 12.5 m/s and 500 m. Speed is capped at the lower of the current and next block limits and the vehicle maximum. Authority stops at the boundary before an occupied, closed, unknown or stale block, and is 0 for an unsafe start. | **Pass** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-04 | Authority handoff while moving | `CtcAuthorityHandoffTests` (14 methods, e.g. `Successor_IsPreparedBehindAGrant_WithTheSameEndPoint_AndIsNotAGrant`, `EnteringTheNextBlock_AdoptsThePreparedSuccessor_WithoutCancelAndReissue`, `FixedEndPoint_ShrinksByEachBlock_AndIsNeverExtended`, `RevokedGrant_WithdrawsThePreparedSuccessor_…`) | A successor movement is prepared before the boundary so the end point is kept and no zero authority is sent to a moving train. | All 14 passed. A successor is prepared with the same end point and is not a grant. On entry it is adopted without cancel-and-reissue. The end point shrinks by one block length and is never extended. Revocation, rejection, replan and final destination all withdraw the successor correctly. **However,** the end-to-end handoff tests in `AuthorityContinuityIntegrationTests` currently fail (2/9 passed). 6 of those failures are confirmed to come from a track-data change outside CTC; 1 is not root-caused. See §8. | **Pass** (unit). End-to-end currently failing (§8). | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-05 | Red and Green Line routing | `CtcGreenLineRoutingTests` (10 methods, e.g. `YardToEdgebrookRoute_EveryStepIsConnectedOneWayCorrectAndPassesSwitchesStemToLeg`, `BlueAndRedRoutes_AreUnchanged`, `DispatcherReplan_ContinuesInTheTrainsDirectionOfTravel`); `CtcTrainPlanUpdateTests.NewDestination_RoutesFromCurrentBlockAndRecalculates`, `.FindRoute_Loop_TakesShortestWayAndTerminates`, `.FindRoute_DoesNotCrossIntoAnotherLine`; `CtcYardEntryStartTests.GreenYardToEdgebrook_IsRoutedInTheDirectionOfTravelAndRoundTheLoop_HoweverItIsTimed` | Planned route is a connected path on one line; re-plans update the route of a train in service. | All passed. The Green yard-to-Edgebrook route (117 block visits) is checked step by step: each step is connected, one-way correct and passes switches stem-to-leg. The Red RED-9→RED-28 route and the switch-16 leg rule are checked. Routes never cross lines. A re-plan routes from the train's current block in its direction of travel. | **Pass** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-06 | Schedules and dwell time | `CtcDwellTimeTests` (31 methods, e.g. `DefaultDwell_StationBlock_Is45Seconds`, `ScheduleBuilder_OverrideStationDwell_IsKeptAndConverted`, `ScheduleBuilder_NegativeDwell_IsRejected`, `Feasibility_DwellLeavesTooLittleTime_IsRejected`, `ArrivingAtStationStop_DwellsThenDepartsWithSpeedFromDeparture`); `CtcScheduleTests` (25 methods) | Station dwell defaults to 45 s; overrides kept; infeasible or negative dwell rejected. | All 31 + 25 passed. The station default is 45 s (0 s elsewhere). Overrides are kept through conversion and in the active plan. Negative and infeasible dwells are rejected with the plan unchanged. A train dwells 45 s and then departs at the recalculated speed. | **Pass** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-07 | Schedule CSV import | `CtcScheduleCsvImportTests` (26 methods, e.g. `Import_SparseSample_FillsOnlyListedBlocks`, `Import_SampleConvertsToBranchRoutes`, `Import_MissingRequiredHeader_Fails`, `Import_UnknownBlock_Fails`, `Import_WrongColumnCount_Fails`, `Import_InvalidTimeText_IsLeftForConverter`); `CtcDwellTimeTests.CsvImport_*` | Valid file produces the expected schedule; each bad file is rejected naming the row. (Missing columns, bad times, unknown stations.) | All 31 results passed. The sample CSV gives 4 trains on the expected branch routes. Missing headers, unknown block, wrong line, duplicate block, bad block number, wrong column count and unclosed quote are each rejected with a specific message. **Wording note:** the CSV is keyed by *block*, not station. Messages name the block (e.g. "Block Z999 does not exist on Blue Line.") or the row number only for column-count errors ("Row 2 has 4 column(s)…"). A bad time is reported when the schedule is converted ("invalid departure time '12:8' at its starting block A1"), not at import. The behaviour is verified; the plan's wording should be corrected. | **Pass** (outcome wording to correct) | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-08 | Switch position requests | `CtcSwitchRequestTests` (7 methods); `CtcBlockStatusFreshnessTests.ReportedEquipment_IsWhatCtcShows_RequestsNeverChangeIt`; `CtcRequestAcknowledgementTests.SwitchAcknowledgement_ReportsTheReasonButNeverMovesTheDisplayedSwitch` | SwitchPositionRequestMessage sent with a request ID; CTC shows the position only when the wayside reports it. | All passed. Exactly one `SwitchPositionRequestMessage` is sent for the right block and position. The displayed switch is unchanged until a block status reports the new position. A block with no switch, an unknown position, an unknown block and a failed send are all rejected. The request ID is carried and matched by the acknowledgement test, but no test asserts it is non-blank. | **Pass** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-09 | Close/reopen blocks | `CtcCloseBlockTests` (7), `CtcReopenBlockTests` (7), `CtcRequestAcknowledgementTests.AcceptedMaintenanceRequest_StaysPendingUntilConfirmed`, `CtcStateChangedTests.CloseBlockAsync_*` | Request sent; block shown closed only after wayside confirmation; closure of an occupied block stays pending; reopen restores it. (Close a block on **each line**, then reopen.) | All passed. Close and reopen each send one `MaintenanceRequestMessage`. The *requested* state changes, but the *confirmed* state changes only when a block status confirms it. Failed sends leave the block unchanged. **Gap (unit level):** the unit tests use the Blue fixture only, and "an occupied block stays pending" is Track Controller behaviour that CTC unit tests cannot show. Both are covered by the integration tests in §8, and both passed. | **Pass** (unit + integration: `ThreeLineIntegrationTests.Maintenance_CloseAndReopenOnEachLine_…` and `.Maintenance_OnOccupiedBlocks_StaysPendingUntilClear` passed, §8) | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-10 | Request acknowledgements | `CtcRequestAcknowledgementTests` (5); `CtcMovementRequestTests.RejectedRequest_IsNeverReportedAsAuthorized_AndIsNotRenewed`, `.StaleOrRepeatedAcknowledgements_AreIgnored`, `.AuthorizationReport_AppliesOnlyToTheRequestItNames`; `CtcDispatchTests.PlacedTrain_FirstRequestCarriesCompleteRouteContext` ("Delivery is not acceptance") | Delivery, acceptance and authorization are shown as separate facts; a rejected request shows its reason and is not renewed. | All passed. Delivered ≠ acknowledged, and `AcceptedForEvaluation` ≠ authorized. A rejected movement request is never shown as authorized and is not renewed after 30 s. Rejected maintenance and switch requests show the wayside's reason. Stale or repeated acks are ignored. | **Pass** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-11 | Block status freshness | `CtcBlockStatusFreshnessTests` (8); `CtcServiceTests.ApplyBlockStatus_*` | Blocks become Unknown (stale) after 3 s; an older report never overwrites a newer one. | All passed. At exactly `BlockStatusStaleAfter` (3 s in `CTCService`) the block is still fresh. 1 ms later it becomes stale: occupancy and switch are Unknown, the block is unsafe, and a single stale event is raised. A late, older report is ignored and cannot move a train backward. A fresh report restores the block. | **Pass** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-12 | Train location tracking | `CtcTrainLocationTests` (20 methods, e.g. `FullSequence_FollowsTheTrainAndNeverLosesIt`, `OldBlockClearsBeforeNextOccupied_IsTolerated`, `TwoTrainsOnDifferentBranches_TrackedIndependently`, `OccupancyMatchingTwoTrainsNextBlock_IsAmbiguousAndMovesNeither`); `CtcPhysicalDispatchTests.ProlongedOverlap_…`, `.ABlockThatWasOccupiedAndOnlyWentUnknown_IsNotANewEntry` | CTC attributes occupancy to the right train and follows it; unknown gaps do not lose the train. | All passed. The A1→A2→A3 sequence is followed, and the current block is never empty or unknown. Unknown occupancy does not advance the train. Unrelated, farther-ahead or other-line occupancy is ignored. Ambiguous cases move neither train. | **Pass** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-13 | Track layout synchronization | `CtcTrackLayoutSyncTests` (14); `SampleTrackLayoutTests` (10); `TerritoryLayoutEngineTests.CourseLines_PlaceEveryBlockFromTheirSchematic` (15/76/150); `CtcYardEntryStartTests.CourseLayout_YardEntries_…` (production 3-line layout) | Layout applied per line (15, 76, 150 blocks); a repeat changes nothing; a line with a released train keeps its topology and CTC says why. | All passed. The production Blue layout loads with its own IDs. The three-line layout has 15, 76 and 150 blocks. A repeated equivalent layout raises no change and keeps released trains. An incompatible revision with a released train is refused for that line only, with "topology changed while trains are released"; other lines are still applied. Duplicate or blank IDs reject the layout. | **Pass** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-14 | Shared simulation clock | `CtcSharedClockTests` (4); `SimulationClockViewModelTests` (5); `CtcDispatchTests.ClockMovingBackward_DoesNotUndoDispatch`, `.ClockJump_DispatchesAllDueTrainsInDepartureOrder` | CTC follows system time; schedules fire once; pause and speed requests go out as SimulationTimeControlMessage. (Pause, speed change and time moving backwards.) | All passed. At 7× speed (serialized `SystemTimeMessage`) the train dispatches at the first update at or after its departure, exactly once. A paused clock never dispatches. A backward clock does not un-dispatch. The Pause, Run, SetSpeed and SetTime buttons send `SimulationTimeControlMessage`, and the display waits for the clock to confirm. An unreachable clock is reported. | **Pass** | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |
| CTC-15 | Dispatcher UI | `CtcUiMarkupTests` (12); `CtcStateChangedTests` (6); `CtcTerritoryMapTests` (3, STA); `TerritoryLayoutEngineTests` (10); `MainWindowViewModelTerritoryTests` (9); `ScheduleBuilderStartBlockTests` (6) | Required controls exist and are bound; the territory map draws every block of each line once; state-changed events refresh the view. (Open the CTC window, territory map and CTC Test UI.) | All passed. The XAML has the required columns and bindings (Suggested Speed/Authority, Current Block, Dwell). The layout engine places every block of Blue, Red and Green with no fallback. The map control hit-tests and re-lays out when its block collection changes. A block status updates the same adapter the map draws. State changes raise the expected events. **Note:** these are non-visual checks. The windows were not opened by a person in this run, so no manual UI check is claimed. | **Pass** (automated, non-visual) | Automated (dotnet test, run by Claude Code for Luke Shope) | 11/15/26 |

### CTC tests not mapped to a Test Plan item

These tests pass but match no CTC-01 to CTC-15 row:

| Class | What it verifies | Suggested home |
|---|---|---|
| `CtcStationTicketSalesTests` (5) | Station ticket sales update the right line and stations and replace stale values. Invalid snapshots are rejected. | New item CTC-16 "Throughput from ticket sales" (Section 2 lists this feature) |
| `MainWindowViewModelTicketSalesTests` (1) | The ticket-sales breakdown follows the selected line and updates in place | CTC-16 |
| `CtcServiceTests` (15) | Basic service state, layout creation, request message factories | CTC-11 / CTC-13 (already cited under CTC-11) |
| `CtcTrainIdTests` (28) | Three-digit IDs, the fleet of 10 supported IDs, allocation | CTC-02 (already cited) |
| `CtcTrainPlanUpdateTests` (31) | Updating a dispatched train's destination or arrival time recalculates speed and authority | CTC-05 (cited) and CTC-03 |

## 8. CTC-related integration tests (reported separately)

These tests run the **production** CTC, Track Controller, Track Model (and, in some tests, Train Model and Train Controller) together over real named pipes. They test the CTC's interfaces, not the CTC on its own, and they depend on teammates' modules and data. So they are reported separately and are **not** counted in the CTC unit totals above.

**Run:** 12 CTC-related classes from `tests/Integration.Tests` (filter in `Test Results/Integration/filter.txt`). Started 2026-11-15 21:48:13 EST, finished 22:02:04 EST (13.8 min).

| Total | Executed | Passed | Failed | Skipped | Outcome |
|---:|---:|---:|---:|---:|---|
| 64 | 64 | **53** | **11** | 0 | **Failed** |

| Integration class | Passed / results | CTC items it supports |
|---|---|---|
| PhysicalDispatchIntegrationTests | 6 / 6 | CTC-01 (dispatch across all modules, all three lines, retries, unavailable modules) |
| LivePhysicsEndToEndTests | 1 / 1 | CTC-01, CTC-12 (train dispatched by CTC on real physics; CTC tracks it from occupancy) |
| GreenLineFullRouteIntegrationTests | 1 / 1 | CTC-05 (Train 001 yard → Edgebrook, whole Green loop, real physics; 7 m 45 s) |
| GreenLineSegmentedRouteTests | 4 / 4 | CTC-05, CTC-08 (bounded segments, switch set for each passage) |
| ThreeLineIntegrationTests | 16 / 16 | CTC-09 (close/reopen **on each line**, **occupied block stays pending**), CTC-11, CTC-13 |
| LiveBlockStatusIntegrationTests | 9 / 9 | CTC-09, CTC-11 (stale when a module disconnects), CTC-13 |
| CtcSwitchIntegrationTests | 1 / 1 | CTC-08 |
| SimulatedTicketSalesIntegrationTests | 1 / 1 | (ticket sales, suggested CTC-16) |
| CourseNetworkDataTests | 5 / 7 | CTC-13 (`TrackModelLayoutMessage_LoadsAllThreeLinesIntoCtc` **passed**) |
| LiveMovementIntegrationTests | 5 / 6 | CTC-03, CTC-10 |
| SignalledRouteIntegrationTests | 2 / 3 | (Track Controller signals; system plan INT-11 / INT-19) |
| AuthorityContinuityIntegrationTests | 2 / 9 | CTC-04 end-to-end (system plan INT-08, INT-10, INT-15) |

**The 11 failures:**

1. **Kept as recorded.** The original log and TRX are unchanged.
2. **Not flaky.** All 11 failed again when rerun on their own at 22:02 (`Integration/Rerun of failures/`).
3. **Root-cause experiment.** In a throw-away copy of the repository (not the working tree), one data value was changed: the `hasSignal` flag of **Blue block 3**, restored to `false` in the Track Model course data and the Track Controller's Blue map. Commit `5b1400a` (12 Nov 2026, Track Model / Track Controller sample data) had set it to `true`. With only that change, **7 of the 11 passed** (`Integration/Root-cause experiment …/`). The tests are written for "Blocks 1–4 have no signal", so a movement into block 3 now waits for signal clearance and never gets the grant the tests expect.

| Failing test(s) | Count | Cause (evidence level) | CTC code involved? |
|---|---:|---|---|
| `AuthorityContinuityIntegrationTests`: `MovingTrain_…`, `StationDeparture_…`, `CtcSpeedOnlyReplan_…`, `CtcStops_TheWatchdog…`, `SilentTrackController_…`, `UnavailableTrainModel_…`; `LiveMovementIntegrationTests.RouteWithoutSignals_…` | 7 | **Confirmed by experiment:** the Blue block 3 signal in the shared track data. All pass with the flag reverted. | No. A data change in other modules; the tests' assumption is now out of date. |
| `CourseNetworkDataTests.TrackModelCourseLayout_HasAllThreeLinesWithUniqueIds`, `…_AgreesWithTheIndependentCtcFixture` | 2 | The Track Model course data no longer matches the independent fixtures (signal flags on RED-11 and others). Still fails after the Blue revert. | No. Data and fixture consistency, owned by the Track Model. |
| `SignalledRouteIntegrationTests.AfterTheGrant_BrokenRailBeyondSignal6_…` | 1 | The Track Controller commands signal 6 **Yellow** where the test expects **Red** after a broken rail. Still fails after the Blue revert. | No. A Track Controller signal decision. |
| `AuthorityContinuityIntegrationTests.FaultAheadDuringPreparation_…` | 1 | First fails at the same grant step (block 3 signal). With the flag reverted it gets further, then times out at "**CTC follows the train**" after a broken rail is reported in block 3. **Not root-caused.** Commit `63230d2` (12 Nov) now reports track faults as occupied track circuits, which may affect CTC's occupancy-based tracking, but this was not verified. | **Possibly.** Recommended for follow-up by the CTC owner. |

**Effect on CTC-01 to CTC-15:** every CTC item still passes at unit level. The integration tests add full evidence for CTC-09 ("each line", "an occupied block stays pending"), so **CTC-09 is upgraded to Pass**. CTC-04's end-to-end verification across modules (system plan INT-08 / INT-10 / INT-15) **does not pass on the current code**. The CTC-04 *unit* status stays Pass, but the related system-plan interaction items should not stay marked Pass. See `Test_Plan_Updates_Recommended.md`.

## 9. Representative tests for grading

If you only look at a few tests, look at these. Each one passed on 15 Nov 2026 and checks something essential to its category.

| # | Category | Test (file → method) | Why it matters |
|---|---|---|---|
| 1 | Dispatching | `CtcPhysicalDispatchTests.cs` → `RepeatedClockTicks_NeverDuplicateTheTrainOrItsDispatch_AndRetriesKeepTheRequestId` | 20 clock ticks give one train and one dispatch message. A retry reuses the same request ID, so a train is never duplicated. |
| 2 | Dispatching (safety) | `CtcDispatchTests.cs` → `Dispatch_UnsafeStartBlock_KeepsTrainQueuedWithoutSending` | An occupied or unknown start block sends nothing and keeps the train queued with a reason. It releases once the block is clear. |
| 3 | Speed & authority | `CtcDispatchTests.cs` → `PlacedTrain_FirstRequestCarriesCompleteRouteContext` | Checks the exact first `MovementSuggestionMessage`: request ID, target, path, 12.5 m/s, 500 m. Delivered is not the same as accepted. |
| 4 | Speed & authority (safety) | `CtcSpeedAndAuthorityTests.cs` → `Authority_OccupiedBlock_StopsAtPrecedingBoundary` | Authority ends before an obstruction. |
| 5 | Authority handoff | `CtcAuthorityHandoffTests.cs` → `EnteringTheNextBlock_AdoptsThePreparedSuccessor_WithoutCancelAndReissue` | The moving train never sees a false zero. The prepared successor becomes active and the next one is staged. |
| 6 | Routing | `CtcGreenLineRoutingTests.cs` → `YardToEdgebrookRoute_EveryStepIsConnectedOneWayCorrectAndPassesSwitchesStemToLeg` | The 117-visit Green route is checked step by step against the real course layout. |
| 7 | Schedules | `CtcDwellTimeTests.cs` → `ArrivingAtStationStop_DwellsThenDepartsWithSpeedFromDeparture` | A 45 s station dwell, then departure at speed = distance ÷ remaining time. |
| 8 | Schedule import | `CtcScheduleCsvImportTests.cs` → `Import_SampleConvertsToBranchRoutes` | The shipped sample CSV becomes 4 trains on the correct Blue branches. |
| 9 | Switch control | `CtcBlockStatusFreshnessTests.cs` → `ReportedEquipment_IsWhatCtcShows_RequestsNeverChangeIt` | A switch request does not move the displayed switch. Only the wayside's report does. |
| 10 | Block maintenance | `CtcRequestAcknowledgementTests.cs` → `AcceptedMaintenanceRequest_StaysPendingUntilConfirmed` | Accepted is not closed. Only a block status confirms the closure. |
| 11 | Block freshness | `CtcBlockStatusFreshnessTests.cs` → `LiveStatusNotRefreshed_GoesStaleAndUnsafe` | Fresh at exactly 3 s, stale and unsafe 1 ms later, reported once. |
| 12 | Train tracking | `CtcTrainLocationTests.cs` → `FullSequence_FollowsTheTrainAndNeverLosesIt` | Anonymous occupancy is followed block by block, and the train's location is never lost. |
| 13 | Shared clock | `CtcSharedClockTests.cs` → `AcceleratedClock_DispatchesAtFirstUpdateAtOrPastDeparture` | Driven through the real clock service and serializer at 7×. Dispatches once, at the right update. |
| 14 | User interface | `TerritoryLayoutEngineTests.cs` → `CourseLines_PlaceEveryBlockFromTheirSchematic` and `SimulationClockViewModelTests.cs` → `SpeedButton_SendsSetSpeed_ButDisplayWaitsForTheClock` | Every block of all three lines is drawn. UI controls send requests but show only confirmed state. |

## 10. Conclusion

- **All 460 CTC unit-test results (412 Core + 48 WPF) passed. None failed and none were skipped.** The 43 supporting train-ID convention results also passed.
- **14 of the 15 Test Plan items are Pass.** CTC-02 is **Partial Coverage**: dispatch from a maintenance-closed start block is not asserted directly. CTC-15 passes on automated, non-visual checks only; no manual UI check is claimed.
- CTC-related integration run: **53 / 64 passed, 11 failed**. The failures reproduce. 7 are confirmed to come from a shared track-data change (a signal on Blue block 3) in other modules, and 3 more are in other modules' data or logic. One (`FaultAheadDuringPreparation_…`, "CTC follows the train") is not root-caused and may involve CTC tracking; it needs follow-up. Details are in §8 and `Test_Plan_Updates_Recommended.md`.
- Screenshots: `Screenshots/auto_*.png` are real console captures of confirmation runs at 22:10 EST (412/412 and 48/48). The Visual Studio Test Explorer screenshots still have to be taken by hand; see `Screenshots/README.md`.
