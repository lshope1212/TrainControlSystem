# CTC WPF Test Results (CTC.Wpf.Tests)

- TRX file: `CTC_WPF_Results.trx`
- Run started: 2026-11-15T21:47:57.7346307-05:00  
- Run finished: 2026-11-15T21:47:59.3239551-05:00
- Overall outcome: **Completed**

| Total | Executed | Passed | Failed | Not executed / skipped |
|---:|---:|---:|---:|---:|
| 48 | 48 | 48 | 0 | 0 |

## Results by test class

| Test class | Results | Passed | Failed | Skipped |
|---|---:|---:|---:|---:|
| CtcTerritoryMapTests | 3 | 3 | 0 | 0 |
| MainWindowViewModelTerritoryTests | 9 | 9 | 0 | 0 |
| MainWindowViewModelTicketSalesTests | 1 | 1 | 0 | 0 |
| SampleTrackLayoutTests | 10 | 10 | 0 | 0 |
| ScheduleBuilderStartBlockTests | 6 | 6 | 0 | 0 |
| SimulationClockViewModelTests | 5 | 5 | 0 | 0 |
| TerritoryLayoutEngineTests | 14 | 14 | 0 | 0 |

## Every test result

Data-driven tests (`[DataRow]`) appear once per data row, so the result count can exceed the number of test methods.

### CtcTerritoryMapTests

| Test | Outcome | Duration |
|---|---|---|
| `ChangingTheBlockCollection_RecomputesTheLayout` | Passed | 00:00:00.0032876 |
| `ClickingOnABlocksTrack_HitsThatBlock` | Passed | 00:00:00.3410324 |
| `Zoom_IsClampedToTheMaximum` | Passed | 00:00:00.0015650 |

### MainWindowViewModelTerritoryTests

| Test | Outcome | Duration |
|---|---|---|
| `BlockStatus_UpdatesTheSameAdapterTheMapDraws` | Passed | 00:00:00.0053958 |
| `ChangingLine_StillScopesScheduleBuilderAndDispatchQueue` | Passed | 00:00:00.0174252 |
| `ChangingSelectedLine_ShowsOnlyThatLinesBlocks` | Passed | 00:00:00.0050734 |
| `OccupiedBlockCount_CountsTheDisplayedLineOnly` | Passed | 00:00:00.0084098 |
| `ResendingTheLayout_KeepsTheSelectedLineAndBlock` | Passed | 00:00:00.0089101 |
| `SampleLayout_OffersAllThreeLines_AndSelectsTheFirst` | Passed | 00:00:00.0779065 |
| `SelectedLineBlocks_AreTheSameAdaptersAsBlocks` | Passed | 00:00:00.0034048 |
| `SelectingABlockOfTheCurrentLine_SetsSelectedBlock` | Passed | 00:00:00.0033724 |
| `SwitchingLine_ClearsSelectedBlockOfTheOtherLine` | Passed | 00:00:00.0031625 |

### MainWindowViewModelTicketSalesTests

| Test | Outcome | Duration |
|---|---|---|
| `Breakdown_ShowsSelectedLinesStations_UpdatesInPlace_AndFollowsLineSelection` | Passed | 00:00:00.0077874 |

### SampleTrackLayoutTests

| Test | Outcome | Duration |
|---|---|---|
| `BlockIds_AreUniqueAcrossTheWholeLayout` | Passed | 00:00:00.0008649 |
| `BlueLine_InfrastructureMatchesWorkbook` | Passed | 00:00:00.0064242 |
| `BlueLine_KeepsOriginalTestUiBlockIds` | Passed | 00:00:00.0003482 |
| `ContainsBlueRedAndGreenLines` | Passed | 00:00:00.0068508 |
| `EveryConnection_ResolvesWithinItsLine_AndIsSymmetric` | Passed | 00:00:00.0016601 |
| `GreenLine_InfrastructureMatchesWorkbook` | Passed | 00:00:00.0008672 |
| `GreenLine_TopologyFollowsSwitchLegs` | Passed | 00:00:00.0002593 |
| `RedAndGreenBlockIds_AreLineQualified` | Passed | 00:00:00.0003382 |
| `RedLine_InfrastructureMatchesWorkbook` | Passed | 00:00:00.0005951 |
| `RedLine_TopologyFollowsSwitchLegs` | Passed | 00:00:00.0006323 |

### ScheduleBuilderStartBlockTests

| Test | Outcome | Duration |
|---|---|---|
| `ChangedYardEntriesInTheLayout_DiscardTheObsoleteTemplate` | Passed | 00:00:00.0017878 |
| `ChangingATrainsStart_MovesItsDeparture_HighlightsIt_AndReports` | Passed | 00:00:00.0018010 |
| `CsvUpload_ListsTrainsWhoseStartMustStillBeChosen` | Passed | 00:00:00.0092237 |
| `GreenLine_OffersOnlyItsYardEntry_PreselectedForEachTrain` | Passed | 00:00:00.0172711 |
| `LineWithoutYardEntries_ExplainsWhy_AndCannotBeScheduled` | Passed | 00:00:00.0007691 |
| `SeveralYardEntries_EachTrainSelectsItsOwn_AndTheScheduleQueuesFromThem` | Passed | 00:00:00.0336375 |

### SimulationClockViewModelTests

| Test | Outcome | Duration |
|---|---|---|
| `BeforeAnyClockState_ShowsNotConnected` | Passed | 00:00:00.0007948 |
| `PauseAndRun_SendRequests_AndStateFollowsTheClock` | Passed | 00:00:00.0027200 |
| `SetTime_SendsTheTypedTime_AndRejectsBadInputWithoutSending` | Passed | 00:00:00.0026239 |
| `SpeedButton_SendsSetSpeed_ButDisplayWaitsForTheClock` | Passed | 00:00:00.0048276 |
| `UnreachableClock_IsReported_AndNothingChanges` | Passed | 00:00:00.0008779 |

### TerritoryLayoutEngineTests

| Test | Outcome | Duration |
|---|---|---|
| `Blocks_AreLaidOutInBlockNumberOrderAlongTheSection` | Passed | 00:00:00.0076663 |
| `Connections_AreDeduplicatedAndComeFromConnectedBlockIds` | Passed | 00:00:00.0072550 |
| `Connections_IgnoreBlocksNotOnTheLine` | Passed | 00:00:00.0004013 |
| `CourseLines_EverySectionHasAPath ("BLUE")` | Passed | 00:00:00.0035935 |
| `CourseLines_EverySectionHasAPath ("GREEN")` | Passed | 00:00:00.0025904 |
| `CourseLines_EverySectionHasAPath ("RED")` | Passed | 00:00:00.0027963 |
| `CourseLines_PlaceEveryBlockFromTheirSchematic ("BLUE",15)` | Passed | 00:00:00.0058810 |
| `CourseLines_PlaceEveryBlockFromTheirSchematic ("GREEN",150)` | Passed | 00:00:00.0038237 |
| `CourseLines_PlaceEveryBlockFromTheirSchematic ("RED",76)` | Passed | 00:00:00.0035776 |
| `NoBlocks_GivesAnEmptyLayout` | Passed | 00:00:00.0006687 |
| `Provider_MatchesLineIdsAndNames` | Passed | 00:00:00.0005687 |
| `UnknownLine_FallsBackToRows` | Passed | 00:00:00.0015352 |
| `UnknownSection_OnAKnownLine_FallsBack` | Passed | 00:00:00.0029452 |
| `Yards_AreVisualTerminalsJoinedToTheirBlocks` | Passed | 00:00:00.0064463 |
