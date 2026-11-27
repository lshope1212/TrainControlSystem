# Screenshots — what is here and what still needs capturing

All images in this folder must be real captures of the real test run. None of them may be drawn, generated or edited to change the results.

## Captured automatically (terminal windows)

The `.png` files whose names start with `auto_` were captured on 15 Nov 2026 between 22:09 and 22:11 EST by `capture_console.ps1` (included here). The script:

1. opened a real Windows console window (conhost),
2. ran the `dir` or `dotnet test` command shown in it, against commit `935f623`,
3. waited for the command to finish,
4. saved an image of that window with the Windows `PrintWindow` API.

Nothing was drawn or edited afterwards. Each run window first prints the date, time and commit. These are **confirmation runs** made a few minutes after the logged runs in `../Test Results/`, and they give the same counts.

| File | What it shows |
|---|---|
| `auto_01a_ctc_core_test_files.png` | The 27 CTC Core source files in `tests\TrainControl.Tests\CTC` (24 test classes + 3 helpers) |
| `auto_01b_ctc_wpf_test_files.png` | The CTC WPF test files in `tests\CTC.Wpf.Tests` |
| `auto_02_ctc_core_run.png` | `dotnet test` of CTC Core (filter `FullyQualifiedName~TrainControl.Tests.CTC.`): **total 412, failed 0, succeeded 412, skipped 0** |
| `auto_03_ctc_wpf_run.png` | `dotnet test` of `CTC.Wpf.Tests`: **total 48, failed 0, succeeded 48, skipped 0** |
| `auto_04a_detail_CtcBlockStatusFreshnessTests.png` | Each test in the class listed as *Passed* (8/8); CTC-11 |
| `auto_04b_detail_CtcSwitchRequestTests.png` | 8/8 passed, including both data rows; CTC-08 |
| `auto_04c_detail_CtcSharedClockTests.png` | 4/4 passed; CTC-14 |
| `auto_04d_detail_SimulationClockViewModelTests.png` | 5/5 passed (WPF); CTC-14 / CTC-15 |

Still to capture by hand: the Visual Studio Test Explorer views below. They are what the Train Model submission shows.

## Capture manually (Visual Studio Test Explorer)

The Train Model submission uses Visual Studio screenshots. The script cannot capture those, so take them yourself. Save each one in this folder with the file name given.

1. **`vs_01_test_explorer_ctc_classes.png` — the CTC test classes**
   - Open `TrainControlSystem.sln` in Visual Studio 2022 or later.
   - Build the solution (**Build > Build Solution**).
   - Open **Test > Test Explorer**.
   - In the toolbar, set **Group By** to **Project, Namespace, Class**.
   - Expand **TrainControl.Tests > TrainControl.Tests.CTC** and **CTC.Wpf.Tests > CTC.Wpf.Tests** so that every class is listed (`CtcDispatchTests`, `CtcPhysicalDispatchTests`, and so on).
   - Capture the Test Explorer window.

2. **`vs_02_ctc_core_passed.png` — CTC Core passing**
   - In Test Explorer, right-click the **TrainControl.Tests.CTC** namespace and choose **Run**.
   - Wait until it finishes. The summary bar should say **412 tests passed** (376 methods; data rows count as separate results).
   - Capture Test Explorer with the green summary bar and the expanded namespace visible.

3. **`vs_03_ctc_wpf_passed.png` — CTC WPF passing**
   - Right-click the **CTC.Wpf.Tests** project and choose **Run**.
   - Expect **48 tests passed** (44 methods).
   - Capture Test Explorer.

4. **`vs_04_test_detail_<name>.png` — detail of one test (do two or three)**
   - Click a representative test, for example `RepeatedClockTicks_NeverDuplicateTheTrainOrItsDispatch_AndRetriesKeepTheRequestId`, `LiveStatusNotRefreshed_GoesStaleAndUnsafe` or `FullSequence_FollowsTheTrainAndNeverLosesIt`.
   - Capture the **Test Detail Summary** pane, which shows *Passed* and the duration, next to the test source open in the editor.

5. **`vs_05_group_<category>.png` — representative groups (optional)**
   - In the Test Explorer search box, type a class name, for example `CtcSwitchRequestTests` or `CtcBlockStatusFreshnessTests`, run it, and capture the result. This matches the per-file screenshots in the Train Model submission.

### Terminal alternative

If Visual Studio is not available, open **Windows Terminal** in the repository root, run each command below, and capture the window after it ends with *Test Run Successful*:

```powershell
dotnet test tests/TrainControl.Tests/TrainControl.Tests.csproj --filter "FullyQualifiedName~TrainControl.Tests.CTC."
dotnet test tests/CTC.Wpf.Tests/CTC.Wpf.Tests.csproj
```

## Rules for these screenshots

- Capture only real runs. Do not edit the numbers or colours in an image.
- Before you capture, check that the counts match `../Test Results/` (412 Core, 48 WPF). If a later run gives a different count, rerun the tests and update the results as well, so the images and the results always come from the same run.
