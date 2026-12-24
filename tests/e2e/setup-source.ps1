# VM 1 (source PC): install the test programs and give each a settings marker that must survive the move.
# -DataMegaBytes: size of the program data files; the GUI test uses more so the export runs long enough to measure and cancel.
param(
    [Parameter(Mandatory)] [string] $TestAppDir,
    [int] $DataMegaBytes = 150,
    [int] $VlcDataMegaBytes = 0
)
. "$PSScriptRoot\common.ps1"

Install-Winget
foreach ($id in 'Notepad++.Notepad++', 'VideoLAN.VLC', 'PuTTY.PuTTY', 'WinMerge.WinMerge') {
    Install-WingetPackage $id
}

# Settings markers of the winget programs (AppData files or HKCU values the programs really use).
New-Item -ItemType Directory -Force "$env:APPDATA\Notepad++" | Out-Null
Set-Content "$env:APPDATA\Notepad++\pcmover-marker.txt" 'PCMOVER-MARKER-NPP'
New-Item -ItemType Directory -Force "$env:APPDATA\vlc" | Out-Null
Set-Content "$env:APPDATA\vlc\pcmover-marker.txt" 'PCMOVER-MARKER-VLC'
New-Item -Path 'HKCU:\Software\SimonTatham\PuTTY\Sessions\pcmover-marker' -Force | Out-Null
Set-ItemProperty 'HKCU:\Software\SimonTatham\PuTTY\Sessions\pcmover-marker' -Name HostName -Value 'pcmover-marker.example'
New-Item -Path 'HKCU:\Software\Thingamahoochie\WinMerge\Settings' -Force | Out-Null
Set-ItemProperty 'HKCU:\Software\Thingamahoochie\WinMerge\Settings' -Name PCMoverMarker -Value 'PCMOVER-MARKER-WINMERGE'

# PCMover Test App: file clone with program folder, uninstall entry, HKCU + AppData settings, PATH, Start menu shortcut.
$app = "$env:ProgramFiles\PCMoverTestApp"
New-Item -ItemType Directory -Force "$app\bin" | Out-Null
Copy-Item "$TestAppDir\*" "$app\bin" -Recurse -Force
New-UninstallEntry 'PCMoverTestApp' 'PCMover Test App' $app
New-Item -Path 'HKCU:\Software\PCMoverTestApp' -Force | Out-Null
Set-ItemProperty 'HKCU:\Software\PCMoverTestApp' -Name Marker -Value 'PCMOVER-MARKER-TESTAPP'
New-Item -ItemType Directory -Force "$env:APPDATA\PCMoverTestApp" | Out-Null
Set-Content "$env:APPDATA\PCMoverTestApp\settings.txt" 'PCMOVER-SETTINGS-TESTAPP'
$machinePath = [Environment]::GetEnvironmentVariable('PATH', 'Machine')
[Environment]::SetEnvironmentVariable('PATH', "$machinePath;$app\bin", 'Machine')
$shell = New-Object -ComObject WScript.Shell
$programsMenu = [Environment]::GetFolderPath('CommonPrograms')
$link = $shell.CreateShortcut("$programsMenu\PCMover Test App.lnk")
$link.TargetPath = "$app\bin\pcmover-testapp.exe"
$link.Save()

# PCMover Test Service: file clone with a Windows service (auto start) and a scheduled task.
$svc = "$env:ProgramFiles\PCMoverTestService"
New-Item -ItemType Directory -Force $svc | Out-Null
Copy-Item "$TestAppDir\*" $svc -Recurse -Force
New-UninstallEntry 'PCMoverTestService' 'PCMover Test Service' $svc
# LocalService, not the default LocalSystem: the import must keep the account (audit P-4).
sc.exe create PCMoverTestSvc binPath= "`"$svc\pcmover-testapp.exe`" service" start= auto DisplayName= "PCMover Test Service" obj= "NT AUTHORITY\LocalService" | Out-Host
sc.exe start PCMoverTestSvc | Out-Host
# A second service with an account of its own (local user, random password): the import must not create it.
$password = [guid]::NewGuid().ToString('N') + 'aA1!'
New-LocalUser -Name 'pcmovertest' -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null
sc.exe create PCMoverTestOwnSvc binPath= "`"$svc\pcmover-testapp.exe`" service" start= demand obj= ".\pcmovertest" password= $password | Out-Host
$action = New-ScheduledTaskAction -Execute "$svc\pcmover-testapp.exe" -Argument 'task'
$trigger = New-ScheduledTaskTrigger -Daily -At 3am
Register-ScheduledTask -TaskName 'PCMoverTestTask' -Action $action -Trigger $trigger -Description 'PCMover E2E' | Out-Null

# Realistic amounts of data, so the parallel-vs-serial time comparison measures copying, not start-up.
function New-DataFile([string] $Path, [int] $MegaBytes) {
    New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null
    $chunk = [byte[]]::new(1MB); [Random]::new(42).NextBytes($chunk)
    $stream = [IO.File]::Create($Path)
    try { for ($i = 0; $i -lt $MegaBytes; $i++) { $stream.Write($chunk, 0, $chunk.Length) } } finally { $stream.Dispose() }
}
New-DataFile "$app\data\content.bin" $DataMegaBytes
New-DataFile "$env:APPDATA\PCMoverTestApp\cache\cache.bin" 100
New-DataFile "$svc\data\content.bin" $DataMegaBytes
if ($VlcDataMegaBytes -gt 0) { New-DataFile "$env:APPDATA\vlc\pcmover-ui-data.bin" $VlcDataMegaBytes }

# Where do the winget programs say they are installed? (diagnosis for the install folder detection)
Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName -match '^(Notepad\+\+|VLC|PuTTY|WinMerge)' } |
    ForEach-Object { "UNINSTALL $($_.DisplayName) | InstallLocation=$($_.InstallLocation) | DisplayIcon=$($_.DisplayIcon) | UninstallString=$($_.UninstallString)" }

# Red case: a program with a kernel driver service (the driver file does not need to exist).
$drv = "$env:ProgramFiles\PCMoverTestDriver"
New-Item -ItemType Directory -Force $drv | Out-Null
Set-Content "$drv\readme.txt" 'driver fixture'
New-UninstallEntry 'PCMoverTestDriver' 'PCMover Test Driver' $drv
sc.exe create PCMoverTestDrv type= kernel start= demand binPath= "$drv\pcmover-test.sys" | Out-Host

"SETUP-QUELLE fertig: $((Get-Service PCMoverTestSvc).Status) Dienst, Aufgabe $((Get-ScheduledTask -TaskName PCMoverTestTask).State)"
