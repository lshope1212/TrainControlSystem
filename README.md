# Train Control System

The Train Control System is an integrated railway control and simulation application for Windows. It models a
light-rail network (the Red and Green Lines, plus the smaller Blue test line) and the five subsystems that run it,
from centralized dispatching down to the physics of each train. The subsystems run as separate desktop
applications that exchange messages in real time and share one simulation clock. A central launcher starts them
together.

## System Modules

| Module | Responsibility |
| --- | --- |
| **CTC Office** (Centralized Traffic Control) | Dispatches trains manually or from an uploaded schedule, computes routes, suggested speeds and authorities, tracks trains block by block, closes and reopens blocks for maintenance, commands switches, shows ticket sales and line throughput, and owns the simulation-time controls. |
| **Track Controller** | Runs the wayside safety logic for each track territory from Boolean PLC programs. It turns CTC requests into authorized speed and authority, and controls switches, signals and railway crossings from Track Model feedback. Supports maintenance mode and manual commands. |
| **Track Model** | Holds the track layout and the state of every block: occupancy, switches, signals, crossings and stations. It simulates passenger boarding and ticket sales, and lets the operator inject broken-rail, track-circuit and power failures. |
| **Train Model** | Simulates train physics, passengers, doors, lights and cabin systems. It applies commands from the Train Controller, reports position and speed to the Track Model, and injects engine, brake and signal-pickup failures. |
| **Train Controller** | Controls each train in Automatic or Manual mode: speed regulation, authority and station stops, service and emergency braking, doors, lights, announcements and failure detection. The driver and engineer work from its Main UI. |
| **Launcher and shared clock** | Starts the five applications and hosts the single authoritative simulation clock, which it shows read-only. |

## Key Features

- Red and Green Line operation, viewable together in the CTC **Red + Green Overview** or one line at a time.
- Track and territory visualization in CTC, Track Controller and Track Model, with live block occupancy and train
  tracking.
