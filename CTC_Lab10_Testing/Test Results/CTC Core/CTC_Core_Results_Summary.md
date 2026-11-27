# CTC Core Test Results (TrainControl.Tests, filter TrainControl.Tests.CTC.)

- TRX file: `CTC_Core_Results.trx`
- Run started: 2026-11-15T21:47:47.2719645-05:00  
- Run finished: 2026-11-15T21:47:48.5847186-05:00
- Overall outcome: **Completed**

| Total | Executed | Passed | Failed | Not executed / skipped |
|---:|---:|---:|---:|---:|
| 412 | 412 | 412 | 0 | 0 |

## Results by test class

| Test class | Results | Passed | Failed | Skipped |
|---|---:|---:|---:|---:|
| CtcAuthorityHandoffTests | 14 | 14 | 0 | 0 |
| CtcBlockStatusFreshnessTests | 8 | 8 | 0 | 0 |
| CtcCloseBlockTests | 8 | 8 | 0 | 0 |
| CtcDispatchTests | 25 | 25 | 0 | 0 |
| CtcDwellTimeTests | 31 | 31 | 0 | 0 |
| CtcGreenLineRoutingTests | 10 | 10 | 0 | 0 |
| CtcMovementRequestTests | 13 | 13 | 0 | 0 |
| CtcPhysicalDispatchTests | 12 | 12 | 0 | 0 |
| CtcReopenBlockTests | 7 | 7 | 0 | 0 |
| CtcRequestAcknowledgementTests | 5 | 5 | 0 | 0 |
| CtcScheduleCsvImportTests | 31 | 31 | 0 | 0 |
| CtcScheduleTests | 25 | 25 | 0 | 0 |
| CtcServiceTests | 21 | 21 | 0 | 0 |
| CtcSharedClockTests | 4 | 4 | 0 | 0 |
| CtcSpeedAndAuthorityTests | 32 | 32 | 0 | 0 |
| CtcStateChangedTests | 6 | 6 | 0 | 0 |
| CtcStationTicketSalesTests | 5 | 5 | 0 | 0 |
| CtcSwitchRequestTests | 8 | 8 | 0 | 0 |
| CtcTrackLayoutSyncTests | 14 | 14 | 0 | 0 |
| CtcTrainIdTests | 48 | 48 | 0 | 0 |
| CtcTrainLocationTests | 20 | 20 | 0 | 0 |
| CtcTrainPlanUpdateTests | 31 | 31 | 0 | 0 |
| CtcUiMarkupTests | 12 | 12 | 0 | 0 |
| CtcYardEntryStartTests | 22 | 22 | 0 | 0 |

## Every test result

Data-driven tests (`[DataRow]`) appear once per data row, so the result count can exceed the number of test methods.

### CtcAuthorityHandoffTests

| Test | Outcome | Duration |
|---|---|---|
| `DispatcherReplan_CancelsThePreparedSuccessor_AndNeverAdoptsIt` | Passed | 00:00:00.1492305 |
| `EnteringTheNextBlock_AdoptsThePreparedSuccessor_WithoutCancelAndReissue` | Passed | 00:00:00.1238692 |
| `FailedCleanupCancellation_IsRetriedOnTheNextPass` | Passed | 00:00:00.1235399 |
| `FinalDestination_TerminatesTheRequestAndItsSuccessor` | Passed | 00:00:00.1281789 |
| `FixedEndPoint_ShrinksByEachBlock_AndIsNeverExtended` | Passed | 00:00:00.1229967 |
| `LateRenewalReceipt_EndsOldRequestWithoutCancellingItsSuccessor` | Passed | 00:00:00.1229718 |
| `LostPreparationAcknowledgement_DoesNotPreventAdoption` | Passed | 00:00:00.1225967 |
| `NoSuccessor_WithoutAGrantReachingTheNextBlock` | Passed | 00:00:00.1184919 |
| `OccupiedNextBlockWithoutAPromotionReport_GetsANewOrdinaryRequest` | Passed | 00:00:00.1225383 |
| `RejectedSuccessor_IsNotRenewedOrAdopted` | Passed | 00:00:00.1232971 |
| `RepeatedOccupancyReports_DoNotDuplicateTheHandoff` | Passed | 00:00:00.1230950 |
| `RevokedGrant_WithdrawsThePreparedSuccessor_AndTheTransitionFallsBackToANewRequest` | Passed | 00:00:00.1228081 |
| `StagedSuccessor_IsRenewedUnchanged_UnderTheWatchdog` | Passed | 00:00:00.1209933 |
| `Successor_IsPreparedBehindAGrant_WithTheSameEndPoint_AndIsNotAGrant` | Passed | 00:00:00.1226018 |

### CtcBlockStatusFreshnessTests

| Test | Outcome | Duration |
|---|---|---|
| `FreshReportAfterStale_RestoresTheBlock` | Passed | 00:00:00.0006387 |
| `LateReport_CannotMoveATrainBackward` | Passed | 00:00:00.0004776 |
| `LateReport_OlderThanTheAppliedOne_IsIgnored` | Passed | 00:00:00.0314291 |
| `LiveStatusNotRefreshed_GoesStaleAndUnsafe` | Passed | 00:00:00.0312819 |
| `NewerReport_IsApplied` | Passed | 00:00:00.0317317 |
| `NonPeriodicStatus_FromTheTestUi_NeverGoesStale` | Passed | 00:00:00.0003211 |
| `RepeatedIdenticalReport_RaisesNoChange` | Passed | 00:00:00.0314669 |
| `ReportedEquipment_IsWhatCtcShows_RequestsNeverChangeIt` | Passed | 00:00:00.0313099 |

### CtcCloseBlockTests

| Test | Outcome | Duration |
|---|---|---|
| `CloseBlockAsync_BlankBlockId_ThrowsAndSendsNothing ("   ")` | Passed | 00:00:00.0042892 |
| `CloseBlockAsync_BlankBlockId_ThrowsAndSendsNothing ("")` | Passed | 00:00:00.0049513 |
| `CloseBlockAsync_NullBlockId_Throws` | Passed | 00:00:00.0018737 |
| `CloseBlockAsync_OnSuccess_DoesNotChangeConfirmedState` | Passed | 00:00:00.0053426 |
| `CloseBlockAsync_OnSuccess_RecordsRequestedStateClosed` | Passed | 00:00:00.0054816 |
| `CloseBlockAsync_SendsOneClosedMaintenanceRequestForBlock` | Passed | 00:00:00.0054193 |
| `CloseBlockAsync_UnknownBlock_ThrowsAndSendsNothing` | Passed | 00:00:00.0091755 |
| `CloseBlockAsync_WhenSendFails_PropagatesAndLeavesBlockOpen` | Passed | 00:00:00.0019354 |

