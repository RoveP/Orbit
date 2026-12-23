# Builds dist\OrbitSetup.exe: a normal Windows installer for Orbit and orbitx that needs nothing else on the PC
# (.NET is included). Give that file to anyone, or attach it to a GitHub release; they just run it.
#
# Needs the .NET 9 SDK (or newer) and Inno Setup 6. Missing ones are offered with winget, once.
#   .\build-installer.ps1            build dist\OrbitSetup.exe
#   .\build-installer.ps1 -Yes       install missing tools without asking

param([switch]$Yes)

$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
. (Join-Path $src 'tools\prerequisites.ps1')

$iscc = Find-InnoSetup
$missing = @()
if (-not (Test-DotnetSdk)) { $missing += @{ Name = '.NET 9 SDK'; Id = 'Microsoft.DotNet.SDK.9' } }
if (-not $iscc) { $missing += @{ Name = 'Inno Setup 6'; Id = 'JRSoftware.InnoSetup' } }
Install-Missing $missing -Yes:$Yes -Why 'to build the installer'
if (-not $iscc) { $iscc = Find-InnoSetup }
if (-not $iscc) { throw 'Inno Setup was installed, but ISCC.exe was not found. Open a new terminal and run this again.' }

# Version: year.month.day.commits, so every build is newer than the last
$commits = (git -C $src rev-list --count HEAD 2>$null)
if (-not $commits) { $commits = 0 }
$version = '{0:yyyy}.{0:%M}.{0:%d}.{1}' -f (Get-Date), $commits

$publish = Join-Path ([IO.Path]::GetTempPath()) 'Orbit.build\installer-publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

Write-Host "Building Orbit $version ..."
# Self-contained: .NET comes along, so the PC needs nothing. ReadyToRun: precompiled, so Orbit starts faster.
foreach ($proj in 'src\Orbit\Orbit.csproj', 'src\orbitx\orbitx.csproj') {
    dotnet publish (Join-Path $src $proj) -c Release -o $publish -r win-x64 --self-contained true -p:PublishReadyToRun=true --nologo -v q
    if ($LASTEXITCODE) { throw "Building $proj failed." }
}
Get-ChildItem $publish -Filter *.pdb | Remove-Item
# Tells install.ps1 that this Orbit understands '--quit'
Set-Content (Join-Path $publish 'quit.txt') 'Orbit.exe --quit closes every window and exits.'

Write-Host 'Making the installer ...'
$out = Join-Path $src 'dist'
& $iscc /Q "/DAppVersion=$version" "/DPublishDir=$publish" "/DOutputDir=$out" (Join-Path $src 'installer\Orbit.iss')
if ($LASTEXITCODE) { throw 'Inno Setup failed.' }

$setup = Join-Path $out 'OrbitSetup.exe'
Write-Host ''
Write-Host "Done: $setup ($([math]::Round((Get-Item $setup).Length / 1MB)) MB)" -ForegroundColor Green
