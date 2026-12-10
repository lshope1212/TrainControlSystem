# Release build and installer

This folder builds the customer distribution of the Train Control System: a Windows installer, the installation
manual, sample schedules and the Raspberry Pi hardware package. Day-to-day development does not use it. The
solution still builds and runs from Visual Studio as before.

## Prerequisites (build machine only)

| Tool | Needed for | Install |
|------|------------|---------|
| .NET SDK 10 or later | Building and publishing | Same SDK as for development |
| Inno Setup 6 | Compiling `TrainControlSystem_Setup.exe` | `winget install JRSoftware.InnoSetup` |
| pandoc and Microsoft Edge | Only with `-BuildManual`, to regenerate the manual | `winget install JohnMacFarlane.Pandoc` |

The customer's PC needs none of these. The installed applications are self-contained.

## Build a release

From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File deploy\BuildRelease.ps1
```

| Option | Effect |
|--------|--------|
| `-Version 1.2.0` | Version shown by the installer and in Apps & features (default `1.0.0`). |
| `-BuildManual` | Regenerates `manual\Installation_Manual.docx` and `.pdf` from the Markdown source first. |
| `-RunTests` | Runs `dotnet test` on the solution after the Release build. |
| `-SkipHardware` | Skips the Raspberry Pi package. |
| `-IsccPath <path>` | Path of `ISCC.exe` if Inno Setup is not in a standard location. |

The script:

1. Validates the tools.
2. Restores and builds the solution in Release.
3. Publishes the launcher and the five module applications as self-contained `win-x64` builds, with no single-file
   or trimming.
4. Merges them into one installation layout.
5. Publishes the two Raspberry Pi programs for `linux-arm64`.
6. Compiles the installer.

A full build takes about 4 minutes.

## Output

Everything goes to `deploy\out\` (git-ignored). The distribution is in `deploy\out\dist\`:

```
TrainControlSystem_Setup.exe            Windows installer (Full / Custom)
TrainControlSystem_Hardware_Setup.zip   Raspberry Pi programs + HARDWARE_SETUP.txt
Installation_Manual.pdf / .docx
Sample Schedules\
User Documentation\                     only if deploy\user-docs contains files
```

## Folder layout

| Path | Contents |
|------|----------|
| `BuildRelease.ps1` | The release build. The list of applications, the sample schedules and the preserved configuration files are defined at the top. |
| `installer\TrainControlSystem.iss` | Inno Setup script: installation types, components, shortcuts, uninstall. It includes the file lists that `BuildRelease.ps1` generates in `out\stage`, so it is compiled through the script. |
| `manual\` | Installation manual: Markdown source, screenshots, `Build-Manual.ps1`, and the generated `.docx` and `.pdf` (committed). |
| `hardware\HARDWARE_SETUP.txt` | Quick guide placed in the Raspberry Pi package. |
| `user-docs\` | Optional drop-in folder for user help documents to ship with the installer (see its README). |

## How the installation is organised

- All applications are installed into **one folder** and share a single copy of the .NET runtime. The launcher
  finds the module executables next to itself (the existing fallback in `ModuleLauncherService`), so the
  launcher's code has no install-specific paths.
- `BuildRelease.ps1` assigns every published file to the components that use it:
  - Files used by the launcher, which includes the runtime, go to the always-installed launcher component.
  - Files that are identical across modules are installed once.
  - Files that differ between two modules stop the build, so they can never silently overwrite each other.
- Components: the launcher is required because it hosts the shared simulation clock. CTC Office, Track Controller,
  Track Model, Train Model, Train Controller, and Documentation and sample schedules are optional.
  - Running setup again with a module cleared removes that module's files and shortcuts.
- `appsettings.json` (Train Controller, Raspberry Pi address) is installed only when absent, so user edits
  survive a reinstall.
- Test projects, the separate test UI applications (`*.TestUI.Wpf`), and `.pdb` files are not shipped.
  - The Train Controller's Start-menu shortcut starts it with `--no-test-ui`, as the launcher does.
- The installer is not code-signed, so Windows SmartScreen warns on first run. Sign `TrainControlSystem_Setup.exe`
  before distributing it widely.

## Common changes

- **New version:** pass `-Version`. Keep `AppId` in the `.iss` file unchanged so that upgrades replace the existing
  installation.
- **Add a module application:**
  1. Add it to `$apps` in `BuildRelease.ps1`.
  2. Add a matching `[Components]` entry and shortcuts in `TrainControlSystem.iss`.
  3. Add it to the launcher's module list.
- **Change the sample schedules:** edit `$sampleSchedules` in `BuildRelease.ps1`. Odd-numbered trains are software
  controlled; even-numbered trains need a Raspberry Pi.
- **Update the manual:**
  1. Edit `manual\Installation_Manual.md` and replace screenshots in `manual\images\` (real screenshots only).
  2. Run `powershell -ExecutionPolicy Bypass -File deploy\manual\Build-Manual.ps1`, or build with `-BuildManual`.
  3. Commit the regenerated `.docx` and `.pdf`.
