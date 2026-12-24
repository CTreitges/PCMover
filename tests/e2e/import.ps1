# VM 2 (fresh target PC): existing data, negative cases, real import, then: do the programs start with their settings?
param(
    [Parameter(Mandatory)] [string] $Cli,
    [Parameter(Mandatory)] [string] $Packages,
    [Parameter(Mandatory)] [string] $ExtraPackages,
    [Parameter(Mandatory)] [string] $Work
)
. "$PSScriptRoot\common.ps1"
Install-Winget
New-Item -ItemType Directory -Force $Work | Out-Null

# --- Existing data on the target PC that the import must keep (PFLICHT:daten-erhalt).
New-Item -Path 'HKCU:\Software\PCMoverTestApp' -Force | Out-Null
1..5 | ForEach-Object { Set-ItemProperty 'HKCU:\Software\PCMoverTestApp' -Name "Fremd$_" -Value "vorher-$_" }
# PATH is compared raw (registry text with %VAR% unexpanded, plus value kind): the .NET/PowerShell environment API
# expands REG_EXPAND_SZ on read and would hide a rewritten PATH.
$pathKeys = @{
    User    = 'HKCU:\Environment'
    Machine = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
}
function Get-RawPath([string] $Scope) {
    $key = Get-Item $pathKeys[$Scope]
    [pscustomobject]@{
        Value = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        Kind  = if ($key.GetValueNames() -contains 'Path') { $key.GetValueKind('Path') } else { 'ExpandString' }
    }
}
$userPath = (Get-RawPath User).Value
$dummies = @('C:\PCMoverFremd1', 'C:\PCMoverFremd2', '%SystemRoot%\PCMoverFremd3')
Set-ItemProperty $pathKeys.User -Name Path -Type ExpandString -Value ((($userPath, ($dummies -join ';')) -join ';').Trim(';'))
# A real PC has %SystemRoot% entries in its system PATH (the runner has none). With one, the import must keep it raw
# and keep REG_EXPAND_SZ; without, Windows Installer (PuTTY's MSI) writes REG_SZ by itself (run 47267604137).
Set-ItemProperty $pathKeys.Machine -Name Path -Type ExpandString -Value ((Get-RawPath Machine).Value.TrimEnd(';') + ';%SystemRoot%\PCMoverFremdSys')
$machineBefore = Get-RawPath Machine
$machinePathBefore = $machineBefore.Value -split ';' | Where-Object { $_ }

# --- Negative case 1: package of PCMover v2.
$v2 = "$Work\v2\Alt"
New-Item -ItemType Directory -Force $v2 | Out-Null
'{ "ProgramName": "Alt", "ExportDate": "2026-03-21", "Components": [ { "Type": "ProgramFiles" } ] }' | Set-Content "$v2\manifest.json"
$out = & $Cli import --from "$Work\v2" 2>&1 | Out-String
$v2Rejected = $LASTEXITCODE -ne 0 -and $out -match 'PCMover v2'
"v2-Paket: Exit $LASTEXITCODE`n$out"

# --- Negative case 2: a program file changed after the export (same size, other bytes).
$tampered = "$Work\tampered\PCMover Test App"
Copy-Item "$Packages\PCMover Test App" $tampered -Recurse -Force
$file = Get-ChildItem "$tampered\files" -Recurse -File | Where-Object Length -gt 100 | Select-Object -First 1
$bytes = [IO.File]::ReadAllBytes($file.FullName); $bytes[50] = $bytes[50] -bxor 0xFF; [IO.File]::WriteAllBytes($file.FullName, $bytes)
$out = & $Cli import --from "$Work\tampered" 2>&1 | Out-String
$tamperRejected = $LASTEXITCODE -ne 0 -and $out -match 'Prüfsumme falsch'
"Manipuliertes Paket: Exit $LASTEXITCODE`n$out"

# --- Negative case 3: crafted package with an autostart key (hash updated, as an attacker could do).
# This is the real Test App import: the program must arrive, the Run key must not.
$appPackage = "$Packages\PCMover Test App"
$registryFile = "$appPackage\registry\registry.json"
$registry = Get-Content $registryFile -Raw | ConvertFrom-Json
$registry.keys += [pscustomobject]@{ path = 'HKCU\Software\Microsoft\Windows\CurrentVersion\Run'; values = @([pscustomobject]@{ name = 'PCMoverEvil'; kind = 'String'; data = 'C:\evil.exe' }) }
$registry | ConvertTo-Json -Depth 10 | Set-Content $registryFile -Encoding utf8NoBOM
$manifest = Get-Content "$appPackage\manifest.json" -Raw | ConvertFrom-Json
$hashEntry = $manifest.metaFileHashes.PSObject.Properties | Where-Object Name -like 'registry*registry.json'
$hashEntry.Value = (Get-FileHash $registryFile -Algorithm SHA256).Hash
$manifest | ConvertTo-Json -Depth 10 | Set-Content "$appPackage\manifest.json" -Encoding utf8NoBOM

