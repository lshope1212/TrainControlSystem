# Hardware verification checklist (presentation laptop + Raspberry Pi)

Nothing in this folder has been verified on the physical Raspberry Pi or the presentation laptop. The automated
dry run (`Wp3PresentationDryRunTests`) runs **both Pi programs in-process on this PC over loopback TCP**: the Track
Controller Pi runtime (`PiRuntimeServer`, the same code `TrackController.Pi` runs) for territory GL-H, and the
hardware Train Controller program (`HardwareControllerServer` + `HardwareRequestHandler`, the same code
`TrainController.Hardware.Pi` runs) for Train 002. That proves the protocols, the routing of Train 002 to the
hardware backend and the fail-safe logic. It does **not** prove networking, ARM builds, systemd services, cable
re-plug behaviour, timing on the Pi, or the dock/projector interaction. Every item below needs a person at the
real hardware. Tick each one on the day before the recording, with the projector connected.

Record for each item: date, who, result, and a photo/screenshot where useful (save it in `Test_Evidence/`).

## A. Build and deployment (same commit everywhere)

| # | Check | How | Expected | Done |
| --- | --- | --- | --- | --- |
| A1 | Windows build is from the presentation commit | `git log -1 --oneline` on the laptop; `dotnet build TrainControlSystem.sln -c Debug` | 0 errors | ☐ |
| A2 | Train Controller Pi program published from the same commit | `dotnet publish src/TrainController/TrainController.Hardware.Pi -c Release -r linux-arm64 --self-contained true -p:PublishReadyToRun=true -o publish/pi`, then `scp -r publish/pi <user>@192.168.50.2:~/train-controller` | Copy succeeds; old process stopped before copying | ☐ |
| A3 | Track Controller Pi program published from the same commit | `dotnet publish src/TrackController/TrackController.Pi -c Release -r linux-arm64 --self-contained true -p:PublishReadyToRun=true -o publish/track-controller-pi`, then `scp -r publish/track-controller-pi/* <user>@192.168.50.2:~/track-controller/` | Copy succeeds | ☐ |
| A4 | Protocol versions match | Start both; watch the Windows logs | Train Controller: no "Version error"; Track Controller: GL-H connects (protocol 11) | ☐ |

## B. Network

| # | Check | How | Expected | Done |
| --- | --- | --- | --- | --- |
| B1 | Laptop wired adapter | `ipconfig` | 192.168.50.1 / 255.255.255.0, no gateway | ☐ |
| B2 | Pi address | on the Pi: `ip addr show eth0` | 192.168.50.2/24 | ☐ |
| B3 | Reachability | `ping 192.168.50.2` (laptop) | Replies < 2 ms | ☐ |
| B4 | Ports open | `Test-NetConnection 192.168.50.2 -Port 5050` and `-Port 11405` | `TcpTestSucceeded : True` for both | ☐ |
| B5 | Power settings | Device Manager → wired adapter → Power Management: "allow the computer to turn off this device" OFF; USB selective suspend OFF; laptop never sleeps on AC | Settings saved | ☐ |
| B6 | Modern Standby cannot interrupt | Leave the system running 15 min with the lid open, screen on | No disconnect; Windows event log has no Kernel-Power 506/507 during the run | ☐ |

## C. Services on the Pi (start at boot)

| # | Check | How | Expected | Done |
| --- | --- | --- | --- | --- |
| C1 | Units exist and are enabled | `systemctl is-enabled train-controller track-controller` | `enabled` twice | ☐ |
| C2 | Both start at boot | Power-cycle the Pi, wait 60 s, `systemctl status train-controller track-controller` | Both `active (running)`; Train Controller listening on 5050, Track Controller on 11405 bound to 192.168.50.2 | ☐ |
| C3 | Track Controller unit command line | `systemctl cat track-controller` | `ExecStart=.../TrackController.Pi --port 11405` | ☐ |
| C4 | Fallback commands work | `sudo systemctl stop train-controller` / `sudo systemctl start train-controller` | Train 002 fails safe within ~0.2-0.5 s of the stop; reconnects within the 2 s reconnect interval after the start | ☐ |

## D. Track Controller territory on the Pi (GL-H, crossing GREEN-108)

