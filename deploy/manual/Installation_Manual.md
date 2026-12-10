---
title: Train Control System
subtitle: Installation Manual
date: Version 1.0
lang: en-US
---

# 1. Introduction

This manual explains how to install the Train Control System on a Windows PC, confirm that it works, prepare the
optional Raspberry Pi hardware controllers, and remove the software. Operating the system is covered by the
separate user help documentation.

The system consists of five cooperating desktop applications and a System Launcher:

| Component | Purpose |
|-------------|---------------------------------------------------------------|
| System Launcher | Starts the modules and hosts the shared simulation clock. Always installed. |
| CTC Office | Dispatching, schedules, routing and simulation-time control. |
| Track Controller | Wayside safety logic for switches, signals and crossings; optional Raspberry Pi wayside. |
| Track Model | Track layout, block occupancy, stations and ticket sales. |
| Train Model | Train physics, passengers and on-board systems. |
| Train Controller | Automatic and manual train control; optional Raspberry Pi train controller. |

The distribution contains:

| Item | Use |
|------------------------|-----------------------------------------------------|
| `TrainControlSystem_Setup.exe` | Windows installer for the launcher and all modules. |
| `Installation_Manual.pdf` / `.docx` | This manual. |
| `Sample Schedules` | Schedule files that can be loaded into the CTC Office. |
| `TrainControlSystem_Hardware_Setup.zip` | Raspberry Pi programs. Needed only with physical hardware (section 5). |

Two installation types are available. **Full installation** installs every module, the documentation and the
sample schedules; use it to operate the complete system. **Custom installation** installs only the modules you
select, for example a single module on a workstation used to demonstrate or test that module.

# 2. System Requirements

| Item | Requirement |
|-------------|---------------------------------------------------------------|
| Operating system | Windows 10 or Windows 11, 64-bit (x64). |
| Runtime | None. The .NET runtime is included. Visual Studio, the .NET SDK and Git are not needed. |
| Disk space | About 150 MB for a full installation. |
| Display | 1920 × 1080 or larger recommended. Each module opens its own window. |
| Permissions | None when installing for the current user (the default). Administrator rights to install for all users. |
| Network | None for software-only operation. All modules run on the same PC and communicate locally. |
| Optional hardware | Raspberry Pi 5 with 64-bit Raspberry Pi OS, and an Ethernet cable (or USB-to-Ethernet adapter) to the PC. See section 5. |

> All modules of one system run on the same PC. Only the optional Raspberry Pi controllers run on separate hardware.

# 3. Full System Installation

1. **Obtain the installer.** Copy `TrainControlSystem_Setup.exe` from the distribution to the PC, for example to
   the *Downloads* folder.
2. **Run the installer.** Double-click `TrainControlSystem_Setup.exe`. If Windows shows *Windows protected your
   PC*, select **More info**, then **Run anyway** (the installer is not digitally signed).
3. **Choose the installation mode.** Select **Install for me only** (recommended; no administrator rights needed).
   **Install for all users** installs to *Program Files* and requires administrator rights.

   ![Installation mode](images/01-install-mode.png){width=30%}

4. On the **Welcome** page, select **Next**.
5. **Select the installation location.** The default folder is `%LOCALAPPDATA%\Programs\Train Control System`
   (for all users: `C:\Program Files\Train Control System`). Select **Browse...** to choose another folder, for
   example `C:\Train Control System` as shown below, then **Next**. Folder names may contain spaces.

   ![Select Destination Location](images/02-destination.png){width=42%}

6. **Select Full installation.** On the **Select Components** page keep **Full installation**, then select **Next**.

   ![Select Components: Full installation](images/03-components-full.png){width=44%}

7. **Choose the shortcuts.** A desktop shortcut for the System Launcher is selected by default; desktop shortcuts
   for the installed modules are optional. Select **Next**, review the **Ready to Install** summary, then select
   **Install**.
8. **Complete the installation.** On the last page keep **Start the System Launcher** selected and select
   **Finish**.
9. **Open the launcher.** Later, open it from **Start → Train Control System → Train Control System Launcher** or
   from the **Train Control System** desktop shortcut.
10. **Launch the system.** Select **Launch All Modules**. A window opens for each installed module and its status
    changes to **Running**. The simulation clock starts paused at 12:00:00; start it with **Run** in the launcher
    or in the CTC Office header.

    ![System Launcher after Launch All Modules](images/04-launcher-full.png){width=54%}

The Start-menu folder **Train Control System** contains the launcher, a shortcut for each installed module, this
manual and **Uninstall Train Control System**. The installation folder also contains `Documentation` and
`Sample Schedules`.

# 4. Individual Module Installation

1. Run `TrainControlSystem_Setup.exe` and continue to the **Select Components** page (section 3, steps 2–5).
2. **Select Custom installation** in the list at the top of the page.
3. **Select the modules** to install and clear the others. The **System Launcher and shared simulation clock** is
   always installed, because it provides the simulation time that every module follows. **Documentation and
   sample schedules** is optional.

   ![Select Components: Custom installation of the CTC Office](images/05-components-custom.png){width=44%}

