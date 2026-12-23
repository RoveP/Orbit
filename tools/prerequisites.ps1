# Shared by install.ps1 and build-installer.ps1: find what's missing, then offer to install all of it with winget in
# one question.

function Test-DotnetSdk {
    # Any SDK from 9 on builds Orbit (it targets .NET 9).
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return $false }
    foreach ($line in (dotnet --list-sdks 2>$null)) {
        if ($line -match '^(\d+)\.' -and [int]$Matches[1] -ge 9) { return $true }
    }
    return $false
}

function Find-InnoSetup {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($dir in "$env:LOCALAPPDATA\Programs\Inno Setup 6", "${env:ProgramFiles(x86)}\Inno Setup 6", "$env:ProgramFiles\Inno Setup 6") {
        $p = Join-Path $dir 'ISCC.exe'
        if (Test-Path $p) { return $p }
    }
    foreach ($root in 'HKCU:', 'HKLM:', 'HKLM:\SOFTWARE\WOW6432Node') {
        $k = Get-ItemProperty "$root\Software\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1" -ErrorAction SilentlyContinue
        if ($k -and $k.InstallLocation -and (Test-Path (Join-Path $k.InstallLocation 'ISCC.exe'))) { return Join-Path $k.InstallLocation 'ISCC.exe' }
    }
    return $null
}

function Test-Everything {
    if (Get-Process Everything, Everything64 -ErrorAction SilentlyContinue) { return $true }
    foreach ($p in "$env:ProgramFiles\Everything\Everything.exe", "${env:ProgramFiles(x86)}\Everything\Everything.exe",
                   "$env:LOCALAPPDATA\Programs\Everything\Everything.exe", "$env:ProgramFiles\Everything 1.5a\Everything64.exe") {
        if (Test-Path $p) { return $true }
    }
    foreach ($root in 'HKCU:', 'HKLM:', 'HKLM:\SOFTWARE\WOW6432Node') {
        if (Test-Path "$root\Software\Microsoft\Windows\CurrentVersion\Uninstall\Everything") { return $true }
    }
    return $false
}

# $Missing: @{ Name; Id; Optional } items. Asks once (unless -Yes), installs with winget, and refreshes PATH for this
# session. Stops if a required one is still missing; optional ones only warn.
function Install-Missing($Missing, [switch]$Yes, [string]$Why) {
    if (-not $Missing) { return }
    Write-Host "Missing $($Why):" -ForegroundColor Yellow
    foreach ($m in $Missing) { Write-Host "  - $($m.Name)$(if ($m.Optional) { ' (optional: ' + $m.Optional + ')' })" }
    $winget = Get-Command winget -ErrorAction SilentlyContinue
    $go = $false
    if (-not $winget) {
        Write-Host 'winget is not available, so these have to be installed by hand.' -ForegroundColor Yellow
    } elseif ($Yes) {
        $go = $true
    } else {
        $answer = Read-Host 'Install them now with winget? [Y/n]'
        $go = $answer -notmatch '^\s*n'
    }
    $failed = @()
    foreach ($m in $Missing) {
        if ($go) {
            Write-Host "Installing $($m.Name) ..."
            winget install --id $m.Id -e --silent --accept-package-agreements --accept-source-agreements --disable-interactivity
            if ($LASTEXITCODE) { $failed += $m }
        } else { $failed += $m }
    }
    # Pick up PATH changes from the installs without opening a new terminal
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
    $required = @($failed | Where-Object { -not $_.Optional })
    foreach ($m in $failed) {
        $c = if ($m.Optional) { 'Yellow' } else { 'Red' }
        Write-Host "$($m.Name) is not installed. To install it: winget install --id $($m.Id) -e" -ForegroundColor $c
    }
    if ($required) { exit 1 }
}