### CtcDispatchTests

| Test | Outcome | Duration |
|---|---|---|
| `BeforeDeparture_NothingDispatched` | Passed | 00:00:00.0073585 |
| `ClockJump_DispatchesAllDueTrainsInDepartureOrder` | Passed | 00:00:00.0044241 |
| `ClockMovingBackward_DoesNotUndoDispatch` | Passed | 00:00:00.0016818 |
| `Dispatch_BlockOnOtherBranch_DoesNotLimitAuthority` | Passed | 00:00:00.0014003 |
| `Dispatch_MaintenanceClosedRouteBlock_LimitsAuthority` | Passed | 00:00:00.0016699 |
| `Dispatch_NoStatusYet_KeepsTrainQueued` | Passed | 00:00:00.0031693 |
| `Dispatch_OccupiedRouteBlock_LimitsAuthority` | Passed | 00:00:00.0140215 |
| `Dispatch_RaisesSystemTimeThenTrainDispatched_ThenItsDispatchIsSent` | Passed | 00:00:00.0054337 |
| `Dispatch_SparseSchedule_UsesWholeRoutedPath` | Passed | 00:00:00.0288001 |
| `Dispatch_StoresSuggestedSpeedAndAuthority` | Passed | 00:00:00.0247464 |
| `Dispatch_UnknownRouteBlock_LimitsAuthority` | Passed | 00:00:00.0016376 |
| `Dispatch_UnsafeStartBlock_KeepsTrainQueuedWithoutSending (Occupied)` | Passed | 00:00:00.0044655 |
| `Dispatch_UnsafeStartBlock_KeepsTrainQueuedWithoutSending (Unknown)` | Passed | 00:00:00.0043412 |
| `ExactDeparture_ReleasesTrainAwaitingPlacement_SendingOnlyItsPhysicalDispatch` | Passed | 00:00:00.0179365 |
| `FailedRequestSend_IsRecordedAndRetriedWithTheSameRequestId` | Passed | 00:00:00.0044848 |
| `FutureTrain_StaysQueued` | Passed | 00:00:00.0034485 |
| `LateDispatch_UsesPermittedMaximumAndWarns` | Passed | 00:00:00.0045318 |
| `LaterTicks_DoNotDispatchAgain` | Passed | 00:00:00.0067131 |
| `OnTimeDispatch_HasNoWarning` | Passed | 00:00:00.0016413 |
| `OverlappingSynchronization_SendsTheRequestOnlyOnce` | Passed | 00:00:00.0261881 |
| `PlacedTrain_FirstRequestCarriesCompleteRouteContext` | Passed | 00:00:00.0336901 |
| `QueueSchedule_DoesNotRequeueDispatchedTrain` | Passed | 00:00:00.0027498 |
| `Release_NeverSendsTheUnreceivedReleaseRequest` | Passed | 00:00:00.0285257 |
| `SetSystemTimeAsync_StoresTime` | Passed | 00:00:00.0037220 |
| `UnsafeStartForOneTrain_DoesNotStopOtherDueTrains` | Passed | 00:00:00.0019519 |

### CtcDwellTimeTests

| Test | Outcome | Duration |
|---|---|---|
| `ActivePlan_ChangingDestination_UsesNewBlockDefaultDwell` | Passed | 00:00:00.0250508 |
| `ActivePlan_NegativeDwell_IsRejectedAndNothingChanges` | Passed | 00:00:00.0048377 |
| `ActivePlan_OverrideStationDwell_IsStored` | Passed | 00:00:00.0080859 |
| `ActivePlan_SameDestination_KeepsManualDwell` | Passed | 00:00:00.0076697 |
| `ArrivingAtStationStop_DwellsThenDepartsWithSpeedFromDeparture` | Passed | 00:00:00.0067515 |
| `AvailableTravelTime_IsNextArrivalMinusPreviousDeparture` | Passed | 00:00:00.0008116 |
| `Convert_BlankDwell_UsesBlockDefault` | Passed | 00:00:00.0476955 |
| `Convert_NegativeDwell_IsRejected` | Passed | 00:00:00.0218472 |
| `CsvImport_DwellColumn_AppliesToTimedTrainsAndBlankKeepsDefault` | Passed | 00:00:00.0360813 |
| `CsvImport_NegativeDwell_IsRejected` | Passed | 00:00:00.0208859 |
| `CsvImport_WithoutDwellColumn_StillWorksWithDefaults` | Passed | 00:00:00.0358486 |
| `DefaultDwell_ComesFromStationName_NotBlockNumber` | Passed | 00:00:00.0019969 |
| `DefaultDwell_RegularBlock_IsZero` | Passed | 00:00:00.0173766 |
| `DefaultDwell_StationBlock_Is45Seconds` | Passed | 00:00:00.0179651 |
| `DepartureSendFailure_StaysReadyAndRetries` | Passed | 00:00:00.0058063 |
| `DwellChange_AtLaterStop_AffectsOnlyTheFollowingMovement` | Passed | 00:00:00.0015492 |
| `DwellChange_RecalculatesNextMovementSpeed` | Passed | 00:00:00.0035027 |
| `DwellChange_UpdatesPlanWithoutRouteAuthorityOrResend` | Passed | 00:00:00.0091114 |
| `DwellExtendedWhileDwelling_DelaysDeparture` | Passed | 00:00:00.0063725 |
| `DwellPastNextArrival_IsRejectedAndPlanUnchanged` | Passed | 00:00:00.0060808 |
| `Feasibility_DwellLeavesTooLittleTime_IsRejected` | Passed | 00:00:00.0025220 |
| `FinalStop_DwellsThenCompletes` | Passed | 00:00:00.0039326 |
| `PlannedSpeed_NextMovement_UsesDepartureNotArrival` | Passed | 00:00:00.0024792 |
| `ScheduleBuilder_ChangingDestination_ResetsDwellToNewBlockDefault` | Passed | 00:00:00.0165896 |
| `ScheduleBuilder_NegativeDwell_IsRejected` | Passed | 00:00:00.0150967 |
| `ScheduleBuilder_OverrideStationDwell_IsKeptAndConverted` | Passed | 00:00:00.0458450 |
| `ScheduleBuilder_RegularBlockDwell_CanBeAssigned` | Passed | 00:00:00.0453348 |
| `ScheduleBuilder_SelectingStationDestination_FillsDefaultDwell` | Passed | 00:00:00.0184030 |
| `Schedule_DwellEndingExactlyAtNextArrival_IsRejected` | Passed | 00:00:00.0052845 |
| `Schedule_DwellPastNextArrival_IsRejected` | Passed | 00:00:00.0055661 |
| `ZeroDwellStop_IsArrivedAndProceedsOnNextTimeUpdate` | Passed | 00:00:00.0048135 |