- Scheduled dispatch (CSV schedule upload or generated template) and manual dispatch from a chosen starting block.
- Route planning, suggested speed and authority from CTC, and safety-checked authorization by the wayside.
- Switch, signal and railway-crossing control, with block closures for maintenance.
- Train physics on a fixed 0.1 s timestep, with automatic or manual train control and explicit station stops.
- Passenger boarding and alighting, ticket sales, and line throughput (tickets per hour).
- Failure injection, detection and recovery: track failures, train failures and passenger emergency brake.
- Shared simulation clock: run, pause, 1x / 2x / 5x / 10x speed, set time, clock reset and whole-system reset.
- Optional Raspberry Pi hardware integration for a Track Controller territory and for the hardware-controlled
  trains (see [Optional hardware](#optional-hardware)).

## System Requirements

- **Operating system:** Windows 10 or 11. The applications are WPF (`net10.0-windows`).
- **.NET:** .NET 10 SDK. All projects target .NET 10. No other NuGet packages are needed beyond MSTest for the tests.
- **Visual Studio (optional, to build from source):** a version that supports .NET 10, with the *.NET desktop
  development* workload. The solution was last saved with Visual Studio 2026 (version 18).
- **Optional hardware:** Raspberry Pi 5 running 64-bit Raspberry Pi OS, connected to the PC by Ethernet.

## Getting Started

1. Clone or obtain the repository.
2. Open `TrainControlSystem.sln` in Visual Studio.
3. Build the **entire solution** (*Build → Build Solution*). This restores dependencies, and the launcher needs every
   module's executable to be built.
4. In Solution Explorer, right-click **TrainControlSystem.Launcher.Wpf** → *Set as Startup Project*.
5. Run the launcher (F5 or Ctrl+F5).
6. Select **Launch All Modules**.

Launch All starts exactly one instance of each of the five production applications: CTC Office, Track Controller,
Track Model, Train Controller and Train Model. It skips any module the launcher already has running, and each module
can also be started on its own with its **Launch** button. The Test UI projects are development and diagnostic
tools. They are not needed for normal operation and should stay closed, because they use the same communication
channels as the modules they stand in for.

From the command line:

```powershell
dotnet build TrainControlSystem.sln
dotnet run --project src/Launcher/TrainControlSystem.Launcher.Wpf --no-build
```

The launcher finds the modules in the build output of the same configuration (for example `Debug`). To build the
customer installer (`TrainControlSystem_Setup.exe`), the installation manual and the Raspberry Pi package, see
[deploy/README.md](deploy/README.md).

## Basic System Operation

1. **Start the system.** Run the launcher and select **Launch All Modules**. The clock starts **paused** at 12:00:00
   and 1x.
2. **Track layout.** No manual loading is needed. The Track Model loads the course lines at startup, the Track
   Controller loads its default deployment (all territories on the PC), and CTC takes its layout from the Track
   Model. Alternative layouts and deployments can be loaded from the Track Model (*Import layout*) and the Track
   Controller (*Controller setup*).
3. **Set the time (optional).** In the CTC Office header, enter a time and select **Set Time**. That time also
   becomes the start time that resets return to.
4. **Dispatch trains.** In CTC, choose the line. Then either use **Manual Dispatch** (train ID, starting block,
   destination, arrival time) or switch to **Automatic** and use **Schedule Builder → Upload Schedule → Queue
   Schedule**.
5. **Run the simulation.** Select **Run** in the CTC header and pick a speed (1x, 2x, 5x or 10x). **Pause** stops
   time for every module. The launcher's Simulation Clock panel shows the shared time and which modules receive it.
6. **Monitor.** Follow trains in CTC (*Dispatched Trains* and the track map), movement permissions in the Track
   Controller, block occupancy and stations in the Track Model, and train state in the Train Model and the Train
   Controller's Main UI.
7. **Reset.** **Reset Clock** returns the clock to the start time. **Reset System** clears trains, schedules and
   requests in all five modules and returns the clock to the start time, paused at 1x. All five modules must be
   running for it to complete.

### Presentation Mode

Presentation Mode adds a thin navigation bar across the top of the screen for switching between the module windows,
like tabs. It only moves the existing windows: nothing is started, restarted or paused, so the simulation and all
communication carry on while you switch.

1. Select **Launch All Modules** and wait for the five windows to open.
2. Select **Presentation Mode** in the launcher. The bar appears on the display the launcher is on, so move the
   launcher to the projector first if needed.
3. Select **CTC**, **Track Controller**, **Track Model**, **Train Model** or **Train Controller**. That module's
   window comes to the front beneath the bar, and its button is highlighted. Modules that are not running are
   greyed out.
4. Select **Exit Presentation** on the bar (or **Exit Presentation Mode** in the launcher). The bar closes, and the
   windows return to where they were. Every module keeps running.

Presentation Mode is designed for 1920×1080 at 100% display scaling. At higher scaling, a module window that is
larger than the space left under the bar can extend behind the taskbar.

Train IDs with odd numbers are software-controlled. Even-numbered trains are assigned to the Raspberry Pi hardware
controller and hold a fail-safe emergency brake when no Pi is connected, so use odd IDs for software-only operation.

## Architecture

The system is a modular C#/.NET WPF solution. Each subsystem has a `.Core` library (domain and simulation logic)
and a `.Wpf` application (user interface), and each application runs as its own Windows process.

```
                    Launcher  (starts the modules; hosts the shared simulation clock)
                       │  time updates to CTC, Track Model, Train Model
    CTC Office ◄──► Track Controller ◄──► Track Model ◄──► Train Model ◄──► Train Controller
                       ┊ TCP (optional)                                         ┊ TCP (optional)
                 Raspberry Pi wayside                                Raspberry Pi train controller
```

- Messages between modules are defined in the shared `TrainControl.Contracts` project. Modules never reference
  each other's internal code.
- Local communication uses Windows named pipes (`TrainControl.Common/Communication`).
- The launcher hosts the one authoritative simulation clock. CTC is the only module that may control it. Every other
  module consumes time and never changes it.
- The optional Raspberry Pi links use TCP/IP over a direct Ethernet connection.

Details: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Optional hardware

The standard system runs entirely in software. Two parts can optionally run on a Raspberry Pi: a Track Controller
territory (`TrackController.Pi`) and the hardware train controller for the even-numbered trains
(`TrainController.Hardware.Pi`). Setup, deployment and network configuration are described in their READMEs (linked
below) and in the [hardware verification checklist](Documentation/WP3_Presentation_Readiness/Hardware_Verification_Checklist.md).

## Testing

The automated tests use MSTest. From the repository root:

```powershell
dotnet test TrainControlSystem.sln
```

| Project | Covers |
| --- | --- |
| `tests/TrainControl.Tests` | Core logic of every subsystem and the shared libraries |
| `tests/TrackController.Tests` | Wayside logic, PLC interpreter and territory runtime |
| `tests/CTC.Wpf.Tests`, `tests/TrackModel.Wpf.Tests`, `tests/TrackController.Wpf.Tests`, `tests/TrainController.Wpf.Tests` | View models and UI behaviour (Windows only) |
| `tests/Launcher.Tests` | Launcher module list and Presentation Mode window layout and navigation (Windows only) |
| `tests/Integration.Tests` | Production modules end to end over isolated pipes (long-running) |

A single project can be run with, for example, `dotnet test tests/TrainControl.Tests`. Close all module windows
before running the integration tests, because heavy CPU load affects their timing.

## Known limitations

- The installer built by `deploy\BuildRelease.ps1` is not code-signed, so Windows SmartScreen warns when it is
  first run.
- The launcher tracks only the modules it started. A module started separately (from Visual Studio, for example)
  shows as Stopped, and launching it again from the launcher starts a second copy.
- Issues found during final acceptance testing, with workarounds, are listed in
  [Remaining_Issues.md](Documentation/WP3_Presentation_Readiness/Remaining_Issues.md).

## Documentation

- [Architecture and technical reference](docs/ARCHITECTURE.md): process model, simulation clock, system reset,
  ticket sales, project conventions
- [Live integration guide](docs/integration/LIVE_INTEGRATION_GUIDE.md): message flow, dispatch, occupancy,
  authority, signals, switches
- [Failure recovery demonstration](docs/integration/FAILURE_RECOVERY_DEMO.md) ·
  [Throughput demonstration](docs/integration/THROUGHPUT_DEMO.md)
- [Presentation runbook](Documentation/WP3_Presentation_Readiness/Presentation_Runbook.md) and
  [acceptance-testing results](Documentation/WP3_Presentation_Readiness/README.md)
- Subsystems: [CTC](src/CTC/CTC.Core/README.md) · [Track Controller](src/TrackController/TrackController.Wpf/README.md)
  ([territories](src/TrackController/TrackController.Runtime/README.md),
  [PLC language](src/TrackController/TrackController.Core/Control/README.md),
  [Raspberry Pi](src/TrackController/TrackController.Pi/README.md)) ·
  [Track Model](src/TrackModel/README.md) · [Train Controller](src/TrainController/README.md)
  ([Raspberry Pi](src/TrainController/TrainController.Hardware.Pi/README.md))
- Shared libraries: [Contracts](src/Shared/TrainControl.Contracts/README.md) ·
  [Common](src/Shared/TrainControl.Common/README.md)
- UML diagrams: [docs/uml](docs/uml)
