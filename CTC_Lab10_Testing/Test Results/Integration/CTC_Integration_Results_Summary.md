# CTC-related Integration Test Results (Integration.Tests)

- TRX file: `CTC_Integration_Results.trx`
- Run started: 2026-11-15T21:48:13.8076159-05:00  
- Run finished: 2026-11-15T22:02:04.6078679-05:00
- Overall outcome: **Failed**

| Total | Executed | Passed | Failed | Not executed / skipped |
|---:|---:|---:|---:|---:|
| 64 | 64 | 53 | 11 | 0 |

## Results by test class

| Test class | Results | Passed | Failed | Skipped |
|---|---:|---:|---:|---:|
| AuthorityContinuityIntegrationTests | 9 | 2 | 7 | 0 |
| CourseNetworkDataTests | 7 | 5 | 2 | 0 |
| CtcSwitchIntegrationTests | 1 | 1 | 0 | 0 |
| GreenLineFullRouteIntegrationTests | 1 | 1 | 0 | 0 |
| GreenLineSegmentedRouteTests | 4 | 4 | 0 | 0 |
| LiveBlockStatusIntegrationTests | 9 | 9 | 0 | 0 |
| LiveMovementIntegrationTests | 6 | 5 | 1 | 0 |
| LivePhysicsEndToEndTests | 1 | 1 | 0 | 0 |
| PhysicalDispatchIntegrationTests | 6 | 6 | 0 | 0 |
| SignalledRouteIntegrationTests | 3 | 2 | 1 | 0 |
| SimulatedTicketSalesIntegrationTests | 1 | 1 | 0 | 0 |
| ThreeLineIntegrationTests | 16 | 16 | 0 | 0 |

## Non-passing results

- **Failed** `CourseNetworkDataTests.TrackModelCourseLayout_HasAllThreeLinesWithUniqueIds` — Assert.AreEqual failed. Expected string length 8185 but was 8184. 'expected' expression: 'JsonSerializer.Serialize(BlueLineTrackLayout.Create().Blocks)', 'actual' expression: 'JsonSerializer.Serialize(Course.Blocks.Where(block => block.LineId == "Blue").ToList())'.
- **Failed** `AuthorityContinuityIntegrationTests.MovingTrain_CrossesABlockBoundaryWithoutAFalseZero_AndAGenuineRevocationStopsItAtOnce` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `LiveMovementIntegrationTests.RouteWithoutSignals_IsAuthorizedEndToEnd_AndCtcReportsExactlyTheCommandedAuthority` — Assert.Fail failed. Timed out: the Track Controller grants the movement.
- **Failed** `AuthorityContinuityIntegrationTests.UnavailableTrainModel_DoesNotHoldUpTheHandoff_AndReceivesTheCurrentCodeWhenItReturns` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `SignalledRouteIntegrationTests.AfterTheGrant_BrokenRailBeyondSignal6_RevokesAuthority_RestrictsTheSignal_AndTheTrainBrakes` — Assert.AreEqual failed. Expected:<Red>. Actual:<Yellow>. 'expected' expression: 'SignalState.Red', 'actual' expression: 'system.WaysideBlock("6").CommandedSignal'. Signal 6 is re-evaluated and commanded Red.
- **Failed** `CourseNetworkDataTests.TrackModelCourseLayout_AgreesWithTheIndependentCtcFixture` — Assert.AreEqual failed. Expected:<False>. Actual:<True>. 'expected' expression: 'expected.HasSignal', 'actual' expression: 'actual.HasSignal'. RED-11
- **Failed** `AuthorityContinuityIntegrationTests.CtcStops_TheWatchdogWithdrawsTheGrantAndItsSuccessor_SoTheTransitionGetsNoAuthority` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `AuthorityContinuityIntegrationTests.StationDeparture_UsesCtcReplacementAndProductionTrackModelFeedback` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `AuthorityContinuityIntegrationTests.FaultAheadDuringPreparation_WithdrawsTheGrantAtOnce_AndThePreparedSuccessorNeverOverridesIt` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `AuthorityContinuityIntegrationTests.CtcSpeedOnlyReplan_CancelAndReissueDoesNotLeaveTheMovingTrainAtZero` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.
- **Failed** `AuthorityContinuityIntegrationTests.SilentTrackController_ItsCodesLapseToZeroOnTheTrack` — Assert.Fail failed. Timed out: 001's grant reaches 2 and its successor is prepared.

## Every test result

Data-driven tests (`[DataRow]`) appear once per data row, so the result count can exceed the number of test methods.

### AuthorityContinuityIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `CtcSpeedOnlyReplan_CancelAndReissueDoesNotLeaveTheMovingTrainAtZero` | Failed | 00:00:16.1726475 |
| `CtcStops_TheWatchdogWithdrawsTheGrantAndItsSuccessor_SoTheTransitionGetsNoAuthority` | Failed | 00:00:16.2259781 |
| `FaultAheadDuringPreparation_WithdrawsTheGrantAtOnce_AndThePreparedSuccessorNeverOverridesIt` | Failed | 00:00:16.1274800 |
| `MovingTrain_CrossesABlockBoundaryWithoutAFalseZero_AndAGenuineRevocationStopsItAtOnce` | Failed | 00:00:16.1519783 |
| `ProjectSplit_CrossesWaysidesWithoutFalseZero_ThroughAllProductionModules` | Passed | 00:00:14.5560542 |
| `SilentTrackController_ItsCodesLapseToZeroOnTheTrack` | Failed | 00:00:16.1189390 |
| `StationDeparture_UsesCtcReplacementAndProductionTrackModelFeedback` | Failed | 00:00:16.1591616 |
| `ThreeLines_HandOverIndependently_WithoutAFalseZeroOnAnyLine` | Passed | 00:00:03.2896487 |
| `UnavailableTrainModel_DoesNotHoldUpTheHandoff_AndReceivesTheCurrentCodeWhenItReturns` | Failed | 00:00:16.1656084 |

### CourseNetworkDataTests

| Test | Outcome | Duration |
|---|---|---|
| `CombinedDeployment_OwnsEveryTrackModelBlockExactlyOnce` | Passed | 00:00:00.0253623 |
| `TrackControllerBlueMap_UsesTheTrackModelBlocks` | Passed | 00:00:00.0013226 |
| `TrackControllerMaps_FollowTheCourseDirectionsOfTravel` | Passed | 00:00:00.0020189 |
| `TrackControllerRedAndGreenMaps_AreWhatTheTrackModelLayoutDerives` | Passed | 00:00:00.0127124 |
| `TrackModelCourseLayout_AgreesWithTheIndependentCtcFixture` | Failed | 00:00:00.0090062 |
| `TrackModelCourseLayout_HasAllThreeLinesWithUniqueIds` | Failed | 00:00:00.0228674 |
| `TrackModelLayoutMessage_LoadsAllThreeLinesIntoCtc` | Passed | 00:00:00.0068953 |

### CtcSwitchIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `CtcReverseSwitch_UsesVitalInterlockingWithoutExternalReservations` | Passed | 00:00:02.2606543 |

### GreenLineFullRouteIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `Train001_YardToEdgebrook_DrivesTheWholeLoopRouteOnRealPhysics` | Passed | 00:07:45.2022617 |

### GreenLineSegmentedRouteTests

| Test | Outcome | Duration |
|---|---|---|
| `BlockedZoneAtTheSegmentBoundary_HoldsTheTrainOutsideIt_AndItRecovers` | Passed | 00:00:04.4611381 |
| `OneRequestForTheWholeJourney_IsRefusedByTheTrackController` | Passed | 00:00:00.0530177 |
| `UnconfirmedSwitchThrow_WithholdsAuthority_UntilTheTrackModelReportsIt` | Passed | 00:00:04.2029236 |
| `YardToEdgebrook_RunsOnBoundedRequests_AndSetsEachSwitchForEachPassage` | Passed | 00:00:04.1555850 |

### LiveBlockStatusIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `CtcAlone_StillWorksWithTestUiInputs` | Passed | 00:00:04.5888486 |
| `CtcStartedAfterTrackModel_StillSynchronizesTheLayout` | Passed | 00:00:02.1041518 |
| `DisconnectedTrackController_MakesCtcStatusStale` | Passed | 00:00:04.1173652 |
| `DisconnectedTrackModel_MakesFeedbackSafelyStale` | Passed | 00:00:05.7254735 |
| `EquipmentAndFaults_PropagateAsMeasured_NeverAsRequested` | Passed | 00:00:02.7112428 |
| `HealthyUnchangedFeedback_StaysFreshPastTheWatchdog` | Passed | 00:00:07.6167275 |
| `MaintenanceClose_IsAcknowledgedAndConfirmedByTheRealTrackController` | Passed | 00:00:01.6248985 |
| `RealTrackModelLayout_LoadsIntoCtc_WithoutTheTestUi` | Passed | 00:00:03.6292114 |
| `TrackModelOccupancyChange_ReachesTrackControllerThenCtc_AndClearingFollows` | Passed | 00:00:01.6297530 |

### LiveMovementIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `CrossTerritoryRequest_IsAcceptedForEvaluation_ButPauseWithholdsAuthority` | Passed | 00:00:01.2780366 |
| `LaterAndReroutedRequests_CarryValidRouteContext` | Passed | 00:00:01.7247556 |
| `MovementRequestWithFullContext_IsAcceptedAndEvaluatedByTheTrackController` | Passed | 00:00:03.6358170 |
| `Renewal_KeepsTheRequestAliveWithoutExtendingIt_AndItExpiresWhenCtcStops` | Passed | 00:00:09.8523845 |
| `RepeatedTrainUpdates_DoNotDuplicateRequests` | Passed | 00:00:03.1498353 |
| `RouteWithoutSignals_IsAuthorizedEndToEnd_AndCtcReportsExactlyTheCommandedAuthority` | Failed | 00:00:13.1172945 |