### CtcGreenLineRoutingTests

| Test | Outcome | Duration |
|---|---|---|
| `BlueAndRedRoutes_AreUnchanged` | Passed | 00:00:00.1471001 |
| `DispatcherReplan_ContinuesInTheTrainsDirectionOfTravel` | Passed | 00:00:00.1419717 |
| `NextSegment_WaitsWhileSwitch85sZoneIsBlocked_AndContinuesWhenItClears` | Passed | 00:00:00.1905020 |
| `Requests_AreBoundedSegments_AndTheNextSegmentIsRequestedOnceTheTrainLeavesSwitch85sZone` | Passed | 00:00:00.1852185 |
| `RouteGeometry_DescribesRoutesGivenAnotherWay` | Passed | 00:00:00.1393456 |
| `ScheduleBuilder_YardToEdgebrook_BuildsTheDirectedLoopRoute` | Passed | 00:00:00.1469361 |
| `TimedIntermediateWaypoints_StillSelectTheRoute_AndOutOfOrderTimesAreRefused` | Passed | 00:00:00.1455943 |
| `Tracking_FollowsRouteOccurrences_NotBlockIds_AroundTheRepeatedN` | Passed | 00:00:00.2033269 |
| `YardToEdgebrookRoute_EveryStepIsConnectedOneWayCorrectAndPassesSwitchesStemToLeg` | Passed | 00:00:00.1660203 |
| `YardToEdgebrook_IsCoveredByTwoSegments_SplitWhereSwitch85MustChange` | Passed | 00:00:00.1934469 |

### CtcMovementRequestTests

| Test | Outcome | Duration |
|---|---|---|
| `AuthorityEnd_IsFixed_NeitherRenewalNorAdvanceExtendsIt` | Passed | 00:00:00.0018060 |
| `AuthorizationReport_AppliesOnlyToTheRequestItNames` | Passed | 00:00:00.0025887 |
| `CompletedPlan_CancelsTheRequest` | Passed | 00:00:00.0011092 |
| `EnteringNextBlock_CancelsOldRequestThenIssuesNewOneWithFullContext` | Passed | 00:00:00.0038823 |
| `EveryActiveRequest_CarriesCompleteRouteContext` | Passed | 00:00:00.0045632 |
| `HazardAhead_ShortensTheRequest_AndClearingRestoresOnlyUpToTheOriginalEnd` | Passed | 00:00:00.0019681 |
| `RejectedRequest_IsNeverReportedAsAuthorized_AndIsNotRenewed` | Passed | 00:00:00.0029644 |
| `Renewal_KeepsIdentityAndEveryLimit_OnlyWhenDue` | Passed | 00:00:00.0013190 |
| `Renewal_RunsOnWallTime_IndependentOfThePausedSimulation` | Passed | 00:00:00.0012537 |
| `RepeatedOrOutOfOrderStatuses_NeverDuplicateMovement` | Passed | 00:00:00.0021022 |
| `StaleOrRepeatedAcknowledgements_AreIgnored` | Passed | 00:00:00.0030787 |
| `TrainAwaitingPlacement_HoldsNoRequest` | Passed | 00:00:00.0009658 |
| `TrainsOwnBlockClosed_CancelsAndHolds` | Passed | 00:00:00.0012000 |

### CtcPhysicalDispatchTests

| Test | Outcome | Duration |
|---|---|---|
| `ABlockLastSeenClear_ThatComesBackOccupiedAfterAnOutage_IsStillAnEntry` | Passed | 00:00:00.0013315 |
| `ABlockThatWasOccupiedAndOnlyWentUnknown_IsNotANewEntry` | Passed | 00:00:00.0020378 |
| `ProlongedOverlap_RepeatedOccupiedSnapshotsMoveTheTrainOnlyOnce` | Passed | 00:00:00.0012173 |
| `Release_SendsOnePhysicalDispatch_AndNothingElse` | Passed | 00:00:00.0030241 |
| `RepeatedClockTicks_NeverDuplicateTheTrainOrItsDispatch_AndRetriesKeepTheRequestId` | Passed | 00:00:00.0029025 |
| `ReplanAfterPlacement_SendsARouteUpdateFromTheTrainsCurrentBlock` | Passed | 00:00:00.0026994 |
| `ReplanBeforePlacement_SendsANewDispatchForTheNewRoute` | Passed | 00:00:00.0014084 |
| `RetryableRejection_IsRetried_ButAPermanentOneIsNot` | Passed | 00:00:00.0022535 |
| `Stages_AreRecordedButNeverPlaceTheTrain_OnlyStartBlockOccupancyDoes` | Passed | 00:00:00.0066538 |
| `StaleOrUnknownStatuses_AreIgnored` | Passed | 00:00:00.0021737 |
| `TrackControllerUnavailable_TheDispatchIsKeptAndRetried_NotLost` | Passed | 00:00:00.0038254 |
| `TwoTrains_AreDispatchedIndependently` | Passed | 00:00:00.0057375 |

### CtcReopenBlockTests

| Test | Outcome | Duration |
|---|---|---|
| `ApplyBlockStatus_MaintenanceClosed_UpdatesConfirmedStateOnly` | Passed | 00:00:00.0042723 |
| `ApplyBlockStatus_MaintenanceOpen_UpdatesConfirmedStateOnly` | Passed | 00:00:00.0051630 |
| `ReopenBlockAsync_OnSuccess_RaisesMaintenanceRequestChange` | Passed | 00:00:00.0029698 |
| `ReopenBlockAsync_OnSuccess_RecordsRequestedOpenButStaysConfirmedClosed` | Passed | 00:00:00.0051452 |
| `ReopenBlockAsync_SendsOneOpenMaintenanceRequestForBlock` | Passed | 00:00:00.0051737 |
| `ReopenBlockAsync_UnknownBlock_ThrowsAndSendsNothing` | Passed | 00:00:00.0023382 |
| `ReopenBlockAsync_WhenSendFails_PropagatesAndLeavesStatesUnchanged` | Passed | 00:00:00.0030475 |

### CtcRequestAcknowledgementTests

| Test | Outcome | Duration |
|---|---|---|
| `AcceptedMaintenanceRequest_StaysPendingUntilConfirmed` | Passed | 00:00:00.0010487 |
| `MaintenanceRequests_CarryARequestIdThatIsRemembered` | Passed | 00:00:00.0019640 |
| `RejectedMaintenanceRequest_IsWithdrawnSoTheDispatcherCanActAgain` | Passed | 00:00:00.0033832 |
| `StaleMaintenanceAcknowledgement_IsIgnored` | Passed | 00:00:00.0010033 |
| `SwitchAcknowledgement_ReportsTheReasonButNeverMovesTheDisplayedSwitch` | Passed | 00:00:00.0023507 |

