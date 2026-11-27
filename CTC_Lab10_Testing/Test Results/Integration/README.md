# CTC-related integration results

These tests run production CTC together with production Track Controller and Track Model code over real named pipes. They are reported separately from the CTC unit tests.

| Folder / file | What it is |
|---|---|
| `CTC_Integration_TestLog.txt`, `CTC_Integration_Results.trx`, `CTC_Integration_Results_Summary.md` | The original run: 15 Nov 2026, 21:48–22:02 EST. **64 run, 53 passed, 11 failed, 0 skipped.** Kept exactly as produced. |
| `filter.txt` | The `dotnet test --filter` used (12 CTC-related classes) |
| `Rerun of failures/` | The 11 failures run again on their own at 22:02 EST. All 11 failed again, so they are **not** flaky. |
| `Root-cause experiment (scratch copy, not the repo)/` | The same 11 tests run in a throw-away copy of commit `935f623`, with one change: Blue block 3's `hasSignal` set back to `false` in `src/TrackModel/SampleLayouts/course-lines.json` and `src/TrackController/TrackController.Wpf/Samples/blue-line-track-map.json`. **7 of 11 passed.** The repository itself was not changed. |

The analysis of each failure is in `../../CTC_Test_Summary.md` §8 and `../../Test_Plan_Updates_Recommended.md` item 11.
