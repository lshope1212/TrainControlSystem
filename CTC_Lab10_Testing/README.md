# CTC Office — Lab #10 Testing Submission

**Student / module owner:** Luke Shope — CTC Office (Centralized Traffic Control)
**Course:** ECE 1140, Team 1 — Train Control System
**Tested commit:** `935f6239041b1eb2fc36228e4ba9ec34fd59983b` on branch `Luke_CTC`
**Execution date:** 15 November 2026

> **Result:** CTC Core **412 / 412 passed** and CTC WPF **48 / 48 passed** (0 failed, 0 skipped).
> Test Plan items: **14 of 15 Pass**. CTC-02 is *Partial Coverage*: dispatch from a closed start block is not directly asserted.
> CTC-related integration tests (other modules involved, reported separately): **53 / 64 passed**. The 11 failures are analysed in §8 of the summary.
> Start with **[`CTC_Test_Summary.md`](CTC_Test_Summary.md)**. It has the CTC-01 to CTC-15 table and a short list of representative tests (Section 9).

## Folder contents

```
CTC_Lab10_Testing/
├── README.md                          ← this file
├── CTC_Test_Summary.md                ← purpose, QA approach, environment, procedure,
│                                        CTC-01…CTC-15 results table, representative tests
├── Test_Plan_Updates_Recommended.md   ← suggested corrections to Section 7.1 of the system Test Plan
├── Unit Tests/
│   ├── CTC Core/                      ← copies of tests/TrainControl.Tests/CTC/*.cs (24 test classes + 3 helpers)
│   │   └── Supporting (shared test project files)/
│   │       ├── TrainIdConventionTests.cs   (cited by CTC-02)
│   │       ├── TrainControl.Tests.csproj
│   │       └── MSTestSettings.cs
│   └── CTC WPF/                       ← copies of tests/CTC.Wpf.Tests/* (7 test classes + csproj + settings)
├── Integration Tests (CTC-related, reference copies)/
│                                      ← copies of the integration test classes that exercise CTC
│                                        (they need the helpers in tests/Integration.Tests to compile)
├── Test Results/
│   ├── CTC Core/      CTC_Core_Results.trx, CTC_Core_TestLog.txt, CTC_Core_Results_Summary.md
│   ├── CTC WPF/       CTC_WPF_Results.trx,  CTC_WPF_TestLog.txt,  CTC_WPF_Results_Summary.md
│   ├── Supporting/    TrainIdConvention_Results.trx, …_TestLog.txt, …_Summary.md
│   └── Integration/   CTC_Integration_Results.trx, CTC_Integration_TestLog.txt, …_Summary.md,
│                      README.md, Rerun of failures/, Root-cause experiment …/
└── Screenshots/
    ├── README.md      ← what was captured automatically, and exactly which
    │                    Visual Studio Test Explorer screens to capture by hand
    ├── auto_*.png     ← 8 real captures of real console windows running the tests
    └── capture_console.ps1  ← the script that took them
```

The files in `Unit Tests/` and `Integration Tests …/` are **copies**. The originals in `tests/` were not moved, edited or deleted. No production code or test assertion was changed for this submission.

## How the tests were run

All commands were run from the repository root on Windows 11 with .NET SDK 10.0.401 and MSTest 4.0.2:

```powershell
dotnet build TrainControlSystem.sln -c Debug

# CTC Core (only the CTC namespace of the shared TrainControl.Tests project)
dotnet test tests/TrainControl.Tests/TrainControl.Tests.csproj --no-build `
  --filter "FullyQualifiedName~TrainControl.Tests.CTC." `
  --logger "trx;LogFileName=CTC_Core_Results.trx" --logger "console;verbosity=normal"

# CTC WPF
dotnet test tests/CTC.Wpf.Tests/CTC.Wpf.Tests.csproj --no-build `
  --logger "trx;LogFileName=CTC_WPF_Results.trx" --logger "console;verbosity=normal"

# Supporting: train-ID convention (cited by CTC-02)
dotnet test tests/TrainControl.Tests/TrainControl.Tests.csproj --no-build `
  --filter "FullyQualifiedName~TrainControl.Tests.Common.TrainIdConventionTests"
```

The exact filter for the integration run is in `Test Results/Integration/filter.txt`. It took 13.8 minutes, mostly the Green Line full-route test.

## Screenshots

`Screenshots/auto_*.png` are real captures of console windows running the commands above, taken on 15 Nov 2026 at about 22:10 EST: file listings, 412/412 Core, 48/48 WPF, and four per-class detail runs. To match the Train Model submission, also take the **Visual Studio Test Explorer** screenshots listed in `Screenshots/README.md`. They cannot be taken automatically.

Claude Code (an AI coding assistant) ran these commands in Luke's workspace at Luke's request. All results are automated. No manual UI testing was done during this run.

## How to rerun

1. Open a terminal in the repository root. Any commit from `935f623` on should give the same results for unchanged CTC code.
2. Run the commands above. Add `--results-directory <folder>` to choose where the TRX files go.
3. Or open `TrainControlSystem.sln` in Visual Studio, open **Test > Test Explorer**, and run the `TrainControl.Tests.CTC` namespace and the `CTC.Wpf.Tests` project.
4. Expected: **412** results for CTC Core and **48** for CTC WPF, all passing. Data-driven `[DataRow]` methods count once per row: there are 376 and 44 test methods.

To view a TRX file, open it in Visual Studio (**File > Open**), or read the matching `_Summary.md` next to it.

## Rubric mapping

| Rubric category (points) | Where it is satisfied |
|---|---|
| **Quality Assurance (5)** | `CTC_Test_Summary.md` §2 (QA approach: automated, isolated with test doubles, real course data and wire format, safety-first assertions, pass/fail rule) and §3 (environment). The system-level QA plan is in the team's *Software Test Plan* (Rev. 0.3), Sections 1–6. |
| **Specific Tests (10)** | 31 CTC test classes, 420 test methods (460 results), source in `Unit Tests/`. The procedure is in §5 of the summary, and each Test Plan item is mapped to named test methods in §7. 12–14 representative tests are listed in §9. |
| **Expected Outcomes (5)** | §7 of the summary quotes each expected outcome from Test Plan 7.1 next to the actual observed result. It also states where the evidence is only partial. |
| **Test Plan Template: Status, Tester, Date (5)** | §7 of the summary has Status / Tester / Date for each CTC-01 to CTC-15 row, based on this run's evidence. Suggested updates to the system Test Plan's own columns are in `Test_Plan_Updates_Recommended.md`. |

## Relationship to Section 7.1 of the system Test Plan

The team's *Software Test Plan, Train Control System* (Rev. 0.3, 13 Nov 2026), Section 7.1 "CTC Office", lists CTC-01 to CTC-15. Each item names its inputs, expected outcome and the test classes that implement it. This package:

- keeps CTC-01 to CTC-15 as its main structure and uses the plan's expected outcomes word for word,
- gives the result of rerunning those test classes on 15 Nov 2026 against the latest code,
- states openly where a listed test class does not fully check the stated outcome, or where the plan's wording does not match what the code does (see `Test_Plan_Updates_Recommended.md`).

The system Test Plan document was **not** modified.
