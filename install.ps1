# Builds Orbit from source and installs it for the current user, with orbitx and the orbitx skill for Claude Code.
# (Most people just want dist\OrbitSetup.exe instead: see README. build-installer.ps1 makes it.)
#
# Missing prerequisites (the .NET 9 SDK or newer; Everything, for search) are offered with winget in one question.
#   .\install.ps1          install or update
#   .\install.ps1 -Yes     install missing prerequisites without asking
#
#   - App + orbitx: %LOCALAPPDATA%\Programs\Orbit   (added to your user PATH so 'orbitx' works anywhere)
#   - Start menu:   Orbit shortcut
#   - Claude skill: %USERPROFILE%\.claude\skills\orbitx
# Your tags live in %LOCALAPPDATA%\Orbit\tags.db and are never touched by installing or reinstalling.
# Re-run after changing the code to update; it closes a running Orbit by itself and starts the new one in the background.
#
# Orbit used to be called TagExplorer. This also removes the old TagExplorer install (program files, PATH entry, Start menu
# shortcut). Your tags and settings are copied from %LOCALAPPDATA%\TagExplorer the first time Orbit or orbitx runs; that old
# folder is left alone as a backup.

param([switch]$Yes)

$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot

. (Join-Path $src 'tools\prerequisites.ps1')
$missing = @()
if (-not (Test-DotnetSdk)) { $missing += @{ Name = '.NET 9 SDK'; Id = 'Microsoft.DotNet.SDK.9' } }
if (-not (Test-Everything)) { $missing += @{ Name = 'Everything'; Id = 'voidtools.Everything'; Optional = 'searching this PC' } }
Install-Missing $missing -Yes:$Yes -Why 'for Orbit'

$dest = Join-Path $env:LOCALAPPDATA 'Programs\Orbit'
$oldDest = Join-Path $env:LOCALAPPDATA 'Programs\TagExplorer'

# Orbit keeps running in the background. Installs that know '--quit' (marked by quit.txt) are asked to close their
# windows (saving the open tabs) and exit; older ones have to be closed by hand.
if (Get-Process Orbit -ErrorAction SilentlyContinue) {
    if (Test-Path (Join-Path $dest 'quit.txt')) {
        Write-Host 'Closing the running Orbit ...'
        Start-Process (Join-Path $dest 'Orbit.exe') -ArgumentList '--quit' -Wait
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Process Orbit -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    }
}
if (Get-Process Orbit, TagExplorer -ErrorAction SilentlyContinue) {
    Write-Host 'Close Orbit (or TagExplorer) first, then run this again. (Newer Orbit: right-click its tray icon > Quit Orbit.)' -ForegroundColor Yellow
    exit 1
}

Write-Host "Building into $dest ..."
# Self-contained: .NET comes along, so no separate desktop runtime is needed. ReadyToRun: precompiled, so Orbit starts faster.
dotnet publish "$src\src\Orbit\Orbit.csproj" -c Release -o $dest -r win-x64 --self-contained true -p:PublishReadyToRun=true --nologo -v q
if ($LASTEXITCODE) { throw 'Building Orbit failed.' }
dotnet publish "$src\src\orbitx\orbitx.csproj" -c Release -o $dest -r win-x64 --self-contained true -p:PublishReadyToRun=true --nologo -v q
if ($LASTEXITCODE) { throw 'Building orbitx failed.' }

# orbitx was called tagx: remove the old command so it can't be picked up
foreach ($old in 'tagx.exe', 'tagx.dll', 'tagx.deps.json', 'tagx.runtimeconfig.json', 'tagx.pdb') {
    $p = Join-Path $dest $old
    if (Test-Path $p) { Remove-Item $p -Force }
}

# orbitx on PATH (and the old TagExplorer folder off it, so its old command can't be picked up)
$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$parts = @($userPath -split ';' | Where-Object { $_ -and $_.TrimEnd('\') -ine $oldDest })
if (-not ($parts | Where-Object { $_.TrimEnd('\') -ieq $dest })) { $parts += $dest }
$newPath = $parts -join ';'
if ($newPath -ne $userPath) {
    [Environment]::SetEnvironmentVariable('Path', $newPath, 'User')
    Write-Host "Updated your PATH (open a new terminal to use 'orbitx')."
}

# Start menu shortcut
$programs = [Environment]::GetFolderPath('Programs')
$lnk = Join-Path $programs 'Orbit.lnk'
$ws = New-Object -ComObject WScript.Shell
$s = $ws.CreateShortcut($lnk)
$s.TargetPath = Join-Path $dest 'Orbit.exe'
$s.WorkingDirectory = $dest
$s.Description = 'Orbit - file explorer with tags'
$s.Save()

# If folders were set to open in Orbit, point that at Orbit (does nothing if you never turned it on).
$relink = Start-Process (Join-Path $dest 'Orbit.exe') -ArgumentList '--relink-default-explorer' -Wait -PassThru
if ($relink.ExitCode -eq 0) { Write-Host 'Folders now open in Orbit (you had Orbit set as your explorer).' }

# Marks this install as understanding '--quit', so the next update can close it by itself.
Set-Content (Join-Path $dest 'quit.txt') 'Orbit.exe --quit closes every window and exits.'

# Remove the old TagExplorer install
$oldLnk = Join-Path $programs 'TagExplorer.lnk'
if (Test-Path $oldLnk) { Remove-Item $oldLnk -Force }
if (Test-Path $oldDest) {
    Remove-Item $oldDest -Recurse -Force
    Write-Host "Removed the old TagExplorer install ($oldDest)."
}

# Claude Code skill
$skillDest = Join-Path $env:USERPROFILE '.claude\skills\orbitx'
New-Item -ItemType Directory -Force $skillDest | Out-Null
Copy-Item "$src\skills\orbitx\SKILL.md" $skillDest -Force
$oldSkill = Join-Path $env:USERPROFILE '.claude\skills\tagx' # the skill's old name
if (Test-Path $oldSkill) { Remove-Item $oldSkill -Recurse -Force }

# Start the new Orbit in the background (tray icon), so the first window opens instantly.
Start-Process (Join-Path $dest 'Orbit.exe') -ArgumentList '--background'

Write-Host ''
Write-Host 'Installed.' -ForegroundColor Green
Write-Host "  App:    Start menu > Orbit   ($dest\Orbit.exe)"
Write-Host "  Agent:  'orbitx --help' in a new terminal; Claude Code picks up the orbitx skill in new sessions"
Write-Host '  To open folders in Orbit instead of Windows Explorer: in the app, ... menu > Open folders in Orbit by default'
Write-Host ''
Write-Host '  AI apps (Claude Desktop, ChatGPT desktop, Copilot, Cursor...): add Orbit as an MCP server in the app''s settings:'
$mcp = @{ mcpServers = @{ orbit = @{ command = (Join-Path $dest 'orbitx.exe'); args = @('mcp') } } } | ConvertTo-Json -Depth 5
Write-Host $mcp -ForegroundColor Cyan
