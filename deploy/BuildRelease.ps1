<#
.SYNOPSIS
    Builds the Train Control System release package: TrainControlSystem_Setup.exe, the installation manual,
    sample schedules and the Raspberry Pi hardware package.

.DESCRIPTION
    1. Validates the build tools (.NET SDK 10 or later, Inno Setup 6).
    2. Restores the solution.
    3. Builds the whole solution in Release.
    4. Publishes the launcher and the five module applications (self-contained, win-x64).
    5. Stages them into one shared installation folder and assigns every file to the installer component(s)
       that need it.
    6. Collects the documentation and sample schedules.
    7. Publishes the two Raspberry Pi programs (linux-arm64) into the hardware setup package.
    8. Compiles the installer with Inno Setup.
    9. Reports the result and the location of the generated files.

    Output (never committed): deploy\out\dist

.PARAMETER Version
    Product version written into the installer (default 1.0.0).

.PARAMETER IsccPath
    Full path of ISCC.exe if Inno Setup 6 is not installed in a standard location.

.PARAMETER SkipHardware
    Do not build the Raspberry Pi hardware package.

.PARAMETER BuildManual
    Regenerate Installation_Manual.docx and .pdf from deploy\manual\Installation_Manual.md first
    (needs pandoc and Microsoft Edge). Without it the committed manual files are packaged.

.PARAMETER RunTests
    Run the automated tests (dotnet test) after the Release build.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File deploy\BuildRelease.ps1
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [string]$IsccPath,
    [switch]$SkipHardware,
    [switch]$BuildManual,
    [switch]$RunTests
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3

$deployRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent $deployRoot
$solution = Join-Path $repoRoot 'TrainControlSystem.sln'
$outRoot = Join-Path $deployRoot 'out'
$publishRoot = Join-Path $outRoot 'publish'
$stageRoot = Join-Path $outRoot 'stage'
$distRoot = Join-Path $outRoot 'dist'
$hardwareStage = Join-Path $outRoot 'hardware\TrainControlSystem_Hardware_Setup'
$manualRoot = Join-Path $deployRoot 'manual'
$installerScript = Join-Path $deployRoot 'installer\TrainControlSystem.iss'
$windowsRuntime = 'win-x64'
$piRuntime = 'linux-arm64'

# The production applications. Test UIs, test projects and development tools are never published.
# Component names must match [Components] in installer\TrainControlSystem.iss.
$applications = @(
    [pscustomobject]@{ Component = 'launcher';        Exe = 'TrainControlSystem.Launcher.Wpf.exe'; Project = 'src\Launcher\TrainControlSystem.Launcher.Wpf\TrainControlSystem.Launcher.Wpf.csproj' }
    [pscustomobject]@{ Component = 'ctc';             Exe = 'CTC.Wpf.exe';             Project = 'src\CTC\CTC.Wpf\CTC.Wpf.csproj' }
    [pscustomobject]@{ Component = 'trackcontroller'; Exe = 'TrackController.Wpf.exe'; Project = 'src\TrackController\TrackController.Wpf\TrackController.Wpf.csproj' }
    [pscustomobject]@{ Component = 'trackmodel';      Exe = 'TrackModel.Wpf.exe';      Project = 'src\TrackModel\TrackModel.Wpf\TrackModel.Wpf.csproj' }
    [pscustomobject]@{ Component = 'trainmodel';      Exe = 'TrainModel.Wpf.exe';      Project = 'src\TrainModel\TrainModel.Wpf\TrainModel.Wpf.csproj' }
    [pscustomobject]@{ Component = 'traincontroller'; Exe = 'TrainController.Wpf.exe'; Project = 'src\TrainController\TrainController.Wpf\TrainController.Wpf.csproj' }
)

# Raspberry Pi programs: published for 64-bit Raspberry Pi OS into the hardware package, not the Windows installer.
$piPrograms = @(
    [pscustomobject]@{ Folder = 'train-controller'; Project = 'src\TrainController\TrainController.Hardware.Pi\TrainController.Hardware.Pi.csproj' }
    [pscustomobject]@{ Folder = 'track-controller'; Project = 'src\TrackController\TrackController.Pi\TrackController.Pi.csproj' }
)

# Configuration files a user may edit after installation (for example the Raspberry Pi address). They are
# installed only when absent, so running setup again keeps the edits.
$preserveOnReinstall = @('appsettings.json')

