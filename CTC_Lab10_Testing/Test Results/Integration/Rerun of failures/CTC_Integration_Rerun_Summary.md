# Rerun of the 11 failed integration tests (isolation)

- TRX file: `CTC_Integration_Rerun_Results.trx`
- Run started: 2026-11-15T22:02:36.9784611-05:00  
- Run finished: 2026-11-15T22:04:46.2262362-05:00
- Overall outcome: **Failed**

| Total | Executed | Passed | Failed | Not executed / skipped |
|---:|---:|---:|---:|---:|
| 11 | 11 | 0 | 11 | 0 |

## Results by test class

| Test class | Results | Passed | Failed | Skipped |
|---|---:|---:|---:|---:|
| AuthorityContinuityIntegrationTests | 7 | 0 | 7 | 0 |
| CourseNetworkDataTests | 2 | 0 | 2 | 0 |
| LiveMovementIntegrationTests | 1 | 0 | 1 | 0 |
| SignalledRouteIntegrationTests | 1 | 0 | 1 | 0 |

## Non-passing results

- **Failed** `LiveMovementIntegrationTests.RouteWithoutSignals_IsAuthorizedEndToEnd_AndCtcReportsExactlyTheCommandedAuthority` — Assert.Fail failed. Timed out: the Track Controller grants the movement.
- **Failed** `AuthorityContinuityIntegrationTests.SilentTrackController_ItsCodesLapseToZeroOnTheTrack` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `AuthorityContinuityIntegrationTests.UnavailableTrainModel_DoesNotHoldUpTheHandoff_AndReceivesTheCurrentCodeWhenItReturns` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `AuthorityContinuityIntegrationTests.FaultAheadDuringPreparation_WithdrawsTheGrantAtOnce_AndThePreparedSuccessorNeverOverridesIt` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `CourseNetworkDataTests.TrackModelCourseLayout_HasAllThreeLinesWithUniqueIds` — Assert.AreEqual failed. Expected string length 8185 but was 8184. 'expected' expression: 'JsonSerializer.Serialize(BlueLineTrackLayout.Create().Blocks)', 'actual' expression: 'JsonSerializer.Serialize(Course.Blocks.Where(block => block.LineId == "Blue").ToList())'.
- **Failed** `AuthorityContinuityIntegrationTests.StationDeparture_UsesCtcReplacementAndProductionTrackModelFeedback` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `AuthorityContinuityIntegrationTests.CtcSpeedOnlyReplan_CancelAndReissueDoesNotLeaveTheMovingTrainAtZero` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `SignalledRouteIntegrationTests.AfterTheGrant_BrokenRailBeyondSignal6_RevokesAuthority_RestrictsTheSignal_AndTheTrainBrakes` — Assert.AreEqual failed. Expected:<Red>. Actual:<Yellow>. 'expected' expression: 'SignalState.Red', 'actual' expression: 'system.WaysideBlock("6").CommandedSignal'. Signal 6 is re-evaluated and commanded Red.
- **Failed** `CourseNetworkDataTests.TrackModelCourseLayout_AgreesWithTheIndependentCtcFixture` — Assert.AreEqual failed. Expected:<False>. Actual:<True>. 'expected' expression: 'expected.HasSignal', 'actual' expression: 'actual.HasSignal'. RED-11
- **Failed** `AuthorityContinuityIntegrationTests.CtcStops_TheWatchdogWithdrawsTheGrantAndItsSuccessor_SoTheTransitionGetsNoAuthority` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `AuthorityContinuityIntegrationTests.MovingTrain_CrossesABlockBoundaryWithoutAFalseZero_AndAGenuineRevocationStopsItAtOnce` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.

## Every test result

Data-driven tests (`[DataRow]`) appear once per data row, so the result count can exceed the number of test methods.

### AuthorityContinuityIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `CtcSpeedOnlyReplan_CancelAndReissueDoesNotLeaveTheMovingTrainAtZero` | Failed | 00:00:16.0466299 |
| `CtcStops_TheWatchdogWithdrawsTheGrantAndItsSuccessor_SoTheTransitionGetsNoAuthority` | Failed | 00:00:16.2498785 |
| `FaultAheadDuringPreparation_WithdrawsTheGrantAtOnce_AndThePreparedSuccessorNeverOverridesIt` | Failed | 00:00:16.1398017 |
| `MovingTrain_CrossesABlockBoundaryWithoutAFalseZero_AndAGenuineRevocationStopsItAtOnce` | Failed | 00:00:16.5090205 |
| `SilentTrackController_ItsCodesLapseToZeroOnTheTrack` | Failed | 00:00:16.1792153 |
| `StationDeparture_UsesCtcReplacementAndProductionTrackModelFeedback` | Failed | 00:00:16.0594618 |
| `UnavailableTrainModel_DoesNotHoldUpTheHandoff_AndReceivesTheCurrentCodeWhenItReturns` | Failed | 00:00:16.1326459 |

### CourseNetworkDataTests

| Test | Outcome | Duration |
|---|---|---|
| `TrackModelCourseLayout_AgreesWithTheIndependentCtcFixture` | Failed | 00:00:00.0195072 |
| `TrackModelCourseLayout_HasAllThreeLinesWithUniqueIds` | Failed | 00:00:00.0479458 |

### LiveMovementIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `RouteWithoutSignals_IsAuthorizedEndToEnd_AndCtcReportsExactlyTheCommandedAuthority` | Failed | 00:00:13.1341591 |

### SignalledRouteIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `AfterTheGrant_BrokenRailBeyondSignal6_RevokesAuthority_RestrictsTheSignal_AndTheTrainBrakes` | Failed | 00:00:01.6454793 |
