# Shared helpers for the E2E scripts (GitHub Actions, windows-2022, pwsh 7, admin).
$ErrorActionPreference = 'Stop'

function Update-SessionPath {
    $env:PATH = [Environment]::GetEnvironmentVariable('PATH', 'Machine') + ';' +
        [Environment]::GetEnvironmentVariable('PATH', 'User') + ";$env:LOCALAPPDATA\Microsoft\WindowsApps"
}

# Context7: /microsoft/winget-cli - Repair-WinGetPackageManager -AllUsers installs winget machine-wide (admin, not SYSTEM).
# Probe 2026-12-04: works on windows-2022 (winget v1.29.380), fails on windows-2025 (Add-AppxPackage 0x80073CF1).
function Install-Winget {
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        # Some runner instances come without the PSGallery registration (run 47262614966, job import).
        if (-not (Get-PSRepository -Name PSGallery -ErrorAction SilentlyContinue)) { Register-PSRepository -Default }
        Set-PSRepository -Name PSGallery -InstallationPolicy Trusted
        Install-Module Microsoft.WinGet.Client -Force -Scope AllUsers -Repository PSGallery
        Repair-WinGetPackageManager -AllUsers -Latest -Force
    }
    Update-SessionPath
    "winget $(winget --version)"
}

function Install-WingetPackage([string] $Id) {
    winget install --id $Id --exact --source winget --silent --accept-source-agreements --accept-package-agreements --disable-interactivity | Out-Host
    "winget install $Id → Exit $LASTEXITCODE"
}

function New-UninstallEntry([string] $KeyName, [string] $DisplayName, [string] $InstallLocation) {
    $key = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\$KeyName"
    New-Item -Path $key -Force | Out-Null
    Set-ItemProperty -Path $key -Name DisplayName -Value $DisplayName
    Set-ItemProperty -Path $key -Name DisplayVersion -Value '1.0.0'
    Set-ItemProperty -Path $key -Name Publisher -Value 'PCMover E2E'
    Set-ItemProperty -Path $key -Name InstallLocation -Value $InstallLocation
    Set-ItemProperty -Path $key -Name UninstallString -Value "`"$InstallLocation\uninstall.exe`""
}

# Starts a GUI program, waits, and reports whether it is still running (= started fine).
function Test-ProgramStarts([string] $Exe, [string[]] $Arguments = @(), [int] $Seconds = 6) {
    if (-not $Exe -or -not (Test-Path $Exe)) { return $false }
    $p = if ($Arguments.Count) { Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru } else { Start-Process -FilePath $Exe -PassThru }
    Start-Sleep -Seconds $Seconds
    $alive = -not $p.HasExited
    if ($alive) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    return $alive
}

function Find-ProgramName([object[]] $Programs, [string] $Pattern) {
    $match = $Programs | Where-Object { $_.name -match $Pattern } | Select-Object -First 1
    if (-not $match) { throw "Programm mit Muster '$Pattern' nicht gefunden" }
    return $match.name
}