# Sample schedules for the CTC Office: single-train Green Line schedules that run without Raspberry Pi hardware.
$sampleSchedules = @(
    'src\CTC\CTC.Wpf\SampleData\GreenScenarioA_SingleDestination.csv'
    'src\CTC\CTC.Wpf\SampleData\GreenScenarioB_MultipleDestinations.csv'
)

function Write-Step([string]$Text)
{
    Write-Host ''
    Write-Host "==> $Text" -ForegroundColor Cyan
}

function Invoke-Tool([string]$File, [string[]]$Arguments)
{
    & $File @Arguments
    if ($LASTEXITCODE -ne 0)
    {
        throw "'$File $($Arguments -join ' ')' failed with exit code $LASTEXITCODE."
    }
}

function Find-Iscc
{
    if ($IsccPath)
    {
        if (-not (Test-Path -LiteralPath $IsccPath)) { throw "ISCC.exe not found at '$IsccPath'." }
        return (Resolve-Path -LiteralPath $IsccPath).Path
    }

    $onPath = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }

    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    foreach ($candidate in $candidates)
    {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { return $candidate }
    }

    throw 'Inno Setup 6 (ISCC.exe) was not found. Install it from https://jrsoftware.org/isinfo.php (or: winget install JRSoftware.InnoSetup), or pass -IsccPath.'
}

function Reset-Directory([string]$Path)
{
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force }
    New-Item -ItemType Directory -Path $Path -Force | Out-Null
}

