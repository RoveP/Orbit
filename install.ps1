# Installs Orbit and orbitx for the current user, and the orbitx skill for Claude Code.
#   - App + orbitx: %LOCALAPPDATA%\Programs\Orbit   (added to your user PATH so 'orbitx' works anywhere)
#   - Start menu:   Orbit shortcut
#   - Claude skill: %USERPROFILE%\.claude\skills\orbitx
# Your tags live in %LOCALAPPDATA%\Orbit\tags.db and are never touched by installing or reinstalling.
# Re-run after changing the code to update; it closes a running Orbit by itself and starts the new one in the background.
#
# Orbit used to be called TagExplorer. This also removes the old TagExplorer install (program files, PATH entry, Start menu
# shortcut). Your tags and settings are copied from %LOCALAPPDATA%\TagExplorer the first time Orbit or orbitx runs; that old
# folder is left alone as a backup.

$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$dest = Join-Path $env:LOCALAPPDATA 'Programs\Orbit'
$oldDest = Join-Path $env:LOCALAPPDATA 'Programs\TagExplorer'

# Orbit keeps running in the background. Ask it to close its windows (saving the open tabs) and exit:
#   Orbit.Desktop.exe: the cross-platform Orbit, which always knows '--quit'
#   Orbit.exe: the old Windows-only Orbit; installs marked by quit.txt know '--quit', older ones have to be closed by hand
$newExe = Join-Path $dest 'Orbit.Desktop.exe'
$oldExe = Join-Path $dest 'Orbit.exe'
if ((Get-Process Orbit.Desktop -ErrorAction SilentlyContinue) -and (Test-Path $newExe)) {
    Write-Host 'Closing the running Orbit ...'
    Start-Process $newExe -ArgumentList '--quit' -Wait
}
if ((Get-Process Orbit -ErrorAction SilentlyContinue) -and (Test-Path (Join-Path $dest 'quit.txt'))) {
    Write-Host 'Closing the running Orbit ...'
    Start-Process $oldExe -ArgumentList '--quit' -Wait
}
$deadline = (Get-Date).AddSeconds(15)
while ((Get-Process Orbit, Orbit.Desktop -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
if (Get-Process Orbit, Orbit.Desktop, TagExplorer -ErrorAction SilentlyContinue) {
    Write-Host 'Close Orbit first, then run this again (right-click its tray icon > Quit Orbit).' -ForegroundColor Yellow
    exit 1
}

# Built in a temporary folder first, so a failed build leaves the installed Orbit alone.
$build = Join-Path ([IO.Path]::GetTempPath()) ('orbit-install-' + [guid]::NewGuid().ToString('N'))
Write-Host "Building ..."
try {
    # ReadyToRun: precompiled, so Orbit starts faster
    dotnet publish "$src\src\Orbit.Desktop\Orbit.Desktop.csproj" -c Release -o "$build\out" -r win-x64 --self-contained false -p:PublishReadyToRun=true -p:ArtifactsPath="$build\obj" --nologo -v q
    if ($LASTEXITCODE) { throw 'Building Orbit failed.' }
    dotnet publish "$src\src\orbitx\orbitx.csproj" -c Release -o "$build\out" -r win-x64 --self-contained false -p:PublishReadyToRun=true -p:ArtifactsPath="$build\obj" --nologo -v q
    if ($LASTEXITCODE) { throw 'Building orbitx failed.' }

    # Replace the whole folder: the old Windows-only Orbit's files (Orbit.exe, WPF libraries) go with it.
    Write-Host "Installing into $dest ..."
    if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
    New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
    Move-Item "$build\out" $dest
}
finally {
    if (Test-Path $build) { Remove-Item $build -Recurse -Force -ErrorAction SilentlyContinue }
}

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
$s.TargetPath = $newExe
$s.WorkingDirectory = $dest
$s.Description = 'Orbit - file explorer with tags'
$s.Save()

# If folders were set to open in Orbit, or Orbit to start at sign-in, point those at the new Orbit.
$relink = Start-Process $newExe -ArgumentList '--relink' -Wait -PassThru
if ($relink.ExitCode -eq 0) { Write-Host 'Folders open in Orbit (you had Orbit set as your explorer).' }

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
Start-Process $newExe -ArgumentList '--background'

Write-Host ''
Write-Host 'Installed.' -ForegroundColor Green
Write-Host "  App:    Start menu > Orbit   ($newExe)"
Write-Host "  Agent:  'orbitx --help' in a new terminal; Claude Code picks up the orbitx skill in new sessions"
Write-Host '  To open folders in Orbit instead of Windows Explorer: in the app, Ctrl+K > Open folders in Orbit by default'
Write-Host ''
Write-Host '  AI apps (Claude Desktop, ChatGPT desktop, Copilot, Cursor...): add Orbit as an MCP server in the app''s settings:'
$mcp = @{ mcpServers = @{ orbit = @{ command = (Join-Path $dest 'orbitx.exe'); args = @('mcp') } } } | ConvertTo-Json -Depth 5
Write-Host $mcp -ForegroundColor Cyan