### LivePhysicsEndToEndTests

| Test | Outcome | Duration |
|---|---|---|
| `Train001_DispatchedByCtc_RunsOnRealPhysics_AndCtcTracksItFromTheResultingOccupancy` | Passed | 00:00:27.1917521 |

### PhysicalDispatchIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `CtcDispatch_ActivatesTheTrainModel_OccupiesTheStartBlock_AndCtcStartsMovementAuthorization` | Passed | 00:00:01.1823777 |
| `RepeatedDispatchRequests_NeverDuplicateOrResetTheTrain` | Passed | 00:00:02.6710342 |
| `ScheduleBuilderTemplate_StartsAtTheYardEntry_AndEveryModulePlacesTheTrainThere` | Passed | 00:00:01.1978924 |
| `ThreeTrains_OnAllThreeLines_AreDispatchedAndDetectedIndependently` | Passed | 00:00:01.2585729 |
| `TrackModelUnavailable_TheDispatchIsKept_AndCompletesWhenTheTrackModelReturns` | Passed | 00:00:02.6940352 |
| `TrainModelUnavailable_TheDispatchIsRefusedAsRetryable_AndCompletesOnceItStarts` | Passed | 00:00:02.7028260 |

### SignalledRouteIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `AfterTheGrant_BrokenRailBeyondSignal6_RevokesAuthority_RestrictsTheSignal_AndTheTrainBrakes` | Failed | 00:00:01.5865291 |
| `Train001_ToStationB_ClearsSignal6_IsAuthorized_AndMoves` | Passed | 00:00:21.5252514 |
| `Train001_ToStationC_ClearsSignal11_IsAuthorized_AndMoves` | Passed | 00:00:21.5873142 |

### SimulatedTicketSalesIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `CtcReceivesBoundedEstimates_WithoutIncreasingWaitingPassengers` | Passed | 00:00:00.3457102 |

### ThreeLineIntegrationTests

| Test | Outcome | Duration |
|---|---|---|
| `AllThreeLines_ReachCtcFromTheTrackModel_WithLiveStatusForEveryBlock` | Passed | 00:00:03.6487103 |
| `ContinuousThreeLineUpdates_StayCurrent_AndAcknowledgementsAreNotStarved` | Passed | 00:00:06.3515234 |
| `EquipmentAndFaults_OnRedAndGreen_PropagateAsMeasured` | Passed | 00:00:02.6821381 |
| `FirstCtcTrain_Is001_AndItsGreenPlacementDoesNotDisturbBlue` | Passed | 00:00:01.1728511 |
| `GreenAgainstTheDirectionOfTravel_IsRejected` | Passed | 00:00:01.1705219 |
| `GreenSplitIntoTwoTerritories_AllowsMovementInsideEach_AndAcrossTheBoundary` | Passed | 00:00:01.9694447 |
| `InvalidMovementRequests_AreRejected_AndStaleFeedbackWithholdsAuthority` | Passed | 00:00:05.8295865 |
| `LostAndRestoredModules_AreConservative_AndRecoverWithoutRestartingTheOthers` | Passed | 00:00:09.8427727 |
| `Maintenance_CloseAndReopenOnEachLine_IsAcknowledgedAndConfirmed_WithoutCrossTalk` | Passed | 00:00:04.2265625 |
| `Maintenance_OnOccupiedBlocks_StaysPendingUntilClear` | Passed | 00:00:05.7187685 |
| `MovementOnRedAndGreen_IsEvaluatedByThatLinesTerritory_AndTheActualAuthorizationReachesCtc ("Green",["GREEN-63","GREEN-64","GREEN-65","GREEN-66","GREEN-67","GREEN-68"])` | Passed | 00:00:04.7620286 |
| `MovementOnRedAndGreen_IsEvaluatedByThatLinesTerritory_AndTheActualAuthorizationReachesCtc ("Red",["RED-9","RED-8","RED-7","RED-6","RED-5","RED-4"])` | Passed | 00:00:04.7658983 |
| `Occupancy_OnEachLine_PropagatesToTheRightBlockOnly_AndClears` | Passed | 00:00:04.1947720 |
| `OfflineCtc_DoesNotHoldUpTheTrackModelAndTrackController` | Passed | 00:00:07.6293708 |
| `RestartedCtc_ResynchronizesAllLines_AndARepeatedLayoutKeepsLiveState` | Passed | 00:00:01.6915109 |
| `UnknownBlockIds_AreRejected_NeverMapped` | Passed | 00:00:02.2132727 |
