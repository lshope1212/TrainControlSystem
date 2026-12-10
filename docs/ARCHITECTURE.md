# Train Control System: architecture and technical reference

Technical background for developers maintaining the system. For an overview, setup and operation, see the
[root README](../README.md). The message flow between CTC, Track Controller and Track Model is described in the
[live integration guide](integration/LIVE_INTEGRATION_GUIDE.md).

## Process model and the launcher

```
              TrainControlSystem.Launcher.Wpf   (hosts the shared simulation clock)
                          |
                          |  Process.Start
                          |
     +------------+-------+-------+------------+------------+
     |            |               |            |            |
     v            v               v            v            v
 TrainModel   TrackModel   TrainController TrackController  CTC
    .Wpf         .Wpf            .Wpf           .Wpf        .Wpf
     |            |               |              |           |
     v            v               v              v           v
   .Core        .Core           .Core          .Core       .Core
     |            |               |              |           |
     +------------+-------+-------+--------------+-----------+
                          |
                          v
            TrainControl.Contracts / Common
```

- **The launcher is the entry point for the overall system.** It contains no domain logic, physics or control
  algorithms, which is why it has no `Launcher.Core` project.
- **Subsystem WPF applications are independent executables.** They are not hosted inside the launcher window, and
  the launcher holds **no C# project reference** to any of them. It starts them as separate OS processes with
  `System.Diagnostics.Process.Start`.
- **The launcher starts exactly the five production applications.** The list is explicit in
  `ViewModels/MainWindowViewModel.cs`; Test UIs and other development tools are never started. The Train Controller
  is passed `--no-test-ui`, so it opens only its Main UI (run on its own, it also opens its Test UI window).
- **Launch tracking.** `Services/ModuleLauncherService.cs` tracks the processes it started (`Process.Exited`), so
  *Launch* and *Launch All Modules* never start a second copy of a module that is still running, and a module that
  exits or crashes flips back to *Stopped* and can be launched again. It is not restarted automatically.
- **Subsystem communication happens through shared contracts** sent over local Windows named pipes: one
  newline-delimited JSON envelope (`messageType` + `payload`) per connection. The envelope format, transport and
  endpoint names live in `TrainControl.Common/Communication`. There is no networking or message bus between the
  Windows modules. The exceptions are the optional Raspberry Pi links, which use TCP/IP over a direct Ethernet
  connection: Train Controller ↔ hardware train controller (`src/TrainController/TrainController.Hardware.Pi`) and
  Track Controller ↔ hardware wayside (`src/TrackController/TrackController.Pi`).