4. **Install the selected components.** Select **Next**, choose the shortcuts, then **Install** and **Finish**.
5. **Launch individual applications.** In the System Launcher select **Launch** next to a module, or **Launch All
   Modules** to start every installed module. Modules that are not installed are dimmed, marked **Not installed**
   and cannot be launched. Each installed module also has its own Start-menu shortcut.

   ![System Launcher after a Custom installation of the CTC Office](images/06-launcher-custom.png){width=54%}

To add or remove modules later, run `TrainControlSystem_Setup.exe` again: the previous selection is preselected,
and modules you clear are removed.

**Standalone operation.** No module needs another module in order to start, so any combination can be installed.
A module only receives live information from the modules it communicates with; start the System Launcher first so
that it receives simulation time.

| Module | On its own | Needs for full operation |
|-------------|----------------------------------|----------------------------------|
| CTC Office | Opens and controls the simulation clock. Shows *No track layout loaded* and keeps retrying until the Track Model runs. | Track Model (layout, occupancy), Track Controller (dispatch, authority). |
| Track Controller | Opens with its 16 wayside territories; blocks show *Unknown* until track feedback arrives. | CTC Office (route requests), Track Model (feedback). |
| Track Model | Opens with the Blue, Red and Green Lines; failures can be injected. | Track Controller (commands), Train Model (train positions). |
| Train Model | Opens; trains appear when they are dispatched. | Track Model and Train Controller. |
| Train Controller | Opens its Main UI; the **Test UI** button allows testing without a Train Model. | Train Model (train state). |

A module started from its Start-menu shortcut is not tracked by the launcher: the launcher shows it as **Stopped**
and **Launch** would start a second copy. To run the complete system, start the modules from the launcher.

# 5. Hardware Controller Setup

*Required only when physical Raspberry Pi hardware is used.* Without hardware the system runs entirely on the PC:
use odd-numbered trains and keep all wayside territories on the PC.

**How hardware support is packaged.** The hardware controllers use the same Windows applications as the software
controllers, so there is no separate Windows component to install:

- **Train Controller:** TRAIN-001, -003, -005, -007 and -009 are always controlled in software; TRAIN-002, -004,
  -006, -008 and -010 are always controlled by the Raspberry Pi train controller. Without a connected Pi the
  even-numbered trains hold a fail-safe emergency brake.
- **Track Controller:** each wayside territory runs either on the PC (the default) or on the Raspberry Pi, selected
  in the Track Controller (section 5.4).

`TrainControlSystem_Hardware_Setup.zip` contains `train-controller` (TCP port 5050) and `track-controller` (TCP
port 11405): self-contained programs for 64-bit Raspberry Pi OS (no .NET installation needed on the Pi). Always use
the hardware package from the same release as the Windows installer.

## 5.1 Prepare the Raspberry Pi

1. Install **64-bit Raspberry Pi OS** with Raspberry Pi Imager. Create a user account and enable SSH.
2. Connect the Pi to the PC with an Ethernet cable (or a USB-to-Ethernet adapter on the PC).
3. On the Pi, give the Ethernet interface the fixed address `192.168.50.2` (replace `eth0` if
   `nmcli device status` shows another name):

```
sudo nmcli connection add type ethernet ifname eth0 con-name track-controller-direct ipv4.method manual ipv4.addresses 192.168.50.2/24 ipv4.never-default yes ipv6.method disabled
sudo nmcli connection up track-controller-direct
```

## 5.2 Configure the PC network

1. Open **Settings → Network & internet → Ethernet** for the adapter connected to the Pi, and select **Edit** next
   to **IP assignment**.
2. Select **Manual**, turn on **IPv4**, and enter IP address `192.168.50.1` and subnet mask `255.255.255.0`. Leave
   gateway and DNS empty and select **Save** (administrator rights may be required).
3. Test the link in PowerShell: `ping 192.168.50.2`, then `ssh <user>@192.168.50.2`.

The PC connects to the Pi as a client, so no Windows firewall rule is needed.

## 5.3 Copy and start the programs on the Pi

Extract `TrainControlSystem_Hardware_Setup.zip` on the PC. In PowerShell, in the extracted folder (replace `<user>`
with the Pi user name; stop running copies on the Pi before replacing their files):

```
ssh <user>@192.168.50.2 "mkdir -p ~/train-controller ~/track-controller"
scp -r train-controller/* <user>@192.168.50.2:~/train-controller/
scp -r track-controller/* <user>@192.168.50.2:~/track-controller/
```

Then, on the Pi, in two SSH terminals:

```
chmod +x ~/train-controller/TrainController.Hardware.Pi ~/track-controller/TrackController.Pi
~/train-controller/TrainController.Hardware.Pi --port 5050
~/track-controller/TrackController.Pi --port 11405
```

