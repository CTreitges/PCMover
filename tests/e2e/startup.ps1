# Switch comparison old vs. new (job ui): time from process start until the main window exists, median of 3 starts,
# plus EXE size. Old = v2.0.0 (PCMover.ps1 through Windows PowerShell 5.1, as Start-PCMover.bat started it).
# Prints STARTZEIT-CHECK and GROESSEN-CHECK.
param(
    [Parameter(Mandatory)] [string] $Gui,
    [Parameter(Mandatory)] [string] $OldDir
)
$ErrorActionPreference = 'Stop'

Add-Type -Namespace PCMoverE2E -Name Win32 -MemberDefinition @'
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
'@

function Measure-Start([string] $File, [string[]] $Arguments, [string[]] $Titles) {
    # v3 starts "winget list" in the background; a leftover run of the previous start must not slow this one.
    $idle = [Diagnostics.Stopwatch]::StartNew()
    while ((Get-Process winget -ErrorAction SilentlyContinue) -and $idle.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Milliseconds 200 }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $process = if ($Arguments) { Start-Process $File -ArgumentList $Arguments -PassThru } else { Start-Process $File -PassThru }
    try {
        while ($watch.Elapsed.TotalSeconds -lt 120) {
            foreach ($title in $Titles) {
                $hwnd = [PCMoverE2E.Win32]::FindWindow([NullString]::Value, $title)
                if ($hwnd -ne [IntPtr]::Zero -and [PCMoverE2E.Win32]::IsWindowVisible($hwnd)) {
                    return [int]$watch.Elapsed.TotalMilliseconds
                }
            }
            Start-Sleep -Milliseconds 10
        }
        throw "Kein Fenster nach 120 s: $File"
    }
    finally {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        $process.WaitForExit(10000) | Out-Null
        Start-Sleep -Seconds 1
    }
}

function Get-Median([int[]] $Values) {
    $sorted = @($Values | Sort-Object)
    return $sorted[[int][Math]::Floor($sorted.Count / 2)]
}

$oldScript = Join-Path $OldDir 'PCMover.ps1'
$oldExe = Join-Path $OldDir 'PCMover.exe'
$newRuns = @(); $oldRuns = @()
foreach ($round in 1..3) {
    $newRuns += Measure-Start $Gui @() @('PCMover 3.0 (Administrator)', 'PCMover 3.0')
    $oldRuns += Measure-Start 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$oldScript`"") @('PCMover - Programm Export/Import Tool')
}
"Startzeiten neu: $($newRuns -join ', ') ms; alt: $($oldRuns -join ', ') ms"
$newMb = (Get-Item $Gui).Length / 1MB
$oldMb = (Get-Item $oldExe).Length / 1MB
$de = [Globalization.CultureInfo]::GetCultureInfo('de-DE')
"STARTZEIT-CHECK: neu $(Get-Median $newRuns) ms, alt $(Get-Median $oldRuns) ms (Median aus 3 bis Hauptfenster sichtbar; alt lädt die Programmliste vor dem Fenster, neu danach im Hintergrund; erster Start neu $($newRuns[0]) ms)"
"GROESSEN-CHECK: neu $($newMb.ToString('0.0', $de)) MB, alt $($oldMb.ToString('0.00', $de)) MB"
