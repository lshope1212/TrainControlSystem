# Supporting Test Results (TrainIdConventionTests, cited by CTC-02)

- TRX file: `TrainIdConvention_Results.trx`
- Run started: 2026-11-15T21:48:00.8426724-05:00  
- Run finished: 2026-11-15T21:48:01.6756587-05:00
- Overall outcome: **Completed**

| Total | Executed | Passed | Failed | Not executed / skipped |
|---:|---:|---:|---:|---:|
| 43 | 43 | 43 | 0 | 0 |

## Results by test class

| Test class | Results | Passed | Failed | Skipped |
|---|---:|---:|---:|---:|
| TrainIdConventionTests | 43 | 43 | 0 | 0 |

## Every test result

Data-driven tests (`[DataRow]`) appear once per data row, so the result count can exceed the number of test methods.

### TrainIdConventionTests

| Test | Outcome | Duration |
|---|---|---|
| `AmbiguousLabels_AreRejectedNotGuessed ("01")` | Passed | 00:00:00.0022537 |
| `AmbiguousLabels_AreRejectedNotGuessed ("Locomotive 5")` | Passed | 00:00:00.0019192 |
| `AmbiguousLabels_AreRejectedNotGuessed ("TRAIN-0001")` | Passed | 00:00:00.0020149 |
| `AmbiguousLabels_AreRejectedNotGuessed ("TRAIN-1")` | Passed | 00:00:00.0020623 |
| `CanonicalAndDispatchable_AreDistinct` | Passed | 00:00:00.0082473 |
| `CanonicalIds_AreThreeDigits ("000")` | Passed | 00:00:00.0103894 |
| `CanonicalIds_AreThreeDigits ("007")` | Passed | 00:00:00.0103564 |
| `CanonicalIds_AreThreeDigits ("999")` | Passed | 00:00:00.0021937 |
| `ControllerAssignment_IsUnchanged ("001",Software)` | Passed | 00:00:00.0059731 |
| `ControllerAssignment_IsUnchanged ("002",Hardware)` | Passed | 00:00:00.0057448 |
| `ControllerAssignment_IsUnchanged ("003",Software)` | Passed | 00:00:00.0036154 |
| `ControllerAssignment_IsUnchanged ("004",Hardware)` | Passed | 00:00:00.0035105 |
| `ControllerAssignment_IsUnchanged ("005",Software)` | Passed | 00:00:00.0033825 |
| `ControllerAssignment_IsUnchanged ("006",Hardware)` | Passed | 00:00:00.0033175 |
| `ControllerAssignment_IsUnchanged ("007",Software)` | Passed | 00:00:00.0023057 |
| `ControllerAssignment_IsUnchanged ("008",Hardware)` | Passed | 00:00:00.0020918 |
| `ControllerAssignment_IsUnchanged ("009",Software)` | Passed | 00:00:00.0021698 |
| `ControllerAssignment_IsUnchanged ("010",Hardware)` | Passed | 00:00:00.0018868 |
| `CtcFormatsCanonicalIds` | Passed | 00:00:00.0005763 |
| `DispatchableFleet_MatchesTheTrainControllerFleet` | Passed | 00:00:00.0077218 |
| `EveryFleetId_RoundTripsThroughEveryModuleLabel` | Passed | 00:00:00.0013020 |
| `FleetIds_AreDispatchable ("001")` | Passed | 00:00:00.0002487 |
| `FleetIds_AreDispatchable ("005")` | Passed | 00:00:00.0000096 |
| `FleetIds_AreDispatchable ("010")` | Passed | 00:00:00.0002264 |
| `ModuleLabels_TranslateToTheCanonicalId (" 123 ","123")` | Passed | 00:00:00.0104458 |
| `ModuleLabels_TranslateToTheCanonicalId ("TRAIN-001","001")` | Passed | 00:00:00.0104191 |
| `ModuleLabels_TranslateToTheCanonicalId ("Train 007","007")` | Passed | 00:00:00.0103176 |
| `ModuleLabels_TranslateToTheCanonicalId ("train-010","010")` | Passed | 00:00:00.0103772 |
| `OtherIds_AreNotDispatchable ("")` | Passed | 00:00:00.0000082 |
| `OtherIds_AreNotDispatchable ("000")` | Passed | 00:00:00.0001753 |
| `OtherIds_AreNotDispatchable ("01")` | Passed | 00:00:00.0001526 |
| `OtherIds_AreNotDispatchable ("011")` | Passed | 00:00:00.0002179 |
| `OtherIds_AreNotDispatchable ("999")` | Passed | 00:00:00.0000106 |
| `OtherIds_AreNotDispatchable ("TRAIN-001")` | Passed | 00:00:00.0001293 |
| `OtherIds_AreNotDispatchable ("Train 001")` | Passed | 00:00:00.0001521 |
| `OtherIds_AreNotDispatchable (null)` | Passed | 00:00:00.0000079 |
| `OtherLabels_AreNotCanonical ("")` | Passed | 00:00:00.0019729 |
| `OtherLabels_AreNotCanonical ("0001")` | Passed | 00:00:00.0019830 |
| `OtherLabels_AreNotCanonical ("01")` | Passed | 00:00:00.0103560 |
| `OtherLabels_AreNotCanonical ("A12")` | Passed | 00:00:00.0105061 |
| `OtherLabels_AreNotCanonical ("TRAIN-001")` | Passed | 00:00:00.0020000 |
| `OtherLabels_AreNotCanonical (null)` | Passed | 00:00:00.0103601 |
| `TrainControllerLabel_KeepsTheNumber` | Passed | 00:00:00.0002745 |
