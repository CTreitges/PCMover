# VM 1: traffic light check, then export of the 6 test programs in parallel and one by one (time comparison).
param(
    [Parameter(Mandatory)] [string] $Cli,
    [Parameter(Mandatory)] [string] $OutDir
)
. "$PSScriptRoot\common.ps1"
Update-SessionPath

$programs = & $Cli list --json | ConvertFrom-Json
& $Cli list | Out-Host

$names = @(
    (Find-ProgramName $programs '^Notepad\+\+'),
    (Find-ProgramName $programs '^VLC'),
    (Find-ProgramName $programs '^PuTTY'),
    (Find-ProgramName $programs '^WinMerge'),
    'PCMover Test App',
    'PCMover Test Service'
)
$git = Find-ProgramName $programs '^Git'
"Testprogramme: $($names -join ' | ') ; Konfliktfall: $git"

# Traffic light of the test programs: winget ones green, file clones yellow, driver red.
$expected = @{}
foreach ($n in $names[0..3]) { $expected[$n] = 'Green' }
$expected['PCMover Test App'] = 'Yellow'
$expected['PCMover Test Service'] = 'Yellow'
$expected['PCMover Test Driver'] = 'Red'
$wrong = @()
foreach ($entry in $expected.GetEnumerator()) {
    $p = $programs | Where-Object name -eq $entry.Key
    "  $($entry.Key): $($p.rating) [$($p.wingetId)] $($p.ratingReasons -join '; ')"
    if ($p.rating -ne $entry.Value) { $wrong += "$($entry.Key)=$($p.rating) statt $($entry.Value)" }
}
$green = @($programs | Where-Object { $expected.ContainsKey($_.name) -and $_.rating -eq 'Green' }).Count
$yellow = @($programs | Where-Object { $expected.ContainsKey($_.name) -and $_.rating -eq 'Yellow' }).Count
$red = @($programs | Where-Object { $expected.ContainsKey($_.name) -and $_.rating -eq 'Red' }).Count

# Red program must be refused by the export.
& $Cli export --out "$OutDir-red" 'PCMover Test Driver' | Out-Host
$redRefused = $LASTEXITCODE -ne 0 -and -not (Test-Path "$OutDir-red\PCMover Test Driver\manifest.json")
"AMPEL-CHECK: grün $green, gelb $yellow, rot $red, rot nicht exportiert $(if ($redRefused) {'ja'} else {'nein'}), Fehler $($wrong.Count)$(if ($wrong) {' — ' + ($wrong -join ', ')})"

# Warm-up so all measured runs read from a warm file cache, then three alternating rounds serial / parallel;
# the median of each side evens out runner noise. The last parallel round is the package for VM 2.
& $Cli export --out "$OutDir-warmup" --parallel 4 @names | Out-Null
$serialTimes = @(); $parallelTimes = @(); $serialExit = 0; $parallelExit = 0
foreach ($round in 1..3) {
    $parallelOut = if ($round -eq 3) { $OutDir } else { "$OutDir-p$round" }
    & $Cli export --out "$OutDir-s$round" --parallel 1 --stats "$OutDir-serial.json" @names | Out-Host
    $serialExit = [math]::Max($serialExit, $LASTEXITCODE)
    $serialTimes += (Get-Content "$OutDir-serial.json" | ConvertFrom-Json).seconds
    & $Cli export --out $parallelOut --parallel 4 --stats "$OutDir.json" @names | Out-Host
    $parallelExit = [math]::Max($parallelExit, $LASTEXITCODE)
    $parallelTimes += (Get-Content "$OutDir.json" | ConvertFrom-Json).seconds
}
& $Cli export --out "$OutDir-extra" $git | Out-Host

$serial = Get-Content "$OutDir-serial.json" | ConvertFrom-Json
$parallel = Get-Content "$OutDir.json" | ConvertFrom-Json
$serial.seconds = ($serialTimes | Sort-Object)[1]
$parallel.seconds = ($parallelTimes | Sort-Object)[1]
"Zeiten seriell: $($serialTimes -join ' / ') s; parallel: $($parallelTimes -join ' / ') s (Median je Seite)"
$factor = [math]::Round($parallel.seconds / $serial.seconds, 2)
$done = @($parallel.jobs | Where-Object state -eq 'Completed').Count
$monotonic = if ($parallel.monotonic -and $serial.monotonic) { 'ja' } else { 'nein' }
"PARALLEL-CHECK: $done Programme, max gleichzeitig $($parallel.maxConcurrency), parallel $([math]::Round($parallel.seconds, 1)) s, seriell $([math]::Round($serial.seconds, 1)) s, Faktor $($factor.ToString([cultureinfo]::GetCultureInfo('de-DE'))), Fortschritt monoton $monotonic, Ende $([math]::Round($parallel.finalPercent)), Meldungen $($parallel.updates)"
& $Cli check --from $OutDir | Out-Host
if ($serialExit -ne 0 -or $parallelExit -ne 0 -or $wrong.Count -gt 0 -or -not $redRefused) { exit 1 }
exit 0