| # | Check | How | Expected | Done |
| --- | --- | --- | --- | --- |
| D1 | Load the demo deployment | Track Controller → Controller setup → Load layout → **Saved setup file…** → `Documentation/WP3_Presentation_Readiness/Demo_Assets/wp3-green-pi.deployment.json` | Status "loaded"; 16 waysides; GL-H shows **Pi 192.168.50.2:11405** | ☐ |
| D2 | GL-H connected | Wayside territories list | GL-H connected, PLC valid, fresh feedback for GREEN-102..109 | ☐ |
| D3 | Train passes GREEN-108 under the Pi | Run the presentation to Scenario 2 step 4 | Crossing GREEN-108 closes before Train 001 reaches it and opens after it has passed; no authority emergency brake at the GREEN-101/102 or GREEN-109/110 territory boundaries | ☐ |
| D4 | Pi territory loss is fail-safe | With no train in GREEN-100..110: `sudo systemctl stop track-controller` | GL-H unavailable in the Track Controller; CTC shows GREEN-102..109 stale/Unknown; no authority is granted into GL-H; other territories unaffected | ☐ |
| D5 | Pi territory recovery | `sudo systemctl start track-controller` | GL-H reconnects, fresh feedback; trains can again be granted through GREEN-108 | ☐ |
| D6 | Optional LEDs (if fitted, BCM 17/27/22) | Watch during D3 | LEDs follow the documented meanings | ☐ |

## E. Hardware Train Controller (Train 002)

| # | Check | How | Expected | Done |
| --- | --- | --- | --- | --- |
| E1 | Endpoint configuration | `src/TrainController/TrainController.Wpf/bin/Debug/net10.0-windows/appsettings.json` | `"Host": "192.168.50.2"`, `"Port": 5050`; Test Mode off | ☐ |
| E2 | Train 002 is really on the Pi | Train Controller → select TRAIN-002 | Header badge **HW**; Status: Pi link **Active**; the Pi console logs requests for TRAIN-002 | ☐ |
| E3 | No silent software fallback | With the Pi service stopped, dispatch Train 002 | Train 002 stays in fail-safe (EB, power 0, PI LINK lamp red); it does **not** move | ☐ |
| E4 | Cable pull while Train 002 moves | Pull the Pi Ethernet cable | Train 002: PI LINK lamp red, fail-safe emergency brake within the 200 ms request timeout; **Train 001 keeps running** (no new emergency brake) | ☐ |
| E5 | Cable re-plug recovery | Re-plug; wait ~5 s (link reconnect every 2 s; Windows adapter re-negotiation can take longer); press **Reset failures** on TRAIN-002 once stopped | PI LINK green; fail-safe clears; Train 002 resumes under the Pi with fresh authority | ☐ |
| E6 | Re-plug with HDMI on the dock | Repeat E4/E5 with the projector on the dock (if that is the presentation setup) | Same as E4/E5. If the link does not return within ~10 s, use the `systemctl stop/start` fallback in the runbook | ☐ |
| E7 | Track Controller link also recovers after the cable pull | During E4/E5 watch GL-H | GL-H drops (fail-safe, no authority into GREEN-102..109) and reconnects after the re-plug | ☐ |
| E8 | Pi timing at 10x | Run Scenario 1 step 14 (10x) with Train 002 moving | No Pi timeouts / Faulted state at 10x (the request timeout is 200 ms wall time) | ☐ |

## F. Reset with hardware

| # | Check | How | Expected | Done |
| --- | --- | --- | --- | --- |
| F1 | Reset System with the Pi connected | CTC → Reset System → OK | Launcher shows all five modules confirmed; the Train Controller resets the Pi train states; GL-H is reloaded clean (no request, not in maintenance) | ☐ |
| F2 | Reset System with the Pi disconnected | Pull the cable, Reset System | Record what happens (expected: Train Controller still confirms; Pi state reset is queued until reconnect; GL-H stays unavailable). Re-plug and confirm GL-H and Train 002 recover | ☐ |
| F3 | Dispatch Train 002 after a reset | Reload the schedule, Automatic Mode | Train 002 is dispatched and driven by the Pi again | ☐ |

## G. Presentation PC

| # | Check | How | Expected | Done |
| --- | --- | --- | --- | --- |
| G1 | Projector resolution | Display settings | 1920×1080 at 60 Hz; all five module windows readable | ☐ |
| G2 | Window layout agreed | Arrange the five windows (the Launcher is not tabbed) | Same layout used in every scenario | ☐ |
| G3 | Full run timing | Follow `Presentation_Runbook.md` end to end once | Total ≤ the slot; note the time of each scenario | ☐ |
| G4 | Second run after Reset System | Reset System, repeat | Works the second time without restarting any program | ☐ |
