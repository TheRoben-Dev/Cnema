# CI check of the installer on a clean runner: install, start, an update inside the app (which swaps the
# files in the folder), install over it, uninstall. Usage: test-installer.ps1 <setup.exe> <version>
param([Parameter(Mandatory)] [string] $Setup, [Parameter(Mandatory)] [string] $Version)
$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path $Setup).Path
$dir = Join-Path $env:LOCALAPPDATA 'Programs\SavefilePocket'
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Savefile Pocket.lnk'
$reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{3C0F6B52-8A17-4D0E-B7C4-91E5A2D6F038}_is1'
function Need($ok, $what) { if (-not $ok) { throw "FAILED: $what" }; Write-Host "ok: $what" }
function Install { 
  $p = Start-Process $Setup '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/LOG=$env:RUNNER_TEMP\pocket-setup.log" -PassThru; $p.WaitForExit()
  Need ($p.ExitCode -eq 0) "installer exit code $($p.ExitCode)"
}

Install
foreach ($f in 'SavefilePocket.exe', 'libmpv-2.dll', 'tools\ffmpeg.exe', 'steam-art\icon.png', 'licenses\LICENSE.txt') { Need (Test-Path "$dir\$f") $f }
Need (Test-Path $menu) 'Start menu shortcut'
$e = Get-ItemProperty $reg
Need ($e.DisplayVersion -eq $Version) "listed in Windows as $($e.DisplayVersion)"
$p = Start-Process "$dir\SavefilePocket.exe" '--headless', '--quit-after', '300' -PassThru; $p.WaitForExit()
Need ($p.ExitCode -eq 0) "the installed app starts (exit $($p.ExitCode))"

# What an update inside the app leaves: the files moved to .previous, new ones in their place.
Copy-Item -Recurse $dir "$dir.previous"
Set-Content "$dir\brought-by-an-update.txt" 'x'
Install
Need (Test-Path "$dir\SavefilePocket.exe") 'installing over it works'

$settings = Join-Path $env:APPDATA 'Savefile Pocket'
New-Item -ItemType Directory -Force $settings | Out-Null; Set-Content "$settings\keep.txt" 'x'
$un = (Get-ItemProperty $reg).UninstallString.Trim('"')
Need (Test-Path $un) "uninstaller $un"
$p = Start-Process $un '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru; $p.WaitForExit()
for ($i = 0; $i -lt 60 -and ((Test-Path $dir) -or (Test-Path $reg)); $i++) { Start-Sleep 1 }
Need (-not (Test-Path $dir)) 'app folder gone'
Need (-not (Test-Path "$dir.previous")) 'previous version gone'
Need (-not (Test-Path $menu)) 'Start menu shortcut gone'
Need (-not (Test-Path $reg)) "gone from Windows' list"
Need (Test-Path "$settings\keep.txt") 'settings stay'