To start the programs automatically at boot, set them up as systemd services as shown in `HARDWARE_SETUP.txt` in
the hardware package. The package's `docs` folder describes all program options and the optional wayside indicator
LEDs.

## 5.4 Connect the Windows applications

**Train Controller.** The Pi address is set in `appsettings.json` in the installation folder (`"Host":
"192.168.50.2"` and `"Port": 5050` under `HardwareLink`), which matches this section. To change it, edit the file
with a text editor and restart the Train Controller; running the installer again keeps your edits. When an
even-numbered train runs, the Train Controller shows **Pi link: Active** for it.

**Track Controller.** For each territory that should run on the Pi:

1. Turn on **Maintenance mode** and open **Controller setup → Wayside territories**.
2. Select the territory. Set **Run this territory on** to **Pi**, **Pi IP address** to `192.168.50.2` and **Port**
   to `11405`.
3. Select **Apply changes**; the PC sends the territory configuration and its PLC program to the Pi. Optionally
   select **Save setup** to keep the assignment.
4. Leave maintenance mode. The territory inspector shows that the territory runs on the Pi.

Each additional territory on the same Pi needs its own `TrackController.Pi` process and port, for example
`--port 11406 --status-file ~/track-controller/status-11406.json`.

# 6. Installation Verification

1. **Start → Train Control System** contains the launcher and a shortcut for each module you installed.
2. Start the **Train Control System Launcher**. Installed modules show **Stopped**; others show **Not installed**.
3. Select **Launch All Modules**. A window opens for each installed module and its status changes to **Running**.
4. Under **Clock delivery**, the launcher shows **receiving** for each installed module that follows the clock
   (CTC, Train Model, Track Model).
5. Select **Run**: the system time advances in the launcher and in the CTC Office. Select **Pause**.
6. Full installation: the CTC Office shows the track layout received from the Track Model, and the Track
   Controller status bar shows **CTC: connected · Track Model: connected**.
7. Full installation, end-to-end check: in the CTC Office select **Green Line**, enter `09:00:00` and select
   **Set Time**. Select **Upload Schedule**, open `Sample Schedules\GreenScenarioA_SingleDestination.csv`, then
   select **Queue Schedule**, **10x** and **Run**. Within about a minute Train 001 appears under **Running Trains**
   in the Train Model and moves along the Green Line. Then select **Reset System** in the launcher: its status bar
   reports that every module confirmed the reset.
8. With hardware: an even-numbered train shows **Pi link: Active** in the Train Controller when it runs, and a Pi
   territory shows as connected in the Track Controller.

# 7. Troubleshooting

| Problem | Solution |
|-------------------------------|------------------------------------------------------|
| *Windows protected your PC* when starting the installer | Select **More info → Run anyway**. The installer is not digitally signed. |
| Setup reports that applications are using files | Let Setup close them, or close all Train Control System windows (including the launcher) and continue. |
| A module shows **Not installed** | Run the installer again, select **Custom installation** and select the module. |
| A module does not open, or the launcher shows an error | Run the installer again with the same selection to repair the installation. |
| The CTC Office clock does not advance | Start the System Launcher; it hosts the simulation clock. Only one launcher can run at a time. |
| The CTC Office shows no track, or blocks stay *Unknown* | The Track Model (and, for occupancy, the Track Controller) must be running. Use **Launch All Modules**. |
| **Reset System** does not complete | All five modules must be running. |
| A module runs twice | Close the extra window. Modules started from the Start menu are not tracked by the launcher. |
| A setup or `appsettings.json` cannot be saved | The software was installed for all users in *Program Files*. Edit as administrator, or reinstall for the current user. |
| Train Controller: **Pi link Disconnected** | Check that the Pi program runs, that `ping 192.168.50.2` answers, and Host/Port in `appsettings.json`. |
| Train Controller: **Pi link Faulted** or a version error | Check the cable and the Pi log. A version error means the Pi package is from another release: copy the matching package. |
| Even-numbered trains do not move | Expected without a Pi: they hold a fail-safe brake. Use odd-numbered trains. |
| A Pi territory is unavailable in the Track Controller | Check that `TrackController.Pi` runs with the port entered in the Track Controller and that the PC reaches `192.168.50.2`. |

# 8. Uninstallation

1. Close all Train Control System windows, including the launcher.
2. Open **Settings → Apps → Installed apps**, select **Train Control System**, then **Uninstall**. Alternatively use
   **Start → Train Control System → Uninstall Train Control System**, or **Programs and Features** in Control Panel.
3. Confirm. The programs, shortcuts and installation folder are removed; files saved elsewhere, such as exported
   layouts or schedules, are kept.
4. With hardware, stop the programs on the Pi (`sudo systemctl disable --now train-controller track-controller` if
   they run as services) and delete `~/train-controller` and `~/track-controller`.

To reinstall, run `TrainControlSystem_Setup.exe` again.