### CtcScheduleCsvImportTests

| Test | Outcome | Duration |
|---|---|---|
| `Import_BlankLines_AreIgnored` | Passed | 00:00:00.0008768 |
| `Import_ByteOrderMarkAndWhitespace_AreIgnored` | Passed | 00:00:00.0005181 |
| `Import_DoesNotChangeCtcState` | Passed | 00:00:00.0007647 |
| `Import_DuplicateBlock_Fails` | Passed | 00:00:00.0003197 |
| `Import_EarlierTrainIdsExist_ContinuesNumbering` | Passed | 00:00:00.0033012 |
| `Import_EmptyFile_Fails` | Passed | 00:00:00.0101105 |
| `Import_ImportedTrainsQueueWithSupportedIds` | Passed | 00:00:00.0037498 |
| `Import_InvalidBlockNumber_Fails` | Passed | 00:00:00.0004847 |
| `Import_InvalidTimeText_IsLeftForConverter` | Passed | 00:00:00.0006395 |
| `Import_KeepsTrackDataFromLayout` | Passed | 00:00:00.0022050 |
| `Import_LineNameVariants_Accepted (" blue line ")` | Passed | 00:00:00.0005150 |
| `Import_LineNameVariants_Accepted ("BLUE")` | Passed | 00:00:00.0005894 |
| `Import_LineNameVariants_Accepted ("Blue Line")` | Passed | 00:00:00.0004430 |
| `Import_LineNameVariants_Accepted ("Blue")` | Passed | 00:00:00.0005139 |
| `Import_MissingRequiredHeader_Fails ("Blue,A,1,12:00:00
")` | Passed | 00:00:00.0101124 |
| `Import_MissingRequiredHeader_Fails ("Line,Block Number,Section,Train 1
Blue,1,A,12:00:00
")` | Passed | 00:00:00.0100393 |
| `Import_MissingRequiredHeader_Fails ("Section,Block Number,Train 1
A,1,12:00:00
")` | Passed | 00:00:00.0095707 |
| `Import_MoreTrainColumnsThanFreeIds_FailsWithSameMessageAsBuilder` | Passed | 00:00:00.0037765 |
| `Import_NoTrainColumns_Fails` | Passed | 00:00:00.0105532 |
| `Import_QuotedFields_AreParsed` | Passed | 00:00:00.0007426 |
| `Import_SampleConvertsToBranchRoutes` | Passed | 00:00:00.0015331 |
| `Import_SectionMatchesIgnoringCase` | Passed | 00:00:00.0011584 |
| `Import_SparseSample_FillsOnlyListedBlocks` | Passed | 00:00:00.0029557 |
| `Import_TooManyTrainsForRemainingIds_Fails` | Passed | 00:00:00.0005021 |
| `Import_TrainIdsComeFromFactoryNotHeaders` | Passed | 00:00:00.0011046 |
| `Import_TrainIdsUsedOnAnotherLine_AreSkipped` | Passed | 00:00:00.0033801 |
| `Import_UnclosedQuote_Fails` | Passed | 00:00:00.0006311 |
| `Import_UnknownBlock_Fails` | Passed | 00:00:00.0004231 |
| `Import_UnsupportedAvailableIds_AreRejected` | Passed | 00:00:00.0030881 |
| `Import_WrongColumnCount_Fails` | Passed | 00:00:00.0004396 |
| `Import_WrongLine_Fails` | Passed | 00:00:00.0007799 |

### CtcScheduleTests

| Test | Outcome | Duration |
|---|---|---|
| `Convert_BothBranches_Fails` | Passed | 00:00:00.0006886 |
| `Convert_EqualTimes_Fails` | Passed | 00:00:00.0018361 |
| `Convert_InvalidTimeText_Fails` | Passed | 00:00:00.0003703 |
| `Convert_JumpingBetweenBranches_Fails` | Passed | 00:00:00.0029125 |
| `Convert_MissingStartTime_Fails` | Passed | 00:00:00.0007207 |
| `Convert_OnlyStartTime_Fails` | Passed | 00:00:00.0013991 |
| `Convert_RouteEndsAtLastTimedBlock` | Passed | 00:00:00.0014606 |
| `Convert_SeveralWaypoints_KeepsTheirTimes` | Passed | 00:00:00.0010503 |
| `Convert_SparseTimes_RoutesThroughBlankBlocks` | Passed | 00:00:00.0021003 |
| `Convert_StartBlockTime_BecomesDepartureTime` | Passed | 00:00:00.0058588 |
| `Convert_TimeBeforeDeparture_Fails` | Passed | 00:00:00.0021450 |
| `Convert_TimeOnEveryRouteBlock_BecomesTimedRoute` | Passed | 00:00:00.0065733 |
| `Convert_TimedBlockOnBranch_SelectsThatBranch` | Passed | 00:00:00.0014520 |
| `Convert_TimesOutOfTravelOrder_Fails` | Passed | 00:00:00.0010165 |
| `Create_StartsAtTheLayoutsYardEntry_NotTheLowestBlock_AndCopiesTrackData` | Passed | 00:00:00.0027377 |
| `Create_ThreeTrains_ProducesThreeTrainColumns` | Passed | 00:00:00.0024052 |
| `QueueSchedule_BlockNotOnLine_Throws` | Passed | 00:00:00.0009158 |
| `QueueSchedule_CreatesOneQueueEntryPerTrain` | Passed | 00:00:00.0013347 |
| `QueueSchedule_InvalidTrain_ChangesNothing` | Passed | 00:00:00.0016878 |
| `QueueSchedule_RaisesScheduleAndDispatchQueueChanges` | Passed | 00:00:00.0015298 |
| `QueueSchedule_ReplacesPreviousScheduleForLine` | Passed | 00:00:00.0007369 |
| `QueueSchedule_SingleBlockRoute_Throws` | Passed | 00:00:00.0007053 |
| `QueueSchedule_SortsQueueByDepartureTime` | Passed | 00:00:00.0006584 |
| `QueueSchedule_UnconnectedConsecutiveBlocks_Throws` | Passed | 00:00:00.0009182 |
| `QueueSchedule_UntimedLastBlock_Throws` | Passed | 00:00:00.0014896 |

### CtcServiceTests

