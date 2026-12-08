# GUI test (job ui): the UI driver exports 4 programs through the window, cancels one, imports the rest on the same
# VM (all installed there -> conflict dialog), then closes the window during a second import. The driver prints
# UI-CHECK, KONFLIKT-CHECK and SCHLIESSEN-CHECK.
param(
    [Parameter(Mandatory)] [string] $Cli,
    [Parameter(Mandatory)] [string] $Gui,
    [Parameter(Mandatory)] [string] $Driver,
    [Parameter(Mandatory)] [string] $Screens
)
. "$PSScriptRoot\common.ps1"
Update-SessionPath

$programs = & $Cli list --json | ConvertFrom-Json
$names = @(
    'PCMover Test App',
    'PCMover Test Service',
    (Find-ProgramName $programs '^VLC'),
    (Find-ProgramName $programs '^WinMerge')
)
"Programme: $($names -join ' | '), Abbruch: PCMover Test Service"
"Bildschirm: $((Get-CimInstance Win32_VideoController | Select-Object -First 1).CurrentHorizontalResolution) x $((Get-CimInstance Win32_VideoController | Select-Object -First 1).CurrentVerticalResolution)"

$exportDir = 'C:\pcmover-ui\export'
& $Driver $Gui $Screens $exportDir 'PCMover Test Service' @names
$driverExit = $LASTEXITCODE
Get-ChildItem $exportDir -Directory | ForEach-Object { "Paket $($_.Name): $((Get-ChildItem $_.FullName -Recurse -File | Measure-Object Length -Sum).Sum / 1MB) MB" }
exit $driverExit
