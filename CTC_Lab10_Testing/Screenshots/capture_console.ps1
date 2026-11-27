param(
    [Parameter(Mandatory)] [string] $Command,     # cmd.exe command line to run in a new console window
    [Parameter(Mandatory)] [string] $OutPng,      # where to save the capture
    [Parameter(Mandatory)] [string] $DoneMarker,  # text file the command creates when finished
    [int] $Cols = 150,
    [int] $Lines = 50,
    [int] $TimeoutSeconds = 300,
    [Parameter(Mandatory)] [string] $Title
)

# Captures a genuine image of a real console window (legacy conhost) after the command in it finishes.
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Win {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
"@
[void][Win]::SetProcessDPIAware()

if (Test-Path $DoneMarker) { Remove-Item $DoneMarker -Force }
$full = "mode con: cols=$Cols lines=$Lines & $Command & echo done> $DoneMarker"
$proc = Start-Process -FilePath "$env:WINDIR\System32\conhost.exe" -ArgumentList "cmd.exe /k $full" -PassThru

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while (-not (Test-Path $DoneMarker) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
Start-Sleep -Seconds 2

$win = Get-Process | Where-Object { $_.MainWindowTitle -like "$Title*" } | Select-Object -First 1
if ($null -eq $win) { throw "No console window titled '$Title' found." }
$hwnd = $win.MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw "No console window handle found." }

$r = New-Object Win+RECT
[void][Win]::GetWindowRect($hwnd, [ref]$r)
$w = $r.Right - $r.Left; $h = $r.Bottom - $r.Top
$bmp = New-Object System.Drawing.Bitmap $w, $h
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[void][Win]::PrintWindow($hwnd, $hdc, 2)   # PW_RENDERFULLCONTENT
$g.ReleaseHdc($hdc); $g.Dispose()
$bmp.Save($OutPng, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Stop-Process -Id $win.Id -Force -ErrorAction SilentlyContinue
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
Write-Output "Saved $OutPng ($w x $h)"
