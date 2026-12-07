<#
.SYNOPSIS
    WP3 demonstration workaround: sets the environment temperature of Track Model blocks.

.DESCRIPTION
    The production Track Model window displays each block's "Environment temperature" and
    "Track heater" state, but has no control to CHANGE the temperature (only the Track Model
    TestUI sends TrackModelTemperatureCommandMessage, and the TestUI cannot run alongside the
    real modules because it listens on their pipes). See Remaining_Issues.md (WP3-D03).

    This script sends the production TrackModelTemperatureCommandMessage (one per block) to the
    running Track Model's inbound pipe, exactly as the TestUI would. It is send-only: it hosts no
    pipe and never competes with CTC, the Track Controller or the Train Model. The Track Model
    turns a block's heater on at or below 0 °C (32 °F) unless that block has a power failure.

.PARAMETER Fahrenheit
    Temperature to set, in °F (the unit the Track Model displays). 20 = below freezing, 68 = normal.

.PARAMETER Line
    Line whose blocks are set: Green (GREEN-1..150), Red (RED-1..76) or Blue (1..15).

.PARAMETER From
    First block number (default 1).

.PARAMETER To
    Last block number (default: the end of the line).

.PARAMETER Pipe
    Track Model inbound pipe; the production name by default.

.EXAMPLE
    # Below freezing on the whole Green Line, then back to normal
    powershell -ExecutionPolicy Bypass -File .\Send-TrackModelTemperature.ps1 -Fahrenheit 20
    powershell -ExecutionPolicy Bypass -File .\Send-TrackModelTemperature.ps1 -Fahrenheit 68

.EXAMPLE
    # Only the blocks around Dormont
    powershell -ExecutionPolicy Bypass -File .\Send-TrackModelTemperature.ps1 -Fahrenheit 20 -From 70 -To 76
#>
param(
    [Parameter(Mandatory = $true)]
    [double] $Fahrenheit,

    [ValidateSet('Green', 'Red', 'Blue')]
    [string] $Line = 'Green',

    [int] $From = 1,

    [int] $To = 0,

    [string] $Pipe = 'TrainControl.TrackModel'
)

$ErrorActionPreference = 'Stop'
$last = @{ Green = 150; Red = 76; Blue = 15 }[$Line]
if ($To -le 0 -or $To -gt $last) { $To = $last }
if ($From -lt 1 -or $From -gt $To) { throw "Block range $From..$To is not valid for the $Line Line (1..$last)." }

$celsius = ($Fahrenheit - 32) / 1.8
$prefix = @{ Green = 'GREEN-'; Red = 'RED-'; Blue = '' }[$Line]
$utf8 = New-Object System.Text.UTF8Encoding($false)
$sent = 0

foreach ($n in $From..$To) {
    $payload = [ordered]@{ blockId = "$prefix$n"; temperatureCelsius = $celsius }
    $json = ([ordered]@{ messageType = 'TrackModelTemperatureCommandMessage'; payload = $payload }) | ConvertTo-Json -Compress -Depth 4
    $client = New-Object System.IO.Pipes.NamedPipeClientStream('.', $Pipe, [System.IO.Pipes.PipeDirection]::Out)
    try {
        try { $client.Connect(2500) }
        catch [System.TimeoutException] { throw "The Track Model is not running (no server on pipe '$Pipe'). Start TrackModel.Wpf first." }
        $writer = New-Object System.IO.StreamWriter($client, $utf8)
        $writer.WriteLine($json)
        $writer.Flush()
        $sent++
    }
    finally {
        $client.Dispose()
    }
}

Write-Host ("Set {0} {1} block(s) {2}{3}..{2}{4} to {5:0.#} °F ({6:0.#} °C)." -f $sent, $Line, $prefix, $From, $To, $Fahrenheit, $celsius)