function Get-RelativePath([string]$Root, [string]$FullName)
{
    return $FullName.Substring($Root.TrimEnd('\').Length + 1)
}

$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
try
{
    # ------------------------------------------------------------------ 1. Tools
    Write-Step 'Validating build tools'
    if (-not (Get-Command 'dotnet' -ErrorAction SilentlyContinue))
    {
        throw '.NET SDK not found. Install the .NET 10 SDK (or later) from https://dotnet.microsoft.com/download.'
    }
    $sdkMajors = @(& dotnet --list-sdks | ForEach-Object { [int]($_ -split '\.')[0] })
    if (-not ($sdkMajors | Where-Object { $_ -ge 10 }))
    {
        throw ".NET SDK 10 or later is required (found: $((& dotnet --list-sdks) -join '; '))."
    }
    Write-Host "dotnet SDK: $((& dotnet --version))"
    $iscc = Find-Iscc
    Write-Host "Inno Setup: $iscc"
    if (-not (Test-Path -LiteralPath $solution)) { throw "Solution not found: $solution" }

    if ($BuildManual)
    {
        Write-Step 'Regenerating the installation manual'
        & (Join-Path $manualRoot 'Build-Manual.ps1')
    }
    foreach ($manualFile in 'Installation_Manual.docx', 'Installation_Manual.pdf')
    {
        if (-not (Test-Path -LiteralPath (Join-Path $manualRoot $manualFile)))
        {
            throw "deploy\manual\$manualFile is missing. Run with -BuildManual to generate it."
        }
    }

    Reset-Directory $outRoot
    New-Item -ItemType Directory -Path $publishRoot, $stageRoot, $distRoot -Force | Out-Null

    # ------------------------------------------------------------------ 2-3. Restore and build
    Write-Step 'Restoring dependencies'
    Invoke-Tool 'dotnet' @('restore', $solution, '--nologo')

    Write-Step 'Building the solution (Release)'
    Invoke-Tool 'dotnet' @('build', $solution, '-c', 'Release', '--no-restore', '--nologo', '-v', 'minimal')

    if ($RunTests)
    {
        Write-Step 'Running the automated tests'
        Invoke-Tool 'dotnet' @('test', $solution, '-c', 'Release', '--no-build', '--nologo')
    }

    # ------------------------------------------------------------------ 4. Publish
    # Self-contained (no .NET installation needed on the customer PC). No single-file, trimming or
    # ReadyToRun: the applications run exactly as they do from a normal build.
    foreach ($app in $applications)
    {
        Write-Step "Publishing $($app.Exe)"
        Invoke-Tool 'dotnet' @(
            'publish', (Join-Path $repoRoot $app.Project), '-c', 'Release', '-r', $windowsRuntime,
            '--self-contained', 'true', '-p:PublishSingleFile=false', '-p:PublishTrimmed=false',
            '-p:PublishReadyToRun=false', '-o', (Join-Path $publishRoot $app.Component), '--nologo', '-v', 'minimal')
        if (-not (Test-Path -LiteralPath (Join-Path (Join-Path $publishRoot $app.Component) $app.Exe)))
        {
            throw "Publishing did not produce $($app.Exe)."
        }
    }

    # ------------------------------------------------------------------ 5. Stage one shared folder
    # Every application is installed into the same folder, so each file is staged once and assigned to the
    # components that use it. Files the launcher uses (the .NET runtime and shared libraries) always install,
    # because the launcher is a required component. Two applications must never ship different files with the
    # same name.
    Write-Step 'Staging the installation folder'
    $owners = @{}
    $hashes = @{}
    $relativeNames = @{}
    $sourcePaths = @{}
    foreach ($app in $applications)
    {
        $appRoot = Join-Path $publishRoot $app.Component
        foreach ($file in Get-ChildItem -LiteralPath $appRoot -Recurse -File | Where-Object { $_.Extension -ne '.pdb' })
        {
            $relative = Get-RelativePath $appRoot $file.FullName
            $key = $relative.ToLowerInvariant()
            $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            if ($hashes.ContainsKey($key))
            {
                if ($hashes[$key] -ne $hash)
                {
                    throw "File conflict: '$relative' differs between '$($owners[$key] -join ', ')' and '$($app.Component)'."
                }
                $owners[$key] = @($owners[$key]) + $app.Component
            }
            else
            {
                $hashes[$key] = $hash
                $owners[$key] = @($app.Component)
                $relativeNames[$key] = $relative
                $sourcePaths[$key] = $file.FullName
            }
        }
    }

    $groups = @{}
    foreach ($key in $owners.Keys)
    {
        $relative = $relativeNames[$key]
        $componentList = @($owners[$key] | Sort-Object -Unique)
        if ($componentList -contains 'launcher')
        {
            $group = 'shared'
            $expression = 'launcher'
        }
        else
        {
            $group = $componentList -join '+'
            $expression = $componentList -join ' or '
        }

        $preserve = ($preserveOnReinstall -contains $relative)
        if ($preserve) { $group = "$group.config" }

        if (-not $groups.ContainsKey($group))
        {
            $groups[$group] = [pscustomobject]@{ Name = $group; Expression = $expression; Preserve = $preserve; Count = 0 }
        }
        $groups[$group].Count++

        $destination = Join-Path (Join-Path $stageRoot "app\$group") $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath $sourcePaths[$key] -Destination $destination
    }

    $filesLines = New-Object System.Collections.Generic.List[string]
    $deleteLines = New-Object System.Collections.Generic.List[string]
    $filesLines.Add('; Generated by deploy\BuildRelease.ps1. Do not edit.')
    $deleteLines.Add('; Generated by deploy\BuildRelease.ps1. Do not edit.')
    foreach ($group in $groups.Values | Sort-Object Name)
    {
        $groupRoot = Join-Path $stageRoot "app\$($group.Name)"
        $flags = if ($group.Preserve) { 'onlyifdoesntexist' } else { 'ignoreversion recursesubdirs createallsubdirs' }
        $filesLines.Add("Source: ""$groupRoot\*""; DestDir: ""{app}""; Components: $($group.Expression); Flags: $flags")
        Write-Host ("  {0,-28} {1,5} files  -> {2}" -f $group.Name, $group.Count, $group.Expression)

        if ($group.Expression -ne 'launcher')
        {
            foreach ($item in Get-ChildItem -LiteralPath $groupRoot)
            {
                $type = if ($item.PSIsContainer) { 'filesandordirs' } else { 'files' }
                $deleteLines.Add("Type: $type; Name: ""{app}\$($item.Name)""; Components: not ($($group.Expression))")
            }
        }
    }
    Set-Content -LiteralPath (Join-Path $stageRoot 'files.iss') -Value $filesLines -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $stageRoot 'installdelete.iss') -Value $deleteLines -Encoding UTF8

    # ------------------------------------------------------------------ 6. Documentation and samples
    Write-Step 'Collecting documentation and sample schedules'
    $docsStage = Join-Path $stageRoot 'docs'
    $schedulesStage = Join-Path $stageRoot 'schedules'
    New-Item -ItemType Directory -Path $docsStage, $schedulesStage -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $manualRoot 'Installation_Manual.docx'), (Join-Path $manualRoot 'Installation_Manual.pdf') -Destination $docsStage
    $userDocs = @(Get-ChildItem -LiteralPath (Join-Path $deployRoot 'user-docs') -File | Where-Object { $_.Name -ne 'README.md' })
    foreach ($doc in $userDocs) { Copy-Item -LiteralPath $doc.FullName -Destination $docsStage }
    if ($userDocs.Count -eq 0) { Write-Warning 'deploy\user-docs holds no user help documents; only the installation manual is packaged.' }
    foreach ($schedule in $sampleSchedules)
    {
        Copy-Item -LiteralPath (Join-Path $repoRoot $schedule) -Destination $schedulesStage
    }

    # ------------------------------------------------------------------ 7. Raspberry Pi hardware package
    if (-not $SkipHardware)
    {
        Reset-Directory $hardwareStage
        foreach ($program in $piPrograms)
        {
            Write-Step "Publishing $($program.Folder) for the Raspberry Pi ($piRuntime)"
            Invoke-Tool 'dotnet' @(
                'publish', (Join-Path $repoRoot $program.Project), '-c', 'Release', '-r', $piRuntime,
                '--self-contained', 'true', '-p:PublishReadyToRun=true', '-o', (Join-Path $hardwareStage $program.Folder),
                '--nologo', '-v', 'minimal')
            Get-ChildItem -LiteralPath (Join-Path $hardwareStage $program.Folder) -Filter '*.pdb' -Recurse | Remove-Item -Force
        }
        Copy-Item -LiteralPath (Join-Path $deployRoot 'hardware\HARDWARE_SETUP.txt') -Destination $hardwareStage
        Copy-Item -LiteralPath (Join-Path $manualRoot 'Installation_Manual.pdf') -Destination $hardwareStage
        # Detailed reference for each Pi program (options, LED wiring, troubleshooting).
        $hardwareDocs = Join-Path $hardwareStage 'docs'
        New-Item -ItemType Directory -Path $hardwareDocs -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $repoRoot 'src\TrainController\TrainController.Hardware.Pi\README.md') -Destination (Join-Path $hardwareDocs 'TrainController.Hardware.Pi.md')
        Copy-Item -LiteralPath (Join-Path $repoRoot 'src\TrackController\TrackController.Pi\README.md') -Destination (Join-Path $hardwareDocs 'TrackController.Pi.md')

        $hardwareZip = Join-Path $distRoot 'TrainControlSystem_Hardware_Setup.zip'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::CreateFromDirectory($hardwareStage, $hardwareZip,
            [System.IO.Compression.CompressionLevel]::Optimal, $true)
    }

    # ------------------------------------------------------------------ 8. Installer
    Write-Step 'Compiling the installer'
    Invoke-Tool $iscc @('/Qp', "/DAppVersion=$Version", "/DStageDir=$stageRoot", "/DOutputDir=$distRoot", $installerScript)

    # ------------------------------------------------------------------ 9. Distribution folder and report
    Copy-Item -LiteralPath (Join-Path $manualRoot 'Installation_Manual.docx'), (Join-Path $manualRoot 'Installation_Manual.pdf') -Destination $distRoot
    Copy-Item -LiteralPath $schedulesStage -Destination (Join-Path $distRoot 'Sample Schedules') -Recurse
    if ($userDocs.Count -gt 0)
    {
        $distDocs = Join-Path $distRoot 'User Documentation'
        New-Item -ItemType Directory -Path $distDocs -Force | Out-Null
        foreach ($doc in $userDocs) { Copy-Item -LiteralPath $doc.FullName -Destination $distDocs }
    }

    $setup = Join-Path $distRoot 'TrainControlSystem_Setup.exe'
    if (-not (Test-Path -LiteralPath $setup)) { throw 'The installer was not produced.' }

    Write-Step "Release build succeeded in $([int]$stopwatch.Elapsed.TotalMinutes) min $($stopwatch.Elapsed.Seconds) s"
    Write-Host "Installer: $setup ($([math]::Round((Get-Item -LiteralPath $setup).Length / 1MB, 1)) MB)" -ForegroundColor Green
    Write-Host "Distribution folder: $distRoot"
    Get-ChildItem -LiteralPath $distRoot | ForEach-Object { Write-Host "  $($_.Name)" }
}
catch
{
    Write-Host ''
    Write-Host "RELEASE BUILD FAILED: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