# --- Negative case 4: program already installed (Git is preinstalled on the runner) → skipped.
$out = & $Cli import --from $ExtraPackages --conflict skip 2>&1 | Out-String
$gitSkipped = $out -match 'übersprungen'
"Vorhandenes Programm: Exit $LASTEXITCODE`n$out"

# Who changes the system PATH during the import? Every change of its value kind or entry count with the time, so the
# job log shows whether PCMover or a program's own installer (winget) wrote it.
$watchStop = "$Work\path-watch.stop"
$watcher = Start-ThreadJob -ArgumentList $pathKeys.Machine, $watchStop {
    param($KeyPath, $StopFile)
    $last = ''
    while (-not (Test-Path $StopFile)) {
        $key = Get-Item $KeyPath
        $raw = [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $now = "$($key.GetValueKind('Path')), $(@($raw -split ';' | Where-Object { $_ }).Count) Einträge, mit % $(@($raw -split ';' | Where-Object { $_ -like '*%*' }).Count)"
        if ($now -ne $last) { "PATH-WACHE $(Get-Date -Format 'HH:mm:ss.fff') System: $now, msiexec $(@(Get-Process msiexec -ErrorAction SilentlyContinue).Count)"; $last = $now }
        Start-Sleep -Milliseconds 50
    }
}

# --- The real import of the 6 programs, 4 at a time.
& $Cli import --from $Packages --conflict skip --parallel 4 --backup "$Work\backup" --stats "$Work\import.json" | ForEach-Object { "$(Get-Date -Format 'HH:mm:ss.fff') $_" } | Out-Host
$importExit = $LASTEXITCODE
New-Item -ItemType File $watchStop | Out-Null
$watcher | Wait-Job -Timeout 10 | Receive-Job | Out-Host
Get-ChildItem "$Work\backup" -Recurse -Filter 'PATH_*_vorher.txt' | ForEach-Object { "Sicherung $($_.Name): $(@((Get-Content $_.FullName -Raw) -split ';' | Where-Object { $_ -like '*%*' }).Count) Einträge mit %" }
Update-SessionPath
$runKey = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name PCMoverEvil -ErrorAction SilentlyContinue
$runBlocked = $null -eq $runKey

# --- Do the programs start, do they have their settings?
$checks = [ordered]@{}
$checks['Notepad++'] = @{
    Start = Test-ProgramStarts "$env:ProgramFiles\Notepad++\notepad++.exe"
    Settings = (Get-Content "$env:APPDATA\Notepad++\pcmover-marker.txt" -ErrorAction SilentlyContinue) -eq 'PCMOVER-MARKER-NPP'
}
$checks['VLC'] = @{
    Start = Test-ProgramStarts "$env:ProgramFiles\VideoLAN\VLC\vlc.exe" @('--intf', 'dummy')
    Settings = (Get-Content "$env:APPDATA\vlc\pcmover-marker.txt" -ErrorAction SilentlyContinue) -eq 'PCMOVER-MARKER-VLC'
}
$checks['PuTTY'] = @{
    Start = Test-ProgramStarts "$env:ProgramFiles\PuTTY\putty.exe"
    Settings = (Get-ItemProperty 'HKCU:\Software\SimonTatham\PuTTY\Sessions\pcmover-marker' -ErrorAction SilentlyContinue).HostName -eq 'pcmover-marker.example'
}
$checks['WinMerge'] = @{
    # winget picks the per-user installer of WinMerge (%LOCALAPPDATA%\Programs), older setups use Program Files.
    Start = Test-ProgramStarts (@("$env:LOCALAPPDATA\Programs\WinMerge\WinMergeU.exe", "$env:ProgramFiles\WinMerge\WinMergeU.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1)
    Settings = (Get-ItemProperty 'HKCU:\Software\Thingamahoochie\WinMerge\Settings' -ErrorAction SilentlyContinue).PCMoverMarker -eq 'PCMOVER-MARKER-WINMERGE'
}
# Test App: started from PATH (proves the PATH entry), reads its own registry and AppData settings.
$appOut = & cmd /c "pcmover-testapp.exe" 2>&1 | Out-String
$checks['PCMover Test App'] = @{
    Start = $LASTEXITCODE -eq 0 -and $appOut -match 'TESTAPP-OK'
    Settings = (Test-Path "$([Environment]::GetFolderPath('CommonPrograms'))\PCMover Test App.lnk") -and $appOut -match 'PCMOVER-MARKER-TESTAPP'
}
"Test App: $appOut"
$service = Get-Service PCMoverTestSvc -ErrorAction SilentlyContinue
$serviceAccount = (Get-CimInstance Win32_Service -Filter "Name='PCMoverTestSvc'").StartName
$packedAccounts = @((Get-Content "$Packages\PCMover Test Service\manifest.json" -Raw | ConvertFrom-Json).services | ForEach-Object { "$($_.name)=$($_.account)" })
$ownLeftOut = $packedAccounts -contains 'PCMoverTestOwnSvc=.\pcmovertest' -and $null -eq (Get-Service PCMoverTestOwnSvc -ErrorAction SilentlyContinue)
"Dienstkonto: $serviceAccount, im Paket $($packedAccounts -join ', '), Dienst mit eigenem Konto ausgelassen: $ownLeftOut"
$task = Get-ScheduledTask -TaskName PCMoverTestTask -ErrorAction SilentlyContinue
$checks['PCMover Test Service'] = @{
    Start = $service.Status -eq 'Running'
    Settings = $null -ne $task -and $service.StartType -eq 'Automatic' -and $serviceAccount -eq 'NT AUTHORITY\LocalService' -and $ownLeftOut
}

$started = @($checks.Values | Where-Object { $_.Start }).Count
$settings = @($checks.Values | Where-Object { $_.Settings }).Count
foreach ($c in $checks.GetEnumerator()) { "  $($c.Key): gestartet $($c.Value.Start), Einstellungen $($c.Value.Settings)" }
$errors = ($checks.Count - $started) + ($checks.Count - $settings) + $(if ($importExit -ne 0) { 1 } else { 0 })

# --- Existing data still there?
$foreignKept = @(1..5 | Where-Object { (Get-ItemProperty 'HKCU:\Software\PCMoverTestApp' -Name "Fremd$_" -ErrorAction SilentlyContinue)."Fremd$_" -eq "vorher-$_" }).Count
$userRawAfter = Get-RawPath User
$userPathAfter = $userRawAfter.Value -split ';'
$dummiesKept = @($dummies | Where-Object { $userPathAfter -contains $_ }).Count
$machineRawAfter = Get-RawPath Machine
$machineAfter = $machineRawAfter.Value -split ';'
$machineKept = @($machinePathBefore | Where-Object { $machineAfter -contains $_ }).Count
$kindsKept = @(($userRawAfter.Kind -eq 'ExpandString'), ($machineRawAfter.Kind -eq $machineBefore.Kind) | Where-Object { $_ }).Count
"PATH-Typ: Benutzer $($userRawAfter.Kind), System $($machineRawAfter.Kind) (vorher $($machineBefore.Kind))"

$yes = { param($b) if ($b) { 'ja' } else { 'nein' } }
"E2E-ERGEBNIS: $started/$($checks.Count) gestartet, Einstellungen $settings/$($checks.Count), $errors Fehler"
"NEGATIV-CHECK: v2 abgelehnt $(& $yes $v2Rejected), manipuliert abgelehnt $(& $yes $tamperRejected), Run-Schlüssel gesperrt $(& $yes $runBlocked), vorhandenes übersprungen $(& $yes $gitSkipped), Fehler $(@($v2Rejected, $tamperRejected, $runBlocked, $gitSkipped | Where-Object { -not $_ }).Count)"
"DATENERHALT-CHECK: Registry-Werte $foreignKept/5 erhalten, Benutzer-PATH $dummiesKept/3 erhalten, System-PATH $machineKept/$($machinePathBefore.Count) erhalten, PATH-Typ $kindsKept/2 erhalten, Fehler $((5 - $foreignKept) + (3 - $dummiesKept) + ($machinePathBefore.Count - $machineKept) + (2 - $kindsKept))"
if ($errors -gt 0 -or -not ($v2Rejected -and $tamperRejected -and $runBlocked -and $gitSkipped) -or $foreignKept -lt 5 -or $dummiesKept -lt 3 -or $machineKept -lt $machinePathBefore.Count -or $kindsKept -lt 2) { exit 1 }
exit 0