| Test | Outcome | Duration |
|---|---|---|
| `ApplyBlockStatus_AcceptsEverySignalState (Green)` | Passed | 00:00:00.0021848 |
| `ApplyBlockStatus_AcceptsEverySignalState (Red)` | Passed | 00:00:00.0021448 |
| `ApplyBlockStatus_AcceptsEverySignalState (SuperGreen)` | Passed | 00:00:00.0020592 |
| `ApplyBlockStatus_AcceptsEverySignalState (Yellow)` | Passed | 00:00:00.0020448 |
| `ApplyBlockStatus_UnknownBlock_Throws` | Passed | 00:00:00.0006451 |
| `ApplyBlockStatus_UpdatesMatchingBlock` | Passed | 00:00:00.0035118 |
| `ApplyTicketSales_UpdatesCorrectLine` | Passed | 00:00:00.0057122 |
| `ApplyTrackLayout_CreatesLinesAndBlocks` | Passed | 00:00:00.0012031 |
| `ApplyTrackLayout_ReplacesPreviousLayout` | Passed | 00:00:00.0035229 |
| `CreateMaintenanceRequest_ReturnsMessageWithoutChangingState` | Passed | 00:00:00.0006665 |
| `CreateMovementRequest_BlankTrainId_Throws` | Passed | 00:00:00.0005359 |
| `CreateMovementRequest_ReturnsReleaseTrainMessage` | Passed | 00:00:00.0020138 |
| `CreateSwitchPositionRequest_BlockWithoutSwitch_Throws` | Passed | 00:00:00.0010315 |
| `CreateSwitchPositionRequest_ReturnsMessage` | Passed | 00:00:00.0006363 |
| `NewService_StartsWithEmptyState` | Passed | 00:00:00.0005817 |
| `SetSystemTimeAsync_UpdatesStateWithoutTimer` | Passed | 00:00:00.0019298 |
| `SignalState_DisplayName (Green,"Green")` | Passed | 00:00:00.0001695 |
| `SignalState_DisplayName (Red,"Red")` | Passed | 00:00:00.0007751 |
| `SignalState_DisplayName (SuperGreen,"Super Green")` | Passed | 00:00:00.0000055 |
| `SignalState_DisplayName (Yellow,"Yellow")` | Passed | 00:00:00.0008440 |
| `SuperGreenBlockStatus_SurvivesSerialization` | Passed | 00:00:00.1006621 |

### CtcSharedClockTests

| Test | Outcome | Duration |
|---|---|---|
| `AcceleratedClock_DispatchesAtFirstUpdateAtOrPastDeparture` | Passed | 00:00:00.0708688 |
| `ClockSetBackward_DoesNotUndispatch` | Passed | 00:00:00.0704246 |
| `DwellCompletes_WhenAuthoritativeTimeReachesReadyTime` | Passed | 00:00:00.0709387 |
| `PausedClock_NeverReachesDeparture_SoNothingIsDispatched` | Passed | 00:00:00.0750971 |

### CtcSpeedAndAuthorityTests

| Test | Outcome | Duration |
|---|---|---|
| `Authority_BlockWithNoReport_IsUnsafe` | Passed | 00:00:00.0003090 |
| `Authority_ConfirmedClosedBlock_StopsAtPrecedingBoundary` | Passed | 00:00:00.0002855 |
| `Authority_MaintenanceClosedBlock_StopsAtPrecedingBoundary` | Passed | 00:00:00.0019774 |
| `Authority_NothingAhead_IsWholeRoute` | Passed | 00:00:00.0020153 |
| `Authority_OccupiedBlock_StopsAtPrecedingBoundary` | Passed | 00:00:00.0019954 |
| `Authority_StaleStatus_IsTreatedAsUnsafe` | Passed | 00:00:00.0002230 |
| `Authority_UnknownOccupancy_IsTreatedAsUnsafe` | Passed | 00:00:00.0009587 |
| `Authority_UnknownStartBlock_IsZero` | Passed | 00:00:00.0002364 |
| `Authority_UnsafeStartBlock_IsZero` | Passed | 00:00:00.0017863 |
| `Close requested, not confirmed` | Passed | 00:00:00.0010779 |
| `Confirmed closed` | Passed | 00:00:00.0001781 |
| `InitialSpeed_FourSecondBlueSegmentAtDeparture_Is12Point5MetersPerSecond` | Passed | 00:00:00.0009501 |
| `InitialSpeed_PastNextBlockTime_IsPermittedMaximumAndLate` | Passed | 00:00:00.0002997 |
| `InitialSpeed_ReleasedAfterDeparture_UsesRemainingTime` | Passed | 00:00:00.0008444 |
| `InitialSpeed_RequiredAboveLimit_IsCappedAtPermittedMaximum` | Passed | 00:00:00.0003395 |
| `InitialSpeed_TargetsNextTimedBlock` | Passed | 00:00:00.0009265 |
| `IsUnsafe_ConfirmedAndRequestedOpen_IsSafeUnlessOccupied` | Passed | 00:00:00.0001555 |
| `MaxPermittedSpeed_BlueLine_IsBlockLimit` | Passed | 00:00:00.0019919 |
| `MaxPermittedSpeed_FastTrack_IsVehicleMaximum` | Passed | 00:00:00.0024290 |
| `MaxPermittedSpeed_OverSpan_IsLowestLimitInSpan` | Passed | 00:00:00.0005393 |
| `MaxPermittedSpeed_UsesLowerOfCurrentAndNextBlockLimits` | Passed | 00:00:00.0013269 |
| `QueueSchedule_BlockWithoutSpeedLimit_IsRejected` | Passed | 00:00:00.0007677 |
| `QueueSchedule_ExceedingVehicleMaximumOnFastTrack_IsRejected` | Passed | 00:00:00.0007404 |
| `QueueSchedule_FourSecondsPerBlueBlock_IsAccepted` | Passed | 00:00:00.0006417 |
| `QueueSchedule_NonIncreasingTimes_IsRejected` | Passed | 00:00:00.0006589 |
| `QueueSchedule_OneTooFastSegment_NamesThatSegment` | Passed | 00:00:00.0012140 |
| `QueueSchedule_SparseFeasibleSpan_IsAccepted` | Passed | 00:00:00.0011660 |
| `QueueSchedule_SparseSpanTooFast_IsRejectedForWholeSpan` | Passed | 00:00:00.0005659 |
| `QueueSchedule_ThreeSecondsPerBlueBlock_IsRejected` | Passed | 00:00:00.0010156 |
| `QueueSchedule_WithinVehicleMaximumOnFastTrack_IsAccepted` | Passed | 00:00:00.0003940 |
| `Reopen requested, still confirmed closed` | Passed | 00:00:00.0003191 |
| `UpdatedAuthority_TrainsOwnBlockUnknown_StillCountsButBlockAheadUnknownStops` | Passed | 00:00:00.0004818 |

### CtcStateChangedTests

