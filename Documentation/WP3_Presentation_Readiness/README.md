# WP3 presentation readiness

Pre-presentation acceptance testing and dry run for the Work Package 3 final presentation
(`docs/integration/WP3_plan.pdf`: one continuous "day of operation" on the Green Line in six scenarios).
Everything here was produced against branch **Luke_CTC**, commit **a0b2b24** ("Throughput fix"), on
2026-12-06, without changing production code.

## What is in this folder

| File | Use it for |
| --- | --- |
| [Presentation_Runbook.md](Presentation_Runbook.md) | **The operator procedure for the recording**: per step, the module window, the control, the exact values, the expected result, the rubric item, the recovery and the hand-over. Start here. |
| [Rubric_Verification_Matrix.md](Rubric_Verification_Matrix.md) | Every rubric item of the plan with its scenario, points, files, tests, evidence and status (verified / partial / failed / unverified / team item). |
| [Scenario_Test_Results.md](Scenario_Test_Results.md) | Expected vs. actual for each scenario, with the evidence. |
| [Continuous_Dry_Run_Results.md](Continuous_Dry_Run_Results.md) | The Scenario 0 → 5 run on one live system (state kept between scenarios), repeated runs and the reset sequences. |
| [Remaining_Issues.md](Remaining_Issues.md) | Defects found, by priority (P0-P3), with root cause, affected rubric items and the smallest recommended fix. Production fixes were **not** made here. |
| [Hardware_Verification_Checklist.md](Hardware_Verification_Checklist.md) | What must still be checked on the real laptop, projector and Raspberry Pi. |
| `Demo_Assets/` | The inputs the runbook uses (below). |
| `Test_Evidence/` | Build output, test results (TRX + logs), dry-run logs and screenshots. |

## Demo_Assets

| File | What it is |
| --- | --- |
| `wp3-green-schedule.csv` | Scenario 1 schedule (Schedule Builder → Upload Schedule). One train column: becomes **Train 002** when 001 and 003 are already dispatched. Departs GREEN-63 at 09:06:00, stops at Glenbury (GREEN-65, 20 s) and **parks at Dormont (GREEN-73, 7200 s dwell)** so it never shares the Green loop with Train 001 (Remaining_Issues WP3-01). |
| `wp3-wayside.plc` | Scenario 2 PLC (Boolean-only `plc boolean_v1`); identical to the bundled `wayside.plc`, so loading it changes nothing but proves the load path. |
| `wp3-green-pi.deployment.json` (+ the six map/territory JSON copies) | Track Controller deployment: the 16-wayside course network with **GL-H (GREEN-102..109, Dormont return and crossing GREEN-108) on the Pi at 192.168.50.2:11405**; everything else on the PC. The copies must stay identical to `src/TrackController/TrackController.Wpf/Samples` (a test checks this). |
| `Send-TrackModelTemperature.ps1` | Workaround for rubric 3.6/3.7: the production Track Model has no temperature control. Sends the production `TrackModelTemperatureCommandMessage` to the running Track Model. |

## Initial system configuration (before Scenario 0)

| Item | Value |
| --- | --- |
| Build | `dotnet build TrainControlSystem.sln -c Debug` from the presentation commit (all modules + Pi programs from the same commit). |
| Clock | CTC **Set Time 09:00:00** (becomes the start time), then **Reset System**. Paused, 1x after the reset. |
| Track Controller | Deployment `Demo_Assets/wp3-green-pi.deployment.json` (GL-H on the Pi). Maintenance mode **off**. PLC: the deployment's `wp3-wayside.plc`. |
| Train Controller | Test Mode **off**; default gains Kp 100 000, Ki 10 000; `appsettings.json` HardwareLink 192.168.50.2:5050. |
| CTC | Current Line **Green**; Dispatch Mode **Manual** for Scenario 1 steps 1-4. |
| Trains | 001 (software, Green) and 003 (software, **Red Line**) dispatched manually; 002 (hardware, Pi) from the schedule, parked at Dormont. Do not use other even IDs. |
| Persist across Reset System | Clock start time (09:00:00), Track Controller deployment and PLC assignment, Train Controller gains (Engineer settings), Track Model layout. |
| Cleared by Reset System | Trains (CTC, Track Model, Train Model, Train Controller runtime), dispatch queue, schedule, movement requests, maintenance closures, ticket sales/throughput, clock time (back to 09:00:00, paused, 1x). See `Continuous_Dry_Run_Results.md` for what was observed for track failures and switch positions. |

## Running the verification tests again

Close every module window and TestUI first (the tests use isolated pipes, but CPU load affects timing).

```powershell
dotnet build TrainControlSystem.sln -c Debug
# Demo assets (seconds)
dotnet test tests/Integration.Tests --no-build --filter "FullyQualifiedName~Wp3PresentationDryRunTests&FullyQualifiedName~Demo"
# Continuous Scenario 0-5 dry run + Reset System + second run (about 10-15 min). Writes a timeline if WP3_DRYRUN_LOG is set.
$env:WP3_DRYRUN_LOG = "$PWD\Documentation\WP3_Presentation_Readiness\Test_Evidence\dryrun-latest.log"
dotnet test tests/Integration.Tests --no-build --filter "FullyQualifiedName~ContinuousPresentation" --logger "console;verbosity=detailed"
# WP3 regression / diagnostics (each 4-16 min): the GREEN-86 row reproduces the P0 deadlock (expected to FAIL until WP3-01 is fixed)
dotnet test tests/Integration.Tests --no-build --filter "FullyQualifiedName~TwoGreenTrainsReturningToTheYard"
dotnet test tests/Integration.Tests --no-build --filter "FullyQualifiedName~SingleTrainNearLineSpeed"
# Existing production-path suites the matrix relies on
dotnet test tests/Integration.Tests --no-build --filter "FullyQualifiedName~FailureRecoveryIntegrationTests|FullyQualifiedName~SystemResetIntegrationTests|FullyQualifiedName~SimulatedTicketSalesIntegrationTests|FullyQualifiedName~ManualDispatchIntegrationTests"
# Everything (unit projects about 2 min; Integration.Tests about 45 min)
dotnet test tests/TrainControl.Tests; dotnet test tests/TrackController.Tests; dotnet test tests/TrackController.Wpf.Tests
dotnet test tests/TrainController.Wpf.Tests; dotnet test tests/CTC.Wpf.Tests; dotnet test tests/TrackModel.Wpf.Tests; dotnet test tests/Integration.Tests
```

Live Scenario 0 (Launcher → Launch All → Set Time → Reset System → Run) was driven with PowerShell UI Automation;
the screenshots and log are in `Test_Evidence/live_ui/`. The Reset System confirmation's OK is not an invokable button
(click it by its rectangle).

The continuous test is expected to pass on this commit **when the machine is otherwise idle**; under heavy CPU load
the Train 002 Pi link can latch spuriously (WP3-02).

`dotnet test tests/TrainControl.Tests` can leave its testhost idle after all tests finished (pre-existing); the
summary prints once the idle `testhost` process is ended.
