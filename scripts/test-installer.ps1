# Installs the built setup into a temporary folder, checks it the way a user's PC would, and uninstalls it.
# For the release workflow's clean machine: Windows knows one Hard Hat per user, so on a PC that has it installed
# this would take over and then remove its shortcuts and "Open with" entries. It refuses to run there.
# The workflow runs this before publishing. -TimeZone changes the PC's time zone first (CI only): file dates
# that shift between the build machine's zone and the user's made 0.1.1 ignore its plugin cache.
param([string]$Setup, [string]$TimeZone)
$ErrorActionPreference = 'Stop'

if (-not $Setup) { $Setup = (Get-ChildItem (Join-Path $PSScriptRoot '..\artifacts\*-setup-win-x64.exe') | Select-Object -First 1).FullName }
if (-not $Setup) { throw 'No setup found; run scripts\build-release.ps1 first' }

$installed = Join-Path $env:LOCALAPPDATA 'Programs\Hard Hat Media Player\HardHatMediaPlayer.exe'
if ((Test-Path $installed) -or (Test-Path 'HKCU:\Software\Classes\HardHatMediaPlayer.Media')) { throw 'Hard Hat is installed for this user; this test would damage that installation.' }
if ($TimeZone) { Set-TimeZone -Id $TimeZone }

$work = Join-Path ([IO.Path]::GetTempPath()) ("hardhat-install-" + [Guid]::NewGuid().ToString('N'))
$app = Join-Path $work 'app'
$exe = Join-Path $app 'HardHatMediaPlayer.exe'
$env:HARDHAT_DATA = Join-Path $work 'data'
$quiet = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'

function Check([bool]$ok, [string]$what) { if ($ok) { "ok    $what" } else { throw "FAILED: $what" } }

try {
    $p = Start-Process $Setup -ArgumentList ($quiet + "/DIR=`"$app`"") -PassThru -Wait
    Check ($p.ExitCode -eq 0 -and (Test-Path $exe)) 'installs'

    $p = Start-Process $exe -ArgumentList '--check-plugin-cache' -PassThru -Wait
    Check ($p.ExitCode -eq 0) 'the shipped plugin cache is valid on this PC'

    $p = Start-Process $exe -PassThru
    for ($i = 0; $i -lt 120 -and -not $p.HasExited -and $p.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 500; $p.Refresh() }
    Check (-not $p.HasExited -and $p.MainWindowHandle -ne 0) 'opens its window'
    $null = $p.CloseMainWindow()
    Check ($p.WaitForExit(15000) -and $p.ExitCode -eq 0) 'closes cleanly'
}
finally {
    if ($p -and -not $p.HasExited) { $p.Kill() }
    $uninstaller = Join-Path $app 'unins000.exe'
    if (Test-Path $uninstaller) { Start-Process $uninstaller -ArgumentList $quiet -Wait }
}
# The uninstaller finishes from a copy of itself a moment after returning.
for ($i = 0; $i -lt 40 -and (Test-Path $exe); $i++) { Start-Sleep -Milliseconds 250 }
Check (-not (Test-Path $exe)) 'uninstalls'
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