| Test | Outcome | Duration |
|---|---|---|
| `ApplyBlockStatus_RaisesBlockStatusChangeForBlock` | Passed | 00:00:00.0011521 |
| `ApplyBlockStatus_UnknownBlock_RaisesNothing` | Passed | 00:00:00.0012424 |
| `ApplyTrackLayout_RaisesTrackLayoutChange` | Passed | 00:00:00.0011684 |
| `CloseBlockAsync_OnSuccess_RaisesMaintenanceRequestChange` | Passed | 00:00:00.0009073 |
| `CloseBlockAsync_WhenSendFails_RaisesNothing` | Passed | 00:00:00.0010533 |
| `SetSystemTimeAsync_RaisesSystemTimeChange` | Passed | 00:00:00.0008772 |

### CtcStationTicketSalesTests

| Test | Outcome | Duration |
|---|---|---|
| `InvalidSnapshots_AreRejectedWithoutChangingState_AndUnknownStationsAreIgnored` | Passed | 00:00:00.0056647 |
| `LineLevelMessage_StillSetsTheTotal` | Passed | 00:00:00.0056548 |
| `ResetOperations_ClearsStationSales` | Passed | 00:00:00.0051675 |
| `Sales_UpdateTheCorrectLineAndStations_AndReplaceStaleValues` | Passed | 00:00:00.0057419 |
| `Stations_AreListedOncePerPhysicalStation_WithZeroBeforeAnySales` | Passed | 00:00:00.0010321 |

### CtcSwitchRequestTests

| Test | Outcome | Duration |
|---|---|---|
| `SetSwitchPositionAsync_BlockWithoutSwitch_ThrowsAndSendsNothing` | Passed | 00:00:00.0009364 |
| `SetSwitchPositionAsync_OnSuccess_LeavesReportedSwitchUnchanged` | Passed | 00:00:00.0011577 |
| `SetSwitchPositionAsync_ReportedStatusAfterRequest_UpdatesSwitch` | Passed | 00:00:00.0011827 |
| `SetSwitchPositionAsync_SendsOneRequestForBlock (Normal,Reverse)` | Passed | 00:00:00.0012490 |
| `SetSwitchPositionAsync_SendsOneRequestForBlock (Reverse,Normal)` | Passed | 00:00:00.0012409 |
| `SetSwitchPositionAsync_UnknownBlock_ThrowsAndSendsNothing` | Passed | 00:00:00.0013100 |
| `SetSwitchPositionAsync_UnknownPosition_ThrowsAndSendsNothing` | Passed | 00:00:00.0011334 |
| `SetSwitchPositionAsync_WhenSendFails_PropagatesAndLeavesSwitchUnchanged` | Passed | 00:00:00.0013464 |

### CtcTrackLayoutSyncTests

| Test | Outcome | Duration |
|---|---|---|
| `AttributeOnlyChange_UpdatesInPlaceAndKeepsStatus` | Passed | 00:00:00.0021434 |
| `BlankBlockId_IsRejected` | Passed | 00:00:00.0006421 |
| `BlockIdSharedWithALineCtcKeeps_RejectsTheWholeLayout` | Passed | 00:00:00.0019000 |
| `DuplicateBlockIdAcrossLines_RejectsTheWholeLayout` | Passed | 00:00:00.0009129 |
| `DuplicateLineId_RejectsTheWholeLayout` | Passed | 00:00:00.0009783 |
| `EquivalentRepeatedLayout_ChangesNothing` | Passed | 00:00:00.0033238 |
| `EquivalentRepeatedLayout_KeepsReleasedTrainsAndTheirTracking` | Passed | 00:00:00.0012968 |
| `IncompatibleRevision_NoReleasedTrains_RebuildsLineAndDropsSchedulesThatNoLongerFit` | Passed | 00:00:00.0032859 |
| `IncompatibleRevision_WithReleasedTrain_IsRefusedForThatLine` | Passed | 00:00:00.0018964 |
| `LineMissingFromLayout_IsRemovedWithItsSchedule` | Passed | 00:00:00.0006489 |
| `ProductionLayout_LiveStatusResolvesToThatExactBlock` | Passed | 00:00:00.0421895 |
| `ProductionLayout_ScheduleRoutesAndRequestsUseTheSameIds` | Passed | 00:00:00.0310315 |
| `ProductionTrackModelLayout_LoadsWithItsOwnIdsAndDisplayFields` | Passed | 00:00:00.0414484 |
| `UpdatingOneLine_LeavesOtherLinesUntouched` | Passed | 00:00:00.0021549 |

### CtcTrainIdTests