- **Process launching and subsystem communication are separate concerns.** The launcher is not a message broker.
- **The launcher hosts the shared simulation clock** (and only that). It only *displays* the clock; the clock is
  controlled from the CTC Office. See [Simulation timing](#simulation-timing).

### How the launcher finds the module executables

Visual Studio builds every project into its own `bin\{Configuration}\{TargetFramework}` folder, so the subsystem
executables are not siblings of the launcher executable. `ModuleLauncherService` resolves them at run time by walking
up from its own output folder to the directory containing `TrainControlSystem.sln`, then reusing its own build-output
suffix under each module's project directory:

```
<repo root>\src\TrainModel\TrainModel.Wpf\bin\Debug\net10.0-windows\TrainModel.Wpf.exe
            └──────── from ModuleInfo ────────┘└─ same suffix the launcher ─┘
                                                  was built into
```

This needs no configuration file and keeps working across Debug/Release and target framework changes.

Limitations of this approach:

- It only works from a build tree. Build the **whole solution** first; building only the launcher leaves the other
  `bin` folders empty and *Launch* reports that the executable was not found.
- Launcher and modules must share a configuration. A launcher built in `Debug` looks for modules in `Debug`.
- Only processes this launcher started are tracked. A module started from Visual Studio or by hand shows as
  *Stopped*, and launching it again from the launcher starts a second copy.
- If the repository root is not found, the service looks for each executable next to the launcher. This is the
  installed layout: `deploy/BuildRelease.ps1` publishes all applications into one folder (see `deploy/README.md`).
  The launcher marks a module whose executable is missing as *Not installed* and never launches it.

## Simulation timing

The system has **one authoritative simulation clock**.

```text
                   clock control (SimulationTimeControlMessage)
CTC --------------------------------------------------------->
                                              Shared Clock
                                    (SimulationClockService, hosted
                                     by the Launcher process; pipe
                                     TrainControl.SimulationClock)
                                                   |
                                                   | SystemTimeMessage, every 100 ms
                                    +--------------+--------------+
                                    |              |              |
                                    v              v              v
                                   CTC        Train Model    Track Model
                                                             (ticket sales)
```

1. **CTC is the sole simulation-time authority from the user's perspective.** The CTC
   Office header has *Run*, *Pause*, speed *1x/2x/5x/10x*, *Set Time*, *Reset Clock* and
   *Reset System*. *Set Time* moves the clock to the entered time AND makes it the configured
   start time for the session (12:00:00 at launch); *Reset Clock* and *Reset System* return to it.
2. **The shared clock is the single source of truth.** `SimulationClockService`
   (`TrainControl.Common/Timing`) owns `SystemTime`, `SpeedMultiplier` (1..10) and
   `IsPaused`. Exactly one instance runs, inside the Launcher
   (`Services/SimulationClockHost`). Modules are separate processes, so it is shared
   over named pipes, not as a DI singleton. A named mutex stops a second Launcher from
   running a second clock.
3. **CTC sends clock CONTROL requests**, `SimulationTimeControlMessage { Command = Run |
   Pause | SetSpeed | SetTime | ConfigureStartTime | Reset | ResetSystem, SpeedMultiplier?,
   SystemTime? }`, to the
   `TrainControl.SimulationClock` pipe. A request is not an acknowledgement. CTC shows
   only the state the clock reports back, never the state it asked for. Invalid
   requests (e.g. 50x) are rejected and leave the clock unchanged.
4. **The shared clock sends `SystemTimeMessage { SystemTime, SpeedMultiplier, IsPaused,
   Sequence, ClockId, StartTime, TimelineVersion, SystemReset }`** to each subscribed module pipe, once per module, every 100 ms (and
   right after each control request). Each tick advances by the *measured* real time
   (Stopwatch) times the speed, so a late timer causes no drift. At 1x a tick is about
   +0.1 s of simulated time, at 5x about +0.5 s, at 10x about +1.0 s. A module that is not
   running only misses updates. The clock keeps advancing and the other modules keep
   receiving. Each module has at most one send in flight, so a stalled module never
   blocks the clock. Receivers drop a state whose `Sequence` is lower than one already
   applied from the same `ClockId` (`TrainControl.SystemClock/SystemTimeMessageFilter`).
   `TimelineVersion` changes on every deliberate jump (set, configure, reset), so the Train
   Model re-baselines instead of simulating the jump.
5. **Real modules consume time but never change it.** Each module applies the messages
   one at a time, in arrival order (CTC on its UI thread, Train Model on its UI thread).
6. **TestUIs may simulate time for isolated module testing** (CTC.TestUI's 1x clock,
   TrainModel.TestUI's test clock). They are test clock sources only. While the Launcher's
   clock is publishing, CTC and the Train Model ignore TestUI clock states (no `ClockId`).
7. **The Train Model always keeps a fixed 0.1 s physics timestep** whatever the speed.
   It runs `newSystemTime - previousSystemTime` as N fixed steps (0.5 s elapsed is
   5 x `Step(0.1 s)`, at any speed) and carries any remainder to the next update
   (`TrainModel.Core/Simulation/SystemTimeStepper`).

Behaviour at the edges:

| Situation | Clock | CTC | Train Model |
| --------- | ----- | --- | ----------- |
| Startup | 12:00:00, 1x, **paused**, so nothing moves before track and schedule are loaded | Shows "Clock not connected" until the first state arrives | Trains hold still until the first time arrives |
| First message | - | Releases trains already due | Sets its baseline only (does not simulate from 00:00) |
| Paused | Time does not advance; state keeps being sent | Nothing becomes due | No physics steps |
| Time set backwards / Reset | Allowed | Never un-dispatches a train; pending trains wait | Rebases. No negative or reversed physics |
| Time set far forward (> 10 s jump) | Allowed | Releases every train it passed, in order | Rebases without simulating the gap |
| End of day | Stops at 23:59:59 and pauses (no rollover) | - | - |

**Whole-system reset (Reset System).** The Launcher's clock host coordinates it
(`TrainControl.SystemClock/SystemResetCoordinator`): the clock pauses, clock requests other than
Pause are refused, and each module receives a uniquely numbered `ResetMessage` in turn, upstream
first (CTC, Track Controller, Track Model, Train Model, Train Controller). Each module confirms with
a `ResetDoneMessage` carrying the same ID only once its reset is complete and the previous run's
outputs are drained (`SystemResetParticipant`: repeated IDs are confirmed without resetting twice,
older IDs ignored). Only when all five confirmed does the clock return to the start time, paused at
1x, reported as `SystemReset.Stage = Completed`. A module that is unreachable, times out or reports a
failure fails the reset (named in CTC); the clock stays paused, CTC refuses dispatches, and the
dispatcher can retry. After a completed reset CTC shows every block Unknown until fresh Track
Controller feedback arrives.

**Running it:** start the Launcher, then launch the modules from it (or run them from
Visual Studio while the Launcher is open). The Launcher window shows the clock's state and
whether each subscribed module (CTC, Train Model, Track Model) is receiving it.

**Subscribing another module:** handle `SystemTimeMessage` in that module's pipe
receiver (apply it on one thread, in order, and never change it), then add the module's
pipe to the subscriber list in `SimulationClockHost`. Only CTC may send
`SimulationTimeControlMessage`. Current status:

- **Track Model** is subscribed: its station ticket sales follow simulated time. A clock
  state only publishes a Track Model snapshot when a station's rolling-hour sales changed
  (about once per simulated minute), never at the 10 Hz clock rate. See
  *Ticket sales and throughput* below.
- **Train Controller** does not subscribe to the clock directly. With `Clock.Host = false`
  in its `appsettings.json` (the integrated setting), the Train Model, which follows the
  shared clock, paces it with one train state per 0.1 s simulation step, and the controller
  sends its reset confirmations to the clock host. Its own Test Simulation controls (Test UI)
  apply to Test Mode only.
- **Track Controller** does not subscribe to the clock. It takes part in the whole-system
  reset like every other module.

## Ticket sales and throughput

**Throughput (tickets/hour) of a line = the sum of the tickets sold at each of its physical
stations during the preceding simulation hour.**

- **Track Model (source).** `StationTicketLedger` (`TrackModel.Core/Services`) gives every
  physical station (blocks sharing a station name are one station) its own sales history.
  Every simulated minute each station draws 0-3 new tickets from one persistent random source
  (`TicketSalesOptions` holds the interval, the range and the one-hour window). Elapsed time
  comes only from the shared clock: nothing while paused or for a repeated time, every
  completed minute exactly once however many minutes one clock state covers, and nothing for a
  deliberate jump (`TimelineVersion` changed, time moved backwards, another clock). A station's
  hourly tickets are its sales in (now - 60 min, now]; older sales expire. Ticket purchases are
  independent of trains: boarding, alighting and the waiting population never change them.
  Customers recorded in the Track Model window ("customers arrive") are sales in the same history.
- **Transport.** Each Track Model snapshot carries one `TicketSalesMessage` per line: a
  complete station list (zero-sale stations included), stamped with the run's `RunId` and an
  increasing `Sequence`. A new run (start, layout load, system reset) has a new `RunId`.
- **CTC (aggregation).** `CTCService.ApplyTicketSales` replaces the line's station values with
  the snapshot (never adds to them) and computes the line throughput as the sum of the known,
  unique stations; the incoming line total is not used. A repeated or older snapshot of the same
  run is ignored, and after a system reset so is every snapshot of the run before it. A message
  without stations (older senders, the CTC TestUI) is a separate line-total compatibility path.
- **CTC Office.** The Line Summary shows the selected line's throughput (tickets/hour) and each
  station's rolling-hour sales; every line keeps updating while another one is selected.

## Running and debugging individual modules

- Each subsystem `.Wpf` project can be set as the Startup Project and run by itself, or run with
  `dotnet run --project src/<Subsystem>/<Subsystem>.Wpf`. Nothing makes a subsystem depend on the launcher,
  but the shared clock only runs while the launcher is open.
- Modules started *through* the launcher are plain processes and are not attached to the Visual Studio debugger.
  To debug several subsystems at once, use Visual Studio's *Configure Startup Projects… → Multiple startup
  projects* with the launcher plus the modules of interest (and do not launch those modules again from the
  launcher).
- The Startup Project is a per-developer Visual Studio setting stored in the uncommitted `.vs` folder, so it has
  to be set once after cloning.

## Project types

| Suffix     | What it is                                                                   |
| ---------- | ---------------------------------------------------------------------------- |
| `.Core`    | Class library holding domain models, business logic, and simulation logic.    |
| `.Wpf`     | Runnable WPF desktop application — the UI for one subsystem, or the launcher. |

Rules the team should keep to:

- Each `.Wpf` project references its matching `.Core` project.
- **`.Core` projects never depend on WPF.** No `Window`, `UserControl`, XAML,
  `ViewModel`, or `ICommand` code belongs in a `.Core` project.
- `.Core` projects never reference `.Wpf` projects.
- Views and ViewModels live only in `.Wpf` projects.

## Shared projects

- **`TrainControl.Contracts`** — defines the data exchanged *between* subsystems:
  messages, shared enums, and cross-subsystem interfaces.
- **`TrainControl.Common`** — generic shared functionality (unit conversion, timing
  abstractions, validation helpers) that is not specific to any subsystem.

Subsystems communicate **through shared contracts**, not by referencing each other's
internal classes. For example, `TrainController.Core` does not reference
`TrainModel.Core`; it consumes a `TrainStateMessage` from `TrainControl.Contracts`
instead. This keeps the five subsystems independently developable by different team
members.

## Dependency direction

```
TrainModel.Wpf
      |
      v
TrainModel.Core
      |
      v
TrainControl.Contracts
```

The same shape holds for every subsystem. The architectural dependency is strictly
one-directional:

```
UI  ->  Core  ->  Contracts / Common
```

Nothing ever points back up the chain, and no arrow runs sideways between two
subsystems' `.Core` projects.

## Solution layout

```
TrainControlSystem
│
├── Shared
│   ├── TrainControl.Contracts
│   ├── TrainControl.Common
│   └── TrainControl.SystemClock      (clock message filter, tick clock, system reset)
│
├── Launcher
│   └── TrainControlSystem.Launcher.Wpf
│
├── TrainModel
│   ├── TrainModel.Core
│   ├── TrainModel.Wpf
│   └── TrainModel.TestUI.Wpf         (development only)
│
├── TrackModel
│   ├── TrackModel.Core
│   ├── TrackModel.Wpf
│   └── TrackModel.TestUI.Wpf         (development only)
│
├── TrainController
│   ├── TrainController.Abstractions
│   ├── TrainController.Core
│   ├── TrainController.Integration
│   ├── TrainController.Hardware.Pi   (runs on the Raspberry Pi)
│   └── TrainController.Wpf           (Main UI; Test UI window when run on its own)
│
├── TrackController
│   ├── TrackController.Contracts
│   ├── TrackController.Core
│   ├── TrackController.Runtime       (territory routing, PC and Pi execution)
│   ├── TrackController.Pi            (runs on the Raspberry Pi)
│   ├── TrackController.Wpf
│   └── TrackController.TestUI.Wpf    (development only)
│
├── CTC
│   ├── CTC.Core
│   ├── CTC.Wpf
│   └── CTC.TestUI.Wpf                (development only)
│
└── Tests
    ├── TrainControl.Tests
    ├── TrackController.Tests
    ├── CTC.Wpf.Tests, TrackModel.Wpf.Tests, TrackController.Wpf.Tests,
    │   TrainController.Wpf.Tests     (Windows-only view-model / UI tests)
    └── Integration.Tests             (production modules end to end, isolated pipes)
```

Those are Visual Studio **solution folders**. On disk the projects live under
`/src/<Subsystem>/<Project>`, `/src/Launcher/TrainControlSystem.Launcher.Wpf`, and
`/tests/<Project>`.

The Test UIs stand in for neighbouring modules during isolated development. They host the
same named pipes as the modules they replace, so they must not run alongside the integrated
system.

## MVVM conventions

Each WPF application follows the same minimal pattern:

- `MainWindow.xaml` is the one and only application window. (Exception:
  `TrainController.Wpf` has two peer windows, a Main UI and a Test UI — see
  `src/TrainController/README.md`. When the launcher starts it, `--no-test-ui` opens the
  Main UI only.)
- `MainWindow` sets its `DataContext` to `MainWindowViewModel`; code-behind contains
  nothing else.
- `ViewModels/ViewModelBase.cs` provides `INotifyPropertyChanged`.
- `Commands/RelayCommand.cs` is a plain `ICommand` implementation.
- `Views/` is for future `UserControl`s, not for a second main window.
- No simulation or business logic in ViewModels — that belongs in `.Core`.

The launcher follows the same pattern: its `MainWindowViewModel` exposes an
`ObservableCollection<ModuleInfo>` plus `LaunchModuleCommand` and `LaunchAllCommand`,
and a read-only view of the shared clock. Its styles live in `Resources/Theme.xaml`. All process work lives in
`Services/ModuleLauncherService.cs` and the clock in `Services/SimulationClockHost.cs`,
**never** in `MainWindow.xaml.cs`.

`ViewModelBase` and `RelayCommand` are deliberately duplicated across the six WPF
projects rather than extracted into a shared presentation library. A few duplicate
lines are cheaper than another project for a team of this size.