| Test | Outcome | Duration |
|---|---|---|
| `Allocate_AllTenTrains_Succeeds_AndAnEleventhFails` | Passed | 00:00:00.0035459 |
| `Allocate_CountsDispatchedTrains` | Passed | 00:00:00.0031582 |
| `Allocate_CountsQueueEntriesOnTheirOwn` | Passed | 00:00:00.0005218 |
| `Allocate_EmptySystem_StartsAt001` | Passed | 00:00:00.0004281 |
| `Allocate_ExistingIdsAreNotRenumbered` | Passed | 00:00:00.0006210 |
| `Allocate_FollowsQueuedTrains` | Passed | 00:00:00.0098110 |
| `Allocate_IdsStayUniqueWhenSwitchingLines` | Passed | 00:00:00.0017131 |
| `Allocate_MoreThanRemaining_FailsWithCount` | Passed | 00:00:00.0015146 |
| `Allocate_ReusesOnlyIdsNoLongerKnown` | Passed | 00:00:00.0007137 |
| `Allocate_SeveralTrains_AreSequential` | Passed | 00:00:00.0002432 |
| `Create_DefaultsToTrain001` | Passed | 00:00:00.0003743 |
| `Create_FromTrain000_IsRejected` | Passed | 00:00:00.0011819 |
| `Create_PastLastSupportedId_FailsCleanly` | Passed | 00:00:00.0022085 |
| `Create_WithAllocatedIds_UsesThem` | Passed | 00:00:00.0004096 |
| `Create_WithRepeatedId_IsRejected` | Passed | 00:00:00.0007529 |
| `Create_WithUnsupportedId_IsRejected ("000")` | Passed | 00:00:00.0006917 |
| `Create_WithUnsupportedId_IsRejected ("01")` | Passed | 00:00:00.0003531 |
| `Create_WithUnsupportedId_IsRejected ("011")` | Passed | 00:00:00.0006048 |
| `DisplayName_AddsPrefixToIdOnly` | Passed | 00:00:00.0002785 |
| `Format_AboveMaximum_Throws` | Passed | 00:00:00.0009040 |
| `Format_IsThreeDigits (0,"000")` | Passed | 00:00:00.0003178 |
| `Format_IsThreeDigits (1,"001")` | Passed | 00:00:00.0005661 |
| `Format_IsThreeDigits (10,"010")` | Passed | 00:00:00.0000022 |
| `Format_IsThreeDigits (100,"100")` | Passed | 00:00:00.0000020 |
| `Format_IsThreeDigits (9,"009")` | Passed | 00:00:00.0000087 |
| `Format_IsThreeDigits (99,"099")` | Passed | 00:00:00.0000051 |
| `Format_IsThreeDigits (999,"999")` | Passed | 00:00:00.0000016 |
| `GeneratedTemplate_QueuesWithItsAllocatedIds` | Passed | 00:00:00.0046500 |
| `QueueSchedule_AllTenSupportedIds_AreAccepted` | Passed | 00:00:00.0015646 |
| `QueueSchedule_IdDispatchedOnAnotherLine_IsRejected` | Passed | 00:00:00.0018143 |
| `QueueSchedule_IdScheduledOnAnotherLine_IsRejected` | Passed | 00:00:00.0025053 |
| `QueueSchedule_ReplacingASchedule_FreesItsIdsForTheOtherLine` | Passed | 00:00:00.0041450 |
| `QueueSchedule_SameLineRequeue_KeepsExistingIds` | Passed | 00:00:00.0046312 |
| `QueueSchedule_UnsupportedId_IsRejected_AndNothingIsQueued ("000")` | Passed | 00:00:00.0012415 |
| `QueueSchedule_UnsupportedId_IsRejected_AndNothingIsQueued ("01")` | Passed | 00:00:00.0002036 |
| `QueueSchedule_UnsupportedId_IsRejected_AndNothingIsQueued ("011")` | Passed | 00:00:00.0011057 |
| `QueueSchedule_UnsupportedId_IsRejected_AndNothingIsQueued ("100")` | Passed | 00:00:00.0001592 |
| `QueueSchedule_UnsupportedId_IsRejected_AndNothingIsQueued ("TRAIN-001")` | Passed | 00:00:00.0002979 |
| `SupportedIds_AreExactlyTheTenFleetTrains` | Passed | 00:00:00.0004280 |
| `UnsupportedIds_AreNotSupported ("")` | Passed | 00:00:00.0000097 |
| `UnsupportedIds_AreNotSupported ("000")` | Passed | 00:00:00.0001292 |
| `UnsupportedIds_AreNotSupported ("01")` | Passed | 00:00:00.0000039 |
| `UnsupportedIds_AreNotSupported ("011")` | Passed | 00:00:00.0002405 |
| `UnsupportedIds_AreNotSupported ("1")` | Passed | 00:00:00.0000011 |
| `UnsupportedIds_AreNotSupported ("999")` | Passed | 00:00:00.0000075 |
| `UnsupportedIds_AreNotSupported ("TRAIN-001")` | Passed | 00:00:00.0000011 |
| `UnsupportedIds_AreNotSupported ("Train 001")` | Passed | 00:00:00.0000010 |
| `UnsupportedIds_AreNotSupported (null)` | Passed | 00:00:00.0000062 |

### CtcTrainLocationTests

| Test | Outcome | Duration |
|---|---|---|
| `BlockFurtherAhead_IsNotSkippedTo` | Passed | 00:00:00.0021161 |
| `Dispatch_InitializesCurrentBlockAndActiveRoute` | Passed | 00:00:00.0019004 |
| `FailedRerouteSend_KeepsOldActiveRoute` | Passed | 00:00:00.0020512 |
| `FullSequence_FollowsTheTrainAndNeverLosesIt` | Passed | 00:00:00.0026768 |
| `InferenceDoesNotDependOnSystemTime` | Passed | 00:00:00.0015203 |
| `NewBlockOccupiedBeforeOldClears_Advances` | Passed | 00:00:00.0038850 |
| `NextBlockOccupiedBeforeStartBlockSeen_DoesNotAdvance` | Passed | 00:00:00.0047722 |
| `NextRouteBlockOccupied_AdvancesAndRaisesLocationUpdate` | Passed | 00:00:00.0040060 |
| `OccupancyMatchingTwoTrainsNextBlock_IsAmbiguousAndMovesNeither` | Passed | 00:00:00.0052878 |
| `OccupancyOfAnotherTrainsUnseenStartBlock_IsAmbiguous` | Passed | 00:00:00.0052033 |
| `OccupancyOnAnotherLine_CannotAdvanceTrain` | Passed | 00:00:00.0013193 |
| `OldBlockClearsBeforeNextOccupied_IsTolerated` | Passed | 00:00:00.0037417 |
| `RepeatedOccupiedSnapshots_AdvanceOnlyOnce` | Passed | 00:00:00.0013198 |
| `Reroute_RoutesFromInferredCurrentBlock` | Passed | 00:00:00.0026671 |
| `StartBlockOccupied_DoesNotAdvance` | Passed | 00:00:00.0024099 |
| `SuccessfulReroute_FollowsNewActiveRoute` | Passed | 00:00:00.0017615 |
| `TrailingBlockClears_DoesNotMoveTrainBackOrUnknown` | Passed | 00:00:00.0046569 |
| `TwoTrainsOnDifferentBranches_TrackedIndependently` | Passed | 00:00:00.0048866 |
| `UnknownOccupancy_DoesNotAdvance` | Passed | 00:00:00.0022863 |
| `UnrelatedBlockOccupied_DoesNotMoveTrainOrThrow` | Passed | 00:00:00.0021658 |

### CtcTrainPlanUpdateTests

| Test | Outcome | Duration |
|---|---|---|
| `ClosedBlockOnNewRoute_StopsAuthorityBeforeIt` | Passed | 00:00:00.0016240 |
| `DestinationIsCurrentBlock_FailsCleanly` | Passed | 00:00:00.0014007 |
| `DestinationNotOnLine_FailsCleanly` | Passed | 00:00:00.0135790 |
| `Dispatch_InitialSuggestionUnchanged` | Passed | 00:00:00.0036809 |
| `Dispatch_StoresNextTimedBlockAsActiveTarget` | Passed | 00:00:00.0035349 |
| `EarlierArrival_RaisesSpeedWithinPermittedMaximum` | Passed | 00:00:00.0041531 |
| `FindRoute_BlockNotOnLine_Throws` | Passed | 00:00:00.0014345 |
| `FindRoute_BlueLine_FollowsBranch` | Passed | 00:00:00.0010827 |
| `FindRoute_DoesNotCrossIntoAnotherLine` | Passed | 00:00:00.0006615 |
| `FindRoute_Loop_TakesShortestWayAndTerminates` | Passed | 00:00:00.0039019 |
| `FindRoute_StartIsDestination_IsJustThatBlock` | Passed | 00:00:00.0010908 |
| `ImpossibleArrival_CapsSpeedAtLegalMaximumAndWarns` | Passed | 00:00:00.0039679 |
| `ImpossibleArrival_OnFastTrack_CapsAtVehicleMaximum` | Passed | 00:00:00.0023077 |
| `LaterArrival_SameDestination_LowersSpeedAndSendsOnlyASuggestion` | Passed | 00:00:00.0035452 |
| `NewDestinationAndArrival_BothApplied` | Passed | 00:00:00.0022415 |
| `NewDestination_RoutesFromCurrentBlockAndRecalculates` | Passed | 00:00:00.0021323 |
| `OccupiedBlockOnNewRoute_StopsAuthorityBeforeIt` | Passed | 00:00:00.0013253 |
| `OwnBlockClosedForMaintenance_GivesZeroAuthorityAndWarns` | Passed | 00:00:00.0025099 |
| `OwnBlockReportedOccupied_DoesNotZeroAuthority` | Passed | 00:00:00.0013056 |
| `PassedArrival_SuggestsLegalMaximumAndWarns` | Passed | 00:00:00.0021040 |
| `QueuedButNotDispatchedTrain_FailsCleanly` | Passed | 00:00:00.0011361 |
| `RouteWithoutSpeedLimit_FailsCleanly` | Passed | 00:00:00.0133523 |
| `SendFailure_KeepsOldPlan` | Passed | 00:00:00.0016067 |
| `SpeedToTarget_Achievable_IsDistanceOverRemainingTime` | Passed | 00:00:00.0006466 |
| `SpeedToTarget_ExactlyAtLimit_IsNotCapped` | Passed | 00:00:00.0006284 |
| `SpeedToTarget_SingleBlockRoute_Throws` | Passed | 00:00:00.0007285 |
| `UnknownTrain_FailsCleanly` | Passed | 00:00:00.0014099 |
| `UnreachableDestination_SendsNothingAndKeepsPlan` | Passed | 00:00:00.0018694 |
| `UpdatedAuthority_OwnBlockOccupied_IgnoresOnlyThatBlock` | Passed | 00:00:00.0009084 |
| `UpdatedPlan_DoesNotChangeOriginalSchedule` | Passed | 00:00:00.0026485 |
| `UpdatedPlan_UsesCurrentSystemTime` | Passed | 00:00:00.0036268 |

### CtcUiMarkupTests

| Test | Outcome | Duration |
|---|---|---|
| `ActiveMovementPlan_ShowsAndEditsDwellTime` | Passed | 00:00:00.0053054 |
| `DispatchedTrainsGrid_ShowsInferredCurrentBlock` | Passed | 00:00:00.0026034 |
| `DispatchedTrainsGrid_ShowsSuggestedNotAuthorizedValues` | Passed | 00:00:00.0012657 |
| `DispatchedTrains_EditOnlyDestinationAndArrivalTime` | Passed | 00:00:00.0013606 |
| `ScheduleBuilder_HasClearTemplateButton` | Passed | 00:00:00.0007556 |
| `ScheduleBuilder_HasDwellColumnPerTrain` | Passed | 00:00:00.0399191 |
| `ScheduleBuilder_TrainColumnHeadersSayArrivalTime` | Passed | 00:00:00.0399154 |
| `TestUi_HasNoTrainAuthorizationInput` | Passed | 00:00:00.0187536 |
| `TestUi_OccupancySimulator_SendsNoTrainIdentity` | Passed | 00:00:00.0176642 |
| `TrackLengths_AreShownInFeet` | Passed | 00:00:00.0053075 |
| `TrackSpeedLimits_AreShownInMph` | Passed | 00:00:00.0041590 |
| `TrainGrids_ShowTrainDisplayName` | Passed | 00:00:00.0053966 |

### CtcYardEntryStartTests

| Test | Outcome | Duration |
|---|---|---|
| `ArrivalAndDwellTimes_StillWork_FromASelectedStart` | Passed | 00:00:00.0024751 |
| `ChangedLayout_DropsAQueuedScheduleWhoseStartIsNoLongerAYardEntry` | Passed | 00:00:00.0028610 |
| `ChangedLayout_KeepsAReleasedTrainFromAFormerYardEntry` | Passed | 00:00:00.0017269 |
| `ChangedLayout_RejectsAnObsoleteTemplateSelection_AtQueueTime` | Passed | 00:00:00.0009084 |
| `ChangingTheStart_MovesTheDeparture_FlagsAffectedTimes_AndRevalidatesTheRoute` | Passed | 00:00:00.0048300 |
| `ChangingTheStart_ReportsAReplacedArrival_AndFlagsArrivalsNotAfterTheDeparture` | Passed | 00:00:00.0033075 |
| `ChangingTheStart_ToABlockWithAnArrivalTime_NeedsTheDispatcherToConfirmIt` | Passed | 00:00:00.0045738 |
| `CourseLayout_YardEntries_AreBlue1_Red9_AndGreen63Only` | Passed | 00:00:00.0114576 |
| `CsvImport_AmbiguousStart_RequiresSelection_AndNeverUsesTheFirstTimedBlock` | Passed | 00:00:00.0034567 |
| `CsvImport_OnASingleEntryLine_StartsThere_EvenWhenAnotherBlockIsTimedFirst` | Passed | 00:00:00.0005471 |
| `CsvImport_TakesTheOnlyTimedYardEntryAsTheStart` | Passed | 00:00:00.0019818 |
| `DepartureTime_IsReadFromTheSelectedStart_AndTheRouteBeginsThere` | Passed | 00:00:00.0090248 |
| `DispatchRequest_CarriesTheSelectedStartBlock` | Passed | 00:00:00.0015728 |
| `GreenYardToEdgebrook_IsRoutedInTheDirectionOfTravelAndRoundTheLoop_HoweverItIsTimed` | Passed | 00:00:00.0128940 |
| `MissingYardEntryMetadata_PreventsScheduling_WithAClearReason` | Passed | 00:00:00.0018972 |
| `MultipleYardEntries_AreNotPreselected_AndEachTrainChoosesIndependently` | Passed | 00:00:00.0051932 |
| `NonYardBlock_CannotBeSelected` | Passed | 00:00:00.0039237 |
| `NonYardStart_CannotBeQueued` | Passed | 00:00:00.0013566 |
| `RouteGeometry_FindsNothingWrongWithARouteInTheDirectionOfTravel` | Passed | 00:00:00.0106029 |
| `SingleYardEntry_IsSelectedForEveryTrain` | Passed | 00:00:00.0015481 |
| `StartBlockOnAnotherLine_IsRejected` | Passed | 00:00:00.0023934 |
| `UnselectedStart_IsRejectedByTheConverter` | Passed | 00:00:00.0020590 |
